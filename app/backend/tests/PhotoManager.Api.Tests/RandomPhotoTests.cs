using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PhotoManager.Api.Contracts;
using PhotoManager.Api.Tests.Support;
using PhotoManager.Core.Domain;

namespace PhotoManager.Api.Tests;

/// <summary>"Random photos": a new pick of library photos on every request.</summary>
[Collection(ApiCollection.Name)]
public sealed class RandomPhotoTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Picks_as_many_different_library_photos_as_asked_for()
    {
        await Seed.PhotosAsync(
            factory,
            new PhotoSeed(),
            new PhotoSeed(),
            new PhotoSeed(),
            new PhotoSeed(Status: PhotoStatus.Duplicate),
            new PhotoSeed(Status: PhotoStatus.Failed),
            new PhotoSeed(Status: PhotoStatus.Processing));
        var client = factory.ClientFor(ApiFactory.MemberId);

        var three = await PickAsync(client, 3);
        Assert.Equal(3, three.Count);
        Assert.Equal(3, three.Select(p => p.Id).Distinct().Count());

        // The most anyone can ask for: every library photo when there are fewer, and only library photos.
        var most = await PickAsync(client, 50);
        var ids = most.Select(p => p.Id).ToList();
        var (readyCount, statuses) = await factory.WithDbAsync(async db => (
            await db.Photos.CountAsync(p => p.Status == PhotoStatus.Ready, Ct),
            await db.Photos.Where(p => ids.Contains(p.Id)).Select(p => p.Status).Distinct().ToListAsync(Ct)));
        Assert.Equal(Math.Min(50, readyCount), ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal([PhotoStatus.Ready], statuses);
    }

    [Fact]
    public async Task Every_request_is_a_new_pick_that_is_never_cached()
    {
        await Seed.PhotosAsync(factory, [.. Enumerable.Range(0, 5).Select(_ => new PhotoSeed())]);
        var client = factory.ClientFor(ApiFactory.MemberId);

        using (var response = await client.GetAsync("/api/photos/random?count=1", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
        }

        // With at least five photos, 30 picks of one are all the same photo with a chance of at most 5^-29.
        var seen = new HashSet<Guid>();
        for (var i = 0; i < 30; i++)
        {
            seen.Add(Assert.Single(await PickAsync(client, 1)).Id);
        }

        Assert.True(seen.Count > 1, "Every pick was the same photo.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("?count=0")]
    [InlineData("?count=51")]
    [InlineData("?count=-1")]
    [InlineData("?count=many")]
    public async Task Asks_for_1_to_50_photos(string query)
    {
        var response = await factory.ClientFor(ApiFactory.MemberId).GetAsync($"/api/photos/random{query}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Only_signed_in_people_get_random_photos()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.ClientFor(null).GetAsync("/api/photos/random?count=5", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(ApiFactory.StrangerId).GetAsync("/api/photos/random?count=5", Ct)).StatusCode);
    }

    private static async Task<List<PhotoSummary>> PickAsync(HttpClient client, int count) =>
        await client.GetFromJsonAsync<List<PhotoSummary>>($"/api/photos/random?count={count}", Json, Ct) ?? [];
}
