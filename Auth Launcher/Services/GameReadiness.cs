using System.IO.Hashing;
using System.Security.Cryptography;
using SharpHDiffPatch.Core;

namespace SptAuth.Services;

public sealed record BundleManifestItem(string FileName,string ModPath,uint Crc,long Size,long ModifiedUtcTicks);

public static class GameReadiness
{
    /// <summary>Trying again does not help: neither the game file nor its backup is the one the patch was made for.</summary>
    private sealed class OtherGameVersionException(string message):IOException(message);

    /// <summary>
    /// Brings the patched client files in line with the server's current deltas, like the SPT 5.0 launcher
    /// (SPTushonka.Core/Patching/FilePatcher.cs) does on every start (SPT 4.1 ships the same
    /// kind of deltas for Assembly-CSharp.dll): each delta is applied to the untouched
    /// original (*.spt-bak) and the game file is replaced only when the result differs.
    /// SPT AUTH never creates the first backup itself: without *.spt-bak the installation still has to be
    /// prepared once by the stock launcher, otherwise an already patched file could become the "original".
    /// </summary>
    /// <returns>Number of game files that were rewritten.</returns>
    public static int PrepareInstalledFiles(string gamePath,string runtime)
    {
        if(!File.Exists(Path.Combine(gamePath,"EscapeFromTarkov.exe")))
            throw new FileNotFoundException(Loc.F("errGameExe","EscapeFromTarkov.exe"));

        string patches=Path.Combine(runtime,"SPT_Data","Launcher","Patches");
        if(!Directory.Exists(patches))return 0;
        int rewritten=0;
        foreach(string category in Directory.EnumerateDirectories(patches))
        foreach(string delta in Directory.EnumerateFiles(category,"*.delta",SearchOption.AllDirectories))
        {
            var path=Path.GetRelativePath(category,delta);
            string target=Under(gamePath,Path.ChangeExtension(path,null));
            string original=target+".spt-bak";
            if(!File.Exists(original))
                throw new InvalidDataException(Loc.F("stockPatchNeeded",path));
            string temp=target+".auth-"+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                long expectedOriginal=HDiffPatch.GetHDiffOldSize(delta);
                // a game update copied over the install leaves the previous build's backup next to the new original
                if(new FileInfo(original).Length!=expectedOriginal)
                {
                    if(!File.Exists(target) || new FileInfo(target).Length!=expectedOriginal)
                        throw new OtherGameVersionException(Loc.F("stockPatchOther",path));
                    File.Copy(target,original,overwrite:true);
                }

                var patch=new HDiffPatch();
                patch.Initialize(delta);
                patch.Patch(original,temp,useBufferedPatch:false);
                if(File.Exists(target) && SameFileContent(temp,target))continue;
                File.Move(temp,target,overwrite:true);
                rewritten++;
            }
            catch(Exception ex) when(ex is not OtherGameVersionException && ex is (IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException or FormatException))
            {
                throw new InvalidDataException(Loc.F("stockPatchFailed",path),ex);
            }
            finally{ if(File.Exists(temp))File.Delete(temp); }
        }
        return rewritten;
    }

    private static bool SameFileContent(string first,string second)
    {
        using var a=File.OpenRead(first);
        using var b=File.OpenRead(second);
        return a.Length==b.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }

    public static string BundleCache(string gamePath)=>Path.Combine(gamePath,"SPT_Runtime","user","cache","bundles");

    public static string CachedBundle(string gamePath,BundleManifestItem bundle)=>
        Under(BundleCache(gamePath),Path.Combine(bundle.Crc.ToString("X8"),bundle.FileName));

    /// <summary>Bundles of the server's mods that neither the cache nor, for the own server, the mod folder has.</summary>
    public static List<BundleManifestItem> MissingBundles(string gamePath,string runtime,bool local,IReadOnlyList<BundleManifestItem> bundles)
    {
        var missing=new List<BundleManifestItem>();
        foreach(var bundle in bundles)
        {
            if(string.IsNullOrWhiteSpace(bundle.FileName) || bundle.Size<=0)
                throw new InvalidDataException(Loc.T("invalidBundleList"));
            if(HasBundle(CachedBundle(gamePath,bundle),bundle,trustTimestamp:false))continue;
            if(local)
            {
                string mod=Under(runtime,Path.Combine(bundle.ModPath??string.Empty,"bundles",bundle.FileName));
                if(HasBundle(mod,bundle,trustTimestamp:true))continue;
            }
            missing.Add(bundle);
        }
        return missing;
    }

    private static bool HasBundle(string path,BundleManifestItem bundle,bool trustTimestamp)
    {
        var file=new FileInfo(path);
        if(!file.Exists || file.Length!=bundle.Size)return false;
        if(trustTimestamp && file.LastWriteTimeUtc.Ticks==bundle.ModifiedUtcTicks)return true;
        using var stream=file.OpenRead();
        var checksum=new Crc32();
        checksum.Append(stream);
        return checksum.GetCurrentHashAsUInt32()==bundle.Crc;
    }

    private static string Under(string root,string relative)
    {
        if(Path.IsPathRooted(relative))throw new InvalidDataException(Loc.T("invalidBundleList"));
        string parent=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        string path=Path.GetFullPath(Path.Combine(parent,relative));
        if(!path.StartsWith(parent,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.T("invalidBundleList"));
        return path;
    }
}
