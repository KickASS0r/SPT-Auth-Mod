using System.Text.RegularExpressions;
using Avalonia.Media;

namespace SptAuth.Host;

public enum LineKind { Normal, Success, Warning, Error, Reply, Command, Host }

/// <summary>One line in the console view.</summary>
public sealed class ConsoleLine(string text, LineKind kind, IBrush brush, DateTime time)
{
    public string Text { get; } = text;
    public LineKind Kind { get; } = kind;
    public IBrush Brush { get; } = brush;
    public string Time { get; } = time.ToString("HH:mm:ss");
    public bool IsProblem => Kind is LineKind.Warning or LineKind.Error;
}

public static partial class Ansi
{
    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Sequence();

    [GeneratedRegex(@"\x1B\[([0-9;]*)m")]
    private static partial Regex Graphics();

    public static string Strip(string text) => Sequence().Replace(text, "");

    /// <summary>The first foreground colour the line sets, or null.</summary>
    public static Color? Foreground(string text)
    {
        foreach (Match match in Graphics().Matches(text))
        {
            var parts = match.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => int.TryParse(p, out var n) ? n : -1).ToArray();
            for (int i = 0; i < parts.Length; i++)
            {
                int code = parts[i];
                if (code == 38 && i + 4 < parts.Length && parts[i + 1] == 2)
                    return Color.FromRgb((byte)parts[i + 2], (byte)parts[i + 3], (byte)parts[i + 4]);
                if (code == 38 && i + 2 < parts.Length && parts[i + 1] == 5)
                    return Palette256(parts[i + 2]);
                if (code is >= 30 and <= 37) return Basic[code - 30];
                if (code is >= 90 and <= 97) return Bright[code - 90];
            }
        }
        return null;
    }

    private static readonly Color[] Basic =
        [Color.Parse("#6E7681"), Color.Parse("#E5534B"), Color.Parse("#57AB5A"), Color.Parse("#C69026"),
         Color.Parse("#539BF5"), Color.Parse("#B083F0"), Color.Parse("#39C5CF"), Color.Parse("#ADBAC7")];

    private static readonly Color[] Bright =
        [Color.Parse("#8B949E"), Color.Parse("#FF7B72"), Color.Parse("#7EE787"), Color.Parse("#F2CC60"),
         Color.Parse("#79C0FF"), Color.Parse("#D2A8FF"), Color.Parse("#56D4DD"), Color.Parse("#F0F6FC")];

    private static Color Palette256(int n)
    {
        if (n < 8) return Basic[n];
        if (n < 16) return Bright[n - 8];
        if (n >= 232) { var g = (byte)(8 + (n - 232) * 10); return Color.FromRgb(g, g, g); }
        n -= 16;
        byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
        return Color.FromRgb(Level(n / 36), Level(n / 6 % 6), Level(n % 6));
    }

    /// <summary>Kind of a server line: by its colour when the server sends one, else by its words.</summary>
    public static LineKind Classify(string clean, Color? colour, bool stderr)
    {
        if (clean.StartsWith("[Console] ", StringComparison.Ordinal)) return LineKind.Reply;
        if (colour is { } c)
        {
            if (c.R > 180 && c.G < 140 && c.B < 140) return LineKind.Error;
            if (c.R > 160 && c.G > 120 && c.B < 110) return LineKind.Warning;
            if (c.G > 150 && c.R < 140 && c.B < 150) return LineKind.Success;
        }
        if (stderr) return LineKind.Error;
        var lower = clean.ToLowerInvariant();
        if (lower.Contains("exception") || lower.Contains("error") || lower.Contains("fehler") || lower.Contains("ошибк") || lower.Contains("错误"))
            return LineKind.Error;
        if (lower.Contains("warn") || lower.Contains("unable to") || lower.Contains("failed") || lower.Contains("предупрежд") || lower.Contains("警告"))
            return LineKind.Warning;
        return LineKind.Normal;
    }
}
