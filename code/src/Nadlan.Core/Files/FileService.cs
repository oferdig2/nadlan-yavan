using System.Text;
using Nadlan.Core.Activity;
using Nadlan.Core.Text;
using Nadlan.Core.Validation;

namespace Nadlan.Core.Files;

public sealed record FileStorageSettings
{
    public long PartSizeBytes { get; init; } = 8L * 1024 * 1024;
    public long MaxFileSizeBytes { get; init; } = 20L * 1024 * 1024 * 1024;
    public TimeSpan PartUrlLifetime { get; init; } = TimeSpan.FromHours(1);
}

public sealed record StartUploadRequest(string AttachedToType, long AttachedToId, int FileTypeId, string FileName, string? MimeType, long FileSize,
    long? UploadedByUserId = null);

/// <summary>What the browser needs to upload the bytes: parts of PartSizeBytes (the last one may be smaller).</summary>
public sealed record UploadSession(long FileAttachmentId, long PartSizeBytes, int PartCount);

public sealed record PartUrl(int PartNumber, string Url);

/// <summary>
/// Direct-to-S3 multipart upload flow (Appendix 1 §6): start → part URLs → browser PUTs parts → complete.
/// Every file is multipart, so one code path handles a 50 KB PDF and a 10 GB drone video, with per-part retry.
/// </summary>
public sealed class FileService
{
    // S3 limits: at most 10,000 parts; every part except the last must be >= 5 MiB.
    private const int MaxParts = 10_000;
    private const long MinPartBytes = 5L * 1024 * 1024;
    private const int MaxPartUrlsPerCall = 100;

    private readonly IFileAttachmentStore _files;
    private readonly IFileTargetResolver _targets;
    private readonly IObjectStorage _storage;
    private readonly FileStorageSettings _settings;
    private readonly IActivityLog _activity;

    public FileService(IFileAttachmentStore files, IFileTargetResolver targets, IObjectStorage storage, FileStorageSettings settings, IActivityLog? activity = null)
    {
        _files = files;
        _targets = targets;
        _storage = storage;
        _settings = settings;
        _activity = activity ?? NullActivityLog.Instance;
    }

    // History goes on the entity the file belongs to (the Asset or Parcel page shows it). The category is kept so the
    // history only shows file entries to users who may see that category.
    // Map drop files belong to no entity yet: their history starts on the Parcel they are assigned to (MapDropService).
    private async Task RecordAsync(FileAttachment file, string action, string verb, CancellationToken ct)
    {
        if (file.AttachedToType == FileTargetTypes.MapDrop)
        {
            return;
        }

        await _activity.RecordAsync(new ActivityEntry(file.AttachedToType, file.AttachedToId, action,
            $"{verb} {file.OriginalFileName}.", new { file.FileAttachmentId, file.FileSize, category = await CategoryOfAsync(file.FileTypeId, ct) }), ct);
    }

    /// <summary>The file_type.category (Legal, Marketing, ...) of a type id, or null if unknown.</summary>
    public async Task<string?> CategoryOfAsync(int fileTypeId, CancellationToken ct = default)
        => (await _files.ListTypesAsync(ct)).FirstOrDefault(t => t.Id == fileTypeId)?.Category;

    public async Task<UploadSession> StartUploadAsync(StartUploadRequest request, CancellationToken ct = default)
    {
        EnsureConfigured();
        var targetType = FileTargetTypes.Normalize(request.AttachedToType)
            ?? throw new DomainValidationException("FILE_TARGET_INVALID", "Files can be attached to a Parcel, Asset, Portfolio, Contact, User, deal or deal task.");
        if (!await _targets.ExistsAsync(targetType, request.AttachedToId, ct))
        {
            throw new DomainValidationException("FILE_TARGET_NOT_FOUND", $"{targetType} {request.AttachedToId} does not exist.");
        }

        await EnsureFileTypeAsync(request.FileTypeId, allowInactive: false, ct);
        if (request.FileSize <= 0)
        {
            throw new DomainValidationException("FILE_EMPTY", "The file is empty.");
        }

        if (request.FileSize > _settings.MaxFileSizeBytes)
        {
            throw new DomainValidationException("FILE_TOO_LARGE", $"Files can be at most {_settings.MaxFileSizeBytes / (1024 * 1024 * 1024)} GB.");
        }

        var fileName = CleanFileName(request.FileName);
        var mime = string.IsNullOrWhiteSpace(request.MimeType) ? "application/octet-stream" : request.MimeType.Trim();
        var partSize = PartSizeFor(request.FileSize);
        var key = BuildKey(targetType, request.AttachedToId, fileName);

        var uploadId = await _storage.StartMultipartUploadAsync(key, mime, ContentDisposition(fileName, mime), ct);
        var id = await _files.InsertPendingAsync(new FileAttachment
        {
            FileTypeId = request.FileTypeId,
            AttachedToType = targetType,
            AttachedToId = request.AttachedToId,
            StorageKey = key,
            OriginalFileName = fileName,
            MimeType = mime,
            FileSize = request.FileSize,
            UploadStatus = FileUploadStatus.Pending,
            S3UploadId = uploadId,
            UploadedByUserId = request.UploadedByUserId,
        }, ct);

        return new UploadSession(id, partSize, (int)((request.FileSize + partSize - 1) / partSize));
    }

