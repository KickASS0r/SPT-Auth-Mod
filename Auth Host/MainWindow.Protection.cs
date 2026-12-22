namespace SptAuth.Host;

/// <summary>
/// Password protection (Authenticator, part of this package): asked once on a fresh install, later a switch in the
/// settings. Started with Windows nobody can answer: the mod's own default applies, protection on.
/// </summary>
public partial class MainWindow
{
    /// <summary>False when the question is still open (closed with Esc) or the answer could not be saved.</summary>
    private async Task<bool> AskProtection()
    {
        if (!Protection.Undecided(RuntimeFolder)) return true;
        if (DialogOpen) return false;
        var runtime = RuntimeFolder;
        bool yes = await Confirm(Text.T("protAsk"), Text.T("protAskText"), Text.T("protYes"), Text.T("protNo"));
        if (!yes && !_answeredNo) return false;
        return SaveProtection(runtime, yes);
    }

    /// <summary>Start by the user (button, notification area): a fresh install is asked first.</summary>
    private async Task StartByUser()
    {
        if (Protection.Undecided(RuntimeFolder))
        {
            if (!IsVisible) ShowFromTray();
            if (!await AskProtection()) return;
        }
        StartServer();
    }

    private async Task AfterOpen()
    {
        if (_state != State.Stopped) return;
        if (AutoStarted) StartServer();
        else if (await AskProtection() && _settings.StartOnOpen) StartServer();
    }

    private bool SaveProtection(string runtime, bool enabled)
    {
        if (Protection.Write(runtime, enabled) is { } error)
        {
            HostLine(Text.F("protFailed", error), LineKind.Error);
            return false;
        }
        HostLine(Text.T(enabled ? "protOn" : "protOff") + (_server.Running ? " " + Text.T("protRestart") : ""), LineKind.Host);
        // a headless signs in with a service token when the protection is on, else with its profile id
        if (_settings.Headless.Count > 0) HostLine(Text.T("protHeadless"), LineKind.Warning);
        return true;
    }

    private void ShowProtection()
    {
        bool installed = Protection.Installed(RuntimeFolder);
        var (enabled, broken) = Protection.Read(RuntimeFolder);
        ProtectionBox.IsChecked = installed && enabled;
        ProtectionBox.IsEnabled = installed && !broken;
        ProtectionHint.Text = Text.T(!installed ? "protMissing" : broken ? "protBroken" : "protHint");
    }

    /// <summary>Called before the other settings: the switch belongs to the server folder that was shown.</summary>
    private void ApplyProtection()
    {
        bool wanted = ProtectionBox.IsChecked == true;
        if (ProtectionBox.IsEnabled && wanted != Protection.Read(RuntimeFolder).Enabled) SaveProtection(RuntimeFolder, wanted);
    }
}
