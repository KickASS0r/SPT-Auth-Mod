using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptAuth.Services;

public static class SafeFile
{
    public static void Write(string path, byte[] data, string? previous = null)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { fs.Write(data); fs.Flush(true); }
            if (File.Exists(path)) File.Replace(temp, path, previous);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed record Snapshot(string Path, string Id, string User, DateTime Time, string Reason)
{
    public string TimeLabel=>$"{Time:dd.MM.yyyy  HH:mm:ss}";
    public string ReasonLabel=>Reason switch {
        "auto"=>Loc.Message("Before game launch"),
        "manual"=>Loc.Message("Manual backup"),
        "wipe"=>Loc.Message("Before progress reset"),
        "delete"=>Loc.Message("Before profile deletion"),
        "restore"=>Loc.Message("Before restoring"),
        _=>Reason};
    public override string ToString() => $"{TimeLabel}     {User}   ·   {ReasonLabel}";
}

public sealed class Backups(string runtime)
{
    public string Root
    {
        get
        {
            string root=Path.Combine(runtime, "user", "SptAuthBackups");
            Legacy.MoveBackups(runtime, root);
            return root;
        }
    }
    private string ProfilePath(string id)
    {
        if (!Regex.IsMatch(id, @"\A[a-fA-F0-9]{24}\z")) throw new InvalidDataException(Loc.Message("Invalid profile ID"));
        return Path.Combine(runtime,"user","profiles",id+".json");
    }
    static (string Id, string User) Inspect(byte[] data)
    {
        using var doc = JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=256});
        var obj=doc.RootElement;
        var info=obj.GetProperty("info");
        var id=info.GetProperty("id").GetString()!;
        var user=info.GetProperty("username").GetString()!;
        if (string.IsNullOrWhiteSpace(user) || !Regex.IsMatch(id,@"\A[a-fA-F0-9]{24}\z") ||
            obj.GetProperty("characters").ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException(Loc.Message("Invalid SPT profile"));
        return (id,user);
    }
    /// <summary>Null when the file is not a readable SPT profile.</summary>
    static (string Id, string User)? TryInspect(byte[] data)
    {
        try { return Inspect(data); }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException) { return null; }
    }
    public string Save(string id, string user, string reason)
    {
        var data = File.ReadAllBytes(ProfilePath(id));
        if (Inspect(data)!=(id,user)) throw new InvalidDataException(Loc.Message("Profile changed. Refresh."));
        var dir=Path.Combine(Root,id);
        Directory.CreateDirectory(dir);
        if (!Regex.IsMatch(reason,@"\A[a-z]+\z")) throw new ArgumentException(nameof(reason));
        var path=Path.Combine(dir,$"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{reason}.json");
        SafeFile.Write(path,data);
        if (!data.AsSpan().SequenceEqual(File.ReadAllBytes(path))) throw new IOException(Loc.Message("Backup verification failed."));
        if (reason=="auto")
        {
            foreach (var old in Directory.GetFiles(dir,"*-auto.json").OrderDescending().Skip(10))
                if (Regex.IsMatch(Path.GetFileName(old),@"^\d{8}-\d{6}-\d{7}-auto\.json$"))
                    try { File.Delete(old); } catch (IOException) { }
        }
        return path;
    }
    public List<Snapshot> List()
    {
        var result=new List<Snapshot>();
        if (!Directory.Exists(Root)) return result;
        var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=1,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach(var file in Directory.EnumerateFiles(Root,"*.json",options))
        {
            try
            {
                var (id,user)=Inspect(File.ReadAllBytes(file));
                if (Path.GetDirectoryName(file)==Path.Combine(Root,id))
                    result.Add(new(file,id,user,File.GetLastWriteTime(file),Path.GetFileNameWithoutExtension(file).Split('-').Last()));
            } catch (Exception e) when (e is JsonException or InvalidDataException or IOException or InvalidOperationException or ArgumentException or KeyNotFoundException) { }
        }
        return result.OrderByDescending(x=>x.Time).ToList();
    }
    public void Delete(Snapshot item)
    {
        string file=Path.GetFullPath(item.Path);
        string expected=Path.GetFullPath(Path.Combine(Root,item.Id));
        if(!Regex.IsMatch(item.Id,@"\A[a-fA-F0-9]{24}\z") ||
           !string.Equals(Path.GetDirectoryName(file),expected,StringComparison.OrdinalIgnoreCase) ||
           !Path.GetExtension(file).Equals(".json",StringComparison.OrdinalIgnoreCase) ||
           (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 ||
           (File.GetAttributes(expected)&FileAttributes.ReparsePoint)!=0 ||
           (File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0 ||
           Inspect(File.ReadAllBytes(file))!=(item.Id,item.User))
            throw new InvalidDataException(Loc.Message("Backup changed."));
        File.Delete(file);
    }

    public void Restore(Snapshot item, Func<bool> isOffline)
    {
        var target=ProfilePath(item.Id);
        if (!isOffline() || Path.GetDirectoryName(Path.GetFullPath(item.Path))!=Path.Combine(Root,item.Id))
            throw new InvalidOperationException(Loc.Message("Stop the game and server first."));
        var data=File.ReadAllBytes(item.Path);
        if (Inspect(data)!=(item.Id,item.User)) throw new InvalidDataException(Loc.Message("Backup changed."));
        foreach(var other in Directory.EnumerateFiles(Path.GetDirectoryName(target)!,"*.json"))
        {
            if (string.Equals(target,other,StringComparison.OrdinalIgnoreCase)) continue;
            // a damaged profile of somebody else must not stand in the way
            if (TryInspect(File.ReadAllBytes(other)) is not {} identity) continue;
            if (item.User.Equals(identity.User,StringComparison.OrdinalIgnoreCase) || item.Id==identity.Id)
                throw new InvalidOperationException(Loc.Message("Another profile uses the same login or ID."));
        }
        if (File.Exists(target))
        {
            var current=File.ReadAllBytes(target);
            if (TryInspect(current)!=null) Save(item.Id,item.User,"restore");
            // the damaged file is what the backup replaces: keep it as it is, the list of backups does not show it
            else SafeFile.Write(Path.Combine(Root,item.Id,$"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-damaged.json"),current);
        }
        if (!isOffline()) throw new InvalidOperationException(Loc.Message("The server is running."));
        SafeFile.Write(target,data);
    }
}
