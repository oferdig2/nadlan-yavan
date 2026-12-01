using Microsoft.Extensions.Options;
using Nadlan.Core.Deals;
using Nadlan.Core.Files;
using Nadlan.Core.Security;
using Nadlan.Host.Auth;
using Nadlan.Host.Configuration;

namespace Nadlan.Host.Deals;

/// <summary>
/// The office's deals API (/api/deals): CREATE_DEALS for the list and a new deal; one deal only for its manager (Admin, or
/// its creator) - anyone else gets 404. Staff upload documents through /api/files with target Deal or DealTask.
/// </summary>
public static class DealEndpoints
{
    public sealed record NewDealDto(long AssetId, string? Title);

    public sealed record DealDto(string? Title, int DealStatusId, string? InternalNotes, decimal? Price, string? CurrencyCode);

    public sealed record PartyDto(long ContactId, int ContactRoleId, decimal? OwnershipPercent, string? Notes);

    public sealed record PortalLinkDto(int? SecurityRoleId);

    public sealed record TaskRoleDto(int ContactRoleId, bool CanUpload);

    public sealed record TaskDto(int[]? TemplateIds, string? Name, string? Description, string? GroupName, int? SortOrder, int? DealTaskStatusId,
        int? WaitingForRoleId, string? ReferenceText, string? PartyNote, string? InternalNote, TaskRoleDto[]? Roles)
    {
        public DealTaskInput ToInput() => new(Name ?? "", Description, GroupName, SortOrder ?? 0, DealTaskStatusId ?? 0, WaitingForRoleId, ReferenceText,
            PartyNote, InternalNote, (Roles ?? Array.Empty<TaskRoleDto>()).Select(r => new TaskRoleInput(r.ContactRoleId, r.CanUpload)).ToList());
    }

    public sealed record AssetsDto(long[]? AssetIds);

    public sealed record VisibilityDto(bool CanSeeAssets);

    public sealed record HiddenDto(long[]? ContactIds);

    public sealed record DocumentDto(string? Stage, long? AssignedToDealPartyId, long? DealTaskId, long? ReplacesFileAttachmentId);

    public sealed record TemplateDto(string? Name, string? Description, string? GroupName, int? SortOrder, bool? IsActive, TaskRoleDto[]? Roles)
    {
        public DealTaskTemplate ToTemplate(int id) => new()
        {
            DealTaskTemplateId = id, Name = Name ?? "", Description = Description, GroupName = GroupName, SortOrder = SortOrder ?? 0, IsActive = IsActive ?? true,
            Roles = (Roles ?? Array.Empty<TaskRoleDto>()).Select(r => new TaskRoleInput(r.ContactRoleId, r.CanUpload)).ToList(),
        };
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        // One guard for the whole office group, so a new endpoint can't forget it (the service checks again).
        var group = app.MapGroup("/api/deals").AddEndpointFilter(async (context, next) =>
            context.HttpContext.GetUserAccess() is { } me && DealRules.MayCreate(me)
                ? await next(context)
                : Results.Json(new { error = "DEALS_FORBIDDEN", message = "Your role doesn't include deals." }, statusCode: StatusCodes.Status403Forbidden));

        // The lists a deal page offers: statuses, roles (contact roles, Buyer / Seller / Office included), templates.
        group.MapGet("/lists", async (DealService deals, IDealStore store, IFileAttachmentStore files, CancellationToken ct) => Results.Ok(new
        {
            statuses = await store.ListStatusesAsync(ct),
            taskStatuses = await store.ListTaskStatusesAsync(ct),
            roles = await store.ListRolesAsync(ct),
            templates = (await store.ListTemplatesAsync(ct)).Where(t => t.IsActive),
            portalRoles = (await deals.PortalRolesAsync(ct)).Select(r => new { r.SecurityRoleId, r.Code, r.Name }),
            dealDocumentTypeId = (await files.ListTypesAsync(ct)).FirstOrDefault(t => t.Code == "DEAL_DOC")?.Id,
        }));

