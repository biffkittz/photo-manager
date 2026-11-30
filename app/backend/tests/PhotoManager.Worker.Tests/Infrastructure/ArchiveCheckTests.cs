using PhotoManager.Core.Domain;
using PhotoManager.Data.Entities;
using PhotoManager.Worker.Activities;

namespace PhotoManager.Worker.Tests.Infrastructure;

/// <summary>What the archive health check compares an original with (the reads themselves run in the integration tests).</summary>
public sealed class ArchiveCheckTests
{
    private const string Recorded = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Kept = "2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public void Once_the_check_holds_what_an_original_must_be_the_photo_record_no_longer_decides()
    {
        // The photo record's hash is cleared by a re-index that finds the file replaced, and then set from the new
        // content by the thumbnail backfill: neither may change what the check compares with.
        var check = new ArchiveCheck { Result = ArchiveCheckResult.Intact, Sha256 = Kept };

        Assert.Equal(Kept, ArchiveCheckActivities.ExpectedSha256(Recorded, check));
        Assert.Equal(Kept, ArchiveCheckActivities.ExpectedSha256(null, check));

        // An expectation handed over by a re-index (no check yet) counts the same.
        Assert.Equal(Kept, ArchiveCheckActivities.ExpectedSha256(null, new ArchiveCheck { Sha256 = Kept }));
    }

    [Fact]
    public void Before_its_first_check_an_original_must_match_the_photos_recorded_hash()
    {
        Assert.Equal(Recorded, ArchiveCheckActivities.ExpectedSha256(Recorded, null));

        // A check that found the file damaged or gone before any hash was known learned nothing to compare with.
        Assert.Equal(Recorded, ArchiveCheckActivities.ExpectedSha256(Recorded, new ArchiveCheck { Result = ArchiveCheckResult.Missing }));

        // Nothing recorded at all (a legacy file never decoded): the first intact read sets it.
        Assert.Null(ArchiveCheckActivities.ExpectedSha256(null, null));
    }
}
