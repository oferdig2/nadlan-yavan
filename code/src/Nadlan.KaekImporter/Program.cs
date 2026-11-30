using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;
using Nadlan.KaekImporter.Import;
using Nadlan.KaekImporter.Ktimanet;
using Nadlan.KaekImporter.Api;
using Nadlan.KaekImporter.Cadastre;

namespace Nadlan.KaekImporter;

/// <summary>
/// Opens gis.ktimanet.gr in a visible browser with a Nadlan panel. The user zooms to an area and clicks
/// "Acquire polygons"; every land parcel in the view is then imported into Nadlan (KAEK + polygon + area).
/// Or the user ticks "Import each parcel I click" and every parcel they click on the map is imported.
/// </summary>
public static class Program
{
    private const string Usage = """
        NadlanKaekImporter [options]
          --api <url>            GreekPlot web app (default http://localhost:5515)
          --offline              run without GreekPlot: the whole process is shown, but nothing is saved
                                 (also used automatically when the GreekPlot server cannot be reached)
          --token <token>        API token; normally not needed: click "Connect to GreekPlot" in the panel once
          --delay <min-max>      seconds to wait after each new parcel (default 4-10)
          --miss-delay <min-max> seconds to wait after a click with nothing new (default 2-5)
          --max-view <metres>    largest view width/height allowed (default 2000)
          --max-parcels <n>      stop after n new parcels (for trying it out)
          --browser <name>       auto (installed Edge/Chrome, else Chromium), msedge, chrome or chromium
          --debug-port <port>    open the browser to automation on localhost:<port> (testing)
        Defaults can also be set in importer.json next to the program or in the user's Nadlan folder.
        """;

    public static async Task<int> Main(string[] args)
    {
        var logPath = AppHost.StartLog();
        Options options;
        try
        {
            options = Options.Parse(args, AppHost.LoadSettings());
        }
        catch (ArgumentException ex)
        {
            AppHost.ShowFatal(ex.Message + Environment.NewLine + Usage);
            return 2;
        }

        // Three states: connected; Nadlan reachable but the token missing/refused (the panel offers "Connect to Nadlan");
        // offline (asked for, or no server): everything runs and is shown, nothing is saved.
        using var client = new NadlanApiClient(options.Api, options.Token);
        var connection = new Connection();
        if (options.Offline)
        {
            connection.Offline = "Offline mode (--offline).";
        }
        else
        {
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                connection.Areas = await client.ListActiveAreasAsync(quick.Token);
                (connection.UserName, connection.IsAdmin) = await client.MeAsync(quick.Token);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                connection.NeedsConnect = true;
                Console.WriteLine(string.IsNullOrWhiteSpace(options.Token)
                    ? "Not connected to GreekPlot yet: use \"Connect to GreekPlot\" in the panel."
                    : "GreekPlot refused the saved token: use \"Connect to GreekPlot\" in the panel.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                connection.Offline = $"The GreekPlot server at {options.Api} cannot be reached.";
                Console.WriteLine($"{connection.Offline} ({ex.Message}) Running offline: nothing will be saved.");
            }
        }

        // A token revoked mid-session: whatever is running stops (see ImportSession), and the panel asks to connect again.
        client.TokenRejected += () => connection.NeedsConnect = true;

        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await LaunchBrowserAsync(playwright, options);
        }
        catch (Exception ex) when (ex is PlaywrightException or InvalidOperationException)
        {
            AppHost.ShowFatal($"Could not start a browser: {ex.Message}\n\nLog: {logPath}");
            return 1;
        }

        await using var _ = browser;
        var context = await browser.NewContextAsync(new() { ViewportSize = ViewportSize.NoViewport, Locale = "el-GR" });

        // "Inspect KAEK": the lawyer service in a tab of this same browser, with the records panel (owners & sales, Admin only).
        var records = new RecordsModule(context, client, connection, Safely, Console.Out);
        await records.RegisterAsync(LoadScript("records-panel.js"));

        // The panel asks for the connection state when it is built (also after a reload), so it is never stale. It includes
        // where GreekPlot last placed this PC: Inspect KAEK works only from Greece (owner, 2026-11-29).
        await context.ExposeFunctionAsync("nadlanState", () => connection.ToPanel(records.LocationState()));
        await context.AddInitScriptAsync(LoadScript("panel.js"));
        var firstLocationCheck = records.CheckLocationAsync(); // Admins only; the panel shows the answer at its next state refresh

