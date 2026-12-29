using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CYEKSoundFactory;

partial class Checks
{
    const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Instance;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static List<WeakReference> ChurnJobs()
    {
        var renew = typeof(MainWindow).GetMethod("RenewJob", Private)!;
        object[] job = [new CancellationTokenSource()];
        var refs = new List<WeakReference>();
        for (int i = 0; i < 20000; i++)
        {
            if (i % 100 == 0) refs.Add(new(job[0]));
            var token = ((CancellationTokenSource)job[0]).Token;
            renew.Invoke(null, job);
            if (!token.IsCancellationRequested) throw new Exception("Missed cancellation");
        }
        return refs;
    }

    static void CheckSearchIndex()
    {
        var type = typeof(MainWindow);
        var build = type.GetNestedType("PathIndex", Private)!.GetMethod("Build")!;
        var parse = type.GetMethod("SearchTerms", Private)!;
        var filter = type.GetMethod("FilterRows", Private)!;
        foreach (int stride in new[] { 2, 29 })
        {
            var rows = Enumerable.Range(0, 24010).Select(i =>
            {
                string file = i % 7 == 1 ? "魔法" : i % 5 == 2 ? "Water" : i % 11 == 3 ? "🌊" : "hit";
                string ext = i % stride == 0 ? "flac" : "WaV";
                return new Entry($"水/{file}{i}.{ext}", 1, 2, 1, 48000, 2, 24)
                {
                    Tags = i % 13 == 0 ? ["魔法", "WA"] : [],
                    Note = i % 17 == 0 ? "water" : null,
                    Favorite = i % 9 == 0,
                    Rating = i % 6
                };
            }).ToList();
            var index = build.Invoke(null, [rows, CancellationToken.None]);
            foreach (string word in new[] { "W", "wa", ".wAv", "文件名:Wa", "wa 缺少:标签", "魔", "魔法", "文件名:水", "水", "🌊", "标签:魔" })
            {
                var terms = parse.Invoke(null, [word]);
                List<Entry> Run(object? lookup, int min, bool fav) =>
                    (List<Entry>)filter.Invoke(null, [rows, terms, 0, min, fav, lookup, CancellationToken.None, true])!;
                foreach (var (min, fav) in new[] { (0, false), (2, true) })
                    if (!Run(index, min, fav).SequenceEqual(Run(null, min, fav)))
                        throw new Exception($"Indexed result mismatch {word} {stride} {min}");
            }
            Check(true, $"indexed search preserves order, CJK, metadata and extension exceptions at stride {stride}");
        }
        // Exactly 10% outliers still use the fast path. An additional
        // exception disables it. Compare every position to an independent scan.
        foreach (string extension in new[] { "wav", "水声", "" })
        foreach (int exceptions in new[] { 2400, 2401 })
        {
            var rows = Enumerable.Range(0, 24000).Select(i =>
            {
                string folder = i % 5 == 0 ? @"R:\wa水\魔法" : @"V:\test";
                string stem = i % 3 == 0 ? "hit" : i % 7 == 0 ? "Water" : "音效";
                string suffix = i < exceptions ? (i % 2 == 0 ? ".flac" : "") :
                    extension == "" ? "" : "." + (i % 2 == 0 ? extension : extension.ToUpperInvariant());
                return new Entry($@"{folder}\{(i % 101 == 0 && suffix.Length > 0 ? "" : stem + i)}{suffix}", 1, 2, 1, 48000, 2, 24);
            }).ToList();
            var index = build.Invoke(null, [rows, CancellationToken.None])!;
            var excluded = (int[])index.GetType().GetProperty("Exceptions")!.GetValue(index)!;
            if (excluded.Length != (exceptions == 2400 && extension != "" ? 2400 : 0)) throw new Exception("extension fallback");
            string collision = Enumerable.Range(0x4e00, 0x5000).Select(n => (char)n)
                .First(c => c != '水' && ((c ^ (c >> 4) ^ '水' ^ ('水' >> 4)) & 15) == 0).ToString();
            foreach (var word in new[] { ".", "wa", ".WaV", "AV", "atE", "WATER", "Hit", "水", "水声", "魔法", "声", ".水", collision })
            foreach (bool file in new[] { true, false })
            {
                var terms = parse.Invoke(null, ["   " + (file ? "文件名:" : "") + word + "  "]);
                var actual = (List<Entry>)filter.Invoke(null, [rows, terms, 0, 0, false, index, CancellationToken.None, false])!;
                if (!actual.SequenceEqual(rows.Where(x => (file ? x.FileName : x.Path).Contains(word, StringComparison.OrdinalIgnoreCase))))
                    throw new Exception($"Path match {extension} {exceptions} {file} {word}");
            }
            Check(true, $"exact order for hidden files, folder hits, mask collisions, spaces and '{extension}' with {exceptions} exceptions");
        }
    }

