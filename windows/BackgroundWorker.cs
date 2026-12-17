using System.Threading.Channels;

namespace Clothesline;

/// 双通道后台协调器：
/// 1. 串行 I/O 通道（单消费者 Channel）：图片编码、像素哈希、图库写入、缩略图解码、state.json 落盘。
/// 2. 专用后台 STA 线程通道：Shell 回收站（FileSystem.DeleteFile）与过期清理枚举。
internal sealed class BackgroundCoordinator : IDisposable
{
    private readonly Channel<Action> _ioChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });

    private readonly Channel<Action> _staChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });

    private readonly Task _ioConsumer;
    private readonly Thread _staThread;
    private volatile bool _disposed;

    public BackgroundCoordinator()
    {
        _ioConsumer = Task.Run(RunIoLoopAsync);
        _staThread = new Thread(RunStaLoop)
        {
            IsBackground = true,
            Name = "XituStaWorker",
        };
        if (OperatingSystem.IsWindows())
            _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    public int StaThreadId => _staThread.ManagedThreadId;

    public bool PostIo(Action work)
    {
        if (_disposed) return false;
        return _ioChannel.Writer.TryWrite(work);
    }

    public Task EnqueueIoAsync(Action work) => EnqueueIoAsync(() =>
    {
        work();
        return true;
    });

    public Task<T> EnqueueIoAsync<T>(Func<T> work)
    {
        if (_disposed)
            return Task.FromCanceled<T>(new CancellationToken(canceled: true));

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _ioChannel.Writer.TryWrite(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        if (!queued) tcs.TrySetCanceled();
        return tcs.Task;
    }

    public bool PostSta(Action work)
    {
        if (_disposed) return false;
        return _staChannel.Writer.TryWrite(work);
    }

    public Task EnqueueStaAsync(Action work) => EnqueueStaAsync(() =>
    {
        work();
        return true;
    });

    public Task<T> EnqueueStaAsync<T>(Func<T> work)
    {
        if (_disposed)
            return Task.FromCanceled<T>(new CancellationToken(canceled: true));

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _staChannel.Writer.TryWrite(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        if (!queued) tcs.TrySetCanceled();
        return tcs.Task;
    }

    private async Task RunIoLoopAsync()
    {
        await foreach (var work in _ioChannel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { work(); }
            catch (Exception ex) { Log.Error("后台 I/O 任务异常: " + ex); }
        }
    }

    private void RunStaLoop()
    {
        try
        {
            while (_staChannel.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (_staChannel.Reader.TryRead(out var work))
                {
                    try { work(); }
                    catch (Exception ex) { Log.Error("后台 STA 任务异常: " + ex); }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("后台 STA 线程异常退出: " + ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ioChannel.Writer.TryComplete();
        _staChannel.Writer.TryComplete();
    }
}

/// 进程级共享后台协调器。
internal static class BackgroundWork
{
    public static BackgroundCoordinator Coordinator { get; } = new();

    public static void Shutdown() => Coordinator.Dispose();
}

/// 合并连续的 state.json 写入请求：永远只落盘最新快照，严格按串行 I/O 顺序执行，支持退出/迁移时同步排空。
internal sealed class CoalescedStateWriter
{
    private readonly BackgroundCoordinator _coordinator;
    private readonly Func<IReadOnlyList<string>, bool> _save;
    private readonly object _gate = new();
    private IReadOnlyList<string>? _pending;
    private bool _scheduled;
    private bool _lastSucceeded = true;
    private Task<bool> _inflight = Task.FromResult(true);

    public CoalescedStateWriter(BackgroundCoordinator coordinator, Func<IReadOnlyList<string>, bool> save)
    {
        _coordinator = coordinator;
        _save = save;
    }

    public bool LastSucceeded
    {
        get { lock (_gate) return _lastSucceeded; }
    }

    public bool HasPendingOrFailed
    {
        get
        {
            lock (_gate)
                return _scheduled || _pending != null || !_inflight.IsCompleted || !_lastSucceeded;
        }
    }

    public void Enqueue(IReadOnlyList<string> snapshot)
    {
        lock (_gate)
        {
            _pending = snapshot;
            if (_scheduled) return;
            _scheduled = true;
            _inflight = _coordinator.EnqueueIoAsync(DrainLatest);
        }
    }

    public bool Flush(IReadOnlyList<string>? latestSnapshot = null)
    {
        Task<bool> waitTask;
        lock (_gate)
        {
            if (latestSnapshot != null)
            {
                _pending = latestSnapshot;
                if (!_scheduled)
                {
                    _scheduled = true;
                    _inflight = _coordinator.EnqueueIoAsync(DrainLatest);
                }
            }
            waitTask = _inflight;
        }

        var ok = AwaitResult(waitTask);
        while (true)
        {
            Task<bool> next;
            lock (_gate)
            {
                if (!_scheduled && _pending == null && _inflight.IsCompleted)
                    return ok && _lastSucceeded;
                next = _inflight;
            }
            ok = AwaitResult(next);
        }
    }

    private bool DrainLatest()
    {
        IReadOnlyList<string>? snapshot;
        lock (_gate)
        {
            snapshot = _pending;
            _pending = null;
            _scheduled = false;
        }
        if (snapshot == null) return true;
        var ok = _save(snapshot);
        lock (_gate)
        {
            _lastSucceeded = ok;
        }
        return ok;
    }

    private static bool AwaitResult(Task<bool> task)
    {
        try { return task.GetAwaiter().GetResult(); }
        catch { return false; }
    }
}
