using System.Windows;
using System.Windows.Input;

namespace CYEKSoundFactory;

public enum DockEdge { Left, Right, Top, Bottom }

public static class DockEdges
{
    public static readonly DockEdge[] All = [DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom];

    public static string Key(DockEdge edge) => edge switch
    {
        DockEdge.Left => "left",
        DockEdge.Right => "right",
        DockEdge.Top => "top",
        _ => "bottom"
    };

    public static string Label(DockEdge edge) => edge switch
    {
        DockEdge.Left => "左边缘",
        DockEdge.Right => "右边缘",
        DockEdge.Top => "上边缘",
        _ => "下边缘"
    };

    public static string ShortLabel(DockEdge edge) => edge switch
    {
        DockEdge.Left => "左",
        DockEdge.Right => "右",
        DockEdge.Top => "上",
        _ => "下"
    };

    public static bool TryParse(string? value, out DockEdge edge)
    {
        edge = DockEdge.Right;
        switch (value?.Trim().ToLowerInvariant())
        {
            case "left": edge = DockEdge.Left; return true;
            case "right": edge = DockEdge.Right; return true;
            case "top": edge = DockEdge.Top; return true;
            case "bottom": edge = DockEdge.Bottom; return true;
            default: return false;
        }
    }

    public static DockEdge Parse(string? value) => TryParse(value, out var edge) ? edge : DockEdge.Right;

    public static List<DockEdge> Enabled(Library library)
    {
        var list = new List<DockEdge>();
        foreach (var key in library.DockEnabledEdges)
            if (TryParse(key, out var edge) && !list.Contains(edge)) list.Add(edge);
        if (list.Count == 0) list.Add(DockEdge.Right);
        return list;
    }

    // Direction used by the title-bar button when only one direction is enabled.
    public static DockEdge Primary(Library library)
    {
        var enabled = Enabled(library);
        return TryParse(library.DockEdge, out var edge) && enabled.Contains(edge) ? edge : enabled[0];
    }
}

// Keeps the persisted docking preferences in sane ranges. Called from
// Library.Normalize() and after the settings dialog saves.
public static class DockPrefs
{
    public const int DefaultLeaveMs = 500, DefaultHoverMs = 120, DefaultAnimMs = 180;
    public const int DefaultUndockDistance = 48, DefaultBarWidth = 28;

    public static void Sanitize(Library library)
    {
        var edges = new List<string>();
        foreach (var raw in library.DockEnabledEdges ?? [])
        {
            if (DockEdges.TryParse(raw, out var edge))
            {
                var key = DockEdges.Key(edge);
                if (!edges.Contains(key)) edges.Add(key);
            }
        }
        if (edges.Count == 0) edges.Add("right");
        library.DockEnabledEdges = edges;
        if (!DockEdges.TryParse(library.DockEdge, out var current) || !edges.Contains(DockEdges.Key(current)))
            current = DockEdges.Parse(edges[0]);
        library.DockEdge = DockEdges.Key(current);
        library.DockLeaveMs = Math.Clamp(library.DockLeaveMs, 0, 5000);
        library.DockHoverMs = Math.Clamp(library.DockHoverMs, 0, 2000);
        library.DockAnimMs = Math.Clamp(library.DockAnimMs, 0, 2000);
        library.DockUndockDistance = Math.Clamp(library.DockUndockDistance, 0, 500);
        library.DockBarWidth = Math.Clamp(library.DockBarWidth, 16, 96);
        if (string.IsNullOrWhiteSpace(library.DockHotkey) || !DockHotkeys.TryParse(library.DockHotkey, out var parsed))
            library.DockHotkey = null;
        else
            library.DockHotkey = DockHotkeys.Format(parsed);
    }
}

// Motion profile for collapse/expand. Themes can later swap DockMotions.Active
// without touching the docking state machine. The default is a light Apple-like
// ease-out push: the panel settles behind the edge while the content slides a
// few pixels toward it, shrinks very slightly and fades.
public sealed record DockMotion(string Id, string Label, Func<double, double> Ease, double ScaleMin, double OpacityMin, double Drift);

public static class DockMotions
{
    public static readonly DockMotion Default = new(
        "apple", "轻推淡入",
        t => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 4),
        ScaleMin: 0.965, OpacityMin: 0.18, Drift: 26);

    public static readonly DockMotion[] All = [Default,
        new("spring", "弹性回弹", Default.Ease, .935, .24, 22),
        new("fade", "静默淡入", t => t*t*(3-2*t), 1, .05, 0),
        new("slide", "边缘滑入", t => 1 - Math.Pow(1-t,3), 1, 1, 68),
        new("none", "即时切换", t => t, 1, 1, 0)];
    public static DockMotion Resolve(ThemeStyle theme, string? id, bool reduced) => reduced ? All[^1] :
        All.FirstOrDefault(m => m.Id == id) ?? All.First(m => m.Id == theme.Motion);
    public static int Recommended(string id) => id switch { "spring" => 220, "fade" => 150, "slide" => 200, "none" => 0, _ => 180 };
    public static (double Scale, double Opacity, double Drift) Content(DockMotion m, double t, bool expand)
    {
        double e = m.Ease(Math.Clamp(t,0,1));
        double hidden = expand ? 1-e : e;
        // Only the content springs. Native window bounds and alpha never overshoot.
        double bounce = expand && m.Id == "spring" ? .041*Math.Sin(3*Math.PI*(t-.28))*Math.Sin(Math.PI*t) : 0;
        return (1-(1-m.ScaleMin)*hidden+bounce, Math.Clamp(1-(1-m.OpacityMin)*hidden,0,1), m.Drift*hidden);
    }
    public static DockMotion Active { get; set; } = Default;
}

