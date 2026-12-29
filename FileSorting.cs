using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;

namespace CYEKSoundFactory;

// Keep one default view for the grid. Each publication swaps only a
// read-only snapshot, so cancelled sorts can finish reading their own list.
// IList lets WPF index the snapshot without materializing another copy.
public sealed class SoundGrid : DataGrid
{
    sealed class Results : IList, IEnumerable<object>, INotifyCollectionChanged
    {
        public IList Rows { get; private set; } = Array.Empty<object>();
        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void Replace(IList rows)
        {
            lastIndex = -1;
            Rows = rows;
            CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Reset));
        }

        int lastIndex = -1;
        public int Count => Rows.Count;
        public object? this[int index] { get => Rows[index]; set => throw new NotSupportedException(); }
        // WPF asks for the same row repeatedly when restoring selection
        // and revealing it. Retain only an index into this snapshot.
        public int IndexOf(object? value)
        {
            if (lastIndex >= 0 && ReferenceEquals(Rows[lastIndex], value)) return lastIndex;
            return lastIndex = Rows.IndexOf(value);
        }
        public bool Contains(object? value) => IndexOf(value) >= 0;
        public IEnumerator<object> GetEnumerator() => ((IEnumerable<object>)Rows).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => Rows.GetEnumerator();
        public void CopyTo(Array array, int index) => Rows.CopyTo(array, index);
        public bool IsReadOnly => true;
        public bool IsFixedSize => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }

    readonly Results results = new();
    internal IList Snapshot => results.Rows;

    // A Reset discards WPF's recycling queue. Retain only detached rows
    // cleared during that notification, never rows recycled by scrolling.
    readonly Stack<DataGridRow> spare = new();
    bool replacing;

    internal void Replace(IList rows)
    {
        if (ReferenceEquals(Snapshot, rows)) return;
        replacing = true;
        try
        {
            results.Replace(rows);
            if (ItemsSource == null) ItemsSource = results;
        }
        finally { replacing = false; }
    }

    protected override void ClearContainerForItemOverride(System.Windows.DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        if (replacing && spare.Count < 48 && element is DataGridRow row) spare.Push(row);
    }

    protected override System.Windows.DependencyObject GetContainerForItemOverride()
    {
        while (spare.TryPop(out var row))
            if (System.Windows.Media.VisualTreeHelper.GetParent(row) == null) return row;
        return base.GetContainerForItemOverride();
    }
}

public partial class MainWindow
{
    readonly List<SortDescription> fileOrder = [];
    CancellationTokenSource? sortJob;
    bool preservingSelection;

    // WPF temporarily clears SelectedItem on rebinding. If the very same object
    // survives, keep its pending decode, playhead and selection range alive.
    void BindFiles(IList rows, object? selected)
    {
        if (!ReferenceEquals(rows, Files.Snapshot) || !ReferenceEquals(selected, Files.SelectedItem))
        {
            revealOperation?.Abort();
            revealOperation = null;
        }
        preservingSelection = selected != null && ReferenceEquals(selected, Files.SelectedItem);
        try
        {
            Files.Replace(rows);
            if (!ReferenceEquals(selected, Files.SelectedItem)) Files.SelectedItem = selected;
        }
        finally { preservingSelection = false; }
    }

    // Coalesce row reveals before the next render. ScrollIntoView forces
    // synchronous container generation, even for an already obsolete result.
    System.Windows.Threading.DispatcherOperation? revealOperation;
    void RevealSelection(object item)
    {
        revealOperation?.Abort();
        revealOperation = Dispatcher.InvokeAsync(() =>
        {
            revealOperation = null;
            if (ReferenceEquals(item, Files.SelectedItem)) Files.ScrollIntoView(item);
        }, System.Windows.Threading.DispatcherPriority.DataBind);
    }

