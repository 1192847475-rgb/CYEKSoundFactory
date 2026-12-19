using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

// WPF indexes selected rows by hash. Loading peaks or changing a rating must
// never change a row's identity while it is in the selection.
public sealed class Entry(string path, long modified, long bytes, double seconds, int rate, int channels, int bits)
{
    public string Path { get; init; } = path;
    public long Modified { get; init; } = modified;
    public long Bytes { get; init; } = bytes;
    public double Seconds { get; init; } = seconds;
    public int Rate { get; init; } = rate;
    public int Channels { get; init; } = channels;
    public int Bits { get; init; } = bits;
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path)!;
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string Duration => Seconds < 60 ? $"{Seconds:0.000} s" : TimeSpan.FromSeconds(Seconds).ToString(@"mm\:ss\.fff");
    public string SampleRate => $"{Rate / 1000d:0.###} kHz";
    public string Depth => Bits == 0 ? "—" : $"{Bits} bit";
    public string Layout => Channels switch { 1 => "Mono", 2 => "Stereo", _ => $"{Channels} ch" };
    public int Rating { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public float[]? Peaks;
}

public class Library
{
    public static readonly string Home = AppContext.GetData("TestHome") as string ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CYEKSoundFactory");
    public static readonly string Renders = Path.Combine(Home, "Renders");
    public List<string> Roots { get; set; } = [];
    public Dictionary<string, int> Ratings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public PaneLayout Wide { get; set; } = new();
    public PaneLayout Narrow { get; set; } = new();
    public bool HideNotes { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public int UiPercent { get; set; } = 100;
    [System.Text.Json.Serialization.JsonPropertyName("AutoPreview")]
    public bool Auto { get; set; } = true;
    public double RackDb { get; set; } = -12;
    public double MonitorDb { get; set; } = -12;
    public string? LastFolder { get; set; }
    public static T Load<T>(string name) where T : new()
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(Home, name))) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public static void Store<T>(string name, T value)
    {
        Directory.CreateDirectory(Home);
        var target = Path.Combine(Home, name);
        var temp = target + Guid.NewGuid().ToString("N") + ".tmp";
        using (var output = File.Create(temp)) JsonSerializer.Serialize(output, value, new JsonSerializerOptions { IgnoreReadOnlyProperties = true });
        File.Move(temp, target, true);
    }
    public void Save() => Store("library.json", this);
    public static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".aif" or ".aiff" or ".aifc" or ".wav" or ".wave" or ".flac" or ".ogg" or ".mp3" or ".caf" or ".w64" or ".rf64";
    public static (List<Entry> Items, int Failed) Scan(string[] roots, IProgress<ScanProgress> progress, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cache = Load<List<Entry>>("index.json").ToDictionary(x => x.Path, StringComparer.OrdinalIgnoreCase);
        var result = new List<Entry>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var pending = new List<FileInfo>();
        int failed = 0;
        foreach (var root in roots)
        {
            try
            {
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Supported(file.Name) || !seen.Add(file.FullName)) continue;
                    pending.Add(file);
                    if (pending.Count % 250 == 0) progress.Report(new(pending.Count, 0, file.Name));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; }
        }
        int done = 0;
        foreach (var file in pending)
        {
            token.ThrowIfCancellationRequested();
            if (done % 20 == 0) progress.Report(new(done, pending.Count, file.Name));
            done++;
            try
            {
                if (!cache.TryGetValue(file.FullName, out var item) || item.Modified != file.LastWriteTimeUtc.Ticks || item.Bytes != file.Length)
                {
                    using var sound = new SoundFile(file.FullName);
                    var h = sound.Header;
                    item = new(file.FullName, file.LastWriteTimeUtc.Ticks, file.Length, h.Frames / (double)h.Rate, h.Rate, h.Channels, h.Bits);
                }
                result.Add(item);

            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { failed++; }
        }
        token.ThrowIfCancellationRequested();
        progress.Report(new(done, done, "正在保存索引…"));
        Store("index.json", result);
        return (result, failed);
    }
}

public class Stars : FrameworkElement
{
    public event Action<Entry, int>? Rate;
    public Stars() { Cursor = Cursors.Hand; ToolTip = "单击评分，再次点击同一颗星取消"; DataContextChanged += (_, _) => InvalidateVisual(); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (DataContext is Entry row)
        {
            var n = Math.Clamp(1 + (int)(e.GetPosition(this).X / 18), 1, 5);
            Rate?.Invoke(row, n == row.Rating ? 0 : n);
            InvalidateVisual(); e.Handled = true;
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (DataContext is not Entry item) return;
        for (int i = 0; i < 5; i++)
        {
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                for (int k = 0; k < 10; k++)
                {
                    double rad = k % 2 == 0 ? 7.2 : 3.6;
                    Point p = new(9 + i * 18 + Math.Sin(k * Math.PI / 5) * rad, ActualHeight * .5 - Math.Cos(k * Math.PI / 5) * rad);
                    if (k == 0) g.BeginFigure(p, true, true); else g.LineTo(p, true, false);
                }
            }
            dc.DrawGeometry(i < item.Rating ? Paint.Amber : null, new Pen(i < item.Rating ? Paint.Amber : Paint.Color("#586271"), 1), shape);
        }
    }
}

public class Spark : FrameworkElement
{
    static readonly SemaphoreSlim workers = new(2);
    public Spark()
    {
        DataContextChanged += async (_, _) =>
        {
            if (DataContext is not Entry item) return;
            InvalidateVisual();
            if (item.Peaks != null) return;
            await workers.WaitAsync();
            try
            {
                if (!ReferenceEquals(DataContext, item) || item.Peaks != null) return;
                item.Peaks = await Task.Run(() => SoundFile.Peaks(item.Path, 96));
                InvalidateVisual();
            }
            catch { item.Peaks = []; }
            finally { workers.Release(); }
        };
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not Entry { Peaks: { Length: > 0 } values }) return;
        var pen = new Pen(Paint.Color("#7F9DAD"), Math.Max(1, ActualWidth / values.Length - .45));
        double scale = (ActualHeight / 2 - 1) / Math.Max(.01f, values.Max());
        for (int i = 0; i < values.Length; i++)
        {
            double x = (i + .5) * ActualWidth / values.Length, y = ActualHeight / 2, h = Math.Max(.55, values[i] * scale);
            dc.DrawLine(pen, new(x, y - h), new(x, y + h));
        }
    }
}
