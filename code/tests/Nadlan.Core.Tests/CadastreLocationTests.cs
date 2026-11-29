using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Nadlan.Core.Activity;
using Nadlan.Core.Analytics;
using Nadlan.Core.Cadastre;
using Nadlan.Core.Security;
using Nadlan.Core.Validation;
using Nadlan.Host.Analytics;
using Nadlan.Host.Cadastre;
using Nadlan.KaekImporter.Cadastre;

namespace Nadlan.Core.Tests;

/// <summary>A location gate that always says "in Greece" (made up), for tests about something else.</summary>
internal static class TestLocation
{
    public static CadastreLocationGate Allowed() => new(new FakeLocation("GR", true));
}

/// <summary>GreekPlot's answer as a test sets it; counts the calls and can note them in a shared list.</summary>
internal sealed class FakeLocation(string? country, bool allowed, List<string>? events = null) : ICadastreLocationSource
{
    public string? Country { get; set; } = country;
    public bool Allowed { get; set; } = allowed;
    public Exception? Fail { get; set; }
    public int Calls;

    public Task<CadastreLocationAnswer> GetAsync(CancellationToken ct)
    {
        Calls++;
        events?.Add("LOCATION " + (Allowed ? "allowed" : "refused"));
        if (Fail is not null) throw Fail;
        return Task.FromResult(new CadastreLocationAnswer(Country, Allowed,
            Allowed ? null : "This must run from the PC in Greece; this connection is from " + (Country ?? "an unknown place") + "."));
    }
}

/// <summary>
/// "Only from Greece" (owner, 2026-11-29; brief AI/Remarks/CodingAgent-KtimaRecordsV2-Fixes-2026-11-29.md §1), every layer with
/// fakes: the rule, the server's guard (MaxMind's own test database or a fake place), and the importer's gate, its requests and
/// its runs. Nothing here talks to the Cadastre's site; the addresses are documentation ranges or MaxMind's test addresses.
/// </summary>
public class CadastreLocationTests
{
    // ---- the rule -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GR", true)]
    [InlineData("gr", true)]
    [InlineData("IL", false)]
    [InlineData(null, false)]   // not placed: no GeoLite2 file, a private address, a lookup error
    [InlineData("", false)]
    public void Only_a_known_allowed_country_is_allowed(string? country, bool allowed)
    {
        var answer = CadastreLocationRule.Decide(country, CadastreLocationRule.DefaultAllowedCountries);
        Assert.Equal(allowed, answer.Allowed);
        if (!allowed) Assert.StartsWith("This must run from the PC in Greece; this connection is from ", answer.Reason);
        if (country == "IL") Assert.Equal("This must run from the PC in Greece; this connection is from IL.", answer.Reason);
    }

    [Fact]
    public void The_setting_lists_the_countries_and_an_empty_one_allows_nothing()
    {
        Assert.Equal(new[] { "GR" }, CadastreLocationRule.ParseAllowed(null, null)); // absent: the default
        Assert.Equal(new[] { "GR", "CY" }, CadastreLocationRule.ParseAllowed("gr, CY", null));
        Assert.Equal(new[] { "GR", "CY" }, CadastreLocationRule.ParseAllowed(null, new[] { "GR", "cy" }));
        Assert.Empty(CadastreLocationRule.ParseAllowed("", null));
        Assert.False(CadastreLocationRule.Decide("GR", Array.Empty<string>()).Allowed);
    }

    // ---- the server's guard ---------------------------------------------------------------------------------------------

    private sealed class Activity : IActivityLog
    {
        public readonly List<ActivityEntry> Entries = new();
        public Task RecordAsync(ActivityEntry entry, CancellationToken ct = default) { Entries.Add(entry); return Task.CompletedTask; }
        public Task<IReadOnlyList<ActivityItem>> ListAsync(string entityType, long entityId, int limit, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ActivityItem>> ListByUserAsync(long userId, string? entityType, DateTime? fromUtc, DateTime? toUtc, int limit, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ThrowingGeo : IGeoLookup
    {
        public GeoInfo? Lookup(string? ip) => throw new InvalidOperationException("broken database");
    }

    private static CadastreLocationGuard Guard(IGeoLookup geo, Activity activity, params (string Key, string? Value)[] settings) =>
        new(geo, new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build(),
            activity, NullLogger<CadastreLocationGuard>.Instance);

    private static HttpContext From(string ip) => new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(ip) } };

