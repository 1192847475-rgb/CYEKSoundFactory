using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CYEKSoundFactory;

// Local performance harness: `dotnet run --project tests/Checks.csproj -c Debug -- --perf`
// Use a disposable catalog snapshot. Never open the installed application's data.
sealed class SyncProgress : IProgress<ScanProgress> { public void Report(ScanProgress v) { } }
static class Perf
{
    static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static T Find<T>(Window w, string id) where T : FrameworkElement => (T)w.FindName(id);
    static object? Call(object target, string name, params object[] args)
    {
        var type = target is Type t ? t : target.GetType();
        var flags = target is Type ? BindingFlags.Static | Any : Any;
        foreach (var m in type.GetMethods(flags))
        {
            if (m.Name != name || m.GetParameters().Length != args.Length) continue;
            var ps = m.GetParameters();
            bool ok = true;
            for (int i = 0; i < ps.Length; i++)
                if (args[i] != null && !ps[i].ParameterType.IsInstanceOfType(args[i])) { ok = false; break; }
            if (ok) return m.Invoke(target is Type ? null : target, args);
        }
        throw new MissingMethodException(type.FullName + "." + name);
    }
    static double Ms(Action action) { var sw = Stopwatch.StartNew(); action(); return sw.Elapsed.TotalMilliseconds; }
    static double RenderMs(FrameworkElement el, int width, int height, Action? draw = null, int repeat = 1)
    {
        el.Measure(new Size(width, height)); el.Arrange(new Rect(0, 0, width, height));
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < repeat; i++)
        {
            draw?.Invoke();
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(el);
        }
        return sw.Elapsed.TotalMilliseconds / repeat;
    }
    static Clip Noise(string name, double seconds, int rate, int channels)
    {
        int frames = (int)(seconds * rate);
        var data = new float[frames * channels];
        var rand = new Random(7);
        for (int i = 0; i < data.Length; i++) data[i] = (float)((rand.NextDouble() - .5) * .5);
        return new Clip(name, data, rate, channels);
    }

    public static int Run(string home)
    {
        var root = Environment.GetEnvironmentVariable("CYEK_PERF_ROOT") ?? Path.Combine(home, "Samples");
        if (Environment.GetEnvironmentVariable("PERF_SCAN_CHECK") == "1")
        {
            // Deliberately probe every header in a new temporary home before copying any snapshot.
            var clock = Stopwatch.StartNew();
            var scan = Library.Scan([root], new SyncProgress(), CancellationToken.None);
            Console.WriteLine($"SCAN OK {scan.Items.Count} in {clock.ElapsedMilliseconds}ms failed={scan.Failed}");
            return scan.Items.Count > 0 && scan.Failed == 0 ? 0 : 1;
        }
        string seed = Environment.GetEnvironmentVariable("CYEK_PERF_SEED") ?? Path.Combine(Path.GetTempPath(), "cyek-perf");
        foreach (var file in new[] { "library.json", "index.bin", "peaks.bin" })
        {
            var src = Path.Combine(seed, file);
            if (File.Exists(src)) File.Copy(src, Path.Combine(home, file), true);
        }
        if (Environment.GetEnvironmentVariable("PERF_TRACE") == "1")
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                if (e.Exception is System.UnauthorizedAccessException or IOException)
                    Console.WriteLine("FCE " + e.Exception.GetType().Name + ": " + e.Exception.Message + " @ " + e.Exception.StackTrace?.Split('\n').FirstOrDefault());
            };
        // Never clean the user's configured export locations from a benchmark.
        var config = Library.Load<Library>("library.json");
        if (config.Roots.Count == 0 && Directory.Exists(root)) config.Roots.Add(root);
        if (config.Roots.Count == 0) throw new InvalidOperationException("Set CYEK_PERF_SEED to a temporary catalog snapshot.");
        if (!File.Exists(Path.Combine(home, "index.bin")))
            Library.Scan(config.Roots.ToArray(), new SyncProgress(), CancellationToken.None);
        config.AutoCleanExports = false;
        config.DockHotkey = null;
        config.FavoritesOnly = false;
        config.Save();
        var app = new App();
        app.InitializeComponent();
        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false, Width = 1707, Height = 1018 };
        Exception? error = null;
        w.ContentRendered += async (_, _) =>
        {
            try { await Measure(w); }
            catch (Exception e) { error = e; }
            finally
            {
                if (error != null) Console.WriteLine("PERF ERROR " + error);
                w.Close();
            }
        };
        app.Run(w);
        return error == null ? 0 : 1;
    }

    static void Memory(string phase) =>
        Console.WriteLine($"PERF {phase} working_set={Environment.WorkingSet >> 20}MiB managed={GC.GetTotalMemory(false) >> 20}MiB allocated={GC.GetTotalAllocatedBytes() >> 20}MiB gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");

    static async Task Measure(MainWindow w)
    {
        var status = Find<TextBlock>(w, "Status");
        var busy = Find<Grid>(w, "Busy");
        var clock = Stopwatch.StartNew();
        long scanReported = -1;
        var title = Find<TextBlock>(w, "BusyTitle");
        var lastTick = 0L;
        long gap = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            var now = clock.ElapsedMilliseconds;
            gap = Math.Max(gap, now - lastTick);
            lastTick = now;
        };
        timer.Start();
        IList entries;
        while (true)
        {
            entries = (IList)typeof(MainWindow).GetField("entries", Any)!.GetValue(w)!;
            if (scanReported < 0 && title.Text == "正在加载素材库") scanReported = clock.ElapsedMilliseconds;
            if (!busy.IsVisible && entries.Count > 0) break;
            if (clock.ElapsedMilliseconds > 60000) break;
            await Task.Delay(50);
        }
        timer.Stop();
        Console.WriteLine($"PERF startup_ms={clock.ElapsedMilliseconds} entries={entries.Count} max_ui_gap_ms={Math.Max(gap, clock.ElapsedMilliseconds - lastTick)} status={status.Text}");
        await Task.Delay(1500);
        Console.WriteLine($"PERF after_settle status={status.Text}");

        Memory("startup");
        // Keep forced collections out of the normal run: changing the LOH
        // budget here also changes which later operation pays for a Gen2.
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        var searchIndex = typeof(MainWindow).GetField("pathIndex", Any)!.GetValue(w);
        var exceptions = (int[]?)searchIndex?.GetType().GetProperty("Exceptions")!.GetValue(searchIndex);
        Console.WriteLine($"PERF startup scan_report_ms={scanReported} cpu={Environment.ProcessorCount} server_gc={System.Runtime.GCSettings.IsServerGC} background_gc={background.Index} exceptions={exceptions?.Length} loh_at_last_gc={GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes >> 10}KiB");
        if (Environment.GetEnvironmentVariable("PERF_LIVE") == "1")
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var info = GC.GetGCMemoryInfo();
            var loh = info.GenerationInfo[3];
            Memory("startup_collected");
            Console.WriteLine($"PERF startup live={(info.HeapSizeBytes - info.FragmentedBytes) >> 10}KiB loh_live={(loh.SizeAfterBytes - loh.FragmentationAfterBytes) >> 10}KiB loh_free={loh.FragmentationAfterBytes >> 10}KiB");
        }
        var tree = Find<TreeView>(w, "Folders");
        if (tree.SelectedItem is TreeViewItem restored)
            Console.WriteLine($"PERF restored_tree loaded={restored.IsLoaded} selected={restored.IsSelected} visible={restored.IsVisible}");
        // ---------- list filtering / binding ----------
        var filter = typeof(MainWindow).GetMethod("Filter", Any)!;
        var lib = (Library)typeof(MainWindow).GetField("library", Any)!.GetValue(w)!;
        double TimeFilter(int reps) { filter.Invoke(w, null); var sw = Stopwatch.StartNew(); for (int i = 0; i < reps; i++) filter.Invoke(w, null); return sw.Elapsed.TotalMilliseconds / reps; }
        await Task.Delay(300);
        string? prev = lib.LastFolder;
        lib.LastFolder = null;
        double tAll = TimeFilter(2);
        lib.LastFolder = Library.RealFolderKey(((Entry)entries[entries.Count / 2]!).Folder);
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        double tFolder = TimeFilter(2);
        var folderKb = (GC.GetAllocatedBytesForCurrentThread() - alloc) / 3072;
        Call(w, "InvalidateFolderModel");
        var model = (FolderModel)Call(w, "BuildFolderModel")!;
        string realKey = lib.LastFolder;
        const string category = "v:perf-test";
        model.Parent[category] = null;
        var parent = model.Parent[realKey];
        model.Parent[realKey] = category;
        // Isolate the virtual membership walk from child row layout.
        lib.LastFolder = category;
        double firstVirtual = Ms(() => filter.Invoke(w, null));
        double tVirtual = TimeFilter(2);
        if (!Find<DataGrid>(w, "Files").Items.OfType<Entry>().Any()) throw new Exception("empty category");
        model.Parent[realKey] = parent;
        model.Parent.Remove(category);
        Call(w, "InvalidateFolderModel");
        lib.LastFolder = null;
        double rebuild = Ms(() => Call(w, "BuildFolderModel"));
        Console.WriteLine($"PERF model_rebuild={rebuild:0.0}ms");
        var search = Find<TextBox>(w, "Search");
        var silent = typeof(MainWindow).GetField("silentSearch", Any)!;
        silent.SetValue(w, true); search.Text = "water"; silent.SetValue(w, false);
        double cold = Ms(() => filter.Invoke(w, null));
        Console.WriteLine($"PERF search_first={cold:0.0}ms");
        double tSearch = TimeFilter(2);
        var coldScans = new List<double>();
        for (int trial = 0; trial < 5; trial++)
        {
            Call(w, "InvalidateSearch");
            coldScans.Add(Ms(() => filter.Invoke(w, null)));
        }
        Console.WriteLine($"PERF search_uncached_mean={coldScans.Average():0.0}ms max={coldScans.Max():0.0}ms");
        var matched = Find<DataGrid>(w, "Files").Items.Cast<Entry>().ToArray();
        bool HasWater(string value) => value.Contains("water", StringComparison.OrdinalIgnoreCase);
        if (!matched.SequenceEqual(entries.Cast<Entry>().Where(x => HasWater(x.Path) || x.Tags.Any(HasWater) || HasWater(x.Note ?? ""))))
            throw new Exception("Indexed search differs from full scan");
        Console.WriteLine($"PERF search_verified={matched.Length}");
        silent.SetValue(w, true);
        search.Text = "air";
        Call(w, "StartFilter", true);
        search.Text = "water";
        Call(w, "StartFilter", true);
        silent.SetValue(w, false);
        var timeout = Stopwatch.StartNew();
        while (typeof(MainWindow).GetField("typingJob", Any)!.GetValue(w) != null && timeout.ElapsedMilliseconds < 5000)
            await Task.Delay(10);
        if (!Find<DataGrid>(w, "Files").Items.Cast<Entry>().SequenceEqual(matched))
            throw new Exception("A stale search replaced newer results");
        var typing = new List<double>();
        foreach (var word in new[] { "w", "wa", "wat", "wate", "water", "metal", "hit", "魔法", "water 01" })
        {
            silent.SetValue(w, true); search.Text = word; silent.SetValue(w, false);
            typing.Add(Ms(() => filter.Invoke(w, null)));
        }
        Console.WriteLine($"PERF search_sequence_ms={string.Join(",", typing.Select(t => t.ToString("0.0")))}");
        silent.SetValue(w, true); search.Text = ""; silent.SetValue(w, false);
        filter.Invoke(w, null);
        await Task.Delay(300);
        Console.WriteLine($"PERF filter all={tAll:0.00}ms folder={tFolder:0.00}ms alloc={folderKb}KiB virtual={tVirtual:0.00}ms search={tSearch:0.0}ms items={Find<DataGrid>(w, "Files").Items.Count}");
        Console.WriteLine($"PERF category_first={firstVirtual:0.0}ms");

        // ---------- DataGrid row jumps ----------
        var files = Find<DataGrid>(w, "Files");
        static T? Descendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T found) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (Descendant<T>(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
            return null;
        }
        void VerifyRow(Entry item)
        {
            if (files.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row ||
                !ReferenceEquals(row.DataContext, item) || row.IsSelected != ReferenceEquals(files.SelectedItem, item) ||
                files.Columns[0].GetCellContent(row) is not { } name ||
                Descendant<Heart>(name) is not Heart heart || !ReferenceEquals(heart.DataContext, item) ||
                Descendant<DockPanel>(name)?.ToolTip as string != item.Path ||
                files.Columns[8].GetCellContent(row) is not Stars stars || !ReferenceEquals(stars.DataContext, item) ||
                files.Columns[3].GetCellContent(row)?.ToolTip as string != item.TagTip)
                throw new Exception("Stale or missing row: " + item.FileName);
            if (row.IsSelected && row.Background != files.FindResource("Selected"))
                throw new Exception($"Selection background lost: {row.Background}, expected {Themes.Ink("Selected")}");
        }
        int loads = 0, gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        var pause = GC.GetTotalPauseDuration();
        void LoadedRow(object? sender, DataGridRowEventArgs e) => loads++;
        files.LoadingRow += LoadedRow;
        static string Distribution(List<double> times)
        {
            var sorted = times.Order().ToArray();
            double P(double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
            return $"p50={P(.5):F1} p90={P(.9):F1} p95={P(.95):F1} raw_ms={string.Join(",", times.Select(x => x.ToString("F2")))}";
        }
        var sw = Stopwatch.StartNew();
        files.ScrollIntoView(files.Items[Math.Min(100000, files.Items.Count - 1)]); w.UpdateLayout();
        double tJump = sw.Elapsed.TotalMilliseconds;
        sw.Restart(); files.ScrollIntoView(files.Items[0]); w.UpdateLayout(); double tJump0 = sw.Elapsed.TotalMilliseconds;
        long layoutBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        double ScrollMs(Action action)
        {
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            var duration = Ms(action);
            layoutBytes += GC.GetAllocatedBytesForCurrentThread() - startBytes;
            return duration;
        }
        Console.WriteLine($"PERF datagrid jump100k={tJump:0.0}ms jump0={tJump0:0.0}ms");
        var jumps = new List<double>();
        foreach (int row in new[] { 20000, 40000, 60000, 80000, 100000, 0 })
        {
            await Task.Delay(100);
            jumps.Add(ScrollMs(() => { files.ScrollIntoView(files.Items[Math.Min(row, files.Items.Count - 1)]); w.UpdateLayout(); }));
            VerifyRow((Entry)files.Items[Math.Min(row, files.Items.Count - 1)]);
        }
        Console.WriteLine($"PERF datagrid warmed_mean={jumps.Average():0.0}ms max={jumps.Max():0.0}ms {Distribution(jumps)}");

        var pages = new List<double>();
        for (int i = 1; i <= 12; i++)
        {
            await Task.Delay(40);
            pages.Add(ScrollMs(() => { files.ScrollIntoView(files.Items[Math.Min(i * 15, files.Items.Count - 1)]); w.UpdateLayout(); }));
        }
        Console.WriteLine($"PERF datagrid step15_mean={pages.Average():0.0}ms max={pages.Max():0.0}ms {Distribution(pages)}");
        var scroller = (ScrollViewer)files.Template.FindName("DG_ScrollViewer", files);
        if (scroller != null)
        {
            var offsets = new List<double>();
            foreach (int index in new[] { 20000, 40000, 60000, 80000, 100000, 0 })
            {
                await Task.Delay(70);
                offsets.Add(ScrollMs(() => { scroller.ScrollToVerticalOffset(index); w.UpdateLayout(); }));
            }
            Console.WriteLine($"PERF datagrid offset_mean={offsets.Average():0.0}ms max={offsets.Max():0.0}ms {Distribution(offsets)}");
        }
        var keys = new List<double>();
        files.SelectedIndex = 0;
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(60);
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(files), 0, System.Windows.Input.Key.PageDown)
                { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
            keys.Add(ScrollMs(() => { Call(w, "Keys", files, key); w.UpdateLayout(); }));
        }
        Console.WriteLine($"PERF datagrid pagedown_mean={keys.Average():0.0}ms max={keys.Max():0.0}ms {Distribution(keys)} selected={files.SelectedIndex}");
        files.LoadingRow -= LoadedRow;
        Console.WriteLine($"PERF grid rows_loaded={loads} ui_alloc={(GC.GetAllocatedBytesForCurrentThread() - bytes) / 1024}KiB sync_alloc={layoutBytes >> 10}KiB gc0={GC.CollectionCount(0) - gc0} gen2={GC.CollectionCount(2) - gc2} pause_ms={(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:F2}");
        if (files.SelectedIndex == 0) throw new Exception("PageDown did not advance");
        files.SelectedIndex = 0;
        files.ScrollIntoView(files.SelectedItem);
        await Task.Delay(300);
        Memory("list");
        double stats = Ms(() => Call(w, "ShowListStats", w, new RoutedEventArgs()));
        Console.WriteLine($"PERF stats count={files.Items.Count} elapsed={stats:0.00}ms");

        // ---------- column sorting ----------
        try
        {
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(files.ItemsSource);
            double tSort = Ms(() => { view.SortDescriptions.Clear(); view.SortDescriptions.Add(new System.ComponentModel.SortDescription("Name", System.ComponentModel.ListSortDirection.Ascending)); });
            double tSort2 = Ms(() => { view.SortDescriptions.Clear(); });
            Console.WriteLine($"PERF sort name={tSort:0.0}ms clear={tSort2:0.0}ms");
        }
        catch (Exception e) { Console.WriteLine("PERF sort failed " + e.GetType().Name + ": " + e.Message); }
        await Task.Delay(200);
        lastTick = clock.ElapsedMilliseconds;
        gap = 0;
        timer.Start();
        sw.Restart();
        await (Task)Call(w, "SortFiles", files.Columns[0], false)!;
        w.UpdateLayout();
        timer.Stop();
        if (files.Columns[0].SortDirection == null) throw new Exception("sort failed");
        Console.WriteLine($"PERF sort_async name={sw.ElapsedMilliseconds}ms max_ui_gap_ms={Math.Max(gap, clock.ElapsedMilliseconds - lastTick)}");
        filter.Invoke(w, null);
        await Task.Delay(300);

        // ---------- row updates (rating / favorite refresh) ----------
        var rowEntry = (Entry)files.Items[0];
        double tRate = Ms(() => Call(w, "Rate", rowEntry, 3));
        Call(w, "Rate", rowEntry, 0);
        double tFav = Ms(() => Call(w, "SetFavorite", rowEntry, true));
        Call(w, "SetFavorite", rowEntry, false);
        Console.WriteLine($"PERF listupdates rate_refresh={tRate:0.0}ms fav_refresh={tFav:0.0}ms");
        double Warm(string name, object a, object b) => Ms(() =>
        {
            for (int i = 0; i < 5; i++) { Call(w, name, rowEntry, a); Call(w, name, rowEntry, b); }
        }) / 10;
        Console.WriteLine($"PERF warm rate={Warm("Rate", 3, 0):0.00}ms favorite={Warm("SetFavorite", true, false):0.00}ms");
        var saves = Enumerable.Range(0, 11).Select(_ => Ms(lib.Save)).Order().ToArray();
        Console.WriteLine($"PERF library bytes={new FileInfo(Path.Combine(Library.Home, "library.json")).Length} save_median={saves[5]:0.00}ms max={saves[^1]:0.00}ms");
        lib.LastFolder = prev;
        filter.Invoke(w, null);
        await Task.Delay(300);

        // ---------- WaveView ----------
        var wave = new WaveView { Width = 860, Height = 190 };
        var shortClip = Noise("s", 3, 48000, 2);
        wave.Set(shortClip);
        double tWaveShort = RenderMs(wave, 860, 190);
        var cursor = Stopwatch.StartNew(); int c = 0;
        double tCursor = RenderMs(wave, 860, 190, () => wave.ShowCursors(0.2 + (c++ % 50) * .01, 0.08), 20);
        int beforeNoise = GC.CollectionCount(2);
        long beforeSamples = GC.GetAllocatedBytesForCurrentThread();
        var longClip = Noise("l", 60, 48000, 2);
        long sampleBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSamples;
        long lastBackground = GC.GetGCMemoryInfo(GCKind.Background).Index;
        var wavePeaks = typeof(Clip).Assembly.GetType("CYEKSoundFactory.WavePeaks")!;
        var pauses = GC.GetTotalPauseDuration();
        int gen2 = GC.CollectionCount(2);
        int noiseGen2 = gen2 - beforeNoise;
        long beforePeaks = GC.GetAllocatedBytesForCurrentThread();
        var prepare = Ms(() => Call(wavePeaks, "Prepare", longClip, CancellationToken.None));
        long peakBytes = GC.GetAllocatedBytesForCurrentThread() - beforePeaks;
        long afterBackground = GC.GetGCMemoryInfo(GCKind.Background).Index;
        double paused = (GC.GetTotalPauseDuration() - pauses).TotalMilliseconds;
        gen2 = GC.CollectionCount(2) - gen2;
        wave.Set(longClip);
        double tWaveLong = RenderMs(wave, 860, 190);
        Console.WriteLine($"PERF waveview short_first={tWaveShort:0.00}ms cursor_frame={tCursor:0.00}ms long60s_first={tWaveLong:0.00}ms");

        Console.WriteLine($"PERF wave_prepare60={prepare:0.0}ms gc_pause={paused:0.0}ms gen2={gen2} peak_alloc={peakBytes} sample_alloc={sampleBytes} sample_gen2={noiseGen2} background_gc={lastBackground}->{afterBackground}");
        // ---------- Spark row thumbnail ----------
        var hit = new Entry("perf-cache", 1, 2, 1, 48000, 2, 16);
        PeakCache.Put(hit.Path, 1, 2, 2, new float[PeakCache.Bins * 2]);
        var memory = typeof(PeakCache).GetMethod("TryMemory", Any)!.CreateDelegate<Func<Entry, float[]?>>();
        if (memory(hit)?.Length != 192) throw new Exception("Peak cache miss");
        double hitTime = Ms(() => { for (int i = 0; i < 10000; i++) memory(hit); });
        Console.WriteLine($"PERF peak_memory stereo_us={hitTime / 10:F3}");
        var spark = new Spark { Width = 150, Height = 30 };
        var peaks = new float[PeakCache.Bins * 2];
        var rand = new Random(3);
        for (int i = 0; i < peaks.Length; i++) peaks[i] = (float)rand.NextDouble();
        spark.DataContext = new Entry("C:\\x\\sample.wav", 0, 0, 1, 48000, 2, 16) { Peaks = peaks };
        double tSpark = RenderMs(spark, 150, 30, repeat: 30);
        // RenderTargetBitmap.Render also measures rasterization and a render
        // thread round trip. Isolate the per-thumbnail drawing work on the UI.
        var drawSpark = typeof(Spark).GetMethod("OnRender", Any)!.CreateDelegate<Action<DrawingContext>>(spark);
        var visual = new DrawingVisual();
        long drawBytes = GC.GetAllocatedBytesForCurrentThread();
        double drawTime = Ms(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                using var dc = visual.RenderOpen();
                drawSpark(dc);
            }
        });
        drawBytes = (GC.GetAllocatedBytesForCurrentThread() - drawBytes) / 100;
        Console.WriteLine($"PERF spark_render={tSpark:0.00}ms draw_us={drawTime * 10:F1} draw_alloc={drawBytes}B");

        // ---------- EQ graphs ----------
        var bell = new EqBand(EqShape.Bell, 1000, 6, 1.4);
        var small = Equalizer.Flat with { Low = new(true, 80, 24), High = new(true, 12000, 12), Bands = [bell] };
        var heavyBands = new List<EqBand>();
        for (int i = 0; i < 22; i++)
        {
            var ch = (i % 7) switch { 4 => EqChannel.Left, 5 => EqChannel.Right, 6 => EqChannel.Side, _ => EqChannel.Stereo };
            heavyBands.Add(new EqBand((EqShape)(i % 5), 40 * Math.Pow(1.18, i * 2), (i % 7) - 3, 1 + i * .1, ch));
        }
        var heavy = Equalizer.Flat with { Low = new(true, 30, 24, .71, EqChannel.Stereo), High = new(true, 16000, 12, .71, EqChannel.Stereo), Bands = heavyBands.ToArray() };
        double Graph(Equalizer eq, bool expanded, int width, int height, bool mini = false)
        {
            var g = new EqGraph { Width = width, Height = height, Expanded = expanded, Mini = mini };
            g.Display(eq, 48000, 0);
            return RenderMs(g, width, height, repeat: 5);
        }
        double gSmallMini = Graph(small, false, 240, 70, true);
        double gFullFlat = Graph(Equalizer.Flat, false, 760, 190);
        double gFullSmall = Graph(small, false, 760, 190);
        double gFullHeavy = Graph(heavy, false, 760, 190);
        double gExpSmall = Graph(small, true, 1200, 420);
        double gExpHeavy = Graph(heavy, true, 1200, 420);
        Console.WriteLine($"PERF eqgraph mini_small={gSmallMini:0.00}ms full_flat={gFullFlat:0.00}ms full_small={gFullSmall:0.00}ms full_heavy24={gFullHeavy:0.00}ms expanded_small={gExpSmall:0.00}ms expanded_heavy24={gExpHeavy:0.00}ms");

        // ---------- Spectrum analysis ----------
        var specType = typeof(EqGraph).GetNestedType("Spectrum", BindingFlags.NonPublic)!;
        var analyze = specType.GetMethod("Analyze", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        double tSpec3 = Ms(() => analyze.Invoke(null, [shortClip]));
        double tSpec60 = Ms(() => analyze.Invoke(null, [longClip]));
        Console.WriteLine($"PERF spectrum 3s={tSpec3:0.0}ms 60s={tSpec60:0.0}ms");

        // ---------- Engine.Render ----------
        double R(Clip clip, Settings s) { Engine.Render(clip, s); return Ms(() => Engine.Render(clip, s)); }
        double tEmpty = R(shortClip, new Settings());
        double tEqSmall = R(shortClip, new Settings(Eq: small));
        double tEqHeavy = R(shortClip, new Settings(Eq: heavy));
        double tPlainFilter = R(shortClip, new Settings(Gain: 1, Reverse: false));
        Console.WriteLine($"PERF engine 3s: default={tEmpty:0.0}ms small_eq={tEqSmall:0.0}ms heavy24_eq={tEqHeavy:0.0}ms gain={tPlainFilter:0.0}ms");
        var wav = Path.Combine(Library.Home, Guid.NewGuid() + ".wav");
        double write = Ms(() => SoundFile.Write(wav, longClip));
        double read = Ms(() => SoundFile.Read(wav));
        double peaksMs = Ms(() => SoundFile.Peaks(wav, PeakCache.Bins));
        double hashMs = Ms(() => ExportManager.Hash(longClip));
        double sliceMs = Ms(() => longClip.Slice(.1, .9));
        var same = typeof(SoundFile).GetMethod("SameWave", Any)!;
        bool verified = false;
        double sameMs = Ms(() => verified = (bool)same.Invoke(null, [wav, longClip, CancellationToken.None])!);
        if (!verified) throw new Exception("WAV content mismatch");
        Console.WriteLine($"PERF pcm60 slice80pct={sliceMs:0.0}ms hash={hashMs:0.0}ms same_wave={sameMs:0.0}ms");
        File.Delete(wav);
        Console.WriteLine($"PERF stereo60s write24={write:0.0}ms read={read:0.0}ms peaks={peaksMs:0.0}ms gain={R(longClip, new(Gain: -3)):0.0}ms");

        lib.ProjectDirectory = Directory.CreateDirectory(Path.Combine(Library.Home, "perf-project")).FullName;
        lib.ExportMode = ExportModes.Project;
        lastTick = clock.ElapsedMilliseconds;
        gap = 0;
        timer.Start();
        var exportClock = Stopwatch.StartNew();
        var pendingExport = (Task)Call(w, "PrepareDragAsync", longClip, 0d, 1d, true, CancellationToken.None)!;
        double synchronous = exportClock.Elapsed.TotalMilliseconds;
        await pendingExport;
        timer.Stop();
        Console.WriteLine($"PERF drag60 sync={synchronous:0.0}ms elapsed={exportClock.ElapsedMilliseconds}ms max_ui_gap_ms={Math.Max(gap, clock.ElapsedMilliseconds - lastTick)}");
        lib.ExportMode = ExportModes.Fixed;
        lib.ProjectDirectory = null;

        // ---------- Monitor.Read ----------
        var mon = new CYEKSoundFactory.Monitor(offline: true);
        mon.Start(shortClip, false, true, 0, 1);
        var buf = new float[9600];
        for (int i = 0; i < 20; i++) mon.Read(buf, 0, buf.Length);
        double tRead = Ms(() => { for (int i = 0; i < 200; i++) mon.Read(buf, 0, buf.Length); }) / 200;
        Console.WriteLine($"PERF monitor_read_per_50ms_buffer={tRead:0.000}ms");

        // ---------- Rack load + DrawEq ----------
        Call(w, "LoadRack", shortClip);
        await Task.Delay(700);
        double tDrawEq = Ms(() => Call(w, "DrawEq"));
        w.UpdateLayout();
        Console.WriteLine($"PERF draweq={tDrawEq:0.0}ms");
        var output = Find<WaveView>(w, "Output");
        Console.WriteLine($"PERF rack output audio={(output.Audio != null)} data_len={output.Audio?.Data.Length}");
        Call(w, "LoadRack", longClip);
        await Task.Delay(200);
        var knobs = (List<Dial>)typeof(MainWindow).GetField("knobs", Any)!.GetValue(w)!;
        knobs[6].SetValueDirect(-3);
        Call(w, "FxChange", w, new RoutedEventArgs());
        await Task.Delay(35);
        knobs[6].Reset();
        sw.Restart();
        Call(w, "FxChange", w, new RoutedEventArgs());
        while (!Find<Button>(w, "DragRack").IsEnabled && sw.ElapsedMilliseconds < 5000) await Task.Delay(5);
        Console.WriteLine($"PERF gain_reset_ready={sw.ElapsedMilliseconds}ms");
        if (!ReferenceEquals(output.Audio, longClip)) throw new Exception("stale gain render");

        // No bridge heartbeat in the temporary home. Measure the synchronous
        // part separately from the time until the verification times out.
        sw.Restart();
        var verification = Call(w, "VerifyReaperDrop", wav, true, "test.rpp", 0d);
        double blocked = sw.Elapsed.TotalMilliseconds;
        if (verification is Task pending) await pending;
        Memory("end");
        Console.WriteLine($"PERF bridge_timeout sync={blocked:0.0}ms elapsed={sw.ElapsedMilliseconds}ms");

        // Distinct Clip identities bypass the weak peak cache without allocating
        // another 60 seconds of samples or forcing a collection.
        var repeatPrepare = new double[3];
        for (int i = 0; i < repeatPrepare.Length; i++)
        {
            var next = longClip with { Name = "repeat" + i };
            repeatPrepare[i] = Ms(() => Call(wavePeaks, "Prepare", next, CancellationToken.None));
        }
        Console.WriteLine($"PERF wave_prepare60_repeat_ms={string.Join(",", repeatPrepare.Select(t => t.ToString("0.0")))}");

        // Include the next layout pass in addition to the synchronous timings
        // above. This catches optimizations which merely defer container creation.
        lib.LastFolder = null;
        var words = new[] { "water", "w", "wa", "wat", "魔法", "魔", "水", "w", "wa", "w" };
        var revealOperation = typeof(MainWindow).GetField("revealOperation", Any)!;
        var pageSync = new List<double>();
        var pageTotal = new List<double>();
        double firstUnload = -1, changing = -1;
        void Changing(object? sender, System.ComponentModel.CurrentChangingEventArgs e)
        {
            if (changing < 0) changing = sw.Elapsed.TotalMilliseconds;
        }
        var gridView = System.Windows.Data.CollectionViewSource.GetDefaultView(files.ItemsSource);
        gridView.CurrentChanging += Changing;
        void Unload(object? sender, DataGridRowEventArgs e)
        {
            if (firstUnload < 0) firstUnload = sw.Elapsed.TotalMilliseconds;
        }
        files.UnloadingRow += Unload;
        files.LoadingRow += LoadedRow;
        async Task SearchPage(string word, bool verify)
        {
            silent.SetValue(w, true); search.Text = word; silent.SetValue(w, false);
            var selected = files.SelectedItem;
            int loaded = loads;
            firstUnload = changing = -1;
            var gcPause = GC.GetTotalPauseDuration();
            long allocated = GC.GetTotalAllocatedBytes();
            sw.Restart();
            filter.Invoke(w, null);
            double sync = sw.Elapsed.TotalMilliseconds;
            long syncBytes = GC.GetTotalAllocatedBytes() - allocated;
            bool reveal = revealOperation.GetValue(w) != null;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            w.UpdateLayout();
            if (!verify) return;
            double total = sw.Elapsed.TotalMilliseconds;
            pageSync.Add(sync);
            pageTotal.Add(total);
            Console.WriteLine($"PERF page q={word} count={files.Items.Count} sync={sync:0.00}ms layout_inclusive={total:0.00}ms reveal={reveal} view_change={changing:F2}ms first_unload={firstUnload:F2}ms rows={loads - loaded} sync_alloc={syncBytes >> 10}KiB pause={(GC.GetTotalPauseDuration() - gcPause).TotalMilliseconds:F2}ms");
            bool Has(string text) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
            var expected = entries.Cast<Entry>().Where(x => Has(x.Path) || Has(x.Note ?? "") || x.Tags.Any(Has)).ToArray();
            if (!files.Items.Cast<Entry>().SequenceEqual(expected) ||
                selected is Entry prior && expected.Contains(prior) && !ReferenceEquals(prior, files.SelectedItem))
                throw new Exception("Search page mismatch: " + word);
            if (files.SelectedItem is Entry pick &&
                (files.ItemContainerGenerator.ContainerFromItem(pick) is not DataGridRow row ||
                !ReferenceEquals(row.DataContext, pick) || !row.IsSelected))
                throw new Exception("Missing selected row: " + word);
            if (files.SelectedItem is Entry visible) VerifyRow(visible);
        }
        foreach (var word in words) await SearchPage(word, true);
        files.LoadingRow -= LoadedRow;
        files.UnloadingRow -= Unload;
        gridView.CurrentChanging -= Changing;
        Console.WriteLine($"PERF page_sync {Distribution(pageSync)}");
        Console.WriteLine($"PERF page_total {Distribution(pageTotal)}");
        if (Environment.GetEnvironmentVariable("PERF_GRID") == "1")
        {
            await Task.Delay(500);
            var image = new RenderTargetBitmap((int)files.ActualWidth, (int)files.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(files);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var dst = File.Create(Path.Combine(Library.Home, "grid.png"))) png.Save(dst);

            if (scroller == null) throw new Exception("Missing grid scroll viewer");
            var samples = new double[15];
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = Ms(() => { scroller.ScrollToVerticalOffset((i + 1) * 50); w.UpdateLayout(); });
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"PERF grid rows={scroller.ViewportHeight} median={samples.Order().ElementAt(7):0.00}ms alloc={allocated / samples.Length / 1024}KiB");
        }
        if (Environment.GetEnvironmentVariable("PERF_STRESS") == "1")
        {
            var oldResults = new List<WeakReference>();
            var views = new List<WeakReference>();
            static string Trace(List<WeakReference> refs) => string.Concat(refs.Select(r => r.IsAlive ? "1" : "0"));
            var viewProperty = typeof(ItemCollection).GetProperty("CollectionView", Any)!;
            // .NET 8 WPF keeps inactive default views across dispatcher
            // cleanup passes. Read only, never request cleanup from the app.
            string Inactive()
            {
                var engineType = typeof(DataGrid).Assembly.GetType("MS.Internal.Data.DataBindEngine");
                var engine = engineType?.GetProperty("CurrentDataBindEngine", Any)?.GetValue(null);
                var manager = engineType?.GetProperty("ViewManager", Any)?.GetValue(engine);
                if (manager?.GetType().GetField("_inactiveViewTables", Any)?.GetValue(manager) is not IDictionary tables)
                    return "n/a";
                var inactive = new HashSet<object>();
                foreach (IDictionary table in tables.Keys)
                    foreach (object record in table.Values)
                        if (record.GetType().GetProperty("View", Any)?.GetValue(record) is object view) inactive.Add(view);
                return $"{views.Count(v => v.Target is { } t && inactive.Contains(t))}/{tables.Count}";
            }
            var snapshot = typeof(SoundGrid).GetProperty("Snapshot", Any)!;
            var gridSource = new WeakReference(files.ItemsSource);
            int LiveViews() => views.Select(v => v.Target).OfType<object>().Distinct().Count();
            void Track()
            {
                oldResults.Add(new WeakReference(snapshot.GetValue(files)));
                var view = viewProperty.GetValue(files.Items);
                views.Add(new WeakReference(view));
                if (!ReferenceEquals(gridSource.Target, files.ItemsSource) || view == null || !ReferenceEquals(views[0].Target, view))
                    throw new Exception("Grid source or view replaced");
            }
            async Task Drain(string label)
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Console.WriteLine($"PERF {label} sources={Trace(oldResults)} distinct_views={LiveViews()} inactive_matches/tables={Inactive()} reveal={revealOperation.GetValue(w) != null}");
            }
            for (int i = 1; i <= 80; i++)
            {
                await SearchPage(words[i % words.Length], false);
                if (files.Items.Count > 0)
                {
                    Track();
                    var item = (Entry)files.Items[0];
                    Call(w, "Rate", item, i % 6);
                    Call(w, "ToggleFavorite", item);
                    if (i % 5 == 0) await (Task)Call(w, "SortFiles", files.Columns[4], false)!;
                }
                if (i % 20 != 0) continue;
                await Task.Delay(120);
                long live = GC.GetTotalMemory(true);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Memory($"stress{i} live={live >> 20}MiB sources_alive={oldResults.Count(r => r.IsAlive)}/{oldResults.Count}");
                Console.WriteLine($"PERF stress{i} sources={Trace(oldResults)} distinct_views={LiveViews()} inactive_matches/tables={Inactive()}");
            }
            // No dispatcher yield between toggles. Count retained snapshots
            // after a full collection, including the current result.
            foreach (var query in new[] { "water", "w" })
            {
                oldResults.Clear();
                views.Clear();
                await SearchPage(query, false);
                for (int i = 0; i <= 100; i++)
                {
                    if (i != 0)
                    {
                        Call(w, "SetMinimum", i % 2);
                        w.UpdateLayout();
                        Track();
                    }
                    if (i is 0 or 10 or 50 or 100)
                    {
                        long live = GC.GetTotalMemory(true);
                        if (oldResults.Count(r => r.IsAlive) > 1)
                            throw new Exception("Retired rating filter snapshots retained");
                        Console.WriteLine($"PERF toggles={i} q={query} live={live / 1048576d:F2}MiB ws={Environment.WorkingSet >> 20}MiB sources={oldResults.Count(r => r.IsAlive)} distinct_views={LiveViews()} inactive_matches/tables={Inactive()}");
                    }
                }
                await SearchPage("", false);
                await Task.Delay(300);
            }
            // Isolate each operation. Keep only weak handles, in chronological
            // order, and switch to the full library before testing collection.
            foreach (string kind in new[] { "wide", "chinese", "filter", "rate", "favorite", "sort" })
            {
                oldResults.Clear();
                views.Clear();
                await SearchPage("water", false);
                for (int i = 0; i < 10; i++)
                {
                    bool even = i % 2 == 0;
                    switch (kind)
                    {
                        case "wide": await SearchPage(even ? "w" : "wa", false); break;
                        case "chinese": await SearchPage(even ? "魔" : "水", false); break;
                        case "filter": Call(w, "SetMinimum", even ? 1 : 0); break;
                        case "rate": Call(w, "Rate", files.Items[0], even ? 5 : 0); break;
                        case "favorite": Call(w, "ToggleFavorite", files.Items[0]); break;
                        case "sort": await (Task)Call(w, "SortFiles", files.Columns[4], false)!; break;
                    }
                    w.UpdateLayout();
                    Track();
                }
                int unique = oldResults.Select(r => r.Target).Where(x => x != null).Distinct().Count();
                await SearchPage("", false);
                await Drain($"{kind} distinct_live={unique}");
                await Task.Delay(1200);
                await Drain(kind + "_idle");
                if (kind == "filter" && oldResults.Any(r => r.IsAlive))
                    throw new Exception("Filter snapshots survived return to full catalog");
                if (oldResults.Any(r => r.IsAlive))
                {
                    for (int j = 0; j < 4; j++)
                    {
                        await SearchPage("metal", false);
                        await SearchPage("", false);
                        await Task.Delay(350);
                    }
                    await Drain(kind + "_rebind");
                }
            }
        }
    }
}
