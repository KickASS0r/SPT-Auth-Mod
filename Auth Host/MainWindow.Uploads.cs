using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace SptAuth.Host;

/// <summary>
/// Profiles that come from a player's own server: uploads waiting for the owner ("uploads --json", also on the SIC
/// page of the Authenticator) and the import of a file the player sent some other way.
/// </summary>
public partial class MainWindow
{
    private static readonly Version UploadsNeeded = new(1, 10, 0);
    private static readonly Version UploadNumbersNeeded = new(1, 10, 2);
    private Dictionary<string, JsonElement> _uploads = [];

    private bool HasUploads => AuthenticatorVersion() is { } v && v >= UploadsNeeded;

    private async Task<Dictionary<string, JsonElement>> FetchUploads()
    {
        Dictionary<string, JsonElement> uploads = [];
        PlayersImportButton.IsVisible = HasUploads;
        if (!HasUploads || await Query("uploads --json", "uploads") is not { } answer
            || answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("open", out var open) || open.ValueKind != JsonValueKind.Array) return uploads;
        foreach (var upload in open.EnumerateArray()) uploads[Str(upload, "profile")] = upload;
        return uploads;
    }

    private async void OnUploadWaiting(string user)
    {
        Notify(Text.T("plUploadToast"), Text.F("plUploadToastText", user), false);
        if (PlayersPanel.IsVisible) await LoadPlayers();
    }

    private void RenderUpload(Player player, JsonElement upload)
    {
        static string Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n.ToString("N0") : "–";

        bool approved = Str(upload, "state") == "approved";
        PlayerDetail.Children.Add(Heading(Text.T("plUpload")));
        PlayerDetail.Children.Add(new TextBlock
        {
            Text = Text.F(approved ? "plUploadApproved" : "plUploadWaiting", Str(upload, "time")),
            FontSize = 14, Foreground = AppTheme.Brush("Heading"), TextWrapping = TextWrapping.Wrap,
        });
        PlayerDetail.Children.Add(Muted(Text.F("plUploadDiff", Number(upload, "nowLevel"), Number(upload, "level"),
            Number(upload, "nowItems"), Number(upload, "items"), Number(upload, "nowRoubles"), Number(upload, "roubles"))));
        if (upload.TryGetProperty("unknown", out var unknown) && unknown.ValueKind == JsonValueKind.Number && unknown.TryGetInt32(out var count) && count > 0)
            PlayerDetail.Children.Add(Muted(Text.F("plUploadUnknown", count)));
        if (Str(upload, "note") == "changed") PlayerDetail.Children.Add(Muted(Text.T("plUploadChanged")));

        var buttons = new WrapPanel();
        if (!approved)
        {
            var approve = SideButton(Text.T("plApprove"), primary: true);
            approve.Click += async (_, _) => await Decide("approveupload", "plApprove", "plApproveText");
            buttons.Children.Add(Spaced(approve));
        }
        var reject = SideButton(Text.T("plReject"));
        reject.Click += async (_, _) => await Decide("rejectupload", "plReject", "plRejectText");
        buttons.Children.Add(Spaced(reject));
        PlayerDetail.Children.Add(buttons);

        async Task Decide(string command, string title, string text)
        {
            if (!await Confirm(Text.T(title), Text.F(text, player.Nickname), Text.T(title))) return;
            // the number ties the decision to the upload shown here: a newer one needs its own look
            string number = AuthenticatorVersion() >= UploadNumbersNeeded && upload.TryGetProperty("id", out var id) && id.TryGetInt64(out var value) ? $" #{value}" : "";
            var reply = await Ask($"{command} {player.Id}{number}", 60) ?? Text.T("playersNoAnswer");
            await LoadPlayers();
            _detailStatus.Text = reply;
        }
    }

    private async Task ImportProfile()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = Text.T("plImport"),
            FileTypeFilter = [new FilePickerFileType("SPT profile") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (!await Confirm(Text.T("plImport"), Text.F("plImportText", Path.GetFileName(path)), Text.T("plImportYes"))) return;
        var reply = await Ask($"importprofile {path}", 60) ?? Text.T("playersNoAnswer");
        await LoadPlayers();
        PlayersStatus.Text = reply;
    }
}
