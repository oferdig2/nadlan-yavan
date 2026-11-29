namespace Nadlan.KaekImporter.Cadastre;

// Owner's rule of 2026-11-29 (brief AI/Remarks/CodingAgent-KtimaRecordsV2-Fixes-2026-11-29.md §1): the Cadastre's documents site
// (ktimatologio.gov.gr: the lawyer service, its records and extracts) only from the PC in Greece, enforced in code. GreekPlot's
// server says where this PC is (GET api/cadastre/location, its own GeoLite2 files; the importer and its browser share the PC's
// public IP, so the server sees what the Cadastre sees). Fail closed: no answer, an error, an unknown country = refused.

/// <summary>What GreekPlot said about where this PC is.</summary>
public sealed record CadastreLocationAnswer(string? Country, bool Allowed, string? Reason);

/// <summary>Asks GreekPlot where this PC is (one cheap call, never the Cadastre).</summary>
public interface ICadastreLocationSource
{
    Task<CadastreLocationAnswer> GetAsync(CancellationToken ct);
}

/// <summary>Not from Greece (or not known to be): nothing is sent to the Cadastre's site, and a run stops.</summary>
public sealed class CadastreNotFromGreeceException(string message) : Exception(message);

/// <summary>
/// The importer's side of "only from Greece". <see cref="CheckAsync"/> asks GreekPlot (before opening the lawyer service, before a
/// run, before every KAEK); <see cref="EnsureFreshAsync"/> is what every request to the site goes through: it passes only with an
/// "allowed" answer less than <see cref="FreshFor"/> old, asking again when the last one is older.
/// </summary>
public sealed class CadastreLocationGate(ICadastreLocationSource source, Func<DateTime>? utcNow = null, TextWriter? log = null)
{
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);
    private const string NoAnswer = "GreekPlot has not confirmed that this PC is in Greece: nothing is sent to the Cadastre's site.";

    private readonly object _gate = new();
    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private DateTime? _allowedAt;

    /// <summary>The last answer (null before the first check), for the panels.</summary>
    public CadastreLocationAnswer? Last { get; private set; }

    /// <summary>Asks GreekPlot now. Any failure is a refusal (with the reason); the answer replaces the previous one.</summary>
    public async Task<CadastreLocationAnswer> CheckAsync(CancellationToken ct)
    {
        CadastreLocationAnswer answer;
        try
        {
            var got = await source.GetAsync(ct);
            answer = got.Allowed ? got : got with { Reason = got.Reason ?? "This must run from the PC in Greece; this connection is from " + (got.Country ?? "an unknown place") + "." };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            answer = new CadastreLocationAnswer(null, false,
                "GreekPlot could not say where this PC is (" + ex.Message.Split('\n')[0].Trim() + "): nothing is sent to the Cadastre's site.");
        }

        lock (_gate)
        {
            Last = answer;
            _allowedAt = answer.Allowed ? _now() : null;
        }

        log?.WriteLine(answer.Allowed
            ? $"Cadastre location: allowed ({answer.Country})."
            : "Cadastre refused: " + answer.Reason);
        return answer;
    }

    /// <summary>Throws unless GreekPlot says allowed now.</summary>
    public async Task RequireAllowedAsync(CancellationToken ct)
    {
        var answer = await CheckAsync(ct);
        if (!answer.Allowed) throw new CadastreNotFromGreeceException(answer.Reason ?? NoAnswer);
    }

    /// <summary>An "allowed" answer less than <see cref="FreshFor"/> old (no call), else asks again; throws when refused.</summary>
    public async Task EnsureFreshAsync(CancellationToken ct)
    {
        if (IsFresh()) return;
        await RequireAllowedAsync(ct);
    }

    /// <summary>Throws unless an "allowed" answer less than <see cref="FreshFor"/> old is held (never calls anyone).</summary>
    public void RequireFresh()
    {
        if (!IsFresh()) throw new CadastreNotFromGreeceException(Last is { Allowed: false } refused ? refused.Reason ?? NoAnswer : NoAnswer);
    }

    private bool IsFresh()
    {
        lock (_gate)
        {
            var now = _now();
            return _allowedAt is DateTime at && now >= at && now - at < FreshFor;
        }
    }
}
