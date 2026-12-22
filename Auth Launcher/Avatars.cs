using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SptAuth;

/// <summary>
/// Аватарки профилей: квадратные png в папке avatars рядом с exe, по одной на профиль.
/// Ключ — id профиля (он не меняется при смене ника), для профиля без id — логин.
/// </summary>
public static class Avatars
{
    private const int Size = 256;
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Dir => Path.Combine(Settings.BaseDir, "avatars");

    public static string PathOf(MiniProfile p) => Path.Combine(Dir, Key(p) + ".png");

    public static Bitmap? Get(MiniProfile p)
    {
        var key = Key(p);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        Bitmap? bmp = null;
        var path = PathOf(p);
        try
        {
            if (File.Exists(path)) bmp = new Bitmap(path);
        }
        catch
        {
            // битая картинка — показываем букву
        }
        Cache[key] = bmp;
        return bmp;
    }

    /// <summary>Берёт любую картинку, режет по центру в квадрат и сохраняет 256×256.</summary>
    public static void Set(MiniProfile p, string sourceFile)
    {
        using var src = new Bitmap(sourceFile);
        // Size — в тех же единицах, что ждёт DrawImage (у jpg с dpi ≠ 96 он отличается от PixelSize)
        var w = src.Size.Width;
        var h = src.Size.Height;
        var side = Math.Min(w, h);
        var from = new Rect((w - side) / 2, (h - side) / 2, side, side);

        using var rtb = new RenderTargetBitmap(new PixelSize(Size, Size), new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext())
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            ctx.DrawImage(src, from, new Rect(0, 0, Size, Size));
        }

        Directory.CreateDirectory(Dir);
        var path = PathOf(p);
        var tmp = path + ".tmp";
        rtb.Save(tmp);
        File.Move(tmp, path, overwrite: true);
        Forget(p);
    }

    public static void Remove(MiniProfile p)
    {
        Forget(p);
        var path = PathOf(p);
        if (File.Exists(path)) File.Delete(path);
    }

    private static void Forget(MiniProfile p)
    {
        if (Cache.Remove(Key(p), out var old)) old?.Dispose();
    }

    private static string Key(MiniProfile p)
    {
        var raw = string.IsNullOrWhiteSpace(p.ProfileId) ? "user_" + p.Username : p.ProfileId;
        var bad = Path.GetInvalidFileNameChars();
        return new string(raw.Select(c => bad.Contains(c) ? '_' : c).ToArray());
    }
}
