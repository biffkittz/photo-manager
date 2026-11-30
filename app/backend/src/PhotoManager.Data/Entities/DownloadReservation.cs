namespace PhotoManager.Data.Entities;

/// <summary>
/// Photos a worker set aside from the daily download limit before preparing a download (docs/adr/0001-split-keys.md):
/// the ledger the limit is counted from. Written before any original is read, by every attempt (a retry decrypts the
/// originals again), and kept whether the attempt then succeeds or fails. Append-only and written by the workers alone;
/// the web tier cannot read or write it, unlike <c>prepared_downloads</c>, whose rows it creates.
/// </summary>
public sealed class DownloadReservation
{
    /// <summary>Gets or sets the id (UUID v7).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the download being prepared.</summary>
    public Guid DownloadId { get; set; }

    /// <summary>Gets or sets how many originals the attempt may decrypt.</summary>
    public int Photos { get; set; }

    /// <summary>Gets or sets when the photos were set aside.</summary>
    public DateTimeOffset ReservedAt { get; set; }
}
