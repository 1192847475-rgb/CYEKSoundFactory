using System.Diagnostics;
using System.ComponentModel;
using System.IO.Enumeration;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

// WPF indexes selected rows by hash. Loading peaks or changing a rating must
// never change a row's identity while it is in the selection.
public sealed class Entry(string path, long modified, long bytes, double seconds, int rate, int channels, int bits) : INotifyPropertyChanged
{
    public string Path { get; init; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public long Modified { get; init; } = modified;
    public long Bytes { get; init; } = bytes;
    public double Seconds { get; init; } = seconds;
    public int Rate { get; init; } = rate;
    public int Channels { get; init; } = channels;
    public int Bits { get; init; } = bits;
    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
    string? folder;
    public string Folder => folder ??= System.IO.Path.GetDirectoryName(Path) ?? "";
    internal void ShareFolder(string previous)
    {
        if (System.IO.Path.GetDirectoryName(Path.AsSpan()).SequenceEqual(previous)) folder = previous;
    }
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string Duration => Seconds < 60 ? $"{Seconds:0.000} s" :
        (Seconds >= 3600 ? $"{(long)(Seconds / 3600)}:" : "") + TimeSpan.FromSeconds(Seconds).ToString(@"mm\:ss\.fff");
    public string SampleRate => $"{Rate / 1000d:0.###} kHz";
    public string Depth => Bits == 0 ? "—" : $"{Bits} bit";
    public string Layout => Channels switch { 1 => "Mono", 2 => "Stereo", _ => $"{Channels} ch" };
    public string ChannelCount => $"{Channels} ch";
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    int rating;
    bool favorite;
    string[] tags = [];
    string? note;
    public int Rating { get => rating; set { rating = value; Changed(nameof(Rating)); Changed(nameof(RatingText)); } }
    public string RatingText => Rating.ToString();
    // Visible cells own the decoded floats. Scrolling through a whole library
    // should not pin a second, expanded copy of every cached thumbnail.
    WeakReference<float[]>? peaks;
    [System.Text.Json.Serialization.JsonIgnore] public float[]? Peaks
    {
        get => peaks != null && peaks.TryGetTarget(out var value) ? value : null;
        set => peaks = value == null ? null : new(value);
    }
    [System.Text.Json.Serialization.JsonIgnore] public string[] Tags
    {
        get => tags;
        set { tags = value; Changed(nameof(Tags)); Changed(nameof(TagsText)); Changed(nameof(TagTip)); }
    }
    [System.Text.Json.Serialization.JsonIgnore] public string? Note
    {
        get => note;
        set { note = value; Changed(nameof(Note)); Changed(nameof(NoteMark)); Changed(nameof(TagTip)); }
    }
    [System.Text.Json.Serialization.JsonIgnore] public bool Favorite { get => favorite; set { favorite = value; Changed(nameof(Favorite)); } }
    [System.Text.Json.Serialization.JsonIgnore] public string TagsText => string.Join("  ", Tags);
    [System.Text.Json.Serialization.JsonIgnore] public string NoteMark => string.IsNullOrWhiteSpace(Note) ? "" : "✎";
    [System.Text.Json.Serialization.JsonIgnore] public string TagTip =>
        (Tags.Length == 0 ? "无标签" : "标签：" + string.Join("、", Tags)) + (string.IsNullOrWhiteSpace(Note) ? "" : "\n备注：" + Note);
}

// Index-only folders that live in library.json; the disk is never modified.
public class VirtualFolder
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Parent { get; set; }
}

public static class ExportModes
{
    public const string Fixed = "fixed", Project = "project", Reaper = "reaper";
    public static string Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Project => Project,
        Reaper => Reaper,
        _ => Fixed
    };
    public static string Label(string? mode) => Parse(mode) switch
    {
        Project => "项目模式",
        Reaper => "REAPER 模式",
        _ => "固定存放模式"
    };
}

// One managed drag-out folder for 固定存放模式. AutoClean controls whether
// auto-cleanup (and "清理勾选位置") includes this folder.
public sealed class ExportLocation
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool AutoClean { get; set; } = true;
}

