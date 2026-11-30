using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace PhotoManager.Worker.Tests.Infrastructure;

/// <summary>How the worker host stops: inside the Container App's termination grace period (60 s), all workers at once.</summary>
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

    // The worker's own host builder (Program.cs), which configures HostOptions itself before the worker does.
    private static ServiceProvider Compose(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddPhotoWorker(builder.Configuration, builder.Environment);
        return builder.Services.BuildServiceProvider();
    }
}
