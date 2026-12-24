using System.Runtime.InteropServices;
using System.Text;

namespace CYEKSoundFactory;

// Z-order helper for the "above the DAW" option: normal windows (such as the
// DAW) never cover us, while an app that fills the whole monitor in the
// foreground takes precedence again.
public static class WindowLayer
{
    public readonly record struct WindowRect(int Left, int Top, int Right, int Bottom);

    public readonly record struct PixelPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }

    delegate bool EnumWindowProc(nint window, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    const uint MonitorDefaultToNearest = 2;
    const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010, SwpNoOwnerZOrder = 0x0200;

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint threadId, EnumWindowProc callback, nint lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    static WindowRect Rect(NativeRect r) => new(r.Left, r.Top, r.Right, r.Bottom);
    static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    public static bool CoversMonitor(WindowRect window, WindowRect monitor, int tolerance = 1) =>
        window.Left <= monitor.Left + tolerance && window.Top <= monitor.Top + tolerance &&
        window.Right >= monitor.Right - tolerance && window.Bottom >= monitor.Bottom - tolerance;

    public static bool IsExternalFullscreen(string windowClass, bool sameProcess, WindowRect window, WindowRect monitor)
    {
        if (sameProcess) return false;
        if (Array.IndexOf(ShellClasses, windowClass) >= 0) return false;
        return CoversMonitor(window, monitor);
    }

    public static nint ForegroundWindow() => GetForegroundWindow();
    public static bool IsExplorerWindow(nint window)
    {
        if (window == 0 || !IsWindowVisible(window)) return false;
        var name = new StringBuilder(64);
        _ = GetClassName(window, name, name.Capacity);
        return name.ToString() is "CabinetWClass" or "ExploreWClass";
    }

    // A visible window owned by another process (e.g. the DAW, a browser, a game).
    public static bool IsForeignWindow(nint window, nint selfWindow, int selfProcessId)
    {
        if (window == 0 || window == selfWindow || !IsWindowVisible(window)) return false;
        GetWindowThreadProcessId(window, out uint pid);
        return pid != 0 && pid != selfProcessId;
    }

    // Returns true when the foreground window belongs to another process and
    // covers its monitor completely (exclusive or borderless full screen).
    public static bool ForegroundFullscreen(nint selfWindow, int selfProcessId, out nint foreground)
    {
        foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == selfWindow || !IsWindowVisible(foreground)) return false;
        GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == selfProcessId) return false;
        if (!GetWindowRect(foreground, out var window)) return false;
        var monitor = MonitorFromWindow(foreground, MonitorDefaultToNearest);
        if (monitor == 0) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        var name = new StringBuilder(64);
        _ = GetClassName(foreground, name, name.Capacity);
        return IsExternalFullscreen(name.ToString(), false, Rect(window), Rect(info.Monitor));
    }

    // HWND_NOTOPMOST alone leaves the window at the top of the normal band,
    // still above a borderless full-screen app; insert it after that app.
    public static void PlaceBehind(nint window, nint other) =>
        SetWindowPos(window, other, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);

    public static PixelPoint? CursorPosition() => GetCursorPos(out var p) ? new PixelPoint(p.X, p.Y) : null;

    // True when the physical screen point belongs to the given top-level window
    // (and is not covered by another window such as a topmost DAW).
    public static bool HitTest(nint window, int x, int y)
    {
        if (window == 0 || !IsWindowVisible(window)) return false;
        var hit = WindowFromPoint(new NativePoint { X = x, Y = y });
        if (hit == 0) return false;
        var root = GetAncestor(hit, 2); // GA_ROOT
        return root == window;
    }

    public static bool MouseButtonsDown()
    {
        foreach (int vk in new[] { 0x01, 0x02, 0x04, 0x05, 0x06 })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }

    public static bool KeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // Any other visible top-level window in this UI thread: dialogs, context
    // menus, drop-down popups and tooltips. Used to keep the window expanded
    // while one of them is open.
    public static bool HasOtherVisibleThreadWindow(nint self)
    {
        uint thread = GetCurrentThreadId();
        bool found = false;
        EnumThreadWindows(thread, (h, _) =>
        {
            if (h == self || !IsWindowVisible(h)) return true;
            if (!GetWindowRect(h, out var rect)) return true;
            if (rect.Right - rect.Left > 0 && rect.Bottom - rect.Top > 0) { found = true; return false; }
            return true;
        }, 0);
        return found;
    }

    public static bool TryGetWorkArea(nint window, out WindowRect work)
    {
        work = default;
        var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
        if (monitor == 0) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        work = Rect(info.Work);
        return true;
    }

    public static bool TryWindowBounds(nint window, out WindowRect bounds)
    {
        bounds = default;
        if (window == 0 || !GetWindowRect(window, out var rect)) return false;
        bounds = Rect(rect);
        return true;
    }

    // Registers a system-wide hotkey; MOD_NOREPEAT (0x4000) stops key repeat.
    public static bool RegisterGlobalHotkey(nint window, int id, uint modifiers, int virtualKey) =>
        window != 0 && RegisterHotKey(window, id, modifiers | 0x4000, (uint)virtualKey);

    public static void UnregisterGlobalHotkey(nint window, int id)
    {
        if (window != 0) UnregisterHotKey(window, id);
    }
}