    async void SortColumn(object? sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        await SortFiles(e.Column, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    Task SortFiles(DataGridColumn column, bool append)
    {
        FlushSearch();
        var key = column.SortMemberPath;
        int index = fileOrder.FindIndex(s => s.PropertyName == key);
        var direction = index >= 0 && fileOrder[index].Direction == ListSortDirection.Ascending
            ? ListSortDirection.Descending : ListSortDirection.Ascending;
        if (!append) { fileOrder.Clear(); index = -1; }
        if (index < 0) fileOrder.Add(new(key, direction));
        else fileOrder[index] = new(key, direction);
        return ApplyFileOrder();
    }

    void RefilterEdited()
    {
        // Editing a row may remove it from the results. Keep the remaining
        // rows in the user's column order unless a new query is pending.
        if (fileOrder.Count == 0 || typingJob != null || searchTimer.IsEnabled) { Filter(); return; }
        var order = fileOrder.ToArray();
        Filter();
        fileOrder.AddRange(order);
        _ = ApplyFileOrder();
    }

    void ResetFileOrder()
    {
        sortJob?.Cancel();
        if (fileOrder.Count == 0) return;
        fileOrder.Clear();
        foreach (var column in Files.Columns) column.SortDirection = null;
    }

    async Task ApplyFileOrder()
    {
        sortJob?.Cancel();
        if (Files.Snapshot is not IEnumerable<object> source) return;
        var order = fileOrder.ToArray();
        var strings = StringComparer.Create(Files.Items.Culture ?? System.Globalization.CultureInfo.CurrentCulture, false);
        using var job = sortJob = new();
        var token = job.Token;
        try
        {
            // Filter publishes a fresh collection on changes. Only read its plain
            // rows here, never the thread-affine DataGrid or CollectionView.
            var rows = await Task.Run(() =>
            {
                // PLINQ does not guarantee a stable order. Break cultural
                // ties by original position, including on a descending sort.
                if (order is [{ PropertyName: nameof(Entry.Name) } name] &&
                    source is IReadOnlyList<object> list && list.Count >= 65536 && Environment.ProcessorCount >= 4)
                {
                    int offset = 0;
                    while (offset < list.Count && list[offset] is FolderRow) offset++;
                    var indices = ParallelEnumerable.Range(offset, list.Count - offset)
                        .WithDegreeOfParallelism(Math.Min(4, Environment.ProcessorCount)).WithCancellation(token);
                    string Key(int i) => ((Entry)list[i]).Name;
                    var byName = name.Direction == ListSortDirection.Ascending
                        ? indices.OrderBy(Key, strings) : indices.OrderByDescending(Key, strings);
                    var result = new object[list.Count];
                    for (int i = 0; i < offset; i++) result[i] = list[i];
                    foreach (int i in byName.ThenBy(i => i)) result[offset++] = list[i];
                    return result;
                }
                IOrderedEnumerable<Entry>? sorted = null;
                var sounds = source.OfType<Entry>().Select(x =>
                {
                    token.ThrowIfCancellationRequested();
                    return x;
                });
                foreach (var sort in order)
                {
                    bool desc = sort.Direction == ListSortDirection.Descending;
                    IOrderedEnumerable<Entry> By<T>(Func<Entry, T> select, IComparer<T>? comparer = null)
                    {
                        var cmp = comparer ?? Comparer<T>.Default;
                        var cancellable = Comparer<T>.Create((a, b) =>
                        {
                            token.ThrowIfCancellationRequested();
                            return desc ? cmp.Compare(b, a) : cmp.Compare(a, b);
                        });
                        return sorted == null ? sounds.OrderBy(select, cancellable) : sorted.ThenBy(select, cancellable);
                    }
                    sorted = sort.PropertyName switch
                    {
                        nameof(Entry.Name) => By(x => x.Name, strings),
                        nameof(Entry.Format) => By(x => x.Format, strings),
                        nameof(Entry.Channels) => By(x => x.Channels),
                        nameof(Entry.Seconds) => By(x => x.Seconds),
                        nameof(Entry.Rate) => By(x => x.Rate),
                        nameof(Entry.Bits) => By(x => x.Bits),
                        nameof(Entry.Rating) => By(x => x.Rating),
                        _ => throw new InvalidOperationException("未知排序列")
                    };
                }
                return source.TakeWhile(row => row is FolderRow).Concat(sorted!).ToArray();
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(source, Files.Snapshot)) return;
            var selected = Files.SelectedItem;
            BindFiles(rows, selected);
            foreach (var column in Files.Columns)
            {
                int i = fileOrder.FindIndex(s => s.PropertyName == column.SortMemberPath);
                column.SortDirection = i >= 0 ? fileOrder[i].Direction : null;
            }
            if (selected != null) RevealSelection(selected);
        }
        // Array.Sort can wrap cancellation from a comparer in InvalidOperationException.
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ResetFileOrder(); Status.Text = "排序失败  " + ex.Message; }
        finally { if (sortJob == job) sortJob = null; }
    }
}
