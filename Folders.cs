using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

// Effective tree: real folders keep their disk hierarchy unless FolderParents
// redirects them, and virtual folders only exist in library.json.
public sealed class FolderModel
{
    public Dictionary<string, string?> Parent { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RealPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> VirtualIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VirtualFolder> Virtual { get; } = new(StringComparer.OrdinalIgnoreCase);
}

// A child folder shown as a row at the top of the sound list, like Reaper's
// media explorer: click to select, double-click to enter.
public sealed class FolderRow
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string FileName => Name;
    public bool IsVirtual { get; init; }
    public string Detail { get; init; } = "";
    public string Tip { get; init; } = "";
    public Brush IconBrush => IsVirtual ? Paint.Mint : Paint.Color("#E8B25A");
    public string ChannelCount => "";
    public string TagsText => "";
    public string NoteMark => "";
    public string TagTip => "";
    public string Duration => "";
    public string Format => "";
    public string SampleRate => "";
    public string Depth => "";
    public int Channels => 0;
    public double Seconds => 0;
    public int Rate => 0;
    public int Bits => 0;
    public int Rating => 0;
}

public sealed class FolderRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? EntryTemplate { get; set; }
    public DataTemplate? FolderTemplate { get; set; }
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is FolderRow ? FolderTemplate : EntryTemplate;
}

public partial class MainWindow
{
    const string FolderFormat = "CYEKFolder";
    readonly Dictionary<string, TreeViewItem> folderNodes = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> knownFolders = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> knownPaths = new(StringComparer.OrdinalIgnoreCase);
    string? treeSelection; // node selected in the left tree; independent from the right-side browse folder
    TreeViewItem? dragFolder, dropFolder;
    Point folderDown;

