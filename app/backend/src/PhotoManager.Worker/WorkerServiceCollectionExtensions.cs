using Microsoft.Extensions.Options;
using PhotoManager.Core.Workflows;
using PhotoManager.Infrastructure.Configuration;
using PhotoManager.Infrastructure.Gemini;
using PhotoManager.Infrastructure.Imaging;
using PhotoManager.Infrastructure.Storage;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Operations;
using PhotoManager.Worker.Scheduling;
using PhotoManager.Worker.Workflows;
using Temporalio.Extensions.Hosting;

namespace PhotoManager.Worker;

/// <summary>Registers storage, AI, imaging and the hosted Temporal workers.</summary>
public static class WorkerServiceCollectionExtensions
{
    /// <summary>Registers everything the worker tier needs beyond the shared database/crypto/Temporal client.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">App configuration.</param>
    /// <param name="environment">Host environment.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddPhotoWorker(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<WorkerOptions>()
            .BindConfiguration(WorkerOptions.SectionName)
            .Validate(o => o.MaxPhotosPerDownload > 0, "Worker:MaxPhotosPerDownload must be positive.")
            .Validate(o => o.MaxDownloadBytes > 0, "Worker:MaxDownloadBytes must be positive.")
            .Validate(o => o.MaxDownloadPhotosPerDay > 0, "Worker:MaxDownloadPhotosPerDay must be positive.")
            .Validate(o => o.GracefulShutdownTimeout > TimeSpan.Zero && o.ShutdownTimeout > o.GracefulShutdownTimeout, "Worker:ShutdownTimeout must be longer than Worker:GracefulShutdownTimeout, which must be positive.")
            .Validate(o => o.MaxArchiveCheckReadsPerDay > 0, "Worker:MaxArchiveCheckReadsPerDay must be positive.")
            .ValidateOnStart();
        services.AddOptions<ArchiveStorageOptions>().BindConfiguration(ArchiveStorageOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<BlobStorageOptions>().BindConfiguration(BlobStorageOptions.SectionName);
        services.AddOptions<ImagingOptions>().BindConfiguration(ImagingOptions.SectionName)
            .Validate(o => o.MaxConcurrentDecodes > 0, "Imaging:MaxConcurrentDecodes must be positive.")
            .Validate(o => o.DecodeMemoryLimitMegabytes > 0, "Imaging:DecodeMemoryLimitMegabytes must be positive.")
            .ValidateOnStart();
        services.AddOptions<GeminiOptions>().BindConfiguration(GeminiOptions.SectionName)
            .Validate(o => o.UseFake || !string.IsNullOrWhiteSpace(o.ApiKey), "Gemini:ApiKey is required unless Gemini:UseFake is set.")
            .Validate(o => !o.UseFake || environment.IsDevelopment(), "Gemini:UseFake is only allowed in Development.")
            .ValidateOnStart();

        services.AddSingleton<IArchiveStore, WasabiArchiveStore>();
        services.AddSingleton<AzureBlobStore>();
        services.AddSingleton<IBlobStore>(sp => sp.GetRequiredService<AzureBlobStore>());
        services.AddSingleton<PhotoImageProcessor>();
        services.AddScoped<PlaintextLoader>();

        if (configuration.GetValue<bool>($"{GeminiOptions.SectionName}:{nameof(GeminiOptions.UseFake)}"))
        {
            services.AddSingleton<IPhotoDescriber, FakePhotoDescriber>();
        }
        else
        {
            services.AddHttpClient<IPhotoDescriber, GeminiPhotoDescriber>((sp, http) =>
                http.Timeout = sp.GetRequiredService<IOptions<GeminiOptions>>().Value.RequestTimeout);
        }

        var workerOptions = configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
        AddWorkers(services, workerOptions);
        AddOperations(services, configuration, environment, workerOptions);

        // Stop every hosted service at once. By default the host stops them one after another within 30 s: the first
        // Temporal worker's drain used up the time of the other three, which kept polling for new work meanwhile, and
        // whatever they were running was abandoned when the time ran out (and retried only after its timeout).
        services.AddOptions<HostOptions>().Configure<IOptions<WorkerOptions>>((host, worker) =>
        {
            host.ServicesStopConcurrently = true;
            host.ShutdownTimeout = worker.Value.ShutdownTimeout;
        });
        services.AddHostedService<NightlyReindexScheduler>();
        services.AddHostedService<NightlyArchiveCheckScheduler>();
        return services;
    }

