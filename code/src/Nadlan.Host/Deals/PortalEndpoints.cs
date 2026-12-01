using Microsoft.Extensions.Options;
using Nadlan.Core.Activity;
using Nadlan.Core.Deals;
using Nadlan.Core.Files;
using Nadlan.Core.Security;
using Nadlan.Core.Validation;
using Nadlan.Host.Configuration;
using Nadlan.Host.Presentation;

namespace Nadlan.Host.Deals;

/// <summary>
/// The deals portal API (/api/portal): what one party may see, starting from their Contact (owner, 2026-11-23). A user whose
/// role opens only the portal reaches nothing else (AppPages). Never sent: price, internal notes, other parties, who
/// uploaded, the deal's own documents, tasks without their role.
/// </summary>
public static class PortalEndpoints
{
    public sealed record StartDto(string? FileName, string? MimeType, long FileSize);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/portal");

        group.MapGet("/deals", async (UserAccess me, DealService deals, CancellationToken ct) =>
            Results.Ok((await deals.PortalDealsAsync(me, ct)).Select(s => new
            {
                dealId = s.Deal.DealId,
                title = s.Deal.Title,
                status = s.Deal.StatusName,
                statusColor = s.Deal.StatusColor,
                closed = s.Deal.StatusIsClosed,
                myRoles = s.MyRoles,
                assets = s.AssetCount,
                tasks = s.TaskCount,
                documents = s.DocumentCount,
                assignedToMe = s.AssignedToMe,
            })));

        group.MapGet("/deals/{dealId:long}", async (long dealId, UserAccess me, DealService deals, CancellationToken ct) =>
        {
            var v = await deals.PortalDealAsync(me, dealId, ct);
            return Results.Ok(new
            {
                dealId = v.Deal.DealId,
                title = v.Deal.Title,
                status = v.Deal.StatusName,
                statusColor = v.Deal.StatusColor,
                closed = v.Deal.StatusIsClosed,
                myRoles = v.MyRoles,
                canSeeAssets = v.CanSeeAssets,
                assets = v.Assets.Select(a => new { a.AssetId, a.PropertyType, a.Area, a.Kaek, a.OtPlot, a.PlotSqm, a.HouseSqm }),
                tasks = v.Tasks.Select(t => new
                {
                    dealTaskId = t.Task.DealTaskId,
                    name = t.Task.Name,
                    description = t.Task.Description,
                    group = t.Task.GroupName,
                    status = t.Task.StatusName,
                    statusColor = t.Task.StatusColor,
                    done = t.Task.StatusIsClosed,
                    waitingFor = t.Task.WaitingForRoleName,
                    note = t.Task.PartyNote,
                    reference = t.Task.ReferenceText,
                    canUpload = t.CanUpload,
                    documents = t.Documents.Select(Document),
                }),
                assignedToMe = v.Tasks.SelectMany(t => t.Documents).Where(d => d.AssignedToMe).Select(Document),
            });
        });

        // The deal's Assets in the 2D / 3D presentation (deal-view.html). Built for a viewer who sees these Assets and their
        // marketing photos but no price, and with hidePrice on top - so no price reaches a party, whoever created the deal.
        group.MapGet("/deals/{dealId:long}/presentation", async (long dealId, UserAccess me, DealService deals, IServiceProvider services,
            IOptions<NadlanOptions> options, CancellationToken ct) =>
        {
            var v = await deals.PortalDealAsync(me, dealId, ct);
            if (!v.CanSeeAssets)
            {
                throw new EntityNotFoundException("Deal", dealId); // the office keeps the property from this party (V2)
            }

            var assetIds = v.Assets.Select(a => a.AssetId).ToList();
            var (items, total, truncated) = assetIds.Count == 0
                ? (new List<object>(), 0, false)
                : await PresentationEndpoints.BuildAsync(services, PortalViewer, null, assetIds, forSaleOnly: false, ct, hidePrice: true);
            var maps = options.Value.Maps;
            return Results.Ok(new
            {
                title = v.Deal.Title,
                items,
                total,
                truncated,
                googleMapsApiKey = maps.GoogleApiKey,
                maps3dChannel = string.IsNullOrWhiteSpace(maps.Maps3dChannel) ? "beta" : maps.Maps3dChannel.Trim(),
            });
        });

