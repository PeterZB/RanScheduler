using FluentAssertions;
using RanScheduler.Core.RanTask;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    [Collection("StaticStateTests")]
    public class TaskSupervisorTests
    {
        private static SupervisionPolicy FastPolicy(TimeSpan? timeout = null, int maxRetry = 0)
        {
            return new SupervisionPolicy
            {
                EnableDeadlockDetection = false,
                EnableResourceThrottling = false,
                DefaultTimeout = timeout ?? TimeSpan.FromSeconds(5),
                DefaultRetryPolicy = new RetryPolicy
                {
                    MaxRetryCount = maxRetry,
                    RetryInterval = TimeSpan.FromMilliseconds(10)
                }
            };
        }

        [Fact]
        public async Task StopAllSystemLoopsAsync_ShouldCancelAndAwaitLoopBody()
        {
            using var supervisor = new TaskSupervisor(FastPolicy());
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var loop = supervisor.SubmitLoopTask(async ct =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    exited.TrySetResult(true);
                    throw;
                }
            }, "TestLoop");

            await started.Task;

            var stopped = await supervisor.StopAllSystemLoopsAsync(TimeSpan.FromSeconds(5));

            stopped.Should().BeTrue();
            loop.IsCompleted.Should().BeTrue();
            exited.Task.IsCompletedSuccessfully.Should().BeTrue();
            supervisor.GetRunningSystemLoopTasks().Should().BeEmpty();
        }

        [Fact]
        public async Task LoopCompletion_ShouldHaveItsFinalStateBeforeTheHandleCompletes()
        {
            using var supervisor = new TaskSupervisor(FastPolicy());
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var loop = supervisor.SubmitLoopTask(async ct =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }, "StateOrderingLoop");

            await started.Task;

            var stopTask = supervisor.StopAllSystemLoopsAsync(TimeSpan.FromSeconds(5));

            // 完成句柄兑现的瞬间终态就必须已写定：任何等待都会掩盖"状态由外部续体写"的竞态
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop);
            supervisor.GetRunningSystemLoopTasks().Should().BeEmpty();

            (await stopTask).Should().BeTrue();
        }

        [Fact]
        public async Task SubmitAsync_WhenBodyIgnoresCancellation_ShouldStillReturnOnTimeout()
        {
            using var supervisor = new TaskSupervisor(FastPolicy(TimeSpan.FromMilliseconds(200)));
            var stopwatch = Stopwatch.StartNew();

            var act = async () => await supervisor.SubmitAsync(async ct =>
            {
                // 故意忽略 ct：监管方仍必须在超时后返回
                await Task.Delay(TimeSpan.FromSeconds(5));
                return 1;
            }, "IgnoreCancel");

            var ex = await Assert.ThrowsAsync<TimeoutException>(() => act());
            stopwatch.Stop();

            ex.Message.Should().Contain("timed out");
            stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task SubmitAsync_ShouldRetryPerPolicyUntilSuccess()
        {
            using var supervisor = new TaskSupervisor(FastPolicy(maxRetry: 2));
            var attempts = 0;

            var result = await supervisor.SubmitAsync(async ct =>
            {
                attempts++;
                await Task.Yield();
                if (attempts < 3)
                {
                    throw new InvalidOperationException("boom");
                }
                return attempts;
            }, "RetryOnce", TimeSpan.FromSeconds(5), new RetryPolicy
            {
                MaxRetryCount = 2,
                RetryInterval = TimeSpan.FromMilliseconds(10)
            });

            attempts.Should().Be(3);
            result.Success.Should().BeTrue();
            result.Result.Should().Be(3);
        }

        [Fact]
        public async Task StopAllSystemLoopsAsync_ShouldCancelRunningJobBody()
        {
            using var supervisor = new TaskSupervisor(FastPolicy());
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var running = supervisor.SubmitAsync(async ct =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult(true);
                    throw;
                }
                return 0;
            }, "LongJob");

            await started.Task;

            var stopped = await supervisor.StopAllSystemLoopsAsync(TimeSpan.FromSeconds(5));

            stopped.Should().BeTrue();
            cancelled.Task.IsCompletedSuccessfully.Should().BeTrue();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
    }
}
