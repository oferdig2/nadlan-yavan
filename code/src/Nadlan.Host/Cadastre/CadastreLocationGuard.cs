using Nadlan.Core.Activity;
using Nadlan.Core.Analytics;
using Nadlan.Core.Cadastre;
using Nadlan.Core.Security;
using Nadlan.Core.Validation;
using Nadlan.Host.Analytics;

namespace Nadlan.Host.Cadastre;

/// <summary>
/// "Only from Greece" (owner, 2026-11-29): places the caller's IP with the server's own GeoLite2 files (IGeoLookup, the same
/// as analytics; behind nginx the real client IP, see AuthRegistration) and checks it against Nadlan:Cadastre:AllowedCountries
/// (absent = GR). Fails closed: no file, an unknown address, a lookup error = refused. No bypass and no development exception.
/// Every refusal is written to the activity log ("Cadastre refused from IL").
/// </summary>
public sealed class CadastreLocationGuard
{
    private readonly IGeoLookup _geo;
    private readonly IConfiguration _config;
    private readonly IActivityLog _activity;
    private readonly ILogger<CadastreLocationGuard> _log;

    public CadastreLocationGuard(IGeoLookup geo, IConfiguration config, IActivityLog activity, ILogger<CadastreLocationGuard> log)
    {
        _geo = geo;
        _config = config;
        _activity = activity;
        _log = log;
    }

    /// <summary>The allowed countries as the setting says now (re-read each time: a changed setting needs no restart).</summary>
    public IReadOnlyList<string> AllowedCountries()
    {
        var section = _config.GetSection(CadastreLocationRule.AllowedCountriesKey);
        if (!section.Exists()) return CadastreLocationRule.DefaultAllowedCountries;
        var children = section.GetChildren().ToList();
        return CadastreLocationRule.ParseAllowed(section.Value, children.Count > 0 ? children.Select(c => c.Value) : null);
    }

    /// <summary>Where this request comes from, and whether that is allowed. Never throws: anything wrong = refused.</summary>
    public CadastreLocation Check(HttpContext http)
    {
        string? country;
        try
        {
            country = _geo.Lookup(AnalyticsEndpoints.ClientIp(http))?.Country;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cadastre location: the address could not be placed; refused.");
            country = null;
        }

        try
        {
            return CadastreLocationRule.Decide(country, AllowedCountries());
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Cadastre location: the setting {Key} could not be read; refused.", CadastreLocationRule.AllowedCountriesKey);
            return new CadastreLocation(country, false, CadastreLocationRule.Message(country));
        }
    }

    /// <summary>A refusal in the activity log (entity CadastreLocation, the user's id): who, from where, what was refused.</summary>
    public async Task RecordRefusalAsync(HttpContext http, UserAccess me, CadastreLocation where, string what, CancellationToken ct)
    {
        var from = where.Country ?? "an unknown place";
        _log.LogWarning("Cadastre refused from {Country}: {What} by user {UserId}.", from, what, me.UserId);
        await _activity.RecordAsync(new ActivityEntry("CadastreLocation", me.UserId, "Refused", $"Cadastre refused from {from}",
            new { what, country = where.Country, ip = AnalyticsEndpoints.ClientIp(http) }) { UserId = me.UserId }, ct);
    }

    /// <summary>403 CADASTRE_ONLY_FROM_GREECE (logged) unless the caller is in an allowed country.</summary>
    public async Task RequireAsync(HttpContext http, UserAccess me, string what, CancellationToken ct)
    {
        var where = Check(http);
        if (where.Allowed) return;
        await RecordRefusalAsync(http, me, where, what, ct);
        throw new ForbiddenException(CadastreLocationRule.RefusedCode, where.Reason ?? CadastreLocationRule.Message(where.Country));
    }
}
