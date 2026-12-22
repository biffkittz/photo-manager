using System.Text.RegularExpressions;
using Npgsql;

namespace PhotoManager.Migrator;

/// <summary>
/// Creates PostgreSQL roles for the app's managed identities and grants least privilege. Neither tier may
/// DELETE anything or alter the schema; the web tier can only append to the audit trail and cannot read it back;
/// the workers cannot touch it, nor the family members and albums, which only the web tier uses. The archive health
/// checks are the workers' alone to write; the web tier only reads them. The ledgers the daily limits on archive reads
/// and downloads are counted from are append-only for the workers and invisible to the web tier. The operations agent's
/// reviews are written by the workers and read by the web tier; its conversations, tool calls and the ledger of its
/// daily limits are the workers' alone; its fault drills are started and stopped by the web tier and only read by the
/// workers. Only the migrator identity (the server's Entra administrator) owns the tables.
/// </summary>
public static partial class RoleProvisioner
{
    private static readonly string[] DataTables = ["photos", "maintenance_jobs", "prepared_downloads", "archive_checks"];

    // Append-only for the workers, invisible to the web tier: the daily limits on archive health check reads, on
    // downloads and on operations reviews are counted from them, so a compromised web tier can neither forge nor clear
    // what they record.
    private static readonly string[] WorkerLedgers = ["archive_check_reads", "download_reservations", "ops_review_runs"];

    // The operations agent's reviews (docs/adr/0016-operations-agent.md): the workers write them, the Operations page
    // reads them.
    private static readonly string[] OpsReviewTables = ["ops_reviews", "ops_evidence", "ops_findings", "ops_review_events"];

    // The models' conversations and tool calls: raw model output and arguments, needed only by the workers to resume a
    // review, so the web tier gets no access.
    private static readonly string[] OpsWorkerTables = ["ops_transcripts", "ops_tool_calls"];

    /// <summary>
    /// The only photo columns the web tier may change: upload status (start failures and retries), descriptions and
    /// requests for processing, plus the derived search keywords and the timestamp. Where a photo lives in the
    /// archive, how it is encrypted, its content hash and its owner are written by the workers alone, so a
    /// compromised web tier cannot point a photo at another archive object for a worker to decrypt.
    /// </summary>
    public static IReadOnlyList<string> WebEditablePhotoColumns { get; } =
    [
        "status",
        "status_detail",
        "description",
        "description_source",
        "description_model",
        "description_state",
        "rendition_state",
        "search_keywords",
        "updated_at",
    ];