    private static readonly UserAccess Admin = new() { UserId = 7, DisplayName = "Admin", RoleCode = SecurityRoles.Admin };

    [Fact]
    public async Task With_MaxMinds_test_database_a_British_address_is_refused_unless_the_setting_allows_GB()
    {
        // MaxMind's test database (TestData/GeoIP, never the real GeoLite2 files) has 81.2.69.142 in GB; it has no Greek address.
        using var geo = new MaxMindGeoLookup(AnalyticsRulesTests.TestDb("GeoIP2-City-Test.mmdb"), null);
        var activity = new Activity();

        var refused = Guard(geo, activity).Check(From("81.2.69.142"));
        Assert.Equal(("GB", false), (refused.Country, refused.Allowed));

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() => Guard(geo, activity).RequireAsync(From("81.2.69.142"), Admin, "saving a record", default));
        Assert.Equal(("CADASTRE_ONLY_FROM_GREECE", "This must run from the PC in Greece; this connection is from GB."), (ex.Code, ex.Message));
        var logged = Assert.Single(activity.Entries);
        Assert.Equal(("CadastreLocation", 7L, "Refused", "Cadastre refused from GB", 7L), (logged.EntityType, logged.EntityId, logged.ActionType, logged.Summary, logged.UserId!.Value));

        // The setting is the only way to widen it (no bypass flag): here, for the test, GB.
        Assert.True(Guard(geo, activity, ("Nadlan:Cadastre:AllowedCountries:0", "GB")).Check(From("81.2.69.142")).Allowed);
        Assert.True(Guard(geo, activity, ("Nadlan:Cadastre:AllowedCountries", "GR,GB")).Check(From("81.2.69.142")).Allowed);
        Assert.False(Guard(geo, activity, ("Nadlan:Cadastre:AllowedCountries", "")).Check(From("81.2.69.142")).Allowed); // empty = nobody
    }

    [Fact]
    public async Task No_database_an_unknown_address_or_a_broken_lookup_is_refused()
    {
        var activity = new Activity();
        using var none = new MaxMindGeoLookup(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid() + ".mmdb"), null);
        Assert.False(Guard(none, activity).Check(From("81.2.69.142")).Allowed);           // no GeoLite2 file
        using var geo = new MaxMindGeoLookup(AnalyticsRulesTests.TestDb("GeoIP2-City-Test.mmdb"), null);
        Assert.False(Guard(geo, activity).Check(From("127.0.0.1")).Allowed);              // this PC: no place
        Assert.False(Guard(geo, activity).Check(From("192.168.1.20")).Allowed);           // a home network
        Assert.False(Guard(new ThrowingGeo(), activity).Check(From("81.2.69.142")).Allowed);
        Assert.False(Guard(geo, activity).Check(new DefaultHttpContext()).Allowed);       // no address at all

