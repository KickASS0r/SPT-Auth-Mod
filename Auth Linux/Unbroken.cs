using System.Runtime.InteropServices;

namespace SptAuth.Linux;

/// <summary>
/// From stopping the server to starting it again: Ctrl+C or a closed connection must not end this half way, neither this
/// program nor the ones it starts. The output goes on without a terminal, and into a log if there is one.
/// </summary>
public sealed class Unbroken : IDisposable
{
    private readonly TextWriter _output = Console.Out, _errors = Console.Error;
    private readonly PosixSignalRegistration[] _signals;
    private readonly TextWriter? _log;

    /// <summary>The log is closed at the end.</summary>
    public Unbroken(TextWriter? log = null)
    {
        _log = log;
        // read in a terminal later, so it gets the same text as this one
        var clean = log is null ? null : new Plain(log);
        // Ctrl+Z too: it would hold this program while the server is stopped
        PosixSignal[] unix = OperatingSystem.IsWindows() ? [] : [PosixSignal.SIGTSTP];
        _signals = [.. unix.Concat([PosixSignal.SIGINT, PosixSignal.SIGHUP, PosixSignal.SIGTERM, PosixSignal.SIGQUIT]).Select(s => PosixSignalRegistration.Create(s, context => context.Cancel = true))];
        Console.SetOut(new Quiet(_output, clean));
        Console.SetError(new Quiet(_errors, clean));
        Tool.Detached = Update.HasSystem;
    }

    public void Dispose()
    {
        Tool.Detached = false;
        Console.SetOut(_output);
        Console.SetError(_errors);
        foreach (var signal in _signals) signal.Dispose();
        // on a full disk the rest of it cannot be written; that says nothing about what was done here
        try { _log?.Dispose(); }
        catch (IOException) { }
    }

    private sealed class Quiet(TextWriter inner, TextWriter? log) : TextWriter
    {
        public override System.Text.Encoding Encoding => inner.Encoding;
        public override void Write(char value) => Write(value.ToString());
        public override void Write(string? value)
        {
            try { inner.Write(value); }
            catch (IOException) { }
            if (log is null) return;
            // output and errors share the log
            lock (log)
                try { log.Write(value); }
                catch (IOException) { }
        }
        public override void WriteLine(string? value) => Write(value + "\n");
    }
}
