using PhotoManager.Core.Domain;

namespace PhotoManager.Core.Tests.Domain;

/// <summary>The pace of the archive health check: a full pass every 90 days, within a daily limit.</summary>
public sealed class ArchiveChecksTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 10)] // a small library is checked whole each night
    [InlineData(25, 25)]
    [InlineData(2250, 25)] // at least one batch
    [InlineData(2251, 26)]
    [InlineData(9000, 100)] // 1/90 of the library
    [InlineData(9001, 101)]
    public void A_run_checks_a_nights_share_of_a_90_day_pass(int library, int expected) =>
        Assert.Equal(expected, ArchiveChecks.PhotosPerRun(library));

    [Theory]
    [InlineData(9000, 0, 100)]
    [InlineData(9000, 100, 100)] // after the nightly run, a run from the Actions page still reads a full share
    [InlineData(9000, 250, 50)] // only what the daily limit (3 shares) still allows
    [InlineData(9000, 300, 0)]
    [InlineData(9000, 450, 0)]
    [InlineData(40, 74, 1)] // reads, not photos: 40 photos can use up a limit of 75 by being read again
    [InlineData(40, 75, 0)]
    [InlineData(10, 30, 0)] // a small library is read whole at most three times a day
    [InlineData(0, 0, 0)]
    public void The_workers_never_read_more_than_three_shares_a_day(int library, int readsLastDay, int expected) =>
        Assert.Equal(expected, ArchiveChecks.Quota(library, readsLastDay, maxReadsPerDay: 2000));

    [Theory]
    [InlineData(9000, 300)]
    [InlineData(60_000, 2000)] // 3 shares of 667 would be 2,001
    [InlineData(10_000_000, 2000)] // photo rows added by a compromised web tier cannot raise the limit past the ceiling
    public void The_daily_limit_never_exceeds_the_workers_ceiling(int library, int expected) =>
        Assert.Equal(expected, ArchiveChecks.DailyLimit(library, maxReadsPerDay: 2000));

    [Fact]
    public void A_ceiling_also_bounds_a_single_run() =>
        Assert.Equal(50, ArchiveChecks.Quota(9000, readsLastDay: 0, maxReadsPerDay: 50));

    [Fact]
    public void A_full_pass_takes_90_days() => Assert.Equal(90, ArchiveChecks.Cycle.TotalDays);
}
