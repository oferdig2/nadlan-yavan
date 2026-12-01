using Dapper;
using Nadlan.Core.Files;

namespace Nadlan.Persistence.MySql.Files;

public sealed class MySqlFileAttachmentStore : IFileAttachmentStore
{
    private readonly MySqlDatabase _db;

    public MySqlFileAttachmentStore(MySqlDatabase db)
    {
        _db = db;
    }

    public async Task<long> InsertPendingAsync(FileAttachment file, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO file_attachment (file_type_id, attached_to_type, attached_to_id, storage_key, original_file_name,
                                         mime_type, file_size, upload_status, s3_upload_id, uploaded_by_user_id)
            VALUES (@FileTypeId, @AttachedToType, @AttachedToId, @StorageKey, @OriginalFileName,
                    @MimeType, @FileSize, @UploadStatus, @S3UploadId, @UploadedByUserId);
            SELECT LAST_INSERT_ID();
            """, file, cancellationToken: ct));
    }

    public async Task<FileAttachment?> GetAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<FileAttachment>(new CommandDefinition("""
            SELECT file_attachment_id, file_type_id, attached_to_type, attached_to_id, storage_key, original_file_name,
                   mime_type, file_size, caption, notes, sort_order, upload_status, s3_upload_id, uploaded_by_user_id, uploaded_utc, has_thumbnail
            FROM file_attachment WHERE file_attachment_id = @fileAttachmentId
            """, new { fileAttachmentId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<FileListItem>> ListReadyAsync(string attachedToType, long attachedToId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<FileListItem>(new CommandDefinition("""
            SELECT f.file_attachment_id, f.file_type_id, t.code AS file_type_code, t.name AS file_type_name, t.category,
                   f.attached_to_type, f.attached_to_id, f.storage_key, f.original_file_name, f.mime_type, f.file_size,
                   f.caption, f.notes, f.sort_order, f.uploaded_utc, f.has_thumbnail, m.taken_local, vr.status AS video_status, vr.small_key AS video_small_key, vr.large_key AS video_large_key, vr.heights_json AS video_heights_json, COALESCE(vr.takeoff_offset_m, 0) AS video_offset_m, vr.duration_ms AS video_duration_ms,
                   (vr.original_key IS NOT NULL AND vr.original_deleted_utc IS NULL AND vr.status <> 'Failed') AS video_has_original
            FROM file_attachment f
            JOIN file_type t ON t.file_type_id = f.file_type_id
            LEFT JOIN file_media_metadata m ON m.file_attachment_id = f.file_attachment_id
            LEFT JOIN video_rendition vr ON vr.file_attachment_id = f.file_attachment_id
            WHERE f.attached_to_type = @attachedToType AND f.attached_to_id = @attachedToId AND f.upload_status = 'Ready'
            ORDER BY t.sort_order, COALESCE(f.sort_order, 2147483647), f.uploaded_utc
            """, new { attachedToType, attachedToId }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<bool> MarkReadyAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE file_attachment
            SET upload_status = 'Ready', s3_upload_id = NULL, completed_utc = UTC_TIMESTAMP(3), updated_utc = UTC_TIMESTAMP(3)
            WHERE file_attachment_id = @fileAttachmentId AND upload_status = 'Pending'
            """, new { fileAttachmentId }, cancellationToken: ct)) == 1;
    }

    public async Task SetHasThumbnailAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE file_attachment SET has_thumbnail = 1 WHERE file_attachment_id = @fileAttachmentId", new { fileAttachmentId }, cancellationToken: ct));
    }

    public async Task UpdateMetadataAsync(long fileAttachmentId, int fileTypeId, string? caption, string? notes, int? sortOrder, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE file_attachment
            SET file_type_id = @fileTypeId, caption = @caption, notes = @notes, sort_order = @sortOrder, updated_utc = UTC_TIMESTAMP(3)
            WHERE file_attachment_id = @fileAttachmentId
            """, new { fileAttachmentId, fileTypeId, caption, notes, sortOrder }, cancellationToken: ct));
    }

    public async Task DeleteAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM file_attachment WHERE file_attachment_id = @fileAttachmentId", new { fileAttachmentId }, cancellationToken: ct));
    }

    public async Task<bool> DeletePendingAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM file_attachment WHERE file_attachment_id = @fileAttachmentId AND upload_status = 'Pending'",
            new { fileAttachmentId }, cancellationToken: ct)) == 1;
    }

    public async Task<IReadOnlyList<FileAttachment>> ListStalePendingAsync(DateTime startedBeforeUtc, int limit, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<FileAttachment>(new CommandDefinition("""
            SELECT file_attachment_id, file_type_id, attached_to_type, attached_to_id, storage_key, original_file_name,
                   mime_type, file_size, caption, notes, sort_order, upload_status, s3_upload_id, uploaded_by_user_id, uploaded_utc, has_thumbnail
            FROM file_attachment
            WHERE upload_status = 'Pending' AND uploaded_utc < @startedBeforeUtc
            ORDER BY uploaded_utc
            LIMIT @limit
            """, new { startedBeforeUtc, limit }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<bool> DeleteExpiredMapDropAsync(long fileAttachmentId, DateTime uploadedBeforeUtc, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM file_attachment
            WHERE file_attachment_id = @fileAttachmentId AND attached_to_type = 'MapDrop' AND uploaded_utc < @uploadedBeforeUtc
            """, new { fileAttachmentId, uploadedBeforeUtc }, cancellationToken: ct)) == 1;
    }

    public async Task<IReadOnlyList<FileType>> ListTypesAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<FileType>(new CommandDefinition("""
            SELECT file_type_id AS Id, code AS Code, name AS Name, category AS Category, is_active AS IsActive, sort_order AS SortOrder
            FROM file_type ORDER BY sort_order, name
            """, cancellationToken: ct));
        return rows.ToList();
    }
}

public sealed class MySqlFileTargetResolver : IFileTargetResolver
{
    // Fixed map: the table name never comes from input.
    private static readonly Dictionary<string, (string Table, string Id)> Targets = new(StringComparer.Ordinal)
    {
        [FileTargetTypes.Parcel] = ("parcel", "parcel_id"),
        [FileTargetTypes.Asset] = ("asset", "asset_id"),
        [FileTargetTypes.Portfolio] = ("portfolio", "portfolio_id"),
        [FileTargetTypes.Contact] = ("contact", "contact_id"),
        [FileTargetTypes.User] = ("app_user", "user_id"),
        [FileTargetTypes.MapDrop] = ("app_user", "user_id"), // the uploader
        [FileTargetTypes.Deal] = ("deal", "deal_id"),
        [FileTargetTypes.DealTask] = ("deal_task", "deal_task_id"),
    };

    private readonly MySqlDatabase _db;

    public MySqlFileTargetResolver(MySqlDatabase db)
    {
        _db = db;
    }

    public async Task<bool> ExistsAsync(string attachedToType, long attachedToId, CancellationToken ct = default)
    {
        if (!Targets.TryGetValue(attachedToType, out var target))
        {
            return false;
        }

        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM {target.Table} WHERE {target.Id} = @attachedToId", new { attachedToId }, cancellationToken: ct)) > 0;
    }
}