        var page = await context.NewPageAsync();
        var site = new KtimanetPage(page);
        CancellationTokenSource? current = null;
        Task? currentRun = null;
        ClickImport? clicks = null;
        var connecting = false;

        // Null while offline; also while not connected, but then nothing can be started.
        NadlanApiClient? Nadlan() => connection.Offline is null && !connection.NeedsConnect ? client : null;

        // Every parcel saved needs its geographic area; offline nothing is saved, so none is needed. The area must be one of
        // the active areas GreekPlot listed at start/Connect (the server also refuses one switched off since).
        string? AreaProblem(string areaId) =>
            Nadlan() is null || (AreaId(areaId) is int id && connection.Areas.Any(a => a.Id == id))
                ? null
                : "Choose the geographic area for the new parcels first.";

        // Last line of defence for the panel's buttons: an unexpected error goes to the log with its details, and the panel
        // shows a plain sentence - never .NET's own text (a customer got a raw JSON serializer message, 2026-10-12).
        async Task<string> Safely(string action, Func<Task<string>> body)
        {
            try
            {
                return await body();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{action} failed: {ex}");
                return $"{action} failed unexpectedly. Try again; if it keeps happening, send the log file {logPath} to support.";
            }
        }

        await context.ExposeFunctionAsync("nadlanConnect", () => Safely("Connecting to GreekPlot", async () =>
        {
            if (connection.Offline is not null) return "Offline: restart the importer when GreekPlot is reachable.";
            if (connecting) return "The GreekPlot tab is already open - sign in there and click Connect.";
            if (current is not null || clicks is not null || records.Running) return "Stop the running import first.";
            connecting = true;
            try
            {
                var token = await NadlanConnect.GetTokenAsync(context, options.Api, Console.Out);
                await page.BringToFrontAsync();
                if (token is null) return "Not connected: the GreekPlot tab was closed before Connect.";

                client.SetToken(token);
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                connection.Areas = await client.ListActiveAreasAsync(quick.Token);
                (connection.UserName, connection.IsAdmin) = await client.MeAsync(quick.Token);
                connection.NeedsConnect = false;
                AppHost.SaveUserToken(token);
                Console.WriteLine($"Connected to GreekPlot as {connection.UserName}; the token is saved for next time.");
                await records.CheckLocationAsync();
                return "";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or PlaywrightException or IOException)
            {
                return "Could not connect: " + ex.Message;
            }
            finally { connecting = false; }
        }));

        // checkExisting: "Also check parcels already in GreekPlot" (update mode, Admin only, off by default): each parcel GreekPlot
        // has in the view is clicked once too, and GreekPlot refreshes its Cadastre stage or files a change for an Admin.
        await context.ExposeFunctionAsync("nadlanStart", (string areaId, bool checkExisting) => Safely("Starting the import", async () =>
        {
            if (connection.NeedsConnect) return "Connect to GreekPlot first.";
            if (current is not null) return "An import is already running.";
            if (clicks is not null) return "Switch off click import first.";
            if (AreaProblem(areaId) is string noArea) return noArea;
            if (checkExisting && Nadlan() is not null && !connection.IsAdmin) return "Only an Admin can check parcels already in GreekPlot.";
            checkExisting = checkExisting && Nadlan() is not null; // offline there is nothing in GreekPlot to check
            var run = new ImportRun(site, Nadlan(), options.Settings, Console.Out);
            MapAreas view;
            try
            {
                var (read, error) = await run.ReadViewAsync();
                if (read is null) return error ?? "Could not read the map.";
                view = read;
            }
            catch (PlaywrightException ex)
            {
                Console.Error.WriteLine("Reading the map failed: " + ex);
                return "Could not read the map: " + ex.Message.Split('\n')[0].Trim();
            }

            var cts = current = new CancellationTokenSource();
            Console.WriteLine($"Import started over {view.Extent.Width:0} x {view.Extent.Height:0} m, {view.Areas.Count} areas" +
                              (checkExisting ? ", checking the parcels already in GreekPlot too." : "."));
            currentRun = Task.Run(async () =>
            {
                try { await run.RunAsync(view, AreaId(areaId), cts.Token, checkExisting); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Import failed: " + ex);
                    await site.FinishedAsync("Import failed: " + ex.Message);
                }
                finally
                {
                    current = null;
                    cts.Dispose();
                    if (connection.NeedsConnect) await site.RefreshStateAsync(); // token refused: show "Connect to GreekPlot"
                }
            });
            return "";
        }));
        await context.ExposeFunctionAsync("nadlanStop", () => { current?.Cancel(); });
        await context.ExposeFunctionAsync("nadlanClickMode", (bool on, string areaId) => Safely("Switching click import", async () =>
        {
            if (on)
            {
                if (connection.NeedsConnect) return "Connect to GreekPlot first.";
                if (current is not null) return "Stop the running import first.";
                if (clicks is null && AreaProblem(areaId) is string noArea) return noArea;
                clicks ??= new ClickImport(site, Nadlan(), AreaId(areaId), Console.Out);
                Console.WriteLine("Click import on.");
                return "";
            }

            var stopping = clicks;
            clicks = null;
            if (stopping is not null) await stopping.StopAsync();
            return "";
        }));

