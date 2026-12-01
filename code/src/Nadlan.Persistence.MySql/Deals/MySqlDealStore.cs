using Dapper;
using MySqlConnector;
using Nadlan.Core.Deals;
using Nadlan.Core.Files;
using Nadlan.Core.Validation;

namespace Nadlan.Persistence.MySql.Deals;

/// <summary>Deals (migration 034).</summary>
public sealed class MySqlDealStore : IDealStore
{
    private const string DealSelect = """
        SELECT d.deal_id, d.title, d.deal_status_id, s.code AS status_code, s.name AS status_name, s.map_color AS status_color,
               s.is_closed AS status_is_closed, d.internal_notes, d.price, d.currency_code, d.created_by_user_id,
               u.display_name AS created_by_name, d.created_utc, d.updated_utc, d.closed_utc
        FROM deal d
        JOIN deal_status s ON s.deal_status_id = d.deal_status_id
        LEFT JOIN app_user u ON u.user_id = d.created_by_user_id
        """;

    // What a deal shows of an Asset: type, area, KAEK, OT / plot (Alon, 2026-11-05: how people know a plot), sizes.
    private const string AssetColumns = """
        a.asset_id, pt.name AS property_type,
        (SELECT ga.name FROM asset_parcel ap JOIN parcel p ON p.parcel_id = ap.parcel_id
           JOIN geographic_area ga ON ga.geographic_area_id = p.geographic_area_id
         WHERE ap.asset_id = a.asset_id ORDER BY ap.parcel_id LIMIT 1) AS area,
        (SELECT p.registry_id FROM asset_parcel ap JOIN parcel p ON p.parcel_id = ap.parcel_id
         WHERE ap.asset_id = a.asset_id AND p.registry_id_is_provisional = 0 ORDER BY ap.parcel_id LIMIT 1) AS kaek,
        (SELECT GROUP_CONCAT(DISTINCT CONCAT('OT ', COALESCE(CONCAT(p.ot, COALESCE(p.ot_ext, '')), '—'), ' / Plot ',
                COALESCE(CONCAT(p.plot_number, COALESCE(p.plot_ext, '')), '—')) ORDER BY p.parcel_id SEPARATOR ', ')
         FROM asset_parcel ap JOIN parcel p ON p.parcel_id = ap.parcel_id
         WHERE ap.asset_id = a.asset_id AND (p.ot IS NOT NULL OR p.plot_number IS NOT NULL)) AS ot_plot,
        (SELECT SUM(p.official_area_sqm) FROM asset_parcel ap JOIN parcel p ON p.parcel_id = ap.parcel_id WHERE ap.asset_id = a.asset_id) AS plot_sqm,
        a.house_sqm
        """;

    private const string PartySelect = """
        SELECT p.deal_party_id, p.deal_id, p.contact_id, c.display_name AS contact_name, c.email, COALESCE(c.cell_phone, c.phone) AS phone,
               p.contact_role_id, r.code AS role_code, r.name AS role_name, p.ownership_percent, p.notes, p.can_see_assets,
               u.user_id, sr.name AS user_role_name, u.is_active AS user_is_active, u.last_login_utc
        FROM deal_party p
        JOIN contact c ON c.contact_id = p.contact_id
        JOIN contact_role r ON r.contact_role_id = p.contact_role_id
        LEFT JOIN app_user u ON u.contact_id = p.contact_id
        LEFT JOIN security_role sr ON sr.security_role_id = u.security_role_id
        """;

    private const string TaskSelect = """
        SELECT t.deal_task_id, t.deal_id, t.deal_task_template_id, t.name, t.description, t.group_name, t.sort_order, t.deal_task_status_id,
               s.name AS status_name, s.map_color AS status_color, s.is_closed AS status_is_closed,
               t.waiting_for_role_id, w.name AS waiting_for_role_name, t.reference_text, t.party_note, t.internal_note, t.updated_utc, t.done_utc, t.status_utc
        FROM deal_task t
        JOIN deal_task_status s ON s.deal_task_status_id = t.deal_task_status_id
        LEFT JOIN contact_role w ON w.contact_role_id = t.waiting_for_role_id
        """;

