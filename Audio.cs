global using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Numerics;
using NAudio.Dsp;
using NAudio.Wave;
using SoundTouch;

namespace CYEKSoundFactory;

public sealed record Clip(string Name, float[] Data, int Rate, int Channels)
{
    public int Frames => Data.Length / Channels;
    public double Seconds => (double)Frames / Rate;
    // Silence-separated one-shots. Inspect 5 ms windows with a threshold relative to peak.
    public List<(double A, double B)> Regions()
    {
        int hop = Math.Max(1, Rate / 200);
        var energy = new float[(Frames + hop - 1) / hop];
        for (int i = 0; i < energy.Length; i++)
        {
            float peak = 0;
            int stop = Math.Min((i + 1) * hop, Frames) * Channels;
            for (int j = i * hop * Channels; j < stop; j++) peak = Math.Max(peak, Math.Abs(Data[j]));
            energy[i] = peak;
        }
        float threshold = Math.Max(1e-6f, energy.Max() * .0126f);
        var regions = new List<(double, double)>();
        int first = -1, last = -1;
        for (int i = 0; i <= energy.Length; i++)
        {
            if (i < energy.Length && energy[i] > threshold)
            {
                if (first < 0) first = i;
                last = i;
            }
            else if (first >= 0 && (i - last >= 24 || i == energy.Length))
            {
                regions.Add((Math.Max(0, first - 2) * hop / (double)Frames, Math.Min(1, (last + 9) * hop / (double)Frames)));
                first = -1;
            }
        }
        return regions;
    }
    public Clip Slice(double a, double b)
    {
        if (a == 0 && b == 1) return this;
        int start = Math.Clamp((int)Math.Round(a * Frames), 0, Frames - 1);
        int end = Math.Clamp((int)Math.Round(b * Frames), start + 1, Frames);
        if (start == 0 && end == Frames) return this;
        return this with { Data = Data[(start * Channels)..(end * Channels)] };
    }
}

// Exact channel extrema for full blocks. Only the two partial edges of each
// pixel need individual samples when zooming or repainting a long waveform.
internal sealed class WavePeaks
{
    const int Block = 128;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Clip, WavePeaks> cache = new();
    // 64 KiB pages keep the peak table off the large object heap, even
    // immediately after decoding a large clip. Each slot holds one min/max pair.
    const int PageSize = 8192;
    readonly (float Min, float Max)[][] blocks;
    ref (float Min, float Max) At(int i) => ref blocks[i / PageSize][i % PageSize];

    WavePeaks(Clip clip, CancellationToken token)
    {
        int channels = clip.Channels;
        int count = clip.Frames / Block * channels;
        blocks = new (float, float)[(count + PageSize - 1) / PageSize][];
        for (int i = 0; i < blocks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            blocks[i] = new (float, float)[Math.Min(PageSize, count - i * PageSize)];
        }
        if (Vector.IsHardwareAccelerated && channels is 1 or 2)
        {
            // Each vector lane always belongs to the same channel, including
            // interleaved stereo. Reduce the lanes once per complete block.
            int width = Vector<float>.Count;
            for (int i = 0; i < count; i += channels)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var low = Vector<float>.Zero;
                var high = Vector<float>.Zero;
                int end = (i + channels) * Block;
                for (int j = i * Block; j < end; j += width)
                {
                    var samples = new Vector<float>(clip.Data, j);
                    low = Vector.Min(samples, low);
                    high = Vector.Max(samples, high);
                }
                for (int c = 0; c < channels; c++)
                {
                    float min = 0, max = 0;
                    for (int k = c; k < width; k += channels)
                    {
                        if (low[k] < min) min = low[k];
                        if (high[k] > max) max = high[k];
                    }
                    At(i + c) = (min, max);
                }
            }
            return;
        }
        for (int i = 0; i < count; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            int start = i / channels * Block * channels + i % channels;
            float min = 0, max = 0;
            for (int j = start; j < start + Block * channels; j += channels)
            {
                float v = clip.Data[j];
                if (v < min) min = v;
                if (v > max) max = v;
            }
            At(i) = (min, max);
        }
    }

    public static Clip Prepare(Clip clip, CancellationToken token)
    {
        if (clip.Data.Length >= 500000) cache.GetValue(clip, c => new WavePeaks(c, token));
        return clip;
    }

    public static WavePeaks? For(Clip clip) => cache.TryGetValue(clip, out var peaks) ? peaks : null;

    public static (float Min, float Max) Range(Clip clip, WavePeaks? peaks, int channel, int lo, int hi)
    {
        float min = 0, max = 0;
        while (lo < hi)
        {
            float low, high;
            if (peaks != null && lo % Block == 0 && lo + Block <= hi)
            {
                (low, high) = peaks.At(lo / Block * clip.Channels + channel);
                lo += Block;
            }
            else low = high = clip.Data[lo++ * clip.Channels + channel];
            if (low < min) min = low;
            if (high > max) max = high;
        }
        return (min, max);
    }
}

