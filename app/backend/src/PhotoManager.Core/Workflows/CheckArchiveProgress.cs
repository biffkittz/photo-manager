namespace PhotoManager.Core.Workflows;

/// <summary>Counters accumulated by an archive health check.</summary>
/// <param name="Intact">Originals that decrypted to exactly their recorded content.</param>
/// <param name="Missing">Originals not found in the archive.</param>
/// <param name="Unreadable">Originals that could not be decrypted.</param>
/// <param name="Changed">Originals whose content differs from what was recorded.</param>
/// <param name="NotChecked">Photos that could not be checked (the archive or database was unavailable); they are still
/// due, so the next check tries them again.</param>
public sealed record CheckArchiveProgress(int Intact = 0, int Missing = 0, int Unreadable = 0, int Changed = 0, int NotChecked = 0)
{
    /// <summary>Gets how many originals were read and judged.</summary>
    /// <returns>The count.</returns>
    public int Checked() => Intact + Problems();

    /// <summary>Gets how many originals have a problem.</summary>
    /// <returns>The count.</returns>
    public int Problems() => Missing + Unreadable + Changed;
}
