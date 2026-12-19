using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    bool? stacked;
    bool showFolders;
    static GridLength Star(double n) => new(n, GridUnitType.Star);

    void LayoutWorkspace()
    {
        double width = ActualWidth / Scale;
        Meters.Width = Math.Clamp(width * .25, 240, 420);
        bool narrow = width < 1190;
        bool switchMode = narrow != stacked;
        stacked = narrow;
        SearchBar.Width = Math.Clamp(width - 523, 185, 490);
        Hint.Text = width < 975 ? "搜索音效   Ctrl + F" : "搜索文件名或路径，空格分词       Ctrl + F";
        Shortcuts.Text = narrow ? "R  反转    ·    Space  播放    ·    F1  帮助" :
            "R  反转     ·     P / N  自动分段     ·     Space  播放 / 暂停     ·     Esc  停止     ·     F1  帮助";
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
        Show(1, 610);
        Show(3, 1030);
        Show(4, 760);
        Show(5, 1100);
        Show(6, 930);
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

    void HalfWindow(object sender, RoutedEventArgs e)
    {
        var area = SystemParameters.WorkArea;
        WindowState = WindowState.Normal;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = area.Width / 2;
        Height = area.Height;
        Top = area.Top;
        Left = area.Left + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? area.Width / 2 : 0);
    }
}
