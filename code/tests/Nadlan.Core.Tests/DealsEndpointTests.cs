using System.Text.Json;
using Dapper;
using Nadlan.Core.Security;
using Nadlan.Persistence.MySql.Security;

namespace Nadlan.Core.Tests;

/// <summary>
/// Deals and the parties' portal through the real app (owner + Alon, 2026-11-23; AI/Remarks/CodingAgent-Deals-2026-11-23.md):
/// the visibility rule, the fence around portal users, portal links, the deal manager, history. Storage isn't configured
/// here, so a file a party may open answers 503 (storage) and one they may not 404; an upload they may start fails on
/// storage (400) and one they may not start answers 404 / 403.
/// </summary>
public partial class AnalyticsEndpointTests
{
    private sealed record DealScenario(long DealId, string Admin, long AssetId,
        long Buyer, long Seller, long Attorney, long Notary, // party ids
        long BuyerContact, long AttorneyContact,
        string BuyerCookie, string SellerCookie, string AttorneyCookie, string NotaryCookie,
        long BuyerUser, long TaskBuyer, long TaskSellerNotary, long TaskAttorney, long TaskOffice,
        long FileBuyer, long FileSellerNotary, long FileAttorney, long FileOffice, long FileDeal);

    private const string DealPrice = "987654.32";
    private const string DealSecret = "Seller wants it fast - internal";
    private const string TaskSecret = "Do not tell the buyer - internal";

    private async Task<long> ContactAsync(string name, string? email, string? phone = null)
    {
        await using var c = await _f.Db!.OpenAsync();
        return await c.ExecuteScalarAsync<long>("INSERT INTO contact (display_name, email, phone) VALUES (@name, @email, @phone); SELECT LAST_INSERT_ID();",
            new { name, email, phone });
    }

    private async Task<int> ContactRoleIdAsync(string code) => await ScalarAsync<int>("SELECT contact_role_id FROM contact_role WHERE code = @code", new { code });

    private async Task<long> FileAsync(string type, long id, string name, long? uploadedBy = null)
    {
        await using var c = await _f.Db!.OpenAsync();
        return await c.ExecuteScalarAsync<long>("""
            INSERT INTO file_attachment (file_type_id, attached_to_type, attached_to_id, storage_key, original_file_name, mime_type, file_size, upload_status, uploaded_by_user_id)
            SELECT file_type_id, @type, @id, @key, @name, 'application/pdf', 1234, 'Ready', @uploadedBy FROM file_type WHERE code = 'DEAL_DOC';
            SELECT LAST_INSERT_ID();
            """, new { type, id, key = $"dealtask/{id}/{Guid.NewGuid():N}.pdf", name, uploadedBy });
    }

    /// <summary>The party's portal link, then a password set directly (the link itself is the browser's job), then signed in.</summary>
    private async Task<(string Cookie, long UserId, JsonElement Link)> PortalUserAsync(string admin, long dealId, long partyId)
    {
        var (status, link, _) = await SendAsync("POST", $"/api/deals/{dealId}/parties/{partyId}/portal-link", new { }, cookie: admin);
        Assert.True(status == 200, link.ToString());
        var email = link.GetProperty("email").GetString()!;
        await using var c = await _f.Db!.OpenAsync();
        var userId = await c.ExecuteScalarAsync<long>("SELECT user_id FROM app_user WHERE email = @email", new { email });
        await c.ExecuteAsync("UPDATE app_user SET password_hash = @hash WHERE user_id = @userId", new { userId, hash = PasswordHasher.Hash(AnalyticsAppFixture.Password) });
        return (await SignInAsync(email), userId, link);
    }

    private async Task<long> AddPartyAsync(string admin, long dealId, long contactId, string roleCode, decimal? percent = null)
    {
        var (status, body, _) = await SendAsync("POST", $"/api/deals/{dealId}/parties",
            new { contactId, contactRoleId = await ContactRoleIdAsync(roleCode), ownershipPercent = percent }, cookie: admin);
        Assert.True(status == 200, body.ToString());
        return body.GetProperty("dealPartyId").GetInt64();
    }

