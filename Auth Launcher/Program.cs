using System.Diagnostics;
using Avalonia;

namespace SptAuth;

internal static class Program
{
    /// <summary>Пока этот файл лежит, окно ещё ни разу не дорисовалось: если лаунчер упал — значит, на старте.</summary>
    private static string StartMarkerPath => Path.Combine(Settings.BaseDir, "SptAuth.starting");

    /// <summary>Если файл есть — всегда рисуем без видеокарты. Удалить, чтобы вернуть обычную отрисовку.</summary>
    private static string SoftwareFlagPath => Path.Combine(Settings.BaseDir, "SptAuth.software-render");

    public static bool SoftwareRendering { get; private set; }
    public static string? SoftwareReason { get; private set; }

    /// <summary>This is the first run of a version the updater just installed.</summary>
    public static bool Updated { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsLinux()) Services.SelfUpdate.RememberLauncher(Settings.BaseDir);
        Updated = Services.SelfUpdate.IsAfterUpdate(args);
        // лаунчер уже запущен (например, свёрнут в трей) — показываем его окно и выходим
        if (!Services.SelfUpdate.Acquire(args, SingleInstance.TryAcquire))
        {
            SingleInstance.SignalExisting();
            return;
        }

        ChooseRendering(args);
        TryWrite(StartMarkerPath);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

        // Avalonia по умолчанию рисует через DirectX 11 (ANGLE). Если вместо родного d3d11.dll
        // подсовывается DXVK или драйвер кривой, лаунчер падает ещё до первого кадра.
        // Лаунчеру видеокарта не нужна — в таких случаях рисуем процессором.
        if (SoftwareRendering)
            builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
                .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });

        return builder;
    }

    /// <summary>Окно показалось и дорисовалось — старт прошёл нормально.</summary>
    public static void MarkStartedOk()
    {
        try { File.Delete(StartMarkerPath); } catch { /* не страшно */ }
    }

    private static void ChooseRendering(string[] args)
    {
        if (args.Any(a => a.Equals("--software-render", StringComparison.OrdinalIgnoreCase)))
            SoftwareReason = "--software-render";
        else if (File.Exists(SoftwareFlagPath))
            SoftwareReason = Path.GetFileName(SoftwareFlagPath);
        else if (FindDxvk() is { } dxvk)
            SoftwareReason = "DXVK: " + dxvk;
        else if (File.Exists(StartMarkerPath))
        {
            // прошлый запуск умер, не успев нарисовать окно — дальше всегда рисуем процессором
            SoftwareReason = "previous start crashed";
            TryWrite(SoftwareFlagPath);
        }

        SoftwareRendering = SoftwareReason is not null;
    }

    /// <summary>
    /// Ищет d3d11.dll / dxgi.dll не от Microsoft там, откуда Windows их подгрузит лаунчеру:
    /// рядом с exe (эта копия грузится первой) и в системной папке.
    /// </summary>
    private static string? FindDxvk()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var dirs = new[] { Settings.BaseDir, Environment.SystemDirectory };
        foreach (var dir in dirs)
        foreach (var name in new[] { "d3d11.dll", "dxgi.dll" })
        {
            var path = Path.Combine(dir, name);
            try
            {
                if (!File.Exists(path)) continue;
                var info = FileVersionInfo.GetVersionInfo(path);
                var company = info.CompanyName ?? "";
                if (!company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                    return path;
            }
            catch
            {
                // не прочитали — не трогаем
            }
        }
        return null;
    }

    private static void TryWrite(string path)
    {
        try { File.WriteAllText(path, DateTime.Now.ToString("O")); } catch { /* нет прав — не страшно */ }
    }
}
