using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SptAuth.Shared;

namespace SptAuth.Services;

public enum ModSide { Server, Client }

public sealed record ModEntry(string Name, string? Version)
{
    /// <summary>The dll (or the server mod folder) the entry was read from.</summary>
    public string? Path { get; init; }
    /// <summary>The id the mod gives itself (ModGuid or BepInPlugin); null when it cannot be read.</summary>
    public string? Guid { get; init; }
    /// <summary>The mod names no readable version, <see cref="Version"/> is the one of its file. Authors often leave that at 1.0.0.</summary>
    public bool VersionOfFile { get; init; }
    public string VersionLabel => string.IsNullOrWhiteSpace(Version) ? "" : "v"+Version.TrimStart('v','V');
    public bool Matches(string q) => Name.Contains(q,StringComparison.OrdinalIgnoreCase)
        || VersionLabel.Contains(q,StringComparison.OrdinalIgnoreCase);
}

// Reads mod metadata from the installed files and never loads plugin code.
// Shared with SPT AUTH Host (linked into AuthHost.csproj), so both list the same mods.
public static class ModScanner
{
    public static List<ModEntry> Scan(ModSide side,string dir,Action<List<ModEntry>>? firstPage)
    {
        var result=new List<ModEntry>();
        void Add(ModEntry entry)
        {
            // the name of a server mod is its folder, which others look for
            result.Add(entry with {Name=side==ModSide.Server?entry.Name:Line(entry.Name)??"?",Version=Line(entry.Version),Guid=Line(entry.Guid)});
            if(result.Count==20)firstPage?.Invoke(Sorted(result));
        }
        if(!Directory.Exists(dir))return result;
        var options=new EnumerationOptions {RecurseSubdirectories=true,
            AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true,MaxRecursionDepth=10};
        foreach(string sub in Directory.EnumerateDirectories(dir))
        {
            var folder=Path.GetFileName(sub);
            if(side==ModSide.Server)
            {
                var dlls=SafeEnum(()=>Directory.EnumerateFiles(sub,"*.dll"))
                    .OrderByDescending(f=>Path.GetFileNameWithoutExtension(f).Equals(folder,StringComparison.OrdinalIgnoreCase)).ToList();
                if(dlls.Count==0 && !File.Exists(Path.Combine(sub,"package.json")))continue;
                // the version the mod names itself is the one the server reports; the file version is often left at 1.0.0
                var (dll,own)=dlls.Select(d=>(Dll:d,Info:ServerModInfo.Read(d))).FirstOrDefault(d=>d.Info!=null);
                dll??=dlls.FirstOrDefault();
                Add(new(folder,own?.Version??(dll==null ? null : CachedVersion(dll))) {Path=sub,Guid=own?.Guid,VersionOfFile=own?.Version==null});
            }
            else if(folder.Equals("spt",StringComparison.OrdinalIgnoreCase))
                continue;
            else
            {
                foreach(var dll in SafeEnum(()=>Directory.EnumerateFiles(sub,"*.dll",options)))
                    if(ReadBepInPlugin(dll) is {} info)
                        Add(new(info.Name,info.Version??CachedVersion(dll)) {Path=dll,Guid=info.Guid,VersionOfFile=info.Version==null});
            }
        }
        if(side==ModSide.Client)
        {
            foreach(var file in Directory.EnumerateFiles(dir,"*.dll"))
            {
                if(ReadBepInPlugin(file) is {} plugin)
                    Add(new(plugin.Name,plugin.Version??CachedVersion(file)) {Path=file,Guid=plugin.Guid,VersionOfFile=plugin.Version==null});
            }
        }
        return Sorted(result);
    }

    /// <summary>A text of a mod as one line of limited length. Ids the Forge takes are shorter, so a cut one is never asked for.</summary>
    private static string? Line(string? text) =>
        text!=null && ConsoleChannel.Clean(text.Length>200?text[..200]:text).Trim() is {Length:>0} line?line:null;

