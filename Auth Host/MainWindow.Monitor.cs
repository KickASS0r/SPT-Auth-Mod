using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SptAuth.Host;

/// <summary>Performance monitor: slides out at the left of the console, opened with a click on the server state.</summary>
public partial class MainWindow
{
    private const double MonitorWidth = 272;
    private const int MonitorSeconds = 300;

    private readonly UsageHistory _cpuHistory = new(MonitorSeconds);
    private readonly UsageHistory _ramHistory = new(MonitorSeconds);
    private int? _monitoredPid;
    private (long Bytes, double Cpu)? _usage;
    private (ulong Idle, ulong Total) _pcTimes;
    private double _pcCpu;
    private string _headlessShown = "";
    private readonly Dictionary<string, TextBlock> _monitorHeadless = [];

    private void WireMonitor()
    {
        CpuGraph.History = _cpuHistory;
        CpuGraph.Scale = v => v <= 10 ? 10 : v <= 25 ? 25 : v <= 50 ? 50 : 100;
        CpuGraph.Format = v => $"{v:0} %";
        RamGraph.History = _ramHistory;
        RamGraph.Scale = v => Math.Max(1, v <= 8 ? Math.Ceiling(v) : Math.Ceiling(v / 4) * 4);
        RamGraph.Format = v => $"{v:0.0#} GB";
        StatusButton.Click += (_, _) => ToggleMonitor();
        MonitorClose.Click += (_, _) => ToggleMonitor();
        FilterBar.SizeChanged += (_, _) => FitFilterBar();
        FilterRight.SizeChanged += (_, _) => FitFilterBar();
        // a narrower console wraps its lines, the newest one stays in view; not during the layout pass itself,
        // the list would leave a copy of the line behind
        ConsoleList.SizeChanged += (_, _) => Dispatcher.UIThread.Post(
            () => { if (FollowToggle.IsChecked == true) ScrollToEnd(); }, DispatcherPriority.Background);
        if (_settings.ShowMonitor) OpenMonitor();
    }

    private void LocalizeMonitor()
    {
        MonitorTitle.Text = Text.T("monTitle");
        MonitorServerTitle.Text = Text.T("monServer").ToUpperInvariant();
        MonitorPcTitle.Text = Text.T("monPc").ToUpperInvariant();
        MonitorHeadlessTitle.Text = Text.T("monHeadless").ToUpperInvariant();
        MonitorNextTitle.Text = Text.T("monNext").ToUpperInvariant();
        ToolTip.SetTip(MonitorClose, Text.T("close"));
        UpdateMonitorButton();
        _headlessShown = "";
        if (_settings.ShowMonitor) UpdateMonitor();
    }

    private void UpdateMonitorButton()
    {
        MonitorArrow.Text = _settings.ShowMonitor ? "‹" : "›";
        var hint = Text.T(_settings.ShowMonitor ? "monHide" : "monShow");
        ToolTip.SetTip(StatusButton, hint);
        AutomationProperties.SetName(StatusButton, hint);
    }

    private void ToggleMonitor()
    {
        _settings.ShowMonitor = !_settings.ShowMonitor;
        _settings.Save();
        if (_settings.ShowMonitor) OpenMonitor();
        else
        {
            MonitorHost.Width = 0;
            // out of the tab order once the panel is gone
            DispatcherTimer.RunOnce(() => { if (!_settings.ShowMonitor) MonitorHost.IsVisible = false; }, TimeSpan.FromMilliseconds(250));
        }
        UpdateMonitorButton();
        UpdateDetail();
    }

    private void OpenMonitor()
    {
        MonitorHost.IsVisible = true;
        MonitorHost.Width = MonitorWidth;
        UpdateMonitor();
    }

    /// <summary>The right part of the filter bar moves to a second row when the console gets narrow.</summary>
    private void FitFilterBar()
    {
        double need = FilterLeft.DesiredSize.Width + FilterRight.DesiredSize.Width + 12;
        int row = FilterBar.Bounds.Width > 0 && FilterBar.Bounds.Width < need ? 1 : 0;
        if (Grid.GetRow(FilterRight) == row) return;
        Grid.SetRow(FilterRight, row);
        FilterRight.Margin = new Thickness(0, row == 1 ? 6 : 0, 0, 0);
    }

