using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CYEKSoundFactory;

public sealed class ExportEntry
{
    public string Path { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Kind { get; set; } = "";
    public double Seconds { get; set; }
    public long Bytes { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime LastUsedUtc { get; set; }
    public bool Pinned { get; set; }
}

public sealed class ExportStore
{
    public List<ExportEntry> Items { get; set; } = [];
}

public sealed record ExportCleanResult(int Deleted, long FreedBytes, int Locked, int Kept);

public static class ExportManager
{
    public const int MaxListed = 200;

    public static string Hash(Clip clip)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> head = stackalloc byte[8];
        BitConverter.TryWriteBytes(head[..4], clip.Rate);
        BitConverter.TryWriteBytes(head[4..], clip.Channels);
        hash.AppendData(head);
        hash.AppendData(MemoryMarshal.AsBytes(clip.Data.AsSpan()));
        return Convert.ToHexString(hash.GetHashAndReset().AsSpan(0, 4)).ToLowerInvariant();
    }

    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name[..Math.Min(80, name.Length)].Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var clean = new string(chars).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Sample" : clean;
    }

    public static string FileName(Clip clip, bool rack, string hash) =>
        $"{SafeName(clip.Name)}_{(rack ? "FX" : "Clip")}_{hash}.wav";

    public static long ExpectedBytes(Clip clip)
    {
        long data = (long)clip.Data.Length * 3;
        return 44 + data + (data & 1);
    }

    public static ExportStore Load()
    {
        var store = Library.Load<ExportStore>("exports.json");
        store.Items ??= [];
        return store;
    }

    public static void Save(ExportStore store) => Library.Store("exports.json", store);

