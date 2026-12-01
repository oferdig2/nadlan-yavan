using System.Text.Json;
using Nadlan.Core.Security;

namespace Nadlan.Core.Tests;

/// <summary>
/// Deals V2 through the real app (owner, 2026-11-25): several Assets per deal with a picker, and finer control of what each
/// party sees - hidden tasks, hidden documents, no property. It only ever hides what the V1 rule shows.
/// </summary>
public partial class AnalyticsEndpointTests
{
    private async Task<long> ContactOfPartyAsync(DealScenario s, long partyId)
        => (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("parties").EnumerateArray()
            .Single(p => p.GetProperty("dealPartyId").GetInt64() == partyId).GetProperty("contactId").GetInt64();

    private static long[] AssetIds(JsonElement deal) => deal.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("assetId").GetInt64()).ToArray();

    [Fact]
    public async Task DealsV2_a_deal_holds_several_Assets_picked_by_KAEK_in_order()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var (status, found, _) = await SendAsync("GET", "/api/deals/asset-search?q=AN-HOUSE", cookie: s.Admin);
        Assert.Equal(200, status);
        Assert.Contains(found.EnumerateArray(), a => a.GetProperty("assetId").GetInt64() == _f.AssetIds[1]);

        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/assets", new { assetIds = new[] { _f.AssetIds[0], _f.AssetIds[1] } }, cookie: s.Admin)).Status);
        Assert.Equal(new[] { _f.AssetIds[0], _f.AssetIds[1] }, AssetIds((await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body));
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/assets", new { assetIds = new[] { _f.AssetIds[1], _f.AssetIds[0] } }, cookie: s.Admin)).Status);
        Assert.Equal(new[] { _f.AssetIds[1], _f.AssetIds[0] }, AssetIds((await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body));

        // The parties see both (and both in the 2D / 3D view).
        Assert.Equal(new[] { _f.AssetIds[1], _f.AssetIds[0] }, AssetIds((await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.BuyerCookie)).Body));
        Assert.Equal(2, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.BuyerCookie)).Body.GetProperty("items").GetArrayLength());

        var (empty, body, _) = await SendAsync("PUT", $"/api/deals/{s.DealId}/assets", new { assetIds = Array.Empty<long>() }, cookie: s.Admin);
        Assert.Equal(400, empty);
        Assert.Equal("DEAL_ASSETS_INVALID", body.GetProperty("error").GetString());

        var history = (await SendAsync("GET", $"/api/activity?entityType=Deal&entityId={s.DealId}", cookie: s.Admin)).Body;
        Assert.Contains(history.EnumerateArray(), a => a.GetProperty("actionType").GetString() == "DealAssetsChanged");
    }

    [Fact]
    public async Task DealsV2_the_picker_and_a_new_deal_reach_only_Assets_the_user_can_see()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        // Deals, but no area at all: this user sees no Asset (ALL_AREAS missing, no areas set).
        var blind = await SignInWithRoleAsync("T_DEALER_NO_AREA", Permissions.CreateDeals, Permissions.UseMap, Permissions.ViewAllAssets);
        Assert.Equal(0, (await SendAsync("GET", "/api/deals/asset-search?q=AN-", cookie: blind)).Body.GetArrayLength());
        Assert.Equal(404, (await SendAsync("POST", "/api/deals", new { assetId = _f.AssetIds[0] }, cookie: blind)).Status);
        Assert.Equal(404, (await SendAsync("PUT", $"/api/deals/{s.DealId}/assets", new { assetIds = new[] { _f.AssetIds[0] } }, cookie: blind)).Status);
        Assert.Equal(404, (await SendAsync("GET", "/api/portal/deals/" + s.DealId, cookie: blind)).Status); // not a party, no portal
    }

    [Fact]
    public async Task DealsV2_a_task_hidden_from_one_party_is_gone_for_them_only()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        var notary = await ContactOfPartyAsync(s, s.Notary);
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskSellerNotary}/hidden", new { contactIds = new[] { notary } }, cookie: s.Admin)).Status);
        // Saved again unchanged (the task dialog always saves the list): no second history line.
        async Task<int> VisibilityLines() => (await SendAsync("GET", $"/api/activity?entityType=Deal&entityId={s.DealId}", cookie: s.Admin)).Body.EnumerateArray()
            .Count(x => x.GetProperty("actionType").GetString() == "DealVisibilityChanged");
        var lines = await VisibilityLines();
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskSellerNotary}/hidden", new { contactIds = new[] { notary } }, cookie: s.Admin)).Status);
        Assert.Equal(lines, await VisibilityLines());

        var (tasks, files) = await PortalViewAsync(s.NotaryCookie, s.DealId);
        Assert.DoesNotContain(s.TaskSellerNotary, tasks);
        Assert.DoesNotContain(s.FileSellerNotary, files);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/files/{s.FileSellerNotary}/content", cookie: s.NotaryCookie)).Status);
        Assert.Equal(404, (await SendAsync("POST", $"/api/portal/tasks/{s.TaskSellerNotary}/uploads", new { fileName = "x.pdf", fileSize = 10 }, cookie: s.NotaryCookie)).Status);

        // The seller holds a role in play there too and isn't hidden: unchanged.
        Assert.Contains(s.TaskSellerNotary, (await PortalViewAsync(s.SellerCookie, s.DealId)).Tasks);
        var office = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("tasks").EnumerateArray()
            .Single(t => t.GetProperty("task").GetProperty("dealTaskId").GetInt64() == s.TaskSellerNotary);
        Assert.Equal(new[] { notary }, office.GetProperty("hiddenFrom").EnumerateArray().Select(x => x.GetInt64()).ToArray());

        // Removed from the deal, the office saves the task (its boxes list current parties only), the notary comes back: still hidden.
        Assert.Equal(204, (await SendAsync("DELETE", $"/api/deals/{s.DealId}/parties/{s.Notary}", cookie: s.Admin)).Status);
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskSellerNotary}/hidden", new { contactIds = Array.Empty<long>() }, cookie: s.Admin)).Status);
        await AddPartyAsync(s.Admin, s.DealId, notary, "NOTARY");
        Assert.DoesNotContain(s.TaskSellerNotary, (await PortalViewAsync(s.NotaryCookie, s.DealId)).Tasks);
        var back = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("tasks").EnumerateArray()
            .Single(t => t.GetProperty("task").GetProperty("dealTaskId").GetInt64() == s.TaskSellerNotary);
        Assert.Equal(new[] { notary }, back.GetProperty("hiddenFrom").EnumerateArray().Select(x => x.GetInt64()).ToArray()); // the office sees it again

        // Shown again.
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskSellerNotary}/hidden", new { contactIds = Array.Empty<long>() }, cookie: s.Admin)).Status);
        Assert.Contains(s.TaskSellerNotary, (await PortalViewAsync(s.NotaryCookie, s.DealId)).Tasks);

        // Only parties of this deal.
        var (bad, body, _) = await SendAsync("PUT", $"/api/deals/{s.DealId}/tasks/{s.TaskSellerNotary}/hidden",
            new { contactIds = new[] { await ContactAsync("Stranger " + Tag(), null) } }, cookie: s.Admin);
        Assert.Equal(400, bad);
        Assert.Equal("DEAL_PARTY_INVALID", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task DealsV2_a_document_hidden_from_one_party_leaves_them_its_task()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/documents/{s.FileBuyer}/hidden", new { contactIds = new[] { s.BuyerContact } }, cookie: s.Admin)).Status);
        var (tasks, files) = await PortalViewAsync(s.BuyerCookie, s.DealId);
        Assert.Contains(s.TaskBuyer, tasks);
        Assert.DoesNotContain(s.FileBuyer, files);
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/files/{s.FileBuyer}/content", cookie: s.BuyerCookie)).Status);
        // Assigned to them while hidden: still not shown under "For you".
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/documents/{s.FileBuyer}", new { stage = "Final", assignedToDealPartyId = s.Buyer, dealTaskId = s.TaskBuyer }, cookie: s.Admin)).Status);
        Assert.Equal(0, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.BuyerCookie)).Body.GetProperty("assignedToMe").GetArrayLength());
        var doc = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("documents").EnumerateArray()
            .Single(d => d.GetProperty("fileAttachmentId").GetInt64() == s.FileBuyer);
        Assert.Equal(new[] { s.BuyerContact }, doc.GetProperty("hiddenFrom").EnumerateArray().Select(x => x.GetInt64()).ToArray());
    }

    [Fact]
    public async Task DealsV2_a_party_kept_from_the_property_sees_no_Asset_and_no_map()
    {
        if (_f.Db is null) { return; }

        var s = await DealScenarioAsync();
        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/parties/{s.Attorney}/visibility", new { canSeeAssets = false }, cookie: s.Admin)).Status);

        var attorney = (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.AttorneyCookie)).Body;
        Assert.False(attorney.GetProperty("canSeeAssets").GetBoolean());
        Assert.Equal(0, attorney.GetProperty("assets").GetArrayLength());
        Assert.DoesNotContain("AN-", attorney.GetRawText()); // no KAEK either
        Assert.Contains(s.TaskAttorney, Ids(attorney.GetProperty("tasks"), "dealTaskId")); // their tasks stay
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.AttorneyCookie)).Status);
        Assert.Equal(0, (await SendAsync("GET", "/api/portal/deals", cookie: s.AttorneyCookie)).Body[0].GetProperty("assets").GetInt32());

        Assert.Equal(200, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.BuyerCookie)).Status); // others unchanged
        var party = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("parties").EnumerateArray()
            .Single(p => p.GetProperty("dealPartyId").GetInt64() == s.Attorney);
        Assert.False(party.GetProperty("canSeeAssets").GetBoolean());

        // Not even the title: it names the plot. The deal shows as "Deal 12" to them, on the list too.
        Assert.Equal($"Deal {s.DealId}", attorney.GetProperty("title").GetString());
        var realTitle = (await SendAsync("GET", $"/api/deals/{s.DealId}", cookie: s.Admin)).Body.GetProperty("deal").GetProperty("title").GetString()!;
        Assert.DoesNotContain(realTitle, attorney.GetRawText());
        var list = (await SendAsync("GET", "/api/portal/deals", cookie: s.AttorneyCookie)).Body.GetRawText();
        Assert.DoesNotContain(realTitle, list);
        Assert.Equal(realTitle, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.BuyerCookie)).Body.GetProperty("title").GetString());

        // The same person gets a second role: "off" stays off.
        await AddPartyAsync(s.Admin, s.DealId, s.AttorneyContact, "NOTARY");
        Assert.Equal(0, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.AttorneyCookie)).Body.GetProperty("assets").GetArrayLength());
        Assert.Equal(404, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.AttorneyCookie)).Status);

        Assert.Equal(200, (await SendAsync("PUT", $"/api/deals/{s.DealId}/parties/{s.Attorney}/visibility", new { canSeeAssets = true }, cookie: s.Admin)).Status);
        Assert.Equal(200, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}/presentation", cookie: s.AttorneyCookie)).Status);
        Assert.Equal(realTitle, (await SendAsync("GET", $"/api/portal/deals/{s.DealId}", cookie: s.AttorneyCookie)).Body.GetProperty("title").GetString());
        Assert.Contains(((await SendAsync("GET", $"/api/activity?entityType=Deal&entityId={s.DealId}", cookie: s.Admin)).Body).EnumerateArray(),
            a => a.GetProperty("actionType").GetString() == "DealVisibilityChanged");
    }
}