    /// <summary>Every second from Tick, also while the monitor is closed, so that it opens with a history.</summary>
    private void SampleUsage()
    {
        _usage = _server.Usage();
        if (_usage is { } u)
        {
            if (_monitoredPid != _server.ProcessId)
            {
                _monitoredPid = _server.ProcessId;
                _cpuHistory.Clear();
                _ramHistory.Clear();
            }
            _cpuHistory.Add(u.Cpu);
            _ramHistory.Add(u.Bytes / GigaByte);
        }
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            // the kernel time contains the idle time
            ulong total = kernel + user;
            if (_pcTimes.Total != 0 && total > _pcTimes.Total)
                _pcCpu = Math.Clamp(100.0 * (1 - (double)(idle - _pcTimes.Idle) / (total - _pcTimes.Total)), 0, 100);
            _pcTimes = (idle, total);
        }
        if (_settings.ShowMonitor && IsVisible) UpdateMonitor();
    }

    private const double GigaByte = 1L << 30;

    private void UpdateMonitor()
    {
        bool running = _server.Running;
        var up = DateTime.Now - _server.StartedAt;
        MonitorServerInfo.Text = running
            ? $"PID {_server.ProcessId}  ·  " + Text.F("uptime", $"{(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}")
            : Text.T(_state == State.Foreign ? "monForeign" : "monOff");
        if (_ramHistory.Values.Count > 0)
            MonitorServerInfo.Text += "\n" + Text.F(running ? "monPeak" : "monPeakLast", _cpuHistory.Peak, _ramHistory.Peak);
        CpuValue.Text = running && _usage is { } c ? $"{c.Cpu:0} %" : "–";
        RamValue.Text = running && _usage is { } r ? $"{r.Bytes / GigaByte:0.00} GB" : "–";
        CpuGraph.InvalidateVisual();
        RamGraph.InvalidateVisual();

        PcCpuText.Text = $"{_pcCpu:0} %";
        PcCpuBar.Value = _pcCpu;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory))
        {
            PcRamText.Text = Text.F("monOf", (memory.Total - memory.Available) / GigaByte, memory.Total / GigaByte);
            PcRamBar.Value = memory.Load;
        }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(_settings.ServerExePath)!);
            PcDiskLabel.Text = Text.F("monDisk", drive.Name.TrimEnd('\\'));
            PcDiskText.Text = Text.F("monFree", drive.AvailableFreeSpace / GigaByte);
            PcDiskBar.Value = 100.0 * (1 - (double)drive.AvailableFreeSpace / drive.TotalSize);
            PcDisk.IsVisible = true;
        }
        catch
        {
            // network path or drive gone
            PcDisk.IsVisible = false;
        }

        UpdateMonitorHeadless();

        var next = new List<string>();
        if (_settings.DailyRestart && (_restartDue ?? NextRestart()) is { } restart) next.Add(Text.F("monRestart", When(restart)));
        if (_settings.BackupDaily && TryParseTime(_settings.BackupTime, out var time))
        {
            var due = DateTime.Today + time;
            next.Add(Text.F("monBackup", When(due > DateTime.Now ? due : due.AddDays(1))));
        }
        MonitorNext.IsVisible = next.Count > 0;
        MonitorNextText.Text = string.Join("\n", next);

        static string When(DateTime due) => due.ToString(due.Date == DateTime.Today ? "HH:mm" : "dd.MM. HH:mm");
    }

    private void UpdateMonitorHeadless()
    {
        var running = _headless.Where(h => h.Value.Running).OrderBy(h => h.Key, StringComparer.Ordinal).ToList();
        MonitorHeadless.IsVisible = running.Count > 0;
        string Name(string id) => _headlessProfiles.FirstOrDefault(p => p.Id == id)?.Name ?? id;
        // rows are only rebuilt when a client comes, goes or gets another name
        var shown = string.Join("\n", running.Select(h => h.Key + Name(h.Key))) + "\n" + AppTheme.Current;
        if (shown != _headlessShown)
        {
            _headlessShown = shown;
            _monitorHeadless.Clear();
            MonitorHeadlessList.Children.Clear();
            foreach (var (id, _) in running)
            {
                var value = new TextBlock { FontSize = 13, Foreground = AppTheme.Brush("Text") };
                _monitorHeadless[id] = value;
                MonitorHeadlessList.Children.Add(new StackPanel
                {
                    Children = { new TextBlock { Text = Name(id), FontSize = 12, Foreground = AppTheme.Brush("Muted"), TextTrimming = TextTrimming.CharacterEllipsis }, value },
                });
            }
        }
        foreach (var (id, run) in running)
            _monitorHeadless[id].Text = run.Usage() is { } u ? $"RAM {u.Bytes / GigaByte:0.00} GB  ·  CPU {u.Cpu:0} %" : Text.T("hlPreparing");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}