    // Where a document is lives on the file row only (attached_to_*); deal_document adds stage, next handler and version.
    private const string DocumentSelect = """
        SELECT f.file_attachment_id, COALESCE(t.deal_id, f.attached_to_id) AS deal_id, f.attached_to_type, f.attached_to_id,
               f.original_file_name, f.mime_type, f.file_size, f.uploaded_utc, f.uploaded_by_user_id, u.display_name AS uploaded_by_name,
               COALESCE(dd.stage, 'Draft') AS stage, dd.assigned_to_deal_party_id, dd.replaces_file_attachment_id
        FROM file_attachment f
        LEFT JOIN deal_task t ON f.attached_to_type = 'DealTask' AND t.deal_task_id = f.attached_to_id
        LEFT JOIN deal_document dd ON dd.file_attachment_id = f.file_attachment_id
        LEFT JOIN app_user u ON u.user_id = f.uploaded_by_user_id
        WHERE f.upload_status = 'Ready'
        """;

    private readonly MySqlDatabase _db;

    public MySqlDealStore(MySqlDatabase db)
    {
        _db = db;
    }

    private static string? Like(string? text)
        => text is null ? null : "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public async Task<IReadOnlyList<DealListItem>> ListAsync(long? createdByUserId, bool? closed, int? statusId, string? text, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealListItem>(new CommandDefinition("""
            SELECT d.deal_id, d.title, d.deal_status_id, s.name AS status_name, s.map_color AS status_color, s.is_closed AS status_is_closed,
                   (SELECT COUNT(*) FROM deal_asset da WHERE da.deal_id = d.deal_id) AS asset_count,
                   (SELECT GROUP_CONCAT(c.display_name ORDER BY c.display_name SEPARATOR ', ') FROM deal_party p
                      JOIN contact c ON c.contact_id = p.contact_id JOIN contact_role r ON r.contact_role_id = p.contact_role_id
                    WHERE p.deal_id = d.deal_id AND r.code = 'BUYER') AS buyers,
                   (SELECT GROUP_CONCAT(c.display_name ORDER BY c.display_name SEPARATOR ', ') FROM deal_party p
                      JOIN contact c ON c.contact_id = p.contact_id JOIN contact_role r ON r.contact_role_id = p.contact_role_id
                    WHERE p.deal_id = d.deal_id AND r.code = 'SELLER') AS sellers,
                   (SELECT COUNT(*) FROM deal_task t JOIN deal_task_status ts ON ts.deal_task_status_id = t.deal_task_status_id
                    WHERE t.deal_id = d.deal_id AND ts.is_closed = 0) AS open_tasks,
                   d.created_by_user_id, u.display_name AS created_by_name, d.updated_utc
            FROM deal d
            JOIN deal_status s ON s.deal_status_id = d.deal_status_id
            LEFT JOIN app_user u ON u.user_id = d.created_by_user_id
            WHERE (@createdByUserId IS NULL OR d.created_by_user_id = @createdByUserId)
              AND (@closed IS NULL OR s.is_closed = @closed)
              AND (@statusId IS NULL OR d.deal_status_id = @statusId)
              AND (@like IS NULL OR d.title LIKE @like OR EXISTS (SELECT 1 FROM deal_party p JOIN contact c ON c.contact_id = p.contact_id
                                                                 WHERE p.deal_id = d.deal_id AND c.display_name LIKE @like))
            ORDER BY d.updated_utc DESC, d.deal_id DESC
            LIMIT 1000
            """, new { createdByUserId, closed, statusId, like = Like(text) }, cancellationToken: ct))).ToList();
    }

    public async Task<Deal?> GetAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Deal>(new CommandDefinition(DealSelect + " WHERE d.deal_id = @dealId", new { dealId }, cancellationToken: ct));
    }

    public async Task<long> CreateAsync(NewDeal deal, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO deal (title, deal_status_id, created_by_user_id) VALUES (@Title, @DealStatusId, @CreatedByUserId);
            SELECT LAST_INSERT_ID();
            """, deal, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("INSERT INTO deal_asset (deal_id, asset_id, sort_order) VALUES (@id, @AssetId, 0)",
            new { id, deal.AssetId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task UpdateAsync(long dealId, DealUpdate update, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE deal SET title = @Title, deal_status_id = @DealStatusId, internal_notes = @InternalNotes, price = @Price, currency_code = @CurrencyCode,
                   closed_utc = IF((SELECT is_closed FROM deal_status WHERE deal_status_id = @DealStatusId) = 1, COALESCE(closed_utc, UTC_TIMESTAMP(3)), NULL),
                   updated_utc = UTC_TIMESTAMP(3)
            WHERE deal_id = @dealId
            """, new { dealId, update.Title, update.DealStatusId, update.InternalNotes, update.Price, update.CurrencyCode }, cancellationToken: ct));
    }

    private static Task TouchAsync(MySqlConnection conn, MySqlTransaction? tx, long dealId, CancellationToken ct)
        => conn.ExecuteAsync(new CommandDefinition("UPDATE deal SET updated_utc = UTC_TIMESTAMP(3) WHERE deal_id = @dealId", new { dealId }, tx, cancellationToken: ct));

    public async Task<IReadOnlyList<DealAssetRow>> ListAssetsAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealAssetRow>(new CommandDefinition($"""
            SELECT da.sort_order, {AssetColumns}
            FROM deal_asset da
            JOIN asset a ON a.asset_id = da.asset_id
            LEFT JOIN property_type pt ON pt.property_type_id = a.property_type_id
            WHERE da.deal_id = @dealId
            ORDER BY da.sort_order, da.asset_id
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<DealAssetRow>> DescribeAssetsAsync(IReadOnlyList<long> assetIds, CancellationToken ct = default)
    {
        if (assetIds.Count == 0)
        {
            return Array.Empty<DealAssetRow>();
        }

        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealAssetRow>(new CommandDefinition($"""
            SELECT 0 AS sort_order, {AssetColumns}
            FROM asset a
            LEFT JOIN property_type pt ON pt.property_type_id = a.property_type_id
            WHERE a.asset_id IN @assetIds
            """, new { assetIds }, cancellationToken: ct))).ToList();
    }

    public async Task SetAssetsAsync(long dealId, IReadOnlyList<long> assetIds, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM deal_asset WHERE deal_id = @dealId", new { dealId }, tx, cancellationToken: ct));
        for (var i = 0; i < assetIds.Count; i++)
        {
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO deal_asset (deal_id, asset_id, sort_order) VALUES (@dealId, @assetId, @sort)",
                new { dealId, assetId = assetIds[i], sort = i * 10 }, tx, cancellationToken: ct));
        }

        await TouchAsync(conn, tx, dealId, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<DealParty>> ListPartiesAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealParty>(new CommandDefinition(PartySelect + """
             WHERE p.deal_id = @dealId
             ORDER BY r.sort_order, c.display_name, p.deal_party_id
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<long> AddPartyAsync(long dealId, NewDealParty party, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        try
        {
            // Another role of a person already on the deal keeps what the office set for them: "sees the property" off stays
            // off (review 2026-11-25). A new person: sees it.
            var canSeeAssets = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
                "SELECT MIN(can_see_assets) = 1 FROM deal_party WHERE deal_id = @dealId AND contact_id = @ContactId", new { dealId, party.ContactId }, cancellationToken: ct)) ?? true;
            var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO deal_party (deal_id, contact_id, contact_role_id, ownership_percent, notes, created_by_user_id, can_see_assets)
                VALUES (@dealId, @ContactId, @ContactRoleId, @OwnershipPercent, @Notes, @CreatedByUserId, @canSeeAssets);
                SELECT LAST_INSERT_ID();
                """, new { dealId, party.ContactId, party.ContactRoleId, party.OwnershipPercent, party.Notes, party.CreatedByUserId, canSeeAssets }, cancellationToken: ct));
            await TouchAsync(conn, null, dealId, ct);
            return id;
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            throw new DuplicateKeyException("The contact already holds this role on the deal.", ex);
        }
    }