        await Assert.ThrowsAsync<ForbiddenException>(() => Guard(none, activity).RequireAsync(From("81.2.69.142"), Admin, "storing a document", default));
        Assert.Equal("Cadastre refused from an unknown place", Assert.Single(activity.Entries).Summary);
    }

    // ---- the importer: the gate and every request -----------------------------------------------------------------------

    private sealed class Clock
    {
        public DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
    }

    private sealed class Transport(List<string> events) : ICadastreTransport
    {
        public int Sent;

        public Task<SiteResponse> SendAsync(string method, string path, string? body, bool expectPdf)
        {
            Sent++;
            events.Add("SEND " + method + " " + path + " " + body);
            // Every KAEK: the site's real "no records" reply (not operating), so a KAEK is one request.
            return Task.FromResult(new SiteResponse(200, "https://ktimatologio.gov.gr" + path, false, "text/html; charset=utf-8",
                "<div id=\"GridEstates\">Δεν βρέθηκαν εγγραφές</div>", null));
        }
    }

    private sealed class Pacer : IRequestPacer
    {
        public int Turns;
        public Task WaitTurnAsync(CancellationToken ct) { Turns++; return Task.CompletedTask; }
        public void Done() { }
    }

    private const string FetchEstates = "/Professionals/Inquiry/Main/FetchEstates";
    private static string Body(string kaek) => CadastreAllowList.FetchEstatesBody(kaek);

    [Theory]
    [InlineData("IL")]
    [InlineData(null)]
    public async Task Nothing_is_sent_to_the_site_without_an_allowed_answer(string? country)
    {
        var events = new List<string>();
        var transport = new Transport(events);
        var pacer = new Pacer();
        var site = new GuardedCadastreSite(transport, pacer, new CadastreLocationGate(new FakeLocation(country, false)));

        var ex = await Assert.ThrowsAsync<CadastreNotFromGreeceException>(() => site.RequestAsync("POST", FetchEstates, Body("990000000001"), false, default));

        Assert.Contains("this connection is from " + (country ?? "an unknown place"), ex.Message);
        Assert.Equal((0, 0), (transport.Sent, pacer.Turns)); // never sent, never even waited for
    }

    [Fact]
    public async Task GreekPlot_unreachable_or_an_old_server_means_refused()
    {
        var events = new List<string>();
        var transport = new Transport(events);
        var source = new FakeLocation(null, false) { Fail = new HttpRequestException("Response status code does not indicate success: 404 (Not Found).") };
        var gate = new CadastreLocationGate(source);
        var site = new GuardedCadastreSite(transport, new Pacer(), gate);

        var ex = await Assert.ThrowsAsync<CadastreNotFromGreeceException>(() => site.RequestAsync("POST", FetchEstates, Body("990000000001"), false, default));
        Assert.Contains("GreekPlot could not say where this PC is", ex.Message);
        Assert.Equal(0, transport.Sent);
        Assert.False(gate.Last!.Allowed);
        Assert.Throws<CadastreNotFromGreeceException>(gate.RequireFresh);
    }

    [Fact]
    public async Task An_allowed_answer_holds_for_ten_minutes_then_GreekPlot_is_asked_again()
    {
        var events = new List<string>();
        var transport = new Transport(events);
        var clock = new Clock();
        var source = new FakeLocation("GR", true);
        var gate = new CadastreLocationGate(source, () => clock.Now);
        var site = new GuardedCadastreSite(transport, new Pacer(), gate);

        await gate.RequireAllowedAsync(default);
        clock.Now = clock.Now.AddMinutes(9);
        source.Country = "IL"; // a VPN switched on: GreekPlot would now say no
        source.Allowed = false;
        await site.RequestAsync("POST", FetchEstates, Body("990000000001"), false, default);
        Assert.Equal((1, 1), (transport.Sent, source.Calls)); // still within the 10 minutes: sent without asking

        clock.Now = clock.Now.AddMinutes(2); // 11 minutes after the "allowed"
        await Assert.ThrowsAsync<CadastreNotFromGreeceException>(() => site.RequestAsync("POST", FetchEstates, Body("990000000002"), false, default));
        Assert.Equal((1, 2), (transport.Sent, source.Calls)); // asked again, refused, nothing sent

        // A clock that went backwards is not "fresh" either.
        source.Country = "GR";
        source.Allowed = true;
        await gate.RequireAllowedAsync(default);
        clock.Now = clock.Now.AddMinutes(-1);
        Assert.Throws<CadastreNotFromGreeceException>(gate.RequireFresh);
    }

    // ---- the importer: a run asks before every KAEK ---------------------------------------------------------------------

    private sealed class Sink : IRecordsSink
    {
        public readonly List<CadastreRecordDto> Saved = new();
        public Task<RecordSaved> SaveAsync(CadastreRecordDto record, CancellationToken ct)
        {
            Saved.Add(record);
            return Task.FromResult(new RecordSaved(null, new Dictionary<(int, int), long>()));
        }

        public Task<string?> UploadAsync(long cadastreFetchId, FetchedDocument document, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class Panel : IRecordsPanel
    {
        public readonly List<string> Lines = new();
        public Task StatusAsync(string text) => Task.CompletedTask;
        public Task LogAsync(string text, string kind = "") { Lines.Add(kind + ": " + text); return Task.CompletedTask; }
        public Task ProgressAsync(RecordsProgress progress) => Task.CompletedTask;
        public Task FinishedAsync(string text) => Task.CompletedTask;
    }

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "nadlan-location-test-" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public async Task A_run_asks_GreekPlot_before_every_KAEK()
    {
        var events = new List<string>();
        var source = new FakeLocation("GR", true, events);
        var gate = new CadastreLocationGate(source);
        var sink = new Sink();
        var folder = TempFolder();
        var run = new RecordsRun(new GuardedCadastreSite(new Transport(events), new Pacer(), gate), gate, sink, new Panel(), TextWriter.Null, folder);

        var summary = await run.RunAsync(new[] { "990000000001", "990000000002", "990000000003" }, default);

        Assert.StartsWith("Done: 3 of 3", summary);
        var sends = events.Select((e, i) => (e, i)).Where(x => x.e.StartsWith("SEND", StringComparison.Ordinal)).Select(x => x.i).ToList();
        Assert.Equal(3, sends.Count);
        Assert.All(sends, i => Assert.Equal("LOCATION allowed", events[i - 1])); // a fresh answer right before each KAEK's first request
        Assert.Equal(3, source.Calls);
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task A_refusal_mid_run_stops_it_like_trouble_and_nothing_more_is_sent_or_saved()
    {
        var events = new List<string>();
        var source = new FakeLocation("GR", true, events);
        var gate = new CadastreLocationGate(source);
        var sink = new Sink();
        var panel = new Panel();
        var folder = TempFolder();
        var transport = new Transport(events);
        var run = new RecordsRun(new GuardedCadastreSite(new SwitchAfterFirst(transport, source), new Pacer(), gate), gate, sink, panel, TextWriter.Null, folder);

        var summary = await run.RunAsync(new[] { "990000000001", "990000000002", "990000000003" }, default);

        Assert.StartsWith("Stopped after 1 of 3", summary);
        Assert.Contains("this connection is from IL", summary);
        Assert.Equal(1, transport.Sent);
        Assert.DoesNotContain(events, e => e.Contains("990000000002", StringComparison.Ordinal));
        Assert.Single(sink.Saved); // the first KAEK only; no Error record for the refused one (the server would refuse it anyway)
        Assert.Contains(panel.Lines, l => l.StartsWith("err: ", StringComparison.Ordinal) && l.Contains("from IL", StringComparison.Ordinal));
        Assert.Contains("Refused", await File.ReadAllTextAsync(Directory.GetFiles(folder).Single())); // the importer's own log
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task A_run_never_starts_from_outside_Greece()
    {
        var events = new List<string>();
        var gate = new CadastreLocationGate(new FakeLocation("IL", false, events));
        var transport = new Transport(events);
        var sink = new Sink();
        var folder = TempFolder();

        var summary = await new RecordsRun(new GuardedCadastreSite(transport, new Pacer(), gate), gate, sink, new Panel(), TextWriter.Null, folder)
            .RunAsync(new[] { "990000000001" }, default);

        Assert.StartsWith("Stopped after 0 of 1", summary);
        Assert.Equal(0, transport.Sent);
        Assert.Empty(sink.Saved);
        Directory.Delete(folder, true);
    }

    /// <summary>Answers the first request, then GreekPlot starts saying "IL" (a VPN switched on during the run).</summary>
    private sealed class SwitchAfterFirst(ICadastreTransport inner, FakeLocation source) : ICadastreTransport
    {
        public async Task<SiteResponse> SendAsync(string method, string path, string? body, bool expectPdf)
        {
            var r = await inner.SendAsync(method, path, body, expectPdf);
            source.Country = "IL";
            source.Allowed = false;
            return r;
        }
    }
}
