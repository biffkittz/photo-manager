using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using PhotoManager.Core.Operations;
using PhotoManager.Worker.Activities;
using PhotoManager.Worker.Operations;
using PhotoManager.Worker.Tests.Operations;
using Temporalio.Client;

namespace PhotoManager.Worker.Tests.Infrastructure;

/// <summary>
/// How the worker host is composed: it stops inside the Container App's termination grace period (60 s), all workers at once;
/// the operations agent runs only when enabled and configured.
/// </summary>
public sealed class WorkerHostTests
{
    [Fact]
    public void All_temporal_workers_drain_at_once_within_the_host_shutdown_timeout()
    {
        using var services = Compose([]);
        var host = services.GetRequiredService<IOptions<HostOptions>>().Value;
        var worker = services.GetRequiredService<IOptions<WorkerOptions>>().Value;

        // One after another (the default), the first worker's 25 s drain would leave the other three 5 s of the
        // default 30 s.
        Assert.True(host.ServicesStopConcurrently);
        Assert.Equal(TimeSpan.FromSeconds(45), host.ShutdownTimeout);
        Assert.True(host.ShutdownTimeout > worker.GracefulShutdownTimeout);
        Assert.True(host.ShutdownTimeout < TimeSpan.FromSeconds(60), "below the Container App's termination grace period");
    }

