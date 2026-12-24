using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Media;
using System.Windows.Threading;

namespace CYEKSoundFactory;

public enum DockPhase { None, Expanded, Collapsing, Collapsed, Expanding }

// Injectable OS probes for deterministic UI tests. When null, real Win32
// state is used. Cursor coordinates and work area are in WPF DIPs.
public static class DockProbe
{
    public static Func<(double X, double Y)>? Cursor;
    public static Func<double, double, bool>? Hit;
    public static Func<long>? Clock;
    public static Func<bool>? ButtonsDown;
    public static Func<bool>? Blocked;
    public static Func<Rect>? WorkArea;
    public static Func<bool>? Covered;
}

public partial class MainWindow
{
    const int DockHotkeyId = 0x4359;
    const int DockStartupGraceMs = 4000;

    DockPhase dockPhase = DockPhase.None;
    DockEdge dockEdge = DockEdge.Right;
    Rect dockExpanded, dockBarRect;
    long dockCollapseSince = -1, dockHoverSince = -1, dockGraceUntil;
    bool dockSawCursorInside = true, dockHoverArmed = true;
    int dockDragLocks;
    double dockSavedMinW, dockSavedMinH;
    bool dockHasSavedDims;

    DispatcherTimer? dockAnimTimer;
    long dockAnimStart, dockAnimMs;
    bool dockAnimExpand;
    Rect dockAnimFrom, dockAnimTo;
    Point dockAnimContentOrigin;
    Size dockAnimContentSize;
    DockMotion dockAnimMotion = DockMotions.Default;
    TranslateTransform? dockAnimShift;
    ScaleTransform? dockAnimScale;

    HwndSource? dockSource;
    bool dockHooked, dockHotkeyKeyRegistered, dockHotkeyMouseWasDown, dockSettingsOpen;
    DockHotkey dockHotkey;
    bool dockHasHotkey;
    internal string? dockHotkeyError;

    internal bool IsDockArmed => dockPhase != DockPhase.None;
    internal bool IsDockCollapsed => dockPhase == DockPhase.Collapsed;
    internal bool IsDockAnimating => dockPhase is DockPhase.Collapsing or DockPhase.Expanding;
    internal bool DockSwallowsKeys => dockPhase is DockPhase.Collapsing or DockPhase.Collapsed;
    internal DockEdge CurrentDockEdge => dockEdge;
    internal DockPhase CurrentDockPhase => dockPhase;
    internal Rect DockExpandedBounds => dockExpanded;
    internal Rect DockBarBounds => dockBarRect;

    nint DockHandle => new WindowInteropHelper(this).Handle;

