using System.ComponentModel;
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
    public Brush IconBrush => IsVirtual ? Paint.Mint : Themes.Ink("Warning");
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
    public string RatingText => "";
}

// Read-only cells without template selection can inherit the row DataContext
// directly, avoiding an extra bound ContentPresenter on every recycle.
public sealed class SoundColumn : DataGridTemplateColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) =>
        (FrameworkElement)CellTemplate.LoadContent();
}

// These five header values never change within an Entry. Update the existing
// text block on recycle without rebuilding a property path for each cell.
// Keep the column binding for DataGrid clipboard and automation support.
public sealed class SoundTextColumn : DataGridTextColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var text = new TextBlock { Style = ElementStyle };
        text.DataContextChanged += (_, e) => text.Text = e.NewValue is Entry item ? SortMemberPath switch
        {
            nameof(Entry.Channels) => item.ChannelCount,
            nameof(Entry.Seconds) => item.Duration,
            nameof(Entry.Format) => item.Format,
            nameof(Entry.Rate) => item.SampleRate,
            nameof(Entry.Bits) => item.Depth,
            _ => ""
        } : "";
        return text;
    }
}

// A recycled metadata cell follows one weak notification for all three
// values. Entry raises TagTip on both a tag edit and a note edit.
public sealed class SoundTags : DockPanel
{
    readonly TextBlock note = new() { Margin = new Thickness(5, 0, 0, 0) };
    readonly TextBlock tags = new();

    public SoundTags()
    {
        note.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        tags.SetResourceReference(TextBlock.ForegroundProperty, "SelectedInk");
        SetDock(note, Dock.Right);
        Children.Add(note);
        Children.Add(tags);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is Entry old) PropertyChangedEventManager.RemoveHandler(old, Changed, nameof(Entry.TagTip));
            if (e.NewValue is Entry item) PropertyChangedEventManager.AddHandler(item, Changed, nameof(Entry.TagTip));
            Refresh();
        };
    }
    void Changed(object? sender, PropertyChangedEventArgs e) => Refresh();
    void Refresh()
    {
        var item = DataContext as Entry;
        ToolTip = item?.TagTip;
        note.Text = item?.NoteMark ?? "";
        tags.Text = item?.TagsText ?? "";
    }
}

// Scrolling normally replaces an Entry with another Entry. Reuse the
// visual tree in that case and switch templates only across the folder edge.
public sealed class SoundNameColumn : DataGridTemplateColumn
{
    public DataTemplate FolderTemplate { get; set; } = null!;

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        bool folder = dataItem is FolderRow;
        var host = new ContentPresenter { Content = (folder ? FolderTemplate : CellTemplate).LoadContent() };
        host.DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not (FolderRow or Entry) || folder == (e.NewValue is FolderRow)) return;
            folder = !folder;
            host.Content = (folder ? FolderTemplate : CellTemplate).LoadContent();
        };
        return host;
    }
}

