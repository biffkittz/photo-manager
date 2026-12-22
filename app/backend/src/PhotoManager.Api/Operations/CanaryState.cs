using Microsoft.EntityFrameworkCore;
using PhotoManager.Core.Operations;
using PhotoManager.Data;

namespace PhotoManager.Api.Operations;

/// <summary>
/// The fault drill the canary endpoint follows, read from the database at most every few seconds so repeated probes
/// do not become repeated queries.
/// </summary>
/// <param name="time">Clock.</param>
public sealed class CanaryState(TimeProvider time) : IDisposable
{
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private CacheEntry? _cache;

    /// <summary>Gets the scenario of the drill running now, if any.</summary>
    /// <param name="db">The database.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The scenario, or <see langword="null"/>.</returns>
    public async Task<FaultScenario?> ScenarioAsync(PhotoDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var cached = Volatile.Read(ref _cache);
        if (cached is not null && time.GetUtcNow() - cached.ReadAt < Freshness)
        {
            return cached.Scenario;
        }

        await _refresh.WaitAsync(cancellationToken);
        try
        {
            var now = time.GetUtcNow();
            cached = Volatile.Read(ref _cache);
            if (cached is null || now - cached.ReadAt >= Freshness)
            {
                var scenario = await db.OpsFaultDrills.AsNoTracking()
                    .Where(d => d.StoppedAt == null && d.StartedAt <= now && d.EndsAt > now)
                    .OrderByDescending(d => d.StartedAt)
                    .Select(d => (FaultScenario?)d.Scenario)
                    .FirstOrDefaultAsync(cancellationToken);
                cached = new CacheEntry(scenario, now);
                Volatile.Write(ref _cache, cached);
            }

            return cached.Scenario;
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _refresh.Dispose();

    /// <summary>Forgets the cached drill (after an admin starts or stops one, so this replica follows at once).</summary>
    public void Invalidate() => Volatile.Write(ref _cache, null);

    private sealed record CacheEntry(FaultScenario? Scenario, DateTimeOffset ReadAt);
}
