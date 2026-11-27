using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    /// <summary>
    /// 无限循环型的被监管任务：循环体必须观察传入的令牌并据此退出。
    /// </summary>
    public class SupervisedLoopTask : SupervisedTaskBase
    {
        private readonly Func<CancellationToken, Task> _loopFactory;
        private readonly CancellationTokenSource _timeoutCts = new CancellationTokenSource();
        private CancellationTokenSource _linkedCts;

        public SupervisedLoopTask(Action loopMethod, string name = null, CancellationToken externalToken = default)
            : this(WrapAction(loopMethod), name, externalToken)
        {
        }

        public SupervisedLoopTask(
            Func<CancellationToken, Task> loopMethod,
            string name = null,
            CancellationToken externalToken = default)
            : base(name, externalToken)
        {
            _loopFactory = loopMethod ?? throw new ArgumentNullException(nameof(loopMethod));
        }

        private static Func<CancellationToken, Task> WrapAction(Action loopMethod)
        {
            if (loopMethod == null) throw new ArgumentNullException(nameof(loopMethod));
            return _ =>
            {
                loopMethod();
                return Task.CompletedTask;
            };
        }

        /// <summary>
        /// 启动循环体，返回循环体的完成句柄；调用方 await 它即可等待循环真正退出。
        /// </summary>
        /// <param name="timeout">可选的循环存活时长，超时后取消循环令牌</param>
        /// <returns>循环体的完成句柄</returns>
        public override Task StartAsync(TimeSpan? timeout = null)
        {
            if (State != TaskState.Pending)
                throw new InvalidOperationException("Task can only be started once");

            if (timeout.HasValue)
            {
                _timeoutCts.CancelAfter(timeout.Value);
            }

            _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                _cancellationTokenSource.Token, _externalToken, _timeoutCts.Token);
            var loopToken = _linkedCts.Token;

            StartedTime = DateTime.UtcNow;
            State = TaskState.Running;

            Completion = RunLoopAsync(loopToken);
            return Completion;
        }

        /// <summary>
        /// 循环体包装：在任务完成之前写定终态。
        /// </summary>
        /// <param name="loopToken">循环令牌</param>
        /// <remarks>
        /// 终态不能留给外部续体去写：await <see cref="SupervisedTaskBase.Completion"/> 的调用方会在任务完成的
        /// 同一时刻恢复，与续体并发，于是 <c>StopAllSystemLoopsAsync</c> 返回 true 之后仍可能读到
        /// <c>State == Running</c>（本机整套测试下约四次一现，单跑该测试不复现）。
        /// 把写状态放进循环体内部，任务完成即状态已定，调用方读到的就是最终值。
        /// </remarks>
        private async Task RunLoopAsync(CancellationToken loopToken)
        {
            try
            {
                // LongRunning：循环占用独立线程，不被线程池排队影响
                await Task.Factory
                    .StartNew(() => _loopFactory(loopToken), loopToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                    .Unwrap()
                    .ConfigureAwait(false);

                State = TaskState.Completed;
            }
            catch (OperationCanceledException) when (loopToken.IsCancellationRequested)
            {
                State = TaskState.Cancelled;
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
                _linkedCts?.Dispose();
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _timeoutCts.Dispose();
        }
    }
}
