namespace Nadlan.Core.Cadastre;

// Owner's rule of 2026-11-29 (brief AI/Remarks/CodingAgent-KtimaRecordsV2-Fixes-2026-11-29.md §1): the Cadastre's documents
// site (ktimatologio.gov.gr, the lawyer service, its records and extracts) is used only from the PC in Greece, enforced in code
// so it can't be switched on from Israel by mistake. GreekPlot's server is the source of truth: it places the caller's IP with
// its own GeoLite2 files. Fail closed: an unknown country, no GeoLite2 file or a failed lookup is a refusal. No bypass flag.

/// <summary>Where the caller is, and whether the Cadastre's documents site may be used from there.</summary>
/// <param name="Country">ISO code from the caller's IP (GeoLite2), or null when unknown.</param>
/// <param name="Reason">Why not, in a sentence for the panel; null when allowed.</param>
public sealed record CadastreLocation(string? Country, bool Allowed, string? Reason);

public static class CadastreLocationRule
{
    public const string RefusedCode = "CADASTRE_ONLY_FROM_GREECE";

    /// <summary>The setting's name in app_config; absent = <see cref="DefaultAllowedCountries"/>.</summary>
    public const string AllowedCountriesKey = "Nadlan:Cadastre:AllowedCountries";

    public static readonly IReadOnlyList<string> DefaultAllowedCountries = new[] { "GR" };

    /// <summary>
    /// Allowed only when the country is known and in <paramref name="allowedCountries"/> (ISO codes, any case). An empty list
    /// allows nothing.
    /// </summary>
    public static CadastreLocation Decide(string? country, IEnumerable<string>? allowedCountries)
    {
        var c = string.IsNullOrWhiteSpace(country) ? null : country.Trim().ToUpperInvariant();
        var allowed = (allowedCountries ?? Array.Empty<string>())
            .Select(a => a?.Trim().ToUpperInvariant()).Where(a => a is { Length: 2 }).ToHashSet(StringComparer.Ordinal);
        return c is not null && allowed.Contains(c) ? new CadastreLocation(c, true, null) : new CadastreLocation(c, false, Message(c));
    }

    /// <summary>"This must run from the PC in Greece; this connection is from IL."</summary>
    public static string Message(string? country) =>
        "This must run from the PC in Greece; this connection is from " + (country ?? "an unknown place (the server could not place its address)") + ".";

    /// <summary>The setting's value: "GR", "GR,CY", or a JSON list; null (absent) = the default.</summary>
    public static IReadOnlyList<string> ParseAllowed(string? single, IEnumerable<string?>? list)
    {
        if (single is null && list is null) return DefaultAllowedCountries;
        var values = list is not null ? list : new[] { single };
        return values.SelectMany(v => (v ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            .Select(v => v.Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
    }
}
