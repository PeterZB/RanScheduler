namespace RanScheduler.Core.Engine;

/// <summary>
/// 引擎进程的退出信号。
/// </summary>
/// <remarks>
/// Admin 的 <c>StopEngine</c> 原先只停了调度循环，宿主 Program 仍然卡在"等 Ctrl+C"上，
/// 于是 <c>rs stop</c> 只能等 15 秒超时后杀掉进程树——前台模式下表现为引擎打印了
/// "Admin gRPC service stopped" 却以退出码 1 结束。
///
/// 这里给宿主一个可等待的信号：StopEngine 停完引擎后请求退出，Program 收到后正常走完
/// StopAsync 并返回 0。Ctrl+C 仍走原来的 CancellationToken 路径。
/// </remarks>
public static class EngineShutdown
{
    private static readonly TaskCompletionSource<bool> Completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>是否已经有人请求退出（Admin 的 StopEngine）。</summary>
    public static bool WasRequested => Completion.Task.IsCompleted;

    /// <summary>请求宿主退出（可重复调用）。</summary>
    public static void Request() => Completion.TrySetResult(true);

    /// <summary>等待退出请求，或等待传入的取消信号（Ctrl+C）。</summary>
    public static Task WaitAsync(CancellationToken cancellationToken = default)
        => Completion.Task.WaitAsync(cancellationToken);
}
