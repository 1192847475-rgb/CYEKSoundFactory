using System.Windows;
using System.Windows.Media;

namespace CYEKSoundFactory;

public sealed record ThemeColors(string Accent, string Preview, string Rack);
public sealed record ThemeStyle(string Id, string Name, string Background, string Panel, string Plot,
    string Text, string Accent, string Preview, string Rack, string Cursor, string Motion, int Radius)
{
    public ThemeColors Defaults => new(Accent, Preview, Rack);
}

public static class Themes
{
    public static readonly ThemeStyle[] All =
    [
        new("mint", "深海薄荷", "#101218", "#1D2028", "#11141A", "#E5EAF2", "#5CE1C0", "#5CE1C0", "#FFB365", "#FFD54A", "apple", 5),
        new("live", "石墨网格", "#292929", "#414141", "#303030", "#F7F6F2", "#FFC565", "#9ADDFF", "#FF9975", "#FFF689", "slide", 0),
        new("work", "岩灰工作台", "#202426", "#343B3D", "#212829", "#EDEFEB", "#B0DB91", "#A5DB9C", "#F1C989", "#FFF3AB", "apple", 3),
        new("prism", "光谱", "#0B0E18", "#1A2030", "#0C1020", "#E6EBFE", "#C7ED50", "#C7ED50", "#61D8FF", "#FF7993", "spring", 6),
        new("studio", "晨雾", "#CED4DC", "#F3F5F8", "#E1E7ED", "#232C3A", "#125BB8", "#006D64", "#A44414", "#8D2683", "apple", 9),
        new("oled", "黑曜石", "#000000", "#101013", "#000000", "#E4E4E9", "#C4AFFF", "#C1C9D4", "#B49AFF", "#FFD773", "fade", 5),
        new("tape", "琥珀磁带", "#171410", "#28231E", "#140F0C", "#F1E9DA", "#F4B564", "#E9CF99", "#FF9263", "#FFF7DE", "slide", 4),
        new("fruit", "果橙", "#222A30", "#37434D", "#202B31", "#F3F5F6", "#FFB451", "#92E0C2", "#FFB451", "#FDEF94", "spring", 15),
        new("paper", "米纸青苔", "#BDB9A9", "#E3DDCD", "#E1DCCC", "#302F27", "#32674D", "#387254", "#26657B", "#9A4828", "fade", 0)
    ];
    public static ThemeStyle Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];
    public static bool Valid(string? value) => value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
    public static bool Valid(ThemeColors? c) => c != null && Valid(c.Accent) && Valid(c.Preview) && Valid(c.Rack);
    public static void Normalize(Library lib)
    {
        lib.ThemeId = Find(lib.ThemeId).Id;
        lib.ThemeOverrides = (lib.ThemeOverrides ?? []).Where(kv => Find(kv.Key).Id == kv.Key && Valid(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        if (!DockMotions.All.Any(m => m.Id == lib.MotionId)) lib.MotionId = null;
    }

    public static ThemeStyle Current { get; private set; } = All[0];
    static readonly Dictionary<string, SolidColorBrush> brushes = new();
    static Themes() => Recolor(Current, Current.Defaults);
    public static SolidColorBrush Ink(string key) => brushes[key];
    public static SolidColorBrush Snapshot(string key)
    {
        var copy = new SolidColorBrush(Ink(key).Color);
        copy.Freeze();
        return copy;
    }
    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    static Color Alpha(Color c, byte opacity) => Color.FromArgb(opacity, c.R, c.G, c.B);
    static double Luminance(Color c)
    {
        static double Channel(double n) => n < .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4);
        return .2126 * Channel(c.R / 255d) + .7152 * Channel(c.G / 255d) + .0722 * Channel(c.B / 255d);
    }
    static Color On(Color c) => Luminance(c) > .179 ? Colors.Black : Colors.White;
    public static double Contrast(Color a, Color b)
    {
        double ratio = (Luminance(a) + .05) / (Luminance(b) + .05);
        return Math.Max(ratio, 1 / ratio);
    }

    // UI-thread brushes stay live, including brushes referenced by C# dialogs and cached drawings.
    static void Recolor(ThemeStyle t, ThemeColors custom)
    {
        var panel = Parse(t.Panel); var text = Parse(t.Text); var plot = Parse(t.Plot); var bg = Parse(t.Background);
        var accent = Parse(custom.Accent); var preview = Parse(custom.Preview); var rack = Parse(custom.Rack);
        bool light = Luminance(panel) > .45;
        var selected = Mix(panel, accent, light ? .12 : .17);
        var warning = Parse(light ? "#93440C" : "#FFB365");
        var safeAccent = Contrast(accent, panel) >= 3 ? accent : text;
        var colors = new Dictionary<string, Color>
        {
            ["CanvasBg"] = bg,
            ["Panel"] = panel,
            ["Plot"] = plot,
            ["TextInk"] = text,
            ["Dim"] = Mix(panel, text, .74),
            ["MenuBg"] = Mix(bg, panel, .52),
            ["ListBg"] = Mix(bg, panel, .65),
            ["Line"] = Mix(panel, text, .16),
            ["ButtonBg"] = Mix(panel, text, .075),
            ["Hover"] = Mix(panel, text, .12),
            ["Outline"] = Mix(panel, text, .37),
            ["Track"] = Mix(panel, text, .20),
            ["HeaderBg"] = Mix(panel, text, .04),
            ["GridInk"] = Mix(plot, text, .19),
            ["Selected"] = selected,
            ["SelectedInk"] = Contrast(safeAccent, selected) >= 3 ? safeAccent : text,
            ["Accent"] = accent,
            ["AccentInk"] = safeAccent,
            ["OnAccent"] = On(accent),
            ["PreviewInk"] = preview,
            ["OnPreview"] = On(preview),
            ["PreviewTint"] = Mix(panel, preview, .12),
            ["PreviewEdge"] = Mix(panel, preview, .52),
            ["PreviewFill"] = Alpha(preview, 40),
            ["RackInk"] = rack,
            ["OnRack"] = On(rack),
            ["RackTint"] = Mix(panel, rack, .14),
            ["RackEdge"] = Mix(panel, rack, .52),
            ["RackFill"] = Alpha(rack, 40),
            ["Warning"] = warning,
            ["StarTint"] = Mix(panel, warning, .19),
            ["CursorInk"] = Parse(t.Cursor),
            ["FilterInk"] = Parse(light ? "#116759" : "#71D6DD"),
            ["EffectsInk"] = Parse(t.Id == "paper" ? "#406951" : light ? "#675288" : "#B5A2FF"),
            ["MeterOk"] = Parse(light ? "#26704B" : "#5CE1C0"),
            ["MeterRed"] = Parse(light ? "#A53030" : "#FF6669"),
            ["EqMid"] = Parse(light ? "#28733E" : "#87DD86"),
            ["EqSide"] = Parse(light ? "#0865A3" : "#63BCFF"),
            ["EqLeft"] = Parse(light ? "#74499D" : "#C1A5FF"),
            ["EqStereo"] = Parse(light ? "#965313" : "#FFC458"),
            ["Thumbnail"] = Mix(plot, text, .65),
            ["Mask"] = Alpha(plot, 150),
            ["Overlay"] = Alpha(bg, 155),
            ["DropFill"] = Alpha(accent, 62),
            ["HintFill"] = Alpha(selected, 246)
        };
        foreach (var (key, value) in colors)
        {
            if (brushes.TryGetValue(key, out var brush)) brush.Color = value;
            else brushes[key] = new SolidColorBrush(value);
        }
    }
    public static void Apply(ThemeStyle t, ThemeColors? colors)
    {
        Current = t;
        Recolor(t, Valid(colors) ? colors! : t.Defaults);
        var resources = Application.Current.Resources;
        // WPF freezes Freezables added to Application.Resources. Never put live drawing brushes there.
        foreach (var (key, brush) in brushes)
            if (resources[key] is not SolidColorBrush old || old.Color != brush.Color) resources[key] = Snapshot(key);
        resources["ButtonRadius"] = new CornerRadius(t.Radius);
    }
}