    [Fact]
    public void The_shutdown_timeout_follows_configuration_and_must_outlast_the_drain()
    {
        using (var services = Compose(new() { ["Worker:ShutdownTimeout"] = "00:00:50" }))
        {
            Assert.Equal(TimeSpan.FromSeconds(50), services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
        }

        using var invalid = Compose(new() { ["Worker:ShutdownTimeout"] = "00:00:20" });
        Assert.Throws<OptionsValidationException>(() => invalid.GetRequiredService<IOptions<WorkerOptions>>().Value);
    }

    [Fact]
    public void The_operations_agent_is_off_unless_enabled()
    {
        var services = Describe([]);

        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(CanaryProber));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(OpsActivities));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IOpsModelProvider));
    }

    [Fact]
    public void Enabled_it_runs_its_own_temporal_worker_canary_and_real_models()
    {
        var services = Describe(Enabled());

        Assert.Contains(services, d => d.ImplementationType == typeof(CanaryProber));
        Assert.Contains(services, d => d.ServiceType == typeof(OpsActivities) && d.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, d => d.ServiceType == typeof(IOpsModelProvider) && d.ImplementationType == typeof(OpsModelProvider));
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<OpsOptions>>().Value;
        Assert.Equal("gemini-4-neon", options.Gemini.Model);
        Assert.Equal("claude-opus-5-5", options.Claude.Model);
        Assert.Equal(10, options.MaxReviewsPerDay);
    }

    [Theory]
    [InlineData("Ops:Gemini:ApiKey", null, "Ops:Gemini:ApiKey is required")]
    [InlineData("Ops:Claude:ApiKey", null, "Ops:Claude:ApiKey is required")]
    [InlineData("Ops:Azure:LogAnalyticsWorkspaceId", "not-a-guid", "Ops:Azure needs")]
    [InlineData("Ops:Azure:Resources:web:RoleName", "web\" | AppTraces", "Ops:Azure needs")]
    [InlineData("Ops:Azure:Resources:web:Id", "/providers/Microsoft.App/containerApps/x", "Ops:Azure needs")]
    [InlineData("Ops:MaxReviewsPerDay", "0", "Ops limits")]
    [InlineData("Ops:UseFake", "true", "Ops:UseFake is only allowed in Development")]
    [InlineData("Ops:CanaryUrl", "http://photo.biffkittz.com/api/ops/canary", "Ops:CanaryUrl must be an absolute https:// URI")]
    [InlineData("Ops:CanaryUrl", "https://photo.biffkittz.com/api/ops/canary", "Ops:CanaryToken is required")]
    public void Enabled_it_refuses_to_start_misconfigured(string key, string? value, string message)
    {
        var settings = Enabled();
        settings[key] = value;
        using var provider = Describe(settings).BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<OpsOptions>>().Value);
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void In_development_it_can_use_the_fakes()
    {
        var services = Describe(new() { ["Ops:Enabled"] = "true", ["Ops:UseFake"] = "true", ["Ops:CanaryUrl"] = "http://localhost:5081/api/ops/canary" }, Environments.Development);

        Assert.Contains(services, d => d.ServiceType == typeof(IOpsModelProvider) && d.ImplementationType == typeof(FakeOpsModelProvider));
        Assert.Contains(services, d => d.ServiceType == typeof(IOpsAzureReader) && d.ImplementationType == typeof(FakeOpsAzureReader));
        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<IOptions<OpsOptions>>().Value.UseFake);
    }

    [Fact]
    public void Enabled_with_canary_url_and_token_validates_cleanly()
    {
        var settings = Enabled();
        settings["Ops:CanaryUrl"] = "https://photo.biffkittz.com/api/ops/canary";
        settings["Ops:CanaryToken"] = "shared-canary-token";
        using var provider = Describe(settings).BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<OpsOptions>>().Value;
        Assert.Equal("shared-canary-token", options.CanaryToken);
    }

    [Fact]
    public void Invalid_ops_state_uses_an_ops_user_message()
    {
        var failure = ActivityErrors.Permanent(ActivityErrors.InvalidOpsState, "bad");
        Assert.Equal("The review was not in a state that allows this step.", ActivityErrors.UserMessage(failure));
    }

    [Fact]
    public async Task Canary_prober_sends_the_shared_token_header()
    {
        var handler = new RecordingHandler().Respond("""{"status":"ok"}""");
        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient(CanaryProber.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var scopes = Substitute.For<IServiceScopeFactory>();
        var temporal = Substitute.For<ITemporalClient>();
        var options = Options.Create(new OpsOptions
        {
            Enabled = true,
            CanaryUrl = new Uri("https://photo.biffkittz.com/api/ops/canary"),
            CanaryToken = "secret-canary-token",
        });

        using var prober = new CanaryProber(httpFactory, scopes, temporal, options, TimeProvider.System, NullLogger<CanaryProber>.Instance);
        // ProbeAsync calls CallAsync first, then DrillAsync (which resolves PhotoDbContext); catch after HTTP check.
        await Assert.ThrowsAnyAsync<Exception>(() => prober.ProbeAsync(TestContext.Current.CancellationToken));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://photo.biffkittz.com/api/ops/canary", request.Uri.ToString());
        Assert.Equal("secret-canary-token", request.Headers[OpsCanary.HeaderName.ToLowerInvariant()]);
    }

    private static Dictionary<string, string?> Enabled() => new()
    {
        ["Ops:Enabled"] = "true",
        ["Ops:Gemini:ApiKey"] = "test",
        ["Ops:Claude:ApiKey"] = "test",
        ["Ops:Azure:SubscriptionId"] = "00000000-0000-0000-0000-000000000001",
        ["Ops:Azure:ResourceGroup"] = "rg-photo",
        ["Ops:Azure:LogAnalyticsWorkspaceId"] = "00000000-0000-0000-0000-000000000002",
        ["Ops:Azure:Resources:web:Id"] = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-photo/providers/Microsoft.App/containerApps/ca-photo-web",
        ["Ops:Azure:Resources:web:Kind"] = "ContainerApp",
        ["Ops:Azure:Resources:web:RoleName"] = "photo-manager-web",
        ["Ops:Azure:Resources:postgres:Id"] = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-photo/providers/Microsoft.DBforPostgreSQL/flexibleServers/psql-photo",
        ["Ops:Azure:Resources:postgres:Kind"] = "PostgresFlexibleServer",
    };

    // The worker's own host builder (Program.cs), which configures HostOptions itself before the worker does.
    private static ServiceProvider Compose(Dictionary<string, string?> settings) => Describe(settings).BuildServiceProvider();

    private static IServiceCollection Describe(Dictionary<string, string?> settings, string environment = "Production")
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddPhotoWorker(builder.Configuration, builder.Environment);
        return builder.Services;
    }
}
