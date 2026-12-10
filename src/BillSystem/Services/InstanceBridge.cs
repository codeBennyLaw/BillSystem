namespace BillSystem.Services;

/// <summary>
/// 单实例跨进程信号：
/// <list type="bullet">
/// <item><see cref="ShowMainEventName"/>：二次启动时唤起已运行实例的主窗口，不再弹阻塞提示框。</item>
/// <item><see cref="ShutdownEventName"/>：安装程序或自动更新时通知主程序优雅退出，避免残留托盘幽灵图标。</item>
/// </list>
/// </summary>
internal sealed class InstanceBridge : IDisposable
{
    public const string SingleInstanceMutexName = @"Local\BillSystem.SingleInstance";
    public const string ShowMainEventName = @"Local\BillSystem.ShowMain";
    public const string ShutdownEventName = @"Local\BillSystem.Shutdown";

    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _shutdownEvent;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _listener;
    private int _disposed;

    public event Action? ShowRequested;
    public event Action? ShutdownRequested;

    public InstanceBridge()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowMainEventName);
        _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShutdownEventName);

        _listener = new Thread(ListenLoop)
        {
            Name = "BillSystem.InstanceBridge",
            IsBackground = true,
        };
        _listener.Start();
    }

    /// <summary>通知已运行实例把主窗口带到前台。</summary>
    public static bool SignalShowMain() => Signal(ShowMainEventName);

    /// <summary>通知已运行实例优雅退出。</summary>
    public static bool SignalShutdown() => Signal(ShutdownEventName);

    private static bool Signal(string eventName)
    {
        try
        {
            using EventWaitHandle ev = EventWaitHandle.OpenExisting(eventName);
            return ev.Set();
        }
        catch
        {
            return false;
        }
    }

    private void ListenLoop()
    {
        WaitHandle[] handles = { _cts.Token.WaitHandle, _showEvent, _shutdownEvent };
        while (!_cts.IsCancellationRequested)
        {
            int idx;
            try
            {
                idx = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (AbandonedMutexException)
            {
                continue;
            }

            if (idx == 0) return;
            if (idx == 1) ShowRequested?.Invoke();
            else if (idx == 2) ShutdownRequested?.Invoke();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
        try { _listener.Join(300); } catch { }
        _showEvent.Dispose();
        _shutdownEvent.Dispose();
        _cts.Dispose();
    }
}