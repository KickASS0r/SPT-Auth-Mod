using System.Diagnostics;
using System.IO.Compression;
using SptAuth.Shared;

namespace Authenticator;

/// <param name="Key">Text of the SIC page: "merr-" + Key</param>
public sealed class PackageException(string key, string detail = "", Exception? inner = null) : Exception($"{key}: {detail}", inner)
{
    public string Key { get; } = key;
    public string Detail { get; } = detail;
}

/// <summary>
/// What a mod package would put where. Decided from the file list of the Forge before anything is loaded, and once more
/// from the archive: both have to be the same.
/// </summary>
/// <param name="Files">Files to install, "SPT_Runtime/user/mods/..." or "BepInEx/...", always with '/'</param>
/// <param name="Units">The topmost new entries of these files</param>
/// <param name="LeftOut">Files of the package that are not installed and that somebody might miss</param>
/// <param name="ClientLeftOut">The package has plugins for the game, but there is no game folder next to the server</param>
public sealed record PackageContent(HashSet<string> Files, List<string> Units, List<string> LeftOut, bool ClientLeftOut)
{
    private const int MaxFiles = 5000;
    private static readonly string[] Documents = [".txt", ".md", ".pdf", ".png", ".jpg", ".jpeg", ".url", ".html", ".rtf"];

    /// <summary>Refuses everything that is not a new folder or file below the four folders mods belong in.</summary>
    public static PackageContent Read(IEnumerable<string> paths, string runtime, bool hasGame)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var units = new List<string>();
        var leftOut = new List<string>();
        bool client = false;
        int count = 0;
        foreach (string path in paths)
        {
            if (++count > MaxFiles)
            {
                throw new PackageException("too-large");
            }
            var parts = path.Replace('\\', '/').Split('/');
            if (path.EndsWith('/') || path.EndsWith('\\'))
            {
                parts = parts[..^1];
                if (parts.Length == 0 || !parts.All(ModInstall.IsName))
                {
                    throw new PackageException("bad-path", Http.ForLog(path));
                }
                continue; // a folder; only files count
            }
            if (!parts.All(ModInstall.IsName))
            {
                throw new PackageException("bad-path", Http.ForLog(path));
            }
            string full = string.Join('/', parts);
            // files next to the folders: a read-me, or a tool nobody needs for the mod to run
            if (parts.Length == 1)
            {
                if (!IsDocument(full))
                {
                    leftOut.Add(full);
                }
                continue;
            }
            if (full.StartsWith("user/mods/", StringComparison.OrdinalIgnoreCase))
            {
                full = "SPT_Runtime/" + full;
            }
            if (ModInstall.Roots.FirstOrDefault(r => full.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase)) is not { } root)
            {
                throw new PackageException("foreign-file", Http.ForLog(path));
            }
            string rest = full[(root.Length + 1)..];
            bool server = root == ModInstall.Roots[0];
            if (server && !rest.Contains('/'))
            {
                if (!IsDocument(rest))
                {
                    throw new PackageException("foreign-file", Http.ForLog(path));
                }
                continue;
            }
            if (!server && !hasGame)
            {
                client = true;
                continue;
            }
            string unit = root + "/" + rest.Split('/')[0];
            if (!ModInstall.IsUnit(unit))
            {
                throw new PackageException("reserved", Http.ForLog(path));
            }
            if (units.FirstOrDefault(u => string.Equals(u, unit, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                unit = known; // one folder in two spellings stays one folder
            }
            else
            {
                if (ModInstall.Exists(ModInstall.Target(runtime, unit)))
                {
                    if (root == "BepInEx/config")
                    {
                        continue; // settings somebody already has are never replaced
                    }
                    throw new PackageException("exists", unit);
                }
                units.Add(unit);
            }
            if (!files.Add(root + "/" + unit[(root.Length + 1)..] + rest[(unit.Length - root.Length - 1)..]))
            {
                throw new PackageException("bad-path", Http.ForLog(path));
            }
        }
        return new PackageContent(files, units, leftOut, client);
    }

    private static bool IsDocument(string name) => !name.Contains('.') || Documents.Contains(Path.GetExtension(name).ToLowerInvariant());
}

/// <summary>Unpacks a loaded package into the staging folder, only files the Forge has listed.</summary>
public static class ModPackage
{
    public const long MaxUnpacked = 3L << 30;

