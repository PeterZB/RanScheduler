using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    public class SupervisedTask : SupervisedTaskBase
    {
        private readonly Func<CancellationToken, Task> _taskFactory;
        private Task _task = Task.CompletedTask;

        public SupervisedTask(
            Func<CancellationToken, Task> taskFactory,
            string name = null,
            CancellationToken externalToken = default)
            : base(name, externalToken)
        {
            _taskFactory = taskFactory ?? throw new ArgumentNullException(nameof(taskFactory));
        }

        public override async Task StartAsync(TimeSpan? timeout = null)
        {
            await StartInternalAsync(timeout).ConfigureAwait(false);
        }

        private async Task StartInternalAsync(TimeSpan? timeout)
        {
            if (State != TaskState.Pending)
                throw new InvalidOperationException("Task can only be started once");

            var timeoutCts = new CancellationTokenSource();
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                _cancellationTokenSource.Token, _externalToken, timeoutCts.Token);

            try
            {
                if (timeout.HasValue)
                {
                    timeoutCts.CancelAfter(timeout.Value);
                }

                StartedTime = DateTime.UtcNow;
                State = TaskState.Running;

                _task = Task.Run(() => _taskFactory(linkedCts.Token), linkedCts.Token);
                Completion = _task;

                await AwaitWithTimeoutAsync(_task, timeout, timeoutCts).ConfigureAwait(false);
                State = TaskState.Completed;
            }
            catch (TimeoutException ex)
            {
                State = TaskState.Timeout;
                Exception = ex;
                throw;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested
                && !_cancellationTokenSource.IsCancellationRequested && !_externalToken.IsCancellationRequested)
            {
                State = TaskState.Timeout;
                Exception = new TimeoutException($"Task timed out after {timeout.Value}");
                throw Exception;
            }
            catch (OperationCanceledException)
            {
                State = TaskState.Cancelled;
                Exception = new TaskCanceledException("Task was cancelled");
                throw;
            }
            catch (Exception ex)
            {
                State = TaskState.Faulted;
                Exception = ex;
                throw;
            }
            finally
            {
                CompletedTime = DateTime.UtcNow;
                // 被放弃的任务体仍持有令牌：此时释放 CTS 会让在途注册（HttpClient 等）抛 ObjectDisposedException
                if (!IsAbandoned)
                {
                    timeoutCts.Dispose();
                    linkedCts.Dispose();
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            if (_task.IsCompleted)
            {
                _task.Dispose();
            }
        }
    }

    /// <summary>
    /// 被监管的任务
    /// </summary>
    public class SupervisedTask<TResult> : SupervisedTaskBase
    {
        private readonly Func<CancellationToken, Task<TResult>> _taskFactory;
        private Task<TResult> _task = Task.FromResult<TResult>(default);

        public TResult Result { get; private set; }

        public SupervisedTask(
            Func<CancellationToken, Task<TResult>> taskFactory,
            string name = null,
            CancellationToken externalToken = default)
            : base(name, externalToken)
        {
            _taskFactory = taskFactory ?? throw new ArgumentNullException(nameof(taskFactory));
        }

        public override async Task StartAsync(TimeSpan? timeout = null)
        {
            await StartInternalAsync(timeout).ConfigureAwait(false);
        }

        public async Task<TResult> StartWithResultAsync(TimeSpan? timeout = null)
        {
            await StartInternalAsync(timeout).ConfigureAwait(false);
            return Result;
        }

        private async Task StartInternalAsync(TimeSpan? timeout = null)
        {
            if (State != TaskState.Pending)
                throw new InvalidOperationException("Task can only be started once");

            var timeoutCts = new CancellationTokenSource();
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                _cancellationTokenSource.Token, _externalToken, timeoutCts.Token);

            try
            {
                if (timeout.HasValue)
                {
                    timeoutCts.CancelAfter(timeout.Value);
                }

                StartedTime = DateTime.UtcNow;
                State = TaskState.Running;

                _task = Task.Run(() => _taskFactory(linkedCts.Token), linkedCts.Token);
                Completion = _task;

                await AwaitWithTimeoutAsync(_task, timeout, timeoutCts).ConfigureAwait(false);
                Result = _task.Result;
                State = TaskState.Completed;
            }
            catch (TimeoutException ex)
            {
                State = TaskState.Timeout;
                Exception = ex;
                throw;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested
                && !_cancellationTokenSource.IsCancellationRequested && !_externalToken.IsCancellationRequested)
            {
                State = TaskState.Timeout;
                Exception = new TimeoutException($"Task timed out after {timeout.Value}");
                throw Exception;
            }
            catch (OperationCanceledException)
            {
                State = TaskState.Cancelled;
                Exception = new TaskCanceledException("Task was cancelled");
                throw;
            }
            catch (Exception ex)
            {
                State = TaskState.Faulted;
                Exception = ex;
                throw;
            }
            finally
            {
                CompletedTime = DateTime.UtcNow;
                // 被放弃的任务体仍持有令牌：此时释放 CTS 会让在途注册（HttpClient 等）抛 ObjectDisposedException
                if (!IsAbandoned)
                {
                    timeoutCts.Dispose();
                    linkedCts.Dispose();
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            if (_task.IsCompleted)
            {
                _task.Dispose();
            }
        }
    }

    /// <summary>
    /// 任务执行结果
    /// </summary>
    public class TaskExecutionResult<T>
    {
        public bool Success { get; set; }
        public T Result { get; set; }
        public Exception Exception { get; set; }
        public TimeSpan ExecutionTime { get; set; }
        public TaskState FinalState { get; set; }

        /// <summary>
        /// 监管方已放弃等待但任务体仍在运行：调用方据此避免对同一任务继续重试而堆积执行。
        /// </summary>
        public bool BodyStillRunning { get; set; }
    }
}