public static class DockGeometry
{
    public static Rect ClampToWork(Rect r, Rect work)
    {
        double w = Math.Min(Math.Max(1, r.Width), work.Width);
        double h = Math.Min(Math.Max(1, r.Height), work.Height);
        double x = Math.Clamp(r.X, work.Left, work.Right - w);
        double y = Math.Clamp(r.Y, work.Top, work.Bottom - h);
        return new Rect(x, y, w, h);
    }

    // Full-size window aligned flush with the chosen work-area edge.
    public static Rect Flush(Rect r, DockEdge edge, Rect work)
    {
        var c = ClampToWork(r, work);
        return edge switch
        {
            DockEdge.Left => new Rect(work.Left, c.Y, c.Width, c.Height),
            DockEdge.Right => new Rect(work.Right - c.Width, c.Y, c.Width, c.Height),
            DockEdge.Top => new Rect(c.X, work.Top, c.Width, c.Height),
            _ => new Rect(c.X, work.Bottom - c.Height, c.Width, c.Height)
        };
    }

    // Thin bar left visible on the screen edge when the window is collapsed.
    public static Rect BarRect(Rect expanded, DockEdge edge, double barWidth)
    {
        double b = Math.Clamp(barWidth, 1, Math.Min(expanded.Width, expanded.Height));
        return edge switch
        {
            DockEdge.Left => new Rect(expanded.Left, expanded.Top, b, expanded.Height),
            DockEdge.Right => new Rect(expanded.Right - b, expanded.Top, b, expanded.Height),
            DockEdge.Top => new Rect(expanded.Left, expanded.Top, expanded.Width, b),
            _ => new Rect(expanded.Left, expanded.Bottom - b, expanded.Width, b)
        };
    }

    public static Rect Lerp(Rect a, Rect b, double t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Width + (b.Width - a.Width) * t, a.Height + (b.Height - a.Height) * t);

    // Direction pointing from the screen edge toward the inside of the work area.
    public static (double X, double Y) Inward(DockEdge edge) => edge switch
    {
        DockEdge.Left => (1, 0),
        DockEdge.Right => (-1, 0),
        DockEdge.Top => (0, 1),
        _ => (0, -1)
    };

    public static (double X, double Y) Outward(DockEdge edge)
    {
        var (x, y) = Inward(edge);
        return (-x, -y);
    }

    // Distance between the window and its docked screen edge.
    public static double EdgeDistance(Rect r, DockEdge edge, Rect work) => edge switch
    {
        DockEdge.Left => Math.Abs(r.Left - work.Left),
        DockEdge.Right => Math.Abs(work.Right - r.Right),
        DockEdge.Top => Math.Abs(r.Top - work.Top),
        _ => Math.Abs(work.Bottom - r.Bottom)
    };

    public static bool Contains(Rect r, double x, double y, double tolerance = 0) =>
        x >= r.Left - tolerance && x <= r.Right + tolerance && y >= r.Top - tolerance && y <= r.Bottom + tolerance;

    public static bool Nearly(Rect a, Rect b, double tolerance = 1) =>
        Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance &&
        Math.Abs(a.Width - b.Width) <= tolerance && Math.Abs(a.Height - b.Height) <= tolerance;
}

// Global docking hotkey: a keyboard combo (registered with RegisterHotKey) or
// a mouse chord (polled: Ctrl/Alt/Shift/Win + middle or X1/X2 button).
public readonly record struct DockHotkey(bool Ctrl, bool Alt, bool Shift, bool Win, string Key)
{
    public bool IsMouse => DockHotkeys.MouseKeys.Contains(Key);
}