    public static List<string> ManagedDirectories(Library library)
    {
        var dirs = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string full;
            try { full = Path.GetFullPath(value); } catch { return; }
            if (!dirs.Contains(full, StringComparer.OrdinalIgnoreCase)) dirs.Add(full);
        }
        Add(library.ExportDirectory);
        Add(Library.Renders);
        return dirs;
    }

    public static DateTime LastUsed(ExportEntry entry) =>
        entry.LastUsedUtc == default ? entry.CreatedUtc : entry.LastUsedUtc;

    public static List<ExportEntry> Sync(ExportStore store, IEnumerable<string> directories, bool save = true)
    {
        store.Items ??= [];
        bool changed = false;
        var known = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in store.Items)
        {
            if (string.IsNullOrWhiteSpace(entry.Path)) continue;
            try { entry.Path = Path.GetFullPath(entry.Path); } catch { continue; }
            known[entry.Path] = entry;
        }
        var result = new List<ExportEntry>();
        foreach (var raw in directories)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string dir;
            try { dir = Path.GetFullPath(raw); } catch { continue; }
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.wav"); } catch { continue; }
            foreach (var file in files)
            {
                string full;
                FileInfo info;
                try
                {
                    full = Path.GetFullPath(file);
                    info = new FileInfo(full);
                    if (!info.Exists) continue;
                }
                catch { continue; }
                if (!known.TryGetValue(full, out var entry))
                {
                    entry = new ExportEntry
                    {
                        Path = full,
                        CreatedUtc = info.CreationTimeUtc,
                        LastUsedUtc = info.LastWriteTimeUtc,
                        Bytes = info.Length
                    };
                    store.Items.Add(entry);
                    known[full] = entry;
                    changed = true;
                }
                else
                {
                    if (entry.Bytes != info.Length) { entry.Bytes = info.Length; changed = true; }
                    if (entry.CreatedUtc == default) { entry.CreatedUtc = info.CreationTimeUtc; changed = true; }
                    if (entry.LastUsedUtc == default) { entry.LastUsedUtc = info.LastWriteTimeUtc; changed = true; }
                }
                result.Add(entry);
            }
        }
        int removed = store.Items.RemoveAll(e => string.IsNullOrWhiteSpace(e.Path) || !File.Exists(e.Path));
        if (removed > 0) changed = true;
        if (save && changed) Save(store);
        return result.OrderByDescending(LastUsed).ThenBy(e => Path.GetFileName(e.Path), StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ExportEntry? FindReusable(ExportStore store, string directory, string hash, long bytes)
    {
        if (hash.Length == 0) return null;
        string dir;
        try { dir = Path.GetFullPath(directory); } catch { return null; }
        foreach (var entry in store.Items)
        {
            if (entry.Hash != hash) continue;
            string? parent;
            try { parent = Path.GetDirectoryName(entry.Path); } catch { continue; }
            if (!string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var info = new FileInfo(entry.Path);
                if (info.Exists && info.Length == bytes) return entry;
            }
            catch { }
        }
        return null;
    }

    public static void Record(ExportStore store, string path, Clip clip, bool rack, string hash, DateTime nowUtc)
    {
        path = Path.GetFullPath(path);
        var entry = store.Items.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            entry = new ExportEntry { Path = path, CreatedUtc = nowUtc };
            store.Items.Add(entry);
        }
        entry.Hash = hash;
        entry.Kind = rack ? "FX" : "Clip";
        entry.Seconds = clip.Seconds;
        try { entry.Bytes = new FileInfo(path).Length; } catch { }
        entry.LastUsedUtc = nowUtc;
        Save(store);
    }

    public static void Remove(ExportStore store, string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { return; }
        int removed = store.Items.RemoveAll(e => string.Equals(e.Path, full, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) Save(store);
    }

    public static void WriteClip(string path, Clip clip)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp.wav";
        try
        {
            SoundFile.Write(temp, clip);
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static ExportCleanResult Clean(ExportStore store, IEnumerable<string> directories, DateTime cutoffUtc, bool all)
    {
        var entries = Sync(store, directories, save: false);
        int deleted = 0, locked = 0, kept = 0;
        long freed = 0;
        bool changed = false;
        foreach (var entry in entries.ToList())
        {
            if (entry.Pinned) { kept++; continue; }
            if (!all && LastUsed(entry) >= cutoffUtc) { kept++; continue; }
            try
            {
                if (!File.Exists(entry.Path)) continue;
                long bytes = new FileInfo(entry.Path).Length;
                File.Delete(entry.Path);
                deleted++;
                freed += bytes;
                if (store.Items.Remove(entry)) changed = true;
            }
            catch (IOException) { locked++; kept++; }
            catch (UnauthorizedAccessException) { locked++; kept++; }
        }
        if (changed) Save(store);
        return new ExportCleanResult(deleted, freed, locked, kept);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.00} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0.0} MB";
        if (bytes >= 1L << 10) return $"{bytes / 1024d:0.0} KB";
        return $"{bytes} B";
    }
}

public partial class MainWindow
{
    ExportStore exportStore = ExportManager.Load();
    internal Func<string?, string?>? exportDirectoryPicker = null;
    internal Action<string>? exportNotice = null;
    internal string? lastExportPath;
    internal bool lastExportExisted;
    bool internalDrop;