public static class ExportStorage
{
    public static string NormPath(string path)
    {
        var trimmed = path.Trim();
        try { return Path.GetFullPath(trimmed); } catch { return trimmed; }
    }
    static string Key(string path) => Path.TrimEndingDirectorySeparator(NormPath(path)).ToLowerInvariant();
    // Equal directories or one containing the other share disk space; keep
    // fixed locations and the free project folder strictly disjoint.
    public static bool Overlaps(string a, string b)
    {
        string x = Key(a), y = Key(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        static string Prefix(string dir) => Path.EndsInDirectorySeparator(dir) ? dir : dir + "\\";
        return x.StartsWith(Prefix(y), StringComparison.Ordinal) || y.StartsWith(Prefix(x), StringComparison.Ordinal);
    }
    public static ExportLocation? CurrentFixed(Library library) =>
        library.ExportLocations.FirstOrDefault(l => l.Id == library.CurrentExportLocation) ?? library.ExportLocations.FirstOrDefault();
    public static string FolderName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(NormPath(path)));
        return string.IsNullOrWhiteSpace(name) ? NormPath(path) : name;
    }
    public static string? ProjectConflict(Library library, string path)
    {
        var hit = library.ExportLocations.FirstOrDefault(l => Overlaps(l.Path, path));
        return hit == null ? null : $"该目录与固定存放模式的位置「{(string.IsNullOrWhiteSpace(hit.Name) ? FolderName(hit.Path) : hit.Name)}」重叠，请切换固定存放模式或选择其他目录。";
    }
    public static string? FixedConflict(Library library, string path)
    {
        if (!string.IsNullOrWhiteSpace(library.ProjectDirectory) && Overlaps(library.ProjectDirectory, path))
            return "该目录与项目模式的当前目录重叠，请切换项目模式或选择其他目录。";
        return null;
    }
    public static ExportLocation AddFixed(Library library, string path, string? name = null)
    {
        string full = NormPath(path);
        var existing = library.ExportLocations.FirstOrDefault(l => string.Equals(Key(l.Path), Key(full), StringComparison.Ordinal));
        if (existing != null) return existing;
        var location = new ExportLocation
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(name) ? FolderName(full) : name.Trim(),
            Path = full,
            AutoClean = true
        };
        library.ExportLocations.Add(location);
        if (string.IsNullOrWhiteSpace(library.CurrentExportLocation) || !library.ExportLocations.Any(l => l.Id == library.CurrentExportLocation))
            library.CurrentExportLocation = location.Id;
        return location;
    }
    public static void RemoveFixed(Library library, ExportLocation location)
    {
        library.ExportLocations.Remove(location);
        if (library.CurrentExportLocation == location.Id)
            library.CurrentExportLocation = library.ExportLocations.FirstOrDefault()?.Id;
    }
    public static void RememberProjectDirectory(Library library, string path)
    {
        string full = NormPath(path);
        library.ProjectDirectory = full;
        library.ProjectHistory.RemoveAll(p => string.Equals(Key(p), Key(full), StringComparison.Ordinal));
        library.ProjectHistory.Insert(0, full);
        if (library.ProjectHistory.Count > 12) library.ProjectHistory.RemoveRange(12, library.ProjectHistory.Count - 12);
    }
}