    public async Task<IReadOnlyList<PartUrl>> GetPartUrlsAsync(long fileAttachmentId, IReadOnlyList<int> partNumbers, CancellationToken ct = default)
    {
        var file = await GetPendingAsync(fileAttachmentId, ct);
        var partCount = (int)((file.FileSize + PartSizeFor(file.FileSize) - 1) / PartSizeFor(file.FileSize));
        if (partNumbers.Count is 0 or > MaxPartUrlsPerCall || partNumbers.Any(n => n < 1 || n > partCount))
        {
            throw new DomainValidationException("FILE_PARTS_INVALID", $"Ask for 1-{MaxPartUrlsPerCall} part numbers between 1 and {partCount} (this file's parts).");
        }

        return partNumbers.Distinct()
            .Select(n => new PartUrl(n, _storage.GetPartUploadUrl(file.StorageKey, file.S3UploadId!, n, _settings.PartUrlLifetime)))
            .ToList();
    }

    /// <summary>Parts S3 already holds - lets the browser resume an interrupted upload instead of starting over.</summary>
    public async Task<IReadOnlyList<UploadedPart>> ListUploadedPartsAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        var file = await GetPendingAsync(fileAttachmentId, ct);
        var parts = await _storage.ListUploadedPartsAsync(file.StorageKey, file.S3UploadId!, ct);
        if (parts is not null)
        {
            return parts;
        }

        // The multipart upload is gone. Either S3 completed it and our side failed afterwards (size check / DB),
        // or it was aborted (e.g. by the 1-day lifecycle rule). Decide from the object itself, so a finished
        // multi-GB file is never uploaded twice or left orphaned.
        if (await _storage.GetObjectSizeAsync(file.StorageKey, ct) == file.FileSize)
        {
            if (await _files.MarkReadyAsync(fileAttachmentId, ct))
            {
                await RecordAsync(file, ActivityActions.FileUploaded, "Uploaded", ct);
            }
            else if (!await IsReadyAsync(fileAttachmentId, ct))
            {
                // Row removed by a cancel meanwhile: the object is unreferenced.
                await _storage.DeleteObjectAsync(file.StorageKey, ct);
                throw new DomainValidationException("FILE_UPLOAD_CANCELLED", "The upload was cancelled.");
            }

            throw new DomainValidationException("FILE_NOT_UPLOADING", "This file is already fully uploaded.");
        }

        // Only a row that is still Pending is cleared; a concurrent complete that already made it Ready wins.
        // If the row is gone instead (cancelled meanwhile), the object is unreferenced and goes too.
        if (!await _files.DeletePendingAsync(fileAttachmentId, ct) && await IsReadyAsync(fileAttachmentId, ct))
        {
            throw new DomainValidationException("FILE_NOT_UPLOADING", "This file is already fully uploaded.");
        }