public sealed class SoundFile : IDisposable
{
    internal static void SilenceInvalid(Span<float> samples)
    {
        for (int i = 0; i < samples.Length; i++)
            if (!float.IsFinite(samples[i])) samples[i] = 0;
    }
    const string Dll = "libsndfile_x64.dll";
    [StructLayout(LayoutKind.Sequential)]
    public struct Info
    {
        public long Frames;
        public int Rate, Channels, Format, Sections, Seekable;
        public int Bits => (Format & 65535) switch { 1 or 5 => 8, 2 => 16, 3 => 24, 4 or 6 => 32, 7 => 64, _ => 0 };
    }
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr sf_wchar_open(string path, int mode, ref Info info);
    [DllImport(Dll)] static extern long sf_readf_float(IntPtr file, [Out] float[] samples, long frames);
    [DllImport(Dll)] static extern int sf_close(IntPtr file);
    IntPtr handle;
    public readonly Info Header;
    public SoundFile(string path)
    {
        handle = sf_wchar_open(path, 0x10, ref Header);
        if (handle == IntPtr.Zero || Header.Frames <= 0 || Header.Rate <= 0 || Header.Channels < 1)
        {
            Dispose();
            throw new InvalidDataException("无法读取音频文件 " + Path.GetFileName(path));
        }
    }
    public void Dispose()
    {
        var file = Interlocked.Exchange(ref handle, IntPtr.Zero);
        if (file != IntPtr.Zero) sf_close(file);
    }
    public static Clip Read(string path, IProgress<int>? progress = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = new SoundFile(path);
        var h = file.Header;
        if (h.Channels > 2) throw new NotSupportedException("当前编辑器支持单声道和立体声。");
        if (h.Frames > 48_000_000 / h.Channels) throw new NotSupportedException("音频过长，当前编辑器最多载入 4800 万个采样点（合计所有声道）。");
        var data = new float[h.Frames * h.Channels];
        long count = 0;
        var chunk = new float[Math.Min(data.Length, 131072 * h.Channels)];
        while (count < h.Frames)
        {
            token.ThrowIfCancellationRequested();
            int frames = (int)Math.Min(chunk.Length / h.Channels, h.Frames - count);
            int read = (int)sf_readf_float(file.handle, chunk, frames);
            if (read <= 0) break;
            if ((h.Format & 65535) is 6 or 7) SilenceInvalid(chunk.AsSpan(0, read * h.Channels));
            Array.Copy(chunk, 0, data, count * h.Channels, read * h.Channels);
            count += read;
            progress?.Report((int)(100 * count / h.Frames));
        }
        token.ThrowIfCancellationRequested();
        if (count <= 0) throw new InvalidDataException("解码失败");
        if (count < h.Frames) Array.Resize(ref data, (int)count * h.Channels);
        return new(Path.GetFileNameWithoutExtension(path), data, h.Rate, h.Channels);
    }
    // Returns bins * Channels peaks, channel-major: [ch0 bins..., ch1 bins..., ...].
    // Peaks stay unnormalized so channels keep their relative level in the strip.
    public static float[] Peaks(string path, int bins, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var f = new SoundFile(path);
        var h = f.Header;
        int ch = h.Channels;
        if (ch > PeakCache.MaxChannels || h.Frames > 48_000_000 / ch) return [];
        var buffer = new float[4096 * ch];
        var peaks = new float[bins * ch];
        long pos = 0, n;
        while (pos < h.Frames && (n = sf_readf_float(f.handle, buffer, Math.Min(4096, h.Frames - pos))) > 0)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < n; i++)
            {
                int bin = (int)((pos + i) * bins / h.Frames);
                int o = i * ch;
                for (int c = 0; c < ch; c++)
                {
                    float v = Math.Abs(buffer[o + c]);
                    int idx = c * bins + bin;
                    if (float.IsFinite(v) && v > peaks[idx]) peaks[idx] = v;
                }
            }
            pos += n;
        }
        token.ThrowIfCancellationRequested();
        return peaks;
    }

    static void WriteHeader(BinaryWriter w, Clip clip)
    {
        int size = clip.Data.Length * 3;
        w.Write("RIFF"u8); w.Write(36 + size + (size & 1)); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)clip.Channels); w.Write(clip.Rate);
        w.Write(clip.Rate * clip.Channels * 3); w.Write((short)(clip.Channels * 3)); w.Write((short)24);
        w.Write("data"u8); w.Write(size);
    }

    // Check every PCM block as well as the header before reusing a name.
    // Equal length alone cannot identify a drag export.
    internal static bool SameWave(string path, Clip clip, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        if (stream.Length != ExportManager.ExpectedBytes(clip)) return false;
        using var header = new MemoryStream(44);
        using var writer = new BinaryWriter(header);
        WriteHeader(writer, clip);
        Span<byte> actual = stackalloc byte[44];
        stream.ReadExactly(actual);
        return actual.SequenceEqual(header.GetBuffer()) && ProcessPcm(stream, clip, true, token);
    }

    public static void Write(string path, Clip clip, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var w = new BinaryWriter(stream);
        WriteHeader(w, clip);
        ProcessPcm(stream, clip, false, token);
    }

    static bool ProcessPcm(Stream stream, Clip clip, bool compare, CancellationToken token)
    {
        const int block = 16384;
        // Four spare bytes allow overlapping 16-byte stores for 12-byte groups.
        var bytes = new byte[3 * Math.Min(block, clip.Data.Length) + 4];
        byte[]? existing = compare ? new byte[bytes.Length - 4] : null;
        for (int start = 0; start < clip.Data.Length; start += block)
        {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(block, clip.Data.Length - start);
            int at = 0, i = 0;
            if (Sse41.IsSupported && Ssse3.IsSupported)
            {
                var pack = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 255, 255, 255, 255);
                for (; i <= n - 4; i += 4)
                {
                    var x = Vector128.LoadUnsafe(ref clip.Data[start + i]);
                    var finite = Vector128.LessThanOrEqual(Vector128.Abs(x), Vector128.Create(float.MaxValue));
                    var scaled = (x & finite) * Vector128.Create(8388608f);
                    var rounded = Sse41.RoundToNearestInteger(scaled);
                    var limited = Sse.Min(Sse.Max(rounded, Vector128.Create(-8388608f)), Vector128.Create(8388607f));
                    var ints = Sse2.ConvertToVector128Int32WithTruncation(limited);
                    Ssse3.Shuffle(ints.AsByte(), pack).StoreUnsafe(ref bytes[at]);
                    at += 12;
                }
            }
            for (; i < n; i++)
            {
                float x = clip.Data[start + i];
                int v = float.IsFinite(x) ? (int)Math.Clamp(MathF.Round(x * 8388608), -8388608, 8388607) : 0;
                bytes[at++] = (byte)v;
                bytes[at++] = (byte)(v >> 8);
                bytes[at++] = (byte)(v >> 16);
            }
            if (existing == null) stream.Write(bytes, 0, at);
            else
            {
                stream.ReadExactly(existing, 0, at);
                if (!existing.AsSpan(0, at).SequenceEqual(bytes.AsSpan(0, at))) return false;
            }
        }
        if ((clip.Data.Length & 1) != 0)
        {
            if (compare) return stream.ReadByte() == 0;
            stream.WriteByte(0);
        }
        return true;
    }
}