        group.MapGet("/", async (bool? closed, int? statusId, string? q, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(await deals.ListAsync(me, closed, statusId, q, ct)));

        // The asset picker (V2): Assets this user can see, by KAEK or OT / plot.
        group.MapGet("/asset-search", async (string? q, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(await deals.SearchAssetsAsync(me, q, ct)));

        group.MapPost("/", async (NewDealDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(new { dealId = await deals.CreateAsync(me, dto.AssetId, dto.Title, ct) }));

        group.MapGet("/{dealId:long}", async (long dealId, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            var v = await deals.GetAsync(me, dealId, ct);
            var roles = v.TaskRoles.ToLookup(r => r.DealTaskId);
            var taskHidden = v.TaskHidden.ToLookup(h => h.ItemId, h => h.ContactId);
            var docHidden = v.DocumentHidden.ToLookup(h => h.ItemId, h => h.ContactId);
            return Results.Ok(new
            {
                deal = v.Deal,
                assets = v.Assets,
                parties = v.Parties,
                tasks = v.Tasks.Select(t => new
                {
                    task = t,
                    roles = roles[t.DealTaskId].Select(r => new { r.ContactRoleId, r.RoleCode, r.RoleName, r.CanUpload }),
                    hiddenFrom = taskHidden[t.DealTaskId], // Contacts that don't see it even with their role in play (V2)
                }),
                documents = v.Documents.Select(d => new
                {
                    d.FileAttachmentId, d.DealTaskId, d.OriginalFileName, d.MimeType, d.FileSize, d.UploadedUtc, d.UploadedByUserId, d.UploadedByName,
                    d.Stage, d.AssignedToDealPartyId, d.ReplacesFileAttachmentId,
                    byParty = d.UploadedByUserId is long u && v.Parties.Any(p => p.UserId == u),
                    hiddenFrom = docHidden[d.FileAttachmentId],
                }),
            });
        });

        group.MapPut("/{dealId:long}", async (long dealId, DealDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.UpdateAsync(me, dealId, new DealUpdate(dto.Title ?? "", dto.DealStatusId, dto.InternalNotes, dto.Price, dto.CurrencyCode), ct);
            return Results.Ok(new { ok = true });
        });

        group.MapPut("/{dealId:long}/assets", async (long dealId, AssetsDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.SetAssetsAsync(me, dealId, dto.AssetIds ?? Array.Empty<long>(), ct);
            return Results.Ok(new { ok = true });
        });

        group.MapPut("/{dealId:long}/parties/{dealPartyId:long}/visibility", async (long dealId, long dealPartyId, VisibilityDto dto, UserAccess me,
            DealService deals, CancellationToken ct) =>
        {
            await deals.SetPartySeesAssetsAsync(me, dealId, dealPartyId, dto.CanSeeAssets, ct);
            return Results.Ok(new { ok = true });
        });

        group.MapPut("/{dealId:long}/tasks/{dealTaskId:long}/hidden", async (long dealId, long dealTaskId, HiddenDto dto, UserAccess me, DealService deals,
            CancellationToken ct) =>
        {
            await deals.SetTaskHiddenAsync(me, dealId, dealTaskId, dto.ContactIds ?? Array.Empty<long>(), ct);
            return Results.Ok(new { ok = true });
        });

        group.MapPut("/documents/{fileAttachmentId:long}/hidden", async (long fileAttachmentId, HiddenDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.SetDocumentHiddenAsync(me, fileAttachmentId, dto.ContactIds ?? Array.Empty<long>(), ct);
            return Results.Ok(new { ok = true });
        });

        group.MapGet("/{dealId:long}/seller-suggestions", async (long dealId, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(await deals.SellerSuggestionsAsync(me, dealId, ct)));

        group.MapPost("/{dealId:long}/parties", async (long dealId, PartyDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(new { dealPartyId = await deals.AddPartyAsync(me, dealId, dto.ContactId, dto.ContactRoleId, dto.OwnershipPercent, dto.Notes, ct) }));

        group.MapDelete("/{dealId:long}/parties/{dealPartyId:long}", async (long dealId, long dealPartyId, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.RemovePartyAsync(me, dealId, dealPartyId, ct);
            return Results.NoContent();
        });

        // The party's "choose your password" link, for the office to copy (WhatsApp): production has no email (2026-11-23).
        group.MapPost("/{dealId:long}/parties/{dealPartyId:long}/portal-link", async (long dealId, long dealPartyId, PortalLinkDto? dto, UserAccess me,
            DealService deals, IOptions<NadlanOptions> options, HttpContext http, CancellationToken ct) =>
        {
            var baseUrl = AuthEndpoints.BaseUrl(http, options.Value); // before the token, so a missing public address changes nothing
            var link = await deals.CreatePortalLinkAsync(me, dealId, dealPartyId, dto?.SecurityRoleId, ct);
            return Results.Ok(new
            {
                link = $"{baseUrl}/password.html?token={Uri.EscapeDataString(link.Token)}",
                email = link.User.Email,
                userCreated = link.UserCreated,
                roleName = link.User.RoleName,
                expiresHours = options.Value.Auth.InviteLinkHours,
            });
        });

        // { templateIds: [..] } copies templates; otherwise a free task.
        group.MapPost("/{dealId:long}/tasks", async (long dealId, TaskDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
            dto.TemplateIds is { Length: > 0 } ids
                ? Results.Ok(new { added = await deals.AddTasksFromTemplatesAsync(me, dealId, ids, ct) })
                : Results.Ok(new { dealTaskId = await deals.AddTaskAsync(me, dealId, dto.ToInput(), ct) }));

        group.MapPut("/{dealId:long}/tasks/{dealTaskId:long}", async (long dealId, long dealTaskId, TaskDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.UpdateTaskAsync(me, dealId, dealTaskId, dto.ToInput(), ct);
            return Results.Ok(new { ok = true });
        });

        group.MapDelete("/{dealId:long}/tasks/{dealTaskId:long}", async (long dealId, long dealTaskId, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.DeleteTaskAsync(me, dealId, dealTaskId, ct);
            return Results.NoContent();
        });

        // Stage, next handler, the task it sits on (null = the deal itself, office only), the document it replaces.
        group.MapPut("/documents/{fileAttachmentId:long}", async (long fileAttachmentId, DocumentDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.UpdateDocumentAsync(me, fileAttachmentId, dto.Stage, dto.AssignedToDealPartyId, dto.DealTaskId, dto.ReplacesFileAttachmentId, ct);
            return Results.Ok(new { ok = true });
        });

        // Task templates (Admin > Deal task templates): MANAGE_METADATA, like the other lists.
        var templates = app.MapGroup("/api/admin/deal-templates");
        templates.MapGet("/", async (UserAccess me, IDealStore store, CancellationToken ct) =>
            me.Has(Permissions.ManageMetadata)
                ? Results.Ok(new { templates = await store.ListTemplatesAsync(ct), roles = await store.ListRolesAsync(ct) })
                : Results.Json(new { error = "METADATA_FORBIDDEN", message = "Only an administrator can change lookup lists." }, statusCode: StatusCodes.Status403Forbidden));
        templates.MapPost("/", async (TemplateDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok(new { dealTaskTemplateId = await deals.SaveTemplateAsync(me, dto.ToTemplate(0), ct) }));
        templates.MapPut("/{id:int}", async (int id, TemplateDto dto, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            await deals.SaveTemplateAsync(me, dto.ToTemplate(id), ct);
            return Results.Ok(new { ok = true });
        });
    }
}