public class Library
{
    public static readonly string Home = AppContext.GetData("TestHome") as string ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CYEKSoundFactory");
    public static readonly string Renders = Path.Combine(Home, "Renders");
    public List<string> Roots { get; set; } = [];
    public Dictionary<string, int> Ratings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string[]> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Notes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Favorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<VirtualFolder> Folders { get; set; } = [];
    public Dictionary<string, string> FolderParents { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FolderNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> QuickAccess { get; set; } = [];
    public bool QuickAccessOpen { get; set; } = true;
    public bool FavoritesOnly { get; set; }
    public PaneLayout Wide { get; set; } = new();
    public PaneLayout Narrow { get; set; } = new();
    public bool HideNotes { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public Dictionary<string, ThemeColors> ThemeOverrides { get; set; } = [];
    public string? MotionId { get; set; }
    public bool ReduceMotion { get; set; }
    public string ThemeId { get; set; } = "mint";
    public int UiPercent { get; set; } = 100;
    // 窗口收纳：贴边停靠、鼠标离开自动收起、悬停边条拉出。
    public string DockEdge { get; set; } = "right";
    public List<string> DockEnabledEdges { get; set; } = ["right"];
    public bool DockAutoCollapse { get; set; } = true;
    public bool DockHoverExpand { get; set; } = true;
    public int DockLeaveMs { get; set; } = DockPrefs.DefaultLeaveMs;
    public int DockHoverMs { get; set; } = DockPrefs.DefaultHoverMs;
    public int DockAnimMs { get; set; } = DockPrefs.DefaultAnimMs;
    public int DockUndockDistance { get; set; } = DockPrefs.DefaultUndockDistance;
    public int DockBarWidth { get; set; } = DockPrefs.DefaultBarWidth;
    public bool DockArmed { get; set; }
    public bool DockCollapsed { get; set; }
    public string? DockHotkey { get; set; }
    // Legacy single drag-out directory (migrated into ExportLocations).
    public string? ExportDirectory { get; set; }
    public string ExportMode { get; set; } = ExportModes.Fixed;
    public List<ExportLocation> ExportLocations { get; set; } = [];
    public string? CurrentExportLocation { get; set; }
    public string? ProjectDirectory { get; set; }
    public List<string> ProjectHistory { get; set; } = [];
    public string? ReaperResourceDir { get; set; }
    public bool AutoCleanExports { get; set; }
    public int ExportRetentionDays { get; set; } = 30;
    [System.Text.Json.Serialization.JsonPropertyName("AutoPreview")]
    public bool Auto { get; set; } = true;
    public double RackDb { get; set; } = -12;
    public double MonitorDb { get; set; } = -12;
    public string? LastFolder { get; set; }
    public const string RealPrefix = "r:", VirtualPrefix = "v:";
    public static string RealFolderKey(string path) => RealPrefix + path;
    public static string VirtualFolderKey(string id) => VirtualPrefix + id;
    // Older libraries stored a plain directory path; normalize it to a node key.
    // R:\ and V:\ are also legal drive roots. A prefixed UNC path
    // (r:\\server\share) retains both leading separators after its key.
    internal static bool IsFolderKey(string value) =>
        (value.StartsWith(RealPrefix, StringComparison.OrdinalIgnoreCase) ||
         value.StartsWith(VirtualPrefix, StringComparison.OrdinalIgnoreCase)) &&
        (value.Length == 2 || value[2] is not ('\\' or '/') || value.StartsWith(@"r:\\", StringComparison.OrdinalIgnoreCase));

    public static string? NormalizeFolderKey(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (IsFolderKey(value))
        {
            if (value.StartsWith(VirtualPrefix, StringComparison.OrdinalIgnoreCase)) return value;
            if (!Path.EndsInDirectorySeparator(value)) return value;
            value = value[2..];
        }
        return RealFolderKey(Path.TrimEndingDirectorySeparator(value));
    }
    public void Normalize()
    {
        // Legacy JSON can contain differently cased keys for the same Windows
        // path. Merge these deterministically instead of failing the whole load.
        static Dictionary<string, T> Merge<T>(Dictionary<string, T>? source, bool directory = false)
        {
            var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            if (source != null)
                foreach (var (key, value) in source)
                    if (!string.IsNullOrWhiteSpace(key) && value != null)
                        result[directory ? Path.TrimEndingDirectorySeparator(key) : key] = value;
            return result;
        }
        Roots = (Roots ?? []).Where(p => !string.IsNullOrWhiteSpace(p) && !p.Contains('\0'))
            .Select(p => Path.TrimEndingDirectorySeparator(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        RackDb = double.IsFinite(RackDb) ? Math.Clamp(RackDb, -60, 0) : -12;
        MonitorDb = double.IsFinite(MonitorDb) ? Math.Clamp(MonitorDb, -60, 0) : -12;
        Ratings = Merge(Ratings);
        foreach (var key in Ratings.Where(p => p.Value is < 1 or > 5).Select(p => p.Key).ToArray()) Ratings.Remove(key);
        Tags = Merge(Tags);
        foreach (var (key, values) in Tags)
            if (values.Any(string.IsNullOrWhiteSpace)) Tags[key] = values.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        Notes = Merge(Notes);
        Favorites = new((Favorites ?? []).Where(p => !string.IsNullOrWhiteSpace(p)), StringComparer.OrdinalIgnoreCase);
        Folders = (Folders ?? []).Where(v => v != null && !string.IsNullOrWhiteSpace(v.Id))
            .DistinctBy(v => v.Id, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folder in Folders)
        {
            folder.Parent = NormalizeFolderKey(folder.Parent);
            folder.Name ??= "";
            if (string.IsNullOrWhiteSpace(folder.Name)) folder.Name = "文件夹";
        }
        FolderParents = Merge(FolderParents, true);
        foreach (var (path, parent) in FolderParents) FolderParents[path] = NormalizeFolderKey(parent) ?? "";
        FolderNames = Merge(FolderNames, true);
        QuickAccess = (QuickAccess ?? []).Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => IsFolderKey(p) ? NormalizeFolderKey(p)! : p).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Wide ??= new();
        Narrow ??= new();
        ExportMode = ExportModes.Parse(ExportMode);
        ExportDirectory = string.IsNullOrWhiteSpace(ExportDirectory) ? null : ExportStorage.NormPath(ExportDirectory);
        var locations = new List<ExportLocation>();
        foreach (var item in ExportLocations ?? [])
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Path)) continue;
            item.Path = ExportStorage.NormPath(item.Path);
            if (locations.Any(l => string.Equals(Path.TrimEndingDirectorySeparator(l.Path), Path.TrimEndingDirectorySeparator(item.Path), StringComparison.OrdinalIgnoreCase))) continue;
            if (string.IsNullOrWhiteSpace(item.Id) || locations.Any(l => l.Id == item.Id)) item.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(item.Name)) item.Name = ExportStorage.FolderName(item.Path);
            item.Name = item.Name.Trim();
            locations.Add(item);
        }
        ExportLocations = locations;
        // Older versions stored one ExportDirectory; adopt it as the first managed location.
        if (ExportLocations.Count == 0 && ExportDirectory != null)
        {
            ExportLocations.Add(new ExportLocation
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = ExportStorage.FolderName(ExportDirectory),
                Path = ExportDirectory,
                AutoClean = true
            });
            CurrentExportLocation = ExportLocations[0].Id;
        }
        ExportDirectory = null;
        if (ExportLocations.Count > 0 && !ExportLocations.Any(l => l.Id == CurrentExportLocation))
            CurrentExportLocation = ExportLocations[0].Id;
        if (ExportLocations.Count == 0) CurrentExportLocation = null;
        ProjectDirectory = string.IsNullOrWhiteSpace(ProjectDirectory) ? null : ExportStorage.NormPath(ProjectDirectory);
        ProjectHistory = (ProjectHistory ?? []).Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(ExportStorage.NormPath).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        ReaperResourceDir = string.IsNullOrWhiteSpace(ReaperResourceDir) ? null : ExportStorage.NormPath(ReaperResourceDir);
        if (ExportRetentionDays <= 0) ExportRetentionDays = 30;
        ExportRetentionDays = Math.Clamp(ExportRetentionDays, 1, 3650);
        Themes.Normalize(this);
        DockPrefs.Sanitize(this);
    }
    public static T Load<T>(string name) where T : new()
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(Home, name))) ?? new();
            if (value is Library library) library.Normalize();
            return value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public static void Store<T>(string name, T value)
    {
        Directory.CreateDirectory(Home);
        var target = Path.Combine(Home, name);
        var temp = target + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) JsonSerializer.Serialize(output, value, new JsonSerializerOptions { IgnoreReadOnlyProperties = true });
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Save() => Store("library.json", this);
    // Keep existing UTF-16 limits without splitting a supplementary character.
    internal static string LimitText(string text, int limit) => text.Length <= limit ? text :
        text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    public static bool Supported(string path) => IsSupported(path.AsSpan());
    static bool IsSupported(ReadOnlySpan<char> path)
    {
        int dot = path.LastIndexOf('.');
        if (dot < 0) return false;
        var ext = path[(dot + 1)..];
        return ext.Equals("aif", StringComparison.OrdinalIgnoreCase) || ext.Equals("aiff", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("aifc", StringComparison.OrdinalIgnoreCase) || ext.Equals("wav", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("wave", StringComparison.OrdinalIgnoreCase) || ext.Equals("flac", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("ogg", StringComparison.OrdinalIgnoreCase) || ext.Equals("mp3", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("caf", StringComparison.OrdinalIgnoreCase) || ext.Equals("w64", StringComparison.OrdinalIgnoreCase)
            || ext.Equals("rf64", StringComparison.OrdinalIgnoreCase);
    }

    const string IndexFile = "index.bin";
    static readonly byte[] IndexMagic = "CYEKIDX2"u8.ToArray();
    readonly struct FoundFile(string path, long modified, long bytes)
    {
        public readonly string Path = path;
        public readonly long Modified = modified, Bytes = bytes;
    }

    // FileSystemEnumerable walks the directory tree without allocating FileInfo objects
    // for unsupported files; only supported paths become strings.
    static IEnumerable<FoundFile> EnumerateFiles(string root, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        var files = new FileSystemEnumerable<FoundFile>(root,
            (ref FileSystemEntry entry) => new FoundFile(entry.ToFullPath(), entry.LastWriteTimeUtc.UtcDateTime.Ticks, entry.Length), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && IsSupported(entry.FileName)
        };
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            yield return file;
        }
    }

    // Binary index: much faster than re-parsing a large JSON document on every scan.
    static Dictionary<string, Entry> LoadIndex(CancellationToken token, out bool rewrite)
    {
        rewrite = true;
        static bool Valid(string path, long modified, long bytes, double seconds, int rate, int channels, int bits) =>
            !string.IsNullOrEmpty(path) && !path.Contains('\0') && modified >= 0 && modified <= DateTime.MaxValue.Ticks &&
            bytes > 0 && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds && rate > 0 &&
            channels is > 0 and <= 1024 && bits is 0 or 8 or 16 or 24 or 32 or 64;
        var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var target = Path.Combine(Home, IndexFile);
            if (File.Exists(target))
            {
                using var file = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                using var stream = new BufferedStream(file, 1 << 16);
                using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8);
                if (!reader.ReadBytes(IndexMagic.Length).AsSpan().SequenceEqual(IndexMagic)) return map;
                int count = reader.ReadInt32();
                if (count < 0) return map;
                // Size the map up front: growing to 331k entries otherwise rehashes a dozen times.
                map = new Dictionary<string, Entry>((int)Math.Min((file.Length - 12) / 38, Math.Min(count, 500000)), StringComparer.OrdinalIgnoreCase);
                var pathBuffer = new byte[1024];
                var utf8 = new System.Text.UTF8Encoding(false, true);
                string previous = "";
                HashSet<string>? duplicates = null;
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int length = reader.Read7BitEncodedInt();
                    if (length is <= 0 or > 131072) throw new InvalidDataException();
                    if (length > pathBuffer.Length) pathBuffer = new byte[length];
                    stream.ReadExactly(pathBuffer.AsSpan(0, length));
                    long modified = reader.ReadInt64(), bytes = reader.ReadInt64();
                    double seconds = reader.ReadDouble();
                    int rate = reader.ReadInt32(), channels = reader.ReadInt32(), bits = reader.ReadInt32();
                    string path;
                    try { path = utf8.GetString(pathBuffer, 0, length); }
                    catch (System.Text.DecoderFallbackException) { continue; }
                    if (!Valid(path, modified, bytes, seconds, rate, channels, bits)) continue;
                    var item = new Entry(path, modified, bytes, seconds, rate, channels, bits);
                    item.ShareFolder(previous);
                    previous = item.Folder;
                    if (duplicates?.Contains(path) == true) continue;
                    if (!map.TryAdd(path, item))
                    {
                        // A conflicting pair has no trustworthy winner.
                        map.Remove(path);
                        (duplicates ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
                    }
                }
                rewrite = map.Count != count || stream.Position != file.Length;
                return map;
            }
            if (File.Exists(Path.Combine(Home, "index.json")))
                foreach (var record in Load<List<JsonElement>>("index.json"))
                {
                    token.ThrowIfCancellationRequested();
                    Entry? x;
                    try { x = record.Deserialize<Entry>(); }
                    catch (JsonException) { continue; }
                    if (x != null && Valid(x.Path, x.Modified, x.Bytes, x.Seconds, x.Rate, x.Channels, x.Bits))
                    {
                        x.Rating = 0; // Ratings are owned by library.json, never by the header cache.
                        map[x.Path] = x;
                    }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException)
        {
            // Keep complete rows before a torn record. Scan still verifies
            // timestamps and lengths and rewrites the damaged index.
        }
        return map;
    }

    static void StoreIndex(List<Entry> items)
    {
        Directory.CreateDirectory(Home);
        var target = Path.Combine(Home, IndexFile);
        var temp = target + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8))
            {
                writer.Write(IndexMagic);
                writer.Write(items.Count);
                foreach (var x in items)
                {
                    writer.Write(x.Path);
                    writer.Write(x.Modified);
                    writer.Write(x.Bytes);
                    writer.Write(x.Seconds);
                    writer.Write(x.Rate);
                    writer.Write(x.Channels);
                    writer.Write(x.Bits);
                }
            }
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        try
        {
            var legacy = Path.Combine(Home, "index.json");
            if (File.Exists(legacy)) File.Delete(legacy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static (List<Entry> Items, int Failed) Scan(string[] roots, IProgress<ScanProgress> progress, CancellationToken token)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        token.ThrowIfCancellationRequested();
        var pending = new List<FoundFile>();
        var clock = Stopwatch.StartNew();
        long lastReport = -1000;
        void Report(int count, int total, string name, bool force = false)
        {
            long now = clock.ElapsedMilliseconds;
            long previous = Interlocked.Read(ref lastReport);
            if (!force && now - previous < 90) return;
            if (Interlocked.CompareExchange(ref lastReport, now, previous) != previous) return;
            progress.Report(new(count, total, name));
        }
        int failed = 0;
        void CollectFiles()
        {
            foreach (var root in roots)
            {
                try
                {
                    foreach (var file in EnumerateFiles(root, token))
                    {
                        if (!seen.Add(file.Path)) continue;
                        pending.Add(file);
                        if (pending.Count % 256 == 0) Report(pending.Count, 0, Path.GetFileName(file.Path));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { failed++; }
            }
        }
        // The directory walk and binary cache read have no shared mutable state.
        Dictionary<string, Entry>? cache = null;
        bool rewrite = false;
        Parallel.Invoke(new ParallelOptions { CancellationToken = token }, CollectFiles, () => cache = LoadIndex(token, out rewrite));
        var items = new Entry?[pending.Count];
        var todo = new List<int>();
        int cachedCount = cache!.Count;
        for (int i = 0; i < pending.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var file = pending[i];
            if (cache.TryGetValue(file.Path, out var cached) && cached.Modified == file.Modified && cached.Bytes == file.Bytes)
                items[i] = cached;
            else todo.Add(i);
        }
        cache = null;
        int done = pending.Count - todo.Count, failedProbe = 0, next = -1;
        if (todo.Count > 0)
        {
            int workers = Math.Min(6, Math.Max(2, Environment.ProcessorCount));
            var options = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token };
            Parallel.For(0, workers, options, _ =>
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int k = Interlocked.Increment(ref next);
                    if (k >= todo.Count) break;
                    int i = todo[k];
                    var file = pending[i];
                    try
                    {
                        using var sound = new SoundFile(file.Path);
                        var h = sound.Header;
                        items[i] = new Entry(file.Path, file.Modified, file.Bytes, h.Frames / (double)h.Rate, h.Rate, h.Channels, h.Bits);
                    }
                    catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        Interlocked.Increment(ref failedProbe);
                    }
                    int count = Interlocked.Increment(ref done);
                    if ((count & 15) == 0) Report(count, pending.Count, Path.GetFileName(file.Path));
                }
            });
        }
        token.ThrowIfCancellationRequested();
        progress.Report(new(pending.Count, pending.Count, "正在保存索引…"));
        var result = new List<Entry>(pending.Count);
        foreach (var item in items) if (item != null) result.Add(item);
        // Rewriting the 55 MB index on every start is wasted work when nothing changed,
        // but a legacy index.json still needs one scan to migrate to index.bin.
        if (rewrite || todo.Count > 0 || cachedCount != result.Count || !File.Exists(Path.Combine(Home, IndexFile))) StoreIndex(result);
        return (result, failed + failedProbe);
    }
}

