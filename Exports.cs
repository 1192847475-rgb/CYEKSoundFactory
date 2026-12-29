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
    public DateTime WrittenUtc { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Managed => !string.IsNullOrWhiteSpace(Hash) && Kind is "FX" or "Clip";
}

public sealed class ExportStore
{
    public List<ExportEntry> Items { get; set; } = [];
}

public sealed record ExportCleanResult(int Deleted, long FreedBytes, int Locked, int Kept);

public static class ExportManager
{
    public const int MaxListed = 200;

    public static string Hash(Clip clip, CancellationToken token = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> head = stackalloc byte[8];
        BitConverter.TryWriteBytes(head[..4], clip.Rate);
        BitConverter.TryWriteBytes(head[4..], clip.Channels);
        hash.AppendData(head);
        const int block = 65536;
        for (int i = 0; i < clip.Data.Length; i += block)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(MemoryMarshal.AsBytes(clip.Data.AsSpan(i, Math.Min(block, clip.Data.Length - i))));
        }
        return Convert.ToHexString(hash.GetHashAndReset().AsSpan(0, 4)).ToLowerInvariant();
    }

    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = Library.LimitText(name, 80).Select(c => invalid.Contains(c) ? '_' : c).ToArray();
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
        store.Items.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Path));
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
        foreach (var location in library.ExportLocations) Add(location.Path);
        Add(library.ExportDirectory);
        Add(Library.Renders);
        return dirs;
    }

    // 勾选参与自动清理的固定位置（外加旧版拖出目录，保持兼容）。
    public static List<string> CheckedDirectories(Library library)
    {
        var dirs = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string full;
            try { full = Path.GetFullPath(value); } catch { return; }
            if (!dirs.Contains(full, StringComparer.OrdinalIgnoreCase)) dirs.Add(full);
        }
        foreach (var location in library.ExportLocations.Where(l => l.AutoClean)) Add(location.Path);
        Add(Library.Renders);
        return dirs;
    }

    public static DateTime LastUsed(ExportEntry entry) =>
        entry.LastUsedUtc == default ? entry.CreatedUtc : entry.LastUsedUtc;

    // The management UI never needs to discover or adopt unrelated WAV files.
    public static List<ExportEntry> ManagedFiles(ExportStore store, IEnumerable<string> directories, CancellationToken token)
    {
        var allowed = directories.Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<ExportEntry>();
        foreach (var entry in store.Items)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Managed || !Path.IsPathFullyQualified(entry.Path)) continue;
            try
            {
                var info = new FileInfo(entry.Path);
                if (info.DirectoryName == null || !allowed.Contains(info.DirectoryName) ||
                    !info.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
                    !info.Exists || info.Length != entry.Bytes ||
                    entry.WrittenUtc != default && entry.WrittenUtc != info.LastWriteTimeUtc) continue;
                result.Add(entry);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return result.OrderByDescending(LastUsed).ToList();
    }

    public static List<ExportEntry> Sync(ExportStore store, IEnumerable<string> directories, bool save = true, CancellationToken token = default)
    {
        store.Items ??= [];
        bool changed = false;
        var known = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in store.Items)
        {
            token.ThrowIfCancellationRequested();
            if (entry == null || string.IsNullOrWhiteSpace(entry.Path)) continue;
            try { entry.Path = Path.GetFullPath(entry.Path); } catch { continue; }
            known[entry.Path] = entry;
        }
        var result = new List<ExportEntry>();
        var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in directories)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string dir;
            try { dir = Path.GetFullPath(raw); } catch { continue; }
            if (!Directory.Exists(dir) || !scanned.Add(Path.TrimEndingDirectorySeparator(dir))) continue;
            IEnumerable<string> files;
            try { files = Directory.GetFiles(dir, "*.wav"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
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
                    if (entry.Managed && (entry.Bytes != info.Length ||
                        entry.WrittenUtc != default && entry.WrittenUtc != info.LastWriteTimeUtc))
                    {
                        entry.Hash = "";
                        changed = true;
                    }
                    if (entry.Bytes != info.Length) { entry.Bytes = info.Length; changed = true; }
                    if (entry.CreatedUtc == default) { entry.CreatedUtc = info.CreationTimeUtc; changed = true; }
                    if (entry.LastUsedUtc == default) { entry.LastUsedUtc = info.LastWriteTimeUtc; changed = true; }
                }
                result.Add(entry);
            }
        }
        // An offline drive must not lose its pin records when a different location is scanned.
        int removed = store.Items.RemoveAll(e => e == null || string.IsNullOrWhiteSpace(e.Path));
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
        int index = store.Items.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        var previous = index < 0 ? null : store.Items[index];
        var info = new FileInfo(path);
        var next = new ExportEntry
        {
            Path = path, CreatedUtc = previous?.CreatedUtc ?? nowUtc, Pinned = previous?.Pinned ?? false,
            Hash = hash, Kind = rack ? "FX" : "Clip", Seconds = clip.Seconds,
            Bytes = info.Length, WrittenUtc = info.LastWriteTimeUtc, LastUsedUtc = nowUtc
        };
        if (index < 0) store.Items.Add(next);
        else store.Items[index] = next;
        try { Save(store); }
        catch
        {
            if (previous == null) store.Items.Remove(next);
            else store.Items[index] = previous;
            throw;
        }
    }

    public static void Remove(ExportStore store, string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { return; }
        int removed = store.Items.RemoveAll(e => string.Equals(e.Path, full, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) Save(store);
    }

    public static void WriteClip(string path, Clip clip, CancellationToken token = default)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            SoundFile.Write(temp, clip, token);
            token.ThrowIfCancellationRequested();
            // Drag exports never own a pre-existing file, even if its size is wrong.
            File.Move(temp, path);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static ExportCleanResult Clean(ExportStore store, IEnumerable<string> directories, DateTime cutoffUtc, bool all,
        CancellationToken token = default, bool managedOnly = false)
    {
        var entries = managedOnly ? ManagedFiles(store, directories, token) : Sync(store, directories, save: false, token: token);
        return DeleteSelected(store, entries.Where(e => all || LastUsed(e) < cutoffUtc).ToList(), token,
            entries.Count);
    }

    internal static ExportCleanResult DeleteSelected(ExportStore store, List<ExportEntry> targets, CancellationToken token, int total)
    {
        int deleted = 0, locked = 0, kept = total - targets.Count;
        long freed = 0;
        var removed = new HashSet<ExportEntry>();
        foreach (var entry in targets)
        {
            if (token.IsCancellationRequested) break;
            if (entry.Pinned) { kept++; continue; }
            try
            {
                if (!File.Exists(entry.Path)) continue;
                var info = new FileInfo(entry.Path);
                long bytes = info.Length;
                if (bytes != entry.Bytes || entry.WrittenUtc != default && entry.WrittenUtc != info.LastWriteTimeUtc)
                { kept++; continue; }
                File.Delete(entry.Path);
                deleted++;
                freed += bytes;
                removed.Add(entry);
            }
            catch (IOException) { locked++; kept++; }
            catch (UnauthorizedAccessException) { locked++; kept++; }
        }
        if (store.Items.RemoveAll(removed.Contains) != 0) Save(store);
        token.ThrowIfCancellationRequested();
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