    /// <summary>Ensures each role exists (via the <c>postgres</c> database) and applies grants in the app database.</summary>
    public static async Task ProvisionAsync(NpgsqlDataSource adminDataSource, NpgsqlDataSource appDataSource, string databaseName, IReadOnlyList<AppRole> roles, CancellationToken cancellationToken)
    {
        // Identifiers cannot be bound as parameters, so names are validated strictly and then quoted.
        if (!RoleName().IsMatch(databaseName))
        {
            throw new InvalidOperationException($"Invalid database name '{databaseName}'.");
        }

        foreach (var role in roles)
        {
            if (!RoleName().IsMatch(role.Name) || role.ObjectId == Guid.Empty)
            {
                throw new InvalidOperationException($"Invalid application role definition '{role.Name}'.");
            }

            await using (var connection = await adminDataSource.OpenConnectionAsync(cancellationToken))
            {
                await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname = @name", connection);
                exists.Parameters.AddWithValue("name", role.Name);
                if (await exists.ExecuteScalarAsync(cancellationToken) is null)
                {
                    // Azure Database for PostgreSQL function that maps an Entra service principal to a login role.
                    await using var create = new NpgsqlCommand("SELECT * FROM pgaadauth_create_principal_with_oid(@name, @oid, 'service', false, false)", connection);
                    create.Parameters.AddWithValue("name", role.Name);
                    create.Parameters.AddWithValue("oid", role.ObjectId.ToString());
                    await create.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            var quotedRole = $"\"{role.Name}\"";

            // Revoke, then grant exactly what the tier needs, in one transaction: grants are additive, so this is
            // what makes a narrowed privilege set actually take effect on databases provisioned earlier. (Revoking a
            // table privilege also revokes the matching column privileges.)
            var statements = new List<string>
            {
                $"REVOKE ALL ON {string.Join(", ", DataTables)}, {string.Join(", ", WorkerLedgers)}, {string.Join(", ", OpsReviewTables)}, {string.Join(", ", OpsWorkerTables)}, ops_fault_drills, audit_events, family_members, albums, album_photos FROM {quotedRole}",
                $"GRANT CONNECT ON DATABASE \"{databaseName}\" TO {quotedRole}",
                $"GRANT USAGE ON SCHEMA public TO {quotedRole}",
                $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {quotedRole}",
            };

            if (role.Kind == AppRoleKind.Web)
            {
                statements.AddRange(
                [
                    $"GRANT SELECT, INSERT, UPDATE ON maintenance_jobs TO {quotedRole}",

                    // People invited from the People page (admins manage them; sign-in reads them). Workers never need
                    // them, so they get no access at all.
                    $"GRANT SELECT, INSERT, UPDATE ON family_members TO {quotedRole}",
                    $"GRANT SELECT, INSERT ON photos TO {quotedRole}",
                    $"GRANT UPDATE ({string.Join(", ", WebEditablePhotoColumns)}) ON photos TO {quotedRole}",

                    // Albums are shared by the family: create, rename, choose a cover, delete (deleted_at) and add or
                    // remove photos (removed_at). Nothing else about them changes, and nothing is ever deleted.
                    $"GRANT SELECT, INSERT ON albums, album_photos TO {quotedRole}",
                    $"GRANT UPDATE (name, cover_photo_id, deleted_at, updated_at) ON albums TO {quotedRole}",
                    $"GRANT UPDATE (added_at, removed_at) ON album_photos TO {quotedRole}",

                    // Downloads: create them, read them, and record a failed start; preparing them is worker work. Rows
                    // the web tier inserts can carry any values, so the workers never count the daily limit from them
                    // (download_reservations).
                    $"GRANT SELECT, INSERT ON prepared_downloads TO {quotedRole}",
                    $"GRANT UPDATE (status, error, updated_at) ON prepared_downloads TO {quotedRole}",

                    // The audit trail is append-only for the web tier. SELECT on the id column only: EF Core reads
                    // the generated id back (INSERT ... RETURNING id), but past events stay unreadable.
                    $"GRANT INSERT ON audit_events TO {quotedRole}",
                    $"GRANT SELECT (id) ON audit_events TO {quotedRole}",

                    // Archive health checks (Actions page): read only. Their results are written by the workers alone,
                    // and the ledger of reads that bounds how fast the archive is read back is not the web tier's at all.
                    $"GRANT SELECT ON archive_checks TO {quotedRole}",
                    // Operations reviews: read only (the workers write them). The models' conversations and tool calls,
                    // and the ledger of the agent's daily limits, are not the web tier's at all.
                    $"GRANT SELECT ON {string.Join(", ", OpsReviewTables)} TO {quotedRole}",
                    // Fault drills: admins start them and stop them early; nothing else about a drill changes.
                    $"GRANT SELECT, INSERT ON ops_fault_drills TO {quotedRole}",
                    $"GRANT UPDATE (stopped_at, stopped_by) ON ops_fault_drills TO {quotedRole}",
                ]);
            }
            else
            {
                statements.Add($"GRANT SELECT, INSERT, UPDATE ON {string.Join(", ", DataTables)} TO {quotedRole}");
                statements.Add($"GRANT SELECT, INSERT ON {string.Join(", ", WorkerLedgers)} TO {quotedRole}");
                statements.Add($"GRANT SELECT, INSERT, UPDATE ON {string.Join(", ", OpsReviewTables)}, {string.Join(", ", OpsWorkerTables)} TO {quotedRole}");
                statements.Add($"GRANT SELECT ON ops_fault_drills TO {quotedRole}");
            }

            await using var appConnection = await appDataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await appConnection.BeginTransactionAsync(cancellationToken);
            foreach (var sql in statements)
            {
                await using var command = new NpgsqlCommand(sql, appConnection, transaction);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,62}$")]
    private static partial Regex RoleName();
}
