using Nadlan.Core.Activity;
using Nadlan.Core.Assets;
using Nadlan.Core.Security;
using Nadlan.Core.Text;
using Nadlan.Core.Validation;

namespace Nadlan.Core.Deals;

/// <summary>The rules of deals, without the database (owner, 2026-11-23; AI/Remarks/CodingAgent-Deals-2026-11-23.md).</summary>
public static class DealRules
{
    /// <summary>Opens the Deals pages: may create deals (and then run the ones they created). Admin has it.</summary>
    public static bool MayCreate(UserAccess u) => u.Has(Permissions.CreateDeals);

    /// <summary>The deal manager: an Admin, or the deal's creator while their role still opens the Deals pages.</summary>
    public static bool MayManage(UserAccess u, Deal deal) => u.IsAdmin || (MayCreate(u) && deal.CreatedByUserId == u.UserId);

    /// <summary>
    /// The visibility rule (the core of deals): a party sees a task - its status and documents - when one of their roles on
    /// this deal is in play on the task. Everything follows the current data: a role added to a task shows it at once.
    /// </summary>
    public static bool TaskVisible(IEnumerable<DealTaskRole> taskRoles, IReadOnlyCollection<int> myRoleIds) => taskRoles.Any(r => myRoleIds.Contains(r.ContactRoleId));

    /// <summary>The party may upload on the task: one of their roles there has an upload spot.</summary>
    public static bool TaskUploadable(IEnumerable<DealTaskRole> taskRoles, IReadOnlyCollection<int> myRoleIds)
        => taskRoles.Any(r => r.CanUpload && myRoleIds.Contains(r.ContactRoleId));

    /// <summary>The security role a party's new login gets by default: buyers and sellers are customers, the others lawyers.</summary>
    public static string DefaultSecurityRole(string partyRoleCode)
        => partyRoleCode is DealRoleCodes.Buyer or DealRoleCodes.Seller or DealRoleCodes.Customer ? DealSecurityRoles.Customer : DealSecurityRoles.Lawyer;

    /// <summary>A role a portal link may give: it opens the deals portal and no office page (so it reaches nothing else).</summary>
    public static bool IsPortalOnly(RoleWithPermissions role)
        => role.Code != SecurityRoles.Admin && AppPages.OutsideOnly(new UserAccess { RoleCode = role.Code, Permissions = role.Permissions.ToHashSet() });
}

/// <summary>A document as a party sees it: no uploader, no notes.</summary>
public sealed record PortalDocumentView(long FileAttachmentId, long DealTaskId, string Name, string MimeType, long FileSize, string Stage,
    DateTime UploadedUtc, bool AssignedToMe, bool UploadedByMe);

public sealed record PortalTaskView(DealTask Task, bool CanUpload, IReadOnlyList<PortalDocumentView> Documents);

/// <summary>
/// One deal as one party sees it: only the tasks where their roles are in play and that aren't hidden from them; the
/// property only when they may see it (CanSeeAssets, migration 034).
/// </summary>
public sealed record PortalDealView(Deal Deal, IReadOnlyList<string> MyRoles, IReadOnlyList<DealAssetRow> Assets, IReadOnlyList<PortalTaskView> Tasks,
    bool CanSeeAssets = true);

public sealed record PortalDealSummary(PortalDealRow Deal, IReadOnlyList<string> MyRoles, int AssetCount, int TaskCount, int DocumentCount, int AssignedToMe);

/// <summary>Everything the deal page shows the office.</summary>
public sealed record DealOfficeView(Deal Deal, IReadOnlyList<DealAssetRow> Assets, IReadOnlyList<DealParty> Parties, IReadOnlyList<DealTask> Tasks,
    IReadOnlyList<DealTaskRole> TaskRoles, IReadOnlyList<DealDocument> Documents, IReadOnlyList<DealHidden> TaskHidden, IReadOnlyList<DealHidden> DocumentHidden);

public sealed record PortalLink(string Token, AppUser User, bool UserCreated);

public sealed class DealService
{
    private const int MaxTitle = 200;
    private const int MaxName = 200;
    private const int MaxGroup = 100;
    private const int MaxReference = 200;
    private const int MaxPartyNotes = 500;
    private const int MaxAssets = 50;

    private readonly IDealStore _store;
    private readonly AccessPolicy _policy;
    private readonly IUserStore _users;
    private readonly AuthService _auth;
    private readonly IActivityLog _activity;
    private readonly IAssetStore? _assets;

    public DealService(IDealStore store, AccessPolicy policy, IUserStore users, AuthService auth, IActivityLog? activity = null, IAssetStore? assets = null)
    {
        _store = store;
        _policy = policy;
        _users = users;
        _auth = auth;
        _activity = activity ?? NullActivityLog.Instance;
        _assets = assets;
    }

    private Task RecordAsync(long dealId, string action, string summary, object? metadata = null, CancellationToken ct = default)
        => _activity.RecordAsync(new ActivityEntry(DealEntity, dealId, action, summary, metadata), ct);

    public const string DealEntity = "Deal";

    // ---- the office ---------------------------------------------------------------------------------------------

    private static void RequireCreate(UserAccess me)
    {
        if (!DealRules.MayCreate(me))
        {
            throw new ForbiddenException("DEALS_FORBIDDEN", "Your role doesn't include deals.");
        }
    }

    /// <summary>The deal, if this user manages it; otherwise "not found" (404-not-403: someone else's deal doesn't exist).</summary>
    public async Task<Deal> RequireManagedAsync(UserAccess me, long dealId, CancellationToken ct = default)
    {
        var deal = await _store.GetAsync(dealId, ct);
        return deal is not null && DealRules.MayManage(me, deal) ? deal : throw new EntityNotFoundException("Deal", dealId);
    }

