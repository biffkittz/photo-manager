using Microsoft.Extensions.Options;
using PhotoManager.Core.Workflows;
using Temporalio.Client;
using Temporalio.Client.Schedules;

namespace PhotoManager.Worker.Scheduling;

/// <summary>
/// Registers the nightly archive health check as a Temporal Schedule at startup (create, or update if it already
/// exists), like <see cref="NightlyReindexScheduler"/>. It runs a couple of hours after the re-index, so photos the
/// re-index just found missing or replaced are already recorded as such.
/// </summary>
/// <param name="client">Temporal client.</param>
/// <param name="options">Worker options.</param>
/// <param name="logger">Logger.</param>
public sealed class NightlyArchiveCheckScheduler(ITemporalClient client, IOptions<WorkerOptions> options, ILogger<NightlyArchiveCheckScheduler> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.NightlyArchiveCheckEnabled)
        {
            logger.LogInformation("Nightly archive check schedule disabled by configuration");
            return;
        }

        await ScheduleRegistration.EnsureAsync(client, WorkflowIds.NightlyArchiveCheckSchedule, Build(options.Value), logger, stoppingToken);
    }

    /// <summary>
    /// The schedule. It starts <see cref="Workflows.NightlyArchiveCheckWorkflow"/>, never the check itself: a schedule
    /// appends the scheduled time to the workflow ID, which would let a nightly check overlap one started by hand.
    /// </summary>
    /// <param name="options">Worker options.</param>
    /// <returns>The schedule.</returns>
    internal static Schedule Build(WorkerOptions options) =>
        new(
            Action: ScheduleActionStartWorkflow.Create(
                WorkflowTypes.NightlyArchiveCheck,
                [],
                new WorkflowOptions(WorkflowIds.NightlyArchiveCheck, TaskQueues.Batch)),
            Spec: new ScheduleSpec
            {
                CronExpressions = [options.NightlyArchiveCheckCron],
                Jitter = TimeSpan.FromMinutes(30),
            })
        {
            Policy = new SchedulePolicy
            {
                Overlap = Temporalio.Api.Enums.V1.ScheduleOverlapPolicy.Skip,
                CatchupWindow = TimeSpan.FromHours(1),
            },
        };
}
