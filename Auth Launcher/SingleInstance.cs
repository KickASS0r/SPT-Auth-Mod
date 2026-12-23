namespace SptAuth;

/// <summary>
/// Только один лаунчер за раз. Повторный запуск ярлыка не открывает второй экземпляр
/// (два лаунчера дрались бы за сервер), а будит уже запущенный — тот достаёт окно из трея.
/// </summary>
public static partial class SingleInstance
{
    private const string MutexName = @"Local\SPT.Auth.Launcher.SingleInstance";
    private const string ShowEventName = @"Local\SPT.Auth.Launcher.Show";

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;

    /// <summary>true — мы первые и единственные; false — лаунчер уже запущен.</summary>
    public static bool TryAcquire()
    {
        if (!OperatingSystem.IsWindows()) return TryLock();
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
        }
        return createdNew;
    }

    /// <summary>Попросить уже запущенный лаунчер показать окно.</summary>
    public static void SignalExisting()
    {
        if(!OperatingSystem.IsWindows()){SignalPipe();return;}
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ShowEventName);
            ev.Set();
        }
        catch
        {
            // первый экземпляр ещё не успел подписаться — ничего страшного
        }
    }

    /// <summary>Ждать сигналов от повторных запусков и вызывать onShow.</summary>
    public static void Listen(Action onShow)
    {
        if (!OperatingSystem.IsWindows()) { _ = Task.Run(() => ListenPipeAsync(onShow)); return; }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                _showEvent.WaitOne();
                onShow();
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceListener",
        };
        thread.Start();
    }
}
