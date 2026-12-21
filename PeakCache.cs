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
    static readonly object gate = new();
    static Dictionary<string, (long Modified, long Bytes, int Channels, float[] Peaks)>? entries;
    static string FilePath => Path.Combine(Library.Home, "peaks.bin");

    static void EnsureLoaded()
    {
        if (entries != null) return;
        var map = new Dictionary<string, (long, long, int, float[])>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = FilePath;
            if (File.Exists(path))
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
                var magic = Encoding.ASCII.GetBytes(Magic);
                var header = reader.ReadBytes(magic.Length);
                long valid = header.AsSpan().SequenceEqual(magic) ? header.Length : 0;
                if (valid > 0)
                {
                    while (file.Position < file.Length)
                    {
                        try
                        {
                            int length = reader.ReadInt32();
                            if (length is <= 0 or > 4096) break;
                            var name = Encoding.UTF8.GetString(reader.ReadBytes(length));
                            if (name.Length == 0) break;
                            long modified = reader.ReadInt64(), bytes = reader.ReadInt64();
                            int channels = reader.ReadByte();
                            if (channels is < 1 or > MaxChannels) break;
                            var data = reader.ReadBytes(Bins * channels);
                            if (data.Length != Bins * channels) break;
                            var peaks = new float[Bins * channels];
                            for (int i = 0; i < peaks.Length; i++) peaks[i] = data[i] / 255f;
                            map[name] = (modified, bytes, channels, peaks);
                            valid = file.Position;
                        }
                        catch (EndOfStreamException) { break; }
                    }
                }
                if (valid != file.Length) file.SetLength(valid);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { map.Clear(); }
        entries = map;
    }

    // Shared read-only array. Callers must not mutate the result; Put replaces the entry.
    public static float[]? Get(string path, long modified, long bytes, int channels)
    {
        lock (gate)
        {
            EnsureLoaded();
            return entries!.TryGetValue(path, out var item) && item.Modified == modified && item.Bytes == bytes
                && item.Channels == channels ? item.Peaks : null;
        }
    }

    public static void Put(string path, long modified, long bytes, int channels, float[] peaks)
    {
        if (channels is < 1 or > MaxChannels || peaks.Length != Bins * channels) return;
        lock (gate)
        {
            EnsureLoaded();
            var data = new byte[Bins * channels];
            var copy = new float[Bins * channels];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(peaks[i], 0f, 1f) * 255f), 0, 255);
                copy[i] = data[i] / 255f;
            }
            entries![path] = (modified, bytes, channels, copy);
            try
            {
                Directory.CreateDirectory(Library.Home);
                bool fresh = !File.Exists(FilePath) || new FileInfo(FilePath).Length == 0;
                using var file = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
                using var writer = new BinaryWriter(file, Encoding.UTF8);
                if (fresh) writer.Write(Encoding.ASCII.GetBytes(Magic));
                var name = Encoding.UTF8.GetBytes(path);
                writer.Write(name.Length);
                writer.Write(name);
                writer.Write(modified);
                writer.Write(bytes);
                writer.Write((byte)channels);
                writer.Write(data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