    private static List<ModEntry> Sorted(List<ModEntry> result)
    {
        // Folders with only documentation are not plugins. Collapse duplicate declarations,
        // ignoring case, spaces and punctuation without losing extensions such as Extras.
        return result.GroupBy(m=>string.Concat(m.Name.Where(char.IsLetterOrDigit)) is {Length:>0} key ? key : m.Name,
                StringComparer.OrdinalIgnoreCase)
            .Select(g=>g.OrderByDescending(m=>Version.TryParse(m.Version?.TrimStart('v','V'),out var v)?v:null)
                .ThenByDescending(m=>!string.IsNullOrWhiteSpace(m.Version)).ThenByDescending(m=>m.Name.Length).First())
            .OrderBy(m=>m.Name,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long Size,long Modified,string? Version)> Versions=new(StringComparer.OrdinalIgnoreCase);

    private static string? CachedVersion(string dll)
    {
        try
        {
            var file=new FileInfo(dll);
            long size=file.Length, modified=file.LastWriteTimeUtc.Ticks;
            if(Versions.TryGetValue(dll,out var cached) && cached.Size==size && cached.Modified==modified)
                return cached.Version;
            var version=FileVersion(dll);
            Versions[dll]=(size,modified,version);
            return version;
        }
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }

    private static string? FileVersion(string dll)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(dll).FileVersion;
            if (string.IsNullOrWhiteSpace(v)) return null;
            // 1.2.0.0 → 1.2.0
            return v.EndsWith(".0") && v.Count(c => c == '.') == 3 ? v[..^2] : v;
        }
        catch
        {
            return null;
        }
    }

    private sealed record PluginInfo(string Name, string? Version, string? Guid);

    /// <summary>
    /// Достаёт из dll атрибут [BepInPlugin(guid, name, version)] без загрузки сборки:
    /// читаем метаданные и разбираем блоб атрибута руками.
    /// </summary>
    // разобранные dll запоминаем (по имени, размеру и дате), чтобы повторное открытие окна было мгновенным
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PluginInfo?> PluginCache = new();

    private static PluginInfo? ReadBepInPlugin(string dll)
    {
        string key;
        try
        {
            var fi = new FileInfo(dll);
            key = $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return null;
        }
        // a locked file is not kept as "no plugin": it can be read next time
        try { return PluginCache.GetOrAdd(key, _ => ParseBepInPlugin(dll)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static PluginInfo? ParseBepInPlugin(string dll)
    {
        try
        {
            using var stream = File.OpenRead(dll);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return null;
            var md = pe.GetMetadataReader();

            foreach (var handle in md.CustomAttributes)
            {
                var attr = md.GetCustomAttribute(handle);
                if (!IsBepInPluginCtor(md, attr.Constructor)) continue;

                var blob = md.GetBlobReader(attr.Value);
                if (blob.ReadUInt16() != 1) continue; // пролог атрибута
                var guid = blob.ReadSerializedString();
                var name = blob.ReadSerializedString();
                var version = blob.ReadSerializedString();
                if (!string.IsNullOrWhiteSpace(name))
                    return new PluginInfo(name!, string.IsNullOrWhiteSpace(version) ? null : version, string.IsNullOrWhiteSpace(guid) ? null : guid);
            }
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException))
        {
            // не .NET-сборка или битый файл — просто покажем имя файла
        }
        return null;
    }

    private static bool IsBepInPluginCtor(MetadataReader md, EntityHandle ctor)
    {
        if (ctor.Kind != HandleKind.MemberReference) return false;
        var parent = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
        if (parent.Kind != HandleKind.TypeReference) return false;
        var type = md.GetTypeReference((TypeReferenceHandle)parent);
        return md.StringComparer.Equals(type.Name, "BepInPlugin"); // no copy: a damaged dll may use a huge name often
    }

    private static IEnumerable<string> SafeEnum(Func<IEnumerable<string>> f)
    {
        try { return f().ToList(); }
        catch { return []; }
    }
}