    private async Task<long> AddTaskAsync(string admin, long dealId, string name, params (string Role, bool Upload)[] roles)
    {
        var list = new List<object>();
        foreach (var (role, upload) in roles)
        {
            list.Add(new { contactRoleId = await ContactRoleIdAsync(role), canUpload = upload });
        }

        var (status, body, _) = await SendAsync("POST", $"/api/deals/{dealId}/tasks",
            new { name, internalNote = TaskSecret, partyNote = "Please sign page 2", roles = list }, cookie: admin);
        Assert.True(status == 200, body.ToString());
        return body.GetProperty("dealTaskId").GetInt64();
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<DealScenario> DealScenarioAsync()
    {
        var admin = await SignInAsync(_f.AdminEmail);
        var t = Tag();
        var (status, created, _) = await SendAsync("POST", "/api/deals", new { assetId = _f.AssetIds[0] }, cookie: admin);
        Assert.True(status == 200, created.ToString());
        var dealId = created.GetProperty("dealId").GetInt64();
        var put = await SendAsync("PUT", $"/api/deals/{dealId}", new
        {
            title = "Deal " + t, dealStatusId = await ScalarAsync<int>("SELECT deal_status_id FROM deal_status WHERE code = 'NEGOTIATION'"),
            internalNotes = DealSecret, price = decimal.Parse(DealPrice, System.Globalization.CultureInfo.InvariantCulture), currencyCode = "EUR",
        }, cookie: admin);
        Assert.Equal(200, put.Status);

        var buyerContact = await ContactAsync("Buyer " + t, $"buyer-{t}@example.gr", "+30 600 000 001");
        var sellerContact = await ContactAsync("Seller " + t, $"seller-{t}@example.gr", "+30 600 000 002");
        var attorneyContact = await ContactAsync("Attorney " + t, $"attorney-{t}@example.gr", "+30 600 000 003");
        var notaryContact = await ContactAsync("Notary " + t, $"notary-{t}@example.gr", "+30 600 000 004");
        var buyer = await AddPartyAsync(admin, dealId, buyerContact, "BUYER");
        var seller = await AddPartyAsync(admin, dealId, sellerContact, "SELLER", 50m);
        var attorney = await AddPartyAsync(admin, dealId, attorneyContact, "ATTORNEY");
        var notary = await AddPartyAsync(admin, dealId, notaryContact, "NOTARY");

        var taskBuyer = await AddTaskAsync(admin, dealId, "Pre-signatures", ("OFFICE", false), ("BUYER", true));
        var taskSellerNotary = await AddTaskAsync(admin, dealId, "Tax clearance", ("OFFICE", false), ("SELLER", false), ("NOTARY", true));
        var taskAttorney = await AddTaskAsync(admin, dealId, "Title check", ("OFFICE", false), ("ATTORNEY", true));
        var taskOffice = await AddTaskAsync(admin, dealId, "Commission invoice", ("OFFICE", false));

        var (buyerCookie, buyerUser, _) = await PortalUserAsync(admin, dealId, buyer);
        var (sellerCookie, _, _) = await PortalUserAsync(admin, dealId, seller);
        var (attorneyCookie, _, _) = await PortalUserAsync(admin, dealId, attorney);
        var (notaryCookie, _, _) = await PortalUserAsync(admin, dealId, notary);

        return new DealScenario(dealId, admin, _f.AssetIds[0], buyer, seller, attorney, notary, buyerContact, attorneyContact,
            buyerCookie, sellerCookie, attorneyCookie, notaryCookie, buyerUser,
            taskBuyer, taskSellerNotary, taskAttorney, taskOffice,
            await FileAsync("DealTask", taskBuyer, "presign.pdf"), await FileAsync("DealTask", taskSellerNotary, "clearance.pdf"),
            await FileAsync("DealTask", taskAttorney, "title.pdf"), await FileAsync("DealTask", taskOffice, "invoice.pdf"),
            await FileAsync("Deal", dealId, "commission-agreement.pdf"));
    }

    private static long[] Ids(JsonElement array, string property) => array.EnumerateArray().Select(x => x.GetProperty(property).GetInt64()).Order().ToArray();

    private async Task<(long[] Tasks, long[] Files)> PortalViewAsync(string cookie, long dealId)
    {
        var (status, body, _) = await SendAsync("GET", $"/api/portal/deals/{dealId}", cookie: cookie);
        Assert.True(status == 200, body.ToString());
        var tasks = body.GetProperty("tasks");
        return (Ids(tasks, "dealTaskId"), tasks.EnumerateArray().SelectMany(x => x.GetProperty("documents").EnumerateArray())
            .Select(d => d.GetProperty("fileAttachmentId").GetInt64()).Order().ToArray());
    }

    [Fact]
    public async Task Deals_each_party_sees_exactly_the_tasks_and_documents_where_one_of_their_roles_is_in_play()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var expected = new Dictionary<string, (string Cookie, long[] Tasks, long[] Files, long[] Uploadable)>
        {
            ["buyer"] = (s.BuyerCookie, new[] { s.TaskBuyer }, new[] { s.FileBuyer }, new[] { s.TaskBuyer }),
            ["seller"] = (s.SellerCookie, new[] { s.TaskSellerNotary }, new[] { s.FileSellerNotary }, Array.Empty<long>()),
            ["attorney"] = (s.AttorneyCookie, new[] { s.TaskAttorney }, new[] { s.FileAttorney }, new[] { s.TaskAttorney }),
            ["notary"] = (s.NotaryCookie, new[] { s.TaskSellerNotary }, new[] { s.FileSellerNotary }, new[] { s.TaskSellerNotary }),
        };
        var allTasks = new[] { s.TaskBuyer, s.TaskSellerNotary, s.TaskAttorney, s.TaskOffice };
        var allFiles = new[] { s.FileBuyer, s.FileSellerNotary, s.FileAttorney, s.FileOffice, s.FileDeal };

        foreach (var (who, e) in expected)
        {
            var (tasks, files) = await PortalViewAsync(e.Cookie, s.DealId);
            Assert.True(e.Tasks.Order().SequenceEqual(tasks), $"{who}: tasks {string.Join(",", tasks)}");
            Assert.True(e.Files.Order().SequenceEqual(files), $"{who}: files {string.Join(",", files)}");

            var (_, list, _) = await SendAsync("GET", "/api/portal/deals", cookie: e.Cookie);
            Assert.Equal(new[] { s.DealId }, Ids(list, "dealId"));

            foreach (var f in allFiles)
            {
                // visible: past every check, then "storage not configured" (503); not visible: not found
                var status = (await SendAsync("GET", $"/api/portal/files/{f}/content", cookie: e.Cookie)).Status;
                Assert.True(status == (e.Files.Contains(f) ? 503 : 404), $"{who}: file {f} answered {status}");
            }

            foreach (var task in allTasks)
            {
                var (status, body, _) = await SendAsync("POST", $"/api/portal/tasks/{task}/uploads", new { fileName = "x.pdf", mimeType = "application/pdf", fileSize = 10 }, cookie: e.Cookie);
                var want = e.Uploadable.Contains(task) ? 400 : e.Tasks.Contains(task) ? 403 : 404;
                Assert.True(status == want, $"{who}: upload to task {task} answered {status} {body}");
                if (want == 400) { Assert.Equal("STORAGE_NOT_CONFIGURED", body.GetProperty("error").GetString()); }
            }
        }

        // Another deal, and one that doesn't exist, are simply not there.
        var other = (await SendAsync("POST", "/api/deals", new { assetId = _f.AssetIds[1] }, cookie: s.Admin)).Body.GetProperty("dealId").GetInt64();
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/deals/{other}", cookie: s.BuyerCookie)).Status);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/deals/{other}/presentation", cookie: s.BuyerCookie)).Status);
        Assert.Equal(404, (await SendAsync("GET", "/api/portal/deals/99999999", cookie: s.BuyerCookie)).Status);
        Assert.Equal(200, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.BuyerCookie)).Status);
    }

    [Fact]
    public async Task Deals_portal_users_reach_their_pages_and_nothing_else()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        Assert.Equal((302, "/portal.html"), await PageAsync("/", s.BuyerCookie));
        foreach (var page in new[] { "/assets.html", "/admin.html", "/present.html", "/work.html", "/deals.html", "/deal.html", "/connect-importer.html" })
        {
            Assert.Equal((302, "/portal.html"), await PageAsync(page, s.AttorneyCookie));
        }

        Assert.Equal(200, (await PageAsync("/portal.html", s.BuyerCookie)).Status);
        Assert.Equal(200, (await PageAsync("/deal-view.html?deal=" + s.DealId, s.BuyerCookie)).Status);

        var (_, me, _) = await SendAsync("GET", "/api/auth/me", cookie: s.BuyerCookie);
        Assert.Equal("/portal.html", me.GetProperty("homeUrl").GetString());
        Assert.Equal("CUSTOMER", me.GetProperty("role").GetString());
        Assert.Equal("LAWYER", (await SendAsync("GET", "/api/auth/me", cookie: s.AttorneyCookie)).Body.GetProperty("role").GetString());

        // Their own Contact (office notes), its history, the deal's files through the Files API, anything else: not found.
        foreach (var path in new[]
                 {
                     $"/api/contacts/{s.BuyerContact}", $"/api/activity?entityType=Contact&entityId={s.BuyerContact}",
                     $"/api/files?attachedToType=DealTask&attachedToId={s.TaskBuyer}", $"/api/files/{s.FileBuyer}/content", "/api/asset-table",
                     "/api/reference", "/api/config/client", $"/api/deals/{s.DealId}", "/api/deals",
                 })
        {
            Assert.True((await SendAsync("GET", path, cookie: s.BuyerCookie)).Status == 404, path);
        }

        Assert.Equal(404, (await SendAsync("POST", "/api/files/uploads", new { attachedToType = "DealTask", attachedToId = s.TaskBuyer, fileTypeId = 1, fileName = "a.pdf", fileSize = 3 }, cookie: s.BuyerCookie)).Status);
        Assert.Equal(204, (await SendAsync("POST", "/api/auth/logout", cookie: s.BuyerCookie)).Status);
    }

    [Fact]
    public async Task Deals_access_follows_the_data_at_once_and_a_removed_partys_uploads_stay()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var buyerUpload = await FileAsync("DealTask", s.TaskBuyer, "signed-by-buyer.pdf", uploadedBy: s.BuyerUser);
        Assert.DoesNotContain(s.TaskAttorney, (await PortalViewAsync(s.BuyerCookie, s.DealId)).Tasks);

        // The office adds Buyer to the attorney's task: the buyer sees it (and its document) at once.
        var (_, deal, _) = await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin);
        var task = deal.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("task").GetProperty("dealTaskId").GetInt64() == s.TaskAttorney);
        var roles = task.GetProperty("roles").EnumerateArray().Select(r => new { contactRoleId = r.GetProperty("contactRoleId").GetInt32(), canUpload = r.GetProperty("canUpload").GetBoolean() }).ToList();
        roles.Add(new { contactRoleId = await ContactRoleIdAsync("BUYER"), canUpload = false });
        var t = task.GetProperty("task");
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskAttorney}", new
        {
            name = t.GetProperty("name").GetString(), dealTaskStatusId = t.GetProperty("dealTaskStatusId").GetInt32(), sortOrder = t.GetProperty("sortOrder").GetInt32(), roles,
        }, cookie: s.Admin)).Status);
        var (tasks, files) = await PortalViewAsync(s.BuyerCookie, s.DealId);
        Assert.Contains(s.TaskAttorney, tasks);
        Assert.Contains(s.FileAttorney, files);
        Assert.Equal(403, (await SendAsync("POST", $"/api/portal/tasks/{s.TaskAttorney}/uploads", new { fileName = "x.pdf", fileSize = 10 }, cookie: s.BuyerCookie)).Status); // seen, no upload spot

        // A party deletes only their own uploads.
        Assert.Equal(403, (await SendAsync("DELETE", $"/api/portal/files/{s.FileBuyer}", cookie: s.BuyerCookie)).Status);
        var own = await SendAsync("DELETE", $"/api/portal/files/{buyerUpload}", cookie: s.BuyerCookie);
        Assert.Equal("STORAGE_NOT_CONFIGURED", own.Body.GetProperty("error").GetString()); // allowed: only the storage is missing here

        // Removed from the deal: everything is gone at once; the files they uploaded stay with the office.
        Assert.Equal(204, (await SendAsync("DELETE", $"/api/deals/{s.DealId}/parties/{s.Buyer}", cookie: s.Admin)).Status);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.BuyerCookie)).Status);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/files/{s.FileBuyer}/content", cookie: s.BuyerCookie)).Status);
        Assert.Equal(0, (await SendAsync("GET", "/api/portal/deals", cookie: s.BuyerCookie)).Body.GetArrayLength());
        var office = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body;
        Assert.Contains(buyerUpload, Ids(office.GetProperty("documents"), "fileAttachmentId"));
    }

    [Fact]
    public async Task Deals_portal_json_never_carries_price_internal_notes_or_other_parties()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        // The Asset has an asking price (and its status shows prices to Admins): none of it may reach the portal.
        await using (var c = await _f.Db.OpenAsync())
        {
            await c.ExecuteAsync("UPDATE asset SET ask_price = 987654.32, currency_code = 'EUR' WHERE asset_id = @id", new { id = s.AssetId });
        }

        var adminView = (await SendAsync("GET", $"/api/presentation?assetIds={s.AssetId}", cookie: s.Admin)).Body.GetRawText();
        Assert.Contains("987654", adminView); // the price is really there for the office
        foreach (var cookie in new[] { s.BuyerCookie, s.SellerCookie, s.AttorneyCookie, s.NotaryCookie })
        {
            foreach (var path in new[] { "/api/portal/deals", $"/api/portal/deals/{s.DealId}", $"/api/portal/deals/{s.DealId}/presentation" })
            {
                var raw = (await SendAsync("GET", path, cookie: cookie)).Body.GetRawText();
                foreach (var banned in new[] { DealPrice, "987654", DealSecret, TaskSecret, "internalNote", "internalNotes", "\"price\"", "askPrice\":9", "@example.gr", "+30 600", "commission-agreement", "uploadedBy" })
                {
                    Assert.False(raw.Contains(banned, StringComparison.OrdinalIgnoreCase), $"{path} contains {banned}: {raw}");
                }
            }
        }

        // The office does see them.
        var office = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetRawText();
        Assert.Contains(DealSecret, office);
        Assert.Contains("987654.32", office);
    }

    [Fact]
    public async Task Deals_portal_links_make_a_portal_only_login_linked_to_the_contact()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        // Again for the same party: the same user, a new link.
        var (status, again, _) = await SendAsync("POST", $"/api/deals/{s.DealId}/parties/{s.Buyer}/portal-link", new { }, cookie: s.Admin);
        Assert.Equal(200, status);
        Assert.False(again.GetProperty("userCreated").GetBoolean());
        Assert.Contains("/password.html?token=", again.GetProperty("link").GetString());
        Assert.Equal(s.BuyerContact, await ScalarAsync<long>("SELECT contact_id FROM app_user WHERE user_id = @id", new { id = s.BuyerUser }));

        var t = Tag();
        var noEmail = await AddPartyAsync(s.Admin, s.DealId, await ContactAsync("No email " + t, null), "ACCOUNTANT");
        var (status2, body2, _) = await SendAsync("POST", $"/api/deals/{s.DealId}/parties/{noEmail}/portal-link", new { }, cookie: s.Admin);
        Assert.Equal(400, status2);
        Assert.Equal("CONTACT_EMAIL_REQUIRED", body2.GetProperty("error").GetString());

        // The email already has a login that isn't this Contact's: stop with a message (an Admin links it).
        var taken = await AddPartyAsync(s.Admin, s.DealId, await ContactAsync("Taken " + t, _f.SalesEmail), "ENGINEER");
        var (status3, body3, _) = await SendAsync("POST", $"/api/deals/{s.DealId}/parties/{taken}/portal-link", new { }, cookie: s.Admin);
        Assert.Equal(400, status3);
        Assert.Equal("USER_EMAIL_EXISTS", body3.GetProperty("error").GetString());

        // A Contact with an office login: no portal link, not even from an Admin - it would set that office password.
        var staffContact = await ContactAsync("Sales person " + t, $"sales-contact-{t}@example.gr");
        await using (var c = await _f.Db.OpenAsync())
        {
            await c.ExecuteAsync("UPDATE app_user SET contact_id = @staffContact WHERE email = @email", new { staffContact, email = _f.SalesEmail });
        }

        var staffParty = await AddPartyAsync(s.Admin, s.DealId, staffContact, "AGENT");
        var (status4, body4, _) = await SendAsync("POST", $"/api/deals/{s.DealId}/parties/{staffParty}/portal-link", new { }, cookie: s.Admin);
        Assert.Equal(400, status4);
        Assert.Equal("USER_IS_STAFF", body4.GetProperty("error").GetString());
        await using (var c = await _f.Db.OpenAsync())
        {
            await c.ExecuteAsync("UPDATE app_user SET contact_id = NULL WHERE email = @email", new { email = _f.SalesEmail });
        }

        // Customers and lawyers: the portal only - and never offered as an agent to share Assets with.
        var portalOnly = await ScalarAsync<long>($"SELECT COUNT(*) FROM app_user u WHERE u.user_id = @id AND {AgentShareSql.IsAgent("u")}", new { id = s.BuyerUser });
        Assert.Equal(0, portalOnly);
        var (_, lists, _) = await SendAsync("GET", "/api/deals/lists", cookie: s.Admin);
        Assert.Equal(new[] { "CUSTOMER", "LAWYER" }, lists.GetProperty("portalRoles").EnumerateArray().Select(r => r.GetProperty("code").GetString()).Order().ToArray());
    }

    [Fact]
    public async Task Deals_need_CREATE_DEALS_and_each_deal_is_its_creators_and_the_Admins()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var sales = await SignInAsync(_f.SalesEmail);
        Assert.Equal(403, (await SendAsync("GET", "/api/deals", cookie: sales)).Status);
        Assert.Equal(403, (await SendAsync("POST", "/api/deals", new { assetId = s.AssetId }, cookie: sales)).Status);
        Assert.Equal((302, "/"), await PageAsync("/deals.html", sales)); // Sales lands on the map

        var dealer = await SignInWithRoleAsync("T_DEALER", Permissions.CreateDeals, Permissions.UseMap, Permissions.ViewAllAssets, Permissions.ViewAllContacts, Permissions.AllAreas);
        var (status, mine, _) = await SendAsync("POST", "/api/deals", new { assetId = s.AssetId, title = "Mine" }, cookie: dealer);
        Assert.True(status == 200, mine.ToString());
        var myDeal = mine.GetProperty("dealId").GetInt64();
        Assert.Equal(200, (await PageAsync("/deal.html?id=" + myDeal, dealer)).Status);

        Assert.Equal(new[] { myDeal }, Ids((await SendAsync("GET", "/api/deals", cookie: dealer)).Body, "dealId"));
        Assert.Equal(404, (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: dealer)).Status); // someone else's deal doesn't exist for them
        Assert.Equal(404, (await SendAsync("PUT", $"/api/deals/{s.DealId}", new { title = "x", dealStatusId = 1 }, cookie: dealer)).Status);
        Assert.Equal(404, (await SendAsync("GET", $"/api/files?attachedToType=DealTask&attachedToId={s.TaskBuyer}", cookie: dealer)).Status);
        Assert.Equal(200, (await SendAsync("GET", $"/api/deals/{myDeal}", cookie: dealer)).Status);

        // The Admin's customer already has a portal login. The dealer may add them to their own deal, but a new password link
        // for that login would hand over the account and the Admin's deal with it: only an Admin (review 2026-11-30).
        var theirCustomer = await AddPartyAsync(dealer, myDeal, s.BuyerContact, "BUYER");
        var (resetStatus, reset, _) = await SendAsync("POST", $"/api/deals/{myDeal}/parties/{theirCustomer}/portal-link", new { }, cookie: dealer);
        Assert.Equal(403, resetStatus);
        Assert.Equal("PORTAL_RESET_ADMIN_ONLY", reset.GetProperty("error").GetString());

        var all = Ids((await SendAsync("GET", "/api/deals", cookie: s.Admin)).Body, "dealId");
        Assert.Contains(myDeal, all);
        Assert.Contains(s.DealId, all);
        Assert.Equal(200, (await SendAsync("GET", $"/api/files?attachedToType=DealTask&attachedToId={s.TaskBuyer}", cookie: s.Admin)).Status);
    }

    [Fact]
    public async Task Deals_seller_suggestions_are_the_legal_owners_not_yet_sellers_and_history_is_for_Admins()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var t = Tag();
        var owner = await ContactAsync("Owner " + t, null);
        await using (var c = await _f.Db.OpenAsync())
        {
            await c.ExecuteAsync("""
                INSERT INTO parcel_legal_owner (parcel_id, contact_id, ownership_percent)
                SELECT ap.parcel_id, @owner, 50 FROM asset_parcel ap WHERE ap.asset_id = @asset
                """, new { owner, asset = s.AssetId });
        }

        var (_, suggestions, _) = await SendAsync("GET", $"/api/deals/{s.DealId}/seller-suggestions", cookie: s.Admin);
        Assert.Contains(suggestions.EnumerateArray(), x => x.GetProperty("contactId").GetInt64() == owner && x.GetProperty("ownershipPercent").GetDecimal() == 50m);
        await AddPartyAsync(s.Admin, s.DealId, owner, "SELLER", 50m);
        Assert.DoesNotContain((await SendAsync("GET", $"/api/deals/{s.DealId}/seller-suggestions", cookie: s.Admin)).Body.EnumerateArray(),
            x => x.GetProperty("contactId").GetInt64() == owner);

        var (status, history, _) = await SendAsync("GET", $"/api/activity?entityType=Deal&entityId={s.DealId}", cookie: s.Admin);
        Assert.Equal(200, status);
        var actions = history.EnumerateArray().Select(a => a.GetProperty("actionType").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "DealCreated", "DealStatusChanged", "DealPartyAdded", "DealTaskAdded", "DealPortalLinkCreated" }, actions);
        var dataPerson = await SignInAsync(_f.DataPersonEmail);
        Assert.Equal(404, (await SendAsync("GET", $"/api/activity?entityType=Deal&entityId={s.DealId}", cookie: dataPerson)).Status);
    }

    [Fact]
    public async Task Deals_a_deleted_tasks_documents_move_to_the_deal_office_only()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        Assert.Contains(s.FileBuyer, (await PortalViewAsync(s.BuyerCookie, s.DealId)).Files);
        Assert.Equal(204, (await SendAsync("DELETE", $"/api/deals/{s.DealId}/tasks/{s.TaskBuyer}", cookie: s.Admin)).Status);

        Assert.Empty((await PortalViewAsync(s.BuyerCookie, s.DealId)).Files);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/files/{s.FileBuyer}/content", cookie: s.BuyerCookie)).Status);
        var doc = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("documents").EnumerateArray()
            .Single(d => d.GetProperty("fileAttachmentId").GetInt64() == s.FileBuyer);
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("dealTaskId").ValueKind);

        // Stage and next handler; a document is moved back onto a task only by the office.
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/documents/{s.FileBuyer}", new { stage = "Final", assignedToDealPartyId = s.Attorney, dealTaskId = s.TaskAttorney }, cookie: s.Admin)).Status);
        var (_, attorney, _) = await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.AttorneyCookie);
        var mine = attorney.GetProperty("assignedToMe").EnumerateArray().Single();
        Assert.Equal(s.FileBuyer, mine.GetProperty("fileAttachmentId").GetInt64());
        Assert.Equal("Final", mine.GetProperty("stage").GetString());
        Assert.Equal(400, (await SendAsync("PUT", $"/api/deals/documents/{s.FileBuyer}", new { stage = "Signed" }, cookie: s.Admin)).Status);
    }

    [Fact]
    public async Task Deals_system_contact_roles_stay_active_and_out_of_the_contact_editor()
    {
        if (_f.Db is null) { return; }

        var admin = await SignInAsync(_f.AdminEmail);
        var (_, reference, _) = await SendAsync("GET", "/api/reference", cookie: admin);
        var codes = reference.GetProperty("contactRoles").EnumerateArray().Select(r => r.GetProperty("code").GetString()).ToList();
        Assert.Contains("NOTARY", codes);
        Assert.DoesNotContain("BUYER", codes);
        Assert.DoesNotContain("OFFICE", codes);

        var buyer = await ContactRoleIdAsync("BUYER");
        var (status, body, _) = await SendAsync("PUT", $"/api/admin/reference/contact-roles/{buyer}", new { name = "Purchaser", isActive = false, sortOrder = 5 }, cookie: admin);
        Assert.Equal(400, status);
        Assert.Equal("REFERENCE_SYSTEM_ROW", body.GetProperty("error").GetString());
        Assert.Equal(204, (await SendAsync("PUT", $"/api/admin/reference/contact-roles/{buyer}", new { name = "Buyer", isActive = true, sortOrder = 5 }, cookie: admin)).Status);
        var rows = (await SendAsync("GET", "/api/admin/reference/deal-statuses", cookie: admin)).Body;
        Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("code").GetString() == "SOLD");
    }
}