public record Settings(double PitchCents = 0, double Time = 1, double Gain = 0, bool Reverse = false,
    bool Normalize = false, Equalizer? Eq = null,
    double Vowel = 0, double Comp = 0, double Drive = 0, int OutputRate = 0);

public static class Engine
{
    public static Clip Render(Clip input, Settings s, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (input.Channels is not (1 or 2) || input.Rate <= 0 || input.Frames == 0 || input.Data.Length % input.Channels != 0)
            throw new ArgumentException("音频数据无效", nameof(input));
        if (!double.IsFinite(s.Time) || s.Time <= 0 || !double.IsFinite(s.PitchCents) || !double.IsFinite(s.Gain) ||
            !double.IsFinite(s.Vowel) || !double.IsFinite(s.Comp) || !double.IsFinite(s.Drive) ||
            s.OutputRate is < 0 or > 768000 || Math.Abs(s.PitchCents) > 1200 || s.Time is < .25 or > 4 ||
            s.Vowel is < 0 or > 5 || s.Drive is < 0 or > 1 || s.Comp is < 0 or > 1 || s.Gain is < -36 or > 18)
            throw new ArgumentOutOfRangeException(nameof(s), "加工参数超出范围");
        if (s == new Settings()) return input;
        int ch = input.Channels, rate = input.Rate;
        if (input.Data.Length * s.Time * Math.Max(1, (double)s.OutputRate / rate) > 96_000_000)
            throw new InvalidOperationException("输出过长，请先缩短选区。");
        float[] data = s.PitchCents != 0 || s.Time != 1 ? Stretch(input, s, cancel) : (float[])input.Data.Clone();
        if (s.Reverse)
            for (int i = 0, j = data.Length - ch; i < j; i += ch, j -= ch)
            {
                if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
                for (int c = 0; c < ch; c++) (data[i + c], data[j + c]) = (data[j + c], data[i + c]);
            }

        s.Eq?.Process(data, ch, rate, cancel);
        if (s.Vowel > 0 || s.Comp > 0 || s.Drive != 0)
            ApplyEffects(data, ch, rate, s, cancel);
        if (s.OutputRate > 0 && rate != s.OutputRate)
        {
            data = Resample(data, ch, rate, s.OutputRate, cancel);
            rate = s.OutputRate;
        }
        float gain = (float)Math.Pow(10, s.Gain / 20);
        if (s.Normalize)
        {
            float peak = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
                if (float.IsFinite(data[i])) peak = Math.Max(peak, Math.Abs(data[i]));
            }
            if (peak > 1e-6f) gain *= .98855f / peak;
        }
        for (int i = 0; i < data.Length; i++)
        {
            if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
            float v = data[i] * gain;
            data[i] = float.IsFinite(v) ? Math.Clamp(v, -1, 1) : 0;
        }
        return input with { Data = data, Rate = rate };
    }

    static void ApplyEffects(float[] data, int ch, int rate, Settings s, CancellationToken cancel)
    {
        var filters = new List<BiQuadFilter[]>();
        void Add(Func<BiQuadFilter> make) => filters.Add(Enumerable.Range(0, ch).Select(_ => make()).ToArray());
        // Interpolate three resonant bands through five vowel shapes.
        if (s.Vowel > 0)
        {
            int[,] vowels = { { 800, 1150, 2900 }, { 400, 1700, 2600 }, { 300, 2200, 3000 }, { 450, 800, 2830 }, { 325, 700, 2530 } };
            double p = Math.Max(0, s.Vowel - 1);
            int left = Math.Min(3, (int)p);
            for (int b = 0; b < 3; b++)
            {
                double f = vowels[left, b] + (p - left) * (vowels[left + 1, b] - vowels[left, b]);
                if (f < rate * .47) Add(() => BiQuadFilter.PeakingEQ(rate, (float)f, 4, (float)((10 - 2 * b) * Math.Min(1, s.Vowel))));
            }
        }
        float attack = MathF.Exp(-1f / (.004f * rate)), release = MathF.Exp(-1f / (.09f * rate));
        float threshold = MathF.Pow(10, (float)(-30 * s.Comp / 20)), env = 0;
        float drive = (float)(1 + 15 * s.Drive), mix = (float)s.Drive;
        for (int i = 0; i < data.Length; i += ch)
        {
            if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
            float peak = 0;
            for (int c = 0; c < ch; c++)
            {
                float x = data[i + c];
                foreach (var filter in filters) x = filter[c].Transform(x);
                peak = Math.Max(peak, Math.Abs(x));
                data[i + c] = x;
            }
            float k = peak > env ? attack : release;
            env = k * env + (1 - k) * peak;
            float compress = s.Comp > 0 && env > threshold ? MathF.Pow(threshold / env, .75f) : 1;
            for (int c = 0; c < ch; c++)
            {
                float x = data[i + c] * compress;
                data[i + c] = mix == 0 ? x : (1 - mix) * x + mix * MathF.Tanh(drive * x);
            }
        }
    }

    static float[] Stretch(Clip input, Settings s, CancellationToken token)
    {
        int ch = input.Channels;
        var st = new SoundTouchProcessor { SampleRate = input.Rate, Channels = ch, PitchSemiTones = (float)(s.PitchCents / 100.0), Tempo = (float)(1 / s.Time) };
        var result = new float[Math.Max(1, (int)Math.Round(input.Frames * s.Time)) * ch];
        int written = 0;
        void Drain()
        {
            while (written < result.Length)
            {
                int got = st.ReceiveSamples(result.AsSpan(written), (result.Length - written) / ch);
                if (got == 0) break;
                written += got * ch;
            }
        }
        for (int i = 0; i < input.Frames; i += 4096)
        {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(4096, input.Frames - i);
            st.PutSamples(input.Data.AsSpan(i * ch, n * ch), n);
            Drain();
        }
        st.Flush(); Drain();
        if (written == 0) throw new InvalidOperationException("选区太短，无法拉伸");
        return result;
    }

    static float[] Resample(float[] data, int ch, int from, int to, CancellationToken token)
    {
        var src = new WdlResampler();
        src.SetMode(true, 0, true, 64, 128);
        src.SetRates(from, to);
        var result = new float[Math.Max(1, (int)Math.Round(data.Length / (double)ch * to / from)) * ch];
        int offset = 0;
        for (int i = 0; i < result.Length;)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(4096, (result.Length - i) / ch);
            int need = src.ResamplePrepare(count, ch, out var buffer, out int index);
            int n = Math.Min(need, (data.Length - offset) / ch);
            Array.Copy(data, offset, buffer, index, n * ch);
            Array.Clear(buffer, index + n * ch, (need - n) * ch);
            offset += n * ch;
            int got = src.ResampleOut(result, i, need, count, ch);
            if (got == 0) throw new InvalidOperationException("重采样失败");
            i += got * ch;
        }
        return result;
    }
}