    private static void AddWorkers(IServiceCollection services, WorkerOptions options)
    {
        // One Temporal worker per task queue so each workload has its own slot pool: a bulk backfill can
        // never starve an upload or an interactive download (Temporal best practice: separate queues per
        // workload/resource profile). Activities are scoped so each gets its own DbContext.
        services.AddHostedTemporalWorker(TaskQueues.Ingest)
            .ConfigureOptions(o => Tune(o, options, options.IngestMaxConcurrentActivities))
            .AddWorkflow<PhotoIngestWorkflow>()
            .AddScopedActivities<IngestActivities>()
            .AddScopedActivities<RenditionActivities>();

        services.AddHostedTemporalWorker(TaskQueues.Interactive)
            .ConfigureOptions(o => Tune(o, options, options.InteractiveMaxConcurrentActivities))
            .AddWorkflow<PrepareDownloadWorkflow>()
            .AddWorkflow<EnsureRenditionsWorkflow>()
            .AddWorkflow<DescribePhotoWorkflow>()
            .AddScopedActivities<DownloadActivities>()
            .AddScopedActivities<RenditionActivities>()
            .AddScopedActivities<DescribeActivities>();

        services.AddHostedTemporalWorker(TaskQueues.Batch)
            .ConfigureOptions(o => Tune(o, options, options.BatchMaxConcurrentActivities))
            .AddWorkflow<ReindexArchiveWorkflow>()
            .AddWorkflow<BackfillWorkflow>()
            .AddWorkflow<CheckArchiveWorkflow>()
            .AddWorkflow<KeepArchiveFileWorkflow>()
            .AddWorkflow<NightlyArchiveCheckWorkflow>()
            .AddScopedActivities<MaintenanceActivities>()
            .AddScopedActivities<ArchiveCheckActivities>()
            .AddScopedActivities<RenditionActivities>()
            .AddScopedActivities<DescribeActivities>();

        // Activities only: Gemini calls from any workflow are routed here and rate limited server-side.
        services.AddHostedTemporalWorker(TaskQueues.Ai)
            .ConfigureOptions(o =>
            {
                Tune(o, options, options.AiMaxConcurrentActivities);
                o.MaxTaskQueueActivitiesPerSecond = options.AiActivitiesPerSecond;
            })
            .AddScopedActivities<DescribeActivities>();
    }

    /// <summary>
    /// The operations agent (docs/adr/0016-operations-agent.md): its own task queue and worker, the canary prober, and the
    /// Azure, Gemini and Claude clients. Registered only when <c>Ops:Enabled</c> is set, so a worker without the agent's
    /// keys and Azure settings still runs the photo pipeline; when it is set, misconfiguration stops the worker at start.
    /// </summary>
    private static void AddOperations(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, WorkerOptions workerOptions)
    {
        services.AddOptions<OpsOptions>().BindConfiguration(OpsOptions.SectionName)
            .Validate(o => !o.Enabled || !o.UseFake || environment.IsDevelopment(), "Ops:UseFake is only allowed in Development.")
            .Validate(o => !o.Enabled || o.UseFake || !string.IsNullOrWhiteSpace(o.Gemini.ApiKey), "Ops:Gemini:ApiKey is required when Ops:Enabled is set (Key Vault secret Ops--Gemini--ApiKey).")
            .Validate(o => !o.Enabled || o.UseFake || !string.IsNullOrWhiteSpace(o.Claude.ApiKey), "Ops:Claude:ApiKey is required when Ops:Enabled is set (Key Vault secret Ops--Claude--ApiKey).")
            .Validate(o => !o.Enabled || o.UseFake || OpsConfiguration.AzureIsValid(o.Azure), "Ops:Azure needs a subscription id, a resource group, a Log Analytics workspace id and at least one container app with a role name; resource ids must be under /subscriptions/ and names may contain only letters, digits and _ . : / -.")
            .Validate(o => !o.Enabled || o.CanaryUrl is null || (o.CanaryUrl.IsAbsoluteUri && (o.CanaryUrl.Scheme == Uri.UriSchemeHttps || (environment.IsDevelopment() && o.CanaryUrl.Scheme == Uri.UriSchemeHttp))),
                "Ops:CanaryUrl must be an absolute https:// URI (http:// is allowed only in Development).")
            .Validate(o => !o.Enabled || o.UseFake || o.CanaryUrl is null || environment.IsDevelopment() || !string.IsNullOrWhiteSpace(o.CanaryToken),
                "Ops:CanaryToken is required when Ops:CanaryUrl is set outside Development (Key Vault secret Ops--CanaryToken).")
            .Validate(o => !o.Enabled || OpsConfiguration.LimitsAreValid(o), "Ops limits (reviews and second opinions a day, tool rounds and calls, token budgets, evidence size) must be positive.")
            .ValidateOnStart();

        var ops = configuration.GetSection(OpsOptions.SectionName).Get<OpsOptions>() ?? new OpsOptions();
        if (!ops.Enabled)
        {
            return;
        }

        services.AddSingleton<OpsCatalog>();
        if (ops.UseFake)
        {
            services.AddScoped<IOpsAzureReader, FakeOpsAzureReader>();
            services.AddSingleton<IOpsModelProvider, FakeOpsModelProvider>();
        }
        else
        {
            services.AddHttpClient<IOpsAzureReader, AzureRestReader>(http => http.Timeout = TimeSpan.FromSeconds(60));
            services.AddSingleton<GeminiOpsModel>();
            services.AddSingleton<ClaudeOpsModel>();
            services.AddSingleton<IOpsModelProvider, OpsModelProvider>();
        }

        services.AddScoped<OpsSnapshotCollector>();
        services.AddScoped<OpsToolbox>();
        services.AddHttpClient(CanaryProber.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddHostedService<CanaryProber>();

        // Its own queue and slots: a review never takes a slot an upload or download needs.
        services.AddHostedTemporalWorker(TaskQueues.Ops)
            .ConfigureOptions(o => Tune(o, workerOptions, ops.MaxConcurrentActivities))
            .AddWorkflow<OpsReviewWorkflow>()
            .AddWorkflow<OpsSecondOpinionWorkflow>()
            .AddWorkflow<OpsCanaryWorkflow>()
            .AddScopedActivities<OpsActivities>();
    }

    private static void Tune(TemporalWorkerServiceOptions worker, WorkerOptions options, int maxActivities)
    {
        worker.MaxConcurrentActivities = maxActivities;
        worker.GracefulShutdownTimeout = options.GracefulShutdownTimeout;
    }
}
