using PhotoManager.Core.Domain;

namespace PhotoManager.Data.Entities;

/// <summary>
/// The archive health check's record of one photo's original (docs/adr/0015-archive-health-check.md): the content the
/// original must have, and what the latest check found. Written only by the workers, which read the original back,
/// decrypt it and compare it with that content; the web tier only reads it, for the Actions page.
/// </summary>
/// <remarks>
/// A row without a result is an expectation only: a re-index found the photo's archive file replaced before any check
/// had read it, and handed over the content hash recorded for the photo before clearing it, so the replacement is
/// still compared with what was archived.
/// </remarks>
public sealed class ArchiveCheck
{
    /// <summary>Gets or sets the photo.</summary>
    public Guid PhotoId { get; set; }

    /// <summary>Gets or sets what the latest check found, or <see langword="null"/> when no check has read it yet.</summary>
    public ArchiveCheckResult? Result { get; set; }

    /// <summary>Gets or sets when the original was last checked, whatever the result (<see langword="null"/> before the first check).</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>Gets or sets when the original was last found intact, if ever.</summary>
    public DateTimeOffset? IntactAt { get; set; }

    /// <summary>
    /// Gets or sets the content hash (SHA-256, lowercase hex) the original must have: once set, the authority for every
    /// later check, whatever the photo record says. It is the photo's recorded hash, or for an archive file whose
    /// content was never recorded, the hash read at its first check. Only an admin's "keep the new file" changes it.
    /// </summary>
    public string? Sha256 { get; set; }

    /// <summary>
    /// Gets or sets the content hash the latest check found, when the file decrypted: what "keep the new file" accepts
    /// for an original found <see cref="ArchiveCheckResult.Changed"/>.
    /// </summary>
    public string? FoundSha256 { get; set; }

    /// <summary>
    /// Gets or sets the archive ETag of the file the latest check read (for an expectation only, of the file whose
    /// content was recorded). A photo whose current ETag differs was replaced since, and is checked first.
    /// </summary>
    public string? ArchiveETag { get; set; }

    /// <summary>Gets or sets the photo (navigation).</summary>
    public Photo Photo { get; set; } = null!;
}