    string? AskExportDirectory(string? reminder)
    {
        if (!string.IsNullOrWhiteSpace(reminder))
        {
            if (exportNotice != null) exportNotice(reminder);
            else MessageBox.Show(this, reminder + "\n\n请选择拖出 WAV 的保存目录，之后可在「设置 → 拖出目录…」中修改。",
                "选择拖出目录", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        string? picked;
        if (exportDirectoryPicker != null) picked = exportDirectoryPicker(library.ExportDirectory);
        else
        {
            var dialog = new OpenFolderDialog { Title = "选择拖出 WAV 的保存目录", Multiselect = false };
            if (!string.IsNullOrWhiteSpace(library.ExportDirectory) && Directory.Exists(library.ExportDirectory))
                dialog.InitialDirectory = library.ExportDirectory;
            if (dialog.ShowDialog(this) != true) return null;
            picked = dialog.FolderName;
        }
        if (string.IsNullOrWhiteSpace(picked)) return null;
        try { picked = Path.GetFullPath(picked); } catch { }
        library.ExportDirectory = picked;
        SaveLibrary();
        Status.Text = "拖出目录  " + picked;
        return picked;
    }

    bool EnsureExportDirectory()
    {
        if (!string.IsNullOrWhiteSpace(library.ExportDirectory) && Directory.Exists(library.ExportDirectory)) return true;
        bool missing = !string.IsNullOrWhiteSpace(library.ExportDirectory);
        string? picked = AskExportDirectory(missing
            ? "之前设置的拖出目录已不存在，请重新选择保存拖出 WAV 的目录。"
            : "还没有设置拖出 WAV 的保存目录。");
        if (picked != null) return true;
        Status.Text = "未设置拖出目录，无法拖出 WAV。可在「设置 → 拖出目录…」中选择。";
        return false;
    }

    void ChooseExportDirectory()
    {
        var picked = AskExportDirectory(null);
        if (picked == null && string.IsNullOrWhiteSpace(library.ExportDirectory))
            Status.Text = "尚未选择拖出目录，拖出 WAV 前需要先选择保存目录。";
    }

    void OpenExportDirectory()
    {
        if (!EnsureExportDirectory()) return;
        var dir = library.ExportDirectory!;
        try
        {
            Directory.CreateDirectory(dir);
            OpenInExplorer($"\"{dir}\"");
            Status.Text = "已在文件资源管理器中打开拖出目录  " + dir;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    static string SaveFilename(Clip clip, bool rack) =>
        $"{ExportManager.SafeName(clip.Name)}_{(rack ? "FX" : "Clip")}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.wav";

    public DataObject ExportForDrag(Clip clip, bool rack)
    {
        if (string.IsNullOrWhiteSpace(library.ExportDirectory) || !Directory.Exists(library.ExportDirectory))
            throw new InvalidOperationException("请先在「设置 → 拖出目录…」中选择拖出目录。");
        string directory = Path.GetFullPath(library.ExportDirectory);
        Directory.CreateDirectory(directory);
        string hash = ExportManager.Hash(clip);
        long expected = ExportManager.ExpectedBytes(clip);
        var reusable = ExportManager.FindReusable(exportStore, directory, hash, expected);
        string path;
        bool existed;
        if (reusable != null)
        {
            path = reusable.Path;
            existed = true;
        }
        else
        {
            string candidate = Path.Combine(directory, ExportManager.FileName(clip, rack, hash));
            existed = File.Exists(candidate) && new FileInfo(candidate).Length == expected;
            if (!existed) ExportManager.WriteClip(candidate, clip);
            path = candidate;
        }
        ExportManager.Record(exportStore, path, clip, rack, hash, DateTime.UtcNow);
        lastExportPath = path;
        lastExportExisted = existed;
        return new DataObject(DataFormats.FileDrop, new[] { path });
    }

    void FinishDrag(bool dropped)
    {
        var path = lastExportPath;
        bool existed = lastExportExisted;
        lastExportPath = null;
        lastExportExisted = false;
        if (dropped || path == null || existed) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { return; }
        ExportManager.Remove(exportStore, path);
    }

    ExportCleanResult CleanExportsNow(int days, bool all)
    {
        var directories = ExportManager.ManagedDirectories(library);
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, days));
        var result = ExportManager.Clean(exportStore, directories, cutoff, all);
        if (result.Deleted > 0 || result.Locked > 0)
            Status.Text = $"已清理 {result.Deleted} 个拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）" +
                (result.Locked > 0 ? $"，跳过 {result.Locked} 个占用文件" : "");
        return result;
    }

    void RunAutoCleanExports()
    {
        if (!library.AutoCleanExports) return;
        int days = Math.Clamp(library.ExportRetentionDays <= 0 ? 30 : library.ExportRetentionDays, 1, 3650);
        var result = ExportManager.Clean(exportStore, ExportManager.ManagedDirectories(library), DateTime.UtcNow.AddDays(-days), false);
        if (result.Deleted > 0)
            Status.Text = $"已自动清理 {result.Deleted} 个过期拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）";
    }

    void ShowExportManager()
    {
        var panel = new DockPanel { Margin = new Thickness(26, 20, 26, 22) };
        var dialog = new Window
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Width = 700,
            Height = 660,
            MinHeight = 560,
            Title = "拖出文件管理",
            Background = Paint.Color("#1B1F28"),
            Foreground = Paint.White,
            Content = panel,
            ShowInTaskbar = false,
            FontFamily = FontFamily,
            FontSize = 14
        };

        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "拖出文件管理", Foreground = Paint.Mint, FontSize = 17, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "拖出的 WAV 按内容哈希命名，相同结果复用同一文件；可在此查看占用、固定重要文件或清理过期文件。",
            Foreground = Paint.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        });