    /// <summary>Admins see every deal; everyone else with CREATE_DEALS the deals they created.</summary>
    public Task<IReadOnlyList<DealListItem>> ListAsync(UserAccess me, bool? closed, int? statusId, string? text, CancellationToken ct = default)
    {
        RequireCreate(me);
        return _store.ListAsync(me.IsAdmin ? null : me.UserId, closed, statusId, TextNormalize.NullIfBlank(text), ct);
    }

    /// <summary>A deal starts from an Asset the user can see (owner, 2026-11-23); the first open status; managed by its creator.</summary>
    public async Task<long> CreateAsync(UserAccess me, long assetId, string? title, CancellationToken ct = default)
    {
        RequireCreate(me);
        await _policy.RequireAssetViewAsync(me, assetId, ct);
        var status = (await _store.ListStatusesAsync(ct)).Where(s => s.IsActive && !s.IsClosed).OrderBy(s => s.SortOrder).FirstOrDefault()
            ?? throw new DomainValidationException("DEAL_STATUS_MISSING", "There is no open deal status. An Admin adds one in Admin > Deal statuses.");
        var name = TextNormalize.NullIfBlank(title) ?? await DefaultTitleAsync(assetId, ct);
        var id = await _store.CreateAsync(new NewDeal(Cut(name, MaxTitle), status.Id, assetId, me.UserId), ct);
        await RecordAsync(id, ActivityActions.DealCreated, $"Deal created: {name}.", new { assetId }, ct);
        return id;
    }

    private async Task<string> DefaultTitleAsync(long assetId, CancellationToken ct)
    {
        var row = (await _store.DescribeAssetsAsync(new[] { assetId }, ct)).FirstOrDefault();
        var where = row?.OtPlot ?? (row?.Kaek is { } k ? "KAEK " + k : null) ?? $"Asset {assetId}";
        return (row?.PropertyType is { } type ? type + " · " : "") + where;
    }

    public async Task<DealOfficeView> GetAsync(UserAccess me, long dealId, CancellationToken ct = default)
    {
        var deal = await RequireManagedAsync(me, dealId, ct);
        return new DealOfficeView(deal, await _store.ListAssetsAsync(dealId, ct), await _store.ListPartiesAsync(dealId, ct),
            await _store.ListTasksAsync(dealId, ct), await _store.ListTaskRolesAsync(dealId, ct), await _store.ListDocumentsAsync(dealId, ct),
            await _store.ListTaskHiddenAsync(dealId, ct), await _store.ListDocumentHiddenAsync(dealId, ct));
    }

    // ---- Assets (V2: several per deal, owner 2026-11-23 "later we add asset picker") ---------------------------

