using SptAuth.Shared;

namespace SptAuth.Linux;

/// <summary>
/// The output of this program ends up in the terminal of an administrator, and much of it is text of mods, logs and settings the
/// service user can write: control characters that steer the terminal become spaces. Only line ends and tabs stay.
/// </summary>
public sealed class Plain(TextWriter inner) : TextWriter
{
    public static void Install()
    {
        Console.SetOut(new Plain(Console.Out));
        Console.SetError(new Plain(Console.Error));
    }

    /// <summary>A foreign text inside a line: it must not start a line of its own either.</summary>
    public static string Line(string? text) => ConsoleChannel.Clean(text ?? "");

    public override System.Text.Encoding Encoding => inner.Encoding;
    public override void Flush() => inner.Flush();
    public override void Write(char value) => Write(value.ToString());
    public override void Write(string? value)
    {
        if (value is null) return;
        inner.Write(string.Join('\n', value.Replace("\r\n", "\n").Split('\n').Select(line => string.Join('\t', line.Split('\t').Select(ConsoleChannel.Clean)))));
    }
    public override void WriteLine() => inner.Write("\n");
    public override void WriteLine(string? value) => Write(value + "\n");
}
