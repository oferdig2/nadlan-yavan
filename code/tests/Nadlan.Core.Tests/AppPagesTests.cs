using Nadlan.Core.Security;

namespace Nadlan.Core.Tests;

/// <summary>Which pages a role opens and where its users land (owner, 2026-11-23: one sign-in, the role picks the page).</summary>
public class AppPagesTests
{
    private static UserAccess User(params string[] permissions) => new() { UserId = 7, RoleCode = "TEST", Permissions = new HashSet<string>(permissions) };

    private static readonly UserAccess Admin = new() { UserId = 1, RoleCode = SecurityRoles.Admin };

    // A page for people outside the office, as deal parties will get one.
    private static readonly AppPage Portal = new("portal", "Portal", "/portal.html", new[] { "/portal.html" }, new[] { "USE_PORTAL" },
        new[] { "/api/portal" }, Outside: true);

    private static readonly IReadOnlyList<AppPage> WithPortal = AppPages.All.Append(Portal).ToList();

    [Fact]
    public void Landing_page_is_the_first_page_the_role_opens()
    {
        Assert.Equal("/", AppPages.Home(Admin)!.Url);
        Assert.Equal("/", AppPages.Home(User(Permissions.UseMap, Permissions.UseAssetTable))!.Url); // Data person, Sales, ...
        Assert.Equal("/assets.html", AppPages.Home(User(Permissions.UseAssetTable))!.Url); // Agent, as today
        Assert.Equal("/work.html", AppPages.Home(User(Permissions.ManageWork))!.Url);
        Assert.Null(AppPages.Home(User(Permissions.ViewPrice))); // no page at all
        Assert.Equal("/portal.html", AppPages.Home(User("USE_PORTAL"), WithPortal)!.Url);
    }

    [Theory]
    [InlineData("/index.html")]
    [InlineData("/")]
    [InlineData("/assets.html")]
    [InlineData("/admin.html")]
    [InlineData("/present.html")]
    [InlineData("/work.html")]
    public void Admin_opens_every_page(string path) => Assert.Null(AppPages.RedirectFor(Admin, path, WithPortal));

    [Fact]
    public void Office_users_keep_every_page_they_have_today()
    {
        var dataPerson = User(Permissions.UseMap, Permissions.UseAssetTable, Permissions.AllAreas, Permissions.ManageWork, Permissions.SharePresentation);
        foreach (var path in new[] { "/index.html", "/assets.html", "/work.html", "/admin.html", "/present.html", "/connect-importer.html" })
        {
            Assert.Null(AppPages.RedirectFor(dataPerson, path));
        }

        // Pages without a page permission stay as they are for an Agent too (each checks its own permissions).
        var agent = User(Permissions.UseAssetTable, Permissions.CreateAsset);
        Assert.Null(AppPages.RedirectFor(agent, "/assets.html"));
        Assert.Null(AppPages.RedirectFor(agent, "/admin.html"));
        Assert.Null(AppPages.RedirectFor(agent, "/present.html"));
    }

    [Fact]
    public void A_page_the_role_does_not_open_leads_to_the_landing_page()
    {
        var agent = User(Permissions.UseAssetTable);
        Assert.Equal("/assets.html", AppPages.RedirectFor(agent, "/index.html"));
        Assert.Equal("/assets.html", AppPages.RedirectFor(agent, "/work.html"));
        Assert.Equal("/assets.html", AppPages.RedirectFor(agent, "/analytics.html"));
        Assert.Equal("/", AppPages.RedirectFor(User(Permissions.UseMap), "/assets.html"));
        Assert.Equal("/", AppPages.RedirectFor(User(Permissions.UseMap), "/portal.html", WithPortal));
    }

    [Fact]
    public void A_role_with_no_page_still_gets_the_page_which_says_why_it_is_empty()
    {
        var none = User(Permissions.ViewPrice);
        Assert.Null(AppPages.RedirectFor(none, "/index.html"));
        Assert.Null(AppPages.RedirectFor(none, "/assets.html"));
        Assert.True(AppPages.ApiAllowed(none, "/api/assets")); // not an outside user: each API checks its own permissions
    }

    [Fact]
    public void Outside_users_reach_only_their_pages_and_their_apis()
    {
        var party = User("USE_PORTAL", Permissions.ViewPrice);
        Assert.True(AppPages.OutsideOnly(party, WithPortal));
        Assert.Null(AppPages.RedirectFor(party, "/portal.html", WithPortal));
        foreach (var path in new[] { "/index.html", "/assets.html", "/admin.html", "/present.html", "/work.html", "/connect-importer.html" })
        {
            Assert.Equal("/portal.html", AppPages.RedirectFor(party, path, WithPortal));
        }

        Assert.True(AppPages.ApiAllowed(party, "/api/auth/me", WithPortal));
        Assert.True(AppPages.ApiAllowed(party, "/api/auth/logout", WithPortal));
        Assert.True(AppPages.ApiAllowed(party, "/api/portal", WithPortal));
        Assert.True(AppPages.ApiAllowed(party, "/api/portal/deals/4", WithPortal));
        Assert.False(AppPages.ApiAllowed(party, "/api/portalx", WithPortal));
        Assert.False(AppPages.ApiAllowed(party, "/api/contacts/3", WithPortal));
        Assert.False(AppPages.ApiAllowed(party, "/api/files", WithPortal));
        Assert.False(AppPages.ApiAllowed(party, "/api/activity", WithPortal));
        Assert.False(AppPages.ApiAllowed(party, "/api/authx", WithPortal));
    }

    [Fact]
    public void An_office_user_who_also_has_the_outside_page_stays_an_office_user()
    {
        var both = User(Permissions.UseMap, "USE_PORTAL");
        Assert.False(AppPages.OutsideOnly(both, WithPortal));
        Assert.Null(AppPages.RedirectFor(both, "/portal.html", WithPortal));
        Assert.Null(AppPages.RedirectFor(both, "/admin.html", WithPortal));
        Assert.True(AppPages.ApiAllowed(both, "/api/contacts/3", WithPortal));
        Assert.Equal("/", AppPages.Home(both, WithPortal)!.Url);

        Assert.False(AppPages.OutsideOnly(Admin, WithPortal));
        Assert.True(AppPages.ApiAllowed(Admin, "/api/contacts/3", WithPortal));
    }
}
