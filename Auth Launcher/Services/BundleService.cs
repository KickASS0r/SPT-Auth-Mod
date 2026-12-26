using System.IO.Hashing;
using SptAuth.Sync;

namespace SptAuth.Services;

/// <summary>
/// Fetches the asset bundles of the server's mods into SPT_Runtime/user/cache/bundles, the place the game reads them from.
/// The official launcher does the same, but it cannot sign in to a server with password protection.
/// A bundle gets its real name only after size and CRC-32 match, so a broken download is never mistaken for a bundle.
/// </summary>
public static class BundleService
{
    private const int Parallel = 4;
    private const int Attempts = 3;

    public static async Task DownloadAsync(SptApi api, string gamePath, IReadOnlyList<BundleManifestItem> missing,
        IProgress<SyncProgress> progress, CancellationToken token)
    {
        long total = missing.Sum(b => b.Size), done = 0;
        int count = 0;
        string cache = GameReadiness.BundleCache(gamePath);
        Directory.CreateDirectory(cache);
        // on Linux the root "/" is often another file system than the folder
        string full = Path.GetFullPath(cache);
        long free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        if (free < total + (256L << 20))
            throw new IOException(Loc.Choice("Недостаточно места на диске. Нужно: {0}.", "Not enough disk space. Needed: {0}.").Replace("{0}", SyncRules.FormatBytes(total)));

        await System.Threading.Tasks.Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = token }, async (bundle, ct) =>
        {
            string target = GameReadiness.CachedBundle(gamePath, bundle);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string part = target + "." + Guid.NewGuid().ToString("N") + ".part";
            for (int attempt = 1; ; attempt++)
            {
                long received = 0;
                try
                {
                    var crc = new Crc32();
                    await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                    {
                        await api.DownloadBundleAsync(bundle.FileName, async chunk =>
                        {
                            if (received + chunk.Length > bundle.Size)
                                throw new InvalidDataException(Loc.Choice("Файл больше ожидаемого: ", "File larger than expected: ") + bundle.FileName);
                            crc.Append(chunk.Span);
                            await output.WriteAsync(chunk, ct);
                            received += chunk.Length;
                            progress.Report(new SyncProgress(bundle.FileName, received, bundle.Size, Interlocked.Add(ref done, chunk.Length), total, Volatile.Read(ref count), missing.Count));
                        }, ct);
                    }
                    if (received != bundle.Size || crc.GetCurrentHashAsUInt32() != bundle.Crc)
                        throw new InvalidDataException(Loc.Choice("Файл повреждён при передаче: ", "File damaged in transfer: ") + bundle.FileName);
                    File.Move(part, target, overwrite: true);
                    progress.Report(new SyncProgress(bundle.FileName, received, bundle.Size, Interlocked.Read(ref done), total, Interlocked.Increment(ref count), missing.Count));
                    return;
                }
                catch (Exception ex)
                {
                    Interlocked.Add(ref done, -received);
                    try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    // the per-read timeout also ends as a cancellation; only the user's own cancel stops the retries
                    bool retry = ex is IOException or HttpRequestException or InvalidDataException || ex is OperationCanceledException && !ct.IsCancellationRequested;
                    if (!retry) throw;
                    if (attempt < Attempts) { await Task.Delay(500 * attempt, ct); continue; }
                    if (ex is OperationCanceledException) throw new IOException(Loc.Choice("Сервер не отвечает: ", "The server does not answer: ") + bundle.FileName);
                    throw;
                }
            }
        });
    }
}
