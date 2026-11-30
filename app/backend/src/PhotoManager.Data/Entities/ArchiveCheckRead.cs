namespace PhotoManager.Data.Entities;

/// <summary>
/// One read of an original by the archive health check (docs/adr/0015-archive-health-check.md): the ledger its daily
/// limit is counted from. Every attempt is recorded before the archive is touched, retries and repeat reads of the same
/// photo included, so the count is of reads, not of photos. Append-only and written by the workers alone; the web tier
/// cannot read or write it.
/// </summary>
public sealed class ArchiveCheckRead
{
    /// <summary>Gets or sets the id (UUID v7).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the photo whose original was read.</summary>
    public Guid PhotoId { get; set; }

    /// <summary>Gets or sets when the read began.</summary>
    public DateTimeOffset ReadAt { get; set; }
}
