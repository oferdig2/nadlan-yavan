namespace Nadlan.Core.Files;

/// <summary>What a file is attached to. One generic model for every entity (spec §4 FileAttachment).</summary>
public static class FileTargetTypes
{
    public const string Parcel = "Parcel";
    public const string Asset = "Asset";
    public const string Portfolio = "Portfolio";
    public const string Contact = "Contact";
    public const string User = "User";

    /// <summary>Map drop: not assigned yet; attached_to_id = the uploader's user id (migration 016).</summary>
    public const string MapDrop = "MapDrop";

    /// <summary>A deal's own documents: office only (migration 031).</summary>
    public const string Deal = "Deal";

    /// <summary>A deal task's documents: the parties whose role is in play on the task see them (migration 031).</summary>
    public const string DealTask = "DealTask";

    public static readonly IReadOnlyList<string> All = new[] { Parcel, Asset, Portfolio, Contact, User, MapDrop, Deal, DealTask };

    /// <summary>Returns the canonical spelling, or null if unknown.</summary>
    public static string? Normalize(string? value)
        => All.FirstOrDefault(t => string.Equals(t, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public static class FileUploadStatus
{
    public const string Pending = "Pending";
    public const string Ready = "Ready";
}

public sealed record FileAttachment
{
    public long FileAttachmentId { get; init; }
    public int FileTypeId { get; init; }
    public string AttachedToType { get; init; } = "";
    public long AttachedToId { get; init; }
    public string StorageKey { get; init; } = "";
    public string OriginalFileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public long FileSize { get; init; }
    public string? Caption { get; init; }
    public string? Notes { get; init; }
    public int? SortOrder { get; init; }
    public string UploadStatus { get; init; } = FileUploadStatus.Pending;
    public string? S3UploadId { get; init; }
    public long? UploadedByUserId { get; init; }
    public DateTime UploadedUtc { get; init; }
    public bool HasThumbnail { get; init; }

    /// <summary>Where a file's preview image lives: next to the original.</summary>
    public static string ThumbnailKey(string storageKey) => storageKey + ".thumb.jpg";
}

/// <summary>A Ready file plus its type, for lists and cards.</summary>
public sealed record FileListItem
{
    public long FileAttachmentId { get; init; }
    public int FileTypeId { get; init; }
    public string FileTypeCode { get; init; } = "";
    public string FileTypeName { get; init; } = "";
    public string Category { get; init; } = "";
    public string AttachedToType { get; init; } = "";
    public long AttachedToId { get; init; }
    public string StorageKey { get; init; } = "";
    public string OriginalFileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public long FileSize { get; init; }
    public string? Caption { get; init; }
    public string? Notes { get; init; }
    public int? SortOrder { get; init; }
    public DateTime UploadedUtc { get; init; }
    public bool HasThumbnail { get; init; }

    /// <summary>When the photo / video was taken, as its camera wrote it ("yyyy-MM-dd HH:mm:ss", no time zone); null = not read or none.</summary>
    public string? TakenLocal { get; init; }

    // A video's light versions (migration 028, video_rendition); null = not converted (yet).
    public string? VideoStatus { get; init; }
    public string? VideoSmallKey { get; init; }
    public string? VideoLargeKey { get; init; }
    public string? VideoHeightsJson { get; init; }
    public decimal VideoOffsetM { get; init; }
    public int? VideoDurationMs { get; init; }
    /// <summary>The uploaded original is still kept (Hi-res / Catch image, migration 029).</summary>
    public bool VideoHasOriginal { get; init; }
}

public sealed record FileType(int Id, string Code, string Name, string Category, bool IsActive, int SortOrder);

public interface IFileAttachmentStore
{
    Task<long> InsertPendingAsync(FileAttachment file, CancellationToken ct = default);
    Task<FileAttachment?> GetAsync(long fileAttachmentId, CancellationToken ct = default);
    Task<IReadOnlyList<FileListItem>> ListReadyAsync(string attachedToType, long attachedToId, CancellationToken ct = default);
    /// <summary>Pending → Ready. False if the row is gone or no longer Pending (e.g. cancelled while completing).</summary>
    Task<bool> MarkReadyAsync(long fileAttachmentId, CancellationToken ct = default);

    /// <summary>Records that the file's preview image (<see cref="FileAttachment.ThumbnailKey"/>) is stored.</summary>
    Task SetHasThumbnailAsync(long fileAttachmentId, CancellationToken ct = default) => throw new NotSupportedException();
    Task UpdateMetadataAsync(long fileAttachmentId, int fileTypeId, string? caption, string? notes, int? sortOrder, CancellationToken ct = default);
    Task DeleteAsync(long fileAttachmentId, CancellationToken ct = default);

    /// <summary>Deletes the row only while it is still Pending (never a file that completed meanwhile). True if deleted.</summary>
    Task<bool> DeletePendingAsync(long fileAttachmentId, CancellationToken ct = default);

    /// <summary>Uploads still Pending that started before the cutoff (abandoned: tab closed, never cancelled).</summary>
    Task<IReadOnlyList<FileAttachment>> ListStalePendingAsync(DateTime startedBeforeUtc, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<FileType>> ListTypesAsync(CancellationToken ct = default);

    /// <summary>
    /// Deletes the row only while it is still an unassigned Map drop file uploaded before the cutoff (never one that was
    /// assigned meanwhile). True if deleted.
    /// </summary>
    Task<bool> DeleteExpiredMapDropAsync(long fileAttachmentId, DateTime uploadedBeforeUtc, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>Checks that the entity a file is being attached to exists.</summary>
public interface IFileTargetResolver
{
    Task<bool> ExistsAsync(string attachedToType, long attachedToId, CancellationToken ct = default);
}
