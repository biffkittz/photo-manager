using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PhotoManager.Core.Operations;
using PhotoManager.Core.Workflows;
using PhotoManager.Data;
using PhotoManager.Worker.Workflows;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace PhotoManager.Worker.Operations;

/// <summary>
/// Calls the site's canary endpoint (<c>GET /api/ops/canary</c>) every minute (docs/adr/0016-operations-agent.md), so
/// the operations agent always has steady end-to-end traffic to judge, and a fault drill on the canary produces real
/// telemetry: the request in Application Insights, the worker's failed dependency call, and a warning in its logs. While
/// the failing-workflow drill runs it also starts the canary workflow, once a minute across all replicas.
/// </summary>
/// <param name="http">HTTP clients.</param>
/// <param name="scopes">Scopes (the database is scoped).</param>
/// <param name="temporal">Temporal client.</param>
/// <param name="options">Agent settings.</param>
/// <param name="time">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class CanaryProber(
    IHttpClientFactory http,
    IServiceScopeFactory scopes,
    ITemporalClient temporal,
    IOptions<OpsOptions> options,
    TimeProvider time,
    ILogger<CanaryProber> logger) : BackgroundService
{
    /// <summary>The name of the canary's HTTP client.</summary>
    public const string HttpClientName = "ops-canary";

    /// <summary>Probes once: calls the canary, and starts the canary workflow while its drill runs.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task ProbeAsync(CancellationToken cancellationToken)
    {
        if (options.Value.CanaryUrl is { } url)
        {
            await CallAsync(url, cancellationToken);
        }

        if (await DrillAsync(cancellationToken) == FaultScenario.CanaryWorkflowFailures)
        {
            await StartCanaryWorkflowAsync();
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.CanaryInterval, time);
        do
        {
            try
            {
                await ProbeAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Canary probe failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CallAsync(Uri url, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(options.Value.CanaryToken))
            {
                request.Headers.TryAddWithoutValidation(OpsCanary.HeaderName, options.Value.CanaryToken);
            }

            using var response = await http.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Canary check failed: the site answered {StatusCode}", (int)response.StatusCode);
            }
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Canary check failed: the site could not be reached ({Error})", ex.HttpRequestError);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Canary check failed: the site did not answer in time");
        }
    }

    private async Task<FaultScenario?> DrillAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoDbContext>();
        var now = time.GetUtcNow();
        return await db.OpsFaultDrills.AsNoTracking()
            .Where(d => d.StoppedAt == null && d.StartedAt <= now && d.EndsAt > now)
            .OrderByDescending(d => d.StartedAt)
            .Select(d => (FaultScenario?)d.Scenario)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task StartCanaryWorkflowAsync()
    {
        var now = time.GetUtcNow();
        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        try
        {
            await temporal.StartWorkflowAsync(
                (OpsCanaryWorkflow wf) => wf.RunAsync(),
                new WorkflowOptions(WorkflowIds.OpsCanary(minute), TaskQueues.Ops)
                {
                    IdReusePolicy = WorkflowIdReusePolicy.RejectDuplicate,
                    Rpc = new RpcOptions { Timeout = TimeSpan.FromSeconds(10) },
                });
        }
        catch (WorkflowAlreadyStartedException)
        {
            // Another replica started this minute's canary.
        }
    }
}