        // Click import: the site's reply to the user's own map click already holds the KAEK and polygon.
        // Our sweep's requests look the same, so they are ignored while a sweep runs.
        page.Response += (_, response) =>
        {
            var session = clicks;
            if (session is not null && connection.NeedsConnect)
            {
                // Nadlan refused the token: end click import (the panel unticks it); the user connects and ticks again.
                clicks = null;
                _ = session.StopAsync();
                return;
            }

            if (session is null || current is not null
                || !response.Url.EndsWith("/gis/map/PostHandler", StringComparison.OrdinalIgnoreCase)
                || !KtimanetClick.IsMapClick(response.Request.PostData))
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try { session.OnClickReply(await response.TextAsync()); }
                catch (PlaywrightException) { } // page navigated away meanwhile
            });
        };

        // A reload rebuilds the panel with click import off, so end the session to match.
        page.FrameNavigated += (_, frame) =>
        {
            if (frame != page.MainFrame || clicks is not { } session) return;
            clicks = null;
            _ = session.StopAsync();
        };

        var closed = new TaskCompletionSource();
        page.Close += (_, _) => closed.TrySetResult();
        browser.Disconnected += (_, _) => closed.TrySetResult();

        await page.GotoAsync(KtimanetPage.MapUrl, new() { Timeout = 90_000 });
        Console.WriteLine("Browser is open. Zoom in until the parcel lines show, then click 'Acquire polygons'" +
                          " (or tick 'Import each parcel I click'). Close the browser to exit.");
        await closed.Task;

        // Let a stopped run or click session write its report before exiting.
        current?.Cancel();
        records.Stop();
        if (clicks is not null) await clicks.StopAsync();
        if (currentRun is not null) await Task.WhenAny(currentRun, Task.Delay(TimeSpan.FromSeconds(10)));
        if (records.RunTask is not null) await Task.WhenAny(records.RunTask, Task.Delay(TimeSpan.FromSeconds(10)));
        return 0;
    }

    /// <summary>
    /// The browser already on the machine if there is one (Edge is on every Windows PC; Chrome on most Macs), so a
    /// customer does not download ~150 MB first. Otherwise Playwright's own Chromium, downloaded once.
    /// </summary>
    private static async Task<IBrowser> LaunchBrowserAsync(IPlaywright playwright, Options options)
    {
        var args = options.DebugPort is int port
            ? new[] { "--start-maximized", $"--remote-debugging-port={port}" }
            : new[] { "--start-maximized" };
        var channels = options.Browser switch
        {
            "auto" => OperatingSystem.IsWindows() ? new[] { "msedge", "chrome" } : new[] { "chrome", "msedge" },
            "chromium" => Array.Empty<string>(),
            var name => new[] { name },
        };

        foreach (var channel in channels)
        {
            try
            {
                var browser = await playwright.Chromium.LaunchAsync(new() { Headless = false, Channel = channel, Args = args });
                Console.WriteLine($"Using the installed {channel} browser.");
                return browser;
            }
            catch (PlaywrightException)
            {
                // not installed; try the next one
            }
        }

        Console.WriteLine("No Edge or Chrome found; getting Chromium (first time only, ~150 MB)...");
        var installExit = Microsoft.Playwright.Program.Main(new[] { "install", "--no-shell", "chromium" });
        if (installExit != 0)
        {
            throw new InvalidOperationException("Chromium could not be downloaded (Playwright exit code " + installExit + ").");
        }

        return await playwright.Chromium.LaunchAsync(new() { Headless = false, Args = args });
    }

    private static int? AreaId(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>What the panel shows: connected (areas, user), needs "Connect to Nadlan", or offline (why).</summary>
    private sealed class Connection : IRecordsConnection
    {
        public IReadOnlyList<GeographicAreaItem> Areas { get; set; } = Array.Empty<GeographicAreaItem>();
        public string? UserName { get; set; }
        public bool IsAdmin { get; set; }
        public string? Offline { get; set; }
        public bool NeedsConnect { get; set; }

        /// <param name="cadastre">Where GreekPlot last placed this PC (Inspect KAEK: only from Greece); null before the first check.</param>
        public object ToPanel(object? cadastre) => new
        {
            areas = Areas.Select(a => new { id = a.Id, name = a.Name }),
            userName = UserName,
            isAdmin = IsAdmin,
            offline = Offline,
            needsConnect = NeedsConnect,
            cadastre,
        };
    }

    private static string LoadScript(string name)
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException(name + " is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed record Options(Uri Api, string? Token, ImportSettings Settings, int? DebugPort, string Browser, bool Offline)
    {
        /// <summary>Built-in defaults, then importer.json, then the command line.</summary>
        public static Options Parse(string[] args, ImporterSettingsFile file)
        {
            var api = Url(file.ApiUrl ?? "http://localhost:5515");
            var token = file.Token;
            var delay = file.Delay is null ? (4.0, 10.0) : Range(file.Delay);
            var missDelay = file.MissDelay is null ? (2.0, 5.0) : Range(file.MissDelay);
            var maxView = file.MaxViewMetres ?? 2000;
            var browser = BrowserName(file.Browser ?? "auto");
            int? maxParcels = null;
            int? debugPort = null;
            var offline = file.Offline ?? false;

            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
                if (args[i].StartsWith("-psn_", StringComparison.Ordinal)) continue; // added by older macOS Finder launches
                switch (args[i])
                {
                    case "--api": api = Url(Next()); break;
                    case "--token": token = Next(); break;
                    case "--delay": delay = Range(Next()); break;
                    case "--miss-delay": missDelay = Range(Next()); break;
                    case "--max-view": maxView = Number(Next()); break;
                    case "--max-parcels": maxParcels = (int)Number(Next()); break;
                    case "--browser": browser = BrowserName(Next()); break;
                    case "--offline": offline = true; break;
                    case "--debug-port": debugPort = (int)Number(Next()); break;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }

            return new Options(api, token, new ImportSettings(
                TimeSpan.FromSeconds(delay.Item1), TimeSpan.FromSeconds(delay.Item2),
                TimeSpan.FromSeconds(missDelay.Item1), TimeSpan.FromSeconds(missDelay.Item2),
                maxView, maxParcels), debugPort, browser, offline);
        }

        private static Uri Url(string value) =>
            Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")
                ? uri : throw new ArgumentException($"Bad GreekPlot address {value}; expected e.g. https://greekplot.example.com");

        private static string BrowserName(string value) => value.ToLowerInvariant() switch
        {
            "auto" or "msedge" or "chrome" or "chromium" => value.ToLowerInvariant(),
            _ => throw new ArgumentException($"Unknown browser {value}; use auto, msedge, chrome or chromium."),
        };

        private static (double, double) Range(string value)
        {
            var parts = value.Split('-');
            var min = Number(parts[0]);
            var max = parts.Length > 1 ? Number(parts[1]) : min;
            return max < min ? throw new ArgumentException($"Bad range {value}.") : (min, max);
        }

        private static double Number(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 0
                ? n : throw new ArgumentException($"Bad number {value}.");
    }
}