public static class DockHotkeys
{
    public static readonly string[] MouseKeys = ["MouseMiddle", "MouseX1", "MouseX2"];
    static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = "Space", ["tab"] = "Tab", ["enter"] = "Enter", ["return"] = "Enter",
        ["esc"] = "Escape", ["escape"] = "Escape", ["backspace"] = "Backspace",
        ["insert"] = "Insert", ["ins"] = "Insert", ["delete"] = "Delete", ["del"] = "Delete",
        ["home"] = "Home", ["end"] = "End", ["pageup"] = "PageUp", ["pgup"] = "PageUp",
        ["pagedown"] = "PageDown", ["pgdn"] = "PageDown",
        ["up"] = "Up", ["down"] = "Down", ["left"] = "Left", ["right"] = "Right",
        ["mousemiddle"] = "MouseMiddle", ["middle"] = "MouseMiddle",
        ["mousex1"] = "MouseX1", ["x1"] = "MouseX1", ["xbutton1"] = "MouseX1",
        ["mousex2"] = "MouseX2", ["x2"] = "MouseX2", ["xbutton2"] = "MouseX2"
    };

    static string? CanonicalKey(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 1)
        {
            char c = char.ToUpperInvariant(s[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c.ToString();
            return null;
        }
        if ((s[0] is 'F' or 'f') && int.TryParse(s[1..], out int n) && n is >= 1 and <= 24) return "F" + n;
        if (s.StartsWith("D", StringComparison.OrdinalIgnoreCase) && s.Length == 2 && char.IsDigit(s[1])) return s[1].ToString();
        return Named.TryGetValue(s, out var named) ? named : null;
    }

    public static bool TryParse(string? text, out DockHotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        bool ctrl = false, alt = false, shift = false, win = false;
        string? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win" or "windows": win = true; break;
                default:
                    if (key != null) return false;
                    key = CanonicalKey(part);
                    if (key == null) return false;
                    break;
            }
        }
        // Require at least one modifier so a stray F-key or mouse button never
        // toggles the window across the whole desktop.
        if (key == null || !(ctrl || alt || shift || win)) return false;
        hotkey = new DockHotkey(ctrl, alt, shift, win, key);
        return true;
    }

    public static string Format(DockHotkey hotkey)
    {
        var parts = new List<string>();
        if (hotkey.Ctrl) parts.Add("Ctrl");
        if (hotkey.Alt) parts.Add("Alt");
        if (hotkey.Shift) parts.Add("Shift");
        if (hotkey.Win) parts.Add("Win");
        parts.Add(hotkey.Key);
        return string.Join("+", parts);
    }

    public static string Display(DockHotkey hotkey)
    {
        var parts = new List<string>();
        if (hotkey.Ctrl) parts.Add("Ctrl");
        if (hotkey.Alt) parts.Add("Alt");
        if (hotkey.Shift) parts.Add("Shift");
        if (hotkey.Win) parts.Add("Win");
        parts.Add(hotkey.Key switch
        {
            "MouseMiddle" => "鼠标中键",
            "MouseX1" => "鼠标侧键 1",
            "MouseX2" => "鼠标侧键 2",
            _ => hotkey.Key
        });
        return string.Join(" + ", parts);
    }

    // MOD_ALT / MOD_CONTROL / MOD_SHIFT / MOD_WIN.
    public static uint Modifiers(DockHotkey hotkey) =>
        (hotkey.Alt ? 1u : 0) | (hotkey.Ctrl ? 2u : 0) | (hotkey.Shift ? 4u : 0) | (hotkey.Win ? 8u : 0);

    public static bool TryVirtualKey(string key, out int vk)
    {
        vk = 0;
        if (key.Length == 1)
        {
            char c = key[0];
            if (c is >= 'A' and <= 'Z') vk = c;
            else if (c is >= '0' and <= '9') vk = 0x30 + (c - '0');
            return vk != 0;
        }
        if (key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out int f) && f is >= 1 and <= 24)
        {
            vk = 0x70 + f - 1;
            return true;
        }
        vk = key switch
        {
            "Space" => 0x20, "Tab" => 0x09, "Enter" => 0x0D, "Escape" => 0x1B, "Backspace" => 0x08,
            "Insert" => 0x2D, "Delete" => 0x2E, "Home" => 0x24, "End" => 0x23,
            "PageUp" => 0x21, "PageDown" => 0x22, "Up" => 0x26, "Down" => 0x28, "Left" => 0x25, "Right" => 0x27,
            _ => 0
        };
        return vk != 0;
    }

    public static int MouseVirtualKey(string key) => key switch
    {
        "MouseMiddle" => 0x04,
        "MouseX1" => 0x05,
        "MouseX2" => 0x06,
        _ => 0
    };

    public static bool IsMouseKey(string key) => MouseKeys.Contains(key);

    // Canonical token from a WPF key press; null for a bare modifier key.
    public static string? TokenFromWpfKey(Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System or Key.None) return null;
        if (key is >= Key.D0 and <= Key.D9) return ((int)(key - Key.D0)).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return ((int)(key - Key.NumPad0)).ToString();
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.F1 and <= Key.F24) return key.ToString();
        return key switch
        {
            Key.Space => "Space", Key.Tab => "Tab", Key.Enter => "Enter", Key.Escape => "Escape",
            Key.Back => "Backspace", Key.Insert => "Insert", Key.Delete => "Delete",
            Key.Home => "Home", Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown",
            Key.Up => "Up", Key.Down => "Down", Key.Left => "Left", Key.Right => "Right",
            _ => null
        };
    }
}
