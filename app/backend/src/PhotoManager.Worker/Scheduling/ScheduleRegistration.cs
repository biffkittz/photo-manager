using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Exceptions;

namespace PhotoManager.Worker.Scheduling;

/// <summary>Creates a Temporal Schedule, or updates it if it already exists, retrying while Temporal is unreachable.</summary>
internal static class ScheduleRegistration
{
    /// <summary>Registers <paramref name="schedule"/> under <paramref name="scheduleId"/> (idempotent: every replica does it).</summary>
    /// <param name="client">Temporal client.</param>
    /// <param name="scheduleId">The schedule id.</param>
    /// <param name="schedule">What to run, and when.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="stoppingToken">Stops retrying when the host shuts down.</param>
    /// <returns>A task that completes when the schedule is registered, or after the last attempt failed.</returns>
    public static async Task EnsureAsync(ITemporalClient client, string scheduleId, Schedule schedule, ILogger logger, CancellationToken stoppingToken)
    {
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                try
                {
                    await client.CreateScheduleAsync(scheduleId, schedule);
                    logger.LogInformation("Created schedule {ScheduleId}", scheduleId);
                }
                catch (ScheduleAlreadyRunningException)
                {
                    await client.GetScheduleHandle(scheduleId).UpdateAsync(_ => new ScheduleUpdate(schedule));
                    logger.LogInformation("Updated schedule {ScheduleId}", scheduleId);
                }

                return;
            }
            catch (RpcException ex) when (attempt < 10)
            {
                logger.LogWarning(ex, "Registering schedule {ScheduleId} failed (attempt {Attempt}); retrying", scheduleId, attempt);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 5 * attempt)), stoppingToken);
            }
        }
    }
}