    Matrix DockDeviceToDip()
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    }

    Rect DockWorkArea()
    {
        if (DockProbe.WorkArea != null) return DockProbe.WorkArea();
        var hwnd = DockHandle;
        if (hwnd != 0 && WindowLayer.TryGetWorkArea(hwnd, out var px))
        {
            var m = DockDeviceToDip();
            return new Rect(m.Transform(new Point(px.Left, px.Top)), m.Transform(new Point(px.Right, px.Bottom)));
        }
        return SystemParameters.WorkArea;
    }

    long DockNow() => DockProbe.Clock?.Invoke() ?? Environment.TickCount64;

    bool TryDockCursor(out double x, out double y, out int px, out int py)
    {
        x = y = 0; px = py = 0;
        if (DockProbe.Cursor != null)
        {
            (x, y) = DockProbe.Cursor();
            var source = PresentationSource.FromVisual(this);
            var toDevice = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var p = toDevice.Transform(new Point(x, y));
            px = (int)Math.Round(p.X); py = (int)Math.Round(p.Y);
            return true;
        }
        var real = WindowLayer.CursorPosition();
        if (real == null) return false;
        px = real.Value.X; py = real.Value.Y;
        var d = DockDeviceToDip().Transform(new Point(px, py));
        x = d.X; y = d.Y;
        return true;
    }

    bool DockCursorInsideWindow()
    {
        if (!TryDockCursor(out var x, out var y, out _, out _)) return false;
        return DockGeometry.Contains(new Rect(Left, Top, Width, Height), x, y, 1.5);
    }

    bool DockCursorHitsBar()
    {
        if (!TryDockCursor(out var x, out var y, out int px, out int py)) return false;
        if (!DockGeometry.Contains(dockBarRect, x, y, 1)) return false;
        if (DockProbe.Hit != null) return DockProbe.Hit(x, y);
        return WindowLayer.HitTest(DockHandle, px, py);
    }

    bool DockCovered()
    {
        if (DockProbe.Covered != null) return DockProbe.Covered();
        var h = DockHandle;
        return h != 0 && WindowLayer.ForegroundFullscreen(h, Environment.ProcessId, out _);
    }

    bool DockButtonsDown() => DockProbe.ButtonsDown?.Invoke() ?? WindowLayer.MouseButtonsDown();

    bool DockBlocked()
    {
        if (dockDragLocks > 0) return true;
        if (DockButtonsDown()) return true;
        if (DockProbe.Blocked != null) return DockProbe.Blocked();
        if (WindowLayer.HasOtherVisibleThreadWindow(DockHandle)) return true;
        if (Busy.IsVisible) return true;
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox) return true;
        return false;
    }

    internal void LockDockDrag() => dockDragLocks++;
    internal void UnlockDockDrag() { if (dockDragLocks > 0) dockDragLocks--; }

    // ---------- title-bar / menu entry ----------
    void InitDockUi()
    {
        if (DockPin == null) return;
        var menu = new ContextMenu { PlacementTarget = DockPin };
        menu.Opened += (_, _) => FillDockButtonMenu(menu);
        DockPin.ContextMenu = menu;
        UpdateDockButton();
    }

    void FillDockButtonMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, Padding = new Thickness(10, 6, 16, 6) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        var enabledEdges = DockEdges.Enabled(library);
        if (dockPhase == DockPhase.None)
        {
            foreach (var edge in enabledEdges)
            {
                var e = edge;
                Item("收纳到" + DockEdges.Label(e), () => DockToEdge(e));
            }
        }
        else
        {
            var collapsed = dockPhase == DockPhase.Collapsed;
            Item(collapsed ? "展开窗口" : "收起为边条", () => { if (collapsed) ExpandDock(true); else CollapseDock(); });
            Item("取消收纳", Undock);
            menu.Items.Add(new Separator());
            foreach (var edge in enabledEdges)
            {
                if (edge == dockEdge) continue;
                var e = edge;
                Item("改停靠到" + DockEdges.Label(e), () => DockToEdge(e));
            }
        }
        menu.Items.Add(new Separator());
        Item("窗口收纳设置…", ShowDockSettings);
    }

    void DockButtonClick(object sender, RoutedEventArgs e)
    {
        if (IsDockAnimating) FinishDockAnimation();
        if (dockPhase == DockPhase.None)
        {
            var enabled = DockEdges.Enabled(library);
            if (enabled.Count == 1) { DockToEdge(enabled[0]); return; }
            var menu = new ContextMenu { PlacementTarget = DockPin, Placement = PlacementMode.Bottom };
            FillDockButtonMenu(menu);
            menu.IsOpen = true;
            return;
        }
        if (dockPhase == DockPhase.Collapsed) { ExpandDock(true); return; }
        if (dockPhase == DockPhase.Expanded) CollapseDock();
    }

    void DockBarClick(object sender, MouseButtonEventArgs e)
    {
        if (dockPhase != DockPhase.Collapsed) return;
        if (!IsActive) Activate();
        ExpandDock(false);
        e.Handled = true;
    }

    internal void UpdateDockButton()
    {
        if (DockPin == null) return;
        DockPin.Foreground = dockPhase == DockPhase.None ? Paint.Color("#D5DCE6") : Paint.Mint;
        DockPin.ToolTip = dockPhase switch
        {
            DockPhase.Collapsed => "展开窗口（右键：取消收纳 / 设置）",
            DockPhase.Expanded => "收起为边条（右键：取消收纳 / 设置）",
            _ => $"收纳到屏幕{DockEdges.Label(DockEdges.Primary(library))}（鼠标离开自动收起，悬停边条展开）"
        };
    }

    // ---------- public transitions ----------
    internal void DockToEdge(DockEdge edge)
    {
        if (!IsLoaded || DockHandle == 0) return;
        if (!DockEdges.Enabled(library).Contains(edge))
        {
            Status.Text = $"未启用「{DockEdges.Label(edge)}」收纳方向，请在「窗口收纳设置…」中开启。";
            return;
        }
        if (IsDockAnimating) FinishDockAnimation();
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        var work = DockWorkArea();
        var cur = new Rect(Left, Top, Width, Height);
        if (dockPhase == DockPhase.None)
        {
            SaveDockDims();
            dockEdge = edge;
            dockExpanded = DockGeometry.Flush(cur, edge, work);
            dockPhase = DockPhase.Expanded;
            library.DockArmed = true;
            library.DockCollapsed = false;
            library.DockEdge = DockEdges.Key(edge);
            SaveLibrary();
            SyncTopmost();
            UpdateDockButton();
            StartCollapse(cur);
            return;
        }
        if (dockEdge == edge)
        {
            if (dockPhase == DockPhase.Collapsed) ExpandDock(false);
            return;
        }
        if (dockPhase == DockPhase.Collapsed) RestoreExpandedInstant();
        cur = new Rect(Left, Top, Width, Height);
        dockEdge = edge;
        dockExpanded = DockGeometry.Flush(cur, edge, work);
        library.DockEdge = DockEdges.Key(edge);
        library.DockCollapsed = false;
        SaveLibrary();
        SyncTopmost();
        UpdateDockButton();
        StartCollapse(cur);
    }

    internal void CollapseDock()
    {
        if (dockPhase != DockPhase.Expanded) return;
        var work = DockWorkArea();
        var cur = new Rect(Left, Top, Width, Height);
        if (DockGeometry.EdgeDistance(cur, dockEdge, work) > 1)
        {
            var flush = DockGeometry.Flush(cur, dockEdge, work);
            dockExpanded = flush;
            ApplyWindowRect(flush);
            cur = flush;
        }
        dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
        dockPhase = DockPhase.Collapsing;
        BuildDockBar(dockEdge);
        SaveDockDims();
        StartDockAnimation(cur, dockBarRect, cur.TopLeft, cur.Size, expanding: false);
    }

    internal void ExpandDock(bool activate)
    {
        if (dockPhase != DockPhase.Collapsed) return;
        var work = DockWorkArea();
        var cur = new Rect(Left, Top, Width, Height);
        dockExpanded = DockGeometry.Flush(dockExpanded, dockEdge, work);
        dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
        dockPhase = DockPhase.Expanding;
        // Set the phase before Activate so the Activated hook does not re-enter.
        if (activate && !IsActive) Activate();
        BuildDockBar(dockEdge);
        SaveDockDims();
        StartDockAnimation(cur, dockExpanded, dockExpanded.TopLeft, dockExpanded.Size, expanding: true);
    }

    internal void Undock()
    {
        if (dockPhase == DockPhase.None) return;
        if (IsDockAnimating) FinishDockAnimation();
        if (dockPhase == DockPhase.Collapsed) RestoreExpandedInstant();
        else
        {
            ResetShellVisual();
            ShellHost.Visibility = Visibility.Visible;
            ResetDockBarGeometry();
            DockBar.Visibility = Visibility.Collapsed;
            ApplyDockChrome(false);
            if (dockHasSavedDims) { MinWidth = dockSavedMinW; MinHeight = dockSavedMinH; }
        }
        dockPhase = DockPhase.None;
        dockExpanded = new Rect(Left, Top, Width, Height);
        dockCollapseSince = -1;
        dockHoverSince = -1;
        dockHoverArmed = true;
        dockSawCursorInside = true;
        library.DockArmed = false;
        library.DockCollapsed = false;
        SaveLibrary();
        UpdateDockButton();
        SyncTopmost();
        Status.Text = "已取消窗口收纳";
    }

    internal void ToggleDockFromHotkey()
    {
        if (!IsLoaded || dockSettingsOpen) return;
        if (IsDockAnimating) FinishDockAnimation();
        if (dockPhase == DockPhase.None) { DockToEdge(DockEdges.Primary(library)); return; }
        if (dockPhase == DockPhase.Expanded) CollapseDock();
        else if (dockPhase == DockPhase.Collapsed) ExpandDock(false);
    }

    void SaveDockDims()
    {
        if (dockHasSavedDims) return;
        dockSavedMinW = MinWidth;
        dockSavedMinH = MinHeight;
        dockHasSavedDims = true;
    }

    // ---------- startup restore ----------
    internal void RestoreDockOnStartup()
    {
        UpdateDockButton();
        ApplyDockHotkey();
        if (!library.DockArmed || !IsLoaded) return;
        var h = DockHandle;
        if (h == 0) return;
        var enabled = DockEdges.Enabled(library);
        var edge = DockEdges.Parse(library.DockEdge);
        if (!enabled.Contains(edge)) edge = enabled[0];
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        var work = DockWorkArea();
        dockEdge = edge;
        dockExpanded = DockGeometry.Flush(new Rect(Left, Top, Width, Height), edge, work);
        dockBarRect = DockGeometry.BarRect(dockExpanded, edge, library.DockBarWidth);
        SaveDockDims();
        dockPhase = DockPhase.Expanded;
        ApplyWindowRect(dockExpanded);
        ResetShellVisual();
        ShellHost.Visibility = Visibility.Visible;
        ResetDockBarGeometry();
        DockBar.Visibility = Visibility.Collapsed;
        ApplyDockChrome(false);
        dockCollapseSince = -1;
        dockHoverSince = -1;
        dockHoverArmed = true;
        dockSawCursorInside = false;
        dockGraceUntil = DockNow() + DockStartupGraceMs;
        library.DockCollapsed = false;
        library.DockEdge = DockEdges.Key(edge);
        SaveLibrary();
        UpdateDockButton();
        Status.Text = "窗口收纳已恢复：先保持展开，鼠标离开后自动收起";
    }

    // ---------- polling ----------
    internal void PollDock()
    {
        if (!ready || !IsLoaded) return;
        PollDockHotkeyMouse();
        if (IsDockAnimating) return;
        if (dockPhase == DockPhase.None) return;
        var h = DockHandle;
        if (h == 0) return;
        if (WindowState != WindowState.Normal)
        {
            if (WindowState == WindowState.Maximized) Undock();
            return;
        }
        var work = DockWorkArea();
        var now = DockNow();
        if (dockPhase == DockPhase.Expanded)
        {
            var cur = new Rect(Left, Top, Width, Height);
            if (!DockGeometry.Nearly(cur, dockExpanded, 2))
            {
                if (DockGeometry.EdgeDistance(cur, dockEdge, work) > library.DockUndockDistance)
                {
                    Undock();
                    return;
                }
                // Dragging away within the threshold snaps back after release;
                // resizing along the edge adopts the new size.
                if (!DockButtonsDown())
                {
                    var flush = DockGeometry.Flush(cur, dockEdge, work);
                    if (!DockGeometry.Nearly(flush, cur, 0.5)) ApplyWindowRect(flush);
                    dockExpanded = flush;
                    dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
                }
            }
            if (!library.DockAutoCollapse) { dockCollapseSince = -1; return; }
            bool covered = DockCovered();
            bool inside = !covered && DockCursorInsideWindow();
            if (inside) { dockCollapseSince = -1; dockSawCursorInside = true; return; }
            if (DockBlocked()) { dockCollapseSince = -1; return; }
            if (now < dockGraceUntil && !dockSawCursorInside) { dockCollapseSince = -1; return; }
            if (dockCollapseSince < 0) { dockCollapseSince = now; return; }
            if (now - dockCollapseSince >= library.DockLeaveMs)
            {
                dockCollapseSince = -1;
                CollapseDock();
            }
            return;
        }
        if (dockPhase == DockPhase.Collapsed)
        {
            if (!library.DockHoverExpand) { dockHoverSince = -1; return; }
            if (DockCovered()) { dockHoverSince = -1; return; }
            bool hit = DockCursorHitsBar();
            if (!hit)
            {
                dockHoverSince = -1;
                dockHoverArmed = true;
                return;
            }
            if (!dockHoverArmed) { dockHoverSince = -1; return; }
            if (dockHoverSince < 0) { dockHoverSince = now; return; }
            if (now - dockHoverSince >= library.DockHoverMs)
            {
                dockHoverSince = -1;
                dockHoverArmed = false;
                ExpandDock(false);
            }
        }
    }

    // ---------- animation ----------
    void StartCollapse(Rect from)
    {
        dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
        dockPhase = DockPhase.Collapsing;
        BuildDockBar(dockEdge);
        SaveDockDims();
        StartDockAnimation(from, dockBarRect, from.TopLeft, from.Size, expanding: false);
    }

    void StartDockAnimation(Rect from, Rect to, Point contentOrigin, Size contentSize, bool expanding)
    {
        dockAnimFrom = from;
        dockAnimTo = to;
        dockAnimContentOrigin = contentOrigin;
        dockAnimContentSize = contentSize;
        dockAnimExpand = expanding;
        dockAnimMotion = DockMotions.Active;
        dockAnimMs = library.DockAnimMs;
        dockAnimStart = DockNow();
        MinWidth = 0;
        MinHeight = 0;
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome != null)
        {
            chrome.CaptionHeight = 0;
            chrome.ResizeBorderThickness = new Thickness(0);
        }
        PrepareShellForAnimation();
        DockBar.Visibility = Visibility.Visible;
        ApplyDockAnimationFrame(0);
        if (dockAnimMs <= 0)
        {
            FinishDockAnimation();
            return;
        }
        // With a probe clock the test drives StepDockAnimation() by hand.
        if (DockProbe.Clock != null) return;
        dockAnimTimer ??= CreateDockAnimTimer();
        dockAnimTimer.Start();
    }

    DispatcherTimer CreateDockAnimTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => StepDockAnimation();
        return timer;
    }

    internal void StepDockAnimation()
    {
        if (!IsDockAnimating)
        {
            dockAnimTimer?.Stop();
            return;
        }
        double t = dockAnimMs <= 0 ? 1 : (DockNow() - dockAnimStart) / (double)dockAnimMs;
        if (t >= 1)
        {
            FinishDockAnimation();
            return;
        }
        ApplyDockAnimationFrame(Math.Clamp(t, 0, 1));
    }

    internal void FinishDockAnimation()
    {
        dockAnimTimer?.Stop();
        if (!IsDockAnimating) return;
        bool expanding = dockPhase == DockPhase.Expanding;
        ApplyDockAnimationFrame(1);
        if (expanding)
        {
            dockPhase = DockPhase.Expanded;
            library.DockCollapsed = false;
            ApplyWindowRect(dockExpanded);
            ResetShellVisual();
            ShellHost.Visibility = Visibility.Visible;
            ResetDockBarGeometry();
            DockBar.Visibility = Visibility.Collapsed;
            ApplyDockChrome(false);
            if (dockHasSavedDims) { MinWidth = dockSavedMinW; MinHeight = dockSavedMinH; }
            dockCollapseSince = -1;
            dockHoverSince = -1;
            dockSawCursorInside = true;
            SaveLibrary();
            UpdateDockButton();
        }
        else
        {
            dockPhase = DockPhase.Collapsed;
            library.DockCollapsed = true;
            dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
            ApplyWindowRect(dockBarRect);
            ResetShellVisual();
            ShellHost.Visibility = Visibility.Collapsed;
            ResetDockBarGeometry();
            DockBar.Visibility = Visibility.Visible;
            ApplyDockChrome(true);
            MinWidth = 0;
            MinHeight = 0;
            dockCollapseSince = -1;
            dockHoverSince = -1;
            // Re-arm hover unless the pointer is still sitting on the new bar
            // (manual collapse); otherwise the user would have to move away
            // first even though the mouse never touched the bar.
            dockHoverArmed = !DockCursorHitsBar();
            SaveLibrary();
            UpdateDockButton();
        }
    }

    void ApplyDockAnimationFrame(double t)
    {
        var motion = dockAnimMotion;
        double e = motion.Ease(Math.Clamp(t, 0, 1));
        var rect = DockGeometry.Lerp(dockAnimFrom, dockAnimTo, e);
        ApplyWindowRect(rect);
        var (ox, oy) = DockGeometry.Outward(dockEdge);
        double scale, opacity, drift;
        if (dockAnimExpand)
        {
            scale = motion.ScaleMin + (1 - motion.ScaleMin) * e;
            opacity = motion.OpacityMin + (1 - motion.OpacityMin) * e;
            drift = motion.Drift * (1 - e);
        }
        else
        {
            scale = 1 - (1 - motion.ScaleMin) * e;
            opacity = 1 - (1 - motion.OpacityMin) * e;
            drift = motion.Drift * e;
        }
        dockAnimScale ??= new ScaleTransform(1, 1);
        dockAnimShift ??= new TranslateTransform();
        dockAnimScale.ScaleX = dockAnimScale.ScaleY = scale;
        dockAnimShift.X = dockAnimContentOrigin.X - rect.X + ox * drift;
        dockAnimShift.Y = dockAnimContentOrigin.Y - rect.Y + oy * drift;

        ShellHost.Width = dockAnimContentSize.Width;
        ShellHost.Height = dockAnimContentSize.Height;
        ShellHost.HorizontalAlignment = HorizontalAlignment.Left;
        ShellHost.VerticalAlignment = VerticalAlignment.Top;
        ShellHost.Opacity = opacity;
        ShellHost.Visibility = Visibility.Visible;

        var bar = dockAnimExpand ? dockAnimFrom : dockAnimTo;
        DockBar.Width = bar.Width;
        DockBar.Height = bar.Height;
        DockBar.HorizontalAlignment = HorizontalAlignment.Left;
        DockBar.VerticalAlignment = VerticalAlignment.Top;
        DockBar.RenderTransform = new TranslateTransform(bar.X - rect.X, bar.Y - rect.Y);
        DockBar.Opacity = dockAnimExpand ? Math.Clamp(1 - e * 2.2, 0, 1) : Math.Clamp(e * 1.8, 0, 1);
        DockBar.Visibility = Visibility.Visible;
    }

    void PrepareShellForAnimation()
    {
        dockAnimScale ??= new ScaleTransform(1, 1);
        dockAnimShift ??= new TranslateTransform();
        dockAnimScale.CenterX = dockAnimScale.CenterY = 0;
        dockAnimShift.X = dockAnimShift.Y = 0;
        var group = new TransformGroup();
        group.Children.Add(dockAnimScale);
        group.Children.Add(dockAnimShift);
        ShellHost.RenderTransformOrigin = new Point(.5, .5);
        ShellHost.RenderTransform = group;
        ShellHost.Opacity = 1;
        ShellHost.Visibility = Visibility.Visible;
        DockBar.RenderTransformOrigin = new Point(0, 0);
        DockBar.Opacity = dockAnimExpand ? 1 : 0;
    }

    void ResetShellVisual()
    {
        ShellHost.RenderTransform = Transform.Identity;
        ShellHost.RenderTransformOrigin = new Point(0, 0);
        ShellHost.Opacity = 1;
        ShellHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        ShellHost.VerticalAlignment = VerticalAlignment.Stretch;
        ShellHost.Width = double.NaN;
        ShellHost.Height = double.NaN;
        // The host normally stretches to the window; keep its explicit width
        // and height cleared so the content reflows exactly as before docking.
    }

    void ResetDockBarGeometry()
    {
        DockBar.HorizontalAlignment = HorizontalAlignment.Stretch;
        DockBar.VerticalAlignment = VerticalAlignment.Stretch;
        DockBar.Width = double.NaN;
        DockBar.Height = double.NaN;
        DockBar.RenderTransform = Transform.Identity;
        DockBar.Opacity = 1;
    }

    void RestoreExpandedInstant()
    {
        dockAnimTimer?.Stop();
        dockPhase = DockPhase.Expanded;
        ApplyWindowRect(dockExpanded);
        ResetShellVisual();
        ShellHost.Visibility = Visibility.Visible;
        ResetDockBarGeometry();
        DockBar.Visibility = Visibility.Collapsed;
        ApplyDockChrome(false);
        if (dockHasSavedDims) { MinWidth = dockSavedMinW; MinHeight = dockSavedMinH; }
    }

    void ApplyWindowRect(Rect r)
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        Left = r.X;
        Top = r.Y;
        Width = r.Width;
        Height = r.Height;
    }

    void ApplyDockChrome(bool collapsed)
    {
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome == null) return;
        chrome.CaptionHeight = collapsed ? 0 : 48 * Scale;
        chrome.ResizeBorderThickness = collapsed ? new Thickness(0) : new Thickness(6);
    }

    // ---------- edge bar content ----------
    void BuildDockBar(DockEdge edge)
    {
        bool vertical = edge is DockEdge.Left or DockEdge.Right;
        DockBar.BorderThickness = edge switch
        {
            DockEdge.Left => new Thickness(0, 0, 2, 0),
            DockEdge.Right => new Thickness(2, 0, 0, 0),
            DockEdge.Top => new Thickness(0, 0, 0, 2),
            _ => new Thickness(0, 2, 0, 0)
        };
        DockBarContent.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        DockBarContent.Children.Clear();
        var wave = new Viewbox
        {
            Width = vertical ? 18 : 17,
            Height = vertical ? 16 : 15,
            Stretch = Stretch.Uniform,
            Margin = vertical ? new Thickness(0, 0, 0, 7) : new Thickness(0, 0, 8, 0),
            IsHitTestVisible = false
        };
        var canvas = new Canvas { Width = 32, Height = 27 };
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,11 L1,16 M7,6 L7,21 M13,1 L13,26 M19,9 L19,18 M25,4 L25,23 M31,11 L31,16"),
            Stroke = Paint.Mint,
            StrokeThickness = 3.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        wave.Child = canvas;
        var text = new TextBlock
        {
            Text = vertical ? "音\n效\n工\n厂" : "音效工厂",
            Foreground = Paint.Color("#C6D2DF"),
            FontSize = vertical ? 11 : 12,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            LineHeight = vertical ? 14 : double.NaN,
            TextTrimming = TextTrimming.None,
            IsHitTestVisible = false
        };
        DockBarContent.Children.Add(wave);
        DockBarContent.Children.Add(text);
    }

    // ---------- hotkey ----------
    void InitDockHotkeys()
    {
        if (dockHooked) return;
        var h = DockHandle;
        if (h == 0) return;
        dockSource = HwndSource.FromHwnd(h);
        if (dockSource == null) return;
        dockSource.AddHook(DockHotkeyWndProc);
        dockHooked = true;
        ApplyDockHotkey();
    }

    nint DockHotkeyWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == DockHotkeyId)
        {
            handled = true;
            ToggleDockFromHotkey();
        }
        return 0;
    }

    internal bool ApplyDockHotkey()
    {
        if (dockHotkeyKeyRegistered)
        {
            WindowLayer.UnregisterGlobalHotkey(DockHandle, DockHotkeyId);
            dockHotkeyKeyRegistered = false;
        }
        dockHasHotkey = false;
        dockHotkeyMouseWasDown = false;
        dockHotkeyError = null;
        if (!DockHotkeys.TryParse(library.DockHotkey, out var hk)) return true;
        dockHotkey = hk;
        dockHasHotkey = true;
        if (hk.IsMouse)
        {
            dockHotkeyMouseWasDown = DockMouseHotkeyDown(hk);
            return true;
        }
        if (!DockHotkeys.TryVirtualKey(hk.Key, out int vk))
        {
            dockHasHotkey = false;
            dockHotkeyError = "不支持的热键按键";
            return false;
        }
        bool ok = WindowLayer.RegisterGlobalHotkey(DockHandle, DockHotkeyId, DockHotkeys.Modifiers(hk), vk);
        dockHotkeyKeyRegistered = ok;
        if (!ok)
        {
            dockHasHotkey = false;
            dockHotkeyError = "热键注册失败（可能已被其他程序占用）";
        }
        return ok;
    }

    void PollDockHotkeyMouse()
    {
        if (!dockHasHotkey || !dockHotkey.IsMouse) return;
        bool down = DockMouseHotkeyDown(dockHotkey);
        bool pressed = down && !dockHotkeyMouseWasDown;
        dockHotkeyMouseWasDown = down;
        if (pressed) ToggleDockFromHotkey();
    }

    static bool DockMouseHotkeyDown(DockHotkey hk)
    {
        int button = DockHotkeys.MouseVirtualKey(hk.Key);
        if (button == 0 || !WindowLayer.KeyDown(button)) return false;
        if (hk.Ctrl != WindowLayer.KeyDown(0x11)) return false;
        if (hk.Alt != WindowLayer.KeyDown(0x12)) return false;
        if (hk.Shift != WindowLayer.KeyDown(0x10)) return false;
        if (hk.Win != (WindowLayer.KeyDown(0x5B) || WindowLayer.KeyDown(0x5C))) return false;
        return true;
    }

    void DisposeDock()
    {
        dockAnimTimer?.Stop();
        if (dockHooked && dockSource != null)
        {
            dockSource.RemoveHook(DockHotkeyWndProc);
            dockHooked = false;
        }
        if (dockHotkeyKeyRegistered)
        {
            WindowLayer.UnregisterGlobalHotkey(DockHandle, DockHotkeyId);
            dockHotkeyKeyRegistered = false;
        }
    }
}
