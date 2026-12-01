namespace Nadlan.Core.Deals;

/// <summary>Contact roles the deals module knows by code (migration 034). Buyer, Seller and Office are system rows.</summary>
public static class DealRoleCodes
{
    public const string Buyer = "BUYER";
    public const string Seller = "SELLER";
    public const string Office = "OFFICE";
    public const string Customer = "CUSTOMER";
}

/// <summary>The security roles a portal link gives a new user (migration 034: the deals portal only, for now).</summary>
public static class DealSecurityRoles
{
    public const string Customer = "CUSTOMER";
    public const string Lawyer = "LAWYER";
}

public static class DealDocumentStages
{
    public const string Draft = "Draft";
    public const string Final = "Final";
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = new[] { Draft, Final, Other };

    public static string? Normalize(string? value) => All.FirstOrDefault(s => string.Equals(s, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record Deal
{
    public long DealId { get; init; }
    public string Title { get; init; } = "";
    public int DealStatusId { get; init; }
    public string StatusCode { get; init; } = "";
    public string StatusName { get; init; } = "";
    public string StatusColor { get; init; } = "";
    public bool StatusIsClosed { get; init; }
    public string? InternalNotes { get; init; }
    public decimal? Price { get; init; }
    public string? CurrencyCode { get; init; }
    public long? CreatedByUserId { get; init; }
    public string? CreatedByName { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public DateTime? ClosedUtc { get; init; }
}

public sealed record DealListItem
{
    public long DealId { get; init; }
    public string Title { get; init; } = "";
    public int DealStatusId { get; init; }
    public string StatusName { get; init; } = "";
    public string StatusColor { get; init; } = "";
    public bool StatusIsClosed { get; init; }
    public int AssetCount { get; init; }
    public string? Buyers { get; init; }
    public string? Sellers { get; init; }
    public int OpenTasks { get; init; }
    public long? CreatedByUserId { get; init; }
    public string? CreatedByName { get; init; }
    public DateTime UpdatedUtc { get; init; }
}

/// <summary>An Asset of a deal as a party may read it: what it is and where - no price, owners or people.</summary>
public sealed record DealAssetRow
{
    public long AssetId { get; init; }
    public int SortOrder { get; init; }
    public string? PropertyType { get; init; }
    public string? Area { get; init; }
    public string? Kaek { get; init; }
    public string? OtPlot { get; init; }
    public decimal? PlotSqm { get; init; }
    public decimal? HouseSqm { get; init; }
}

public sealed record DealParty
{
    public long DealPartyId { get; init; }
    public long DealId { get; init; }
    public long ContactId { get; init; }
    public string ContactName { get; init; } = "";
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public int ContactRoleId { get; init; }
    public string RoleCode { get; init; } = "";
    public string RoleName { get; init; } = "";
    public decimal? OwnershipPercent { get; init; }
    public string? Notes { get; init; }

    /// <summary>Sees the property in the portal: the deal's Assets and the 2D / 3D view (migration 035; per Contact on the deal).</summary>
    public bool CanSeeAssets { get; init; } = true;

    // The Contact's GreekPlot login, if it has one.
    public long? UserId { get; init; }
    public string? UserRoleName { get; init; }
    public bool? UserIsActive { get; init; }
    public DateTime? LastLoginUtc { get; init; }
}

public sealed record DealTask
{
    public long DealTaskId { get; init; }
    public long DealId { get; init; }
    public int? DealTaskTemplateId { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string? GroupName { get; init; }
    public int SortOrder { get; init; }
    public int DealTaskStatusId { get; init; }
    public string StatusName { get; init; } = "";
    public string StatusColor { get; init; } = "";
    public bool StatusIsClosed { get; init; }
    public int? WaitingForRoleId { get; init; }
    public string? WaitingForRoleName { get; init; }
    public string? ReferenceText { get; init; }
    public string? PartyNote { get; init; }
    public string? InternalNote { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public DateTime? DoneUtc { get; init; }

    /// <summary>When the status last changed (set on create, and by an update that changes the status).</summary>
    public DateTime StatusUtc { get; init; }
}

public sealed record DealTaskRole
{
    public long DealTaskId { get; init; }
    public int ContactRoleId { get; init; }
    public string RoleCode { get; init; } = "";
    public string RoleName { get; init; } = "";
    public bool CanUpload { get; init; }
}

/// <summary>A Ready file on the deal itself (office only) or on one of its tasks, with what the deal adds to it.</summary>
public sealed record DealDocument
{
    public long FileAttachmentId { get; init; }
    public long DealId { get; init; }
    public string AttachedToType { get; init; } = "";
    public long AttachedToId { get; init; }
    public string OriginalFileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public long FileSize { get; init; }
    public DateTime UploadedUtc { get; init; }
    public long? UploadedByUserId { get; init; }
    public string? UploadedByName { get; init; }
    public string Stage { get; init; } = DealDocumentStages.Draft;
    public long? AssignedToDealPartyId { get; init; }
    public long? ReplacesFileAttachmentId { get; init; }

    /// <summary>The task the document is on; null = on the deal itself (office only).</summary>
    public long? DealTaskId => AttachedToType == Files.FileTargetTypes.DealTask ? AttachedToId : null;
}

/// <summary>A task or document (ItemId) hidden from one party's Contact (migration 035).</summary>
public sealed record DealHidden(long ItemId, long ContactId);

/// <summary>An Asset the deal manager may add: found by KAEK or OT / plot.</summary>
public sealed record DealAssetCandidate(long AssetId, string? Kaek, string? OtPlot, string? PropertyType, string? Area, string? StatusName);

public sealed record DealStatusItem(int Id, string Code, string Name, string Color, bool IsClosed, bool IsActive, int SortOrder);

public sealed record DealRoleItem(int Id, string Code, string Name, bool IsSystem, bool IsActive, int SortOrder);

public sealed record TaskRoleInput(int ContactRoleId, bool CanUpload);

public sealed record DealTaskTemplate
{
    public int DealTaskTemplateId { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string? GroupName { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;
    public IReadOnlyList<TaskRoleInput> Roles { get; init; } = Array.Empty<TaskRoleInput>();
}

/// <summary>A legal owner of a Parcel of the deal's Assets, offered as a Seller (never added silently).</summary>
public sealed record SellerSuggestion(long ContactId, string DisplayName, decimal? OwnershipPercent, string? Kaek);

/// <summary>A deal as one of its parties sees it in the list.</summary>
public sealed record PortalDealRow(long DealId, string Title, string StatusName, string StatusColor, bool StatusIsClosed);

/// <summary>A security role and its permission codes (which pages it opens decides whether a portal link may give it).</summary>
public sealed record RoleWithPermissions(int SecurityRoleId, string Code, string Name, IReadOnlyList<string> Permissions);

public sealed record NewDeal(string Title, int DealStatusId, long AssetId, long? CreatedByUserId);

public sealed record DealUpdate(string Title, int DealStatusId, string? InternalNotes, decimal? Price, string? CurrencyCode);

public sealed record NewDealParty(long ContactId, int ContactRoleId, decimal? OwnershipPercent, string? Notes, long? CreatedByUserId);

public sealed record DealTaskInput(string Name, string? Description, string? GroupName, int SortOrder, int DealTaskStatusId, int? WaitingForRoleId,
    string? ReferenceText, string? PartyNote, string? InternalNote, IReadOnlyList<TaskRoleInput> Roles);

public sealed record DealDocumentUpdate(string Stage, long? AssignedToDealPartyId, long? ReplacesFileAttachmentId);

/// <summary>The deals tables (migration 034).</summary>
public interface IDealStore
{
    /// <param name="createdByUserId">only deals this user created; null = every deal (Admins)</param>
    /// <param name="closed">true = closed statuses only, false = open only, null = both</param>
    Task<IReadOnlyList<DealListItem>> ListAsync(long? createdByUserId, bool? closed, int? statusId, string? text, CancellationToken ct = default);
    Task<Deal?> GetAsync(long dealId, CancellationToken ct = default);
    Task<long> CreateAsync(NewDeal deal, CancellationToken ct = default);
    Task UpdateAsync(long dealId, DealUpdate update, CancellationToken ct = default);

    Task<IReadOnlyList<DealAssetRow>> ListAssetsAsync(long dealId, CancellationToken ct = default);

    /// <summary>These Assets described the way a deal shows them (a new deal's title).</summary>
    Task<IReadOnlyList<DealAssetRow>> DescribeAssetsAsync(IReadOnlyList<long> assetIds, CancellationToken ct = default);
    Task SetAssetsAsync(long dealId, IReadOnlyList<long> assetIds, CancellationToken ct = default);

    Task<IReadOnlyList<DealParty>> ListPartiesAsync(long dealId, CancellationToken ct = default);

    /// <summary>Throws DuplicateKeyException when the Contact already holds that role on the deal.</summary>
    Task<long> AddPartyAsync(long dealId, NewDealParty party, CancellationToken ct = default);
    Task<bool> RemovePartyAsync(long dealId, long dealPartyId, CancellationToken ct = default);

    Task<IReadOnlyList<DealTask>> ListTasksAsync(long dealId, CancellationToken ct = default);
    Task<IReadOnlyList<DealTaskRole>> ListTaskRolesAsync(long dealId, CancellationToken ct = default);
    Task<DealTask?> GetTaskAsync(long dealTaskId, CancellationToken ct = default);

    /// <summary>Copies the templates (name, description, group, order, roles) as new tasks; returns how many.</summary>
    Task<int> AddTasksFromTemplatesAsync(long dealId, IReadOnlyList<int> templateIds, int dealTaskStatusId, long? userId, CancellationToken ct = default);
    Task<long> AddTaskAsync(long dealId, DealTaskInput task, long? userId, CancellationToken ct = default);
    Task UpdateTaskAsync(long dealTaskId, DealTaskInput task, CancellationToken ct = default);

    /// <summary>Deletes the task; its documents move to the deal itself (office only). False if not on this deal.</summary>
    Task<bool> DeleteTaskAsync(long dealId, long dealTaskId, CancellationToken ct = default);

    Task<IReadOnlyList<DealDocument>> ListDocumentsAsync(long dealId, CancellationToken ct = default);
    Task<DealDocument?> GetDocumentAsync(long fileAttachmentId, CancellationToken ct = default);
    Task SetDocumentAsync(long fileAttachmentId, DealDocumentUpdate update, CancellationToken ct = default);

    /// <summary>Moves a Ready document to another task of its deal, or to the deal itself.</summary>
    Task MoveDocumentAsync(long fileAttachmentId, string attachedToType, long attachedToId, CancellationToken ct = default);

    /// <summary>The deal a file target belongs to: the deal itself (Deal) or the task's deal (DealTask); null when none.</summary>
    Task<long?> DealIdOfTargetAsync(string attachedToType, long attachedToId, CancellationToken ct = default);

    Task<IReadOnlyList<SellerSuggestion>> ListLegalOwnersAsync(long dealId, CancellationToken ct = default);

    Task<IReadOnlyList<DealStatusItem>> ListStatusesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DealStatusItem>> ListTaskStatusesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DealRoleItem>> ListRolesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DealTaskTemplate>> ListTemplatesAsync(CancellationToken ct = default);
    Task<int> SaveTemplateAsync(DealTaskTemplate template, CancellationToken ct = default);

    // Finer control (migration 035): it only ever hides.
    Task<IReadOnlyList<DealHidden>> ListTaskHiddenAsync(long dealId, CancellationToken ct = default);
    Task<IReadOnlyList<DealHidden>> ListDocumentHiddenAsync(long dealId, CancellationToken ct = default);
    Task SetTaskHiddenAsync(long dealTaskId, IReadOnlyList<long> contactIds, CancellationToken ct = default);
    Task SetDocumentHiddenAsync(long fileAttachmentId, IReadOnlyList<long> contactIds, CancellationToken ct = default);

    /// <summary>For every party row of this Contact on the deal.</summary>
    Task SetCanSeeAssetsAsync(long dealId, long contactId, bool canSeeAssets, CancellationToken ct = default);

    // The portal: everything starts from the signed-in user's Contact.
    Task<IReadOnlyList<PortalDealRow>> ListDealsOfContactAsync(long contactId, CancellationToken ct = default);
    Task<IReadOnlyList<int>> RolesOfContactAsync(long dealId, long contactId, CancellationToken ct = default);

    // Portal links.
    Task<long?> UserOfContactAsync(long contactId, CancellationToken ct = default);
    Task<IReadOnlyList<RoleWithPermissions>> ListSecurityRolesAsync(CancellationToken ct = default);
}