public class Stars : FrameworkElement
{
    public event Action<Entry, int>? Rate;
    public Stars()
    {
        DataContextChanged += (_, e) =>
        {
            Cursor = e.NewValue is Entry ? Cursors.Hand : null;
            ToolTip = e.NewValue is Entry ? "单击评分，再次点击同一颗星取消" : null;
            if (e.OldValue is Entry old) PropertyChangedEventManager.RemoveHandler(old, Redraw, nameof(Entry.Rating));
            if (e.NewValue is Entry row) PropertyChangedEventManager.AddHandler(row, Redraw, nameof(Entry.Rating));
            InvalidateVisual();
        };
    }
    void Redraw(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();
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
        var fill = Paint.Amber;
        var on = new Pen(fill, 1);
        var off = new Pen(Themes.Ink("Outline"), 1);
        double offset = ActualHeight * .5 - 14;
        if (offset != 0) dc.PushTransform(new TranslateTransform(0, offset));
        for (int i = 0; i < shapes.Length; i++)
            dc.DrawGeometry(i < item.Rating ? fill : null, i < item.Rating ? on : off, shapes[i]);
        if (offset != 0) dc.Pop();
    }
    static readonly StreamGeometry[] shapes = Enumerable.Range(0, 5).Select(i =>
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            for (int k = 0; k < 10; k++)
            {
                double rad = k % 2 == 0 ? 7.2 : 3.6;
                Point p = new(9 + i * 18 + Math.Sin(k * Math.PI / 5) * rad, 14 - Math.Cos(k * Math.PI / 5) * rad);
                if (k == 0) g.BeginFigure(p, true, true); else g.LineTo(p, true, false);
            }
        }
        shape.Freeze();
        return shape;
    }).ToArray();
}

