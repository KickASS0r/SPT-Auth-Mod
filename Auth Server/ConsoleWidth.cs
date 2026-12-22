using System.Runtime.CompilerServices;
using Spectre.Console;

namespace SptAuth.Server;

/// <summary>
/// The server logs through Spectre.Console, which assumes 80 columns when the output is a pipe and breaks every longer
/// line into several. SPT AUTH Host then gets chopped lines (and search and filters see only fragments), so a piped
/// server gets a practically unlimited width; the reader wraps to its own window. A real console window stays as it is.
/// </summary>
internal static class ConsoleWidth
{
    private const int Unlimited = 1_000_000;

    /// <summary>Called when the mod's metadata is created: the first code of this mod the server runs.</summary>
    public static void Apply()
    {
        try
        {
            if (Console.IsOutputRedirected) Set();
        }
        catch (Exception)
        {
            // only the line breaks depend on this
        }
    }

    // own method: a missing or changed Spectre.Console then throws inside the try above
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set() => AnsiConsole.Profile.Width = Unlimited;
}
