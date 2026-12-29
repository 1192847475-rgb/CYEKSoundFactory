using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    bool? stacked;
    bool showFolders;
    static GridLength Star(double n) => new(n, GridUnitType.Star);

    void LayoutWorkspace()
    {
        double width = ActualWidth / Scale;
        VersionText.Visibility = width < 800 ? Visibility.Collapsed : Visibility.Visible;
        Meters.Width = Math.Clamp(width * .25, 240, 420);
        bool narrow = width < 1190;
        bool switchMode = narrow != stacked;
        stacked = narrow;
        SearchBar.Width = Math.Clamp(width - 552, 120, 490);
        Hint.Text = width < 730 ? "Ctrl + F" : width < 1000 ? "搜索  Ctrl+F" : "搜索文件名、路径、标签或备注，如 标签:金属   Ctrl + F";
        Shortcuts.Text = narrow ? "R 反转  ·  Space 停止 / 播放  ·  K 暂停  ·  F1 帮助" :
            "R  反转     ·     P / N  自动分段     ·     Space  播放 / 停止     ·     K  暂停     ·     Esc  停止     ·     F1  帮助";
        Files.RowHeight = narrow ? 39 : 42;
        if (switchMode)
        {
            showFolders = Profile.ShowFolders ?? !narrow;
            SetSidebar();
            var cols = Decks.ColumnDefinitions;
            var rows = Decks.RowDefinitions;
            cols[0].MinWidth = narrow ? 0 : 425;
            cols[2].MinWidth = narrow ? 0 : 735;
            cols[0].Width = Star(1);
            cols[1].Width = new(narrow ? 0 : 7);
            cols[2].Width = narrow ? new(0) : Star(2);
            rows[0].Height = narrow ? Star(2) : Star(1);
            rows[0].MinHeight = narrow ? 185 : 0;
            rows[1].Height = new(narrow ? 7 : 0);
            rows[2].Height = narrow ? Star(3) : new(0);
            rows[2].MinHeight = narrow ? 282 : 0;
            Grid.SetRow(RightPane, narrow ? 2 : 0);
            Grid.SetColumn(RightPane, narrow ? 0 : 2);
            Grid.SetRow(PaneSplit, narrow ? 1 : 0);
            Grid.SetColumn(PaneSplit, narrow ? 0 : 1);
            PaneSplit.Width = narrow ? double.NaN : 7;
            PaneSplit.Height = narrow ? 7 : double.NaN;
            PaneSplit.VerticalAlignment = VerticalAlignment.Stretch;
            PaneSplit.ResizeDirection = narrow ? GridResizeDirection.Rows : GridResizeDirection.Columns;
            Shell.RowDefinitions[1].MinHeight = 195;
            Shell.RowDefinitions[1].Height = Star(narrow ? 47 : 7);
            Shell.RowDefinitions[3].Height = Star(narrow ? 53 : 3);
            Shell.RowDefinitions[3].MinHeight = narrow ? 484 : 315;
            KnobStrip.Height = narrow ? 94 : 104;
            RestoreSplits();
        }
        SizeEditors();
    }

    void LayoutColumns()
    {
        double w = Files.ActualWidth;
        if (w <= 0) return;
        var cols = Files.Columns;
        void Show(int i, double width) => cols[i].Visibility = w >= width ? Visibility.Visible : Visibility.Collapsed;
        // 0 name, 1 waveform, 2 channels, 3 tags/note, 4 duration, 5 format, 6 rate, 7 bits, 8 rating.
        // Name fills the remaining width; fixed columns are chosen so it never drops below 145 px.
        Show(1, 600);
        Show(6, 850);
        Show(3, 860);
        Show(5, 930);
        Show(7, 1020);
        // Reserve the vertical scrollbar, then distribute the other pixels explicitly.
        double available = w - 19 - cols.Skip(2).Where(c => c.Visibility == Visibility.Visible).Sum(c => c.Width.Value);
        double spark = cols[1].Visibility == Visibility.Visible ? Math.Max(100, Math.Floor(available * .24)) : 0;
        cols[0].Width = new DataGridLength(Math.Max(145, available - spark));
        if (spark > 0) cols[1].Width = new DataGridLength(spark);
    }

    void ToggleFolders(object sender, RoutedEventArgs e)
    {
        showFolders = !showFolders;
        Profile.ShowFolders = showFolders;
        SetSidebar(); SaveLibrary();
    }

    void SetSidebar()
    {
        bool narrow = stacked == true;
        BrowseToggle.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        BrowseToggle.Content = showFolders ? "‹  收起目录" : "☰  素材库";
        FolderTarget.Visibility = SideSplit.Visibility = showFolders ? Visibility.Visible : Visibility.Collapsed;
        var column = Browser.ColumnDefinitions[0];
        column.MinWidth = showFolders ? 175 : 0;
        column.MaxWidth = narrow ? 260 : 440;
        column.Width = new(showFolders ? (Profile.FolderWidth > 0 ? Profile.FolderWidth : narrow ? 218 : 272) : 0);
        Browser.ColumnDefinitions[1].Width = new(showFolders ? 5 : 0);
    }

    // Picks the largest UI scale (up to 100%) that keeps at least 900 logical
    // pixels across, so a docked third / quarter window still fits its panels.
    public static int PresetPercent(double width)
    {
        foreach (int n in new[] { 100, 90, 80, 70 })
            if (width >= 900 * n / 100d) return n;
        return 70;
    }
    static bool ShiftHeld =>
        Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift) ||
        Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    // Reads Shift at mouse-down so a released modifier cannot lose the right dock.
    bool halfShift;
    void HalfMouseDown(object sender, MouseButtonEventArgs e) => halfShift = ShiftHeld;
    void HalfWindow(object sender, RoutedEventArgs e)
    {
        bool right = halfShift || ShiftHeld;
        halfShift = false;
        PlaceWindow(1 / 2d, right);
    }
    void SetWindowFraction(double fraction) => PlaceWindow(fraction, ShiftHeld);
    void PlaceWindow(double fraction, bool right)
    {
        if (IsDockArmed) Undock();
        var area = SystemParameters.WorkArea;
        WindowState = WindowState.Normal;
        double width = Math.Floor(area.Width * fraction);
        ApplyScale(PresetPercent(width));
        SaveLibrary();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = width;
        Height = area.Height;
        Top = area.Top;
        Left = right ? area.Left + area.Width - Width : area.Left;
    }
    void FullWindow(object sender, RoutedEventArgs e)
    {
        if (IsDockArmed) Undock();
        ApplyScale(PresetPercent(SystemParameters.WorkArea.Width));
        SaveLibrary();
        WindowState = WindowState.Maximized;
    }
    void ThirdWindow(object sender, RoutedEventArgs e) => PlaceWindow(1 / 3d, ShiftHeld);
    void QuarterWindow(object sender, RoutedEventArgs e) => PlaceWindow(1 / 4d, ShiftHeld);

    // Playback isolation: focusing another application pauses whichever deck
    // was playing, keeping its position so K / play resumes where it stopped.
    bool appWasActive;
    void WindowActivatedHook(object? sender, EventArgs e)
    {
        appWasActive = true;
        // Coming back via taskbar or Alt+Tab while parked expands the panel.
        if (dockPhase == DockPhase.Collapsed) ExpandDock(false);
    }
    void WindowDeactivatedHook(object? sender, EventArgs e)
    {
        EndComposition();
        // Keep appWasActive until the foreground really belongs to another
        // process; Deactivated can fire before the new window is reported.
        Dispatcher.BeginInvoke(() =>
        {
            nint foreground = WindowLayer.ForegroundWindow();
            var handle = new WindowInteropHelper(this).Handle;
            if (!WindowLayer.IsForeignWindow(foreground, handle, Environment.ProcessId)) return;
            appWasActive = false;
            PauseForExternalApp(foreground);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }
    void PollFocusIsolation()
    {
        nint foreground = WindowLayer.ForegroundWindow();
        var handle = new WindowInteropHelper(this).Handle;
        if (foreground == handle) { appWasActive = true; return; }
        if (appWasActive && WindowLayer.IsForeignWindow(foreground, handle, Environment.ProcessId))
        {
            appWasActive = false;
            PauseForExternalApp(foreground);
        }
    }
    bool PauseForExternalApp(nint foreground)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!WindowLayer.IsForeignWindow(foreground, handle, Environment.ProcessId)) return false;
        bool paused = monitor.PauseIfPlaying(false) | monitor.PauseIfPlaying(true);
        if (paused)
        {
            UpdateTransport();
            Status.Text = "已切换到其他应用，播放已暂停";
        }
        return paused;
    }

    long blockedBehind;
    bool yieldTopmost;
    long yieldSince;
    void FlipTopmost()
    {
        library.AlwaysOnTop = !library.AlwaysOnTop;
        SaveLibrary();
        SyncTopmost();
    }
    bool DockPinnedTopmost => library.AlwaysOnTop || dockPhase != DockPhase.None;

    // File Explorer is a normal window; drop topmost until it has appeared and
    // stays foreground so the located folder is actually visible above us.
    void YieldTopmostForExplorer()
    {
        if (!DockPinnedTopmost) return;
        yieldTopmost = true;
        yieldSince = Environment.TickCount64;
        Topmost = false;
    }
    void CancelTopmostYield()
    {
        yieldTopmost = false;
        SyncTopmost();
    }
    // Keeps the editor above DAWs and other normal windows, but yields when
    // another app goes full screen in front (games, videos, presentations).
    // Docking temporarily forces topmost even when the user turned it off.
    void SyncTopmost()
    {
        if (!IsLoaded) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        bool always = DockPinnedTopmost;
        if (yieldTopmost)
        {
            bool done = !always ||
                (Environment.TickCount64 - yieldSince > 1200 && !WindowLayer.IsExplorerWindow(WindowLayer.ForegroundWindow()));
            if (!done)
            {
                if (Topmost) Topmost = false;
                blockedBehind = 0;
                return;
            }
            yieldTopmost = false;
        }
        nint foreground = 0;
        bool external = always && WindowLayer.ForegroundFullscreen(handle, Environment.ProcessId, out foreground);
        if (always && !external)
        {
            blockedBehind = 0;
            if (!Topmost) Topmost = true;
        }
        else
        {
            if (Topmost) Topmost = false;
            if (external)
            {
                if (blockedBehind != foreground.ToInt64()) WindowLayer.PlaceBehind(handle, foreground);
                blockedBehind = foreground.ToInt64();
            }
            else blockedBehind = 0;
        }
    }
}