    static void CheckSessionRollback(string home, Clip clip)
    {
        var write = typeof(MainWindow).GetMethod("WriteSession", Private)!;
        var folder = Path.Combine(home, "UpdateBackup");
        var json = Path.Combine(folder, "session.json");
        var input = Path.Combine(folder, "rack.f32");
        if (!File.Exists(Path.Combine(home, "library.json"))) new Library().Save();
        var original = new Session { Name = clip.Name };
        write.Invoke(null, [original, clip]);
        var before = File.ReadAllBytes(input);
        var settings = Path.Combine(folder, "library.json");
        var oldSettings = File.ReadAllBytes(settings);
        var currentSettings = Path.Combine(home, "library.json");
        File.AppendAllText(currentSettings, " ");
        using (File.Open(json, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            foreach (Clip? replacement in new Clip?[] { clip.Slice(0, .25), null })
            {
                bool failed = false;
                try { write.Invoke(null, [new Session(), replacement]); }
                catch (TargetInvocationException e) when (e.InnerException is IOException or UnauthorizedAccessException) { failed = true; }
                Check(failed && File.ReadAllBytes(input).SequenceEqual(before) &&
                    Library.Load<Session>("UpdateBackup/session.json").Name == clip.Name &&
                    !Directory.EnumerateFiles(folder, "*.tmp*").Any(),
                    "failed session commit restores previous input after " + (replacement == null ? "clear" : "replace"));
                Check(File.ReadAllBytes(settings).SequenceEqual(oldSettings), "failed session commit restores the matching library backup");
            }
        }
        using (File.Open(input, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool failed = false;
            try { write.Invoke(null, [original, clip]); }
            catch (TargetInvocationException e) when (e.InnerException is IOException or UnauthorizedAccessException) { failed = true; }
            Check(failed && File.ReadAllBytes(settings).SequenceEqual(oldSettings) && File.ReadAllBytes(input).SequenceEqual(before) &&
                !Directory.EnumerateFiles(folder, "*.tmp*").Any(), "locked rack leaves all earlier backup files untouched");
        }
        write.Invoke(null, [original, clip]);
        Check(File.ReadAllBytes(settings).SequenceEqual(File.ReadAllBytes(currentSettings)), "retry commits the new library backup");
        File.Delete(json);
        File.Delete(input);
    }

    static void CheckInterruptedWrites(string file, float[] samples)
    {
        var field = typeof(PeakCache).GetField("entries", Private)!;
        bool Has(string key) => PeakCache.Get(key, 1, 2, 1) is { Length: PeakCache.Bins };
        using (var tail = File.Open(file, FileMode.Append)) tail.Write([5, 0, 0, 0, 65, 66]);
        PeakCache.Put("after", 1, 2, 1, samples);
        field.SetValue(null, null);
        Check(Has("last") && Has("after"), "partial external write repaired before next append without restarting");
        using (var tail = File.Open(file, FileMode.Append)) tail.Write([1, 0, 0, 0, 0]);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            field.SetValue(null, null);
            Check(Has("after"), "torn read-only cache preserves the valid prefix");
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        PeakCache.Put("after-readonly", 1, 2, 1, samples);
        field.SetValue(null, null);
        Check(Has("after-readonly") && Has("after"), "cache repairs a protected tail when write access returns");
        var valid = File.ReadAllBytes(file);
        PeakCache.Put("bad\0key", 1, 2, 1, samples);
        PeakCache.Put("bad\ud800", 1, 2, 1, samples);
        PeakCache.Put("bad", -1, 2, 1, samples);
        Check(File.ReadAllBytes(file).SequenceEqual(valid), "invalid cache keys and timestamps cannot alias a real entry");

        // Two independent static maps and locks, sharing only the temporary file.
        // The collectible context must be fully collected again: WPF resolves pack resources by
        // enumerating loaded assemblies, and a lingering second CYEKSoundFactory copy shadows it.
        var cacheCopy = RunConcurrentCache(samples);
        for (int i = 0; i < 10 && cacheCopy.IsAlive; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
        }
        Check(!cacheCopy.IsAlive, "collectible cache copy is released before any WPF window loads");
        field.SetValue(null, null);
        Check(Has("after") && Enumerable.Range(0, 32).All(i => Has("other-" + i) && Has("local-" + i)),
            "two independent cache instances append complete records and preserve the prefix");
        var lookup = typeof(PeakCache).GetMethod("TryMemory", Private)!.CreateDelegate<Func<Entry, float[]?>>();
        var hit = new Entry("after", 1, 2, 1, 44100, 1, 16);
        var gate = typeof(PeakCache).GetField("gate", Private)!.GetValue(null)!;
        lock (gate)
        {
            var read = Task.Run(() => lookup(hit));
            Check(read.Wait(2000) && read.Result == null, "UI cache lookup never waits behind a writer");
        }
        Check(lookup(hit) is { Length: 96 }, "warm lookup serves a matching channel row");
        field.SetValue(null, null);
        Check(lookup(hit) == null && field.GetValue(null) == null, "cold UI lookup does not start a disk read");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RunConcurrentCache(float[] samples)
    {
        var context = new AssemblyLoadContext("second-cache", isCollectible: true);
        var weak = new WeakReference(context);
        try
        {
            var other = context.LoadFromAssemblyPath(typeof(PeakCache).Assembly.Location).GetType(typeof(PeakCache).FullName!)!;
            var put = other.GetMethod("Put")!;
            Parallel.Invoke(() =>
            {
                for (int i = 0; i < 32; i++) put.Invoke(null, ["other-" + i, 1L, 2L, 1, samples]);
            }, () =>
            {
                for (int i = 0; i < 32; i++) PeakCache.Put("local-" + i, 1, 2, 1, samples);
            });
        }
        finally { context.Unload(); }
        return weak;
    }

    static void CheckIndexRecovery(string path, string root, Entry hit, byte[] good)
    {
        List<Entry> Scan() => Library.Scan([root], new SyncProgress(), default).Items;
        var legacy = Path.Combine(Library.Home, "index.json");
        File.Delete(path);
        Library.Store("index.json", new object[] { new { Rate = "bad" },
            new Entry(hit.Path, hit.Modified, hit.Bytes, 12.345, 48000, 1, 24), new { Path = "bad" } });
        Check(Scan().Single(x => x.Path == hit.Path).Seconds == 12.345 && !File.Exists(legacy),
            "one incompatible legacy record does not discard a valid cached header");
        var clean = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [.. clean, 9, 7]);
        Check(Scan().Single(x => x.Path == hit.Path).Seconds == 12.345 && File.ReadAllBytes(path).SequenceEqual(clean),
            "trailing garbage repaired without probing a valid prefix");
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        using (var writer = new BinaryWriter(file))
        {
            file.Position = 8;
            writer.Write(3);
            file.Position = file.Length;
            writer.Write(hit.Path.ToUpperInvariant());
            writer.Write(hit.Modified); writer.Write(hit.Bytes); writer.Write(888d);
            writer.Write(48000); writer.Write(1); writer.Write(24);
        }
        Check(Scan().Single(x => x.Path == hit.Path).Rate == 32000 && File.ReadAllBytes(path).SequenceEqual(good),
            "conflicting case-insensitive duplicate triggers a fresh probe and canonical rewrite");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool failed = false;
            try { Library.Scan([], new SyncProgress(), default); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            Check(failed && File.ReadAllBytes(path).SequenceEqual(good) &&
                !Directory.EnumerateFiles(Library.Home, "index.bin*.tmp").Any(), "failed index replacement leaves no partial file");
        }
        var bad = Directory.CreateDirectory(Path.Combine(Library.Home, "invalid-only")).FullName;
        File.WriteAllText(Path.Combine(bad, "bad.wav"), "broken");
        var empty = Library.Scan([bad], new SyncProgress(), default);
        Check(empty.Items.Count == 0 && empty.Failed == 1 && new FileInfo(path).Length == 12,
            "all-invalid scan publishes a valid empty index");
        File.WriteAllBytes(path, good);
    }

    static void DuringDialog(MainWindow window, Action open, string title, Action<Window> test)
    {
        Exception? failure = null;
        bool seen = false;
        _ = window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(x => x.Title == title);
            if (dialog == null) return;
            try { seen = true; test(dialog); }
            catch (Exception e) { failure = e; }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        open();
        if (failure != null) throw new Exception(title, failure);
        if (!seen) throw new Exception("Missing dialog " + title);
    }

    static void CheckEditor(MainWindow w, Entry item, string path, Action edit)
    {
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        DuringDialog(w, edit, "标签与备注", dialog =>
        {
            var content = (StackPanel)dialog.Content;
            var fields = content.Children.OfType<Border>().Select(b => (TextBox)b.Child).ToArray();
            var box = content.Children.OfType<CheckBox>().Single();
            var save = content.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
            fields[0].Text = "未保存，测试"; fields[1].Text = "重试 123"; box.IsChecked = false;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.IsVisible && fields[0].Text == "未保存，测试" && fields[1].Text == "重试 123" && box.IsChecked == false &&
                content.Children.OfType<TextBlock>().Any(t => t.Text.Contains("保存设置失败")) &&
                item.Favorite && item.Note == "测试备注", "failed save keeps editor, input and retry available");
            held.Dispose();
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!dialog.IsVisible && item.Tags.SequenceEqual(["未保存", "测试"]) && item.Note == "重试 123" &&
                !item.Favorite && Library.Load<Library>("library.json").Notes[item.Path] == item.Note,
                "retry commits the original pending edits and closes the dialog");
        });
    }

