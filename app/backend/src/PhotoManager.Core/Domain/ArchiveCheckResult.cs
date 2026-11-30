namespace PhotoManager.Core.Domain;

// Persisted as a string (see PhotoDbContext): renaming a member is a breaking change; adding is safe.
/// <summary>What the archive health check found the last time it read a photo's original back from the archive.</summary>
public enum ArchiveCheckResult
{
    /// <summary>The original decrypted completely and is exactly the content recorded for the photo.</summary>
    Intact,

    /// <summary>The archive object does not exist.</summary>
    Missing,

    /// <summary>
    /// The original could not be decrypted: it is damaged or truncated, it was encrypted with a password the workers do
    /// not have, or the photo's record points at a file that cannot be this photo's.
    /// </summary>
    Unreadable,

    /// <summary>The original decrypted, but its content is not what was recorded for the photo.</summary>
    Changed,
}