    static string RealKey(string path) => Library.RealFolderKey(path);
    static string VirtualKey(string id) => Library.VirtualFolderKey(id);
    string? SelectedFolderKey => Library.NormalizeFolderKey(library.LastFolder);
    static string ActualFolderName(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }
    string RealFolderDisplay(string path) =>
        library.FolderNames.TryGetValue(path, out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : ActualFolderName(path);
    VirtualFolder? FindVirtual(string id) => library.Folders.FirstOrDefault(v => v.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    string DisplayForKey(string key, FolderModel model) =>
        key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase)
            ? model.Virtual.TryGetValue(key[2..], out var v) ? v.Name : key
            : RealFolderDisplay(key[2..]);

    void InitFolderTools()
    {
        Folders.PreviewMouseLeftButtonDown += FolderMouseDown;
        Folders.PreviewMouseMove += FolderMouseMove;
        Folders.DragOver += FolderDragOver;
        Folders.Drop += FolderDrop;
        Folders.DragLeave += (_, _) => HighlightFolderDrop(null);
        Folders.PreviewMouseRightButtonDown += FolderRightDown;
        Folders.ContextMenu = new ContextMenu();
        Folders.ContextMenuOpening += FolderMenuOpening;
        BuildQuickAccess();
    }

    void FolderMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Folders.ContextMenu is not { } menu) return;
        var node = ParentOf<TreeViewItem>(e.OriginalSource);
        menu.Items.Clear();
        void Add(string title, Action action, string hint = "")
        {
            var item = new MenuItem { Header = title, InputGestureText = hint };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("新建文件夹", () => BeginCreateFolder(node?.Tag as string));
        if (node?.Tag is not string key) return;
        Add("重命名", () => BeginRenameKey(key), "F2");
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            menu.Items.Add(new Separator());
            Add("删除文件夹", () => DeleteVirtualFolderWithPrompt(key));
        }
        else
        {
            var path = key[2..];
            if (library.FolderNames.TryGetValue(path, out var alias) && !string.IsNullOrWhiteSpace(alias))
                Add("清除自定义名称", () => ClearFolderAlias(path));
            if (library.FolderParents.ContainsKey(path))
                Add("还原到原位置", () => RestoreFolderPosition(key));
            if (library.Roots.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                menu.Items.Add(new Separator());
                Add("移出素材库（保留文件）", async () =>
                {
                    library.Roots.RemoveAll(r => r.Equals(path, StringComparison.OrdinalIgnoreCase));
                    if (string.Equals(SelectedFolderKey, key, StringComparison.OrdinalIgnoreCase)) library.LastFolder = null;
                    await Rescan();
                });
            }
        }
    }

    FolderModel BuildFolderModel()
    {
        var m = new FolderModel();
        foreach (var folder in knownFolders)
        {
            var at = folder;
            while (!string.IsNullOrEmpty(at))
            {
                m.RealPaths.Add(at);
                if (library.Roots.Contains(at, StringComparer.OrdinalIgnoreCase)) break;
                var parent = Path.GetDirectoryName(at);
                if (string.IsNullOrEmpty(parent) || parent.Equals(at, StringComparison.OrdinalIgnoreCase)) break;
                at = parent;
            }
        }
        foreach (var root in library.Roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            m.RealPaths.Add(Path.TrimEndingDirectorySeparator(root));
        }
        foreach (var v in library.Folders)
        {
            if (string.IsNullOrWhiteSpace(v.Id)) continue;
            if (m.VirtualIds.Add(v.Id)) m.Virtual[v.Id] = v;
        }
        bool ValidTarget(string? target)
        {
            if (string.IsNullOrEmpty(target)) return false;
            if (target.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase)) return m.VirtualIds.Contains(target[2..]);
            if (target.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase)) return m.RealPaths.Contains(target[2..]);
            return false;
        }
        foreach (var id in m.VirtualIds)
        {
            var key = VirtualKey(id);
            var requested = m.Virtual[id].Parent;
            m.Parent[key] = ValidTarget(requested) && !requested!.Equals(key, StringComparison.OrdinalIgnoreCase) ? requested : null;
        }
        foreach (var path in m.RealPaths)
        {
            var key = RealKey(path);
            if (library.FolderParents.TryGetValue(path, out var custom))
            {
                if (string.IsNullOrEmpty(custom)) { m.Parent[key] = null; continue; }
                if (ValidTarget(custom) && !custom.Equals(key, StringComparison.OrdinalIgnoreCase)) { m.Parent[key] = custom; continue; }
            }
            if (library.Roots.Contains(path, StringComparer.OrdinalIgnoreCase)) { m.Parent[key] = null; continue; }
            var parent = Path.GetDirectoryName(path);
            m.Parent[key] = parent != null && m.RealPaths.Contains(parent) ? RealKey(parent) : null;
        }
        // Break cycles that a hand-edited library file could introduce.
        foreach (var key in m.Parent.Keys.ToList())
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var at = key;
            while (at != null)
            {
                if (!seen.Add(at)) { m.Parent[key] = null; break; }
                at = m.Parent.TryGetValue(at, out var p) ? p : null;
            }
        }
        foreach (var pair in m.Parent)
        {
            var parent = pair.Value ?? "";
            if (!m.Children.TryGetValue(parent, out var list)) m.Children[parent] = list = [];
            list.Add(pair.Key);
        }
        foreach (var list in m.Children.Values)
            list.Sort((a, b) =>
            {
                int va = a.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                int vb = b.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                if (va != vb) return va - vb;
                int cmp = string.Compare(DisplayForKey(a, m), DisplayForKey(b, m), StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
        return m;
    }

    // Startup/import: make the left tree reflect the active browse folder so
    // both panes agree. Ancestors expand to reveal the folder; the folder
    // itself stays collapsed.
    void BuildTreeForSavedFolder()
    {
        var key = SelectedFolderKey;
        treeSelection = key;
        BuildTree(key, false);
    }

    // Rebuilds the tree; revealKey selects that folder and expands its ancestors.
    void BuildTree(string? revealKey = null, bool expandRevealed = true)
    {
        rebuilding = true;
        try
        {
            var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool firstBuild = Folders.Items.Count == 0;
            if (!firstBuild)
            {
                void Gather(TreeViewItem node)
                {
                    if (node.Tag is string k && node.IsExpanded) expanded.Add(k);
                    foreach (var child in node.Items.OfType<TreeViewItem>()) Gather(child);
                }
                foreach (var node in Folders.Items.OfType<TreeViewItem>()) Gather(node);
            }
            var model = BuildFolderModel();
            if (SelectedFolderKey is { } current && !model.Parent.ContainsKey(current)) library.LastFolder = null;
            revealKey = Library.NormalizeFolderKey(revealKey);
            if (revealKey != null && !model.Parent.ContainsKey(revealKey)) revealKey = null;
            if (revealKey != null)
            {
                treeSelection = revealKey;
                var at = revealKey;
                while (at != null && model.Parent.TryGetValue(at, out var p) && p != null)
                {
                    expanded.Add(p);
                    at = p;
                }
            }
            // Root folders start collapsed; their subfolders are browsed in the
            // list on the right, so navigating on the right never expands the tree.
            Folders.Items.Clear();
            folderNodes.Clear();
            TotalFiles.Text = entries.Count.ToString("N0");

            TreeViewItem BuildNode(string key)
            {
                bool isVirtual = key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);
                var name = DisplayForKey(key, model);
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock
                {
                    Text = "\uE838", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    Foreground = isVirtual ? Paint.Mint : Paint.Dim, Margin = new Thickness(0, 0, 7, 0)
                });
                label.Children.Add(new TextBlock { Text = name, MaxWidth = 228 });
                var alias = !isVirtual && library.FolderNames.TryGetValue(key[2..], out var display) ? display : null;
                var node = new TreeViewItem
                {
                    Tag = key,
                    Header = label,
                    IsExpanded = expanded.Contains(key) || (expandRevealed && key.Equals(revealKey, StringComparison.OrdinalIgnoreCase)),
                    ToolTip = isVirtual
                        ? $"软件内分类文件夹「{name}」\n仅保存在本机索引中，不会在磁盘创建目录"
                        : key[2..] + (string.IsNullOrWhiteSpace(alias) ? "" : $"\n显示名称：{alias}（不改磁盘文件夹名）")
                };
                folderNodes[key] = node;
                if (model.Children.TryGetValue(key, out var kids))
                    foreach (var child in kids) node.Items.Add(BuildNode(child));
                return node;
            }
            if (model.Children.TryGetValue("", out var top))
                foreach (var key in top) Folders.Items.Add(BuildNode(key));

            if (treeSelection != null && folderNodes.TryGetValue(treeSelection, out var selectedNode))
            {
                selectedNode.IsSelected = true;
                if (revealKey != null) selectedNode.BringIntoView();
            }
            else if (treeSelection != null) treeSelection = null;
        }
        finally { rebuilding = false; }
    }

    void FolderChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (rebuilding || e.NewValue is not TreeViewItem node || node.Tag is not string key) return;
        treeSelection = key;
        if (exact != 0) { exact = 0; RefreshIndex(); }
        library.LastFolder = key;
        SaveLibrary();
        Filter();
    }
    void ShowAll(object sender, RoutedEventArgs e)
    {
        if (Folders.SelectedItem is TreeViewItem node) node.IsSelected = false;
        treeSelection = null;
        library.LastFolder = null; minimum = 0; exact = 0;
        RefreshIndex(); Filter();
    }
    void EmptyClick(object sender, RoutedEventArgs e)
    {
        if (entries.Count == 0) AddFolder(sender, e);
        else { if (Search.Text.Length > 0) { silentSearch = true; Search.Clear(); silentSearch = false; } minimum = 0; exact = 0; ShowAll(sender, e); }
    }

    bool InScope(Entry x, string? key, FolderModel model)
    {
        if (key == null) return true;
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var at = RealKey(x.Folder);
            while (at != null)
            {
                if (at.Equals(key, StringComparison.OrdinalIgnoreCase)) return true;
                at = model.Parent.TryGetValue(at, out var p) ? p : null;
            }
            return false;
        }
        return key.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase) &&
            x.Folder.Equals(key[2..], StringComparison.OrdinalIgnoreCase);
    }

    // Selecting a folder lists its child folders first, then its direct files;
    // a virtual folder gathers everything filed under it (its subfolders and moved folders).
    void Filter()
    {
        var model = BuildFolderModel();
        var key = SelectedFolderKey;
        if (key != null && !model.Parent.ContainsKey(key)) { library.LastFolder = null; key = null; }
        var tokens = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var items = entries.Where(x => Matches(x, tokens, model)).ToList();
        var rows = new List<object>();
        bool browse = key != null && tokens.Length == 0 && minimum == 0 && exact == 0 && !favOnly;
        int folderCount = 0;
        if (browse && model.Children.TryGetValue(key!, out var childKeys) && childKeys.Count > 0)
        {
            rows.AddRange(BuildFolderRows(childKeys, model));
            folderCount = childKeys.Count;
        }
        rows.AddRange(items);
        UpdateUpButton(key, model);
        var last = revealPath ?? resume?.Source ?? (Files.SelectedItem as Entry)?.Path;
        revealPath = null;
        Files.ItemsSource = rows;
        string title;
        if (key == null)
        {
            title = "全部音效";
            Location.ToolTip = "全部素材";
        }
        else if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            title = DisplayForKey(key, model);
            Location.ToolTip = "软件内分类文件夹，仅保存在本机索引中";
        }
        else
        {
            title = RealFolderDisplay(key[2..]);
            Location.ToolTip = key[2..];
        }
        Location.Text = $"{title}    /    {items.Count:N0}" + (folderCount > 0 ? $"    ·    {folderCount} 个文件夹" : "");
        NoFiles.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = entries.Count == 0 ? "拖入音效文件夹，开始建立素材库" : "没有匹配的音效";
        EmptyAction.Content = entries.Count == 0 ? "添加文件夹" : key == null ? "清除筛选" : "查看全部音效";
        if (items.Count > 0)
        {
            Files.SelectedItem = items.FirstOrDefault(x => x.Path.Equals(last ?? "", StringComparison.OrdinalIgnoreCase)) ?? items[0];
            Files.ScrollIntoView(Files.SelectedItem);
        }
        else ClearPreview();
    }

    // The up button lives in the toolbar outside the list; hidden at "all sounds".
    void UpdateUpButton(string? key, FolderModel model)
    {
        if (key == null)
        {
            UpButton.Visibility = Visibility.Collapsed;
            return;
        }
        var parent = model.Parent.TryGetValue(key, out var up) ? up : null;
        UpButton.Visibility = Visibility.Visible;
        UpButton.ToolTip = $"返回上一级：{(parent == null ? "全部音效" : DisplayForKey(parent, model))}（单击）\n快捷键 Backspace / Alt+↑";
    }
    void GoUpClick(object sender, RoutedEventArgs e) => GoUp();

    // Child folders of the selected folder become list rows, virtual folders first.
    List<FolderRow> BuildFolderRows(List<string> childKeys, FolderModel model)
    {
        var virtualKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var realChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in childKeys)
        {
            if (child.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase)) virtualKeys.Add(child);
            else realChildren.Add(child[2..]);
        }
        var realFiles = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var virtualFiles = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in entries)
        {
            if (realChildren.Contains(x.Folder)) realFiles[x.Folder] = realFiles.GetValueOrDefault(x.Folder) + 1;
            if (virtualKeys.Count == 0) continue;
            var at = RealKey(x.Folder);
            while (at != null)
            {
                if (virtualKeys.Contains(at)) { virtualFiles[at] = virtualFiles.GetValueOrDefault(at) + 1; break; }
                at = model.Parent.TryGetValue(at, out var p) ? p : null;
            }
        }
        var rows = new List<FolderRow>(childKeys.Count);
        foreach (var child in childKeys)
        {
            bool isVirtual = child.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);
            var name = DisplayForKey(child, model);
            int subs = model.Children.TryGetValue(child, out var kids) ? kids.Count : 0;
            int sounds = isVirtual ? virtualFiles.GetValueOrDefault(child) : realFiles.GetValueOrDefault(child[2..]);
            var parts = new List<string>();
            if (isVirtual) parts.Add("分类");
            if (subs > 0) parts.Add($"{subs} 个子文件夹");
            if (sounds > 0) parts.Add($"{sounds} 个音效");
            rows.Add(new FolderRow
            {
                Key = child,
                Name = name,
                IsVirtual = isVirtual,
                Detail = parts.Count == 0 ? "空文件夹" : string.Join(" · ", parts),
                Tip = (isVirtual
                    ? $"软件内分类文件夹「{name}」 · 双击进入\n仅保存在本机索引中，不会在磁盘创建目录"
                    : child[2..]) + "\n双击（或选中后按 Enter）进入文件夹"
            });
        }
        return rows;
    }

    // Right-side navigation only moves the browse folder; the left tree keeps its
    // own selection and expansion state.
    void EnterFolder(string key)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        if (key.Length > 0)
        {
            if (!BuildFolderModel().Parent.ContainsKey(key)) { Status.Text = "找不到该文件夹"; return; }
        }
        else if (SelectedFolderKey == null) return;
        if (exact != 0) { exact = 0; RefreshIndex(); }
        library.LastFolder = key.Length == 0 ? null : key;
        SaveLibrary();
        Filter();
    }
    void GoUp()
    {
        var key = SelectedFolderKey;
        if (key == null) return;
        var model = BuildFolderModel();
        var parent = model.Parent.TryGetValue(key, out var p) ? p : null;
        EnterFolder(parent ?? "");
    }

    // ---- Folder operations (index only; never touches the disk) ----

    bool HasCustomParent(string path) => library.FolderParents.ContainsKey(path);
    void ClearFolderAlias(string path)
    {
        library.FolderNames.Remove(path);
        SaveLibrary(); BuildTree(RealKey(path)); Filter();
    }
    void RestoreFolderPosition(string key)
    {
        library.FolderParents.Remove(key[2..]);
        SaveLibrary(); BuildTree(key); Filter();
    }

    string CreateVirtualFolder(string? parentKey, string? name = null)
    {
        parentKey = string.IsNullOrEmpty(parentKey) ? null : Library.NormalizeFolderKey(parentKey);
        var model = BuildFolderModel();
        if (parentKey != null && !model.Parent.ContainsKey(parentKey)) parentKey = null;
        string clean = (name ?? "").Trim();
        if (clean.Length == 0)
        {
            var existing = library.Folders.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            clean = "新建文件夹";
            int n = 2;
            while (existing.Contains(clean)) clean = "新建文件夹 " + n++;
        }
        if (clean.Length > 80) clean = clean[..80];
        string id;
        do { id = Guid.NewGuid().ToString("N")[..8]; } while (FindVirtual(id) != null);
        library.Folders.Add(new VirtualFolder { Id = id, Name = clean, Parent = parentKey });
        SaveLibrary();
        BuildTree(VirtualKey(id));
        return VirtualKey(id);
    }
    void BeginCreateFolder(string? parentKey)
    {
        var key = CreateVirtualFolder(parentKey, null);
        BeginRenameKey(key);
    }

    bool RenameFolder(string key, string name)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        name = (name ?? "").Trim();
        if (name.Length == 0) return false;
        if (name.Length > 80) name = name[..80];
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var v = FindVirtual(key[2..]); if (v == null) return false;
            if (v.Name == name) return true;
            v.Name = name;
        }
        else if (key.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var path = key[2..];
            if (!folderNodes.ContainsKey(key)) return false;
            var actual = ActualFolderName(path);
            if (name.Equals(actual, StringComparison.OrdinalIgnoreCase)) library.FolderNames.Remove(path);
            else library.FolderNames[path] = name;
        }
        else return false;
        SaveLibrary();
        BuildTree(key);
        Filter();
        return true;
    }
    void BeginRenameKey(string key)
    {
        if (folderNodes.TryGetValue(key, out var node)) BeginRename(node);
    }
    void BeginRename(TreeViewItem node)
    {
        if (node.Header is not StackPanel label || label.Children.Count < 2 || label.Children[1] is not TextBlock old) return;
        if (node.Tag is not string key) return;
        var box = new TextBox
        {
            Text = old.Text, Foreground = Paint.White, CaretBrush = Brushes.White, Background = Paint.Color("#11141B"),
            BorderBrush = Paint.Mint, BorderThickness = new Thickness(1), Padding = new Thickness(2, 0, 2, 0),
            MinWidth = 90, MaxWidth = 220, FontSize = FontSize, VerticalContentAlignment = VerticalAlignment.Center
        };
        label.Children[1] = box;
        bool finished = false;
        void Finish(bool save)
        {
            if (finished) return;
            finished = true;
            var text = box.Text.Trim();
            if (!save || text.Length == 0 || text == old.Text) { BuildTree(); return; }
            if (!RenameFolder(key, text)) BuildTree();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    bool DeleteVirtualFolder(string idOrKey)
    {
        var id = idOrKey.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase) ? idOrKey[2..] : idOrKey;
        var v = FindVirtual(id); if (v == null) return false;
        var key = VirtualKey(v.Id);
        var parent = v.Parent;
        foreach (var child in library.Folders)
            if (string.Equals(child.Parent, key, StringComparison.OrdinalIgnoreCase)) child.Parent = parent;
        foreach (var path in library.FolderParents.Keys.ToList())
            if (string.Equals(library.FolderParents[path], key, StringComparison.OrdinalIgnoreCase))
                library.FolderParents.Remove(path); // restore natural location
        library.Folders.Remove(v);
        if (string.Equals(SelectedFolderKey, key, StringComparison.OrdinalIgnoreCase))
            library.LastFolder = parent;
        SaveLibrary();
        BuildTree();
        Filter();
        return true;
    }
    void DeleteVirtualFolderWithPrompt(string key)
    {
        var v = FindVirtual(key[2..]); if (v == null) return;
        var answer = MessageBox.Show(this, $"删除分类文件夹「{v.Name}」？\n只会移出本机索引，不会删除磁盘文件或音效。",
            "删除文件夹", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes && !DeleteVirtualFolder(key)) Status.Text = "删除文件夹失败";
    }

    bool TryMoveFolder(string key, string? targetKey)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        targetKey = string.IsNullOrEmpty(targetKey) ? null : Library.NormalizeFolderKey(targetKey);
        var model = BuildFolderModel();
        if (key.Length <= 2 || !model.Parent.ContainsKey(key)) return false;
        if (targetKey != null)
        {
            if (!model.Parent.ContainsKey(targetKey) || targetKey.Equals(key, StringComparison.OrdinalIgnoreCase)) return false;
            var at = targetKey;
            while (at != null)
            {
                if (at.Equals(key, StringComparison.OrdinalIgnoreCase)) return false;
                at = model.Parent.TryGetValue(at, out var p) ? p : null;
            }
        }
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var v = FindVirtual(key[2..]); if (v == null) return false;
            v.Parent = targetKey;
        }
        else
        {
            var path = key[2..];
            string? natural = null;
            if (!library.Roots.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                var parentPath = Path.GetDirectoryName(path);
                if (parentPath != null && model.RealPaths.Contains(parentPath)) natural = RealKey(parentPath);
            }
            if (string.Equals(natural, targetKey, StringComparison.OrdinalIgnoreCase)) library.FolderParents.Remove(path);
            else library.FolderParents[path] = targetKey ?? "";
        }
        SaveLibrary();
        BuildTree(key);
        Filter();
        return true;
    }

    // ---- Folder drag and drop + context targeting ----

    void FolderRightDown(object sender, MouseButtonEventArgs e)
    {
        var node = ParentOf<TreeViewItem>(e.OriginalSource);
        if (node != null && !node.IsSelected) node.IsSelected = true;
    }
    void FolderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ParentOf<ToggleButton>(e.OriginalSource) != null) { dragFolder = null; return; }
        var node = ParentOf<TreeViewItem>(e.OriginalSource);
        dragFolder = node;
        folderDown = e.GetPosition(Folders);
        // Clicking the folder that is already selected on the left re-enters it on
        // the right (the right side may have navigated into a subfolder meanwhile).
        if (node?.Tag is string key && node.IsSelected && exact != 0)
        {
            exact = 0; RefreshIndex();
            library.LastFolder = key;
            SaveLibrary();
            Filter();
        }
        else if (node?.Tag is string again && node.IsSelected &&
            !string.Equals(SelectedFolderKey, again, StringComparison.OrdinalIgnoreCase))
        {
            library.LastFolder = again;
            SaveLibrary();
            Filter();
        }
    }
    void FolderMouseMove(object sender, MouseEventArgs e)
    {
        if (dragFolder == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { dragFolder = null; return; }
        if ((e.GetPosition(Folders) - folderDown).Length < 6) return;
        var node = dragFolder;
        dragFolder = null;
        if (node.Tag is not string key) return;
        try { DragDrop.DoDragDrop(Folders, new DataObject(FolderFormat, key), DragDropEffects.Move); }
        finally { HighlightFolderDrop(null); }
    }
    bool CanMoveFolder(string key, string? targetKey)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        targetKey = string.IsNullOrEmpty(targetKey) ? null : Library.NormalizeFolderKey(targetKey);
        var model = BuildFolderModel();
        if (key.Length <= 2 || !model.Parent.ContainsKey(key)) return false;
        if (targetKey == null) return model.Parent[key] != null;
        if (!model.Parent.ContainsKey(targetKey) || targetKey.Equals(key, StringComparison.OrdinalIgnoreCase)) return false;
        var at = targetKey;
        while (at != null)
        {
            if (at.Equals(key, StringComparison.OrdinalIgnoreCase)) return false;
            at = model.Parent.TryGetValue(at, out var p) ? p : null;
        }
        return !string.Equals(model.Parent[key], targetKey, StringComparison.OrdinalIgnoreCase);
    }
    void FolderDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FolderFormat)) return;
        var key = e.Data.GetData(FolderFormat) as string;
        var node = ParentOf<TreeViewItem>(e.OriginalSource);
        var target = node?.Tag as string;
        bool ok = key != null && CanMoveFolder(key, target);
        HighlightFolderDrop(ok ? node : null);
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }
    void FolderDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FolderFormat)) return;
        var key = e.Data.GetData(FolderFormat) as string;
        var node = ParentOf<TreeViewItem>(e.OriginalSource);
        var target = node?.Tag as string;
        HighlightFolderDrop(null);
        e.Handled = true;
        if (string.IsNullOrEmpty(key)) return;
        if (TryMoveFolder(key, target))
            Status.Text = target == null ? "已移到顶层" : $"已移入「{DisplayForKey(Library.NormalizeFolderKey(target)!, BuildFolderModel())}」";
    }
    void HighlightFolderDrop(TreeViewItem? node)
    {
        if (ReferenceEquals(dropFolder, node)) return;
        if (dropFolder != null) dropFolder.ClearValue(Control.BackgroundProperty);
        dropFolder = node;
        if (dropFolder != null) dropFolder.Background = Paint.Color("#663B7D70");
    }

    // ---- Selection helpers ----

    void ResetListFilters()
    {
        silentSearch = true;
        if (Search.Text.Length > 0) Search.Clear();
        silentSearch = false;
        Hint.Visibility = Visibility.Visible;
        searchTimer.Stop();
        minimum = 0; exact = 0;
        if (favOnly) { favOnly = false; FavOnly.IsChecked = false; library.FavoritesOnly = false; }
        RefreshIndex();
    }
    bool SelectFolderNode(string? key)
    {
        key = Library.NormalizeFolderKey(key);
        if (key == null)
        {
            if (Folders.SelectedItem is TreeViewItem selected) selected.IsSelected = false;
            treeSelection = null;
            library.LastFolder = null;
            Filter();
            return true;
        }
        if (!folderNodes.TryGetValue(key, out var node)) return false;
        for (var p = node.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
        treeSelection = key;
        if (node.IsSelected) { library.LastFolder = key; SaveLibrary(); Filter(); }
        else node.IsSelected = true;
        node.BringIntoView();
        return true;
    }
    void RevealEntry(string path)
    {
        var entry = entries.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (entry == null) { Status.Text = "未找到音效  " + path; return; }
        ResetListFilters();
        revealPath = entry.Path;
        if (!SelectFolderNode(RealKey(entry.Folder)))
        {
            revealPath = null;
            Status.Text = "未找到所在文件夹  " + entry.Folder;
        }
    }
    // Locate actions open the real location in Windows File Explorer.
    // Overridden by tests so launches are captured instead of spawned.
    Action<ProcessStartInfo>? explorerLaunch = null;
    void OpenInExplorer(string arguments)
    {
        var info = new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true };
        if (explorerLaunch != null) { explorerLaunch(info); return; }
        try
        {
            // A topmost editor would cover the newly opened Explorer window.
            YieldTopmostForExplorer();
            Process.Start(info);
        }
        catch (Exception ex) { CancelTopmostYield(); Status.Text = "无法打开文件资源管理器  " + ex.Message; }
    }
    void ExploreFolderKey(string key)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        if (key.Length == 0) return;
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "分类文件夹仅保存在软件索引中，没有对应的磁盘目录";
            return;
        }
        var path = key[2..];
        if (!Directory.Exists(path)) { Status.Text = "文件夹不存在  " + path; return; }
        OpenInExplorer($"\"{path}\"");
        Status.Text = "已在文件资源管理器中打开  " + path;
    }
    void ExploreEntry(Entry entry)
    {
        if (!File.Exists(entry.Path)) { Status.Text = "文件不存在  " + entry.Path; return; }
        OpenInExplorer($"/select,\"{entry.Path}\"");
        Status.Text = "已在文件资源管理器中定位  " + entry.Path;
    }

    // ---- Quick access (above the star index, collapsible) ----
    // Entries are folder keys ("r:…" / "v:…") or sound file paths; folder
    // shortcuts are the main use, sounds remain supported for older entries.
    static bool IsFolderQuickEntry(string value) =>
        value.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);

    void ListMenuOpened(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Entry entry)
        {
            QuickAccessMenu.Visibility = LocateMenu.Visibility = SoundMenuSeparator.Visibility =
                TagMenu.Visibility = FavoriteMenu.Visibility = Visibility.Visible;
            QuickAccessMenu.Header = IsQuickAccess(entry.Path) ? "从快速访问移除" : "添加到快速访问";
            LocateMenu.IsEnabled = true;
            LocateMenu.ToolTip = "用文件资源管理器打开所在文件夹，并选中该音效";
            FavoriteMenu.Header = entry.Favorite ? "取消收藏此音效" : "收藏此音效";
        }
        else if (Files.SelectedItem is FolderRow folder)
        {
            QuickAccessMenu.Visibility = LocateMenu.Visibility = Visibility.Visible;
            SoundMenuSeparator.Visibility = TagMenu.Visibility = FavoriteMenu.Visibility = Visibility.Collapsed;
            QuickAccessMenu.Header = IsQuickAccess(folder.Key) ? "从快速访问移除" : "添加到快速访问";
            bool real = !folder.IsVirtual && folder.Key.Length > 2 && Directory.Exists(folder.Key[2..]);
            LocateMenu.IsEnabled = real;
            LocateMenu.ToolTip = folder.IsVirtual
                ? "分类文件夹仅保存在软件索引中，没有对应的磁盘目录"
                : real ? "用文件资源管理器打开该文件夹" : "文件夹不存在于磁盘上";
        }
        else e.Handled = true;
    }
    void MenuQuickAccess(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Entry entry) ToggleQuickAccess(entry.Path);
        else if (Files.SelectedItem is FolderRow folder) ToggleQuickAccess(folder.Key);
    }
    void MenuLocateFolder(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Entry entry) ExploreEntry(entry);
        else if (Files.SelectedItem is FolderRow folder) ExploreFolderKey(folder.Key);
    }
    // In-app navigation to a folder (tree selection + listing); used by quick access clicks.
    void LocateFolder(string key)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        if (key.Length == 0) return;
        ResetListFilters();
        if (!SelectFolderNode(key)) Status.Text = "未找到文件夹  " + key;
    }
    bool IsQuickAccess(string value) => library.QuickAccess.Any(p => p.Equals(value, StringComparison.OrdinalIgnoreCase));
    void ToggleQuickAccess(string value)
    {
        if (IsQuickAccess(value)) RemoveQuickAccess(value); else AddQuickAccess(value);
    }
    void AddQuickAccess(string value)
    {
        if (IsQuickAccess(value)) return;
        library.QuickAccess.Add(value);
        SaveLibrary();
        BuildQuickAccess();
    }
    void RemoveQuickAccess(string value)
    {
        library.QuickAccess.RemoveAll(p => p.Equals(value, StringComparison.OrdinalIgnoreCase));
        SaveLibrary();
        BuildQuickAccess();
    }
    void QuickAccessToggleClick(object sender, RoutedEventArgs e)
    {
        library.QuickAccessOpen = !library.QuickAccessOpen;
        SaveLibrary();
        BuildQuickAccess();
    }
    void BuildQuickAccess()
    {
        QuickAccessScroll.Visibility = library.QuickAccessOpen ? Visibility.Visible : Visibility.Collapsed;
        QuickAccessChevron.Text = library.QuickAccessOpen ? "▾" : "▸";
        QuickAccessCount.Text = library.QuickAccess.Count > 0 ? library.QuickAccess.Count.ToString() : "";
        QuickAccessList.Children.Clear();
        if (!library.QuickAccessOpen) return;
        if (library.QuickAccess.Count == 0)
        {
            QuickAccessList.Children.Add(new TextBlock
            {
                Text = "右键列表中的文件夹或音效可加入", FontSize = 11, Foreground = Paint.Dim,
                Margin = new Thickness(6, 2, 4, 4)
            });
            return;
        }
        var model = BuildFolderModel();
        foreach (var saved in library.QuickAccess.ToList())
        {
            bool folder = IsFolderQuickEntry(saved);
            var row = new Button
            {
                Height = 27, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 1, 0, 1),
                HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Tag = saved
            };
            var menu = new ContextMenu();
            var remove = new MenuItem { Header = "移出快速访问" };
            remove.Click += (_, _) => RemoveQuickAccess(saved);
            menu.Items.Add(remove);
            row.ContextMenu = menu;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (folder)
            {
                var key = Library.NormalizeFolderKey(saved) ?? saved;
                bool isVirtual = key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);
                bool exists = key.Length > 2 && model.Parent.ContainsKey(key);
                string label = exists ? DisplayForKey(key, model) :
                    isVirtual ? FindVirtual(key[2..])?.Name ?? key : ActualFolderName(key.Length > 2 ? key[2..] : key);
                row.Tag = key;
                row.Opacity = exists ? 1 : .55;
                row.ToolTip = (isVirtual
                    ? $"软件内分类文件夹「{label}」\n仅保存在本机索引中，不会在磁盘创建目录"
                    : key.Length > 2 ? key[2..] : key) +
                    (exists ? "\n单击在列表中打开" + (isVirtual ? "" : " · 右键「定位文件夹」用文件资源管理器打开") : "\n（当前素材库中未找到该文件夹）");
                row.Click += (_, _) => LocateFolder(key);
                content.Children.Add(new TextBlock
                {
                    Text = "\uE838", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    Foreground = isVirtual ? Paint.Mint : Paint.Color("#E8B25A"),
                    Margin = new Thickness(0, 0, 6, 0), FontSize = 12
                });
                content.Children.Add(new TextBlock
                {
                    Text = label, FontSize = 12, Foreground = Paint.White,
                    MaxWidth = 186, TextTrimming = TextTrimming.CharacterEllipsis
                });
                row.ContextMenu.Items.Add(new Separator());
                bool realExists = !isVirtual && key.Length > 2 && Directory.Exists(key[2..]);
                var locate = new MenuItem
                {
                    Header = "定位文件夹",
                    IsEnabled = exists && realExists,
                    ToolTip = isVirtual ? "分类文件夹仅保存在软件索引中，没有对应的磁盘目录"
                        : realExists ? "用文件资源管理器打开该文件夹" : "文件夹不存在于磁盘上"
                };
                locate.Click += (_, _) => ExploreFolderKey(key);
                row.ContextMenu.Items.Add(locate);
            }
            else
            {
                bool exists = knownPaths.Contains(saved) || entries.Any(x => x.Path.Equals(saved, StringComparison.OrdinalIgnoreCase));
                row.ToolTip = exists ? saved : saved + "\n（当前素材库中未找到该文件）";
                row.Opacity = exists ? 1 : .55;
                row.Click += (_, _) => RevealEntry(saved);
                content.Children.Add(new TextBlock
                {
                    Text = "\uE8D6", FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = Paint.Mint,
                    Margin = new Thickness(0, 0, 6, 0), FontSize = 12
                });
                content.Children.Add(new TextBlock
                {
                    Text = Path.GetFileName(saved), FontSize = 12, Foreground = Paint.White,
                    MaxWidth = 186, TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            row.Content = content;
            QuickAccessList.Children.Add(row);
        }
    }
}