    static RenderTargetBitmap RenderCell(FrameworkElement cell, int dpi = 96)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(cell.ActualWidth * dpi / 96),
            (int)Math.Ceiling(cell.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(cell);
        return bitmap;
    }

    static int Pixel(RenderTargetBitmap bitmap, int x, int y)
    {
        int[] data = new int[1];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), data, 4, 0);
        return data[0];
    }

    static void CheckTemplateValues(DataGrid grid, object row)
    {
        var item = row as Entry;
        var presenter = (ContentPresenter)grid.Columns[0].GetCellContent(row)!;
        var name = (DockPanel)VisualTreeHelper.GetChild(presenter, 0);
        Check(name.DataContext == row && name.ToolTip as string == (item?.Path ?? ((FolderRow)row).Tip) &&
            name.Children.OfType<Heart>().Any() == (item != null) &&
            name.Children.OfType<TextBlock>().Any(t => t.Text == (item?.FileName ?? ((FolderRow)row).Name)),
            "recycled name template follows the current folder or sound");
        foreach (int i in new[] { 0, 3, 8 })
        {
            var column = grid.Columns[i];
            string expected = i == 0 ? item?.FileName ?? ((FolderRow)row).Name : i == 3 ? item?.TagsText ?? "" : item?.Rating.ToString() ?? "";
            var peer = new System.Windows.Automation.Peers.DataGridCellItemAutomationPeer(row, column);
            var value = ((System.Windows.Automation.Provider.IValueProvider)peer).Value;
            var copied = column.OnCopyingCellClipboardContent(row);
            Check(value == expected && copied as string == expected, $"template column {i} exposes '{expected}' to automation and copy");
        }
    }

    static async Task CheckLargeNameSort(MainWindow w, DataGrid grid)
    {
        var folder = new FolderRow { Key = "v:sample", Name = "Folder" };
        object[] rows = [folder, .. Enumerable.Range(0, 66000).Select(i =>
            new Entry($@"C:\{i}\{(i % 3 == 0 ? "水" : "Hi")}{i % 13}.wav", 1, 2, 1, 48000, 2, 24))];
        var old = typeof(SoundGrid).GetProperty("Snapshot", Private)!.GetValue(grid);
        var selected = grid.SelectedItem;
        var bind = typeof(MainWindow).GetMethod("BindFiles", Private)!;
        var sort = typeof(MainWindow).GetMethod("SortFiles", Private)!;
        var comparer = StringComparer.Create(grid.Items.Culture ?? System.Globalization.CultureInfo.CurrentCulture, false);
        try
        {
            bind.Invoke(w, [rows, folder]);
            Task Sort() => (Task)sort.Invoke(w, [grid.Columns[0], false])!;
            var cancelled = Sort();
            await Sort();
            await cancelled;
            var expected = rows.Skip(1).Cast<Entry>().OrderByDescending(x => x.Name, comparer).ToArray();
            Check(grid.SelectedItem == folder && grid.Items[0] == folder &&
                grid.Columns[0].SortDirection == System.ComponentModel.ListSortDirection.Descending &&
                grid.Items.Cast<object>().Skip(1).SequenceEqual(expected), "rapid large name sorts keep pinned folder and stable cultural ties");
            await Sort();
            Check(grid.Items.Cast<object>().Skip(1).SequenceEqual(expected.OrderBy(x => x.Name, comparer)) &&
                grid.SelectedIndex == 0, "ascending large name sort reads the previous array snapshot");
        }
        finally
        {
            typeof(MainWindow).GetMethod("ResetFileOrder", Private)!.Invoke(w, null);
            bind.Invoke(w, [old, selected]);
        }
    }

    static void CheckTextInheritance(DataGrid grid, Entry item)
    {
        var column = (SoundTextColumn)grid.Columns[6];
        var generate = typeof(SoundTextColumn).GetMethod("GenerateElement", Private)!;
        foreach (bool early in new[] { true, false })
        {
            var parent = new Border();
            if (early) parent.DataContext = item;
            var text = (TextBlock)generate.Invoke(column, [new DataGridCell(), item])!;
            parent.Child = text;
            if (!early) parent.DataContext = item;
            Check(text.Text == item.SampleRate, $"technical cell inherits row before attachment={early}");
            parent.DataContext = null;
            Check(text.Text == "", "null context clears recycled technical text");
            parent.DataContext = item;
            parent.DataContext = new FolderRow();
            Check(text.Text == "", "folder context clears recycled technical text");
        }
    }

    static void CheckSoundText(DataGrid grid, object item)
    {
        var entry = item as Entry;
        foreach (int i in new[] { 2, 4, 5, 6, 7 })
        {
            var column = (SoundTextColumn)grid.Columns[i];
            var expected = i switch
            {
                2 => entry?.ChannelCount, 4 => entry?.Duration, 5 => entry?.Format,
                6 => entry?.SampleRate, _ => entry?.Depth
            } ?? "";
            var text = (TextBlock)column.GetCellContent(item)!;
            var peer = new System.Windows.Automation.Peers.DataGridCellItemAutomationPeer(item, column);
            var value = ((System.Windows.Automation.Provider.IValueProvider)peer).Value;
            var copied = column.OnCopyingCellClipboardContent(item);
            if (text.Text != expected || value != expected || copied as string != expected)
                throw new Exception($"Column {i}: expected '{expected}', rendered '{text.Text}', automation '{value}', clipboard '{copied}'");
        }
    }

    static async Task CheckBusySpark(Spark spark, Entry target)
    {
        var gate = typeof(PeakCache).GetField("gate", Private)!.GetValue(null)!;
        var timer = (System.Windows.Threading.DispatcherTimer)typeof(Spark).GetField("delay", Private)!.GetValue(spark)!;
        var visible = typeof(Spark).GetField("visible", Private)!;
        var item = new Entry(target.Path, target.Modified, target.Bytes, target.Seconds, target.Rate, target.Channels, target.Bits);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            lock (gate) { entered.Set(); release.Wait(5000); }
        });
        try
        {
            Check(entered.Wait(3000), "cache writer owns lock before thumbnail recycle");
            spark.DataContext = item;
            Check(timer.IsEnabled && visible.GetValue(spark) == null && !writer.IsCompleted,
                "busy memory lookup falls back to timer without showing the previous thumbnail");
            for (int i = 0; i < 50 && timer.IsEnabled; i++) await Task.Delay(10);
            Check(!timer.IsEnabled && typeof(Spark).GetField("pending", Private)!.GetValue(spark) != null,
                "deferred thumbnail lookup runs off the UI thread");
        }
        finally { release.Set(); await writer; }
        for (int i = 0; i < 100 && item.Peaks == null; i++) await Task.Delay(20);
        Check(item.Peaks is { Length: 192 } && ReferenceEquals(visible.GetValue(spark), item.Peaks),
            "thumbnail appears after cache writer releases the lock");
    }

    static void CheckGridThemes(MainWindow w, DataGrid grid, Action<string> apply)
    {
        var initial = Themes.Current.Id;
        var hover = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", Private)!.GetValue(null)!;
        var active = (DependencyPropertyKey)typeof(System.Windows.Controls.Primitives.Selector)
            .GetField("IsSelectionActivePropertyKey", Private)!.GetValue(null)!;
        DataGridRow Row(int i) => (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(i)!;
        bool Styled(int i, string bg, bool selected = false)
        {
            var row = Row(i);
            return row.IsSelected == selected && row.Background == grid.FindResource(bg) &&
                row.BorderBrush == grid.FindResource(selected ? "AccentInk" : "Line") &&
                row.BorderThickness == new Thickness(3, 0, 0, selected ? 0 : 1) &&
                VisualTreeHelper.GetChild(row, 0) is Border border && border.Background == row.Background &&
                border.BorderBrush == row.BorderBrush && border.BorderThickness == row.BorderThickness;
        }
        var favorite = grid.Items.OfType<Entry>().Single(x => x.Favorite);
        var name = (ContentPresenter)grid.Columns[0].GetCellContent(favorite)!;
        var heart = ((DockPanel)VisualTreeHelper.GetChild(name, 0)).Children.OfType<Heart>().Single();
        var stars = (Stars)grid.Columns[8].GetCellContent(favorite)!;
        try
        {
            Row(2).SetValue(hover, true);
            foreach (var theme in Themes.All)
            {
                apply(theme.Id);
                grid.SetValue(active, true);
                w.UpdateLayout();
                CheckSoundText(grid, favorite);
                CheckSoundText(grid, grid.Items[0]);
                bool focused = Styled(0, "Selected", true);
                grid.SetValue(active, false);
                w.UpdateLayout();
                Check(focused && Styled(0, "Selected", true) && Styled(1, "Panel") && Styled(2, "Hover") && Styled(3, "Panel"),
                    $"folder selection, hover, inactive border and alternation {theme.Id}");
                Row(2).ClearValue(hover);
                w.UpdateLayout();
                Check(Styled(2, "ListBg"), "hover exit restores base row " + theme.Id);
                Row(2).SetValue(hover, true);
                favorite.Rating = 3;
                w.UpdateLayout();
                var starImage = RenderCell(stars, 144);
                var warning = Themes.Ink("Warning").Color;
                int color = (255 << 24) | (warning.R << 16) | (warning.G << 8) | warning.B;
                Check(Pixel(starImage, 13, 21) == color && Pixel(starImage, 67, 21) == color &&
                    Pixel(starImage, 94, 21) == 0 && Pixel(RenderCell(heart), 10, 10) == color,
                    "live heart and 150% star fill " + theme.Id);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(RenderCell(grid)));
                using var output = File.Create("Rows-" + theme.Id + ".png");
                png.Save(output);
            }
        }
        finally
        {
            favorite.Rating = 0;
            Row(2).ClearValue(hover);
            grid.ClearValue(active);
            apply(initial);
            w.UpdateLayout();
        }
    }
}
