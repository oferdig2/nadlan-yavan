namespace Nadlan.Core.Security;

/// <summary>
/// A page of the app and the permissions that open it (any one of them). <see cref="Outside"/> pages are for people outside
/// the office (e.g. deal parties): a user whose role opens only outside pages reaches nothing else, not even an API call.
/// </summary>
public sealed record AppPage(string Key, string Name, string Url, IReadOnlyList<string> Paths, IReadOnlyList<string> AnyOf,
    IReadOnlyList<string>? ApiPrefixes = null, bool Outside = false)
{
    public bool MayOpen(UserAccess u) => u.HasAny(AnyOf.ToArray());
}

/// <summary>
/// One sign-in for every kind of user; the role's page permissions decide which pages they may open and where they land
/// (owner, 2026-11-23: Admins the map, Agents the table, later contractors, leads and deal parties their own pages).
/// The landing page is the first page of <see cref="All"/> the user may open. Every sign-in path ends at "/", and the
/// server sends whoever may not open the map on to their landing page - the sign-in sequence itself doesn't change.
/// </summary>
public static class AppPages
{
    public static readonly AppPage Map = new("map", "Map", "/", new[] { "/", "/index.html" }, new[] { Permissions.UseMap });
    public static readonly AppPage Table = new("table", "Asset table", "/assets.html", new[] { "/assets.html" }, new[] { Permissions.UseAssetTable });
    public static readonly AppPage Work = new("work", "Work requests", "/work.html", new[] { "/work.html" }, new[] { Permissions.ManageWork });
    public static readonly AppPage Analytics = new("analytics", "Analytics", "/analytics.html", new[] { "/analytics.html" }, new[] { Permissions.ViewAnalyticsPage });

    /// <summary>The office's deals: the list and one deal (migration 031).</summary>
    public static readonly AppPage Deals = new("deals", "Deals", "/deals.html", new[] { "/deals.html", "/deal.html" }, new[] { Permissions.CreateDeals });

    /// <summary>
    /// The deals portal for the parties (owner, 2026-11-23): their deals, with the 2D / 3D view of the deal's Assets.
    /// Customers and lawyers have only this page, so they reach nothing else - no other page, no other API.
    /// </summary>
    public static readonly AppPage Portal = new("portal", "My deals", "/portal.html", new[] { "/portal.html", "/deal-view.html" },
        new[] { Permissions.UseDealsPortal }, ApiPrefixes: new[] { "/api/portal" }, Outside: true);

    /// <summary>In landing order. The same permissions the pages' own scripts check, so nobody's access changes.</summary>
    public static readonly IReadOnlyList<AppPage> All = new[] { Map, Table, Work, Analytics, Deals, Portal };

    /// <summary>The page at this path (e.g. "/index.html"), or null for pages not governed by a page permission.</summary>
    public static AppPage? ForPath(string? path, IReadOnlyList<AppPage>? pages = null)
        => (pages ?? All).FirstOrDefault(p => p.Paths.Contains(path ?? "", StringComparer.OrdinalIgnoreCase));

    /// <summary>The user's landing page: the first page they may open; null when their role opens none.</summary>
    public static AppPage? Home(UserAccess u, IReadOnlyList<AppPage>? pages = null) => (pages ?? All).FirstOrDefault(p => p.MayOpen(u));

    /// <summary>The pages this user may open, in landing order.</summary>
    public static IReadOnlyList<AppPage> Open(UserAccess u, IReadOnlyList<AppPage>? pages = null) => (pages ?? All).Where(p => p.MayOpen(u)).ToList();

    /// <summary>The role opens outside pages only (never an Admin): such a user reaches their pages and nothing else.</summary>
    public static bool OutsideOnly(UserAccess u, IReadOnlyList<AppPage>? pages = null)
    {
        var open = Open(u, pages);
        return !u.IsAdmin && open.Count > 0 && open.All(p => p.Outside);
    }

    /// <summary>
    /// Where a signed-in user asking for this protected page goes instead, or null to serve it:
    /// - a page they may open, or any other page for office users: served, as before;
    /// - a page they may not open: their landing page (no landing page at all: served, the page says why it is empty);
    /// - outside-only users: anything but their own pages sends them to their landing page.
    /// </summary>
    public static string? RedirectFor(UserAccess u, string? path, IReadOnlyList<AppPage>? pages = null)
    {
        var page = ForPath(path, pages);
        if (page is not null && page.MayOpen(u))
        {
            return null;
        }

        if (page is null && !OutsideOnly(u, pages))
        {
            return null;
        }

        return Home(u, pages)?.Url;
    }

    /// <summary>
    /// The API calls an outside-only user may make: signing in and out, and their own pages' APIs. Office users: every
    /// call, each one checking its own permissions as before.
    /// </summary>
    public static bool ApiAllowed(UserAccess u, string? path, IReadOnlyList<AppPage>? pages = null)
    {
        if (!OutsideOnly(u, pages))
        {
            return true;
        }

        var p = path ?? "";
        return IsUnder(p, "/api/auth") || Open(u, pages).Any(page => (page.ApiPrefixes ?? Array.Empty<string>()).Any(prefix => IsUnder(p, prefix)));
    }

    private static bool IsUnder(string path, string prefix)
        => path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
}
