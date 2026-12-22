using Avalonia;
using Avalonia.Media;

namespace SptAuth;

/// <summary>
/// Цветовые темы. Цвета кладутся в ресурсы приложения как "T.имя"
/// и берутся в XAML через {DynamicResource T.имя}, так что тема меняется на лету.
/// </summary>
public static class AppTheme
{
    public static readonly string[] Codes = ["teal", "classic", "midnight"];

    public static string Current { get; private set; } = "teal";

    private sealed record Palette(
        string Glow,        // отсвет в углу главного экрана
        string Tint,        // подкраска фоновой картинки (ARGB)
        string Accent,      // рамки, полоски, выделение
        string AccentHover,
        string TileTop, string TileBottom,   // плитка игры и аватарка в карточке
        string BtnTop, string BtnBottom,     // кнопка «Играть»
        string BtnText,
        string CardTop, string CardTop2);    // шапки карточек

    private static readonly Dictionary<string, Palette> Palettes = new()
    {
        // бирюзовая — как было с самого начала
        ["teal"] = new("#22352F", "#00000000", "#9FC7B6", "#B9DCCD",
            "#D3E3DA", "#5F7D70", "#E6EFEA", "#94B1A5", "#22302A", "#24352F", "#20302B"),
        // классика — тёплая, жёлто-песочная
        ["classic"] = new("#3D2C17", "#5C3F2A0C", "#C9C29A", "#DDD6AE",
            "#DED7B6", "#726A4F", "#EFE9CD", "#B2A77E", "#4A3F35", "#36291A", "#2E2A20"),
        // полночь — тёмно-синяя
        ["midnight"] = new("#1B2742", "#6A0A1A40", "#8FA9D6", "#AEC3E8",
            "#CBD6EB", "#4D5F82", "#DEE5F2", "#8193B5", "#1D2537", "#1C2639", "#1B2232"),
    };

    // Surfaces, borders, typography and focus colours are shared by the window and popups.
    public static IBrush Brush(string name) => (IBrush)Application.Current!.Resources["T."+name]!;
    static readonly string[] Roles="Base Rail Surface Field Raised Hover Line Muted Text Heading Active Badge Bar Highlight Check".Split();
    static readonly Dictionary<string,string> Surfaces = new()
    {
        ["teal"]="0C1112 151C1D 182122 0E1617 1C2829 273A39 374F4C 9CB5B2 D3E3E0 EBF4EF 283D3C 465F5D C0111A1A B3DCCE A5D8B7",
        ["classic"]="100F0D 1C1B17 24221C 14130F 2C291F 393527 504937 B8AF98 E0DACA FFFFF3 3E382A 605540 C01D1B16 E4D2A1 BAD29B",
        ["midnight"]="0A0E16 101927 151F30 0C1320 19283C 233752 324B67 99AEC8 D1DEED EAF4FF 253B58 3A526D C00F1827 B4D2FC A7DCCC"
    };

    private static (object? Resources,string? Code,int Brightness,int Tint) _applied;
    public static void Apply(string? code,int brightness=100,int tint=0)
    {
        Current = code is not null && Palettes.ContainsKey(code) ? code : "teal";
        var p = Palettes[Current];
        var r = Application.Current?.Resources;
        if (r is null) return;
        var samePalette=ReferenceEquals(r,_applied.Resources)&&Current==_applied.Code&&brightness==_applied.Brightness;
        if(samePalette&&tint==_applied.Tint)return;
        var cast=Color.Parse(Current=="classic"?"#A87022":Current=="midnight"?"#123679":"#137D71");
        r["T.Tint"]=new SolidColorBrush(new Color((byte)Math.Round(tint*1.9),cast.R,cast.G,cast.B));
        _applied=(r,Current,brightness,tint);
        if(samePalette)return;

        Color Adjust(string hex,bool ink=false)
        {
            var c=Color.Parse(hex);
            var f=(brightness-100)/100d;
            byte Scale(byte v)=>(byte)Math.Clamp(Math.Round(v*(1+f*(ink?.42:1))+(ink?0:Math.Max(f,0)*30)),0,255);
            return new Color(c.A,Scale(c.R),Scale(c.G),Scale(c.B));
        }
        var surfaces=Surfaces[Current].Split();
        for(int i=0;i<Roles.Length;i++)
        {
            var color=Adjust("#"+surfaces[i],i is 7 or 8 or 9 or 13 or 14);
            r["T."+Roles[i]]=new SolidColorBrush(color);
            r["T."+Roles[i]+"Color"]=color;
        }
        foreach(var name in new[]{"SystemAccentColor","SystemAccentColorLight1","SystemAccentColorLight2","SystemAccentColorDark1"})
            r[name]=Adjust(p.Accent,true);
        foreach(var name in new[]{"ComboBoxDropDownBackground","ComboBoxBackground","TextControlBackground","TextControlBackgroundFocused","TextControlBackgroundPointerOver"})
            r[name]=Brush("Field");
        foreach(var name in new[]{"ComboBoxBorderBrushPointerOver","TextControlBorderBrushFocused","TextControlBorderBrushPointerOver","SystemControlHighlightAccentBrush","SystemControlForegroundAccentBrush"})
            r[name]=new SolidColorBrush(Adjust(p.Accent,true));
        r["T.Glow"] = Adjust(p.Glow);
        r["T.Exposure"]=new SolidColorBrush(brightness>100?Colors.White:Colors.Black,Math.Abs(brightness-100)/(brightness>100?310d:115d));
        r["T.Accent"] = new SolidColorBrush(Adjust(p.Accent,true));
        r["T.AccentHover"] = new SolidColorBrush(Adjust(p.AccentHover,true));
        r["ScrollBarSize"]=12d;
        r["ScrollBarThumbBackgroundColor"]=Adjust(p.Accent,true);
        r["ScrollBarPanningThumbBackgroundColor"]=Adjust(p.Accent,true);
        foreach(var key in new[]{"ScrollBarThumbFillPointerOver","ScrollBarThumbFillPressed","ScrollBarButtonArrowForegroundPointerOver","ScrollBarButtonArrowForegroundPressed"})
            r[key]=r["T.AccentHover"];
        foreach(var key in new[]{"ScrollBarForeground","ScrollBarButtonArrowForeground","ScrollBarPanningThumbBackground"})
            r[key]=r["T.Accent"];
        foreach(var key in new[]{"ScrollBarBackground","ScrollBarTrackFill","ScrollBarButtonBackground"})
            r[key]=r["T.Field"];
        foreach(var key in new[]{"ScrollBarBackgroundPointerOver","ScrollBarTrackFillPointerOver","ScrollBarButtonBackgroundPointerOver","ScrollBarButtonBackgroundPressed"})
            r[key]=r["T.Raised"];
        foreach(var key in new[]{"ScrollBarBorderBrush","ScrollBarTrackStroke","ScrollBarTrackStrokePointerOver","ScrollBarButtonBorderBrush"})
            r[key]=r["T.Line"];
        r["T.TileTop"] = Adjust(p.TileTop);
        r["T.TileBottom"] = Adjust(p.TileBottom);
        r["T.BtnTop"] = Adjust(p.BtnTop,true);
        r["T.BtnBottom"] = Adjust(p.BtnBottom,true);
        r["T.BtnText"] = new SolidColorBrush(Color.Parse(p.BtnText));
        r["T.CardTop"] = Adjust(p.CardTop);
        r["T.CardTop2"] = Adjust(p.CardTop2);
    }
}
