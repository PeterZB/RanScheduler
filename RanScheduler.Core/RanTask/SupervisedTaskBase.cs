using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    /// <summary>
    /// 被监管任务的基类
    /// </summary>
    public abstract class SupervisedTaskBase : IDisposable
    {
        public string Id { get; }
        public string Name { get; }
        public TaskState State { get; protected set; }
        public DateTime CreatedTime { get; }
        public DateTime? StartedTime { get; protected set; }
        public DateTime? CompletedTime { get; protected set; }
        public TimeSpan? ExecutionTime => StartedTime.HasValue ?
            (CompletedTime ?? DateTime.UtcNow) - StartedTime.Value : null;
        public Exception Exception { get; protected set; }

        /// <summary>
        /// 任务体的完成句柄：任务体真正结束（含被取消、失败）后才完成。
        /// 超时被放弃的循环/任务体不属于此列，它们仍在后台运行。
        /// </summary>
        public Task Completion { get; protected set; } = Task.CompletedTask;

        /// <summary>
        /// 是否已被放弃：监管方在超时后不再等待，但任务体本身仍未结束。
        /// 调用方据此避免对同一 Job 继续重试而堆积并发执行。
        /// </summary>
        public bool IsAbandoned { get; protected set; }

        protected CancellationTokenSource _cancellationTokenSource;

        /// <summary>
        /// 由监管方注入的停止令牌（TaskSupervisor 停机时统一取消）。
        /// </summary>
        protected readonly CancellationToken _externalToken;

        protected SupervisedTaskBase(string name, CancellationToken externalToken = default)
        {
            Id = Guid.NewGuid().ToString("N");
            Name = name ?? $"Task-{Id.Substring(0, 8)}";
            State = TaskState.Pending;
            CreatedTime = DateTime.UtcNow;
            _cancellationTokenSource = new CancellationTokenSource();
            _externalToken = externalToken;
        }

        public abstract Task StartAsync(TimeSpan? timeout = null);

        public virtual void Cancel()
        {
            if (State == TaskState.Running || State == TaskState.Pending)
            {
                try
                {
                    _cancellationTokenSource?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 任务已结束并被回收：无需再取消
                }
            }
        }

        /// <summary>
        /// 等待任务体完成；超时则放弃等待并抛出 <see cref="TimeoutException"/>。
        /// 任务体自行完成时，其自身的异常/取消原样上抛。
        /// </summary>
        /// <param name="task">任务体</param>
        /// <param name="timeout">超时时长，null 表示不限时</param>
        /// <param name="timeoutCts">超时令牌源；任务体先完成时用它取消挂起的超时计时</param>
        protected async Task AwaitWithTimeoutAsync(Task task, TimeSpan? timeout, CancellationTokenSource timeoutCts)
        {
            if (!timeout.HasValue)
            {
                await task.ConfigureAwait(false);
                return;
            }

            var delay = Task.Delay(timeout.Value, timeoutCts.Token);
            var winner = await Task.WhenAny(task, delay).ConfigureAwait(false);
            if (winner != task)
            {
                IsAbandoned = !task.IsCompleted;
                throw new TimeoutException($"Task timed out after {timeout.Value}");
            }

            // 任务体先完成：停掉挂起的超时计时，再原样传播任务体自身的结果
            timeoutCts.Cancel();
            await task.ConfigureAwait(false);
        }

        public virtual void Dispose()
        {
            _cancellationTokenSource?.Dispose();
        }
    }
}