public class Heart : FrameworkElement
{
    public event Action<Entry>? Toggled;
    public Heart()
    {
        Cursor = Cursors.Hand; ToolTip = "收藏 / 取消收藏（F）";
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is Entry old) PropertyChangedEventManager.RemoveHandler(old, Redraw, nameof(Entry.Favorite));
            if (e.NewValue is Entry row) PropertyChangedEventManager.AddHandler(row, Redraw, nameof(Entry.Favorite));
            InvalidateVisual();
        };
    }
    void Redraw(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (DataContext is Entry row)
        {
            Toggled?.Invoke(row);
            InvalidateVisual(); e.Handled = true;
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (DataContext is not Entry item) return;
        double s = Math.Min(ActualWidth, ActualHeight) / 20.0;
        double ox = (ActualWidth - 20 * s) / 2, oy = (ActualHeight - 20 * s) / 2;
        if (s <= 0) return;
        bool transform = s != 1 || ox != 0 || oy != 0;
        if (transform) dc.PushTransform(new MatrixTransform(s, 0, 0, s, ox, oy));
        dc.DrawGeometry(item.Favorite ? Paint.Amber : null, new Pen(item.Favorite ? Paint.Amber : Themes.Ink("Outline"), 1.4 / s), shape);
        if (transform) dc.Pop();
    }
    static readonly StreamGeometry shape = MakeHeart();
    static StreamGeometry MakeHeart()
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(10, 17.5), true, true);
            g.BezierTo(new Point(2, 12), new Point(.5, 8), new Point(.5, 6), true, false);
            g.BezierTo(new Point(.5, 1.5), new Point(6.5, .5), new Point(10, 5), true, false);
            g.BezierTo(new Point(13.5, .5), new Point(19.5, 1.5), new Point(19.5, 6), true, false);
            g.BezierTo(new Point(19.5, 8), new Point(18, 12), new Point(10, 17.5), true, false);
        }
        shape.Freeze();
        return shape;
    }
}

