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
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    List<Entry> entries = [];
    int minimum, exact;
    bool silentSearch;
    CancellationTokenSource loadJob = new();
    Task<List<(double A, double B)>>? regionJob;
    Clip? regionJobClip;
    string? revealPath;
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
            button.Background = Themes.Ink(exact == i ? "StarTint" : "ButtonBg");
            button.BorderBrush = exact == i ? Paint.Amber : Brushes.Transparent;
        }
        RatingFilter.Content = exact > 0 ? $"★  仅 {exact} 星  ▾" : minimum == 0 ? "☆  全部星级  ▾" : $"★  {minimum} 星及以上  ▾";
    }
    bool ready, rebuilding, revealTreeAfterScan;
    CancellationTokenSource scan = new();
    int loadSequence;
    Point? listOrigin;
    public MainWindow()
    {
        Themes.Apply(Themes.Find(library.ThemeId), library.ThemeOverrides.GetValueOrDefault(library.ThemeId));
        InitializeComponent();
        VersionText.Text = Updates.BuildLabel;
        Title = "CYEKSoundFactory  ·  音效工厂  " + Updates.BuildLabel;
        VersionText.ToolTip = Environment.ProcessPath;
        ApplyAppearance();
        UpdateModeUi();
        InitDockUi();
        SourceInitialized += (_, _) => InitDockHotkeys();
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
        InitFolderTools();
        InitRack();
        InitMetadata();
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); Filter(); };
        Search.LostKeyboardFocus += (_, _) =>
        {
            if (searchTimer.IsEnabled) { searchTimer.Stop(); Filter(); }
        };
        ApplyScale(library.UiPercent);
        Volume.Value = library.MonitorDb;
        RackVolume.Value = library.RackDb;
        Auto.IsChecked = library.Auto;
        Topmost = library.AlwaysOnTop;
        ready = true;
        VolumeChanged(this, null!);
        ResetHistory();
        int topTick = 0;
        tick.Tick += (_, _) =>
        {
            UpdateTransport();
            PollDock();
            if ((++topTick & 7) == 0)
            {
                SyncTopmost();
                PollFocusIsolation();
                if ((topTick & 31) == 0) RefreshModeIndicator();
            }
        };
        tick.Start();
        Activated += WindowActivatedHook;
        Deactivated += WindowDeactivatedHook;
        Loaded += async (_, _) =>
        {
            SyncTopmost();
            var args = Environment.GetCommandLineArgs().Skip(1).Where(Directory.Exists).ToList();
            foreach (var path in args) AddRoot(path);
            PrepareResume();
            RestoreDockOnStartup();
            if (AppContext.GetData("TestHome") == null && !library.HideNotes) ShowNotes();
            await Rescan();
            await RestoreSession();
            RunAutoCleanExports();
            if (AppContext.GetData("TestHome") == null && library.AutoUpdate && IsVisible) await UpdateCheck(false);
        };
        Closing += (_, _) =>
        {
            tick.Stop(); searchTimer.Stop(); scan.Cancel(); previewJob.Cancel(); rackJob.Cancel(); loadJob.Cancel(); dropJob.Cancel(); loadSequence++;
            DisposeDock();
            SaveSessionNow();
            monitor.Dispose(); SaveLibrary();
        };
    }
    void SaveLibrary()
    {
        try { library.Save(); } catch (Exception e) { Status.Text = "保存设置失败  " + e.Message; }
    }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (IsDockArmed) { Undock(); WindowState = WindowState.Maximized; return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
    void Exit(object sender, RoutedEventArgs e) => Close();
    void OpenRenders(object sender, RoutedEventArgs e) => OpenModeDirectory();
    void Help(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "添加或拖入文件夹，递归扫描；左侧文件夹树默认折叠，点击文件夹后在右侧列表顶部显示其子文件夹，\n" +
        "双击子文件夹（或选中后按 Enter）进入下一层，列表只显示当前层的音效。\n" +
        "列表上方位置栏旁的「上一级」按钮单击返回父文件夹（顶层返回全部音效），也可按 Backspace 或 Alt+↑。\n" +
        "在右侧进入子文件夹不会展开或改变左侧文件夹树；点击左侧文件夹才在右侧切换到该目录。\n" +
        "启动恢复或导入文件夹时，左侧树会展开并选中当前浏览的文件夹（文件夹本身保持折叠）。\n" +
        "文件夹区右键可新建分类文件夹；重命名 F2（真实文件夹仅改显示别名，不改磁盘）；拖拽文件夹可归类整理。\n" +
        "右侧列表的文件夹行和音效右键均可加入快速访问或定位文件夹：「定位到文件夹」用文件资源管理器打开所在文件夹（音效会选中该文件，虚拟分类文件夹无磁盘目录；打开时会临时让出置顶，避免资源管理器被窗口遮住）；\n" +
        "快速访问以文件夹为主，单击快捷方式在列表中定位并在左侧树选中，右键快捷方式可用资源管理器打开；快速访问面板位于星级索引上方，可展开收纳。\n" +
        "Ctrl+F 搜索文件名、路径、标签或备注，0–5 评分，F5 刷新，↑ ↓ 换样本。\n点击行首心形收藏；按 T 或右键编辑标签与备注；顶部「♥ 收藏」只看收藏。\n「通道」列显示声道数，列表波形按声道上下排列。\n\n" +
        "两区分别控制监听、循环和位置。播放时另一边自动暂停；切换到其他软件时自动暂停。\n" +
        "点击波形定位并从此处试听，记作播放起点（白线）；黄线表示当前播放位置。滚轮缩放。\nSpace 播放 / 停止（停止后回到起点），K 暂停 / 继续，Esc 停止两边。\nP / N 选择上一段或下一段有声片段。\n拖动框选，拖边界微调，Shift 重新框选，右键恢复全段。\n从预览区右上角拖出 WAV 到 DAW 或加工区，也可按 Enter 载入。\n\n" +
        "R 切换加工区反转，再按一次恢复。Ctrl+Z 撤销，Ctrl+Y 重做。\n上下拖动数值和旋钮，Shift 慢调，双击复位。\n" +
        "参数 EQ · 右键空白处加点，拖动改频率和增益，滚轮调 Q，Shift 微调。右键频点可切换类型、声道或旁通。Delete 删除新增点，固定切除点会复位。\n" +
        "Stereo 处理双声道，Left / Right 只处理左 / 右，Mid / Side 只处理中间 / 侧边。单声道显示 Mono。放大后可对照输入与加工频谱，Esc 收起。\n" +
        "调整音高和速率会写入样本，监听音量只影响试听。\n裁剪会将当前选区的效果固化为新输入，原文件不变，可撤销。\n\n" +
        "「布局」提供全屏、半屏、三分之一屏、四分之一屏预设，自动匹配界面缩放；\n「始终置于 DAW 上层」默认开启，其他应用全屏时自动让出。\n标题栏「半屏」单击停靠左侧，按住 Shift 单击停靠右侧。\n" +
        "窗口收纳：点标题栏图钉或「布局 → 窗口收纳」贴到屏幕边缘，鼠标离开后自动收成带图标与「音效工厂」的细边条；鼠标悬停或点击边条再拉出（悬停不抢焦点，点击才激活）。\n" +
        "「主题」可切换配色、预览收纳动效和设置软件图标。主题设置支持分别修改强调色、预览与加工波形色。\n" +
        "「布局 → 窗口收纳设置…」可启用左/右/上/下方向、调整离开延迟、悬停延迟、动画时长、拖动取消距离、边条宽度，并录制全局热键（默认关闭，支持键盘或鼠标组合，须带 Ctrl / Alt / Shift / Win）。\n" +
        "收纳时窗口临时置顶、播放不中断；拖动离开边缘超过阈值、最大化或切换全屏 / 半屏等布局预设会取消收纳。\n\n" +
        "存放模式（设置 → 存放模式）分三种并互不影响：REAPER 模式、固定存放模式、项目模式。\n" +
        "REAPER 模式：在「设置 → REAPER 模式设置…」安装一次桥接脚本并重启 REAPER；拖出时直接写入当前活动 REAPER 工程的媒体目录，底部状态栏的 REAPER 按钮可随时检测连接与当前工程；未检测到 REAPER、桥接未生效或工程未保存时会提示原因并拒绝拖出。\n" +
        "拖到另一个 REAPER 工程标签页时：REAPER 已自动复制副本到目标工程媒体目录则清理原工程中的预放副本，未自动复制则保留文件以免工程缺失素材。工程目录中的废弃素材用 REAPER 自带「清理当前工程目录」。\n" +
        "固定存放模式：在「设置 → 固定存放模式设置…」添加并管理多个存放位置（当前位置用于拖出；每行勾选是否参与自动清理，默认全选）；拖出文件按内容哈希命名并复用，取消拖出或拖回加工区不留新文件；可固定重要文件、按 7 天 / 30 天 / 全部清理勾选位置或全部位置。\n" +
        "项目模式：底部状态栏可随时选择当前项目目录，或展开最近存放位置快速切换；自由存放、不受自动清理管理；不能与固定存放位置重叠（目录相同或互为父子都会拦截并提示）。\n" +
        "其他 DAW 工程若直接引用拖出的 WAV，清理后会找不到音频，建议把媒体复制到工程目录或使用 REAPER 模式。\n\n" +
        "退出时会保存当前工作区（加工输入、参数与选区），下次启动自动恢复。",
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
        library.LastFolder = Library.RealFolderKey(full);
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
        bool revealSaved = Folders.Items.Count == 0 || revealTreeAfterScan;
        revealTreeAfterScan = false;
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
            knownFolders.Clear();
            knownPaths.Clear();
            foreach (var item in entries)
            {
                item.Rating = library.Ratings.GetValueOrDefault(item.Path);
                item.Favorite = library.Favorites.Contains(item.Path);
                item.Tags = library.Tags.GetValueOrDefault(item.Path) ?? [];
                item.Note = library.Notes.GetValueOrDefault(item.Path);
                item.Peaks = PeakCache.Get(item.Path, item.Modified, item.Bytes, item.Channels);
                knownFolders.Add(item.Folder);
                knownPaths.Add(item.Path);
            }
            if (revealSaved) BuildTreeForSavedFolder(); else BuildTree();
            BuildQuickAccess();
            RefreshIndex();
            Filter();
            Status.Text = $"素材库   {entries.Count:N0} 个音效" + (data.Failed > 0 ? $"    ·    跳过 {data.Failed} 个不可读项目" : "");
        }
        catch (OperationCanceledException) { Status.Text = "已取消扫描"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { EndBusy(task); }
    }
    void ClearSearch(object sender, RoutedEventArgs e) { Search.Clear(); Files.Focus(); }
    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        Hint.Visibility = Search.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        if (silentSearch) return;
        if (Search.IsKeyboardFocusWithin)
        {
            searchTimer.Stop();
            searchTimer.Start();
        }
        else
        {
            searchTimer.Stop();
            Filter();
        }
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
        loadJob.Cancel(); loadJob = new();
        monitor.Clear(false);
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
        var token = loadJob.Token;
        bool playOnSelect = library.Auto && !Busy.IsVisible && !Search.IsKeyboardFocusWithin && !monitor.IsPlaying(true);
        ClipName.Text = entry.FileName; ClipName.ToolTip = $"{entry.Path}\n{entry.SampleRate}  ·  {entry.Depth}  ·  {entry.Layout}";
        rackActive = false;
        try
        {
            await Task.Delay(30, token);
            if (seq != loadSequence) return;
            var clip = await ReadAudio(entry.Path, token, () => seq == loadSequence);
            if (seq != loadSequence || token.IsCancellationRequested) return;
            source = clip;
            Preview.Set(clip);
            var saved = resume;
            if (saved?.Source == entry.Path) Preview.SelectRegion(saved.A, saved.B);
            if (saved != null) { rackActive = saved.RackActive; resume = null; }
            Metadata.Text = $"{entry.SampleRate}  ·  {entry.Depth}  ·  {entry.Layout}";
            Status.Text = entry.Path;
            await RenderPreview(saved == null && playOnSelect && library.Auto && !monitor.IsPlaying(true));
        }
        catch (OperationCanceledException) { }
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
        listOrigin = row != null && row.Item is Entry && ParentOf<Stars>(e.OriginalSource) == null && ParentOf<Heart>(e.OriginalSource) == null ? e.GetPosition(Files) : null;
        if (listOrigin != null && row!.IsSelected && library.Auto && !monitor.IsPlaying(true) && e.ClickCount == 1) Play(false);
        rackActive = false;
    }
    void ListMove(object sender, MouseEventArgs e)
    {
        if (listOrigin is not Point p || e.LeftButton != MouseButtonState.Pressed || (p - e.GetPosition(Files)).Length < 6 || Files.SelectedItem is not Entry entry) return;
        listOrigin = null;
        LockDockDrag();
        try { DragDrop.DoDragDrop(Files, new DataObject(DataFormats.FileDrop, new[] { entry.Path }), DragDropEffects.Copy); }
        finally { UnlockDockDrag(); }
    }
    void ListPlay(object sender, MouseButtonEventArgs e)
    {
        var row = ParentOf<DataGridRow>(e.OriginalSource);
        if (row == null) return;
        if (row.Item is FolderRow folder) { e.Handled = true; EnterFolder(folder.Key); return; }
        if (ParentOf<Stars>(e.OriginalSource) == null && ParentOf<Heart>(e.OriginalSource) == null) Play(false);
    }
    static string[] DropFolders(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    void FolderOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FolderFormat)) return;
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
        revealTreeAfterScan = true;
        await Rescan();
    }
    async void ExternalDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FolderFormat)) return;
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
            if (!ReferenceEquals(regionJobClip, clip) || regionJob == null)
            {
                regionJobClip = clip;
                regionJob = Task.Run(clip.Regions);
            }
            var found = await regionJob;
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
        // While parked as an edge bar the UI is invisible; swallow shortcuts
        // instead of changing playback or settings the user cannot see.
        if (DockSwallowsKeys) { e.Handled = true; return; }
        if (Curve.Expanded && e.Key == Key.Escape) { SetEqStage(false); e.Handled = true; return; }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); }
        else if (Search.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Escape or Key.Enter) { Files.Focus(); } else return;
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) UndoRack();
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) RedoRack();
        else if (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) RedoRack();
        else if (e.Key == Key.T && Files.SelectedItem is Entry tagTarget) EditMetadata(tagTarget);
        else if (e.Key == Key.F2 && Folders.SelectedItem is TreeViewItem renameNode) BeginRename(renameNode);
        else if (e.Key == Key.R && input != null)
        {
            Reverse.IsChecked = Reverse.IsChecked != true;
            ReverseChange(this, e);
        }
        else if (e.Key is Key.N or Key.P) JumpRegion(e.Key == Key.N);
        else if (e.Key is Key.K or Key.Pause or Key.MediaPlayPause) Toggle(rackActive);
        else if (e.Key == Key.F1) Help(this, e);
        else if (e.Key == Key.F5) Refresh(this, e);
        else if (e.Key == Key.Escape) Stop(this, e);
        else if (e.Key == Key.Space) ToggleStop(rackActive);
        else if (e.Key == Key.Enter && Files.SelectedItem is FolderRow folderRow) EnterFolder(folderRow.Key);
        else if (e.Key == Key.Back && Keyboard.FocusedElement is not TextBox) GoUp();
        else if (((e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt) ||
            (e.Key == Key.System && e.SystemKey == Key.Up && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)) &&
            Keyboard.FocusedElement is not TextBox) GoUp();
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
