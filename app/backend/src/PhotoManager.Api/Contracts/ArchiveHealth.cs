namespace PhotoManager.Api.Contracts;

/// <summary>The archive health report on the Actions page (docs/adr/0015-archive-health-check.md).</summary>
/// <param name="Photos">Photos in the library, each with an original in the archive.</param>
/// <param name="CheckedPhotos">Library photos whose original has been read back and checked at least once.</param>
/// <param name="Problems">Library photos whose latest check found the original missing, unreadable or changed.</param>
/// <param name="LastCheckedAt">When an original was last checked, if ever.</param>
/// <param name="AllCheckedSince">When every library photo has been checked: the oldest of their latest checks (every
/// original was read back at or after this time). Null while some have never been checked.</param>
/// <param name="CycleDays">How many days a full pass over the library takes.</param>
/// <param name="ProblemPhotos">The photos with a problem, most recently checked first (at most 50).</param>
public sealed record ArchiveHealth(
    int Photos,
    int CheckedPhotos,
    int Problems,
    DateTimeOffset? LastCheckedAt,
    DateTimeOffset? AllCheckedSince,
    int CycleDays,
    IReadOnlyList<ArchiveProblem> ProblemPhotos);
