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

    [Theory]
    [InlineData("2019-07-04/IMG_1234.JPG.encrypted", new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 0, 0x18, 0x45, 0x78, 0x69, 0x66, 0, 0 }, true)]
    [InlineData("2019-07-04/IMG_1234.jpg.encrypted", new byte[] { 0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x68, 0x65, 0x69, 0x63 }, true)] // an iPhone photo saved as .jpg
    [InlineData("2019-07-04/IMG_1234.jpg.encrypted", new byte[] { 0x5C, 0x91, 0x07, 0xE3, 0x2A, 0xB0, 0x4F, 0x19, 0xC6, 0x73, 0x0E, 0xA8 }, false)] // random bytes
    [InlineData("2019-07-04/notes.txt.encrypted", new byte[] { 0x5C, 0x91, 0x07, 0xE3, 0x2A, 0xB0, 0x4F, 0x19, 0xC6, 0x73, 0x0E, 0xA8 }, true)] // not named as an image
    public void A_legacy_file_named_as_an_image_must_start_like_a_photo(string key, byte[] head, bool expected)
    {
        // A wrong password passes the legacy padding check about once in 256 files, decrypting to random bytes.
        Assert.Equal(expected, ArchiveCheckActivities.LooksLikeItsName(key, head));
    }
}