        // Opening a document: checked by the visibility rule, written to the deal's history, then the short-lived signed URL.
        group.MapGet("/files/{fileAttachmentId:long}/content", async (long fileAttachmentId, bool? download, UserAccess me, DealService deals,
            IFileUrlProvider urls, IFileAttachmentStore files, CancellationToken ct) =>
        {
            var doc = await deals.RequirePortalDocumentAsync(me, fileAttachmentId, ct);
            var file = await files.GetAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
            var url = download == true ? urls.GetDownloadUrl(file.StorageKey, file.OriginalFileName) : urls.GetUrl(file.StorageKey);
            if (url.Length == 0)
            {
                return Results.Json(new { error = "STORAGE_NOT_CONFIGURED", message = "File storage is not configured." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            await deals.RecordPortalAsync(doc.DealId, ActivityActions.DealPortalDownload, $"{me.DisplayName} opened {doc.OriginalFileName} (portal).",
                new { fileAttachmentId, me.UserId }, ct);
            return Results.Redirect(url);
        });

        // A party deletes only their own uploads (the deal manager may delete any, through /api/files).
        group.MapDelete("/files/{fileAttachmentId:long}", async (long fileAttachmentId, UserAccess me, DealService deals, FileService service, CancellationToken ct) =>
        {
            var doc = await deals.RequirePortalDeleteAsync(me, fileAttachmentId, ct);
            await service.DeleteAsync(fileAttachmentId, ct);
            await deals.RecordPortalAsync(doc.DealId, ActivityActions.DealPortalFileDeleted, $"{me.DisplayName} deleted {doc.OriginalFileName} (portal).",
                new { fileAttachmentId, me.UserId }, ct);
            return Results.NoContent();
        });

        // Uploads: the Files flow (start → part URLs → browser PUTs to S3 → complete), only where the party's role has an
        // upload spot. A party's upload lands as a Draft for the office (no deal_document row = Draft, the office's).
        group.MapPost("/tasks/{dealTaskId:long}/uploads", async (long dealTaskId, StartDto dto, UserAccess me, DealService deals, FileService service,
            IFileAttachmentStore files, CancellationToken ct) =>
        {
            await deals.RequirePortalUploadAsync(me, dealTaskId, ct);
            var typeId = (await files.ListTypesAsync(ct)).FirstOrDefault(t => t.Code == "DEAL_DOC" && t.IsActive)?.Id
                ?? throw new DomainValidationException("FILE_TYPE_REQUIRED", "Deal documents are switched off. Ask the office.");
            return Results.Ok(await service.StartUploadAsync(new StartUploadRequest(FileTargetTypes.DealTask, dealTaskId, typeId, dto.FileName ?? "", dto.MimeType,
                dto.FileSize, me.UserId), ct));
        });

        var uploads = group.MapGroup("/uploads");

        uploads.MapPost("/{fileAttachmentId:long}/part-urls", async (long fileAttachmentId, Nadlan.Host.Files.FileEndpoints.PartNumbersDto dto, UserAccess me,
            DealService deals, IFileAttachmentStore files, FileService service, CancellationToken ct) =>
        {
            await RequireOwnUploadAsync(fileAttachmentId, me, deals, files, ct);
            return Results.Ok(await service.GetPartUrlsAsync(fileAttachmentId, dto.PartNumbers ?? Array.Empty<int>(), ct));
        });

        uploads.MapGet("/{fileAttachmentId:long}/parts", async (long fileAttachmentId, UserAccess me, DealService deals, IFileAttachmentStore files,
            FileService service, CancellationToken ct) =>
        {
            await RequireOwnUploadAsync(fileAttachmentId, me, deals, files, ct);
            return Results.Ok(await service.ListUploadedPartsAsync(fileAttachmentId, ct));
        });

        uploads.MapPost("/{fileAttachmentId:long}/complete", async (long fileAttachmentId, Nadlan.Host.Files.FileEndpoints.CompleteDto dto, UserAccess me,
            DealService deals, IFileAttachmentStore files, FileService service, CancellationToken ct) =>
        {
            var task = await RequireOwnUploadAsync(fileAttachmentId, me, deals, files, ct);
            var file = await service.CompleteUploadAsync(fileAttachmentId, dto.Parts ?? Array.Empty<UploadedPart>(), ct);
            await deals.RecordPortalAsync(task.DealId, ActivityActions.DealPortalUpload, $"{me.DisplayName} uploaded {file.OriginalFileName} to {task.Name} (portal).",
                new { fileAttachmentId, task.DealTaskId, me.UserId }, ct);
            return Results.Ok(new { file.FileAttachmentId });
        });

        uploads.MapDelete("/{fileAttachmentId:long}", async (long fileAttachmentId, UserAccess me, DealService deals, IFileAttachmentStore files,
            FileService service, CancellationToken ct) =>
        {
            await RequireOwnUploadAsync(fileAttachmentId, me, deals, files, ct);
            await service.AbortUploadAsync(fileAttachmentId, ct);
            return Results.NoContent();
        });
    }

    /// <summary>
    /// Sees the deal's Assets (all Assets, every area) and their marketing photos, nothing else: no price, no owners. Used only to
    /// build the presentation of Assets the party's deal already lists.
    /// </summary>
    private static readonly UserAccess PortalViewer = new()
    {
        UserId = 0,
        RoleCode = "DEAL_PORTAL_VIEW",
        Permissions = new HashSet<string> { Permissions.ViewAllAssets, Permissions.ViewAllParcels, Permissions.AllAreas, Permissions.ViewMarketingFiles },
    };

    private static object Document(PortalDocumentView d) => new
    {
        fileAttachmentId = d.FileAttachmentId,
        dealTaskId = d.DealTaskId,
        name = d.Name,
        mimeType = d.MimeType,
        size = d.FileSize,
        stage = d.Stage,
        uploadedUtc = d.UploadedUtc,
        assignedToMe = d.AssignedToMe,
        mine = d.UploadedByMe,
    };

    /// <summary>An upload this user started, still on a task where they may upload. Else "not found".</summary>
    private static async Task<DealTask> RequireOwnUploadAsync(long fileAttachmentId, UserAccess me, DealService deals, IFileAttachmentStore files, CancellationToken ct)
    {
        var file = await files.GetAsync(fileAttachmentId, ct);
        if (file is null || file.UploadedByUserId != me.UserId || file.AttachedToType != FileTargetTypes.DealTask)
        {
            throw new EntityNotFoundException("File", fileAttachmentId);
        }

        return await deals.RequirePortalUploadAsync(me, file.AttachedToId, ct);
    }
}
