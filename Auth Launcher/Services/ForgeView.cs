using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace SptAuth.Services;

/// <summary>One line of the mods list: the mod and what the Forge says about it.</summary>
public sealed record ModRow(ModEntry Mod, ForgeResult? Forge)
{
    public string Name => Mod.Name;
    public string VersionLabel => Mod.VersionLabel;
    public string? Url => Forge?.Url;
    public bool HasStatus => Forge != null;
    public bool HasPage => Url != null;
    public bool NoPage => HasStatus && !HasPage;
    public FontWeight Weight => Forge?.State is ForgeState.Update or ForgeState.Blocked ? FontWeight.Bold : FontWeight.Normal;

    public string Status => Forge == null ? "" : Forge.State switch
    {
        ForgeState.Update => ForgeText.F("Update", Forge.Latest),
        ForgeState.Blocked => ForgeText.F("Blocked", Forge.Latest),
        _ => ForgeText.T(Forge.State.ToString()),
    };

    public string Tip
    {
        get
        {
            if (Forge == null) return "";
            var tip = Forge.State switch
            {
                ForgeState.Blocked => string.IsNullOrEmpty(Forge.Detail) ? ForgeText.T("BlockedNeeds") : ForgeText.F("BlockedTip", Forge.Detail),
                ForgeState.Unlisted => ForgeText.F("UnlistedTip", Forge.Latest),
                ForgeState.NoVersionNumber when Forge.Latest != null && Mod.VersionOfFile && Mod.VersionLabel.Length > 0 => ForgeText.F("FileVersionTip", Mod.VersionLabel, Forge.Latest),
                ForgeState.NoVersion when Forge.Latest != null => ForgeText.F("OtherVersionTip", Forge.Latest),
                _ => ForgeText.T(Forge.State + "Tip"),
            };
            if (Forge.State != ForgeState.Blocked && Forge.Detail != null) tip += "\n" + ForgeText.F("OtherPart", Forge.Detail);
            if (Forge.Name != null) tip += "\n" + ForgeText.F("NameThere", Forge.Name);
            return HasPage ? tip + "\n" + ForgeText.T("Open") : tip;
        }
    }
}

/// <summary>Answers of the Forge for the mods list and the number on the button that opens it. Used only from the window's thread.</summary>
public sealed class ForgeView
{
    private Dictionary<string, ForgeResult> _results = [];
    private string _spt = "", _error = "", _notice = ""; // _spt: version the answers are for, empty before the first ones
    private string? _place, _server; // _server: folder and version of the last check

    public bool Checking { get; private set; }

    private DateTime _next = DateTime.MinValue;

    /// <summary>Whether the daily check is due; at once when the mods lie in another place than at the last check.</summary>
    public bool Due(string place) => !Checking && (DateTime.UtcNow >= _next || place != _place);

    /// <summary>The mods could not be read: the daily check tries again later, not with every tick.</summary>
    public void Postpone(string place) => (_next, _place) = (DateTime.UtcNow.AddHours(1), place);

    /// <summary>Version of the server in this SPT_Runtime folder, also readable on Linux; empty when there is none.</summary>
    public static string SptVersion(string runtime)
    {
        try { return Regex.Match(FileVersionInfo.GetVersionInfo(Path.Combine(runtime, "SPTarkov.Server.Core.dll")).ProductVersion ?? "", @"^\d+\.\d+\.\d+").Value; }
        catch (IOException) { return ""; }
    }

    /// <summary>Before the mods are read again: answers and errors count only for the SPT they were asked for, a new one is asked for at once.</summary>
    public void Refresh(string runtime)
    {
        _notice = "";
        var spt = SptVersion(runtime);
        if (_spt.Length > 0 && _spt != spt) (_results, _spt) = ([], "");
        if (_server != null && _server != runtime + "\n" + spt) (_error, _server, _next) = ("", null, DateTime.MinValue);
    }

    /// <summary>A page could not be opened: shown until the mods are read again.</summary>
    public void Fail(string message) => _notice = message;

    private ForgeResult? Find(ModEntry mod) => ForgeCheck.Key(mod) is { } key ? _results.GetValueOrDefault(key)
        : _spt.Length > 0 && ForgeCheck.Nameless(mod) ? new(ForgeState.NoId) : null;

    /// <summary>What needs attention comes first, the rest keeps its order.</summary>
    public List<ModRow> Rows(IEnumerable<ModEntry> mods) => mods.Select(m => new ModRow(m, Find(m)))
        .OrderBy(r => r.Forge?.State switch { ForgeState.Update => 0, ForgeState.Blocked => 1, _ => 2 }).ToList();

    /// <summary>Server part and plugin of one mod have the same page and count once.</summary>
    private int Count(IEnumerable<ModEntry> mods, ForgeState state) =>
        mods.Select(Find).OfType<ForgeResult>().Where(r => r.State == state).DistinctBy(r => r.Url ?? (object)r).Count();

    public int Updates(IEnumerable<ModEntry>? mods) => Count(mods ?? [], ForgeState.Update);

    public string Summary(IReadOnlyCollection<ModEntry> mods) => Checking ? ForgeText.T("Checking") : _notice.Length > 0 ? _notice : _error.Length > 0 ? _error
        : _spt.Length == 0 ? ForgeText.T("Hint")
        : ForgeText.F("Summary", _spt, Count(mods, ForgeState.Update), Count(mods, ForgeState.Blocked), Count(mods, ForgeState.Current), Count(mods, ForgeState.NoVersion),
            mods.Select(Find).Count(r => r?.State is ForgeState.Unlisted or ForgeState.Absent or ForgeState.NoVersionNumber or ForgeState.Unanswered or ForgeState.NoId));

    /// <param name="place">Folders the mods lie in: answers are dropped when others were chosen meanwhile.</param>
    public async Task CheckAsync(List<ModEntry> mods, string runtime, Func<string> place)
    {
        if (Checking) return;
        Checking = true;
        _error = _notice = "";
        var asked = place();
        (_next, _place) = (DateTime.UtcNow.AddDays(1), asked);
        try
        {
            var spt = SptVersion(runtime);
            _server = runtime + "\n" + spt;
            if (spt.Length == 0) throw new ForgeException(ForgeProblem.NoServer, runtime);
            var results = await Task.Run(() => ForgeCheck.RunAsync(mods, spt));
            if (place() == asked) (_results, _spt) = (results, spt);
            else _next = DateTime.MinValue;
        }
        catch (Exception ex)
        {
            // earlier answers stay, the message says that they were not renewed; without network at the start it may be there later
            _error = ex is ForgeException forge ? ForgeText.F("Err" + forge.Problem, forge.Detail) : ex.Message;
            _next = DateTime.UtcNow.AddHours(1);
        }
        finally { Checking = false; }
    }

    /// <summary>The number of updates as a small label in the accent colour.</summary>
    public static Border Badge(int count)
    {
        var text = new TextBlock { Text = count.ToString(), FontSize = 12, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("T.Base");
        var badge = new Border { Child = text, CornerRadius = new CornerRadius(9), MinWidth = 18, Padding = new Thickness(5, 1), VerticalAlignment = VerticalAlignment.Center };
        badge[!Border.BackgroundProperty] = new DynamicResourceExtension("T.Accent");
        badge[!Border.BorderBrushProperty] = new DynamicResourceExtension("T.Base");
        badge.BorderThickness = new Thickness(1); // stays visible on a button that is filled with the accent colour
        return badge;
    }

    /// <summary>Content of a button: the text, and the number of updates behind it when there are any.</summary>
    public static object Label(string text, int count) => count == 0 ? text
        : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }, Badge(count) } };
}
