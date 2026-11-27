namespace RanScheduler.Core.Util;

/// <summary>
/// 内部实现的 CompositeDisposable，用于管理多个 IDisposable 资源
/// 避免引入 System.Reactive 依赖
/// </summary>
public sealed class CompositeDisposable : IDisposable
{
    private readonly List<IDisposable> _disposables = new();
    private bool _disposed;

    public void Add(IDisposable disposable)
    {
        if (disposable == null) throw new ArgumentNullException(nameof(disposable));

        lock (_disposables)
        {
            if (_disposed)
            {
                disposable.Dispose();
                return;
            }
            _disposables.Add(disposable);
        }
    }

    public void Dispose()
    {
        List<IDisposable> toDispose;
        lock (_disposables)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = new List<IDisposable>(_disposables);
            _disposables.Clear();
        }

        foreach (var d in toDispose)
        {
            try { d.Dispose(); }
            catch { /* ignore disposal errors */ }
        }
    }
}
