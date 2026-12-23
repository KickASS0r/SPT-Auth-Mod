using System.Text.Json.Serialization;

namespace SptAuth;

/// <summary>Обёртка ответа SPT: { "response": ... }.</summary>
public class SptResponse<T>
{
    public T? Response { get; set; }
}

/// <summary>Answer of the Authenticator API (/authenticator/v1). Never contains the password.</summary>
public class AuthReply
{
    public bool Ok { get; set; }
    public string? Token { get; set; }
    public string? Username { get; set; }
    public string? ProfileId { get; set; }
    public string? Error { get; set; }
    public int? RetryAfterSeconds { get; set; }
    // answer of "upload" (SPT AUTH 1.10.0 and newer)
    public bool TransferEnabled { get; set; }
    public bool UploadEnabled { get; set; }
    public bool Approval { get; set; }
    public long MaxBytes { get; set; }
    public string? UploadState { get; set; }
    public DateTime? UploadTimeUtc { get; set; }
    [JsonIgnore] public int Status { get; set; }
}

/// <summary>Ответ register: { "response": bool, "profiles": [...] }.</summary>
public class SptProfilesChangedResponse
{
    public bool Response { get; set; }
    public List<MiniProfile>? Profiles { get; set; }
}

/// <summary>Краткий профиль, как его отдаёт /launcher/v2/profiles.</summary>
public class MiniProfile
{
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("nickname")] public string Nickname { get; set; } = "";
    [JsonPropertyName("side")] public string Side { get; set; } = "";
    [JsonPropertyName("currlvl")] public int CurrentLevel { get; set; }
    [JsonPropertyName("currexp")] public long CurrentExp { get; set; }
    [JsonPropertyName("prevexp")] public long PrevLevelExp { get; set; }
    [JsonPropertyName("nextlvl")] public long NextLevelExp { get; set; }
    [JsonPropertyName("profileId")] public string ProfileId { get; set; } = "";
    [JsonPropertyName("edition")] public string Edition { get; set; } = "";
    [JsonPropertyName("invalidOrUnloadableProfile")] public bool Invalid { get; set; }
    [JsonPropertyName("wipe")] public bool Wipe { get; set; }

    [JsonIgnore]
    public string DisplayName =>
        string.IsNullOrWhiteSpace(Nickname) || Nickname == "unknown" ? Username : Nickname;

    [JsonIgnore]
    public string Initial => DisplayName.Length > 0 ? DisplayName[..1].ToUpperInvariant() : "?";

    /// <summary>Своя картинка профиля (null — показываем букву).</summary>
    [JsonIgnore]
    public Avalonia.Media.Imaging.Bitmap? Avatar => Avatars.Get(this);

    [JsonIgnore]
    public bool HasAvatar => Avatar is not null;

    [JsonIgnore]
    public bool HasCharacter => CurrentLevel > 0 && !string.IsNullOrWhiteSpace(Side) && Side != "unknown";

    [JsonIgnore]
    public string SideLabel => Invalid ? Loc.T("sideBroken") :
        HasCharacter ? Side.ToUpperInvariant() : Loc.T("sideNone");

    /// <summary>Прогресс текущего уровня в процентах (0–100).</summary>
    [JsonIgnore]
    public double LevelProgress => NextLevelExp > PrevLevelExp
        ? Math.Clamp((CurrentExp - PrevLevelExp) * 100.0 / (NextLevelExp - PrevLevelExp), 0, 100)
        : 0;

    [JsonIgnore]
    public string Subtitle => HasCharacter
        ? $"{Loc.F("level", CurrentLevel)}  ·  {Side.ToUpperInvariant()}"
        : Loc.T("newCharacter");
}