public class Spark : FrameworkElement
{
    static readonly SemaphoreSlim workers = new(2);
    readonly System.Windows.Threading.DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(55) };
    CancellationTokenSource? pending;
    static int Expected(Entry item) => PeakCache.Bins * item.Channels;
    float[]? visible;
    bool Ready(Entry item)
    {
        visible = item.Peaks;
        return visible != null && (visible.Length == 0 || visible.Length == Expected(item));
    }
    public Spark()
    {
        DataContextChanged += (_, _) => Queue();
        Loaded += (_, _) => { if (pending == null) Queue(); };
        Unloaded += (_, _) => Cancel();
        delay.Tick += (_, _) => Start();
    }
    void Cancel()
    {
        delay.Stop();
        pending?.Cancel();
        pending = null;
        visible = null;
    }
    void Queue()
    {
        // Most rows disappear before the delay expires during rapid paging.
        // Don't create an async operation (and cancellation exception) for them.
        Cancel();
        InvalidateVisual();
        if (DataContext is not Entry item || Ready(item)) return;
        visible = PeakCache.TryMemory(item);
        if (visible != null) item.Peaks = visible;
        else if (IsLoaded) delay.Start();
    }
    async void Start()
    {
        delay.Stop();
        if (!IsLoaded || DataContext is not Entry item) return;
        using var cts = pending = new CancellationTokenSource();
        var token = cts.Token;
        bool acquired = false;
        try
        {
            await workers.WaitAsync(token);
            acquired = true;
            if (token.IsCancellationRequested || !ReferenceEquals(DataContext, item)) return;
            if (Ready(item)) { InvalidateVisual(); return; }
            var peaks = await Task.Run(() =>
            {
                var cached = PeakCache.Get(item.Path, item.Modified, item.Bytes, item.Channels);
                if (cached != null) return cached;
                var result = SoundFile.Peaks(item.Path, PeakCache.Bins, token);
                if (!token.IsCancellationRequested && result.Length == Expected(item) && item.Channels <= PeakCache.MaxChannels)
                    PeakCache.Put(item.Path, item.Modified, item.Bytes, item.Channels, result);
                return result;
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(DataContext, item)) return;
            item.Peaks = visible = peaks;
            InvalidateVisual();
        }
        catch (OperationCanceledException) { }
        catch { if (!token.IsCancellationRequested) item.Peaks = []; }
        finally
        {
            if (pending == cts) pending = null;
            if (acquired) workers.Release();
        }
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not Entry item || (visible ?? item.Peaks) is not { Length: > 0 } values) return;
        int ch = item.Channels, bins = PeakCache.Bins;
        if (ch < 1 || values.Length != bins * ch) return;
        float max = 0;
        foreach (float v in values) if (v > max) max = v;
        if (max <= 0) return;
        var pen = new Pen(Themes.Ink("Thumbnail"), Math.Max(1, ActualWidth / bins - .45));
        // Stack one row per channel (left on top for stereo), sharing the scale
        // so quieter channels still read as quieter.
        double band = ActualHeight / ch, scale = Math.Max(.01, (band / 2 - 1) / max);
        // One drawing references the live theme pen once, instead of building
        // hundreds of WPF Freezable contexts per recycled stereo thumbnail.
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            for (int c = 0; c < ch; c++)
            {
                double mid = (c + .5) * band;
                int row = c * bins;
                for (int i = 0; i < bins; i++)
                {
                    double x = (i + .5) * ActualWidth / bins, h = Math.Max(.45, values[row + i] * scale);
                    g.BeginFigure(new(x, mid - h), false, false);
                    g.LineTo(new(x, mid + h), true, false);
                }
            }
        }
        shape.Freeze();
        dc.DrawGeometry(null, pen, shape);
    }
}