        await _storage.DeleteObjectAsync(file.StorageKey, ct); // a partial/unknown object must not linger
        throw new EntityNotFoundException("File", fileAttachmentId); // the browser starts a fresh upload
    }

    private async Task<bool> IsReadyAsync(long fileAttachmentId, CancellationToken ct)
        => (await _files.GetAsync(fileAttachmentId, ct))?.UploadStatus == FileUploadStatus.Ready;

    public async Task<FileAttachment> CompleteUploadAsync(long fileAttachmentId, IReadOnlyList<UploadedPart> parts, CancellationToken ct = default)
    {
        var file = await GetPendingAsync(fileAttachmentId, ct);
        if (parts.Count == 0)
        {
            throw new DomainValidationException("FILE_PARTS_MISSING", "No uploaded parts were reported.");
        }

        await _storage.CompleteMultipartUploadAsync(file.StorageKey, file.S3UploadId!, parts.OrderBy(p => p.PartNumber).ToList(), ct);

        // Trust S3, not the browser: the stored object must have exactly the announced size.
        var size = await _storage.GetObjectSizeAsync(file.StorageKey, ct);
        if (size != file.FileSize)
        {
            // Keep the object only if a concurrent resume already accepted it (Ready); a cancelled row leaves it unreferenced.
            if (await _files.DeletePendingAsync(fileAttachmentId, ct) || !await IsReadyAsync(fileAttachmentId, ct))
            {
                await _storage.DeleteObjectAsync(file.StorageKey, ct);
            }

            throw new DomainValidationException("FILE_SIZE_MISMATCH", $"Upload incomplete: stored {size?.ToString() ?? "nothing"} of {file.FileSize} bytes. Please upload again.");
        }

        if (!await _files.MarkReadyAsync(fileAttachmentId, ct))
        {
            // Not Pending any more. Either a concurrent resume already marked it Ready (fine: same file, done),
            // or a cancel removed the row - then remove the object too, so nothing is left unreferenced.
            if (await IsReadyAsync(fileAttachmentId, ct))
            {
                return file with { UploadStatus = FileUploadStatus.Ready, S3UploadId = null };
            }

            await _storage.DeleteObjectAsync(file.StorageKey, ct);
            throw new DomainValidationException("FILE_UPLOAD_CANCELLED", "The upload was cancelled.");
        }

        await RecordAsync(file, ActivityActions.FileUploaded, "Uploaded", ct);
        return file with { UploadStatus = FileUploadStatus.Ready, S3UploadId = null };
    }

    /// <summary>Cancel: abort the multipart upload in S3 and forget the row - unless it completed meanwhile.</summary>
    public async Task AbortUploadAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        var file = await GetPendingAsync(fileAttachmentId, ct);
        await _storage.AbortMultipartUploadAsync(file.StorageKey, file.S3UploadId!, ct);
        if (!await _files.DeletePendingAsync(fileAttachmentId, ct))
        {
            // A concurrent complete made it Ready first: the file exists and stays (delete it from the gallery if unwanted).
            throw new DomainValidationException("FILE_NOT_UPLOADING", "The upload had already finished; the file was kept.");
        }
    }

    public async Task UpdateMetadataAsync(long fileAttachmentId, int fileTypeId, string? caption, string? notes, int? sortOrder, CancellationToken ct = default)
    {
        var file = await _files.GetAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
        await EnsureFileTypeAsync(fileTypeId, allowInactive: fileTypeId == file.FileTypeId, ct);
        await _files.UpdateMetadataAsync(fileAttachmentId, fileTypeId, TextNormalize.NullIfBlank(caption), TextNormalize.NullIfBlank(notes), sortOrder, ct);
    }

    /// <summary>A video's light versions and frames (_renditions/{id}/, migration 028); best effort, like the preview.</summary>
    private async Task DeleteRenditionsAsync(FileAttachment file, CancellationToken ct)
    {
        if (!file.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            foreach (var o in await _storage.ListAsync(Nadlan.Core.Video.VideoKeys.Prefix(file.FileAttachmentId), ct))
            {
                await _storage.DeleteObjectAsync(o.Key, ct);
            }
        }
        catch (NotSupportedException)
        {
            // storage without listing (tests): nothing was converted there
        }
    }

    public async Task DeleteAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        var file = await _files.GetAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
        EnsureConfigured();
        if (file.UploadStatus == FileUploadStatus.Pending && file.S3UploadId is not null)
        {
            await _storage.AbortMultipartUploadAsync(file.StorageKey, file.S3UploadId, ct);
        }
        else
        {
            await _storage.DeleteObjectAsync(file.StorageKey, ct);
            await DeleteThumbnailAsync(file, ct);
            await DeleteRenditionsAsync(file, ct);
        }

        await _files.DeleteAsync(fileAttachmentId, ct);
        if (file.UploadStatus == FileUploadStatus.Ready)
        {
            await RecordAsync(file, ActivityActions.FileDeleted, "Deleted", ct);
        }
    }

    /// <summary>
    /// The bytes of a file whose row is already gone (removed with its Parcel in one transaction), plus the "Deleted"
    /// history. Best effort: the database change is what counts, an object left behind costs storage only.
    /// </summary>
    public async Task DeleteStoredObjectAsync(FileAttachment file, CancellationToken ct = default)
    {
        if (_storage.IsConfigured)
        {
            await _storage.DeleteObjectAsync(file.StorageKey, ct);
            await DeleteThumbnailAsync(file, ct);
            await DeleteRenditionsAsync(file, ct);
        }

        await RecordAsync(file, ActivityActions.FileDeleted, "Deleted", ct);
    }

    /// <summary>
    /// Map drop clean-up of one file: the row goes first, and only while the file is still unassigned and expired; the
    /// bytes go only if that row was deleted - so a file assigned to a Parcel a moment ago is never lost.
    /// </summary>
    public async Task<bool> DeleteExpiredMapDropAsync(long fileAttachmentId, DateTime uploadedBeforeUtc, CancellationToken ct = default)
    {
        EnsureConfigured();
        var file = await _files.GetAsync(fileAttachmentId, ct);
        if (file is null || file.AttachedToType != FileTargetTypes.MapDrop || !await _files.DeleteExpiredMapDropAsync(fileAttachmentId, uploadedBeforeUtc, ct))
        {
            return false;
        }

        try
        {
            if (file.UploadStatus == FileUploadStatus.Pending && file.S3UploadId is not null)
            {
                await _storage.AbortMultipartUploadAsync(file.StorageKey, file.S3UploadId, ct);
            }
            else
            {
                await _storage.DeleteObjectAsync(file.StorageKey, ct);
                await DeleteThumbnailAsync(file, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The row is gone, so nothing will retry it: name the object left behind (storage cost only) for the log.
            throw new InvalidOperationException($"Map drop file {fileAttachmentId} was removed, but its S3 object {file.StorageKey} could not be deleted: {ex.Message}", ex);
        }

        return true;
    }

    /// <summary>The largest preview image accepted (a 480 px JPEG is 20-80 KB).</summary>
    public const int MaxThumbnailBytes = 300 * 1024;

    /// <summary>
    /// Stores the preview image the browser made for a photo or video (cards then load it instead of the original).
    /// Only a JPEG of at most <see cref="MaxThumbnailBytes"/>, for a Ready image/video file.
    /// </summary>
    public async Task SaveThumbnailAsync(FileAttachment file, byte[] jpeg, CancellationToken ct = default)
    {
        EnsureConfigured();
        if (file.UploadStatus != FileUploadStatus.Ready || !(file.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                || file.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainValidationException("THUMBNAIL_NOT_ALLOWED", "Only an uploaded photo or video has a preview image.");
        }

        if (jpeg.Length is 0 or > MaxThumbnailBytes || jpeg.Length < 3 || jpeg[0] != 0xFF || jpeg[1] != 0xD8 || jpeg[2] != 0xFF)
        {
            throw new DomainValidationException("THUMBNAIL_INVALID", $"The preview must be a JPEG of at most {MaxThumbnailBytes / 1024} KB.");
        }

        await _storage.PutObjectAsync(FileAttachment.ThumbnailKey(file.StorageKey), jpeg, "image/jpeg", ct);
        await _files.SetHasThumbnailAsync(file.FileAttachmentId, ct);
    }

    private async Task DeleteThumbnailAsync(FileAttachment file, CancellationToken ct)
    {
        if (file.HasThumbnail)
        {
            await _storage.DeleteObjectAsync(FileAttachment.ThumbnailKey(file.StorageKey), ct);
        }
    }

    /// <summary>
    /// Aborts uploads left Pending longer than <paramref name="olderThan"/> (tab closed mid-upload) and removes their rows.
    /// The bucket lifecycle rule expires the parts after a day anyway; this keeps the table in step. Returns the count.
    /// </summary>
    public async Task<int> SweepAbandonedUploadsAsync(TimeSpan olderThan, CancellationToken ct = default)
    {
        if (!_storage.IsConfigured)
        {
            return 0;
        }

        var swept = 0;
        foreach (var file in await _files.ListStalePendingAsync(DateTime.UtcNow - olderThan, limit: 500, ct))
        {
            // S3 may hold the complete file (completed, then our Ready step failed): keep it, don't orphan it.
            if (await _storage.GetObjectSizeAsync(file.StorageKey, ct) == file.FileSize)
            {
                if (await _files.MarkReadyAsync(file.FileAttachmentId, ct))
                {
                    await RecordAsync(file, ActivityActions.FileUploaded, "Uploaded (recovered)", ct);
                }

                continue;
            }

            if (file.S3UploadId is not null)
            {
                await _storage.AbortMultipartUploadAsync(file.StorageKey, file.S3UploadId, ct); // NoSuchUpload is fine
            }

            if (await _files.DeletePendingAsync(file.FileAttachmentId, ct))
            {
                swept++;
            }
        }

        return swept;
    }

    /// <summary>Smallest part size (whole MiB, >= configured size) that keeps the file within S3's 10,000 parts.</summary>
    internal long PartSizeFor(long fileSize)
    {
        var size = Math.Max(_settings.PartSizeBytes, MinPartBytes);
        var needed = (fileSize + MaxParts - 1) / MaxParts;
        if (needed > size)
        {
            const long mib = 1024 * 1024;
            size = (needed + mib - 1) / mib * mib;
        }

        return size;
    }

    private async Task<FileAttachment> GetPendingAsync(long fileAttachmentId, CancellationToken ct)
    {
        EnsureConfigured();
        var file = await _files.GetAsync(fileAttachmentId, ct) ?? throw new EntityNotFoundException("File", fileAttachmentId);
        if (file.UploadStatus != FileUploadStatus.Pending || file.S3UploadId is null)
        {
            throw new DomainValidationException("FILE_NOT_UPLOADING", "This file is not being uploaded.");
        }

        return file;
    }

    private async Task EnsureFileTypeAsync(int fileTypeId, bool allowInactive, CancellationToken ct)
    {
        var types = await _files.ListTypesAsync(ct);
        if (!types.Any(t => t.Id == fileTypeId && (t.IsActive || allowInactive)))
        {
            throw new DomainValidationException("FILE_TYPE_REQUIRED", "Select a document type.");
        }
    }

    private void EnsureConfigured()
    {
        if (!_storage.IsConfigured)
        {
            throw new DomainValidationException("STORAGE_NOT_CONFIGURED", "File storage is not configured (Nadlan:Storage:Bucket in app_config).");
        }
    }

    // {target}/{id}/{guid}{.ext}, relative to the storage root folder (added by IObjectStorage): unique, grouped per
    // entity, and unaffected when the files move to another bucket/folder. Not the file's name: it is in every URL of the
    // file, also those a customer sees ("ID_scan_Papadopoulos.jpg"); the name lives in the DB and the download header.
    private string BuildKey(string targetType, long targetId, string fileName)
        => $"{targetType.ToLowerInvariant()}/{targetId}/{Guid.NewGuid():N}{KeyExtension(fileName)}";

    // ".jpg" from "Photo.JPG": lower-case, plain characters only, at most 10 - so the object keeps a useful type.
    internal static string KeyExtension(string fileName)
    {
        var ext = SafeKeyName(Path.GetExtension(fileName)).ToLowerInvariant();
        return ext.Length is > 0 and <= 10 && ext != "file" ? "." + ext.TrimStart('.') : "";
    }

    internal static string CleanFileName(string? name)
    {
        var baseName = Path.GetFileName((name ?? "").Replace('\\', '/')).Trim();
        if (baseName.Length == 0)
        {
            throw new DomainValidationException("FILE_NAME_REQUIRED", "The file has no name.");
        }

        return baseName.Length <= 255 ? baseName : baseName[..200] + Path.GetExtension(baseName);
    }

    /// <summary>ASCII-only key segment (CloudFront/S3 URL-safe); the original name is kept in the DB and headers.</summary>
    internal static string SafeKeyName(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);
        foreach (var ch in fileName)
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        }

        var safe = sb.ToString().Trim('.', '_');
        if (safe.Length == 0)
        {
            safe = "file";
        }

        return safe.Length <= 120 ? safe : safe[..100] + Path.GetExtension(safe);
    }

    // Types a browser would execute rather than display (script in HTML/SVG/XML). Checked by type AND extension,
    // because the browser-declared type is not trusted.
    private static readonly string[] ActiveMimeTypes = { "text/html", "image/svg+xml", "application/xhtml+xml", "text/xml", "application/xml", "text/javascript", "application/javascript" };
    private static readonly string[] ActiveExtensions = { ".html", ".htm", ".xhtml", ".svg", ".svgz", ".xml", ".js", ".mjs" };

    /// <summary>
    /// inline so images/PDFs open in the browser; "active" content (HTML, SVG, XML, JS) is always a download so it can
    /// never run as a page. RFC 5987 filename* keeps Greek names intact on download.
    /// </summary>
    internal static string ContentDisposition(string fileName, string mimeType)
    {
        var mime = mimeType.Split(';')[0].Trim();
        var active = ActiveMimeTypes.Any(m => mime.StartsWith(m, StringComparison.OrdinalIgnoreCase))
                     || mime.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) // atom, rss, xhtml, svg ... all render as XML
                     || ActiveExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);
        var ascii = SafeKeyName(fileName);
        var encoded = Uri.EscapeDataString(fileName);
        return $"{(active ? "attachment" : "inline")}; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }
}
