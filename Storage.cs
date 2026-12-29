using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    Button? modePrimaryButton;

    Button DialogButton(string text, Action click, string? tip = null, double minWidth = 0)
    {
        var button = new Button
        {
            Content = text,
            Height = 28,
            MinWidth = minWidth,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(8, 0, 8, 0)
        };
        if (!string.IsNullOrEmpty(tip)) button.ToolTip = tip;
        button.Click += (_, _) => click();
        return button;
    }

    Window MakeDialog(string title, double width, double height, UIElement content) => new()
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ResizeMode = ResizeMode.NoResize,
        Width = width,
        Height = height,
        Title = title,
        Background = Themes.Ink("Panel"),
        Foreground = Paint.White,
        Content = content,
        ShowInTaskbar = false,
        FontFamily = FontFamily,
        FontSize = 14
    };

    static string ShortDirName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }

    string? PromptText(string title, string label, string initial)
    {
        string? result = null;
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = Paint.White, TextWrapping = TextWrapping.Wrap });
        var box = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 10, 0, 14),
            Height = 30,
            Foreground = Paint.White,
            Background = Themes.Ink("Plot"),
            BorderBrush = Themes.Ink("Line"),
            CaretBrush = Paint.White,
            Padding = new Thickness(6, 0, 6, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = MakeDialog(title, 420, 190, panel);
        var cancel = new Button { Content = "取消", Width = 78, IsCancel = true };
        var ok = new Button { Content = "确定", Width = 78, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        ok.Click += (_, _) => { result = box.Text.Trim(); dialog.DialogResult = true; };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        dialog.ShowDialog();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    // ---------- 存放模式切换 ----------
    internal void SetExportMode(string mode)
    {
        mode = ExportModes.Parse(mode);
        if (library.ExportMode == mode) return;
        library.ExportMode = mode;
        SaveLibrary();
        UpdateModeUi();
        Status.Text = "存放模式已切换为 " + ExportModes.Label(mode);
    }

    internal void UpdateModeUi()
    {
        if (ModeBar == null) return;
        ModeBar.Children.Clear();
        modePrimaryButton = null;
        var mode = library.ExportMode;
        var primary = new Button
        {
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        };
        modePrimaryButton = primary;
        if (mode == ExportModes.Project)
        {
            primary.Click += (_, _) => ShowProjectDirMenu(primary);
            ModeBar.Children.Add(primary);
            ModeBar.Children.Add(DialogButton("设置", ShowProjectModeSettings, "项目模式设置", 44));
        }
        else if (mode == ExportModes.Reaper)
        {
            primary.Click += (_, _) => DetectReaperFromBar();
            primary.ToolTip = "点击检测 REAPER 与当前工程";
            ModeBar.Children.Add(primary);
            var settings = new Button
            {
                Content = "\uE713",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Height = 24,
                Width = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "REAPER 模式设置"
            };
            settings.Click += (_, _) => ShowReaperModeSettings();
            ModeBar.Children.Add(settings);
        }
        else
        {
            primary.Click += (_, _) => ShowFixedModeSettings();
            ModeBar.Children.Add(primary);
        }
        RefreshModeIndicator();
    }

    bool pollingReaper;
    internal async void RefreshModeIndicator()
    {
        if (modePrimaryButton == null) return;
        if (library.ExportMode == ExportModes.Project)
        {
            bool set = !string.IsNullOrWhiteSpace(library.ProjectDirectory);
            modePrimaryButton.Content = "项目目录：" + (set ? ShortDirName(library.ProjectDirectory!) : "未设置") + "  ▾";
            modePrimaryButton.ToolTip = (set ? library.ProjectDirectory : "尚未选择项目目录") + "\n点击展开最近目录并快速切换";
        }
        else if (library.ExportMode == ExportModes.Reaper)
        {
            if (pollingReaper) return;
            pollingReaper = true;
            var button = modePrimaryButton;
            var config = new Library { ReaperResourceDir = library.ReaperResourceDir };
            ReaperStatus status;
            try { status = await Task.Run(() => ReaperBridge.Detect(config)); }
            catch { return; }
            finally { pollingReaper = false; }
            if (button != modePrimaryButton || library.ExportMode != ExportModes.Reaper) return;
            modePrimaryButton.Content = status.Connected ? "● REAPER：" + status.Active!.DisplayName : "⟳ 检测 REAPER";
            modePrimaryButton.ToolTip = status.Message + "\n点击重新检测 REAPER 与当前工程";
        }
        else
        {
            var location = ExportStorage.CurrentFixed(library);
            modePrimaryButton.Content = "固定位置：" + (location == null ? "未设置" : location.Name);
            modePrimaryButton.ToolTip = location == null
                ? "尚未添加固定存放位置（点击管理）"
                : "当前固定存放位置：" + location.Path + "\n点击管理固定存放位置";
        }
    }

    void DetectReaperFromBar()
    {
        var status = ReaperBridge.Detect(library);
        Status.Text = "REAPER 检测  " + status.Message;
        RefreshModeIndicator();
    }

    void ShowProjectDirMenu(Button anchor)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Top,
            MinWidth = 290,
            FontSize = 13
        };
        MenuItem Item(string header, Action action, bool? check = null)
        {
            var item = new MenuItem { Header = header, IsCheckable = check.HasValue, IsChecked = check == true };
            item.Click += (_, _) => action();
            return item;
        }
        menu.Items.Add(Item("选择目录…", () =>
        {
            string? initial = Directory.Exists(library.ProjectDirectory ?? "") ? library.ProjectDirectory : library.ProjectHistory.FirstOrDefault(Directory.Exists);
            var picked = PickStorageFolder(initial, "选择项目存放目录");
            if (!string.IsNullOrWhiteSpace(picked)) SetProjectDirectory(picked);
        }));
        menu.Items.Add(new Separator());
        var history = library.ProjectHistory.Where(p => !string.Equals(p, library.ProjectDirectory, StringComparison.OrdinalIgnoreCase)).ToList();
        if (history.Count == 0)
            menu.Items.Add(new MenuItem { Header = "暂无其他最近目录", IsEnabled = false });
        else
        {
            menu.Items.Add(new MenuItem { Header = "最近存放位置", IsEnabled = false });
            foreach (var path in history.Take(8))
            {
                var entry = path;
                string shown = ShortDirName(entry);
                menu.Items.Add(Item(shown + "    " + entry, () => SwitchProjectDirectory(entry)));
            }
        }
        if (!string.IsNullOrWhiteSpace(library.ProjectDirectory))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("当前：" + library.ProjectDirectory, () => { }));
        }
        menu.IsOpen = true;
    }

    internal bool SwitchProjectDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            NotifyStorage("目录不存在：" + path);
            return false;
        }
        return SetProjectDirectory(path);
    }

    internal void OpenModeDirectory()
    {
        try
        {
            if (library.ExportMode == ExportModes.Reaper)
            {
                var status = ReaperBridge.Detect(library);
                if (!status.Connected)
                {
                    string reason = ReaperRejectReason(status);
                    NotifyStorage(reason);
                    Status.Text = reason;
                    return;
                }
                var dir = status.MediaDirectory!;
                Directory.CreateDirectory(dir);
                OpenInExplorer($"\"{dir}\"");
                Status.Text = "已在文件资源管理器中打开 REAPER 工程媒体目录  " + dir;
                return;
            }
            if (!EnsureExportTarget()) return;
            var target = library.ExportMode == ExportModes.Project
                ? library.ProjectDirectory : ExportStorage.CurrentFixed(library)?.Path;
            if (string.IsNullOrWhiteSpace(target)) return;
            Directory.CreateDirectory(target);
            OpenInExplorer($"\"{target}\"");
            Status.Text = "已在文件资源管理器中打开" + (library.ExportMode == ExportModes.Project ? "项目目录  " : "固定存放位置  ") + target;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    // ---------- 固定存放模式设置 ----------
    void ShowFixedModeSettings()
    {
        if (exportJob != null) { Status.Text = "正在处理导出文件，请稍后再试"; return; }
        var panel = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        var dialog = MakeDialog("固定存放模式设置", 820, 740, panel);
        dialog.MinHeight = 620;

        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "固定存放模式", Foreground = Paint.Mint, FontSize = 17, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "拖出的 WAV 保存到「当前」位置；可添加多个固定位置。勾选的位置参与自动清理与「清理勾选位置」，清理交给本软件统一管理。",
            Foreground = Paint.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        });

        int initialDays = library.ExportRetentionDays <= 0 ? 30 : library.ExportRetentionDays;
        var autoCheck = new CheckBox
        {
            Content = "自动清理", IsChecked = library.AutoCleanExports, Foreground = Paint.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
        };
        var daysButton = new Button { Content = $"{initialDays} 天 ▾", Height = 28, MinWidth = 76, ToolTip = "点击切换自动清理天数：7 / 14 / 30 / 60 / 90 / 180 天" };
        var autoRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        autoRow.Children.Add(autoCheck);
        autoRow.Children.Add(daysButton);
        autoRow.Children.Add(new TextBlock
        {
            Text = "前未使用且未固定的文件（仅处理勾选的位置，下次启动时执行）",
            Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        });
        head.Children.Add(autoRow);

        var locHeader = new DockPanel { Margin = new Thickness(0, 14, 0, 6) };
        var addButton = DialogButton("添加位置…", () => { }, "选择新的固定存放位置", 92);
        DockPanel.SetDock(addButton, Dock.Right);
        locHeader.Children.Add(addButton);
        locHeader.Children.Add(new TextBlock { Text = "存放位置（勾选 = 参与自动清理，默认全选）", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(locHeader);
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);

        var locationList = new StackPanel();
        var locationScroll = new ScrollViewer
        {
            Content = locationList,
            Height = 208,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Themes.Ink("ListBg"),
            Padding = new Thickness(10, 4, 10, 4)
        };
        DockPanel.SetDock(locationScroll, Dock.Top);
        panel.Children.Add(locationScroll);

        var filesHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 6) };
        var fileSummary = new TextBlock { Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        filesHeader.Children.Add(new TextBlock { Text = "拖出文件（勾选位置）  ", Foreground = Paint.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        filesHeader.Children.Add(fileSummary);
        DockPanel.SetDock(filesHeader, Dock.Top);
        panel.Children.Add(filesHeader);

        var fileList = new StackPanel();
        var fileScroll = new ScrollViewer
        {
            Content = fileList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Themes.Ink("ListBg"),
            Padding = new Thickness(10, 6, 10, 6)
        };
        panel.Children.Add(fileScroll);

        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Remove(fileScroll);
        panel.Children.Add(actions);
        panel.Children.Add(fileScroll);

        var close = new Button { Content = "关闭", Width = 84, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        var cleanAllBtn = new Button { Content = "清理全部位置 ▾", MinWidth = 112, ToolTip = "只清理全部位置；可再选 7 天 / 30 天 / 全部" };
        var cleanCheckedBtn = new Button { Content = "清理勾选位置 ▾", MinWidth = 112, ToolTip = "只清理列表里勾选的位置；可再选 7 天 / 30 天 / 全部" };
        DockPanel.SetDock(close, Dock.Right);
        actions.Children.Add(close);
        actions.Children.Add(cleanCheckedBtn);
        actions.Children.Add(cleanAllBtn);
        actions.Children.Add(new TextBlock { Text = "仅清理已记录的拖出文件 · 固定项受保护", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });

        bool working = false;
        using var stop = new CancellationTokenSource();
        dialog.Closing += (_, e) =>
        {
            if (!working) return;
            e.Cancel = true;
            stop.Cancel();
        };
        async void RunStorage(Func<Task> action)
        {
            if (working) return;
            working = true;
            panel.IsEnabled = false;
            fileSummary.Text = "正在处理文件…";
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { fileSummary.Text = "处理失败  " + ex.Message; }
            finally
            {
                panel.IsEnabled = true;
                working = false;
                if (stop.IsCancellationRequested) dialog.Close();
            }
        }

        void ConfirmClean(bool allLocations, int days, bool all) => RunStorage(async () =>
        {
            var directories = allLocations ? ExportManager.ManagedDirectories(library) : ExportManager.CheckedDirectories(library);
            var entries = await Task.Run(() => ExportManager.ManagedFiles(exportStore, directories, stop.Token));
            stop.Token.ThrowIfCancellationRequested();
            fileSummary.Text = $"共 {entries.Count} 个已记录的拖出文件";
            var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, days));
            var targets = entries.Where(e => !e.Pinned && (all || ExportManager.LastUsed(e) < cutoff)).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show(dialog, "没有符合条件的拖出文件。", "清理拖出文件", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            long total = targets.Sum(e => e.Bytes);
            string scope = (allLocations ? "全部固定位置" : "勾选位置") + "中" +
                (all ? "所有未固定的拖出文件" : $"{(days > 0 ? days + " 天前" : "之前")}未使用的拖出文件");
            string warning = $"将清理{scope}，共 {targets.Count} 个文件，释放约 {ExportManager.FormatSize(total)}。\n\n" +
                "注意：如果某些 DAW 工程直接引用了这些 WAV（没有把媒体复制到工程目录），清理后这些工程会找不到音频。\n" +
                "已固定的文件不会删除，正被其他程序占用的文件会自动跳过。\n\n确定继续？";
            if (MessageBox.Show(dialog, warning, "清理拖出文件", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            var result = await Task.Run(() => ExportManager.DeleteSelected(exportStore, targets, stop.Token, entries.Count));
            Status.Text = $"已清理 {result.Deleted} 个拖出文件，跳过 {result.Locked} 个占用文件";
            await RefreshCore();
        });

        void AttachCleanMenu(Button button, bool allLocations)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top };
            foreach (var (label, days, all) in new[] { ("清理 7 天前", 7, false), ("清理 30 天前", 30, false), ("全部清理…", 0, true) })
            {
                int d = days;
                bool cleanAll = all;
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => ConfirmClean(allLocations, d, cleanAll);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }
        cleanCheckedBtn.Click += (_, _) => AttachCleanMenu(cleanCheckedBtn, false);
        cleanAllBtn.Click += (_, _) => AttachCleanMenu(cleanAllBtn, true);

        void RemoveLocation(ExportLocation location) => RunStorage(async () =>
        {
            var choice = MessageBox.Show(dialog,
                $"移除固定存放位置「{location.Name}」？\n\n{location.Path}\n\n" +
                "是：移除列表并清理文件夹（删除该目录中已记录的 WAV 拖出文件，固定项保留，占用中跳过）\n" +
                "否：仅移除列表（磁盘文件保留）\n取消：不操作",
                "移除存放位置", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (choice == MessageBoxResult.Cancel) { await RefreshCore(); return; }
            if (choice == MessageBoxResult.Yes)
            {
                var result = await Task.Run(() => ExportManager.Clean(exportStore, [location.Path], DateTime.UtcNow, true, stop.Token, managedOnly: true));
                Status.Text = $"已移除固定位置并清理 {result.Deleted} 个拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）" +
                    (result.Locked > 0 ? $"，跳过 {result.Locked} 个占用文件" : "");
                try
                {
                    if (Directory.Exists(location.Path) && !Directory.EnumerateFileSystemEntries(location.Path).Any())
                        Directory.Delete(location.Path);
                }
                catch { }
            }
            ExportStorage.RemoveFixed(library, location);
            SaveLibrary();
            UpdateModeUi();
            await RefreshCore();
        });

        void AddLocation()
        {
            var picked = PickStorageFolder(null, "选择固定存放位置");
            if (string.IsNullOrWhiteSpace(picked)) return;
            string full = ExportStorage.NormPath(picked);
            if (library.ExportLocations.Any(l => string.Equals(ExportStorage.NormPath(l.Path), full, StringComparison.OrdinalIgnoreCase)))
            {
                NotifyStorage("该目录已经在固定存放位置列表中。");
                return;
            }
            if (ExportStorage.FixedConflict(library, full) is { } conflict)
            {
                NotifyStorage(conflict);
                return;
            }
            ExportStorage.AddFixed(library, full);
            SaveLibrary();
            UpdateModeUi();
            Refresh();
        }
        addButton.Click += (_, _) => AddLocation();

        void Refresh() => RunStorage(RefreshCore);
        async Task RefreshCore()
        {
            var directories = ExportManager.CheckedDirectories(library);
            var all = ExportManager.ManagedDirectories(library);
            var indexed = await Task.Run(() => ExportManager.ManagedFiles(exportStore, all, stop.Token));
            stop.Token.ThrowIfCancellationRequested();
            var byDirectory = indexed.ToLookup(e => Path.GetDirectoryName(e.Path), StringComparer.OrdinalIgnoreCase);
            // managed locations
            locationList.Children.Clear();
            if (library.ExportLocations.Count == 0)
                locationList.Children.Add(new TextBlock
                {
                    Text = "还没有固定存放位置。点击右上角「添加位置…」选择目录；未设置前无法拖出 WAV。",
                    Foreground = Paint.Dim, FontSize = 13, Margin = new Thickness(2, 10, 0, 10), TextWrapping = TextWrapping.Wrap
                });
            foreach (var raw in library.ExportLocations.ToList())
            {
                var item = raw;
                bool current = string.Equals(library.CurrentExportLocation, item.Id, StringComparison.Ordinal);
                var group = byDirectory[Path.TrimEndingDirectorySeparator(item.Path)];
                int count = group.Count();
                long bytes = group.Sum(e => e.Bytes);

                var row = new Border { BorderBrush = Themes.Ink("ButtonBg"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 7, 2, 7) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var check = new CheckBox
                {
                    IsChecked = item.AutoClean,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 10, 0),
                    ToolTip = "勾选：参与自动清理与清理勾选位置"
                };
                check.Click += (_, _) =>
                {
                    item.AutoClean = check.IsChecked == true;
                    SaveLibrary();
                    Refresh();
                };
                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = item.Name + (current ? "   · 当前" : ""),
                    Foreground = current ? Paint.Mint : Paint.White,
                    FontSize = 13,
                    FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                    ToolTip = item.Path
                });
                info.Children.Add(new TextBlock { Text = item.Path, Foreground = Paint.Dim, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Path });
                info.Children.Add(new TextBlock { Text = $"{count} 个 WAV · {ExportManager.FormatSize(bytes)}" + (item.AutoClean ? "" : " · 不参与自动清理"), Foreground = Paint.Dim, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                Button RowButton(string text, Action action, string? tip = null, bool enabled = true)
                {
                    var b = new Button { Content = text, Height = 26, MinWidth = 46, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(5, 0, 0, 0), FontSize = 12, IsEnabled = enabled };
                    if (tip != null) b.ToolTip = tip;
                    b.Click += (_, _) => action();
                    return b;
                }
                buttons.Children.Add(RowButton(current ? "当前" : "设为当前", () =>
                {
                    library.CurrentExportLocation = item.Id;
                    SaveLibrary();
                    UpdateModeUi();
                    Refresh();
                    Status.Text = "当前固定存放位置  " + item.Path;
                }, enabled: !current));
                buttons.Children.Add(RowButton("打开", () =>
                {
                    try
                    {
                        if (!Directory.Exists(item.Path)) { NotifyStorage("目录不存在：" + item.Path); return; }
                        OpenInExplorer($"\"{item.Path}\"");
                    }
                    catch (Exception ex) { Status.Text = ex.Message; }
                }));
                buttons.Children.Add(RowButton("改名", () =>
                {
                    var name = PromptText("重命名固定存放位置", "位置名称：", item.Name);
                    if (name == null) return;
                    item.Name = name;
                    SaveLibrary();
                    UpdateModeUi();
                    Refresh();
                }));
                buttons.Children.Add(RowButton("移除…", () => RemoveLocation(item), "移除列表并可选清理文件夹", true));
                Grid.SetColumn(check, 0);
                Grid.SetColumn(info, 1);
                Grid.SetColumn(buttons, 2);
                grid.Children.Add(check);
                grid.Children.Add(info);
                grid.Children.Add(buttons);
                row.Child = grid;
                locationList.Children.Add(row);
            }

            // file list for checked locations
            var enabled = directories.Select(d => Path.TrimEndingDirectorySeparator(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var entries = indexed.Where(e => enabled.Contains(Path.GetDirectoryName(e.Path)!)).ToList();
            long total = entries.Sum(e => e.Bytes);
            fileSummary.Text = $"共 {entries.Count} 个 WAV · {ExportManager.FormatSize(total)}";
            fileList.Children.Clear();
            if (entries.Count == 0)
            {
                fileList.Children.Add(new TextBlock { Text = "勾选的位置中还没有 WAV 文件。", Foreground = Paint.Dim, FontSize = 13, Margin = new Thickness(2, 12, 0, 0) });
                return;
            }
            int shown = 0;
            foreach (var raw in entries.Take(ExportManager.MaxListed))
            {
                if (++shown % 16 == 0) await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                stop.Token.ThrowIfCancellationRequested();
                var entry = raw;
                var row = new Border { BorderBrush = Themes.Ink("ButtonBg"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 7, 2, 7) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = Path.GetFileName(entry.Path), Foreground = Paint.White, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = entry.Path });
                stack.Children.Add(new TextBlock
                {
                    Text = $"{ExportManager.FormatSize(entry.Bytes)} · {Path.GetDirectoryName(entry.Path)} · 最近使用 {ExportManager.LastUsed(entry).ToLocalTime():yyyy-MM-dd HH:mm}" + (entry.Pinned ? " · 已固定" : ""),
                    Foreground = Paint.Dim, FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
                });
                var pin = new Button { Content = entry.Pinned ? "取消固定" : "固定", Height = 26, MinWidth = 70, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12 };
                pin.Click += (_, _) => RunStorage(async () =>
                {
                    entry.Pinned = !entry.Pinned;
                    try { await Task.Run(() => ExportManager.Save(exportStore)); }
                    catch { entry.Pinned = !entry.Pinned; throw; }
                    await RefreshCore();
                });
                Grid.SetColumn(pin, 1);
                grid.Children.Add(stack);
                grid.Children.Add(pin);
                row.Child = grid;
                fileList.Children.Add(row);
            }
            if (entries.Count > ExportManager.MaxListed)
                fileList.Children.Add(new TextBlock
                {
                    Text = $"仅显示最近 {ExportManager.MaxListed} 个，共 {entries.Count} 个；统计和清理不受显示限制。",
                    Foreground = Paint.Dim, FontSize = 12, Margin = new Thickness(2, 8, 0, 0)
                });
        }

        autoCheck.Click += (_, _) => { library.AutoCleanExports = autoCheck.IsChecked == true; SaveLibrary(); };
        daysButton.Click += (_, _) =>
        {
            int[] presets = [7, 14, 30, 60, 90, 180];
            int current = library.ExportRetentionDays;
            int index = Array.IndexOf(presets, current);
            int next = presets[(index + 1 + presets.Length) % presets.Length];
            library.ExportRetentionDays = next;
            SaveLibrary();
            daysButton.Content = $"{next} 天 ▾";
            Refresh();
        };

        dialog.Loaded += (_, _) => Refresh();
        managingExports = true;
        try { dialog.ShowDialog(); }
        finally { managingExports = false; }
    }

    // ---------- 项目模式设置 ----------
    void ShowProjectModeSettings()
    {
        var panel = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        var dialog = MakeDialog("项目模式设置", 760, 600, panel);
        dialog.MinHeight = 520;

        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "项目模式", Foreground = Paint.Mint, FontSize = 17, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "自由存放：随时在底部状态栏切换当前项目目录，也可展开最近使用记录快速切换。目录由你手动管理，不参与自动清理，也不会写入固定存放位置（目录重叠会被拦截）。",
            Foreground = Paint.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        });
        var historyList = new StackPanel();
        var currentText = new TextBlock { Foreground = Paint.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        head.Children.Add(currentText);
        var currentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var choose = DialogButton("选择目录…", () =>
        {
            var picked = PickStorageFolder(library.ProjectDirectory ?? library.ProjectHistory.FirstOrDefault(Directory.Exists), "选择项目存放目录");
            if (!string.IsNullOrWhiteSpace(picked) && SetProjectDirectory(picked)) Refresh();
        }, "选择当前项目目录", 92);
        var open = DialogButton("打开目录", () =>
        {
            if (string.IsNullOrWhiteSpace(library.ProjectDirectory) || !Directory.Exists(library.ProjectDirectory))
            {
                NotifyStorage("当前项目目录不存在或未设置。");
                return;
            }
            try { OpenInExplorer($"\"{library.ProjectDirectory}\""); } catch (Exception ex) { Status.Text = ex.Message; }
        }, null, 86);
        var clear = DialogButton("清空当前目录", () =>
        {
            library.ProjectDirectory = null;
            SaveLibrary();
            UpdateModeUi();
            Refresh();
        }, "取消当前项目目录（不出现在历史选择里）", 104);
        currentRow.Children.Add(choose);
        currentRow.Children.Add(open);
        currentRow.Children.Add(clear);
        head.Children.Add(currentRow);

        var historyHeader = new DockPanel { Margin = new Thickness(0, 16, 0, 6) };
        var clearHistory = DialogButton("清空历史", () =>
        {
            library.ProjectHistory.Clear();
            SaveLibrary();
            UpdateModeUi();
            Refresh();
        }, "清空最近目录历史", 84);
        DockPanel.SetDock(clearHistory, Dock.Right);
        historyHeader.Children.Add(clearHistory);
        historyHeader.Children.Add(new TextBlock { Text = "最近存放位置", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        DockPanel.SetDock(historyHeader, Dock.Top);
        panel.Children.Add(historyHeader);

        var scroll = new ScrollViewer
        {
            Content = historyList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Themes.Ink("ListBg"),
            Padding = new Thickness(10, 4, 10, 4)
        };
        panel.Children.Add(scroll);

        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Remove(scroll);
        panel.Children.Add(actions);
        panel.Children.Add(scroll);
        var close = new Button { Content = "关闭", Width = 84, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        DockPanel.SetDock(close, Dock.Right);
        actions.Children.Add(close);
        actions.Children.Add(new TextBlock { Text = "底部状态栏可随时切换当前项目目录", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });

        void Refresh()
        {
            currentText.Text = string.IsNullOrWhiteSpace(library.ProjectDirectory)
                ? "当前项目目录：未设置（拖出前会提醒选择）"
                : "当前项目目录：" + library.ProjectDirectory;
            historyList.Children.Clear();
            if (library.ProjectHistory.Count == 0)
            {
                historyList.Children.Add(new TextBlock { Text = "还没有最近存放位置；选择目录后会记录在这里。", Foreground = Paint.Dim, FontSize = 13, Margin = new Thickness(2, 12, 0, 0) });
                return;
            }
            foreach (var raw in library.ProjectHistory.ToList())
            {
                var path = raw;
                bool current = string.Equals(path, library.ProjectDirectory, StringComparison.OrdinalIgnoreCase);
                var row = new Border { BorderBrush = Themes.Ink("ButtonBg"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 7, 2, 7) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = ShortDirName(path) + (current ? "   · 当前" : ""), Foreground = current ? Paint.Mint : Paint.White, FontSize = 13 });
                info.Children.Add(new TextBlock { Text = path + (Directory.Exists(path) ? "" : "（已不存在）"), Foreground = Paint.Dim, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path });
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                Button RowButton(string text, Action action, bool enabled = true)
                {
                    var b = new Button { Content = text, Height = 26, MinWidth = 46, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(5, 0, 0, 0), FontSize = 12, IsEnabled = enabled };
                    b.Click += (_, _) => action();
                    return b;
                }
                buttons.Children.Add(RowButton(current ? "当前" : "设为当前", () => { if (SwitchProjectDirectory(path)) Refresh(); }, !current));
                buttons.Children.Add(RowButton("打开", () =>
                {
                    try
                    {
                        if (!Directory.Exists(path)) { NotifyStorage("目录不存在：" + path); return; }
                        OpenInExplorer($"\"{path}\"");
                    }
                    catch (Exception ex) { Status.Text = ex.Message; }
                }));
                buttons.Children.Add(RowButton("移除记录", () =>
                {
                    library.ProjectHistory.Remove(path);
                    SaveLibrary();
                    UpdateModeUi();
                    Refresh();
                }));
                Grid.SetColumn(info, 0);
                Grid.SetColumn(buttons, 1);
                grid.Children.Add(info);
                grid.Children.Add(buttons);
                row.Child = grid;
                historyList.Children.Add(row);
            }
        }

        Refresh();
        dialog.ShowDialog();
    }

    // ---------- REAPER 模式设置 ----------
    void ShowReaperModeSettings()
    {
        var panel = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        var dialog = MakeDialog("REAPER 模式设置", 760, 640, panel);
        dialog.MinHeight = 560;

        var statusTitle = new TextBlock { Text = "正在检测…", Foreground = Paint.Mint, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var detail = new TextBlock { Foreground = Paint.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 10, 0, 0) };
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "REAPER 模式", Foreground = Paint.Mint, FontSize = 17, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "桥接脚本读取 REAPER 当前活动工程与媒体目录，拖出时把 WAV 直接写入该工程的媒体目录（如工程设置的 Media 文件夹），由 REAPER 管理；工程目录里不再使用的素材请用 REAPER 自带的「文件 → 清理当前工程目录」。",
            Foreground = Paint.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        });
        head.Children.Add(new TextBlock { Text = "连接状态", Foreground = Paint.Dim, FontSize = 12, Margin = new Thickness(0, 14, 0, 0) });
        head.Children.Add(statusTitle);
        head.Children.Add(detail);
        head.Children.Add(new TextBlock
        {
            Text = "安装或更新桥接脚本后请重启 REAPER。未检测到 REAPER、桥接未生效或当前工程未保存时，REAPER 模式会提示原因并拒绝拖出。",
            Foreground = Paint.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
        });
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);

        void RefreshReaper()
        {
            var status = ReaperBridge.Detect(library);
            statusTitle.Text = status.Connected ? "已连接：" + status.Active!.DisplayName : status.Message;
            statusTitle.Foreground = status.Connected ? Paint.Mint : Paint.Amber;
            var lines = new List<string>();
            if (status.Active != null)
            {
                lines.Add("当前活动工程：" + (status.Active.Saved ? status.Active.Path : "（尚未保存）"));
                lines.Add("工程媒体目录：" + (string.IsNullOrWhiteSpace(status.Active.MediaDirectory) ? "—" : status.Active.MediaDirectory));
            }
            if (status.State != null && status.Fresh)
                lines.Add("桥接心跳：" + DateTimeOffset.FromUnixTimeSeconds((long)status.State.Time).LocalDateTime.ToString("HH:mm:ss"));
            lines.Add("REAPER 资源目录：" + (status.ResourceDir ?? "未找到（请手动选择）"));
            lines.Add("桥接脚本：" + (status.Installed ? "已安装" : "未安装"));
            var others = (status.State?.Projects ?? []).Where(p => p != status.Active).ToList();
            if (others.Count > 0)
                lines.Add("其他打开的工程：" + string.Join("、", others.Select(p => p.DisplayName + (p.Saved ? "" : "（未保存）"))));
            detail.Text = string.Join("\n", lines);
        }

        void InstallBridge()
        {
            string? dir = ReaperBridge.FindResourceDir(library.ReaperResourceDir);
            if (dir == null)
            {
                dir = PickStorageFolder(null, "选择 REAPER 资源目录");
                if (string.IsNullOrWhiteSpace(dir)) return;
                dir = ExportStorage.NormPath(dir);
                if (!Directory.Exists(dir))
                {
                    MessageBox.Show(dialog, "目录不存在：" + dir, "安装 REAPER 桥接", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                library.ReaperResourceDir = dir;
                SaveLibrary();
            }
            string scripts = Path.Combine(dir, "Scripts");
            string prompt = $"将把 REAPER 桥接脚本安装到：\n{scripts}\n\n写入 {ReaperBridge.BridgeFileName}，并在 __startup.lua 追加带标记的启动项（不覆盖已有内容）。\n安装或更新后请重启 REAPER，再点击「检测 REAPER」。\n\n继续安装？";
            if (MessageBox.Show(dialog, prompt, "安装 REAPER 桥接", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            try
            {
                var path = ReaperBridge.Install(dir);
                Status.Text = "REAPER 桥接已安装，请重启 REAPER  " + path;
                RefreshReaper();
                UpdateModeUi();
                MessageBox.Show(dialog, "已安装。请重启 REAPER 后点击「检测 REAPER」。", "安装 REAPER 桥接", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(dialog, "安装失败：" + ex.Message, "安装 REAPER 桥接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void ChooseResourceDir()
        {
            var picked = PickStorageFolder(library.ReaperResourceDir ?? ReaperBridge.FindResourceDir(null), "选择 REAPER 资源目录（含 Scripts 或 reaper.ini）");
            if (string.IsNullOrWhiteSpace(picked)) return;
            library.ReaperResourceDir = ExportStorage.NormPath(picked);
            SaveLibrary();
            RefreshReaper();
        }

        void OpenMediaDir()
        {
            var status = ReaperBridge.Detect(library);
            if (!status.Connected)
            {
                MessageBox.Show(dialog, ReaperRejectReason(status), "打开 REAPER 媒体目录", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                Directory.CreateDirectory(status.MediaDirectory!);
                OpenInExplorer($"\"{status.MediaDirectory}\"");
            }
            catch (Exception ex) { Status.Text = ex.Message; }
        }

        DialogButton("完整说明", () => MessageBox.Show(dialog,
            "工作方式：桥接脚本每隔约 0.5 秒把打开的 REAPER 工程、活动工程和媒体目录写入本机文件；\n" +
            "拖出前按当前活动工程定位媒体目录并直接写入 WAV，拖出后再次核对实际接收的工程。\n\n" +
            "如果拖到了另一个工程标签页：\n" +
            "· REAPER 已自动复制到目标工程媒体目录时，原工程中的预放副本会被清理；\n" +
            "· 未自动复制时保留文件，避免接收工程缺少素材。\n\n" +
            "安装位置：REAPER 资源目录的 Scripts 文件夹（cyek_reaper_bridge.lua + __startup.lua 启动项）。\n" +
            "清理工程目录中的废弃素材请使用 REAPER 的「文件 → 清理当前工程目录」。",
            "REAPER 模式说明", MessageBoxButton.OK, MessageBoxImage.Information), null, 82);

        var testButton = DialogButton("检测 REAPER", () =>
        {
            var status = ReaperBridge.Detect(library);
            Status.Text = "REAPER 检测  " + status.Message;
            RefreshReaper();
            RefreshModeIndicator();
        }, "立即重新检测 REAPER 与当前工程", 92);
        var installButton = DialogButton("安装/更新桥接脚本…", InstallBridge, "写入 Scripts/cyek_reaper_bridge.lua 与 __startup.lua 启动项", 130);
        var resourceButton = DialogButton("更改资源目录…", ChooseResourceDir, null, 100);
        var openButton = DialogButton("打开媒体目录", OpenMediaDir, null, 92);

        var actions = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Remove(head);
        panel.Children.Add(actions);
        panel.Children.Add(head);
        var close = new Button { Content = "关闭", Width = 84, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        DockPanel.SetDock(close, Dock.Right);
        actions.Children.Add(close);
        var reaperButtons = new StackPanel { Orientation = Orientation.Horizontal };
        reaperButtons.Children.Add(testButton);
        reaperButtons.Children.Add(installButton);
        reaperButtons.Children.Add(resourceButton);
        reaperButtons.Children.Add(openButton);
        actions.Children.Add(reaperButtons);

        RefreshReaper();
        dialog.ShowDialog();
    }
}
