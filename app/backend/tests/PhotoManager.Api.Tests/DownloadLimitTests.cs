using Npgsql;
using PhotoManager.Api.Tests.Support;

namespace PhotoManager.Api.Tests;

/// <summary>
/// What the web tier's database role can do about the daily download limit (docs/adr/0001-split-keys.md): nothing. The
/// workers count it from a ledger it can neither read nor write.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DownloadLimitTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_web_tier_can_create_download_records_with_any_values_but_never_touch_the_ledger()
    {
        await using var connection = new NpgsqlConnection(factory.WebConnectionString);
        await connection.OpenAsync(Ct);

        // It creates download records, and nothing stops a compromised web tier from filling in what workers normally
        // write (a far-future prepared_at, a huge skipped count): which is why the limit is never counted from them.
        var forged = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO prepared_downloads (id, requested_by, requested_by_id, photo_ids, status, file_name, content_type, skipped_count, prepared_at, created_at, updated_at, expires_at)
            VALUES (@id, 'forger', 1001, '{}', 'Ready', 'x.zip', 'application/zip', 1000000000, now() + interval '10 years', now(), now(), now() + interval '1 day')
            """,
            connection))
        {
            insert.Parameters.AddWithValue("id", forged);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync(Ct));
        }

        string[] tampering =
        [
            "SELECT count(*) FROM download_reservations",
            "DELETE FROM download_reservations",
            "UPDATE download_reservations SET reserved_at = now() - interval '2 days'",
            "INSERT INTO download_reservations (id, download_id, photos, reserved_at) VALUES (gen_random_uuid(), @id, 1, now() - interval '2 days')",
        ];
        foreach (var sql in tampering)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", forged);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }
}
