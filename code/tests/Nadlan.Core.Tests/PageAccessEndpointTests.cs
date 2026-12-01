using Dapper;
using Nadlan.Core.Security;

namespace Nadlan.Core.Tests;

/// <summary>
/// The real sign-in, then the pages (owner, 2026-11-23: each user lands on the first page their role opens; the sign-in
/// sequence itself must not change). Runs in the analytics app fixture: one app per test run.
/// </summary>
public partial class AnalyticsEndpointTests
{
    /// <summary>A user with this security role (made with no permissions when it doesn't exist), signed in.</summary>
    private async Task<string> SignInWithRoleAsync(string roleCode, params string[] permissions)
    {
        await using var c = await _f.Db!.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO security_role (code, name, description, is_system, sort_order)
            SELECT @roleCode, @roleCode, 'test', 0, 900 WHERE NOT EXISTS (SELECT 1 FROM security_role WHERE code = @roleCode)
            """, new { roleCode });
        foreach (var p in permissions)
        {
            await c.ExecuteAsync("""
                INSERT IGNORE INTO role_permission (security_role_id, permission_id)
                SELECT r.security_role_id, p.permission_id FROM security_role r, permission p WHERE r.code = @roleCode AND p.code = @p
                """, new { roleCode, p });
        }

        var email = $"p{Guid.NewGuid():N}"[..13] + "@example.gr";
        await c.ExecuteAsync("""
            INSERT INTO app_user (email, display_name, security_role_id, password_hash)
            SELECT @email, 'Page tester', security_role_id, @hash FROM security_role WHERE code = @roleCode
            """, new { email, roleCode, hash = PasswordHasher.Hash(AnalyticsAppFixture.Password) });
        return await SignInAsync(email);
    }

    private async Task<(int Status, string? Location)> PageAsync(string path, string? cookie)
    {
        var (status, _, http) = await SendAsync("GET", path, cookie: cookie, csrf: false);
        return (status, http.Response.Headers.Location.ToString() is { Length: > 0 } l ? l : null);
    }

    [Fact]
    public async Task Signed_out_visitors_still_go_to_the_login_page()
    {
        if (_f.Db is null) { return; }

        var (status, location) = await PageAsync("/assets.html", null);
        Assert.Equal(302, status);
        Assert.Equal("/login.html?returnUrl=%2Fassets.html", location);
        Assert.Equal(302, (await PageAsync("/", null)).Status);
        Assert.Equal(200, (await PageAsync("/login.html", null)).Status);
        Assert.Equal(200, (await PageAsync("/password.html", null)).Status);
    }

    [Fact]
    public async Task Admin_and_Data_person_land_on_the_map_and_keep_every_page()
    {
        if (_f.Db is null) { return; }

        foreach (var email in new[] { _f.AdminEmail, _f.DataPersonEmail })
        {
            var cookie = await SignInAsync(email);
            foreach (var path in new[] { "/", "/index.html", "/assets.html", "/work.html", "/admin.html", "/present.html" })
            {
                Assert.True((await PageAsync(path, cookie)).Status == 200, $"{email} {path}");
            }

            var (_, me, _) = await SendAsync("GET", "/api/auth/me", cookie: cookie);
            Assert.Equal("/", me.GetProperty("homeUrl").GetString());
        }
    }

    [Fact]
    public async Task An_Agent_lands_on_the_table_as_today()
    {
        if (_f.Db is null) { return; }

        var agent = await SignInWithRoleAsync("AGENT"); // migration 018: the table only
        Assert.Equal((302, "/assets.html"), await PageAsync("/", agent));
        Assert.Equal((302, "/assets.html"), await PageAsync("/index.html?parcel=12", agent));
        Assert.Equal((302, "/assets.html"), await PageAsync("/work.html", agent));
        Assert.Equal(200, (await PageAsync("/assets.html", agent)).Status);
        Assert.Equal(200, (await PageAsync("/admin.html", agent)).Status); // not a page permission: as before

        var (_, me, _) = await SendAsync("GET", "/api/auth/me", cookie: agent);
        Assert.Equal("/assets.html", me.GetProperty("homeUrl").GetString());
        Assert.Equal(new[] { "table" }, me.GetProperty("pages").EnumerateArray().Select(p => p.GetProperty("key").GetString()).ToArray());
        Assert.Equal(200, (await SendAsync("GET", "/api/asset-table", cookie: agent)).Status); // its APIs as before
    }

    [Fact]
    public async Task Each_role_lands_on_its_first_page_and_one_without_pages_gets_the_message()
    {
        if (_f.Db is null) { return; }

        var work = await SignInWithRoleAsync("T_WORK_ONLY", Permissions.ManageWork);
        Assert.Equal((302, "/work.html"), await PageAsync("/", work));
        Assert.Equal(200, (await PageAsync("/work.html", work)).Status);

        var none = await SignInWithRoleAsync("T_NO_PAGES", Permissions.ViewPrice);
        Assert.Equal(200, (await PageAsync("/", none)).Status); // the map page says "Your role doesn't include the map"
        var (_, me, _) = await SendAsync("GET", "/api/auth/me", cookie: none);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, me.GetProperty("homeUrl").ValueKind);
        Assert.Equal(200, (await SendAsync("GET", "/api/reference", cookie: none)).Status); // not an outside user: APIs as before
    }
}
