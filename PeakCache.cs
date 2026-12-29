using System.Text;

namespace CYEKSoundFactory;

// Quantized waveform thumbnails, one 96-bin row per channel, appended to
// %LOCALAPPDATA%\CYEKSoundFactory\peaks.bin. Entries are validated by modification
// time, byte length and channel count, so edited files recompute.
public static class PeakCache
{
    public const int Bins = 96;
    public const int MaxChannels = 16;
    const string Magic = "CYEKPK2\n";
    // The append-only cache is disposable. Bound both the startup read and
    // growth from frequently modified files, including on a read-only volume.
    const long MaxBytes = 128L << 20;
    const int MaxEntries = 500000;
    static readonly UTF8Encoding utf8 = new(false, true);
    static readonly object gate = new();
    static Dictionary<string, (long Modified, long Bytes, int Channels, byte[] Peaks)>? entries;
    static string FilePath => Path.Combine(Library.Home, "peaks.bin");

    static long validLength;
    static readonly byte[] header = Encoding.ASCII.GetBytes(Magic);

    // Across instances FileShare.Read serializes writers. Retry a short sharing
    // conflict, but leave permanent errors to the in-memory fallback.
    static FileStream OpenWriter(FileMode mode)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(FilePath, mode, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && attempt < 5)
            {
                Thread.Sleep(2 << attempt);
            }
        }
    }

    static long ReadPrefix(FileStream file, bool populate)
    {
        if (file.Length > MaxBytes) return 0;
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(header.Length).AsSpan().SequenceEqual(header)) return 0;
        long valid = header.Length;
        while (file.Position < file.Length)
        {
            try
            {
                int length = reader.ReadInt32();
                if (length is <= 0 or > 4096) break;
                var name = utf8.GetString(reader.ReadBytes(length));
                if (name.Length == 0 || name.Contains('\0')) break;
                long modified = reader.ReadInt64(), bytes = reader.ReadInt64();
                int channels = reader.ReadByte();
                if (modified < 0 || modified > DateTime.MaxValue.Ticks || bytes <= 0 || channels is < 1 or > MaxChannels) break;
                var data = reader.ReadBytes(Bins * channels);
                if (data.Length != Bins * channels) break;
                if (populate)
                {
                    if (entries!.Count >= MaxEntries) entries.Clear();
                    entries[name] = (modified, bytes, channels, data);
                }
                valid = file.Position;
            }
            catch (Exception ex) when (ex is EndOfStreamException or DecoderFallbackException) { break; }
        }
        return valid;
    }

    static void EnsureLoaded()
    {
        if (entries != null) return;
        entries = new(StringComparer.OrdinalIgnoreCase);
        validLength = 0;
        if (!File.Exists(FilePath)) return;
        try
        {
            FileStream file;
            try { file = OpenWriter(FileMode.Open); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            using (file)
            {
                validLength = ReadPrefix(file, true);
                if (file.CanWrite && validLength != file.Length) file.SetLength(validLength);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Keep complete records. */ }
    }

    // Keep only quantized bytes until a visible row requests its waveform.
    public static float[]? Get(string path, long modified, long bytes, int channels)
    {
        lock (gate)
        {
            EnsureLoaded();
            return Lookup(path, modified, bytes, channels);
        }
    }

    // A UI lookup must never open a file or wait for a writer.
    internal static float[]? TryMemory(Entry item)
    {
        if (!System.Threading.Monitor.TryEnter(gate)) return null;
        try { return entries == null ? null : Lookup(item.Path, item.Modified, item.Bytes, item.Channels); }
        finally { System.Threading.Monitor.Exit(gate); }
    }

    static float[]? Lookup(string path, long modified, long bytes, int channels)
    {
        if (!entries!.TryGetValue(path, out var item) || item.Modified != modified || item.Bytes != bytes
            || item.Channels != channels) return null;
        var peaks = new float[item.Peaks.Length];
        for (int i = 0; i < peaks.Length; i++) peaks[i] = item.Peaks[i] / 255f;
        return peaks;
    }

    public static void Put(string path, long modified, long bytes, int channels, float[] peaks)
    {
        if (channels is < 1 or > MaxChannels || peaks.Length != Bins * channels ||
            modified < 0 || modified > DateTime.MaxValue.Ticks || bytes <= 0 || path.Contains('\0') ||
            path.Length is 0 or > 4096) return;
        byte[] name;
        try { name = utf8.GetBytes(path); }
        catch (EncoderFallbackException) { return; }
        if (name.Length > 4096) return;
        lock (gate)
        {
            EnsureLoaded();
            var data = new byte[Bins * channels];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(peaks[i], 0f, 1f) * 255f), 0, 255);
            }
            bool rotate = entries!.Count >= MaxEntries;
            if (rotate) entries.Clear();
            entries[path] = (modified, bytes, channels, data);
            try
            {
                Directory.CreateDirectory(Library.Home);
                using var file = OpenWriter(FileMode.OpenOrCreate);
                if (rotate || file.Length + 21 + name.Length + data.Length > MaxBytes)
                {
                    file.SetLength(0);
                    validLength = 0;
                    entries.Clear();
                    entries[path] = (modified, bytes, channels, data);
                }
                else if (file.Length != validLength)
                {
                    // A failed flush or a second instance may have left a partial
                    // record. Never append behind it, even within this process.
                    validLength = ReadPrefix(file, false);
                    if (file.Length != validLength) file.SetLength(validLength);
                }
                bool fresh = file.Length == 0;
                file.Position = file.Length;
                using var writer = new BinaryWriter(file, Encoding.UTF8);
                if (fresh) writer.Write(header);
                writer.Write(name.Length);
                writer.Write(name);
                writer.Write(modified);
                writer.Write(bytes);
                writer.Write((byte)channels);
                writer.Write(data);
                writer.Flush();
                validLength = file.Position;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