    /// <summary>The deal's Assets, in this order: 1 to 50; one added must be visible to the manager. Seller suggestions follow them.</summary>
    public async Task SetAssetsAsync(UserAccess me, long dealId, IReadOnlyList<long> assetIds, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var ids = assetIds.Distinct().ToList();
        if (ids.Count is 0 or > MaxAssets)
        {
            throw new DomainValidationException("DEAL_ASSETS_INVALID", $"A deal has 1 to {MaxAssets} Assets.");
        }

        var before = (await _store.ListAssetsAsync(dealId, ct)).Select(a => a.AssetId).ToHashSet();
        var added = ids.Where(id => !before.Contains(id)).ToList();
        foreach (var id in added)
        {
            await _policy.RequireAssetViewAsync(me, id, ct); // only Assets this user can see; one already on the deal may stay
        }

        await _store.SetAssetsAsync(dealId, ids, ct);
        var removed = before.Where(id => !ids.Contains(id)).ToList();
        if (added.Count + removed.Count > 0)
        {
            await RecordAsync(dealId, ActivityActions.DealAssetsChanged,
                "Assets: " + string.Join(", ", added.Select(a => "+" + a).Concat(removed.Select(r => "-" + r))) + ".", new { added, removed }, ct);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex OtPlotText = new(
        @"^\s*(?:OT\s*)?([0-9]+[A-Za-zΑ-Ωα-ω]*)\s*(?:/|\s+plot\s+|\s+)\s*([0-9]+[A-Za-zΑ-Ωα-ω]*)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex OtText = new(@"^\s*(?:OT\s*)?([0-9]+[A-Za-zΑ-Ωα-ω]*)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Assets this user can see, found by OT / plot ("9/83", "OT 9 plot 83"), an OT alone ("OT 9"), else the KAEK ("contains").</summary>
    public async Task<IReadOnlyList<DealAssetCandidate>> SearchAssetsAsync(UserAccess me, string? text, CancellationToken ct = default)
    {
        RequireCreate(me);
        var q = TextNormalize.NullIfBlank(text);
        if (q is null || _assets is null)
        {
            return Array.Empty<DealAssetCandidate>();
        }

        var query = new AssetQuery { Scope = me.Scope, ExcludeBeaches = true, Limit = 200 };
        if (OtPlotText.Match(q) is { Success: true } both)
        {
            query = query with { Ot = both.Groups[1].Value, Plot = both.Groups[2].Value };
        }
        else if (q.Length <= 8 && OtText.Match(q) is { Success: true } ot)
        {
            query = query with { Ot = ot.Groups[1].Value };
        }
        else
        {
            query = query with { RegistryId = q };
        }

        return (await _assets.QueryAsync(query, ct)).GroupBy(a => a.AssetId).Take(20).Select(g =>
        {
            var rows = g.ToList();
            var otPlots = string.Join(", ", rows.Where(a => a.Ot is not null || a.Plot is not null).Select(a => "OT " + (a.Ot ?? "—") + " / Plot " + (a.Plot ?? "—")).Distinct());
            return new DealAssetCandidate(g.Key, rows.Where(a => !a.RegistryIdIsProvisional).Select(a => a.RegistryId).FirstOrDefault(),
                otPlots.Length > 0 ? otPlots : null, rows[0].PropertyTypeName, rows[0].GeographicArea, rows[0].StatusName);
        }).ToList();
    }

    // ---- finer control: what each party sees (V2, migration 034) - it only ever hides --------------------------

    private async Task<DealParty> RequirePartyOfDealAsync(long dealId, long dealPartyId, CancellationToken ct)
        => (await _store.ListPartiesAsync(dealId, ct)).FirstOrDefault(p => p.DealPartyId == dealPartyId) ?? throw new EntityNotFoundException("DealParty", dealPartyId);

    /// <summary>Whether this party (their Contact, every role they hold here) sees the property: the Assets and the 2D / 3D view.</summary>
    public async Task SetPartySeesAssetsAsync(UserAccess me, long dealId, long dealPartyId, bool canSeeAssets, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var party = await RequirePartyOfDealAsync(dealId, dealPartyId, ct);
        await _store.SetCanSeeAssetsAsync(dealId, party.ContactId, canSeeAssets, ct);
        await RecordAsync(dealId, ActivityActions.DealVisibilityChanged, $"{party.ContactName} {(canSeeAssets ? "sees" : "no longer sees")} the property.",
            new { party.ContactId, canSeeAssets }, ct);
    }

    private async Task<List<long>> PartyContactsAsync(long dealId, IReadOnlyList<long> contactIds, CancellationToken ct)
    {
        var onDeal = (await _store.ListPartiesAsync(dealId, ct)).Select(p => p.ContactId).ToHashSet();
        var ids = contactIds.Distinct().ToList();
        return ids.All(onDeal.Contains) ? ids : throw new DomainValidationException("DEAL_PARTY_INVALID", "Hide it only from parties of this deal.");
    }

    private static string Parties(int n) => n == 1 ? "1 party" : $"{n} parties";

    /// <summary>The title a party kept from the property sees: nothing about the plot.</summary>
    public static string NeutralTitle(long dealId) => $"Deal {dealId}";

    /// <summary>
    /// The new list for the current parties, plus what stays hidden from people no longer on the deal: removed and added
    /// again later, they still don't see it (the office's boxes list only current parties - review 2026-11-25).
    /// </summary>
    private static IReadOnlyList<long> KeepHiddenFromFormer(IEnumerable<DealHidden> existing, long itemId, IReadOnlyCollection<long> chosen, ISet<long> onDeal)
        => chosen.Concat(existing.Where(h => h.ItemId == itemId && !onDeal.Contains(h.ContactId)).Select(h => h.ContactId)).Distinct().ToList();

    private static bool SameSet(IEnumerable<DealHidden> existing, long itemId, IReadOnlyList<long> next)
        => existing.Where(h => h.ItemId == itemId).Select(h => h.ContactId).ToHashSet().SetEquals(next);

    private async Task<ISet<long>> PartyContactIdsAsync(long dealId, CancellationToken ct)
        => (await _store.ListPartiesAsync(dealId, ct)).Select(p => p.ContactId).ToHashSet();

    /// <summary>The parties (Contacts) a task is hidden from, even when one of their roles is in play there.</summary>
    public async Task SetTaskHiddenAsync(UserAccess me, long dealId, long dealTaskId, IReadOnlyList<long> contactIds, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var task = await _store.GetTaskAsync(dealTaskId, ct);
        if (task is null || task.DealId != dealId)
        {
            throw new EntityNotFoundException("DealTask", dealTaskId);
        }

        var ids = await PartyContactsAsync(dealId, contactIds, ct);
        var existing = await _store.ListTaskHiddenAsync(dealId, ct);
        var next = KeepHiddenFromFormer(existing, dealTaskId, ids, await PartyContactIdsAsync(dealId, ct));
        if (SameSet(existing, dealTaskId, next))
        {
            return; // the task dialog saves the list every time: no change, no history line (E2E 2026-11-25)
        }

        await _store.SetTaskHiddenAsync(dealTaskId, next, ct);
        await RecordAsync(dealId, ActivityActions.DealVisibilityChanged, $"Task {task.Name}: hidden from {Parties(ids.Count)}.", new { dealTaskId, contactIds = ids }, ct);
    }

    /// <summary>The parties (Contacts) a document is hidden from, even when they see its task.</summary>
    public async Task SetDocumentHiddenAsync(UserAccess me, long fileAttachmentId, IReadOnlyList<long> contactIds, CancellationToken ct = default)
    {
        var doc = await _store.GetDocumentAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
        await RequireManagedAsync(me, doc.DealId, ct);
        var ids = await PartyContactsAsync(doc.DealId, contactIds, ct);
        var existing = await _store.ListDocumentHiddenAsync(doc.DealId, ct);
        var next = KeepHiddenFromFormer(existing, fileAttachmentId, ids, await PartyContactIdsAsync(doc.DealId, ct));
        if (SameSet(existing, fileAttachmentId, next))
        {
            return; // the document dialog saves the list every time: no change, no history line
        }

        await _store.SetDocumentHiddenAsync(fileAttachmentId, next, ct);
        await RecordAsync(doc.DealId, ActivityActions.DealVisibilityChanged, $"{doc.OriginalFileName}: hidden from {Parties(ids.Count)}.", new { fileAttachmentId, contactIds = ids }, ct);
    }

    public async Task UpdateAsync(UserAccess me, long dealId, DealUpdate input, CancellationToken ct = default)
    {
        var deal = await RequireManagedAsync(me, dealId, ct);
        var title = TextNormalize.NullIfBlank(input.Title) ?? throw new DomainValidationException("DEAL_TITLE_REQUIRED", "Enter a title.");
        if (title.Length > MaxTitle)
        {
            throw new DomainValidationException("DEAL_TITLE_TOO_LONG", $"The title can have at most {MaxTitle} characters.");
        }

        var status = (await _store.ListStatusesAsync(ct)).FirstOrDefault(s => s.Id == input.DealStatusId && (s.IsActive || s.Id == deal.DealStatusId))
            ?? throw new DomainValidationException("DEAL_STATUS_INVALID", "Choose a status from the list.");
        if (input.Price is < 0 or > 999_999_999_999m)
        {
            throw new DomainValidationException("DEAL_PRICE_INVALID", "The price must be 0 or more.");
        }

        var currency = TextNormalize.NullIfBlank(input.CurrencyCode)?.ToUpperInvariant() ?? "EUR";
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            throw new DomainValidationException("DEAL_CURRENCY_INVALID", "The currency is a 3-letter code, e.g. EUR.");
        }

        await _store.UpdateAsync(dealId, input with { Title = title, InternalNotes = TextNormalize.NullIfBlank(input.InternalNotes), CurrencyCode = currency }, ct);
        if (status.Id != deal.DealStatusId)
        {
            await RecordAsync(dealId, ActivityActions.DealStatusChanged, $"Status: {deal.StatusName} → {status.Name}.", new { from = deal.DealStatusId, to = status.Id }, ct);
        }

        if (title != deal.Title || input.Price != deal.Price || TextNormalize.NullIfBlank(input.InternalNotes) != deal.InternalNotes || currency != (deal.CurrencyCode ?? "EUR"))
        {
            await RecordAsync(dealId, ActivityActions.DealEdited, "Deal edited.", null, ct);
        }
    }

    // ---- parties ------------------------------------------------------------------------------------------------

    public async Task<long> AddPartyAsync(UserAccess me, long dealId, long contactId, int contactRoleId, decimal? ownershipPercent, string? notes,
        CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        await _policy.RequireContactViewAsync(me, contactId, ct);
        var role = (await _store.ListRolesAsync(ct)).FirstOrDefault(r => r.Id == contactRoleId && r.IsActive && r.Code != DealRoleCodes.Office)
            ?? throw new DomainValidationException("DEAL_ROLE_INVALID", "Choose a role from the list.");
        if (ownershipPercent is <= 0 or > 100)
        {
            throw new DomainValidationException("DEAL_PERCENT_INVALID", "Ownership is a percentage above 0 and at most 100.");
        }

        var note = TextNormalize.NullIfBlank(notes);
        if (note?.Length > MaxPartyNotes)
        {
            throw new DomainValidationException("DEAL_NOTES_TOO_LONG", $"Notes can have at most {MaxPartyNotes} characters.");
        }

        try
        {
            var id = await _store.AddPartyAsync(dealId, new NewDealParty(contactId, role.Id, ownershipPercent, note, me.UserId), ct);
            var name = (await _store.ListPartiesAsync(dealId, ct)).FirstOrDefault(p => p.DealPartyId == id)?.ContactName;
            await RecordAsync(dealId, ActivityActions.DealPartyAdded, $"{role.Name}: {name} added.", new { contactId, contactRoleId }, ct);
            return id;
        }
        catch (DuplicateKeyException)
        {
            throw new DomainValidationException("DEAL_PARTY_EXISTS", $"This contact is already {role.Name} on this deal.");
        }
    }

    /// <summary>The party loses access at once; files they uploaded stay on the deal (owner, 2026-11-23).</summary>
    public async Task RemovePartyAsync(UserAccess me, long dealId, long dealPartyId, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var party = (await _store.ListPartiesAsync(dealId, ct)).FirstOrDefault(p => p.DealPartyId == dealPartyId)
            ?? throw new EntityNotFoundException("DealParty", dealPartyId);
        await _store.RemovePartyAsync(dealId, dealPartyId, ct);
        await RecordAsync(dealId, ActivityActions.DealPartyRemoved, $"{party.RoleName}: {party.ContactName} removed.", new { party.ContactId, party.ContactRoleId }, ct);
    }

    /// <summary>The legal owners of the Parcels of the deal's Assets who aren't Sellers yet, with their share - offered, never added silently.</summary>
    public async Task<IReadOnlyList<SellerSuggestion>> SellerSuggestionsAsync(UserAccess me, long dealId, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        if (!me.Has(Permissions.ViewLegalOwners))
        {
            return Array.Empty<SellerSuggestion>(); // legal owners are hidden from this user anyway
        }

        var sellers = (await _store.ListPartiesAsync(dealId, ct)).Where(p => p.RoleCode == DealRoleCodes.Seller).Select(p => p.ContactId).ToHashSet();
        return (await _store.ListLegalOwnersAsync(dealId, ct)).Where(o => !sellers.Contains(o.ContactId)).ToList();
    }

    /// <summary>
    /// A "choose your password" link for the party: their Contact's email becomes their login. A Contact without a login gets
    /// one with a role that opens only the deals portal; a Contact that has one keeps it.
    /// </summary>
    public async Task<PortalLink> CreatePortalLinkAsync(UserAccess me, long dealId, long dealPartyId, int? securityRoleId, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var party = (await _store.ListPartiesAsync(dealId, ct)).FirstOrDefault(p => p.DealPartyId == dealPartyId)
            ?? throw new EntityNotFoundException("DealParty", dealPartyId);
        if (string.IsNullOrWhiteSpace(party.Email))
        {
            throw new DomainValidationException("CONTACT_EMAIL_REQUIRED", $"Add an email to {party.ContactName} first: it becomes their login.");
        }

        var email = AuthService.NormalizeEmail(party.Email);
        var roles = await _store.ListSecurityRolesAsync(ct);
        var created = false;
        AppUser? user = null;
        if (await _store.UserOfContactAsync(party.ContactId, ct) is long existingId)
        {
            user = await _users.GetAsync(existingId, ct) ?? throw new EntityNotFoundException("User", existingId);
            if (!user.IsActive)
            {
                throw new DomainValidationException("USER_DISABLED", $"{party.ContactName}'s login is disabled. An Admin can enable it in Admin > Users.");
            }

            // A link sets the password, and it travels by WhatsApp: whoever holds it holds the account. So never for an office
            // login - not even by an Admin (review 2026-11-25); an Admin makes that one in Admin > Users.
            var role = roles.FirstOrDefault(r => r.SecurityRoleId == user.SecurityRoleId);
            if (role is null || !DealRules.IsPortalOnly(role))
            {
                throw new DomainValidationException("USER_IS_STAFF",
                    $"{party.ContactName} has an office login: no portal link for it. Their password link is in Admin > Users.");
            }

            // A new password link for a login that already exists hands over the account - with every deal it is a party on,
            // not only this one. So only an Admin (review 2026-11-30: a deal creator could otherwise add someone else's
            // customer to their own deal, reset the password and read the other deal).
            if (!me.IsAdmin)
            {
                throw new ForbiddenException("PORTAL_RESET_ADMIN_ONLY",
                    $"{party.ContactName} already has a login. Only an Admin can send them a new password link.");
            }
        }
        else
        {
            if (await _users.GetByEmailAsync(email, ct) is { } other)
            {
                throw new DomainValidationException("USER_EMAIL_EXISTS",
                    $"{email} already has a GreekPlot login ({other.DisplayName}) that isn't linked to this contact. An Admin can link it to the contact in Admin > Users.");
            }

            var portalRoles = roles.Where(DealRules.IsPortalOnly).ToList();
            var role = securityRoleId is int rid
                ? portalRoles.FirstOrDefault(r => r.SecurityRoleId == rid) ?? throw new DomainValidationException("PORTAL_ROLE_INVALID", "Choose a role that opens only the deals portal.")
                : portalRoles.FirstOrDefault(r => r.Code == DealRules.DefaultSecurityRole(party.RoleCode)) ?? portalRoles.FirstOrDefault()
                  ?? throw new DomainValidationException("PORTAL_ROLE_MISSING", "No role opens only the deals portal. An Admin sets one up in Admin > Roles.");
            try
            {
                var id = await _users.InsertAsync(new AppUser
                {
                    Email = email, DisplayName = Cut(party.ContactName, 100), ContactId = party.ContactId, SecurityRoleId = role.SecurityRoleId, IsActive = true,
                }, me.UserId, ct);
                user = await _users.GetAsync(id, ct) ?? throw new EntityNotFoundException("User", id);
                created = true;
                await _activity.RecordAsync(new ActivityEntry("User", id, ActivityActions.UserCreated, $"Login made for deal party {party.ContactName} ({role.Name}).",
                    new { dealId, role = role.Code }), ct);
            }
            catch (DuplicateKeyException)
            {
                throw new DomainValidationException("USER_EMAIL_EXISTS", $"{email} already has a GreekPlot login. An Admin can link it to the contact in Admin > Users.");
            }
        }

        var token = await _auth.CreateInviteTokenAsync(user.UserId, me.UserId, ct);
        await _activity.RecordAsync(new ActivityEntry("User", user.UserId, ActivityActions.ResetLinkCreated, "Password link made for the deals portal.", new { dealId }), ct);
        await RecordAsync(dealId, ActivityActions.DealPortalLinkCreated, $"Portal link made for {party.ContactName}.", new { party.ContactId, user.UserId, created }, ct);
        return new PortalLink(token, user, created);
    }

    /// <summary>The roles a portal link may give (for the office's choice), the default first for this party.</summary>
    public async Task<IReadOnlyList<RoleWithPermissions>> PortalRolesAsync(CancellationToken ct = default)
        => (await _store.ListSecurityRolesAsync(ct)).Where(DealRules.IsPortalOnly).ToList();

    // ---- tasks --------------------------------------------------------------------------------------------------

    public async Task<int> AddTasksFromTemplatesAsync(UserAccess me, long dealId, IReadOnlyList<int> templateIds, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var ids = templateIds.Distinct().ToList();
        var templates = (await _store.ListTemplatesAsync(ct)).Where(t => ids.Contains(t.DealTaskTemplateId)).ToList();
        if (ids.Count == 0 || templates.Count != ids.Count)
        {
            throw new DomainValidationException("DEAL_TEMPLATE_INVALID", "Choose tasks from the list.");
        }

        var added = await _store.AddTasksFromTemplatesAsync(dealId, ids, await FirstTaskStatusAsync(ct), me.UserId, ct);
        await RecordAsync(dealId, ActivityActions.DealTaskAdded, $"Tasks added: {string.Join(", ", templates.Select(t => t.Name))}.", new { templateIds = ids }, ct);
        return added;
    }

    private async Task<int> FirstTaskStatusAsync(CancellationToken ct)
        => (await _store.ListTaskStatusesAsync(ct)).Where(s => s.IsActive && !s.IsClosed).OrderBy(s => s.SortOrder).Select(s => (int?)s.Id).FirstOrDefault()
           ?? throw new DomainValidationException("DEAL_TASK_STATUS_MISSING", "There is no open task status. An Admin adds one in Admin > Deal task statuses.");

    public async Task<long> AddTaskAsync(UserAccess me, long dealId, DealTaskInput input, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var task = await ValidateTaskAsync(input with { DealTaskStatusId = input.DealTaskStatusId > 0 ? input.DealTaskStatusId : await FirstTaskStatusAsync(ct) }, null, ct);
        var id = await _store.AddTaskAsync(dealId, task, me.UserId, ct);
        await RecordAsync(dealId, ActivityActions.DealTaskAdded, $"Task added: {task.Name}.", new { dealTaskId = id }, ct);
        return id;
    }

    public async Task UpdateTaskAsync(UserAccess me, long dealId, long dealTaskId, DealTaskInput input, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var existing = await _store.GetTaskAsync(dealTaskId, ct);
        if (existing is null || existing.DealId != dealId)
        {
            throw new EntityNotFoundException("DealTask", dealTaskId);
        }

        var task = await ValidateTaskAsync(input, existing, ct);
        await _store.UpdateTaskAsync(dealTaskId, task, ct);
        var status = (await _store.ListTaskStatusesAsync(ct)).First(s => s.Id == task.DealTaskStatusId);
        await RecordAsync(dealId, ActivityActions.DealTaskEdited,
            existing.DealTaskStatusId != task.DealTaskStatusId ? $"Task {task.Name}: {existing.StatusName} → {status.Name}." : $"Task {task.Name} edited.",
            new { dealTaskId }, ct);
    }

    /// <summary>Its documents move to the deal itself (office only): nothing is lost and nothing becomes visible (owner, 2026-11-23).</summary>
    public async Task DeleteTaskAsync(UserAccess me, long dealId, long dealTaskId, CancellationToken ct = default)
    {
        await RequireManagedAsync(me, dealId, ct);
        var task = await _store.GetTaskAsync(dealTaskId, ct);
        if (task is null || task.DealId != dealId || !await _store.DeleteTaskAsync(dealId, dealTaskId, ct))
        {
            throw new EntityNotFoundException("DealTask", dealTaskId);
        }

        await RecordAsync(dealId, ActivityActions.DealTaskRemoved, $"Task removed: {task.Name} (its documents are now on the deal).", new { dealTaskId }, ct);
    }

    private async Task<DealTaskInput> ValidateTaskAsync(DealTaskInput input, DealTask? existing, CancellationToken ct)
    {
        var name = TextNormalize.NullIfBlank(input.Name) ?? throw new DomainValidationException("DEAL_TASK_NAME_REQUIRED", "Enter the task's name.");
        if (name.Length > MaxName)
        {
            throw new DomainValidationException("DEAL_TASK_NAME_TOO_LONG", $"The name can have at most {MaxName} characters.");
        }

        var group = TextNormalize.NullIfBlank(input.GroupName);
        var reference = TextNormalize.NullIfBlank(input.ReferenceText);
        if (group?.Length > MaxGroup || reference?.Length > MaxReference)
        {
            throw new DomainValidationException("DEAL_TASK_TEXT_TOO_LONG", $"The group can have at most {MaxGroup} characters, the reference {MaxReference}.");
        }

        if (!(await _store.ListTaskStatusesAsync(ct)).Any(s => s.Id == input.DealTaskStatusId && (s.IsActive || s.Id == existing?.DealTaskStatusId)))
        {
            throw new DomainValidationException("DEAL_TASK_STATUS_INVALID", "Choose a status from the list.");
        }

        var roles = await _store.ListRolesAsync(ct);
        var inPlay = input.Roles.GroupBy(r => r.ContactRoleId).Select(g => new TaskRoleInput(g.Key, g.Any(r => r.CanUpload))).ToList();
        if (inPlay.Any(r => !roles.Any(x => x.Id == r.ContactRoleId)) || (input.WaitingForRoleId is int w && !roles.Any(x => x.Id == w)))
        {
            throw new DomainValidationException("DEAL_ROLE_INVALID", "Choose roles from the list.");
        }

        return input with
        {
            Name = name, GroupName = group, ReferenceText = reference, Description = TextNormalize.NullIfBlank(input.Description),
            PartyNote = TextNormalize.NullIfBlank(input.PartyNote), InternalNote = TextNormalize.NullIfBlank(input.InternalNote), Roles = inPlay,
        };
    }

    // ---- documents ----------------------------------------------------------------------------------------------

    /// <summary>Stage, next handler, the task it is on (null = the deal itself, office only), and which document it replaces.</summary>
    public async Task UpdateDocumentAsync(UserAccess me, long fileAttachmentId, string? stage, long? assignedToDealPartyId, long? dealTaskId,
        long? replacesFileAttachmentId, CancellationToken ct = default)
    {
        var doc = await _store.GetDocumentAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
        await RequireManagedAsync(me, doc.DealId, ct);
        var normalStage = DealDocumentStages.Normalize(stage) ?? throw new DomainValidationException("DEAL_STAGE_INVALID", "The stage is Draft, Final or Other.");
        if (assignedToDealPartyId is long partyId && !(await _store.ListPartiesAsync(doc.DealId, ct)).Any(p => p.DealPartyId == partyId))
        {
            throw new DomainValidationException("DEAL_PARTY_INVALID", "Assign it to a party of this deal.");
        }

        if (dealTaskId is long taskId && (await _store.GetTaskAsync(taskId, ct))?.DealId != doc.DealId)
        {
            throw new DomainValidationException("DEAL_TASK_INVALID", "Choose a task of this deal.");
        }

        if (replacesFileAttachmentId is long older && (older == fileAttachmentId || (await _store.GetDocumentAsync(older, ct))?.DealId != doc.DealId))
        {
            throw new DomainValidationException("DEAL_VERSION_INVALID", "A new version replaces another document of this deal.");
        }

        await _store.SetDocumentAsync(fileAttachmentId, new DealDocumentUpdate(normalStage, assignedToDealPartyId, replacesFileAttachmentId), ct);
        var moved = dealTaskId != doc.DealTaskId;
        if (moved)
        {
            await _store.MoveDocumentAsync(fileAttachmentId, dealTaskId is null ? Files.FileTargetTypes.Deal : Files.FileTargetTypes.DealTask, dealTaskId ?? doc.DealId, ct);
        }

        if (moved || normalStage != doc.Stage || assignedToDealPartyId != doc.AssignedToDealPartyId || replacesFileAttachmentId != doc.ReplacesFileAttachmentId)
        {
            await RecordAsync(doc.DealId, ActivityActions.DealDocumentEdited, $"{doc.OriginalFileName}: {normalStage}" + (moved ? (dealTaskId is null ? ", moved to the deal" : ", moved to a task") : "") + ".",
                new { fileAttachmentId, stage = normalStage, assignedToDealPartyId, dealTaskId }, ct);
        }
    }

    // ---- templates (Admin) --------------------------------------------------------------------------------------

    public async Task<int> SaveTemplateAsync(UserAccess me, DealTaskTemplate template, CancellationToken ct = default)
    {
        if (!me.Has(Permissions.ManageMetadata))
        {
            throw new ForbiddenException("METADATA_FORBIDDEN", "Only an administrator can change lookup lists.");
        }

        var name = TextNormalize.NullIfBlank(template.Name) ?? throw new DomainValidationException("DEAL_TASK_NAME_REQUIRED", "Enter the task's name.");
        var group = TextNormalize.NullIfBlank(template.GroupName);
        if (name.Length > MaxName || group?.Length > MaxGroup)
        {
            throw new DomainValidationException("DEAL_TASK_TEXT_TOO_LONG", $"The name can have at most {MaxName} characters, the group {MaxGroup}.");
        }

        var roles = await _store.ListRolesAsync(ct);
        var inPlay = template.Roles.GroupBy(r => r.ContactRoleId).Select(g => new TaskRoleInput(g.Key, g.Any(r => r.CanUpload))).ToList();
        if (inPlay.Any(r => !roles.Any(x => x.Id == r.ContactRoleId)))
        {
            throw new DomainValidationException("DEAL_ROLE_INVALID", "Choose roles from the list.");
        }

        if (template.DealTaskTemplateId != 0 && !(await _store.ListTemplatesAsync(ct)).Any(t => t.DealTaskTemplateId == template.DealTaskTemplateId))
        {
            throw new EntityNotFoundException("DealTaskTemplate", template.DealTaskTemplateId);
        }

        return await _store.SaveTemplateAsync(template with { Name = name, GroupName = group, Description = TextNormalize.NullIfBlank(template.Description), Roles = inPlay }, ct);
    }

    // ---- the portal: one party's view ---------------------------------------------------------------------------

    /// <summary>This user's roles on the deal: their Contact must be a party, else the deal doesn't exist for them.</summary>
    private async Task<(Deal Deal, IReadOnlyList<int> Roles, IReadOnlySet<long> MyPartyIds, long ContactId)> RequirePartyAsync(UserAccess me, long dealId, CancellationToken ct)
    {
        if (!me.Has(Permissions.UseDealsPortal) || me.ContactId is not long contactId)
        {
            throw new EntityNotFoundException("Deal", dealId);
        }

        var roles = await _store.RolesOfContactAsync(dealId, contactId, ct);
        var deal = roles.Count > 0 ? await _store.GetAsync(dealId, ct) : null;
        if (deal is null)
        {
            throw new EntityNotFoundException("Deal", dealId);
        }

        var mine = (await _store.ListPartiesAsync(dealId, ct)).Where(p => p.ContactId == contactId).Select(p => p.DealPartyId).ToHashSet();
        return (deal, roles, mine, contactId);
    }

    public async Task<IReadOnlyList<PortalDealSummary>> PortalDealsAsync(UserAccess me, CancellationToken ct = default)
    {
        if (!me.Has(Permissions.UseDealsPortal) || me.ContactId is not long contactId)
        {
            return Array.Empty<PortalDealSummary>();
        }

        var result = new List<PortalDealSummary>();
        foreach (var row in await _store.ListDealsOfContactAsync(contactId, ct))
        {
            var view = await PortalDealAsync(me, row.DealId, ct);
            var docs = view.Tasks.SelectMany(t => t.Documents).ToList();
            result.Add(new PortalDealSummary(row with { Title = view.Deal.Title }, view.MyRoles, view.Assets.Count, view.Tasks.Count, docs.Count, docs.Count(d => d.AssignedToMe)));
        }

        return result;
    }

    public async Task<PortalDealView> PortalDealAsync(UserAccess me, long dealId, CancellationToken ct = default)
    {
        var (deal, roles, mine, contactId) = await RequirePartyAsync(me, dealId, ct);
        var parties = await _store.ListPartiesAsync(dealId, ct);
        var hiddenTasks = (await _store.ListTaskHiddenAsync(dealId, ct)).Where(h => h.ContactId == contactId).Select(h => h.ItemId).ToHashSet();
        var hiddenDocs = (await _store.ListDocumentHiddenAsync(dealId, ct)).Where(h => h.ContactId == contactId).Select(h => h.ItemId).ToHashSet();
        var taskRoles = (await _store.ListTaskRolesAsync(dealId, ct)).ToLookup(r => r.DealTaskId);
        var documents = (await _store.ListDocumentsAsync(dealId, ct)).Where(d => d.DealTaskId is not null && !hiddenDocs.Contains(d.FileAttachmentId))
            .ToLookup(d => d.DealTaskId!.Value);
        var tasks = (await _store.ListTasksAsync(dealId, ct))
            .Where(t => DealRules.TaskVisible(taskRoles[t.DealTaskId], roles) && !hiddenTasks.Contains(t.DealTaskId))
            .Select(t => new PortalTaskView(t, DealRules.TaskUploadable(taskRoles[t.DealTaskId], roles),
                documents[t.DealTaskId].Select(d => new PortalDocumentView(d.FileAttachmentId, t.DealTaskId, d.OriginalFileName, d.MimeType, d.FileSize, d.Stage,
                    d.UploadedUtc, d.AssignedToDealPartyId is long a && mine.Contains(a), d.UploadedByUserId == me.UserId)).ToList()))
            .ToList();
        var roleNames = (await _store.ListRolesAsync(ct)).Where(r => roles.Contains(r.Id)).Select(r => r.Name).ToList();
        // Every role row of the person must allow it (one "off" wins), and without the property the title doesn't give it
        // away either: a new deal's title is its plot ("Plot · OT 9 / Plot 83") - review 2026-11-25.
        var seesAssets = parties.Where(p => p.ContactId == contactId).All(p => p.CanSeeAssets);
        var shown = seesAssets ? deal : deal with { Title = NeutralTitle(deal.DealId) };
        return new PortalDealView(shown, roleNames, seesAssets ? await _store.ListAssetsAsync(dealId, ct) : Array.Empty<DealAssetRow>(), tasks, seesAssets);
    }

    /// <summary>A document this party may open: Ready, on a task where one of their roles is in play. Else "not found".</summary>
    public async Task<DealDocument> RequirePortalDocumentAsync(UserAccess me, long fileAttachmentId, CancellationToken ct = default)
    {
        var doc = await _store.GetDocumentAsync(fileAttachmentId, ct);
        if (doc?.DealTaskId is not long taskId)
        {
            throw new EntityNotFoundException("File", fileAttachmentId); // a deal's own documents are office only
        }

        try
        {
            var (_, roles, _, contactId) = await RequirePartyAsync(me, doc.DealId, ct);
            if (DealRules.TaskVisible((await _store.ListTaskRolesAsync(doc.DealId, ct)).Where(r => r.DealTaskId == taskId), roles)
                && !(await _store.ListTaskHiddenAsync(doc.DealId, ct)).Contains(new DealHidden(taskId, contactId))
                && !(await _store.ListDocumentHiddenAsync(doc.DealId, ct)).Contains(new DealHidden(fileAttachmentId, contactId)))
            {
                return doc;
            }
        }
        catch (EntityNotFoundException)
        {
            // not a party (any more): the same answer as any other file
        }

        throw new EntityNotFoundException("File", fileAttachmentId);
    }

    /// <summary>The task, if this party may upload there (one of their roles in play with an upload spot). Else "not found".</summary>
    public async Task<DealTask> RequirePortalUploadAsync(UserAccess me, long dealTaskId, CancellationToken ct = default)
    {
        var task = await _store.GetTaskAsync(dealTaskId, ct) ?? throw new EntityNotFoundException("DealTask", dealTaskId);
        try
        {
            var (_, roles, _, contactId) = await RequirePartyAsync(me, task.DealId, ct);
            var taskRoles = (await _store.ListTaskRolesAsync(task.DealId, ct)).Where(r => r.DealTaskId == dealTaskId).ToList();
            if ((await _store.ListTaskHiddenAsync(task.DealId, ct)).Contains(new DealHidden(dealTaskId, contactId)))
            {
                throw new EntityNotFoundException("DealTask", dealTaskId); // hidden from this party: as if it didn't exist
            }

            if (DealRules.TaskUploadable(taskRoles, roles))
            {
                return task;
            }

            if (DealRules.TaskVisible(taskRoles, roles))
            {
                throw new ForbiddenException("DEAL_UPLOAD_FORBIDDEN", "This task has no upload spot for you. Ask the office.");
            }
        }
        catch (EntityNotFoundException)
        {
            // not a party: as if the task didn't exist
        }

        throw new EntityNotFoundException("DealTask", dealTaskId);
    }

    /// <summary>A party deletes only what they uploaded themselves (owner, 2026-11-23: the uploader or the deal manager).</summary>
    public async Task<DealDocument> RequirePortalDeleteAsync(UserAccess me, long fileAttachmentId, CancellationToken ct = default)
    {
        var doc = await RequirePortalDocumentAsync(me, fileAttachmentId, ct);
        return doc.UploadedByUserId == me.UserId
            ? doc
            : throw new ForbiddenException("FILE_NOT_YOURS", "You may delete only the files you uploaded. Ask the office for other changes.");
    }

    public Task RecordPortalAsync(long dealId, string action, string summary, object? metadata = null, CancellationToken ct = default)
        => RecordAsync(dealId, action, summary, metadata, ct);

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();
}
