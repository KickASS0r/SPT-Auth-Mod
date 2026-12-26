using System.Security.Cryptography;
using SptAuth.Sync;

namespace SptAuth.Services;

public sealed record SyncProgress(string File, long FileDone, long FileSize, long Done, long Total, int FilesDone, int Files);

/// <summary>
/// Client side of the mod sync: compares the game folder with the server's list and applies the difference.
/// Every file is written to SptAuth-sync\tmp first and only moved into place after its SHA-256 matches; removed files
/// go to SptAuth-sync\backup\&lt;time&gt; (the five newest backups are kept). Nothing outside the manifest folders is touched.
/// </summary>
public static class ModSyncService
{
    public static string Folder(string gamePath) => Path.Combine(gamePath, "SptAuth-sync");

    public static SyncPlan Plan(SyncManifest manifest, string gamePath, CancellationToken cancel = default)
    {
        var cache = new HashCache();
        string file = Path.Combine(Folder(gamePath), "hashes.json");
        cache.Load(file);
        // also after a cancel: what was read already need not be read again
        try { return SyncRules.Plan(manifest, gamePath, cache, cancel); }
        finally { cache.Save(file); }
    }

    public static async Task ApplyAsync(SptApi api, string gamePath, SyncManifest manifest, SyncPlan plan, bool removeFiles,
        IProgress<SyncProgress> progress, CancellationToken token)
    {
        string temp = Path.Combine(Folder(gamePath), "tmp");
        Directory.CreateDirectory(temp);
        foreach (var stale in Directory.EnumerateFiles(temp, "*.part"))
            try { File.Delete(stale); } catch (IOException) { }

        long total = plan.DownloadBytes, done = 0;
        int count = 0;
        foreach (var file in plan.Download)
        {
            token.ThrowIfCancellationRequested();
            string full = SyncRules.SafeCombine(gamePath, file.Path)
                ?? throw new InvalidDataException(Loc.Choice("Недопустимый путь: ", "Path not allowed: ") + file.Path);
            string part = Path.Combine(temp, Guid.NewGuid().ToString("N") + ".part");
            long fileDone = 0;
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    await api.DownloadSyncFileAsync(manifest.Profile, file.Path, async chunk =>
                    {
                        hash.AppendData(chunk.Span);
                        await output.WriteAsync(chunk, token);
                        fileDone += chunk.Length;
                        if (fileDone > file.Size) throw new InvalidDataException(Loc.Choice("Файл больше ожидаемого: ", "File larger than expected: ") + file.Path);
                        progress.Report(new SyncProgress(file.Path, fileDone, file.Size, done + fileDone, total, count, plan.Download.Count));
                    }, token);
                }
                if (fileDone != file.Size || !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(file.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.Choice("Файл повреждён при передаче: ", "File damaged in transfer: ") + file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                if (File.Exists(full)) File.SetAttributes(full, FileAttributes.Normal);
                File.Move(part, full, overwrite: true);
            }
            finally
            {
                if (File.Exists(part)) try { File.Delete(part); } catch (IOException) { }
            }
            done += file.Size;
            count++;
            progress.Report(new SyncProgress(file.Path, file.Size, file.Size, done, total, count, plan.Download.Count));
        }

        if (!removeFiles || plan.Remove.Count == 0) return;
        string backups = Path.Combine(Folder(gamePath), "backup");
        string backup = Path.Combine(backups, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        foreach (var relative in plan.Remove)
        {
            string? full = SyncRules.SafeCombine(gamePath, relative);
            if (full is null || !File.Exists(full)) continue;
            string target = Path.Combine(backup, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(full, target, overwrite: true);
        }
        foreach (var old in Directory.GetDirectories(backups).OrderByDescending(d => d, StringComparer.Ordinal).Skip(5))
            try { Directory.Delete(old, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
