using RanScheduler.Core.Log;
using RanScheduler.Core.PlugIn;
using RanScheduler.Core.RanTask.Collector;
using RanScheduler.Core.RanTask.Plugin;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    public class TaskSupervisor : IDisposable
    {
        private readonly SupervisionPolicy _policy;
        private readonly ConcurrentDictionary<string, SupervisedTaskBase> _tasks; // 使用基类
        private readonly ConcurrentDictionary<string, SupervisedLoopTask> _loopTasks;
        private readonly SemaphoreSlim _concurrencySemaphore;
        private readonly ResourceMonitor _resourceMonitor;
        private readonly DeadlockDetector _deadlockDetector;
        private readonly CancellationTokenSource _shutdownCts = new CancellationTokenSource();
        private PluginManager _pluginManager;
        private readonly Timer _monitoringTimer;
        private bool _disposed = false;

        public TaskSupervisor(SupervisionPolicy policy = null)
        {
            _policy = policy ?? new SupervisionPolicy();
            _tasks = new ConcurrentDictionary<string, SupervisedTaskBase>(); // 存储基类
            _loopTasks = new ConcurrentDictionary<string, SupervisedLoopTask>();
            _concurrencySemaphore = new SemaphoreSlim(_policy.MaxConcurrency);
            _resourceMonitor = new ResourceMonitor(_policy.MemoryThresholdBytes);
            _deadlockDetector = new DeadlockDetector(_policy.DeadlockThreshold);
            _monitoringTimer = new Timer(MonitorTasks, null,
                TimeSpan.Zero, _policy.DeadlockDetectionInterval);
        }

        /// <summary>
        /// 停机令牌：取消时所有在跑的任务体都会收到取消信号。
        /// </summary>
        public CancellationToken ShutdownToken => _shutdownCts.Token;

        /// <summary>
        /// 是否已进入停机流程。
        /// </summary>
        public bool IsShuttingDown => _shutdownCts.IsCancellationRequested;

        public void SetPluginManger(PluginManager pluginManager)
        {
            _pluginManager = pluginManager;
        }
        public SupervisionPolicy GetPolicy()
        {
            return _policy;
        }
        /// <summary>
        /// 提交有返回值的任务
        /// </summary>
        public async Task<TaskExecutionResult<T>> SubmitAsync<T>(
            Func<CancellationToken, Task<T>> taskFactory,
            string taskName = null,
            TimeSpan? timeout = null,
            RetryPolicy retryPolicy = null)
        {
            ThrowIfDisposed();

            retryPolicy ??= _policy.DefaultRetryPolicy;
            timeout ??= _policy.DefaultTimeout;

            if (_policy.EnableResourceThrottling && _resourceMonitor.ShouldThrottle())
            {
                await Task.Delay(100).ConfigureAwait(false);
            }

            await _concurrencySemaphore.WaitAsync(_shutdownCts.Token).ConfigureAwait(false);

            try
            {
                // 重试次数用尽后，异常由 when 过滤器放行（不再进入 catch），因此不需要循环外的兜底抛出
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        var supervisedTask = new SupervisedTask<T>(taskFactory,
                            $"{taskName ?? "Task"}-Attempt{attempt}", _shutdownCts.Token);

                        _tasks[supervisedTask.Id] = supervisedTask;

                        if (_pluginManager != null)
                        {
                            await _pluginManager.NotifyTaskStartingAsync(supervisedTask).ConfigureAwait(false);
                        }
                        _deadlockDetector.MonitorTask(supervisedTask.Id);

                        var result = await supervisedTask.StartWithResultAsync(timeout).ConfigureAwait(false);
                        _deadlockDetector.TaskCompleted(supervisedTask.Id);

                        await NotifyPluginsByState(supervisedTask).ConfigureAwait(false);

                        return new TaskExecutionResult<T>
                        {
                            Success = supervisedTask.State == TaskState.Completed,
                            Result = result,
                            Exception = supervisedTask.Exception,
                            ExecutionTime = supervisedTask.ExecutionTime ?? TimeSpan.Zero,
                            FinalState = supervisedTask.State,
                            BodyStillRunning = supervisedTask.IsAbandoned
                        };
                    }
                    catch (Exception ex) when (attempt <= retryPolicy.MaxRetryCount && retryPolicy.ShouldRetry(ex))
                    {
                        var delay = retryPolicy.GetRetryDelay(attempt);
                        LoggerManager.LogSystem(LogLevel.Warning,
                            $"[System] Task {taskName ?? "Task"} attempt {attempt} failed: {ex.Message}. Retrying in {delay.TotalMilliseconds}ms");
                        await Task.Delay(delay, _shutdownCts.Token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _concurrencySemaphore.Release();
            }
        }

        /// <summary>
        /// 提交无返回值的任务
        /// </summary>
        public async Task<TaskExecutionResult<object>> SubmitAsync(
            Func<CancellationToken, Task> taskFactory,
            string taskName = null,
            TimeSpan? timeout = null,
            RetryPolicy retryPolicy = null)
        {
            return await SubmitAsync<object>(async ct =>
            {
                await taskFactory(ct);
                return null;
            }, taskName, timeout, retryPolicy);
        }

        /// <summary>
        /// 提交长期运行的循环任务；循环体必须观察令牌并据此退出。
        /// </summary>
        /// <param name="loopMethod">循环体</param>
        /// <param name="taskName">任务名，同时作为停止时的查找键</param>
        /// <param name="timeout">可选的循环存活时长</param>
        /// <returns>循环体的完成句柄</returns>
        public Task SubmitLoopTask(
            Func<CancellationToken, Task> loopMethod,
            string taskName = null,
            TimeSpan? timeout = null)
        {
            ThrowIfDisposed();

            var name = taskName ?? "TimeWheelMainTask";
            var supervisedTask = new SupervisedLoopTask(loopMethod, name, _shutdownCts.Token);

            _loopTasks[name] = supervisedTask;
            _tasks[name] = supervisedTask;

            return supervisedTask.StartAsync(timeout);
        }

        /// <summary>
        /// 提交长期运行的循环任务（同步循环体，无法响应取消，仅保留给非引擎场景）。
        /// </summary>
        public Task SubmitLoopTask(
            Action loopMethod,
            string taskName = null,
            TimeSpan? timeout = null)
        {
            ThrowIfDisposed();

            var name = taskName ?? "TimeWheelMainTask";
            var supervisedTask = new SupervisedLoopTask(loopMethod, name, _shutdownCts.Token);

            _loopTasks[name] = supervisedTask;
            _tasks[name] = supervisedTask;

            return supervisedTask.StartAsync(timeout);
        }

        /// <summary>
        /// 取消指定任务
        /// </summary>
        public bool CancelTask(string taskId)
        {
            if (_tasks.TryGetValue(taskId, out var task))
            {
                task.Cancel();
                return true;
            }
            return false;
        }

        /// <summary>
        /// 获取任务状态
        /// </summary>
        public TaskState? GetTaskState(string taskId)
        {
            return _tasks.TryGetValue(taskId, out var task) ? task.State : null;
        }

        /// <summary>
        /// 获取所有任务信息
        /// </summary>
        public IReadOnlyList<SupervisedTaskBase> GetAllTasks()
        {
            return _tasks.Values.ToList();
        }

        /// <summary>
        /// 获取运行中的任务
        /// </summary>
        public IReadOnlyList<SupervisedTaskBase> GetRunningTasks()
        {
            return _tasks.Values.Where(t => t.State == TaskState.Running).ToList();
        }

        /// <summary>
        /// 获取指定类型的任务
        /// </summary>
        public IReadOnlyList<SupervisedTask<T>> GetTasksOfType<T>()
        {
            return _tasks.Values
                .OfType<SupervisedTask<T>>() // 使用 OfType 进行安全转换
                .ToList();
        }

        /// <summary>
        /// 获取特定任务（带类型转换）
        /// </summary>
        public SupervisedTask<T> GetTask<T>(string taskId)
        {
            if (_tasks.TryGetValue(taskId, out var task) && task is SupervisedTask<T> typedTask)
            {
                return typedTask;
            }
            return null;
        }
        /// <summary>
        /// 获取所有无限循环任务
        /// </summary>
        public IReadOnlyList<SupervisedLoopTask> GetSystemLoopTasks()
        {
            return _loopTasks.Values.ToList();
        }

        /// <summary>
        /// 获取正在运行的无限循环任务
        /// </summary>
        public IReadOnlyList<SupervisedLoopTask> GetRunningSystemLoopTasks()
        {
            return _loopTasks.Values
                .Where(t => t.State == TaskState.Running)
                .ToList();
        }

        /// <summary>
        /// 停止所有循环任务与在跑任务：先取消，再等待任务体真正结束。
        /// </summary>
        /// <param name="timeout">等待上限，默认 30 秒</param>
        /// <returns>true 表示全部任务在超时前结束</returns>
        public async Task<bool> StopAllSystemLoopsAsync(TimeSpan? timeout = null)
        {
            var budget = timeout ?? TimeSpan.FromSeconds(30);

            foreach (var loop in _loopTasks.Values.Where(l => !l.Completion.IsCompleted))
            {
                loop.Cancel();
            }

            // 取消在跑的任务体（含循环体的链接令牌），任务体需自行观察令牌才能及时退出
            if (!_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts.Cancel();
            }

            var pending = _loopTasks.Values
                .Select(t => t.Completion)
                .Concat(_tasks.Values.Where(t => t is not SupervisedLoopTask).Select(t => t.Completion))
                .Where(c => c is not null && !c.IsCompleted)
                .Distinct()
                .ToList();

            if (pending.Count == 0)
            {
                return true;
            }

            using var budgetCts = new CancellationTokenSource();
            var all = Task.WhenAll(pending);
            var finished = await Task.WhenAny(all, Task.Delay(budget, budgetCts.Token)).ConfigureAwait(false);
            budgetCts.Cancel();

            if (finished != all)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] {pending.Count(t => !t.IsCompleted)} supervised task(s) still running after {budget.TotalSeconds}s");
                return false;
            }

            try
            {
                await all.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 单个任务体的失败已记录在各自 State/Exception 中，这里只汇总日志
                LoggerManager.LogSystem(LogLevel.Warning, $"[System] Some supervised tasks ended with errors: {ex.Message}");
            }

            return true;
        }

        /// <summary>
        /// 获取性能指标
        /// </summary>
        public TaskMetrics GetMetrics()
        {
            var tasks = _tasks.Values.ToList();
            var executionTimes = tasks
                .Where(t => t.ExecutionTime.HasValue)
                .Select(t => t.ExecutionTime.Value.TotalMilliseconds)
                .ToList();

            return new TaskMetrics
            {
                TotalTasks = tasks.Count,
                PendingTasks = tasks.Count(t => t.State == TaskState.Pending),
                RunningTasks = tasks.Count(t => t.State == TaskState.Running),
                CompletedTasks = tasks.Count(t => t.State == TaskState.Completed),
                FailedTasks = tasks.Count(t => t.State == TaskState.Faulted),
                CancelledTasks = tasks.Count(t => t.State == TaskState.Cancelled),
                TimeoutTasks = tasks.Count(t => t.State == TaskState.Timeout),
                AverageExecutionTimeMs = executionTimes.Any() ? executionTimes.Average() : 0,
                MinExecutionTimeMs = executionTimes.Any() ? executionTimes.Min() : 0,
                MaxExecutionTimeMs = executionTimes.Any() ? executionTimes.Max() : 0,
                CurrentConcurrency = _policy.MaxConcurrency - _concurrencySemaphore.CurrentCount
            };
        }

        /// <summary>
        /// 注册自定义插件
        /// </summary>
        public void RegisterPlugin(ISupervisionPlugin plugin)
        {
            if (_pluginManager == null)
            {
                throw new InvalidOperationException("PluginManager not set. Call SetPluginManger first.");
            }
            _pluginManager.RegisterPlugin(plugin);
        }

        /// <summary>
        /// 监控任务
        /// </summary>
        private void MonitorTasks(object state)
        {
            try
            {
                if (_policy.EnableDeadlockDetection)
                {
                    var deadlockedTasks = _deadlockDetector.GetPotentialDeadlocks();
                    foreach (var taskId in deadlockedTasks)
                    {
                        if (_tasks.TryGetValue(taskId, out var task))
                        {
                            LoggerManager.LogSystem(LogLevel.Warning, $"[System] Potential deadlock detected in task {task.Name}");
                            task.Cancel();
                        }
                    }
                }

                if (_policy.EnableResourceThrottling)
                {
                    _resourceMonitor.ForceGarbageCollectionIfNeeded();
                }

                var completedTaskIds = _tasks.Where(kv =>
                    kv.Value.State == TaskState.Completed ||
                    kv.Value.State == TaskState.Faulted ||
                    kv.Value.State == TaskState.Cancelled ||
                    kv.Value.State == TaskState.Timeout)
                    .Select(kv => kv.Key)
                    .ToList();

                foreach (var taskId in completedTaskIds)
                {
                    if (!_tasks.TryGetValue(taskId, out var task) || !task.Completion.IsCompleted)
                    {
                        // 超时被放弃的任务体仍在运行：保留在册，等待其自行结束后再回收
                        continue;
                    }

                    if (_tasks.TryRemove(taskId, out var removed))
                    {
                        removed.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[System] Error in task monitoring: {ex.Message}", ex);
            }
        }

        private async Task NotifyPluginsByState(SupervisedTaskBase task)
        {
            if (_pluginManager == null) return;
            
            try
            {
                switch (task.State)
                {
                    case TaskState.Completed:
                        await _pluginManager.NotifyTaskCompletedAsync(task);
                        break;
                    case TaskState.Faulted:
                        await _pluginManager.NotifyTaskFaultedAsync(task, task.Exception);
                        break;
                    case TaskState.Cancelled:
                        await _pluginManager.NotifyTaskCancelledAsync(task);
                        break;
                    case TaskState.Timeout:
                        await _pluginManager.NotifyTaskTimeoutAsync(task);
                        break;
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[System] Error notifying plugins: {ex.Message}", ex);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TaskSupervisor));
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _monitoringTimer?.Dispose();

                if (!_shutdownCts.IsCancellationRequested)
                {
                    _shutdownCts.Cancel();
                }

                foreach (var task in _tasks.Values)
                {
                    task.Dispose();
                }
                _tasks.Clear();
                _loopTasks.Clear();

                _concurrencySemaphore?.Dispose();
                _shutdownCts.Dispose();

                _disposed = true;
            }
        }
    }
}
