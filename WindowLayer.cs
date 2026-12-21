using System.Runtime.InteropServices;
using System.Text;

namespace CYEKSoundFactory;

// Z-order helper for the "above the DAW" option: normal windows (such as the
// DAW) never cover us, while an app that fills the whole monitor in the
// foreground takes precedence again.
public static class WindowLayer
{
    public readonly record struct WindowRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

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
}