        var dirText = new TextBlock { Foreground = Paint.White, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) };
        var summary = new TextBlock { Foreground = Paint.Dim, FontSize = 12, Margin = new Thickness(0, 2, 0, 10) };
        var changeDir = new Button { Content = "更改目录…", Height = 28, MinWidth = 88 };
        var openDir = new Button { Content = "打开目录", Height = 28, MinWidth = 82, Margin = new Thickness(6, 0, 0, 0) };
        var dirHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(openDir, Dock.Right);
        DockPanel.SetDock(changeDir, Dock.Right);
        dirHeader.Children.Add(openDir);
        dirHeader.Children.Add(changeDir);
        dirHeader.Children.Add(new TextBlock { Text = "拖出目录", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(dirHeader);
        head.Children.Add(dirText);

        int initialDays = library.ExportRetentionDays <= 0 ? 30 : library.ExportRetentionDays;
        var autoCheck = new CheckBox
        {
            Content = "自动清理", IsChecked = library.AutoCleanExports, Foreground = Paint.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
        };
        var daysButton = new Button { Content = $"{initialDays} 天 ▾", Height = 28, MinWidth = 76, ToolTip = "点击切换自动清理天数：7 / 14 / 30 / 60 / 90 / 180 天" };
        var autoRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        autoRow.Children.Add(autoCheck);
        autoRow.Children.Add(daysButton);
        autoRow.Children.Add(new TextBlock { Text = "前未使用且未固定的文件（下次启动时执行）", Foreground = Paint.Dim, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) });
        head.Children.Add(summary);
        head.Children.Add(autoRow);
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);

        var fileList = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = fileList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Paint.Color("#151922"),
            Padding = new Thickness(10, 6, 10, 6)
        };
        panel.Children.Add(scroll);

        void Refresh()
        {
            var directories = ExportManager.ManagedDirectories(library);
            var entries = ExportManager.Sync(exportStore, directories);
            long total = entries.Sum(e => e.Bytes);
            dirText.Text = string.IsNullOrWhiteSpace(library.ExportDirectory)
                ? "未设置（拖出前会先提醒选择）"
                : library.ExportDirectory!;
            if (Directory.Exists(Library.Renders) &&
                !string.Equals(Path.GetFullPath(Library.Renders), library.ExportDirectory, StringComparison.OrdinalIgnoreCase))
                dirText.Text += "\n同时管理旧版拖出目录：" + Library.Renders;
            var last = entries.Count > 0 ? ExportManager.LastUsed(entries.MaxBy(ExportManager.LastUsed)!).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
            summary.Text = $"共 {entries.Count} 个 WAV · {ExportManager.FormatSize(total)} · 最近使用 {last}";
            fileList.Children.Clear();
            if (entries.Count == 0)
            {
                fileList.Children.Add(new TextBlock { Text = "拖出目录中还没有 WAV 文件。", Foreground = Paint.Dim, FontSize = 13, Margin = new Thickness(2, 12, 0, 0) });
                return;
            }
            foreach (var entry in entries.Take(ExportManager.MaxListed))
            {
                var item = entry;
                var row = new Border { BorderBrush = Paint.Color("#2A303B"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 8, 2, 8) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = Path.GetFileName(item.Path), Foreground = Paint.White, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Path });
                stack.Children.Add(new TextBlock
                {
                    Text = $"{ExportManager.FormatSize(item.Bytes)} · 生成 {item.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · 最近使用 {ExportManager.LastUsed(item).ToLocalTime():yyyy-MM-dd HH:mm}" + (item.Pinned ? " · 已固定" : ""),
                    Foreground = Paint.Dim, FontSize = 12, Margin = new Thickness(0, 3, 0, 0)
                });
                var pin = new Button { Content = item.Pinned ? "取消固定" : "固定", Height = 28, MinWidth = 78, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                pin.Click += (_, _) => { item.Pinned = !item.Pinned; ExportManager.Save(exportStore); Refresh(); };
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

        changeDir.Click += (_, _) => { ChooseExportDirectory(); Refresh(); };
        openDir.Click += (_, _) =>
        {
            if (!EnsureExportDirectory()) return;
            var dir = library.ExportDirectory!;
            try
            {
                Directory.CreateDirectory(dir);
                OpenInExplorer($"\"{dir}\"");
                Status.Text = "已在文件资源管理器中打开拖出目录  " + dir;
            }
            catch (Exception ex) { Status.Text = ex.Message; }
        };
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

        void ConfirmClean(int days, bool all)
        {
            var directories = ExportManager.ManagedDirectories(library);
            var entries = ExportManager.Sync(exportStore, directories);
            var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, days));
            var targets = entries.Where(e => !e.Pinned && (all || ExportManager.LastUsed(e) < cutoff)).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show(dialog, "没有符合条件的拖出文件。", "清理拖出文件", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            long total = targets.Sum(e => e.Bytes);
            string scope = all ? "所有未固定的拖出文件" : $"{(days > 0 ? days + " 天前" : "之前")}未使用的拖出文件";
            string warning = $"将清理{scope}，共 {targets.Count} 个文件，释放约 {ExportManager.FormatSize(total)}。\n\n" +
                "注意：如果某些 DAW 工程直接引用了这些 WAV（没有把媒体复制到工程目录），清理后这些工程会找不到音频。\n" +
                "已固定的文件不会删除，正被其他程序占用的文件会自动跳过。\n\n确定继续？";
            if (MessageBox.Show(dialog, warning, "清理拖出文件", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            CleanExportsNow(days, all);
            Refresh();
        }

        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = "关闭", Width = 84, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        var cleanAll = new Button { Content = "全部清理…", MinWidth = 92, ToolTip = "清理所有未固定的拖出文件（会再次确认）" };
        cleanAll.Click += (_, _) => ConfirmClean(0, true);
        var clean30 = new Button { Content = "清理 30 天前", MinWidth = 102 };
        clean30.Click += (_, _) => ConfirmClean(30, false);
        var clean7 = new Button { Content = "清理 7 天前", MinWidth = 96 };
        clean7.Click += (_, _) => ConfirmClean(7, false);
        DockPanel.SetDock(close, Dock.Right);
        actions.Children.Add(close);
        actions.Children.Add(clean7);
        actions.Children.Add(clean30);
        actions.Children.Add(cleanAll);
        actions.Children.Add(new TextBlock { Text = "固定项受保护 · 占用中自动跳过", Foreground = Paint.Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Remove(scroll);
        panel.Children.Add(actions);
        panel.Children.Add(scroll);

        Refresh();
        dialog.ShowDialog();
    }
}
