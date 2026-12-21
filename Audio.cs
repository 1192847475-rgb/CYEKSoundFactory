global using System.IO;
using System.Runtime.InteropServices;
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
        return this with { Data = Data[(start * Channels)..(end * Channels)] };
    }
}

public sealed class SoundFile : IDisposable
{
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
        while (pos < h.Frames && (n = sf_readf_float(f.handle, buffer, 4096)) > 0)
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
                    if (v > peaks[idx]) peaks[idx] = v;
                }
            }
            pos += n;
        }
        token.ThrowIfCancellationRequested();
        return peaks;
    }

    public static void Write(string path, Clip clip)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var w = new BinaryWriter(stream);
        int size = clip.Data.Length * 3;
        w.Write("RIFF"u8); w.Write(36 + size + (size & 1)); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)clip.Channels); w.Write(clip.Rate);
        w.Write(clip.Rate * clip.Channels * 3); w.Write((short)(clip.Channels * 3)); w.Write((short)24);
        w.Write("data"u8); w.Write(size);
        foreach (float x in clip.Data)
        {
            int v = (int)Math.Clamp(MathF.Round(x * 8388608), -8388608, 8388607);
            w.Write((byte)v); w.Write((byte)(v >> 8)); w.Write((byte)(v >> 16));
        }
        if ((size & 1) != 0) w.Write((byte)0);
    }
}

public record Settings(double PitchCents = 0, double Time = 1, double Gain = 0, bool Reverse = false,
    bool Normalize = false, Equalizer? Eq = null,
    double Vowel = 0, double Comp = 0, double Drive = 0, int OutputRate = 0);

public static class Engine
{
    public static Clip Render(Clip input, Settings s, CancellationToken cancel = default)
    {
        if (s == new Settings()) return input;
        int ch = input.Channels, rate = input.Rate;
        if (input.Data.Length * s.Time * Math.Max(1, (double)s.OutputRate / rate) > 96_000_000)
            throw new InvalidOperationException("输出过长，请先缩短选区。");
        float[] data = s.PitchCents != 0 || s.Time != 1 ? Stretch(input, s, cancel) : (float[])input.Data.Clone();
        if (s.Reverse)
            for (int i = 0, j = data.Length - ch; i < j; i += ch, j -= ch)
                for (int c = 0; c < ch; c++) (data[i + c], data[j + c]) = (data[j + c], data[i + c]);

        var filters = new List<BiQuadFilter[]>();
        void Add(Func<BiQuadFilter> make) => filters.Add(Enumerable.Range(0, ch).Select(_ => make()).ToArray());
        var bands = Enumerable.Range(0, ch).Select(_ => s.Eq?.Design(rate) ?? Array.Empty<Section>()).ToArray();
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
                double sample = data[i + c];
                foreach (var section in bands[c]) sample = section.Process(sample);
                float x = (float)sample;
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
        if (s.OutputRate > 0 && rate != s.OutputRate)
        {
            data = Resample(data, ch, rate, s.OutputRate, cancel);
            rate = s.OutputRate;
        }
        float gain = (float)Math.Pow(10, s.Gain / 20);
        if (s.Normalize)
        {
            float peak = 0;
            foreach (var x in data) peak = Math.Max(peak, Math.Abs(x));
            if (peak > 1e-6f) gain *= .98855f / peak;
        }
        for (int i = 0; i < data.Length; i++) data[i] = Math.Clamp(data[i] * gain, -1, 1);
        return input with { Data = data, Rate = rate };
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
