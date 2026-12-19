using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CYEKSoundFactory;

public partial class MainWindow : Window
{
    readonly Library library = Library.Load<Library>("library.json");
    readonly Monitor monitor = new(offline: AppContext.GetData("TestHome") != null);
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(25) };
    List<Entry> entries = [];
    int minimum, exact;
    void InitStarIndex()
    {
        for (int i = 1; i <= 5; i++)
        {
            int stars = i;
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = $"{i}★", Foreground = Paint.Amber, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = "0", Margin = new Thickness(0, 2, 0, 0), FontFamily = new FontFamily("Consolas"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button { Content = content, Padding = new Thickness(0), Height = 47, Margin = new Thickness(1, 0, 1, 0) };
            button.Click += (_, _) =>
            {
                exact = exact == stars ? 0 : stars;
                minimum = 0;
                if (Folders.SelectedItem is TreeViewItem folder) folder.IsSelected = false;
                library.LastFolder = null;
                RefreshIndex();
                Filter();
            };
            StarIndex.Children.Add(button);
        }
    }
    void RefreshIndex()
    {
        var counts = new int[6];
        foreach (var item in entries) if (item.Rating is >= 1 and <= 5) counts[item.Rating]++;
        for (int i = 1; i <= 5; i++)
        {
            var button = (Button)StarIndex.Children[i - 1];
            var label = (TextBlock)((StackPanel)button.Content).Children[1];
            label.Text = counts[i] >= 1000 ? $"{counts[i] / 1000d:0.#}k" : counts[i].ToString();
            button.ToolTip = $"全部素材中恰好 {i} 星的音效 · {counts[i]:N0} 个";
            button.Background = Paint.Color(exact == i ? "#523C28" : "#282D37");
            button.BorderBrush = exact == i ? Paint.Amber : Brushes.Transparent;
        }
        RatingFilter.Content = exact > 0 ? $"★  仅 {exact} 星  ▾" : minimum == 0 ? "☆  全部星级  ▾" : $"★  {minimum} 星及以上  ▾";
    }
    bool ready, rebuilding;
    CancellationTokenSource scan = new();
    int loadSequence;
    Point? listOrigin;
    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => LayoutWorkspace();
        Files.SizeChanged += (_, _) => LayoutColumns();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 30);
        StateChanged += (_, _) => Shell.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        LeftPane.SizeChanged += (_, _) =>
        {
            Metadata.Visibility = LeftPane.ActualWidth >= 575 ? Visibility.Visible : Visibility.Collapsed;
            PreviewDials.Width = Math.Clamp(LeftPane.ActualWidth * .27, 151, 192);
        };
        Shell.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent, new System.Windows.Controls.Primitives.DragCompletedEventHandler(RememberSplit));
        InitStarIndex();
        InitRack();
        ApplyScale(library.UiPercent);
        Volume.Value = library.MonitorDb;
        RackVolume.Value = library.RackDb;
        Auto.IsChecked = library.Auto;
        ready = true;
        VolumeChanged(this, null!);
        tick.Tick += (_, _) => UpdateTransport();
        tick.Start();
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).Where(Directory.Exists).ToList();
            foreach (var path in args) AddRoot(path);
            if (Environment.GetCommandLineArgs().Contains("--resume")) PrepareResume();
            if (AppContext.GetData("TestHome") == null && !library.HideNotes) ShowNotes();
            await Rescan();
            await RestoreSession();
            if (AppContext.GetData("TestHome") == null && library.AutoUpdate && IsVisible) await UpdateCheck(false);
        };
        Closing += (_, _) =>
        {
            tick.Stop(); scan.Cancel(); previewJob.Cancel(); rackJob.Cancel(); loadSequence++;
            monitor.Dispose(); SaveLibrary();
        };
    }
    void SaveLibrary()
    {
        try { library.Save(); } catch (Exception e) { Status.Text = "保存设置失败  " + e.Message; }
    }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Exit(object sender, RoutedEventArgs e) => Close();
    void OpenRenders(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(Library.Renders); Process.Start(new ProcessStartInfo(Library.Renders) { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "添加或拖入文件夹，递归索引。右键根文件夹可移出素材库。\nCtrl+F 搜索路径，0–5 评分，F5 刷新，↑ ↓ 换样本。\n\n" +
        "两区分别控制监听、循环和位置。播放时另一边自动暂停。\n空格播放或暂停，Esc 停止两边。点击波形定位，滚轮缩放。\nP / N 选择上一段或下一段有声片段。\n拖动框选，拖边界微调，Shift 重新框选，右键恢复全段。\n从预览区右上角拖出 WAV 到 DAW 或加工区，也可按 Enter 载入。\n\n" +
        "R 切换加工区反转，再按一次恢复。\n上下拖动数值和旋钮，Shift 慢调，双击复位。\n调整音高和速率会写入样本，监听音量只影响试听。\n裁剪会将当前选区的效果固化为新输入，原文件不变。\n\n" +
        "按住拖出按钮投放 WAV，单击可另存。拖出文件会保留在\n" + Library.Renders + "\nDAW 工程可能引用这些文件，请勿直接清空。",
        "CYEKSoundFactory   /   操作指南");
    void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        library.MonitorDb = Math.Round(Volume.Value);
        library.RackDb = Math.Round(RackVolume.Value);
        void SetLevel(bool rack, double db, TextBlock label)
        {
            monitor[rack].Volume = db <= -60 ? 0 : (float)Math.Pow(10, db / 20);
            label.Text = db <= -60 ? "静音" : $"{db:0} dB";
        }
        SetLevel(false, library.MonitorDb, Db);
        SetLevel(true, library.RackDb, RackDbLabel);
    }
    void AutoChanged(object sender, RoutedEventArgs e) { library.Auto = Auto.IsChecked == true; SaveLibrary(); }
    void AddRoot(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!library.Roots.Contains(full, StringComparer.OrdinalIgnoreCase)) library.Roots.Add(full);
        library.LastFolder = full;
    }
    async void AddFolder(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "添加素材库文件夹", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        await ImportFolders(d.FolderNames);
    }
    async void Refresh(object sender, RoutedEventArgs e) => await Rescan();
    async Task Rescan()
    {
        scan.Cancel(); scan = new();
        var token = scan.Token;
        var task = BeginBusy("正在查找音效文件", "正在读取文件夹…", true);
        SaveLibrary();
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (token.IsCancellationRequested || task != busyId) return;
                BusyTitle.Text = p.Total > 0 ? "正在加载素材库" : "正在查找音效文件";
                SetProgress(p.Total > 0 ? 100d * p.Count / p.Total : null,
                    (p.Total > 0 ? $"{p.Count:N0} / {p.Total:N0}" : $"已找到 {p.Count:N0} 个文件") + "    " + p.Name);
            });
            var roots = library.Roots.ToArray();
            var data = await Task.Run(() => Library.Scan(roots, progress, token), token);
            if (token.IsCancellationRequested) return;
            entries = data.Items;
            foreach (var item in entries) item.Rating = library.Ratings.GetValueOrDefault(item.Path);
            BuildTree();
            RefreshIndex();
            Filter();
            Status.Text = $"素材库   {entries.Count:N0} 个音效" + (data.Failed > 0 ? $"    ·    跳过 {data.Failed} 个不可读项目" : "");
        }
        catch (OperationCanceledException) { Status.Text = "已取消扫描"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { EndBusy(task); }
    }
    void BuildTree()
    {
        rebuilding = true;
        Folders.Items.Clear();
        TotalFiles.Text = entries.Count.ToString("N0");
        TreeViewItem? chosen = null;
        foreach (var root in library.Roots)
        {
            var nodes = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
            TreeViewItem Add(string path)
            {
                if (nodes.TryGetValue(path, out var old)) return old;
                var name = Path.GetFileName(path);
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock { Text = "\uE838", FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = Paint.Dim, Margin = new Thickness(0, 0, 7, 0) });
                label.Children.Add(new TextBlock { Text = name == "" ? path : name, MaxWidth = 330 });
                var node = new TreeViewItem { Tag = path, Header = label, ToolTip = path, IsExpanded = path == root };
                nodes.Add(path, node);
                if (path == root)
                {
                    Folders.Items.Add(node);
                    var remove = new MenuItem { Header = "移出素材库（保留文件）" };
                    remove.Click += async (_, _) => { library.Roots.Remove(path); library.LastFolder = null; await Rescan(); };
                    node.ContextMenu = new ContextMenu { Items = { remove } };
                }
                else
                {
                    Add(Path.GetDirectoryName(path)!).Items.Add(node);
                }
                if (path == library.LastFolder) chosen = node;
                return node;
            }
            Add(root);
            var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            foreach (var folder in entries.Select(x => x.Folder).Distinct().OrderBy(x => x))
                if (folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Add(folder);
        }
        if (chosen == null) library.LastFolder = null;
        else
        {
            for (var p = chosen.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
            chosen.IsSelected = true;
        }
        rebuilding = false;
    }
    void FolderChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (rebuilding || e.NewValue is not TreeViewItem node) return;
        if (exact != 0) { exact = 0; RefreshIndex(); }
        library.LastFolder = (string)node.Tag; Filter();
    }
    void ShowAll(object sender, RoutedEventArgs e)
    {
        if (Folders.SelectedItem is TreeViewItem node) node.IsSelected = false;
        library.LastFolder = null; SetMinimum(0);
    }
    void EmptyClick(object sender, RoutedEventArgs e)
    {
        if (entries.Count == 0) AddFolder(sender, e);
        else { Search.Clear(); SetMinimum(0); ShowAll(sender, e); }
    }
    void ClearSearch(object sender, RoutedEventArgs e) { Search.Clear(); Files.Focus(); }
    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        Hint.Visibility = Search.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        Filter();
    }
    void Filter()
    {
        var folder = library.LastFolder;
        var prefix = folder == null ? "" : Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        var tokens = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var items = entries.Where(x => (exact > 0 ? x.Rating == exact : x.Rating >= minimum) && x.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && tokens.All(t => x.Path.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
        var last = resume?.Source ?? (Files.SelectedItem as Entry)?.Path;
        Files.ItemsSource = items;
        Location.Text = $"{(folder == null ? "全部音效" : Path.GetFileName(folder))}    /    {items.Count:N0}";
        Location.ToolTip = folder;
        NoFiles.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = entries.Count == 0 ? "拖入音效文件夹，开始建立素材库" : "没有匹配的音效";
        EmptyAction.Content = entries.Count == 0 ? "添加文件夹" : "清除筛选";
        if (items.Count > 0)
        {
            Files.SelectedItem = items.FirstOrDefault(x => x.Path == last) ?? items[0];
            Files.ScrollIntoView(Files.SelectedItem);
        }
        else ClearPreview();
    }
    void SetMinimum(int n)
    {
        minimum = n; exact = 0; RefreshIndex();
        Filter();
    }
    void FilterStars(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RatingFilter };
        for (int i = 0; i <= 5; i++)
        {
            int n = i;
            var opt = new MenuItem { Header = i == 0 ? "全部星级" : $"{i} 星及以上", IsChecked = exact == 0 && i == minimum };
            opt.Click += (_, _) => SetMinimum(n);
            menu.Items.Add(opt);
        }
        menu.IsOpen = true;
    }
    void Rate(Entry item, int n)
    {
        item.Rating = n;
        if (n == 0) library.Ratings.Remove(item.Path); else library.Ratings[item.Path] = n;
        SaveLibrary();
        RefreshIndex();
        if (n < minimum || exact > 0) Filter(); else Files.Items.Refresh();
    }
    void ClearPreview()
    {
        loadSequence++;
        monitor.Stop(false);
        previewJob.Cancel(); source = audition = indexed = null;
        Preview.Set(null); DragClip.IsEnabled = false;
        ClipName.Text = Metadata.Text = Range.Text = "";
        ClipName.ToolTip = null;
    }
    async void Selected(object sender, SelectionChangedEventArgs e)
    {
        ClearPreview();
        int seq = loadSequence;
        if (Files.SelectedItem is not Entry entry) return;
        bool playOnSelect = library.Auto && !Busy.IsVisible && !Search.IsKeyboardFocusWithin && !monitor.IsPlaying(true);
        ClipName.Text = entry.Name; ClipName.ToolTip = $"{entry.Path}\n{entry.SampleRate}  ·  {entry.Depth}  ·  {entry.Layout}";
        rackActive = false;
        try
        {
            await Task.Delay(30);
            if (seq != loadSequence) return;
            var clip = await ReadAudio(entry.Path, () => seq == loadSequence);
            if (seq != loadSequence) return;
            source = clip;
            Preview.Set(clip);
            var saved = resume;
            if (saved?.Source == entry.Path) Preview.SelectRegion(saved.A, saved.B);
            if (saved != null) { rackActive = saved.RackActive; resume = null; }
            Metadata.Text = $"{entry.SampleRate}  ·  {entry.Depth}  ·  {entry.Layout}";
            Status.Text = entry.Path;
            await RenderPreview(saved == null && playOnSelect && library.Auto && !monitor.IsPlaying(true));
        }
        catch (Exception ex) { if (seq == loadSequence) Status.Text = ex.Message; }
    }
    static T? ParentOf<T>(object source) where T : DependencyObject
    {
        for (var p = source as DependencyObject; p != null; p = VisualTreeHelper.GetParent(p)) if (p is T match) return match;
        return null;
    }
    void ListDown(object sender, MouseButtonEventArgs e)
    {
        var row = ParentOf<DataGridRow>(e.OriginalSource);
        listOrigin = row != null && ParentOf<Stars>(e.OriginalSource) == null ? e.GetPosition(Files) : null;
        if (listOrigin != null && row!.IsSelected && library.Auto && !monitor.IsPlaying(true) && e.ClickCount == 1) Play(false);
        rackActive = false;
    }
    void ListMove(object sender, MouseEventArgs e)
    {
        if (listOrigin is not Point p || e.LeftButton != MouseButtonState.Pressed || (p - e.GetPosition(Files)).Length < 6 || Files.SelectedItem is not Entry entry) return;
        listOrigin = null;
        DragDrop.DoDragDrop(Files, new DataObject(DataFormats.FileDrop, new[] { entry.Path }), DragDropEffects.Copy);
    }
    void ListPlay(object sender, MouseButtonEventArgs e)
    {
        if (ParentOf<DataGridRow>(e.OriginalSource) != null && ParentOf<Stars>(e.OriginalSource) == null) Play(false);
    }
    static string[] DropFolders(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    void FolderOver(object sender, DragEventArgs e)
    {
        bool accepted = !Busy.IsVisible && DropFolders(e.Data).Length > 0;
        FolderHint.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    void FolderLeave(object sender, DragEventArgs e) => FolderHint.Visibility = Visibility.Collapsed;
    async Task ImportFolders(string[] paths)
    {
        paths = paths.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var path in paths) AddRoot(path);
        if (paths.Length > 1) library.LastFolder = null;
        ready = false;
        Search.Clear();
        Hint.Visibility = Visibility.Visible;
        ready = true;
        exact = 0; minimum = 0;
        RatingFilter.Content = "☆  全部星级  ▾";
        await Rescan();
    }
    async void ExternalDrop(object sender, DragEventArgs e)
    {
        FolderHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        if (Busy.IsVisible) return;
        var paths = DropFolders(e.Data);
        if (paths.Length == 0) { Status.Text = "请将单个音频文件拖到右下角加工区"; return; }
        e.Effects = DragDropEffects.Copy;
        await ImportFolders(paths);
    }
    Clip? indexed;
    List<(double A, double B)> regions = [];
    async void JumpRegion(bool next)
    {
        if (source is not { } clip) return;
        if (indexed != clip)
        {
            var found = await Task.Run(clip.Regions);
            if (source != clip) return;
            indexed = clip;
            regions = found;
        }
        if (regions.Count == 0) { Status.Text = "未找到有声片段"; return; }
        int i = next ? 0 : regions.Count - 1;
        if (Preview.Selected)
        {
            int at = next ? regions.FindIndex(p => p.A > Preview.A + .000001) : regions.FindLastIndex(p => p.A < Preview.A - .000001);
            if (at >= 0) i = at;
        }
        Preview.SelectRegion(regions[i].A, regions[i].B);
        Status.Text = $"自动分段   {i + 1} / {regions.Count}    ·    P 上一段    N 下一段    ·    右键恢复全段";
        if (!monitor.IsPlaying(true) && (library.Auto || monitor.IsPlaying(false))) Play(false);
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (Busy.IsVisible) { if (e.Key == Key.Escape && CancelScan.IsVisible) scan.Cancel(); e.Handled = true; return; }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); }
        else if (Search.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Escape or Key.Enter) { Files.Focus(); } else return;
        }
        else if (e.Key == Key.R && input != null)
        {
            Reverse.IsChecked = Reverse.IsChecked != true;
            ReverseChange(this, e);
        }
        else if (e.Key is Key.N or Key.P) JumpRegion(e.Key == Key.N);
        else if (e.Key == Key.F1) Help(this, e);
        else if (e.Key == Key.F5) Refresh(this, e);
        else if (e.Key == Key.Escape) Stop(this, e);
        else if (e.Key == Key.Space) Toggle(rackActive);
        else if (e.Key == Key.Enter) SendClick(this, e);
        else if (e.Key >= Key.D0 && e.Key <= Key.D5 && Files.SelectedItem is Entry item) Rate(item, e.Key - Key.D0);
        else if (e.Key is Key.Up or Key.Down && Files.Items.Count > 0)
        {
            Files.SelectedIndex = Math.Clamp(Files.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Files.Items.Count - 1);
            Files.ScrollIntoView(Files.SelectedItem);
        }
        else return;
        e.Handled = true;
    }
}