    public async Task<bool> RemovePartyAsync(long dealId, long dealPartyId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var removed = await conn.ExecuteAsync(new CommandDefinition("DELETE FROM deal_party WHERE deal_id = @dealId AND deal_party_id = @dealPartyId",
            new { dealId, dealPartyId }, cancellationToken: ct)) > 0;
        await TouchAsync(conn, null, dealId, ct);
        return removed;
    }

    public async Task<IReadOnlyList<DealTask>> ListTasksAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealTask>(new CommandDefinition(TaskSelect + " WHERE t.deal_id = @dealId ORDER BY t.sort_order, t.deal_task_id",
            new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<DealTaskRole>> ListTaskRolesAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealTaskRole>(new CommandDefinition("""
            SELECT tr.deal_task_id, tr.contact_role_id, r.code AS role_code, r.name AS role_name, tr.can_upload
            FROM deal_task_role tr
            JOIN deal_task t ON t.deal_task_id = tr.deal_task_id
            JOIN contact_role r ON r.contact_role_id = tr.contact_role_id
            WHERE t.deal_id = @dealId
            ORDER BY r.sort_order, r.name
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<DealTask?> GetTaskAsync(long dealTaskId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DealTask>(new CommandDefinition(TaskSelect + " WHERE t.deal_task_id = @dealTaskId",
            new { dealTaskId }, cancellationToken: ct));
    }

    private static Task<int> NextSortAsync(MySqlConnection conn, MySqlTransaction tx, long dealId, CancellationToken ct)
        => conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COALESCE(MAX(sort_order), 0) + 10 FROM deal_task WHERE deal_id = @dealId",
            new { dealId }, tx, cancellationToken: ct));

    private static async Task SetTaskRolesAsync(MySqlConnection conn, MySqlTransaction tx, long dealTaskId, IReadOnlyList<TaskRoleInput> roles, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM deal_task_role WHERE deal_task_id = @dealTaskId", new { dealTaskId }, tx, cancellationToken: ct));
        foreach (var r in roles)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO deal_task_role (deal_task_id, contact_role_id, can_upload) VALUES (@dealTaskId, @ContactRoleId, @CanUpload)",
                new { dealTaskId, r.ContactRoleId, r.CanUpload }, tx, cancellationToken: ct));
        }
    }

    public async Task<int> AddTasksFromTemplatesAsync(long dealId, IReadOnlyList<int> templateIds, int dealTaskStatusId, long? userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var templates = (await conn.QueryAsync<int>(new CommandDefinition(
            "SELECT deal_task_template_id FROM deal_task_template WHERE deal_task_template_id IN @templateIds ORDER BY sort_order, deal_task_template_id",
            new { templateIds }, tx, cancellationToken: ct))).ToList();
        var sort = await NextSortAsync(conn, tx, dealId, ct);
        foreach (var templateId in templates)
        {
            var taskId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO deal_task (deal_id, deal_task_template_id, name, description, group_name, sort_order, deal_task_status_id, created_by_user_id)
                SELECT @dealId, deal_task_template_id, name, description, group_name, @sort, @dealTaskStatusId, @userId
                FROM deal_task_template WHERE deal_task_template_id = @templateId;
                SELECT LAST_INSERT_ID();
                """, new { dealId, templateId, sort, dealTaskStatusId, userId }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO deal_task_role (deal_task_id, contact_role_id, can_upload)
                SELECT @taskId, contact_role_id, can_upload FROM deal_task_template_role WHERE deal_task_template_id = @templateId
                """, new { taskId, templateId }, tx, cancellationToken: ct));
            sort += 10;
        }

        await TouchAsync(conn, tx, dealId, ct);
        await tx.CommitAsync(ct);
        return templates.Count;
    }

    public async Task<long> AddTaskAsync(long dealId, DealTaskInput task, long? userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sort = task.SortOrder > 0 ? task.SortOrder : await NextSortAsync(conn, tx, dealId, ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO deal_task (deal_id, name, description, group_name, sort_order, deal_task_status_id, waiting_for_role_id, reference_text,
                                   party_note, internal_note, created_by_user_id)
            VALUES (@dealId, @Name, @Description, @GroupName, @sort, @DealTaskStatusId, @WaitingForRoleId, @ReferenceText, @PartyNote, @InternalNote, @userId);
            SELECT LAST_INSERT_ID();
            """, new
            {
                dealId, task.Name, task.Description, task.GroupName, sort, task.DealTaskStatusId, task.WaitingForRoleId, task.ReferenceText,
                task.PartyNote, task.InternalNote, userId,
            }, tx, cancellationToken: ct));
        await SetTaskRolesAsync(conn, tx, id, task.Roles, ct);
        await TouchAsync(conn, tx, dealId, ct);
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task UpdateTaskAsync(long dealTaskId, DealTaskInput task, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var dealId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("SELECT deal_id FROM deal_task WHERE deal_task_id = @dealTaskId FOR UPDATE",
            new { dealTaskId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE deal_task SET status_utc = IF(deal_task_status_id = @DealTaskStatusId, status_utc, UTC_TIMESTAMP(3)), -- first: SET reads the new values after
                   name = @Name, description = @Description, group_name = @GroupName, sort_order = @SortOrder,
                   deal_task_status_id = @DealTaskStatusId, waiting_for_role_id = @WaitingForRoleId, reference_text = @ReferenceText,
                   party_note = @PartyNote, internal_note = @InternalNote,
                   done_utc = IF((SELECT is_closed FROM deal_task_status WHERE deal_task_status_id = @DealTaskStatusId) = 1, COALESCE(done_utc, UTC_TIMESTAMP(3)), NULL),
                   updated_utc = UTC_TIMESTAMP(3)
            WHERE deal_task_id = @dealTaskId
            """, new
            {
                dealTaskId, task.Name, task.Description, task.GroupName, task.SortOrder, task.DealTaskStatusId, task.WaitingForRoleId,
                task.ReferenceText, task.PartyNote, task.InternalNote,
            }, tx, cancellationToken: ct));
        await SetTaskRolesAsync(conn, tx, dealTaskId, task.Roles, ct);
        await TouchAsync(conn, tx, dealId, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeleteTaskAsync(long dealId, long dealTaskId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var onDeal = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM deal_task WHERE deal_task_id = @dealTaskId AND deal_id = @dealId FOR UPDATE", new { dealId, dealTaskId }, tx, cancellationToken: ct)) > 0;
        if (!onDeal)
        {
            return false;
        }

        // Its documents (and uploads still in progress) move to the deal itself: office only, nothing lost.
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE file_attachment SET attached_to_type = 'Deal', attached_to_id = @dealId, updated_utc = UTC_TIMESTAMP(3)
            WHERE attached_to_type = 'DealTask' AND attached_to_id = @dealTaskId
            """, new { dealId, dealTaskId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM deal_task WHERE deal_task_id = @dealTaskId", new { dealTaskId }, tx, cancellationToken: ct));
        await TouchAsync(conn, tx, dealId, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<DealDocument>> ListDocumentsAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealDocument>(new CommandDefinition(DocumentSelect + """
              AND ((f.attached_to_type = 'Deal' AND f.attached_to_id = @dealId) OR (f.attached_to_type = 'DealTask' AND t.deal_id = @dealId))
            ORDER BY f.uploaded_utc, f.file_attachment_id
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<DealDocument?> GetDocumentAsync(long fileAttachmentId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DealDocument>(new CommandDefinition(DocumentSelect + """
              AND f.file_attachment_id = @fileAttachmentId
              AND (f.attached_to_type = 'Deal' OR (f.attached_to_type = 'DealTask' AND t.deal_id IS NOT NULL))
            """, new { fileAttachmentId }, cancellationToken: ct));
    }

    public async Task SetDocumentAsync(long fileAttachmentId, DealDocumentUpdate update, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO deal_document (file_attachment_id, stage, assigned_to_deal_party_id, replaces_file_attachment_id)
            VALUES (@fileAttachmentId, @Stage, @AssignedToDealPartyId, @ReplacesFileAttachmentId) AS n
            ON DUPLICATE KEY UPDATE stage = n.stage, assigned_to_deal_party_id = n.assigned_to_deal_party_id,
                                    replaces_file_attachment_id = n.replaces_file_attachment_id, updated_utc = UTC_TIMESTAMP(3)
            """, new { fileAttachmentId, update.Stage, update.AssignedToDealPartyId, update.ReplacesFileAttachmentId }, cancellationToken: ct));
    }

    public async Task MoveDocumentAsync(long fileAttachmentId, string attachedToType, long attachedToId, CancellationToken ct = default)
    {
        var type = attachedToType == FileTargetTypes.DealTask ? FileTargetTypes.DealTask : FileTargetTypes.Deal; // only within deals
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE file_attachment SET attached_to_type = @type, attached_to_id = @attachedToId, updated_utc = UTC_TIMESTAMP(3)
            WHERE file_attachment_id = @fileAttachmentId AND attached_to_type IN ('Deal', 'DealTask')
            """, new { fileAttachmentId, type, attachedToId }, cancellationToken: ct));
    }

    public async Task<long?> DealIdOfTargetAsync(string attachedToType, long attachedToId, CancellationToken ct = default)
    {
        var sql = attachedToType switch
        {
            FileTargetTypes.Deal => "SELECT deal_id FROM deal WHERE deal_id = @attachedToId",
            FileTargetTypes.DealTask => "SELECT deal_id FROM deal_task WHERE deal_task_id = @attachedToId",
            _ => null,
        };
        if (sql is null)
        {
            return null;
        }

        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long?>(new CommandDefinition(sql, new { attachedToId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<SellerSuggestion>> ListLegalOwnersAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<SellerSuggestion>(new CommandDefinition("""
            SELECT plo.contact_id AS ContactId, c.display_name AS DisplayName, MAX(plo.ownership_percent) AS OwnershipPercent,
                   MIN(CASE WHEN p.registry_id_is_provisional = 0 THEN p.registry_id END) AS Kaek
            FROM deal_asset da
            JOIN asset_parcel ap ON ap.asset_id = da.asset_id
            JOIN parcel p ON p.parcel_id = ap.parcel_id
            JOIN parcel_legal_owner plo ON plo.parcel_id = ap.parcel_id
            JOIN contact c ON c.contact_id = plo.contact_id
            WHERE da.deal_id = @dealId
            GROUP BY plo.contact_id, c.display_name
            ORDER BY c.display_name
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    private async Task<IReadOnlyList<DealStatusItem>> StatusesAsync(string table, string idColumn, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealStatusItem>(new CommandDefinition($"""
            SELECT {idColumn} AS Id, code AS Code, name AS Name, map_color AS Color, is_closed AS IsClosed, is_active AS IsActive, sort_order AS SortOrder
            FROM {table} ORDER BY sort_order, name
            """, cancellationToken: ct))).ToList();
    }

    public Task<IReadOnlyList<DealStatusItem>> ListStatusesAsync(CancellationToken ct = default) => StatusesAsync("deal_status", "deal_status_id", ct);

    public Task<IReadOnlyList<DealStatusItem>> ListTaskStatusesAsync(CancellationToken ct = default) => StatusesAsync("deal_task_status", "deal_task_status_id", ct);

    public async Task<IReadOnlyList<DealRoleItem>> ListRolesAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealRoleItem>(new CommandDefinition("""
            SELECT contact_role_id AS Id, code AS Code, name AS Name, is_system AS IsSystem, is_active AS IsActive, sort_order AS SortOrder
            FROM contact_role ORDER BY sort_order, name
            """, cancellationToken: ct))).ToList();
    }

    private sealed record TemplateRoleRow(int DealTaskTemplateId, int ContactRoleId, bool CanUpload);

    public async Task<IReadOnlyList<DealTaskTemplate>> ListTemplatesAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var roles = (await conn.QueryAsync<TemplateRoleRow>(new CommandDefinition("""
            SELECT tr.deal_task_template_id AS DealTaskTemplateId, tr.contact_role_id AS ContactRoleId, tr.can_upload AS CanUpload
            FROM deal_task_template_role tr JOIN contact_role r ON r.contact_role_id = tr.contact_role_id
            ORDER BY r.sort_order, r.name
            """, cancellationToken: ct))).ToLookup(r => r.DealTaskTemplateId);
        return (await conn.QueryAsync<DealTaskTemplate>(new CommandDefinition("""
            SELECT deal_task_template_id, name, description, group_name, sort_order, is_active
            FROM deal_task_template ORDER BY sort_order, name
            """, cancellationToken: ct)))
            .Select(t => t with { Roles = roles[t.DealTaskTemplateId].Select(r => new TaskRoleInput(r.ContactRoleId, r.CanUpload)).ToList() })
            .ToList();
    }

    public async Task<int> SaveTemplateAsync(DealTaskTemplate template, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = template.DealTaskTemplateId;
        if (id == 0)
        {
            id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO deal_task_template (name, description, group_name, sort_order, is_active)
                VALUES (@Name, @Description, @GroupName, @SortOrder, @IsActive);
                SELECT LAST_INSERT_ID();
                """, template, tx, cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE deal_task_template SET name = @Name, description = @Description, group_name = @GroupName, sort_order = @SortOrder,
                       is_active = @IsActive, updated_utc = UTC_TIMESTAMP(3)
                WHERE deal_task_template_id = @DealTaskTemplateId
                """, template, tx, cancellationToken: ct));
        }

        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM deal_task_template_role WHERE deal_task_template_id = @id", new { id }, tx, cancellationToken: ct));
        foreach (var r in template.Roles)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO deal_task_template_role (deal_task_template_id, contact_role_id, can_upload) VALUES (@id, @ContactRoleId, @CanUpload)",
                new { id, r.ContactRoleId, r.CanUpload }, tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<IReadOnlyList<DealHidden>> ListTaskHiddenAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealHidden>(new CommandDefinition("""
            SELECT h.deal_task_id AS ItemId, h.contact_id AS ContactId
            FROM deal_task_hidden h JOIN deal_task t ON t.deal_task_id = h.deal_task_id
            WHERE t.deal_id = @dealId
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<DealHidden>> ListDocumentHiddenAsync(long dealId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<DealHidden>(new CommandDefinition("""
            SELECT h.file_attachment_id AS ItemId, h.contact_id AS ContactId
            FROM deal_document_hidden h
            JOIN file_attachment f ON f.file_attachment_id = h.file_attachment_id
            LEFT JOIN deal_task t ON f.attached_to_type = 'DealTask' AND t.deal_task_id = f.attached_to_id
            WHERE (f.attached_to_type = 'Deal' AND f.attached_to_id = @dealId) OR (f.attached_to_type = 'DealTask' AND t.deal_id = @dealId)
            """, new { dealId }, cancellationToken: ct))).ToList();
    }

    private async Task SetHiddenAsync(string table, string idColumn, long id, IReadOnlyList<long> contactIds, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition($"DELETE FROM {table} WHERE {idColumn} = @id", new { id }, tx, cancellationToken: ct));
        foreach (var contactId in contactIds.Distinct())
        {
            await conn.ExecuteAsync(new CommandDefinition($"INSERT INTO {table} ({idColumn}, contact_id) VALUES (@id, @contactId)",
                new { id, contactId }, tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
    }

    // Table names from these two calls only, never from input.
    public Task SetTaskHiddenAsync(long dealTaskId, IReadOnlyList<long> contactIds, CancellationToken ct = default)
        => SetHiddenAsync("deal_task_hidden", "deal_task_id", dealTaskId, contactIds, ct);

    public Task SetDocumentHiddenAsync(long fileAttachmentId, IReadOnlyList<long> contactIds, CancellationToken ct = default)
        => SetHiddenAsync("deal_document_hidden", "file_attachment_id", fileAttachmentId, contactIds, ct);

    public async Task SetCanSeeAssetsAsync(long dealId, long contactId, bool canSeeAssets, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE deal_party SET can_see_assets = @canSeeAssets WHERE deal_id = @dealId AND contact_id = @contactId",
            new { dealId, contactId, canSeeAssets }, cancellationToken: ct));
        await TouchAsync(conn, null, dealId, ct);
    }

    public async Task<IReadOnlyList<PortalDealRow>> ListDealsOfContactAsync(long contactId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<PortalDealRow>(new CommandDefinition("""
            SELECT d.deal_id AS DealId, d.title AS Title, s.name AS StatusName, s.map_color AS StatusColor, s.is_closed AS StatusIsClosed
            FROM deal d
            JOIN deal_status s ON s.deal_status_id = d.deal_status_id
            WHERE EXISTS (SELECT 1 FROM deal_party p WHERE p.deal_id = d.deal_id AND p.contact_id = @contactId)
            ORDER BY s.is_closed, d.updated_utc DESC, d.deal_id DESC
            """, new { contactId }, cancellationToken: ct))).ToList();
    }

    public async Task<IReadOnlyList<int>> RolesOfContactAsync(long dealId, long contactId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<int>(new CommandDefinition(
            "SELECT DISTINCT contact_role_id FROM deal_party WHERE deal_id = @dealId AND contact_id = @contactId",
            new { dealId, contactId }, cancellationToken: ct))).ToList();
    }

    public async Task<long?> UserOfContactAsync(long contactId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT user_id FROM app_user WHERE contact_id = @contactId",
            new { contactId }, cancellationToken: ct));
    }

    private sealed record RolePermissionRow(int SecurityRoleId, string Code, string Name, int SortOrder, string? Permission);

    public async Task<IReadOnlyList<RoleWithPermissions>> ListSecurityRolesAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<RolePermissionRow>(new CommandDefinition("""
            SELECT r.security_role_id AS SecurityRoleId, r.code AS Code, r.name AS Name, r.sort_order AS SortOrder, p.code AS Permission
            FROM security_role r
            LEFT JOIN role_permission rp ON rp.security_role_id = r.security_role_id
            LEFT JOIN permission p ON p.permission_id = rp.permission_id
            WHERE r.is_active = 1 AND r.is_system = 0
            ORDER BY r.sort_order, r.name
            """, cancellationToken: ct));
        return rows.GroupBy(r => (r.SecurityRoleId, r.Code, r.Name, r.SortOrder))
            .OrderBy(g => g.Key.SortOrder).ThenBy(g => g.Key.Name)
            .Select(g => new RoleWithPermissions(g.Key.SecurityRoleId, g.Key.Code, g.Key.Name, g.Where(r => r.Permission is not null).Select(r => r.Permission!).ToList()))
            .ToList();
    }
}