    /// <param name="work">Empty folder of our own for what lies between archive and staging</param>
    public static async Task UnpackAsync(string archive, string work, string staged, PackageContent expected, string runtime, bool hasGame, CancellationToken cancel)
    {
        var head = new byte[6];
        await using (var stream = File.OpenRead(archive))
        {
            if (await stream.ReadAtLeastAsync(head, head.Length, false, cancel) < head.Length)
            {
                throw new PackageException("archive");
            }
        }
        if (head.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 3, 4]))
        {
            await UnzipAsync(archive, staged, expected, runtime, hasGame, cancel);
        }
        else if (head.AsSpan().SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
        {
            if (await IsTarAsync(archive, cancel))
            {
                throw new PackageException("archive");
            }
            await Un7zAsync(archive, work, staged, expected, runtime, hasGame, cancel);
        }
        else
        {
            throw new PackageException("archive");
        }
    }

    /// <summary>
    /// The unpacking tool guesses the format by itself. A file can begin like a .7z and still be taken for a .tar, whose
    /// first file name is free text; other formats than the expected one are not wanted here.
    /// </summary>
    private static async Task<bool> IsTarAsync(string archive, CancellationToken cancel)
    {
        var block = new byte[512];
        await using var stream = File.OpenRead(archive);
        if (await stream.ReadAtLeastAsync(block, block.Length, false, cancel) < block.Length)
        {
            return false;
        }
        if (block.AsSpan(257, 5).SequenceEqual("ustar"u8))
        {
            return true;
        }
        // the old format has no name, only the sum of the block with spaces in place of the sum itself, as octal digits
        // tools stop reading at the first other character and do not mind what follows
        string digits = new([.. System.Text.Encoding.Latin1.GetString(block, 148, 8).TrimStart(' ', '\0', '\t').TakeWhile(c => c is >= '0' and <= '7')]);
        if (digits.Length == 0)
        {
            return false;
        }
        int unsigned = 0, signed = 0;
        for (int i = 0; i < block.Length; i++)
        {
            byte b = i is >= 148 and < 156 ? (byte)' ' : block[i];
            unsigned += b;
            signed += (sbyte)b;
        }
        int sum = Convert.ToInt32(digits, 8);
        return sum == unsigned || sum == signed;
    }

    private static async Task UnzipAsync(string archive, string staged, PackageContent expected, string runtime, bool hasGame, CancellationToken cancel)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            Compare(PackageContent.Read(zip.Entries.Select(e => e.FullName), runtime, hasGame), expected);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                // a link inside a package could point anywhere
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                {
                    throw new PackageException("bad-path", Http.ForLog(entry.FullName));
                }
                if (entry.FullName[^1] is '/' or '\\' || Place(entry.FullName, expected) is not { } place)
                {
                    continue;
                }
                await using var from = await entry.OpenAsync(cancel);
                await using var to = Create(staged, place);
                var buffer = new byte[81920];
                for (int read; (read = await from.ReadAsync(buffer, cancel)) > 0;)
                {
                    if ((total += read) > MaxUnpacked)
                    {
                        throw new PackageException("too-large");
                    }
                    await to.WriteAsync(buffer.AsMemory(0, read), cancel);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new PackageException("archive", ex.Message, ex);
        }
    }

    /// <summary>
    /// .NET cannot read .7z. Windows brings a tar.exe that can, Linux has bsdtar (libarchive-tools). It works in a folder
    /// of its own, refuses paths out of it and never sees a name from outside.
    /// </summary>
    private static async Task Un7zAsync(string archive, string work, string staged, PackageContent expected, string runtime, bool hasGame, CancellationToken cancel)
    {
        string? tool = (OperatingSystem.IsWindows() ? [Path.Combine(Environment.SystemDirectory, "tar.exe")] : (string[])["/usr/bin/bsdtar", "/bin/bsdtar"])
            .FirstOrDefault(File.Exists);
        if (tool is null)
        {
            throw new PackageException("no-7z");
        }
        string folder = Path.Combine(work, "7z");
        ModInstall.Delete(folder);
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = folder };
        foreach (string argument in (string[])["-x", "-f", Path.GetFullPath(archive), "-C", Path.GetFullPath(folder)])
        {
            start.ArgumentList.Add(argument);
        }
        using (var process = Process.Start(start) ?? throw new PackageException("no-7z"))
        {
            var errors = process.StandardError.ReadToEndAsync(cancel);
            _ = process.StandardOutput.ReadToEndAsync(cancel);
            try
            {
                var end = process.WaitForExitAsync(cancel);
                var began = Stopwatch.StartNew();
                while (await Task.WhenAny(end, Task.Delay(500, cancel)) != end)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (began.Elapsed > TimeSpan.FromMinutes(5) || Entries(folder).Sum(e => e is FileInfo file ? file.Length : 0) > MaxUnpacked)
                    {
                        throw new PackageException("too-large");
                    }
                }
                await end;
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    process.WaitForExit(5000);
                }
            }
            if (process.ExitCode != 0)
            {
                throw new PackageException("no-7z", Http.ForLog(await errors));
            }
        }
        var entries = Entries(folder).ToList();
        if (entries.FirstOrDefault(e => e.LinkTarget is not null || e.Attributes.HasFlag(FileAttributes.ReparsePoint)) is { } link)
        {
            throw new PackageException("bad-path", Http.ForLog(link.Name));
        }
        var files = entries.OfType<FileInfo>().ToDictionary(f => Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'));
        if (files.Values.Sum(f => f.Length) > MaxUnpacked)
        {
            throw new PackageException("too-large");
        }
        Compare(PackageContent.Read(files.Keys, runtime, hasGame), expected);
        foreach (var (name, file) in files)
        {
            if (Place(name, expected) is { } place)
            {
                string to = Path.Combine(staged, place);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                file.MoveTo(to);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                }
            }
        }
    }

    /// <summary>Everything below a folder, without following links.</summary>
    private static IEnumerable<FileSystemInfo> Entries(string folder) => new DirectoryInfo(folder).EnumerateFileSystemInfos("*",
        new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false })
        .SelectMany(e => e is DirectoryInfo { LinkTarget: null } sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint) ? Entries(sub.FullName).Prepend(e) : [e]);

    private static void Compare(PackageContent found, PackageContent expected)
    {
        if (!found.Files.SetEquals(expected.Files))
        {
            throw new PackageException("differs", found.Files.Except(expected.Files).Concat(expected.Files.Except(found.Files)).FirstOrDefault() ?? "");
        }
    }

    /// <summary>Where a file of the archive goes, spelled as in the list of the Forge; null when it is not installed.</summary>
    private static string? Place(string name, PackageContent expected)
    {
        string path = name.Replace('\\', '/');
        if (path.StartsWith("user/mods/", StringComparison.OrdinalIgnoreCase))
        {
            path = "SPT_Runtime/" + path;
        }
        return expected.Files.TryGetValue(path, out var place) ? place : null;
    }

    private static FileStream Create(string staged, string place)
    {
        string to = Path.Combine(staged, place);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        return new FileStream(to, FileMode.CreateNew, FileAccess.Write);
    }
}
