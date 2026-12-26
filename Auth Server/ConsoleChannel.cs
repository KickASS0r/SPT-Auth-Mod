using System.Globalization;
using System.Text;

namespace SptAuth.Shared;

/// <summary>
/// Lines the mods write for SPT AUTH Host and SPT AUTH for Linux ("[Console] ...", "@json", "@secret"). The server
/// writes its log to the same output, and that log contains text from clients. So the program that starts the server
/// hands it a random key, the mods put it into every line of their own, and only such lines are obeyed.
/// Without a key (plain console window) the lines carry the bare prefix. Shared source file, linked into each project.
/// </summary>
internal static class ConsoleChannel
{
    public const string Variable = "SPT_AUTH_CONSOLE_KEY";
    public const string Prefix = "[Console] ";
    /// <summary>Start of the line that names what a stopping server is waiting for; host and launcher show it.</summary>
    public const string ShutdownWaits = "Shutdown is waiting for: ";
    private const string Open = "[Console";

    private static readonly string Own = MarkOf(ReadKey());

    public static string NewKey() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>Writes a line of a mod; the text cannot break out of its line.</summary>
    public static void WriteLine(string text) => Console.WriteLine(Own + Clean(text));

    /// <summary>
    /// Reader side: a line with the right key gets the plain prefix; any other line that looks like one is moved by
    /// a space, so that no check for the prefix takes it for real.
    /// </summary>
    public static string Accept(string line, string key, out bool genuine)
    {
        string mark = MarkOf(key);
        genuine = key.Length > 0 && line.StartsWith(mark, StringComparison.Ordinal);
        if (genuine) return Prefix + line[mark.Length..];
        return line.StartsWith(Open, StringComparison.Ordinal) ? " " + line : line;
    }

    /// <summary>Line breaks of every kind, control and invisible formatting characters become a space.</summary>
    public static string Clean(string text)
    {
        if (!text.Any(Unsafe)) return text;
        var sb = new StringBuilder(text.Length);
        foreach (char c in text) sb.Append(Unsafe(c) ? ' ' : c);
        return sb.ToString();
    }

    private static bool Unsafe(char c) => char.GetUnicodeCategory(c)
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static string MarkOf(string key) => key.Length == 0 ? Prefix : Open + " " + key + "] ";

    private static string ReadKey()
    {
        string key = Environment.GetEnvironmentVariable(Variable) ?? "";
        return key.Length == 32 && key.All(char.IsAsciiHexDigitLower) ? key : "";
    }
}
