namespace PhotoManager.Worker.Activities;

/// <summary>
/// A v2 archive file that decrypts but is not the photo's own: the metadata sealed into it with the archive password
/// names another photo (or none). Someone with write access to the bucket can copy one valid file over another without
/// knowing the password; the sealed photo id is what gives such a swap away.
/// </summary>
public sealed class ArchiveFileMismatchException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveFileMismatchException"/> class.</summary>
    public ArchiveFileMismatchException()
        : base("The archived file is not this photo's.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ArchiveFileMismatchException"/> class.</summary>
    /// <param name="message">The message.</param>
    public ArchiveFileMismatchException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ArchiveFileMismatchException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ArchiveFileMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
