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
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(110) };
    List<Entry> entries = [];
    int minimum, exact;
    bool silentSearch, composing;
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
                treeSelection = null;
                library.LastFolder = null;
                RefreshIndex();
                Filter();
            };
            StarIndex.Children.Add(button);
        }
    }
    readonly int[] counts = new int[6];
    void RefreshIndex()
    {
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
    bool ready, rebuilding;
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
        Status.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(Status.Text)) { Source = Status });
        Files.Sorting += SortColumn;
        Files.ContextMenuOpening += ListMenuOpened;
        searchTimer.Tick += (_, _) => StartFilter(true);
        TextCompositionManager.AddPreviewTextInputStartHandler(Search, (_, _) => BeginComposition());
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Search, (_, e) =>
        {
            // Some IMEs cancel with an empty update and no final TextInput.
            if (string.IsNullOrEmpty(e.TextComposition.CompositionText) &&
                string.IsNullOrEmpty(e.TextComposition.SystemCompositionText)) EndComposition();
            else BeginComposition();
        });
        TextCompositionManager.AddPreviewTextInputHandler(Search, (_, _) => EndComposition());
        Search.LostKeyboardFocus += (_, _) => FlushSearch();
        PreviewMouseDown += (_, _) =>
        {
            if (composing && !Search.IsMouseOver) EndComposition();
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
            if (!IsLoaded) return;
            await RestoreSession();
            await RunAutoCleanExports();
            if (AppContext.GetData("TestHome") == null && library.AutoUpdate && IsVisible) await UpdateCheck(false);
        };
        Closing += (_, e) =>
        {
            // The installer waits for this process. Never race its background
            // backup or write the same workspace again after the handshake.
            if (preparingRestart && !installerReady) { e.Cancel = true; return; }
            if (exportJob != null)
            {
                e.Cancel = closeAfterExport = true;
                exportJob.Cancel();
                return;
            }
            if (!installerReady && !SaveSessionNow() && !ConfirmExitWithoutSave())
            {
                e.Cancel = true;
                return;
            }
            revealOperation?.Abort();
            revealOperation = null;
            tick.Stop(); searchTimer.Stop(); scan.Cancel(); previewJob.Cancel(); rackJob.Cancel(); loadJob.Cancel(); dropJob.Cancel(); loadSequence++; dropId++;
            DisposeDock();
            typingJob?.Cancel();
            sortJob?.Cancel();
            bridgeCheck?.Cancel();
            monitor.Dispose();
        };
    }
    bool ConfirmExitWithoutSave()
    {
        var panel = new DockPanel { Margin = new Thickness(20) };
        var dialog = MakeDialog("保存工作区失败", 480, 230, panel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Children.Add(new Button { Content = "返回工作台", IsCancel = true, IsDefault = true, Width = 110 });
        var exit = new Button { Content = "仍然退出", Width = 100 };
        exit.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(exit);
        panel.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer
        {
            Content = new TextBlock { Text = "本次工作区未完整保存。请检查写入权限或可用空间后再关闭。\n\n" + Status.Text,
                TextWrapping = TextWrapping.Wrap },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        return dialog.ShowDialog() == true;
    }
    string? saveError;
    bool SaveLibrary()
    {
        try
        {
            library.Save();
            if (Status.Text == saveError) Status.Text = "";
            saveError = null;
            return true;
        }
        catch (Exception e) { Status.Text = saveError = "保存设置失败  " + e.Message; return false; }
    }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (IsDockArmed) { Undock(); WindowState = WindowState.Maximized; return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
    void Exit(object sender, RoutedEventArgs e) => Close();
    void OpenRenders(object sender, RoutedEventArgs e) => OpenModeDirectory();
    void Help(object sender, RoutedEventArgs e)
    {
        var panel = new DockPanel { Margin = new Thickness(20) };
        var close = new Button { Content = "关闭", IsCancel = true, IsDefault = true, Width = 92, Height = 32, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        var guide = new TextBlock { Text = HelpText, TextWrapping = TextWrapping.Wrap, LineHeight = 24, Margin = new Thickness(0, 0, 12, 0) };
        panel.Children.Add(new ScrollViewer { Content = guide, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var dialog = MakeDialog("操作指南", Math.Min(720, SystemParameters.WorkArea.Width - 20),
            Math.Min(720, SystemParameters.WorkArea.Height - 20), panel);
        close.Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
    }

    const string HelpText =
        "添加或拖入文件夹，递归扫描；左侧文件夹树默认折叠，点击文件夹后在右侧列表顶部显示其子文件夹，\n" +
        "双击子文件夹（或选中后按 Enter）进入下一层，列表只显示当前层的音效。\n" +
        "列表上方位置栏旁的「上一级」按钮单击返回父文件夹（顶层返回全部音效），也可按 Backspace 或 Alt+↑。\n" +
        "在右侧进入子文件夹不会展开或改变左侧文件夹树；点击左侧文件夹才在右侧切换到该目录。\n" +
        "启动恢复或导入文件夹时，左侧树会展开并选中当前浏览的文件夹（文件夹本身保持折叠）。\n" +
        "文件夹区右键可新建分类文件夹；重命名 F2（真实文件夹仅改显示别名，不改磁盘）；拖拽文件夹可归类整理。\n" +
        "右侧列表的文件夹行和音效右键均可加入快速访问或定位文件夹：「定位到文件夹」用文件资源管理器打开所在文件夹（音效会选中该文件，虚拟分类文件夹无磁盘目录；打开时会临时让出置顶，避免资源管理器被窗口遮住）；\n" +
        "快速访问以文件夹为主，单击快捷方式在列表中定位并在左侧树选中，右键快捷方式可用资源管理器打开；快速访问面板位于星级索引上方，可展开收纳。\n" +
        "Ctrl+F 搜索，空格分词。可限定字段，例如「文件名:hit 标签:金属 备注:短」。\n" +
        "按规格筛选，例如「格式:wav 通道:2 采样率:48000」（精确扩展名、通道数、Hz）。中文输入确认后刷新。\n" +
        "取消组词后可继续输入，Esc 或 Enter 返回列表。评分、收藏或标签备注保存失败会撤销本次修改并提示。\n" +
        "右键预览区文件名可复制完整路径（Ctrl+Shift+C）或文件名（Ctrl+Shift+N）。\n" +
        "单击列表上方当前位置或按 Ctrl+I，在状态栏查看数量、总时长、收藏和未评分数。\n" +
        "右键当前位置或按 Ctrl+Shift+I，复制含表头的统计数据到表格（总时长以秒计，不含文件夹）。\n" +
        "时长按秒筛选，例如「时长:>0.2 时长:<1.5」。查找待整理素材可输入「缺少:标签」「缺少:备注」「缺少:星级」。\n" +
        "Ctrl+L 或 Shift 单击搜索框的 × 清除搜索、星级和收藏筛选，保留目录。PageUp / PageDown 翻页，F 切换收藏。\n" +
        "列表中按 Ctrl+C 复制所选行的文件名、技术参数、标签和评分。文件夹行只复制名称。\n" +
        "单击列头排序，按住 Shift 增加排序条件。筛选时保留当前音效和选区（仍在结果中时）。补标后保留列排序。\n" +
        "当前音效被筛掉时会换选其他结果。无可选音效时清空预览并停用预览导出，加工区保留。\n" +
        "重命名后保留排序和仍在列表中的选中项。还原位置前，若原父文件夹在当前文件夹内，请先将它移出。\n" +
        "导入、移出根目录或修改分类时若保存失败，保留原目录和筛选。快速访问保存失败也会撤销本次操作。\n" +
        "导出中关闭会先取消导出。退出保存失败可返回工作台重试或仍然退出。请等导出结束后再更新。更新前保存失败会取消更新并尝试恢复上次备份。\n" +
        "0–5 评分，F5 刷新，↑ ↓ 换样本。点击行首心形收藏，按 T 或右键编辑标签与备注。\n顶部「♥ 收藏」只看收藏。「通道」列显示声道数，列表波形按声道上下排列。\n\n" +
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
        "拖出时按住鼠标等 WAV 就绪，松开或按 Esc 取消准备。另存过程中也可按 Esc 取消。固定位置只清理本软件有导出记录的 WAV。\n准备期间切换目标或 REAPER 心跳失效时请重新拖出。多个工程引用同名媒体时保留预放副本。\n" +
        "存放模式（设置 → 存放模式）分三种并互不影响：REAPER 模式、固定存放模式、项目模式。\n" +
        "REAPER 模式：在「设置 → REAPER 模式设置…」安装一次桥接脚本并重启 REAPER；拖出时直接写入当前活动 REAPER 工程的媒体目录，底部状态栏的 REAPER 按钮可随时检测连接与当前工程；未检测到 REAPER、桥接未生效或工程未保存时会提示原因并拒绝拖出。\n" +
        "拖到另一个 REAPER 工程标签页时：REAPER 已自动复制副本到目标工程媒体目录则清理原工程中的预放副本，未自动复制则保留文件以免工程缺失素材。工程目录中的废弃素材用 REAPER 自带「清理当前工程目录」。\n" +
        "固定存放模式：在「设置 → 固定存放模式设置…」添加并管理多个存放位置（当前位置用于拖出；每行勾选是否参与自动清理，默认全选）；拖出文件按内容哈希命名并复用，取消拖出或拖回加工区不留新文件；可固定重要文件、按 7 天 / 30 天 / 全部清理勾选位置或全部位置。\n" +
        "项目模式：底部状态栏可随时选择当前项目目录，或展开最近存放位置快速切换；自由存放、不受自动清理管理；不能与固定存放位置重叠（目录相同或互为父子都会拦截并提示）。\n" +
        "其他 DAW 工程若直接引用拖出的 WAV，清理后会找不到音频，建议把媒体复制到工程目录或使用 REAPER 模式。\n\n" +
        "退出时会保存当前工作区（加工输入、参数与选区），下次启动自动恢复。";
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
        if (!library.Roots.Contains(full, StringComparer.OrdinalIgnoreCase)) { library.Roots.Add(full); InvalidateFolderModel(); }
        library.LastFolder = Library.RealFolderKey(full);
    }
    async void AddFolder(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "添加素材库文件夹", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        await ImportFolders(d.FolderNames);
    }
    async void Refresh(object sender, RoutedEventArgs e) => await Rescan();
    Task Rescan() => ScanRoots(library.Roots.ToArray(), library.LastFolder, false);

    async Task ScanRoots(string[] roots, string? folder, bool importing)
    {
        RenewJob(ref scan);
        var token = scan.Token;
        bool revealSaved = Folders.Items.Count == 0 || importing;
        bool interrupted = searchTimer.IsEnabled || typingJob != null;
        searchTimer.Stop();
        typingJob?.Cancel();
        sortJob?.Cancel();
        var task = BeginBusy("正在查找音效文件", "正在读取文件夹…", true);
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (token.IsCancellationRequested || task != busyId) return;
                BusyTitle.Text = p.Total > 0 ? "正在加载素材库" : "正在查找音效文件";
                SetProgress(p.Total > 0 ? 100d * p.Count / p.Total : null,
                    (p.Total > 0 ? $"{p.Count:N0} / {p.Total:N0}" : $"已找到 {p.Count:N0} 个文件") + "    " + p.Name);
            });
            var tree = new Library
            {
                Roots = [.. roots],
                Folders = library.Folders.Select(v => new VirtualFolder { Id = v.Id, Name = v.Name, Parent = v.Parent }).ToList(),
                FolderNames = new(library.FolderNames, StringComparer.OrdinalIgnoreCase),
                FolderParents = new(library.FolderParents, StringComparer.OrdinalIgnoreCase)
            };
            // Build the large lookup tables privately. A cancelled scan must leave
            // the previous catalog and its selection intact.
            var data = await Task.Run(() =>
            {
                var found = Library.Scan(roots, progress, token);
                var paths = new Dictionary<string, Entry>(found.Items.Count, StringComparer.OrdinalIgnoreCase);
                var folders = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in found.Items)
                {
                    token.ThrowIfCancellationRequested();
                    if (!folders.TryGetValue(item.Folder, out var group)) folders[item.Folder] = group = [];
                    group.Add(item);
                    paths.Add(item.Path, item);
                }
                return (found.Items, found.Failed, paths, folders, model: BuildFolderModelCore(folders.Keys, tree));
            }, token);
            if (token.IsCancellationRequested) return;
            // Commit root edits before replacing the visible catalog. A failed
            // import must not silently clear the old query or favorite filter.
            bool editingRoots = importing || !roots.SequenceEqual(library.Roots, StringComparer.OrdinalIgnoreCase);
            var previousRoots = library.Roots;
            var previousFolder = library.LastFolder;
            library.Roots = [.. roots];
            library.LastFolder = Library.NormalizeFolderKey(folder) is { } key && data.model.Parent.ContainsKey(key) ? key : null;
            if (importing) library.FavoritesOnly = false;
            if (editingRoots && !SaveLibrary())
            {
                library.Roots = previousRoots;
                library.LastFolder = previousFolder;
                library.FavoritesOnly = favOnly;
                return;
            }
            if (importing) ResetListFilters();
            bool firstCatalog = entries.Count == 0 && !importing && Folders.Items.Count == 0;
            entries = data.Items;
            pathIndex = null;
            _ = IndexPaths(entries, token);
            knownPaths = data.paths;
            folderFiles = data.folders;
            Array.Clear(counts);
            foreach (var (path, rating) in library.Ratings)
                if (rating is >= 1 and <= 5 && knownPaths.TryGetValue(path, out var item))
                { item.Rating = rating; counts[rating]++; }
            foreach (var path in library.Favorites)
                if (knownPaths.TryGetValue(path, out var item)) item.Favorite = true;
            foreach (var (path, tags) in library.Tags)
                if (knownPaths.TryGetValue(path, out var item)) item.Tags = tags ?? [];
            foreach (var (path, note) in library.Notes)
                if (knownPaths.TryGetValue(path, out var item)) item.Note = note;
            InvalidateFolderModel();
            folderModel = data.model;
            if (revealSaved) BuildTreeForSavedFolder(); else BuildTree();
            BuildQuickAccess();
            // Once committed, finish the first tree layout under the busy overlay
            // before materializing the grid. Rescans still swap atomically.
            if (firstCatalog && entries.Count >= 24000)
            {
                CancelScan.Visibility = Visibility.Collapsed;
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!IsLoaded || task != busyId) return;
            }
            bool saved = editingRoots || SaveLibrary();
            RefreshIndex();
            interrupted = false;
            Filter();
            if (saved) Status.Text = $"素材库   {entries.Count:N0} 个音效" + (data.Failed > 0 ? $"    ·    跳过 {data.Failed} 个不可读项目" : "");
        }
        catch (OperationCanceledException) { if (task == busyId) Status.Text = "已取消扫描"; }
        catch (Exception ex) { if (task == busyId) Status.Text = ex.Message; }
        finally
        {
            if (interrupted && IsLoaded && task == busyId && !composing) searchTimer.Start();
            EndBusy(task);
        }
    }
    void BeginComposition()
    {
        composing = true;
        searchTimer.Stop();
        typingJob?.Cancel();
    }
    void EndComposition()
    {
        if (!composing) return;
        composing = false;
        // Let the text editor apply the committed text or undo the preedit.
        searchTimer.Start();
    }
    void FlushSearch()
    {
        if (!composing && !searchTimer.IsEnabled && typingJob == null) return;
        composing = false;
        Filter();
    }
    void ClearListFilters()
    {
        ResetListFilters();
        SaveLibrary();
        Filter();
        Files.Focus();
    }
    void ClearSearch(object sender, RoutedEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Shift) ClearListFilters();
        else { Search.Clear(); Files.Focus(); }
    }
    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        Hint.Visibility = Search.Text.Length > 0 ? Visibility.Hidden : Visibility.Visible;
        if (silentSearch || composing) return;
        typingJob?.Cancel();
        if (Search.IsKeyboardFocusWithin)
        {
            searchTimer.Stop();
            // Very short prefixes often include almost every .wav path.
            searchTimer.Interval = TimeSpan.FromMilliseconds(entries.Count >= 24000 && Search.Text.Length is 1 or 2 ? 220 : 110);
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
        if (n is < 0 or > 5 || item.Rating == n) return;
        var old = library.Ratings.GetValueOrDefault(item.Path);
        if (n == 0) library.Ratings.Remove(item.Path); else library.Ratings[item.Path] = n;
        if (!SaveLibrary())
        {
            if (old == 0) library.Ratings.Remove(item.Path); else library.Ratings[item.Path] = old;
            return;
        }
        if (item.Rating is >= 1 and <= 5) counts[item.Rating]--;
        if (n > 0) counts[n]++;
        InvalidateSearch();
        item.Rating = n;
        RefreshIndex();
        if (typingJob != null || n < minimum || exact > 0 || Search.Text.Contains("缺少") || minimum > 0 && !Files.Items.Contains(item)) RefilterEdited();
        else if (fileOrder.Any(s => s.PropertyName == nameof(Entry.Rating))) _ = ApplyFileOrder();
    }
    static void RenewJob(ref CancellationTokenSource job)
    {
        // The scanner, path index and decode queue can still register on the
        // previous token. These unlinked sources own no timers or wait handles.
        // Let the last token release the source instead of racing Dispose.
        var previous = job;
        job = new();
        previous.Cancel();
    }

    void ClearPreview()
    {
        loadSequence++;
        RenewJob(ref loadJob);
        monitor.Clear(false);
        previewJob.Cancel(); source = audition = indexed = null;
        regionJobClip = null; regionJob = null; regions = [];
        Preview.Set(null); DragClip.IsEnabled = false;
        ClipName.Text = Metadata.Text = Range.Text = "";
        ClipName.ToolTip = null;
    }
    async void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (preservingSelection) return;
        if (Files.ContextMenu.IsOpen) Files.ContextMenu.IsOpen = false;
        if (ClipName.ContextMenu.IsOpen) ClipName.ContextMenu.IsOpen = false;
        ClearPreview();
        int seq = loadSequence;
        if (Files.SelectedItem is not Entry entry) return;
        var token = loadJob.Token;
        bool playOnSelect = library.Auto && !Busy.IsVisible && !Search.IsKeyboardFocusWithin && !monitor.IsPlaying(true);
        ClipName.Text = entry.FileName; ClipName.ToolTip = $"{entry.Path}\n{entry.SampleRate}  ·  {entry.Depth}  ·  {entry.Layout}\n右键复制完整路径或文件名";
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
            if (Status.Text != saveError) Status.Text = entry.Path;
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
        paths = paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var roots = library.Roots.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await ScanRoots(roots, paths.Length == 1 ? Library.RealFolderKey(paths[0]) : null, true);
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
        if (e.Key == Key.Escape && exportJob != null) { exportJob.Cancel(); e.Handled = true; return; }
        if (Busy.IsVisible) { if (e.Key == Key.Escape && CancelScan.IsVisible) scan.Cancel(); e.Handled = true; return; }
        // While parked as an edge bar the UI is invisible; swallow shortcuts
        // instead of changing playback or settings the user cannot see.
        if (DockSwallowsKeys) { e.Handled = true; return; }
        // Inline folder editing owns Enter, Esc, text and editing shortcuts.
        if (e.OriginalSource is TextBox editor && editor != Search) return;
        if (Curve.Expanded && e.Key == Key.Escape) { SetEqStage(false); e.Handled = true; return; }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); }
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) ClearListFilters();
        else if (Search.IsKeyboardFocusWithin || e.OriginalSource == Search)
        {
            if (e.Key == Key.ImeProcessed && e.ImeProcessedKey == Key.Escape) EndComposition();
            if (e.Key is not (Key.Escape or Key.Enter)) return;
            Files.Focus();
            FlushSearch();
        }
        else if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.Control) ShowListStats(this, e);
        else if (e.Key == Key.I && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) CopyListStats(this, e);
        }
        else if (e.Key is Key.C or Key.N && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (!e.IsRepeat) CopyEntry(e.Key == Key.N);
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) UndoRack();
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) RedoRack();
        else if (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) RedoRack();
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None && Files.SelectedItem is Entry favorite)
        {
            if (!e.IsRepeat) ToggleFavorite(favorite);
        }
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
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key >= Key.D0 && e.Key <= Key.D5 && Files.SelectedItem is Entry item) Rate(item, e.Key - Key.D0);
        else if (e.Key is Key.PageUp or Key.PageDown && Keyboard.Modifiers == ModifierKeys.None && Files.Items.Count > 0)
        {
            int page = Math.Max(1, (int)((Files.ActualHeight - Files.ColumnHeaderHeight) / Files.RowHeight) - 1);
            int index = Files.SelectedIndex < 0 ? 0 : Files.SelectedIndex + (e.Key == Key.PageUp ? -page : page);
            Files.SelectedIndex = Math.Clamp(index, 0, Files.Items.Count - 1);
            Files.ScrollIntoView(Files.SelectedItem);
        }
        else if (e.Key is Key.Up or Key.Down && Files.Items.Count > 0)
        {
            Files.SelectedIndex = Math.Clamp(Files.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Files.Items.Count - 1);
            Files.ScrollIntoView(Files.SelectedItem);
        }
        else return;
        e.Handled = true;
    }
}