public partial class MainWindow
{
    const string FolderFormat = "CYEKFolder";
    readonly Dictionary<string, TreeViewItem> folderNodes = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, List<Entry>> folderFiles = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, Entry> knownPaths = new(StringComparer.OrdinalIgnoreCase);
    sealed class PendingChildren : TreeViewItem { }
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
                    var remaining = library.Roots.Where(r => !r.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
                    await ScanRoots(remaining, library.LastFolder, false);
                });
            }
        }
    }

    FolderModel? folderModel;
    readonly Dictionary<string, List<List<Entry>>> categoryGroups = new(StringComparer.OrdinalIgnoreCase);
    bool categoriesBuilt;

    // The hierarchy only changes after a scan or an explicit folder operation, so
    // reuse it between filters instead of rebuilding it on every search / click.
    void InvalidateFolderModel()
    {
        // Some edits (e.g. creating a top-level category) do not rebind the
        // current folder. Restart any interrupted query in that case.
        if (typingJob != null && !composing) searchTimer.Start();
        InvalidateSearch();
        folderModel = null;
        categoryGroups.Clear();
        categoriesBuilt = false;
    }

    FolderModel BuildFolderModel() => folderModel ??= BuildFolderModelCore(folderFiles.Keys, library);

    static FolderModel BuildFolderModelCore(IEnumerable<string> paths, Library library)
    {
        var m = new FolderModel();
        var roots = new HashSet<string>(library.Roots, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in paths)
        {
            var at = folder;
            while (!string.IsNullOrEmpty(at))
            {
                if (!m.RealPaths.Add(at)) break;
                if (roots.Contains(at)) break;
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
        m.Parent.EnsureCapacity(m.RealPaths.Count + m.VirtualIds.Count);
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
            if (roots.Contains(path)) { m.Parent[key] = null; continue; }
            var parent = Path.GetDirectoryName(path);
            m.Parent[key] = parent != null && m.RealPaths.Contains(parent) ? RealKey(parent) : null;
        }
        // Break cycles that a hand-edited library file could introduce.
        if (m.VirtualIds.Count > 0 || library.FolderParents.Count > 0)
        {
            var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in m.Parent.Keys.ToList())
            {
                if (resolved.Contains(key)) continue;
                seen.Clear();
                var at = key;
                while (at != null && !resolved.Contains(at))
                {
                    if (!seen.Add(at)) { m.Parent[at] = null; break; }
                    at = m.Parent.GetValueOrDefault(at);
                }
                resolved.UnionWith(seen);
            }
        }
        foreach (var pair in m.Parent)
        {
            var parent = pair.Value ?? "";
            if (!m.Children.TryGetValue(parent, out var list)) m.Children[parent] = list = [];
            list.Add(pair.Key);
        }
        // Sort siblings by precomputed labels. Comparing long full-path keys
        // in a dictionary for each comparison dominated large folder rebuilds.
        (string Key, string Name, bool Real)[] labels = [];
        foreach (var list in m.Children.Values)
        {
            if (list.Count < 2) continue;
            if (labels.Length < list.Count) labels = new (string, string, bool)[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string key = list[i], id = key[2..];
                bool real = key.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase);
                string name = !real ? m.Virtual[id].Name :
                    library.FolderNames.TryGetValue(id, out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : ActualFolderName(id);
                labels[i] = (key, name, real);
            }
            labels.AsSpan(0, list.Count).Sort(static (a, b) =>
            {
                if (a.Real != b.Real) return a.Real ? 1 : -1;
                int cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < list.Count; i++) list[i] = labels[i].Key;
        }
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
    // Branch children are created lazily: a 10k-folder catalog builds in milliseconds.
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
                for (var at = revealKey; at != null && model.Parent.TryGetValue(at, out var p) && p != null; at = p)
                    expanded.Add(p);
            }
            // Ancestors of an expanded branch are materialised even while hidden, so a
            // branch collapsed by its parent keeps its own expansion state across rebuilds.
            var materialize = new HashSet<string>(expanded, StringComparer.OrdinalIgnoreCase);
            foreach (var k in expanded)
                for (var at = k; at != null && model.Parent.TryGetValue(at, out var anc) && anc != null; at = anc)
                    materialize.Add(anc);
            // Root folders start collapsed; their subfolders are browsed in the
            // list on the right, so navigating on the right never expands the tree.
            Folders.Items.Clear();
            folderNodes.Clear();
            TotalFiles.Text = entries.Count.ToString("N0");
            if (model.Children.TryGetValue("", out var top))
                foreach (var key in top)
                {
                    var rootNode = BuildTreeNode(key, model);
                    Folders.Items.Add(rootNode);
                    RestoreTreeExpansion(rootNode, expanded, materialize, model);
                }
            if (revealKey != null && expandRevealed && folderNodes.TryGetValue(revealKey, out var revealed))
            {
                MaterializeTreeChildren(revealed, model);
                revealed.IsExpanded = true;
            }
            if (treeSelection != null)
            {
                var selectedNode = TreeItemFor(treeSelection, model);
                if (selectedNode != null)
                {
                    selectedNode.IsSelected = true;
                    if (revealKey != null) selectedNode.BringIntoView();
                }
                else treeSelection = null;
            }
        }
        finally { rebuilding = false; }
    }

    TreeViewItem BuildTreeNode(string key, FolderModel model)
    {
        bool isVirtual = key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);
        var name = DisplayForKey(key, model);
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock
        {
            Text = "\uE838", FontFamily = IconFont,
            Foreground = isVirtual ? Paint.Mint : Paint.Dim, Margin = new Thickness(0, 0, 7, 0)
        });
        label.Children.Add(new TextBlock { Text = name, MaxWidth = 228 });
        var alias = !isVirtual && library.FolderNames.TryGetValue(key[2..], out var display) ? display : null;
        var node = new TreeViewItem
        {
            Tag = key,
            Header = label,
            // The app style expands TreeViewItems by default; folders start collapsed.
            IsExpanded = false,
            ToolTip = isVirtual
                ? $"软件内分类文件夹「{name}」\n仅保存在本机索引中，不会在磁盘创建目录"
                : key[2..] + (string.IsNullOrWhiteSpace(alias) ? "" : $"\n显示名称：{alias}（不改磁盘文件夹名）")
        };
        folderNodes[key] = node;
        if (model.Children.TryGetValue(key, out var kids) && kids.Count > 0)
        {
            node.Items.Add(new PendingChildren());
            node.Expanded += (_, _) => MaterializeTreeChildren(node, model);
        }
        return node;
    }

    void MaterializeTreeChildren(TreeViewItem node, FolderModel model)
    {
        if (node.Tag is not string key) return;
        if (node.Items.Count != 1 || node.Items[0] is not PendingChildren) return;
        node.Items.Clear();
        if (model.Children.TryGetValue(key, out var kids))
            foreach (var child in kids) node.Items.Add(BuildTreeNode(child, model));
    }

    void RestoreTreeExpansion(TreeViewItem node, HashSet<string> expanded, HashSet<string> materialize, FolderModel model)
    {
        if (node.Tag is not string key || !materialize.Contains(key)) return;
        MaterializeTreeChildren(node, model);
        if (expanded.Contains(key)) node.IsExpanded = true;
        foreach (var child in node.Items.OfType<TreeViewItem>()) RestoreTreeExpansion(child, expanded, materialize, model);
    }

    // Finds a folder node, materialising the collapsed branches above it on demand.
    TreeViewItem? TreeItemFor(string key, FolderModel? model = null)
    {
        model ??= BuildFolderModel();
        key = Library.NormalizeFolderKey(key) ?? "";
        if (!model.Parent.ContainsKey(key)) return null;
        if (folderNodes.TryGetValue(key, out var hit)) return hit;
        var chain = new List<string>();
        for (var at = key; !string.IsNullOrEmpty(at); at = model.Parent.TryGetValue(at, out var p) ? p : null) chain.Add(at);
        chain.Reverse();
        TreeViewItem? found = null;
        foreach (var step in chain)
        {
            if (found != null) MaterializeTreeChildren(found, model);
            if (!folderNodes.TryGetValue(step, out var node)) return null;
            found = node;
        }
        return found;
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
        else { ResetListFilters(); ShowAll(sender, e); SaveLibrary(); }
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

    static readonly FontFamily IconFont = new("Segoe MDL2 Assets");

    // Cache group references, not duplicate rows. Walk the effective tree once per
    // directory, in scan order, even when multiple virtual folders are nested.
    List<List<Entry>> CategoryGroups(string key, FolderModel model)
    {
        if (!categoriesBuilt)
        {
            // Sibling groups share the same chain of virtual ancestors.
            // Skip already traversed real ancestors, preserving scan order.
            var nearest = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            string? Category(string? at)
            {
                if (at == null || at.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase)) return at;
                if (nearest.TryGetValue(at, out var cached)) return cached;
                var start = at;
                at = model.Parent.GetValueOrDefault(at);
                while (at != null && !at.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (nearest.TryGetValue(at, out var found)) { at = found; break; }
                    at = model.Parent.GetValueOrDefault(at);
                }
                nearest[start] = at;
                return at;
            }
            foreach (var (folder, files) in folderFiles)
            {
                var at = Category(model.Parent.GetValueOrDefault(RealKey(folder)));
                while (at != null)
                {
                    if (!categoryGroups.TryGetValue(at, out var groups)) categoryGroups[at] = groups = [];
                    groups.Add(files);
                    at = Category(model.Parent.GetValueOrDefault(at));
                }
            }
            categoriesBuilt = true;
        }
        return categoryGroups.GetValueOrDefault(key) ?? [];
    }

    // Selecting a folder lists its child folders first, then its direct files;
    // a virtual folder gathers everything filed under it (its subfolders and moved folders).
    // This runs on every folder click, search refinement and rating change over the
    // whole catalog, so keep the tight loop allocation-free and skip untouched checks.
    CancellationTokenSource? typingJob;
    // A single previous result, by reference. Only monotone substring refinements
    // in the same scope can reuse it. Field changes always start from the scope.
    sealed record SearchResult(List<Entry> Scope, Term[] Terms, List<Entry> Items, int Stars, int Min, bool Favorites)
    {
        public bool Covers(List<Entry> scope, Term[] terms, int stars, int min, bool favorites) =>
            ReferenceEquals(scope, Scope) && Stars == stars && Min == min && Favorites == favorites &&
            Terms.Length <= terms.Length && Terms.All(old => terms.Any(t => t.Field == old.Field &&
                (old == t || (old.Field is SearchField.Any or SearchField.File or SearchField.Tag or SearchField.Note) &&
                    t.Text.Contains(old.Text, StringComparison.OrdinalIgnoreCase))));
    }
    SearchResult? previousSearch;
    void InvalidateSearch()
    {
        previousSearch = null;
        typingJob?.Cancel();
    }

    List<Entry> FilterScope(string? key, FolderModel model)
    {
        List<Entry> scope;
        if (key == null) scope = entries;
        else if (key.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase))
            scope = folderFiles.GetValueOrDefault(key[2..]) ?? [];
        else
        {
            var groups = CategoryGroups(key, model);
            scope = new List<Entry>(groups.Sum(g => g.Count));
            foreach (var group in groups) scope.AddRange(group);
        }
        return scope;
    }

    // A synchronous path for explicit navigation and a cancellable path for typing.
    // Each chunk owns its result; merge in scan order without copying any paths.
    static List<Entry> FilterRows(List<Entry> scope, Term[] terms, int exact, int min, bool favorites, PathIndex? index, CancellationToken token, bool hasMetadata)
    {
        if (terms.Length == 0 && min == 0 && exact == 0 && !favorites) return scope;
        if (index != null && terms is [{ Field: SearchField.Any or SearchField.File } single] &&
            min == 0 && exact == 0 && !favorites && index.Extension.Contains(single.Text, single.Comparison))
        {
            // Copy contiguous runs once, only if a row actually drops out.
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(scope);
            List<Entry>? result = null;
            int start = 0;
            foreach (int i in index.Exceptions)
            {
                token.ThrowIfCancellationRequested();
                if (MatchesSearch(scope[i], terms)) continue;
                result ??= new(scope.Count);
                result.AddRange(span[start..i]);
                start = i + 1;
            }
            result?.AddRange(span[start..]);
            return result ?? scope;
        }
        var masks = index?.Masks;
        var term = terms.FirstOrDefault(t => t.Field is SearchField.Any or SearchField.File &&
            (t.Text.Length >= 2 || t.Comparison == StringComparison.Ordinal));
        var mask = masks == null || term.Text == null ? default : PathMask.Create(term.Text);
        if (mask == default) masks = null;
        bool pathOnly = !hasMetadata || term.Field == SearchField.File;
        int chunks = Math.Clamp(scope.Count / 12000, 1, Math.Min(12, Environment.ProcessorCount));
        var parts = new List<Entry>[chunks];
        void ScanPart(int part)
        {
            int start = part * scope.Count / chunks, end = (part + 1) * scope.Count / chunks;
            var matches = parts[part] = new List<Entry>(Math.Min(end - start, 256));
            for (int i = start; i < end; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                // For a path-only miss avoid touching the much larger Entry
                // heap. An Any term can also match tags or notes.
                if (masks != null && !masks[i].Covers(mask) &&
                    (pathOnly || scope[i].Tags.Length == 0 && scope[i].Note == null)) continue;
                var x = scope[i];
                if (exact > 0 ? x.Rating != exact : x.Rating < min) continue;
                if (favorites && !x.Favorite) continue;
                if (!MatchesSearch(x, terms)) continue;
                // Near-universal matches (e.g. parts of a common extension)
                // otherwise grow each worker's list through several large arrays.
                if (matches.Count == 256 && i - start < 320) matches.Capacity = end - start;
                matches.Add(x);
            }
        }
        if (chunks == 1)
        {
            ScanPart(0);
            return parts[0].Count == scope.Count ? scope : parts[0];
        }
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, ScanPart);
        int count = parts.Sum(p => p.Count);
        if (count == scope.Count) return scope;
        var items = new List<Entry>(count);
        foreach (var part in parts) items.AddRange(part);
        return items;
    }

    void Filter() => StartFilter(false);
    void StartFilter(bool typing)
    {
        searchTimer.Stop();
        typingJob?.Cancel();
        typingJob = null;
        ResetFileOrder();
        var model = BuildFolderModel();
        var key = SelectedFolderKey;
        if (key != null && !model.Parent.ContainsKey(key)) { library.LastFolder = null; key = null; }
        var tokens = SearchTerms(Search.Text);
        var scope = FilterScope(key, model);
        int stars = exact, min = minimum;
        bool favorites = favOnly;
        bool hasMetadata = library.Tags.Count != 0 || library.Notes.Count != 0;
        var previous = previousSearch;
        bool reuse = previous != null && previous.Covers(scope, tokens, stars, min, favorites);
        var candidates = reuse ? previous!.Items : scope;
        bool identical = reuse && previous!.Terms.SequenceEqual(tokens);
        // Prefer the indexed scan to an almost full, unindexed candidate set.
        if (!identical && pathIndex != null && ReferenceEquals(scope, entries) && candidates.Count > scope.Count * .8)
            candidates = scope;
        var index = ReferenceEquals(candidates, entries) ? pathIndex : null;
        void Publish(List<Entry> items)
        {
            previousSearch = tokens.Length > 0 && scope.Count >= 24000 ? new(scope, tokens, items, stars, min, favorites) : null;
            BindResults(items, key, model, tokens.Length == 0 && min == 0 && stars == 0 && !favorites);
        }
        if (identical) Publish(candidates);
        else if (typing && tokens.Length != 0 && candidates.Count >= 24000)
            FilterWhileTyping(token => FilterRows(candidates, tokens, stars, min, favorites, index, token, hasMetadata), Publish);
        else Publish(FilterRows(candidates, tokens, stars, min, favorites, index, default, hasMetadata));
    }

    async void FilterWhileTyping(Func<CancellationToken, List<Entry>> scanRows, Action<List<Entry>> publish)
    {
        using var job = typingJob = new();
        var token = job.Token;
        try
        {
            var items = await Task.Run(() => scanRows(token), token);
            if (!token.IsCancellationRequested) publish(items);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = "筛选失败  " + ex.Message; }
        finally { if (typingJob == job) typingJob = null; }
    }

    void BindResults(List<Entry> items, string? key, FolderModel model, bool unfiltered)
    {
        bool browse = key != null && unfiltered;
        int folderCount = 0;
        List<object>? rows = null;
        if (browse && model.Children.TryGetValue(key!, out var childKeys) && childKeys.Count > 0)
        {
            rows = [];
            rows.AddRange(BuildFolderRows(childKeys, model));
            folderCount = rows.Count;
            rows.AddRange(items);
        }
        UpdateUpButton(key, model);
        // The preview can still be decoding the restored file when the user
        // picks another row. A saved path is only an initial selection.
        var last = revealPath ?? (Files.SelectedItem as Entry)?.Path ?? resume?.Source;
        bool reveal = revealPath != null;
        revealPath = null;
        System.Collections.IList source = rows ?? (System.Collections.IList)items;
        bool sameSource = ReferenceEquals(source, Files.Snapshot);
        Entry? pick = items.FirstOrDefault();
        if (last != null && knownPaths.TryGetValue(last, out var candidate) &&
            (ReferenceEquals(items, entries) || items.Contains(candidate))) pick = candidate;
        // A renamed child is a new FolderRow, even when its key survives.
        object? selection = pick;
        if (!reveal && rows != null && Files.SelectedItem is FolderRow selectedFolder)
            selection = rows.Take(folderCount).Cast<FolderRow>().FirstOrDefault(row =>
                row.Key.Equals(selectedFolder.Key, StringComparison.OrdinalIgnoreCase)) ?? selection;
        bool changed = !sameSource || !ReferenceEquals(selection, Files.SelectedItem);
        BindFiles(source, selection);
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
        Location.ToolTip += "\n单击查看列表统计  Ctrl+I\n右键复制统计到表格  Ctrl+Shift+I";
        int shown = items.Count + folderCount;
        Location.Text = $"{title}    /    {items.Count:N0}" + (folderCount > 0 ? $"    ·    {folderCount} 个文件夹" : "");
        NoFiles.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = entries.Count == 0 ? "拖入音效文件夹，开始建立素材库" : "没有匹配的音效";
        EmptyAction.Content = entries.Count == 0 ? "添加文件夹" : key == null ? "清除筛选" : "查看全部音效";
        if (selection != null && (reveal || changed)) RevealSelection(selection);
        if (selection is not Entry) ClearPreview();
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
        var rows = new List<FolderRow>(childKeys.Count);
        foreach (var child in childKeys)
        {
            bool isVirtual = child.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase);
            var name = DisplayForKey(child, model);
            int subs = model.Children.TryGetValue(child, out var kids) ? kids.Count : 0;
            int sounds = isVirtual ? CategoryGroups(child, model).Sum(g => g.Count) : folderFiles.GetValueOrDefault(child[2..])?.Count ?? 0;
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


    // Stage tree edits away from the live model. Its virtual nodes point
    // into library.Folders, so a failed save must restore those exact objects.
    bool CommitFolderEdit(Action edit)
    {
        var folders = library.Folders;
        var parents = library.FolderParents;
        var names = library.FolderNames;
        var shortcuts = library.QuickAccess;
        var last = library.LastFolder;
        library.Folders = folders.Select(v => new VirtualFolder { Id = v.Id, Name = v.Name, Parent = v.Parent }).ToList();
        library.FolderParents = new(parents, parents.Comparer);
        library.FolderNames = new(names, names.Comparer);
        library.QuickAccess = [.. shortcuts];
        edit();
        if (!SaveLibrary())
        {
            library.Folders = folders;
            library.FolderParents = parents;
            library.FolderNames = names;
            library.QuickAccess = shortcuts;
            library.LastFolder = last;
            return false;
        }
        InvalidateFolderModel();
        return true;
    }

    void ClearFolderAlias(string path) => RenameFolder(RealKey(path), ActualFolderName(path));
    string? NaturalParent(string path, FolderModel model)
    {
        if (library.Roots.Contains(path, StringComparer.OrdinalIgnoreCase)) return null;
        var parent = Path.GetDirectoryName(path);
        return parent != null && model.RealPaths.Contains(parent) ? RealKey(parent) : null;
    }
    // A detached folder can now contain its original parent. Restoration
    // needs the same cycle check as a drag onto that parent.
    void RestoreFolderPosition(string key) => TryMoveFolder(key, NaturalParent(key[2..], BuildFolderModel()));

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
        clean = Library.LimitText(clean, 80);
        string id;
        do { id = Guid.NewGuid().ToString("N")[..8]; } while (FindVirtual(id) != null);
        if (!CommitFolderEdit(() => library.Folders.Add(new VirtualFolder { Id = id, Name = clean, Parent = parentKey })))
            return "";
        BuildTree(VirtualKey(id));
        if (parentKey != null && string.Equals(SelectedFolderKey, parentKey, StringComparison.OrdinalIgnoreCase)) Filter();
        return VirtualKey(id);
    }
    void BeginCreateFolder(string? parentKey)
    {
        var key = CreateVirtualFolder(parentKey, null);
        if (key.Length > 0) BeginRenameKey(key);
    }

    bool RenameFolder(string key, string name)
    {
        key = Library.NormalizeFolderKey(key) ?? "";
        name = (name ?? "").Trim();
        if (name.Length == 0) return false;
        name = Library.LimitText(name, 80);
        if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var v = FindVirtual(key[2..]); if (v == null) return false;
            if (v.Name == name) return true;
            if (!CommitFolderEdit(() => FindVirtual(v.Id)!.Name = name)) return false;
        }
        else if (key.StartsWith(Library.RealPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var path = key[2..];
            if (!BuildFolderModel().Parent.ContainsKey(key)) return false;
            var actual = ActualFolderName(path);
            if (!CommitFolderEdit(() =>
            {
                if (name.Equals(actual, StringComparison.OrdinalIgnoreCase)) library.FolderNames.Remove(path);
                else library.FolderNames[path] = name;
            })) return false;
        }
        else return false;
        BuildTree(key);
        BuildQuickAccess();
        RefilterEdited();
        return true;
    }
    void BeginRenameKey(string key)
    {
        if (TreeItemFor(key) is { } node) BeginRename(node);
    }
    void BeginRename(TreeViewItem node)
    {
        if (node.Header is not StackPanel label || label.Children.Count < 2 || label.Children[1] is not TextBlock old) return;
        if (node.Tag is not string key) return;
        var box = new TextBox
        {
            Text = old.Text, Foreground = Paint.White, CaretBrush = Paint.White, Background = Themes.Ink("Plot"),
            BorderBrush = Paint.Mint, BorderThickness = new Thickness(1), Padding = new Thickness(2, 0, 2, 0),
            MinWidth = 90, MaxWidth = 220, FontSize = FontSize, VerticalContentAlignment = VerticalAlignment.Center
        };
        label.Children.RemoveAt(1);
        label.Children.Insert(1, box);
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
        if (!CommitFolderEdit(() =>
        {
            var key = VirtualKey(v.Id);
            var parent = v.Parent;
            foreach (var child in library.Folders)
                if (string.Equals(child.Parent, key, StringComparison.OrdinalIgnoreCase)) child.Parent = parent;
            foreach (var path in library.FolderParents.Keys.ToList())
                if (string.Equals(library.FolderParents[path], key, StringComparison.OrdinalIgnoreCase))
                    library.FolderParents.Remove(path); // restore natural location
            library.Folders.Remove(FindVirtual(id)!);
            library.QuickAccess.RemoveAll(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(SelectedFolderKey, key, StringComparison.OrdinalIgnoreCase))
                library.LastFolder = parent;
        })) return false;
        if (string.Equals(treeSelection, VirtualKey(v.Id), StringComparison.OrdinalIgnoreCase)) treeSelection = v.Parent;
        BuildTree();
        BuildQuickAccess();
        Filter();
        return true;
    }
    void DeleteVirtualFolderWithPrompt(string key)
    {
        var v = FindVirtual(key[2..]); if (v == null) return;
        var answer = MessageBox.Show(this, $"删除分类文件夹「{v.Name}」？\n只会移出本机索引，不会删除磁盘文件或音效。",
            "删除文件夹", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) DeleteVirtualFolder(key);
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
                if (at.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    Status.Text = "无法移动到自己的子文件夹，请先移出原父文件夹";
                    return false;
                }
                at = model.Parent.TryGetValue(at, out var p) ? p : null;
            }
        }
        if (!CommitFolderEdit(() =>
        {
            if (key.StartsWith(Library.VirtualPrefix, StringComparison.OrdinalIgnoreCase))
            {
                FindVirtual(key[2..])!.Parent = targetKey;
            }
            else
            {
                var path = key[2..];
                string? natural = NaturalParent(path, model);
                if (string.Equals(natural, targetKey, StringComparison.OrdinalIgnoreCase)) library.FolderParents.Remove(path);
                else library.FolderParents[path] = targetKey ?? "";
            }
        })) return false;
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
        if (dropFolder != null) dropFolder.Background = Themes.Ink("DropFill");
    }

    // ---- Selection helpers ----

    void ResetListFilters()
    {
        composing = false;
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
        if (TreeItemFor(key) is not { } node) return false;
        for (var p = node.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
        treeSelection = key;
        if (node.IsSelected) { library.LastFolder = key; SaveLibrary(); Filter(); }
        else node.IsSelected = true;
        node.BringIntoView();
        return true;
    }
    void RevealEntry(string path)
    {
        var entry = knownPaths.GetValueOrDefault(path);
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
        if (!BuildFolderModel().Parent.ContainsKey(key)) { Status.Text = "未找到文件夹  " + key; return; }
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
        if (!SaveLibrary()) { library.QuickAccess.RemoveAt(library.QuickAccess.Count - 1); return; }
        BuildQuickAccess();
    }
    void RemoveQuickAccess(string value)
    {
        int index = library.QuickAccess.FindIndex(p => p.Equals(value, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        var saved = library.QuickAccess[index];
        library.QuickAccess.RemoveAt(index);
        if (!SaveLibrary()) { library.QuickAccess.Insert(index, saved); return; }
        BuildQuickAccess();
    }
    void QuickAccessToggleClick(object sender, RoutedEventArgs e)
    {
        library.QuickAccessOpen = !library.QuickAccessOpen;
        if (!SaveLibrary()) { library.QuickAccessOpen = !library.QuickAccessOpen; return; }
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
            bool folder = Library.IsFolderKey(saved);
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
                    Foreground = isVirtual ? Paint.Mint : Themes.Ink("Warning"),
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
                bool exists = knownPaths.ContainsKey(saved);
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
