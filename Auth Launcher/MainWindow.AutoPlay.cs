using Avalonia.Input;
using Avalonia.Interactivity;

namespace SptAuth;

public partial class MainWindow
{
    const int AutoPlaySeconds = 5;

    /// <summary>Seconds left on the big button, 0 = no countdown.</summary>
    int _autoPlayIn;

    /// Only a launcher that could start with one click on "Play" counts down: online, signed in, profile unlocked, no dialog.
    bool CanAutoPlay(string profileId) => !Locked && _ready && IsVisible && !ModalBackdrop.IsVisible
        && _current is { Invalid: false } p && p.ProfileId == profileId && CanEnter(profileId)
        && (!_authServer || SignedIn) && !IsGameRunning();

    /// <summary>
    /// With "ExitAfterGame" the launcher is gone after the game, so the search for updates would never get its turn.
    /// It then runs before the countdown, briefly and without a question. True when it did.
    /// </summary>
    async Task<bool> CheckBeforeAutoPlayAsync()
    {
        if (!_settings.PlayOnOpen || !_settings.ExitAfterGame || !_settings.CheckUpdates
            || _current is not { } profile || !CanAutoPlay(profile.ProfileId)) return false;
        await Task.WhenAny(CheckUpdatesAsync(manual: false, quiet: true), Task.Delay(5000));
        return true;
    }

    /// <summary>
    /// Setting "PlayOnOpen": called once after the launcher was opened, never after a reconnect, a server change or a game.
    /// The countdown is the way out: with "ExitAfterGame" also on, the settings could not be reached otherwise.
    /// </summary>
    async Task PlayOnOpenAsync()
    {
        if (!_settings.PlayOnOpen || _current is not { } profile || !CanAutoPlay(profile.ProfileId)) return;

        var cancel = new TaskCompletionSource();
        void OnInput(object? sender, RoutedEventArgs e) => cancel.TrySetResult();
        var before = StatusText.Text;
        var hint = "";
        AddHandler(PointerPressedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        bool start = true;
        try
        {
            hint = Loc.F("playOnOpenHint", profile.DisplayName) + (string.IsNullOrEmpty(before) ? "" : "\n" + before);
            SetStatus(hint);
            for (int left = AutoPlaySeconds; left > 0 && start; left--)
            {
                _autoPlayIn = left;
                UpdatePlayButton();
                await Task.WhenAny(cancel.Task, Task.Delay(1000));
                start = !cancel.Task.IsCompleted && CanAutoPlay(profile.ProfileId);
            }
        }
        finally
        {
            _autoPlayIn = 0;
            RemoveHandler(PointerPressedEvent, OnInput);
            RemoveHandler(KeyDownEvent, OnInput);
            if (StatusText.Text == hint) SetStatus(before);
            UpdatePlayButton();
        }
        if (start) await PlayAsync();
    }
}
