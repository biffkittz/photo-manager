using PhotoManager.Core.Domain;

namespace PhotoManager.Api.Contracts;

/// <summary>A library photo whose latest archive health check found a problem.</summary>
/// <param name="Id">The photo.</param>
/// <param name="FileName">Its name in the library.</param>
/// <param name="Result">What the check found (never <see cref="ArchiveCheckResult.Intact"/>).</param>
/// <param name="CheckedAt">When it was last checked.</param>
/// <param name="IntactAt">When it was last found intact, if ever.</param>
/// <param name="CanKeep">
/// True for a legacy original found changed: an admin who replaced it on purpose (for example with protect.ps1) may keep
/// the new file. v2 files are sealed to their photo, so a changed one is always the wrong file and can only be restored.
/// </param>
public sealed record ArchiveProblem(Guid Id, string FileName, ArchiveCheckResult Result, DateTimeOffset CheckedAt, DateTimeOffset? IntactAt, bool CanKeep);
