using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Hosting;
using RanScheduler.Job;

namespace RanScheduler.Core.Tests.Hosting;

public class RanSchedulerHostingTests
{
    [Fact]
    public async Task AddRanScheduler_registers_the_same_engine_for_IEngine_and_IRanScheduler()
    {
        var port = Random.Shared.Next(20000, 30000);
        var services = new ServiceCollection();
        services.AddRanScheduler(options =>
        {
            options.AutoInitializeDatabase = false;
            options.EnableAdminService = false;
            options.Config = new AppConfig
            {
                Mode = (int)EngineRunMode.Memory,
                Cluster = new ClusterConfig
                {
                    NodeAddress = $"localhost:{port}",
                    Nodes = [$"localhost:{port}"],
                },
            };
        });

        await using var provider = services.BuildServiceProvider();
        var scheduler = provider.GetRequiredService<IRanScheduler>();
        var engine = provider.GetRequiredService<IEngine>();

        Assert.NotNull(scheduler);
        Assert.Same(scheduler.Engine, engine);
        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task Job_added_before_the_host_starts_runs_after_the_hosted_service_starts()
    {
        var port = Random.Shared.Next(30001, 40000);
        var services = new ServiceCollection();
        services.AddRanScheduler(options =>
        {
            options.AutoInitializeDatabase = false;
            options.EnableAdminService = false;
            options.Config = new AppConfig
            {
                Mode = (int)EngineRunMode.Memory,
                Cluster = new ClusterConfig
                {
                    NodeAddress = $"localhost:{port}",
                    Nodes = [$"localhost:{port}"],
                },
            };
        });

        await using var provider = services.BuildServiceProvider();
        var scheduler = provider.GetRequiredService<IRanScheduler>();
        var hostedService = provider.GetServices<IHostedService>().Single();

        var fired = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobId = await scheduler.AddJobAsync(
            "web-host-test",
            "* * * * * ?",
            context =>
            {
                fired.TrySetResult(context.JobId);
                return new JobExecuteResult { IsSuccess = true };
            });

        Assert.False(scheduler.IsRunning);

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            Assert.True(scheduler.IsRunning);

            var completed = await Task.WhenAny(fired.Task, Task.Delay(TimeSpan.FromSeconds(8)));
            Assert.Same(fired.Task, completed);
            Assert.Equal(jobId, await fired.Task);
        }
        finally
        {
            if (scheduler.IsRunning)
            {
                await scheduler.RemoveJobAsync(jobId);
            }
            await hostedService.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void Calling_AddRanScheduler_twice_is_rejected()
    {
        var services = new ServiceCollection();
        services.AddRanScheduler();

        Assert.Throws<InvalidOperationException>(() => services.AddRanScheduler());
    }
}
