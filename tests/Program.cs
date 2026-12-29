using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CYEKSoundFactory;

partial class Checks
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder path, uint size);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? className, string? windowName);
    static string ShellPath(DataObject data)
    {
        var fmt = new FORMATETC { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        ((System.Runtime.InteropServices.ComTypes.IDataObject)data).GetData(ref fmt, out var storage);
        try
        {
            var name = new StringBuilder(1024);
            if (DragQueryFile(storage.unionmember, 0, name, 1024) == 0) throw new Exception("Invalid Windows file drop");
            return name.ToString();
        }
        finally { ReleaseStgMedium(ref storage); }
    }
    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception(text);
        Console.WriteLine("PASS " + text);
    }
    static double Hz(Clip c)
    {
        int n = 0;
        for (int i = c.Frames / 8; i < c.Frames * 7 / 8; i++)
            if (c.Data[i * c.Channels] < 0 && c.Data[(i + 1) * c.Channels] >= 0) n++;
        return n / (c.Seconds * .75);
    }
    static void CheckWaveBoundaries(string home, Clip input)
    {
        var sameWave = typeof(SoundFile).GetMethod("SameWave", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var random = new Random(811);
        var samples = Enumerable.Range(0, 32771).Select(_ => random.NextSingle() * 3 - 1.5f).ToArray();
        float[] edges = [0, 1, -1, float.MaxValue, float.NaN, float.NegativeInfinity, float.PositiveInfinity, -.5f / 8388608, 1.5f / 8388608];
        edges.CopyTo(samples, 0);
        var clip = new Clip("odd", samples, 48000, 1);
        Check(ReferenceEquals(clip.Slice(.0000001, .9999999), clip), "frame-rounded full slice shares the original clip");
        string path = Path.Combine(home, "odd.wav");
        ExportManager.WriteClip(path, clip);
        var data = File.ReadAllBytes(path);
        bool Same() => (bool)sameWave.Invoke(null, [path, clip, CancellationToken.None])!;
        Check(data.Length == ExportManager.ExpectedBytes(clip) && Same() && data[^1] == 0,
            "odd mono PCM includes exactly one zero pad");
        bool exact = true;
        for (int i = 0; i < samples.Length; i++)
        {
            int expected = !float.IsFinite(samples[i]) ? 0 : (int)Math.Clamp(MathF.Round(samples[i] * 8388608), -8388608, 8388607);
            for (int j = 0; j < 3; j++) exact &= data[44 + i * 3 + j] == (byte)(expected >> (j * 8));
        }
        Check(exact, "24-bit packing matches scalar rounding including nonfinite values, clipping, ties and tails");
        data[^1] = 1;
        File.WriteAllBytes(path, data);
        Check(!Same(), "wrong RIFF pad prevents name reuse");
        File.WriteAllBytes(path, data[..^1]);
        Check(!Same(), "truncated odd WAV cannot be reused");

        float[] values = [-1, 1, -1.2f, 2, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MinValue,
            -2.5f / 8388608, -1.5f / 8388608, -.5f / 8388608, .5f / 8388608, 1.5f / 8388608, 2.5f / 8388608];
        foreach (int n in new[] { 1, 2, 3, 4, 16383, 16384, 16385, 16386, 16387 })
        {
            var pcm = new Clip("boundary", Enumerable.Range(0, n).Select(i => values[i % values.Length]).ToArray(), 48000, n % 2 == 0 ? 2 : 1);
            var file = Path.Combine(home, $"pcm{n}.wav");
            SoundFile.Write(file, pcm);
            var bytes = File.ReadAllBytes(file);
            var reference = new byte[3 * n + (n & 1)];
            for (int i = 0; i < n; i++)
            {
                double x = pcm.Data[i];
                int v = double.IsFinite(x) ? (int)Math.Clamp(Math.Round(x * 8388608), -8388608, 8388607) : 0;
                for (int j = 0; j < 3; j++) reference[i * 3 + j] = (byte)(v >> (8 * j));
            }
            Check(bytes.AsSpan(44).SequenceEqual(reference) && (bool)sameWave.Invoke(null, [file, pcm, default(CancellationToken)])!,
                $"scalar PCM reference and reuse for {n} samples");
        }
        var untouched = input.Data.ToArray();
        var full = input.Slice(0, 1);
        var processed = Engine.Render(full, new(Reverse: true, Normalize: true, Gain: -6));
        Check(ReferenceEquals(full, input) && !ReferenceEquals(processed.Data, full.Data) && input.Data.SequenceEqual(untouched),
            "full-slice processing leaves shared source samples intact");

        var type = typeof(Clip).Assembly.GetType("CYEKSoundFactory.WavePeaks")!;
        foreach (int channels in new[] { 1, 2 })
        {
            var signal = new Clip("blocks", new float[500099 * channels], 48000, channels);
            for (int i = 0; i < signal.Data.Length; i++) signal.Data[i] = random.NextSingle() * 2 - 1;
            type.GetMethod("Prepare")!.Invoke(null, [signal, CancellationToken.None]);
            var table = type.GetMethod("For")!.Invoke(null, [signal]);
            bool same = table != null;
            foreach (var (lo, hi) in new[] { (0, 128), (1, 257), (128, 512), (499970, signal.Frames), (500096, signal.Frames) })
                for (int c = 0; c < channels; c++)
                {
                    var range = ((float, float))type.GetMethod("Range")!.Invoke(null, [signal, table, c, lo, hi])!;
                    var raw = Enumerable.Range(lo, hi - lo).Select(i => signal.Data[i * channels + c]).Append(0);
                    same &= range == (raw.Min(), raw.Max());
                }
            Check(same, $"exact complete and partial peak blocks with {channels} channel(s)");
        }
        foreach (int channels in new[] { 1, 2, 3 })
        {
            int boundary = 8192 / channels * 128;
            var signal = new Clip("pages", new float[(boundary * 2 + 257) * channels], 48000, channels);
            for (int i = 0; i < signal.Data.Length; i++) signal.Data[i] = random.NextSingle() * 2 - 1;
            type.GetMethod("Prepare")!.Invoke(null, [signal, CancellationToken.None]);
            var table = type.GetMethod("For")!.Invoke(null, [signal]);
            var pages = (Array[])type.GetField("blocks", Private)!.GetValue(table)!;
            bool pageExact = pages.Length >= 3 && pages.All(page => page.Length * 8 <= 65536);
            foreach (int start in new[] { boundary, boundary * 2 })
                for (int c = 0; c < channels; c++)
                {
                    var range = ((float, float))type.GetMethod("Range")!.Invoke(null, [signal, table, c, start - 129, start + 256])!;
                    var raw = Enumerable.Range(start - 129, 385).Select(i => signal.Data[i * channels + c]).Append(0);
                    pageExact &= range == (raw.Min(), raw.Max());
                }
            Check(pageExact, $"bounded peak pages preserve extrema across two boundaries with {channels} channel(s)");
        }
        var pair = new Clip("asymmetric", new float[250113 * 2], 48000, 2);
        for (int i = 0; i < pair.Frames; i++)
        {
            pair.Data[i * 2] = random.NextSingle() * 2 - 1;
            pair.Data[i * 2 + 1] = random.NextSingle() * .002f - .001f;
        }
        pair.Data[^1] = -.003f;
        pair.Data[64] = float.NaN;
        pair.Data[255] = float.NaN;
        type.GetMethod("Prepare")!.Invoke(null, [pair, default(CancellationToken)]);
        var peaks = type.GetMethod("For")!.Invoke(null, [pair]);
        foreach (int channel in new[] { 0, 1 })
        {
            bool same = peaks != null;
            foreach (var (lo, hi) in new[] { (0, 128), (127, 130), (0, pair.Frames), (249984, pair.Frames), (250112, pair.Frames) })
            {
                var got = ((float, float))type.GetMethod("Range")!.Invoke(null, [pair, peaks, channel, lo, hi])!;
                float min = 0, max = 0;
                for (int i = lo; i < hi; i++)
                {
                    float v = pair.Data[i * 2 + channel];
                    if (v > max) max = v;
                    if (v < min) min = v;
                }
                same &= got == (min, max);
            }
            Check(same, $"asymmetric stereo peak ranges including partial and single-frame tail, channel {channel}");
        }
        foreach (var settings in new[] { new Settings(-1200, .25, -36), new Settings(1200, 4, 18, Vowel: 5, Comp: 1, Drive: 1, OutputRate: 22050),
            new Settings(Time: 1d / 3, Vowel: .05, Comp: .01, Drive: .01, OutputRate: 192000) })
        {
            var result = Engine.Render(input, settings);
            Check(result.Data.Length > 0 && result.Data.All(float.IsFinite), $"legal dial extremes render {settings.PitchCents}/{settings.Time}");
        }
    }

    static async Task CheckJobLifetime()
    {
        using var old = new CancellationTokenSource();
        var token = old.Token;
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Task.Run(async () =>
        {
            await resume.Task;
            using var gate = new SemaphoreSlim(0);
            bool registered = false;
            using var callback = token.Register(() => registered = true);
            return registered && gate.WaitAsync(token).IsCanceled && Task.Delay(10, token).IsCanceled;
        });
        object[] args = [old];
        typeof(MainWindow).GetMethod("RenewJob", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, args);
        using var next = (CancellationTokenSource)args[0];
        Check(old.Token.IsCancellationRequested && !next.IsCancellationRequested, "renewed job cancels without disposing a source still in use");
        old.Dispose();
        resume.SetResult();
        Check(await late, "captured token supports late registration, semaphore and delay after cancellation and disposal");
        var process = System.Diagnostics.Process.GetCurrentProcess();
        int handles = process.HandleCount;
        var weak = ChurnJobs();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        process.Refresh();
        Check(weak.All(r => !r.IsAlive) && process.HandleCount < handles + 32,
            $"20000 renewals release old sources and keep handles bounded ({handles} -> {process.HandleCount})");
    }

    static void CheckCacheLimits(string file, float[] samples)
    {
        var field = typeof(PeakCache).GetField("entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        void Reload() => field.SetValue(null, null);
        bool Has(string key) => PeakCache.Get(key, 1, 2, 1) is { Length: PeakCache.Bins };
        PeakCache.Put("preserved", 1, 2, 1, samples);
        var valid = File.ReadAllBytes(file);
        File.WriteAllBytes(file, [.. valid, 1, 0, 0, 0, 255, .. valid.AsSpan(8).ToArray()]);
        Reload();
        Check(Has("preserved") && File.ReadAllBytes(file).SequenceEqual(valid), "invalid cache UTF-8 truncates only the damaged suffix");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Reload();
            Check(Has("preserved"), "read-only cache still serves valid entries");
            PeakCache.Put("volatile", 1, 2, 1, samples);
            Check(Has("volatile") && File.ReadAllBytes(file).SequenceEqual(valid), "cache write denial leaves memory service available");
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        Parallel.For(0, 80, i =>
        {
            PeakCache.Put($"parallel-{i}", 1, 2, 1, samples);
            if (!Has($"parallel-{i}")) throw new Exception("lost peak record");
        });
        Reload();
        Check(Enumerable.Range(0, 80).All(i => Has($"parallel-{i}")), "concurrent cache puts and gets survive reload");
        using (var large = File.OpenWrite(file)) large.SetLength(128L << 20);
        PeakCache.Put("rotated", 1, 2, 1, samples);
        Reload();
        Check(Has("rotated") && !Has("preserved") && new FileInfo(file).Length < 1024, "append rotates before exceeding 128 MiB");
        var map = (Dictionary<string, (long, long, int, byte[])>)field.GetValue(null)!;
        while (map.Count < 500000) map[map.Count.ToString()] = (1, 2, 1, []);
        PeakCache.Put("last", 1, 2, 1, samples);
        Check(map.Count == 1 && Has("last"), "half-million cache entries roll over in memory");
        Reload();
        Check(Has("last") && !Has("rotated"), "entry rollover cannot resurrect old records on restart");
        CheckInterruptedWrites(file, samples);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);

    [STAThread]
    static int Main(string[] args)
    {
        // CYEK_TEST_HOME lets a seeded library be reused by the full UI walkthrough.
        string home = !args.Contains("--perf") && Environment.GetEnvironmentVariable("CYEK_TEST_HOME") is { Length: > 0 } seed
            ? Directory.CreateDirectory(seed).FullName
            : Directory.CreateTempSubdirectory("CYEK-Test-").FullName;
        AppContext.SetData("TestHome", home);
        if (!args.Contains("--package")) Directory.SetCurrentDirectory(home);
        try
        {
            if (args.Contains("--bridge"))
            {
                var buffer = new Clip("测试", Enumerable.Range(0, 24000).Select(i =>
                    i < 123 ? 0f : (float)(.2 * Math.Exp(-(i-123)/950.0) * Math.Cos(.13*(i-123)))).ToArray(), 48000, 1);
                var clip = buffer.Slice(123d/24000,12123d/24000);
                var bridgePath = Path.Combine(home, "测试.wav");
                SoundFile.Write(bridgePath, clip);
                var data = CyekWaveDrop.Create(bridgePath, clip, 123, true);
                Check(ShellPath(data) == bridgePath, "CF_HDROP with Unicode filename");
                var stream = (MemoryStream)data.GetData(CyekWaveDrop.Format, false);
                var bytes = stream.ToArray();
                using var json = System.Text.Json.JsonDocument.Parse(bytes);
                var item = json.RootElement;
                Check(item.GetProperty("app_version").GetString() == Updates.Tag && item.GetProperty("file_name").GetString() == Path.GetFileName(bridgePath)
                    && item.GetProperty("frames").GetInt32() == 12000
                    && item.GetProperty("sample_rate").GetInt32() == 48000
                    && item.GetProperty("channels").GetInt32() == 1
                    && item.GetProperty("protocol_version").GetString() == "1.1"
                    && item.GetProperty("selection_start_frame").GetInt32() == 123
                    && item.GetProperty("selection_end_frame").GetInt32() == 12123
                    && item.GetProperty("render_stage").GetString() == "rack"
                    && !System.Text.Encoding.UTF8.GetString(bytes).Contains(home)
                    && item.GetProperty("protocol").GetString() == "CYEK-WAVE", "CYEK-WAVE 1.1");
                var ole = (System.Runtime.InteropServices.ComTypes.IDataObject)data;
                var fmt = new System.Runtime.InteropServices.ComTypes.FORMATETC {
                    cfFormat = unchecked((short)DataFormats.GetDataFormat(CyekWaveDrop.Format).Id),
                    dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1,
                    tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL };
                ole.GetData(ref fmt, out var storage);
                try {
                    var wire = new byte[bytes.Length];
                    var ptr = GlobalLock(storage.unionmember);
                    try { System.Runtime.InteropServices.Marshal.Copy(ptr, wire, 0, wire.Length); }
                    finally { GlobalUnlock(storage.unionmember); }
                    Check(wire.SequenceEqual(bytes), "Windows OLE UTF-8 descriptor");
                } finally { ReleaseStgMedium(ref storage); }
                File.WriteAllBytes(Path.Combine(home, "wave.json"), bytes);
                return 0;
            }
            if (args.Contains("--perf")) return Perf.Run(home);
            if (args.Contains("--eq"))
            {
                CheckEqualizer();
                RunWindow(home);
                return 0;
            }
            if (args.SequenceEqual(["--icons"]) || args.Contains("--themes")) { RunWindow(home); return 0; }
            if (args.Length == 3 && args[0] == "--package")
            {
                var release = Updates.Select(File.ReadAllText(args[1]))!;
                Check(release.Tag == Updates.Tag && release.File == Path.GetFileName(args[2]) &&
                    release.Bytes == new FileInfo(args[2]).Length, "release manifest");
                Updates.Validate(args[2],release.Digest);
                Check(true,"checksum and update file list");
                return 0;
            }
            var input = new Clip("Tone", Enumerable.Range(0, 48000).Select(i => (float)(.6 * Math.Sin(i * 2 * Math.PI * 440 / 48000))).ToArray(), 48000, 1);
            var stereo = new Clip("Stereo", [.1f, .2f, .3f, .4f, .5f, .6f], 96000, 2);
            var rev = Engine.Render(stereo, new(Reverse: true));
            Check(rev.Data.SequenceEqual(new[] { .5f, .6f, .3f, .4f, .1f, .2f }), "stereo reverse");
            Check(stereo.Slice(0, 2d / 3).Data.Length == 4 && stereo.Data[0] == .1f, "non destructive crop");
            foreach (var (pitch, time, hz) in new[] { (1200, 1d, 880), (-1200, 1d, 220), (0, 1d, 440), (100, 1d, 466), (0, 1.5, 440), (500, .75, 587) })
            {
                var x = Engine.Render(input, new(PitchCents: pitch, Time: time));
                Check(Math.Abs(x.Seconds - time) < .001 && Math.Abs(Hz(x) - hz) < 8, $"pitch {pitch} cents, {Hz(x):0.0} Hz, {x.Seconds}s");
            }
            foreach (int rate in new[] { 22050, 44100, 96000, 192000 })
            {
                var x = Engine.Render(input, new(OutputRate: rate));
                Check(x.Frames == rate && Math.Abs(Hz(x) - 440) < 3, $"resample {rate} Hz -> {Hz(x)}");
            }
            foreach (var s in new Settings[] { new(Gain: -6), new(Eq: Equalizer.Flat with { High = new(true, 120, 12) }), new(Vowel: 2), new(Drive: .6), new(Comp: .8), new(Normalize: true) })
            {
                var x = Engine.Render(input, s);
                Check(!x.Data.SequenceEqual(input.Data) && x.Data.All(float.IsFinite), "DSP " + s);
            }
            var path = Path.Combine(home, "测试样本.wav");
            SoundFile.Write(path, input.Slice(.1, .90002));
            using (var sf = new SoundFile(path)) Check(sf.Header.Bits == 24 && sf.Header.Frames == 38401 && sf.Header.Rate == 48000, "24-bit WAV header");
            Check(Math.Abs(SoundFile.Read(path).Data[40] - input.Data[4840]) < .000001, "sample roundtrip");
            var floatPath = Path.Combine(home, "非有限采样.wav");
            using (var writer = new BinaryWriter(File.Create(floatPath)))
            {
                writer.Write("RIFF"u8); writer.Write(56); writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((short)3); writer.Write((short)1); writer.Write(48000); writer.Write(192000);
                writer.Write((short)4); writer.Write((short)32); writer.Write("data"u8); writer.Write(20);
                foreach (float v in new[] { .25f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, -.5f }) writer.Write(v);
            }
            var finite = SoundFile.Read(floatPath);
            Check(finite.Data.SequenceEqual(new[] { .25f, 0f, 0f, 0f, -.5f }) && SoundFile.Peaks(floatPath, 5).SequenceEqual(new[] { .25f, 0f, 0f, 0f, .5f }),
                "invalid float samples become silence without corrupting neighboring audio or peaks");
            var edgePath = Path.Combine(home, "pcm边界.wav");
            var edge = new Clip("edge", [.. new float[16383], -2f, 2f, float.NaN, .25f], 48000, 1);
            SoundFile.Write(edgePath, edge);
            Check(new FileInfo(edgePath).Length == ExportManager.ExpectedBytes(edge) &&
                SoundFile.Read(edgePath).Data[^4..].SequenceEqual(new[] { -1f, 8388607 / 8388608f, 0f, .25f }),
                "24-bit block boundary, clipping, silence and odd sample padding");
            Check(Engine.Render(stereo, new(Gain: 6)).Data.SequenceEqual(stereo.Data.Select(x => Math.Clamp(x * (float)Math.Pow(10, .3), -1, 1))),
                "gain-only processing retains the original clipping law");
            foreach (int length in new[] { 960, 2400, 4800, 9600 })
            {
                var shortClip = input with { Data = input.Data[..length] };
                var x = Engine.Render(shortClip, new(PitchCents: -400, Time: 1.2));
                Check(x.Data.Any(s => Math.Abs(s) > .01), $"stretch {length / 48}ms");
            }
            foreach (int slope in new[] { 6, 12, 24, 36, 48 })
            {
                var eq = new Equalizer(new(true, 250, slope), new(true, 4000, slope));
                foreach (int hz in new[] { 125, 1000, 8000 })
                {
                    var tone = input with { Data = Enumerable.Range(0, 48000).Select(i => (float)(.5 * Math.Sin(2 * Math.PI * i * hz / 48000))).ToArray() };
                    var processed = Engine.Render(tone, new(Eq: eq));
                    double db = 10 * Math.Log10(processed.Data.Skip(24000).Average(v => v * (double)v) / .125);
                    double graph = Equalizer.Response(eq.Design(48000), 48000, hz);
                    Check(Math.Abs(db - graph) < .02 && (hz == 1000 ? db > -1 : db < -slope + .3), $"EQ {slope} dB/oct @ {hz} Hz = {db:0.00} dB, curve {graph:0.00}");
                }
            }
            var flatEq = new Equalizer(new(true, 250, 24), new(true, 4000, 12));
            var peakedEq = flatEq with { Low = flatEq.Low with { Q = 4 } };
            double flatDb = Equalizer.Response(flatEq.Design(48000), 48000, 250);
            double peakedDb = Equalizer.Response(peakedEq.Design(48000), 48000, 250);
            Check(peakedDb > flatDb + 10, $"cut Q shapes response at cutoff ({flatDb:0.0} -> {peakedDb:0.0} dB)");
            var hits = new Clip("TwoHits", [.. input.Data[..4000], .. new float[9000], .. input.Data[..4000]], 48000, 1);
            Check(hits.Regions().Count == 2, "two one-shots");
            if (!args.Contains("--offline"))
            using (var device = new CYEKSoundFactory.Monitor())
            {
                device[false].Volume = 0;
                device.Start(input, false, true, 0, 1);
                Thread.Sleep(175);
                Check(device.Position(false) > 0, "Windows silent playback");
                device.Stop(false);
            }
            using (var bus = new CYEKSoundFactory.Monitor(offline: true))
            {
                var dry = new Clip("Preview", [.1f, .2f, .3f, .4f], 48000, 1);
                var fx = new Clip("Rack", [-.1f, -.2f, -.3f, -.4f], 48000, 1);
                float[] read = new float[10];
                bus[false].Volume = 1;
                bus[true].Volume = .5f;
                bus.Start(dry, false, true, .25, .75);
                bus.Read(read, 0, 10);
                Check(read.SequenceEqual(new[] { .2f, .2f, .3f, .3f, .2f, .2f, .3f, .3f, .2f, .2f }), "preview loops inside selection");
                var held = bus.Position(false);
                bus.Start(fx, true, true, 0, 1);
                bus.Read(read, 0, 10);
                Check(read.SequenceEqual(new[] { -.05f, -.05f, -.1f, -.1f, -.15f, -.15f, -.2f, -.2f, -.05f, -.05f }), "rack loop and independent gain, no preview leak");
                Check(!bus.IsPlaying(false) && bus.Position(false) == held, "exclusive playback freezes preview cursor");
                bus[false].Loop = false;
                bus.Stop(false);
                Check(bus.IsPlaying(true) && bus[true].Loop, "preview stop and loop do not affect rack");
                bus.Start(dry, false, false, 0, 1);
                bus.Stop(true);
                bus.Read(read, 0, 10);
                Check(!bus.IsPlaying(false) && read[6] == .4f && read[8] == 0, "rack stop does not cut preview, no loop tail");
                bus.Start(fx, true, true, .5, 1);
                bus.Read(read, 0, 10);
                Check(read[0] == -.15f && read[4] == -.15f && read[8] == -.15f, "rack loops selected frames");
            }
            foreach (bool rack in new[] { false, true })
            {
                using var bus = new CYEKSoundFactory.Monitor(offline: true);
                var clip = new Clip("Sentinels", [-1f, .25f, .5f, 1f], 48000, 1);
                bus[rack].Volume = 1;
                var read = new float[12];
                bus.Start(clip, rack, false, .25, .75, .95);
                bus.Read(read, 0, 12);
                Check(read.SequenceEqual(new[] { .25f, .25f, .5f, .5f, 0, 0, 0, 0, 0, 0, 0, 0 }), $"rack={rack} outside click and bounded one-shot");
                bus.Start(clip, rack, true, 0, 1);
                bus.SelectionChanged(rack, .25, .75);
                bus.Read(read, 0, 12);
                Check(read.SequenceEqual(new[] { .25f, .25f, .5f, .5f, .25f, .25f, .5f, .5f, .25f, .25f, .5f, .5f }), $"rack={rack} selection change and loop boundary");
                bus[rack].Loop = false;
                bus.Read(read, 0, 12);
                Check(read.All(x => x == 0), $"rack={rack} disabling loop at boundary stops");
            }
            Check(CYEKSoundFactory.Monitor.OutputLatencyMs >= 120 && CYEKSoundFactory.Monitor.OutputBuffers >= 3 &&
                CYEKSoundFactory.Monitor.OutputLatencyMs / CYEKSoundFactory.Monitor.OutputBuffers >= 30,
                "audio output buffers exceed the Windows timer quantum");
            using (var bus = new CYEKSoundFactory.Monitor(offline: true))
            {
                const int frames = 1000;
                var ramp = new Clip("Ramp", Enumerable.Range(0, frames).Select(i => i * .001f).ToArray(), 48000, 1);
                bus[false].Volume = 1;
                bus.Start(ramp, false, false, 0, 1);
                var left = new List<float>();
                foreach (int chunk in new[] { 7, 13, 24, 6, 42, 18, 300, 590, 12 })
                {
                    var buffer = new float[chunk * 2];
                    bus.Read(buffer, 0, buffer.Length);
                    for (int i = 0; i < buffer.Length; i += 2)
                    {
                        left.Add(buffer[i]);
                        if (buffer[i] != buffer[i + 1]) throw new Exception("mono channel mismatch");
                    }
                }
                Check(left.Count == frames + 12 && left.Take(frames).SequenceEqual(ramp.Data),
                    "playback stays sample-continuous across uneven callback chunks");
                Check(left.Skip(frames).All(x => x == 0), "playback stops cleanly after the selection");
            }
            using (var bus = new CYEKSoundFactory.Monitor(offline: true))
            {
                var ramp = new Clip("Cursor", Enumerable.Range(0, 100).Select(i => i * .01f).ToArray(), 48000, 1);
                var read = new float[20];
                bus[false].Volume = 1;
                bus.Start(ramp, false, false, 0, 1, .25);
                bus.Read(read, 0, read.Length);
                Check(bus.IsPlaying(false) && bus.Position(false) is > .30 and < .36, "click records the playback start and advances from it");
                bus.Pause(false);
                var frozen = bus.Position(false);
                bus.Read(read, 0, read.Length);
                Check(bus.IsPaused(false) && !bus.IsPlaying(false) && bus.Position(false) == frozen, "pause freezes playback in place");
                bus.Stop(false);
                Check(!bus.IsPaused(false) && Math.Abs(bus.Position(false)!.Value - .25) < .0001, "stop returns the cursor to the recorded start");
                bus.Start(ramp, false, false, 0, 1, bus.Position(false), keepAnchor: true);
                bus.Read(read, 0, 2);
                Check(bus.IsPlaying(false) && Math.Abs(read[0] - .25f) < .011f, "space replays from the recorded start position");
                bus.Read(read, 0, 20);
                bus.Pause(false);
                var paused = bus.Position(false);
                bus.Start(ramp, false, false, 0, 1, paused, keepAnchor: true);
                bus.Read(read, 0, 2);
                Check(bus.IsPlaying(false) && read[0] > .3f, "pause resumes from the frozen position instead of the start");
                bus.Stop(false);
                Check(Math.Abs(bus.Position(false)!.Value - .25) < .0001, "stopping after a resume still returns to the recorded start");
                bus.Start(ramp, false, false, 0, 1, .8);
                bus.SelectionChanged(false, .25, .75);
                bus.Stop(false);
                Check(Math.Abs(bus.Position(false)!.Value - .25) < .0001, "selection change clamps the recorded start into the new range");
                bus.Start(ramp with { Data = new float[200] }, false, false, 0, 1, .6, keepAnchor: true);
                bus.Stop(false);
                Check(bus.Position(false) == .25 && bus.Anchor(false) == .25, "render length changes preserve the normalized playback anchor");
                bus.Clear(false);
                Check(bus.Position(false) == null && !bus.IsPlaying(false) && !bus.IsPaused(false), "clearing a deck drops the recorded position");
                bus.Start(ramp, false, false, 0, 1, .25);
                bus.Read(read, 0, 20);
                var interrupted = bus.Position(false);
                bus.Start(ramp, true, false, 0, 1, .6);
                Check(!bus.IsPlaying(false) && bus.IsPaused(false) && bus.Position(false) == interrupted,
                    "starting the other deck freezes this one as paused");
                bus.Read(read, 0, 20);
                bus.Stop(true);
                Check(Math.Abs(bus.Position(true)!.Value - .6) < .0001, "rack stop also returns to its recorded start");
                Check(bus.IsPaused(false) && Math.Abs(bus.Position(false)!.Value - interrupted!.Value) < 1e-9,
                    "stopping the rack keeps the frozen preview position");
            }
            using (var guarded = new CYEKSoundFactory.Monitor(offline: true))
            {
                guarded.Start(stereo, false, true, double.NaN, 1, double.PositiveInfinity);
                var odd = new float[5];
                guarded.Read(odd, 0, odd.Length);
                Check(guarded.Anchor(false) == 0 && odd.All(float.IsFinite) && odd[^1] == 0, "nonfinite seek and odd monitor buffer remain bounded");
            }
            foreach (var invalid in new Settings[] { new(Time: double.NaN), new(PitchCents: double.PositiveInfinity), new(Gain: double.NaN) })
            {
                bool refusedSettings = false;
                try { Engine.Render(input, invalid); } catch (ArgumentOutOfRangeException) { refusedSettings = true; }
                Check(refusedSettings, "invalid DSP settings rejected before processing " + invalid);
            }
            var monitorRect = new WindowLayer.WindowRect(0, 0, 2560, 1440);
            Check(WindowLayer.CoversMonitor(new(0, 0, 2560, 1440), monitorRect) &&
                !WindowLayer.CoversMonitor(new(0, 0, 2560, 1400), monitorRect) &&
                !WindowLayer.CoversMonitor(new(0, 0, 1707, 1440), monitorRect), "full-monitor coverage distinguishes fullscreen apps");
            Check(WindowLayer.IsExternalFullscreen("Chrome_WidgetWin_1", false, new(0, 0, 2560, 1440), monitorRect) &&
                !WindowLayer.IsExternalFullscreen("Chrome_WidgetWin_1", true, new(0, 0, 2560, 1440), monitorRect) &&
                !WindowLayer.IsExternalFullscreen("Progman", false, new(0, 0, 2560, 1440), monitorRect) &&
                !WindowLayer.IsExternalFullscreen("Chrome_WidgetWin_1", false, new(0, 40, 2560, 1440), monitorRect),
                "only other apps covering the monitor block always-on-top");
            Check(MainWindow.PresetPercent(2560) == 100 && MainWindow.PresetPercent(1280) == 100 &&
                MainWindow.PresetPercent(853) == 90 && MainWindow.PresetPercent(640) == 70,
                "window presets choose a fitting interface scale");
            Check(new Library().AlwaysOnTop, "always-on-top is enabled by default");
            var trayWindow = FindWindow("Shell_TrayWnd", null);
            Check(trayWindow != IntPtr.Zero && WindowLayer.IsForeignWindow(trayWindow, IntPtr.Zero, Environment.ProcessId) &&
                !WindowLayer.IsForeignWindow(trayWindow, trayWindow, Environment.ProcessId) &&
                !WindowLayer.IsForeignWindow(IntPtr.Zero, IntPtr.Zero, Environment.ProcessId),
                "foreign-window check separates other applications from our own windows");
            Check(Library.NormalizeFolderKey(@"C:\SFX") == @"r:C:\SFX" && Library.NormalizeFolderKey("v:abc") == "v:abc" &&
                Library.NormalizeFolderKey(null) == null, "folder keys migrate plain paths and keep virtual folder keys");
            var drives = new Library
            {
                QuickAccess = [@"R:\Sounds\a.wav", @"V:\Sound.wav", @"r:R:\Sounds\", @"r:R:\Sounds"],
                FolderNames = new() { [@"R:\Sounds\"] = "别名" },
                FolderParents = new() { [@"R:\Sounds\"] = @"V:\Folder\" },
                Folders = [new() { Id = "a", Parent = @"r:R:\Sounds\" }]
            };
            drives.Normalize();
            Check(Library.NormalizeFolderKey(@"R:\Sounds\") == @"r:R:\Sounds" &&
                Library.NormalizeFolderKey(@"v:\") == @"r:v:\" && Library.NormalizeFolderKey(@"r:\\host\share\dir") == @"r:\\host\share\dir" &&
                drives.QuickAccess.SequenceEqual([@"R:\Sounds\a.wav", @"V:\Sound.wav", @"r:R:\Sounds"]) &&
                drives.FolderNames[@"r:\Sounds"] == "别名" && drives.FolderParents[@"R:\Sounds"] == @"r:V:\Folder" &&
                drives.Folders.Single().Parent == @"r:R:\Sounds", "drive letters R and V, UNC and trailing separators keep real folder identities");
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                bool decodeStopped = false, peaksStopped = false;
                try { SoundFile.Read(Path.Combine(home, "测试样本.wav"), null, canceled.Token); } catch (OperationCanceledException) { decodeStopped = true; }
                try { SoundFile.Peaks(Path.Combine(home, "测试样本.wav"), PeakCache.Bins, canceled.Token); } catch (OperationCanceledException) { peaksStopped = true; }
                Check(decodeStopped && peaksStopped, "cancelled decode and waveform work stops before reading");
                bool renderStopped = false, scanStopped = false;
                try { Engine.Render(input, new Settings(Reverse: true), canceled.Token); } catch (OperationCanceledException) { renderStopped = true; }
                try { Library.Scan([], new SyncProgress(), canceled.Token); } catch (OperationCanceledException) { scanStopped = true; }
                Check(renderStopped && scanStopped, "cancelled render and scan stop before cloning or reading the index");
            }
            var topLib = new Library { AlwaysOnTop = false };
            Library.Store("topmost-test.json", topLib);
            Check(!Library.Load<Library>("topmost-test.json").AlwaysOnTop && Library.Load<Library>("library.json").AlwaysOnTop,
                "always-on-top preference persists and defaults on for older libraries");
            var meter = new LevelMeter();
            for (int i = 0; i < 48000; i++)
            {
                double value = .1 * Math.Sin(2 * Math.PI * 997 * i / 48000);
                meter.Add(value, value);
            }
            var level = meter.Read();
            Check(Math.Abs(level.Lufs + 20) < .08 && Math.Abs(level.Peak + 20) < .01, $"K weighted LUFS-M {level.Lufs:F3}, dBFS {level.Peak:F3}");
            for (int i = 0; i < 24000; i++) meter.Add(0, 0);
            Check(double.IsNegativeInfinity(meter.Read().Lufs), "meter silence");
            CheckWaveBoundaries(home, input);
            CheckSearchIndex();
            CheckJobLifetime().GetAwaiter().GetResult();
            var peaksFile = Path.Combine(home, "峰值样本.wav");
            SoundFile.Write(peaksFile, input);
            var peakInfo = new FileInfo(peaksFile);
            var rawPeaks = SoundFile.Peaks(peaksFile, PeakCache.Bins);
            Check(rawPeaks.Length == PeakCache.Bins, "waveform peaks computed");
            PeakCache.Put(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1, rawPeaks);
            var cachedPeaks = PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1);
            Check(cachedPeaks != null && cachedPeaks.Length == PeakCache.Bins &&
                cachedPeaks.Zip(rawPeaks).All(p => Math.Abs(p.First - Math.Clamp(p.Second, 0, 1)) <= 1f / 255 + 1e-4f), "waveform peak cache roundtrip");
            Check(PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks + 1, peakInfo.Length, 1) == null &&
                PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length + 1, 1) == null &&
                PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 2) == null,
                "waveform cache invalidated by modification, size or channel count");
            Check(File.Exists(Path.Combine(home, "peaks.bin")), "waveform cache persisted to disk");
            var stereoPeakClip = new Clip("StereoPeaks",
                Enumerable.Range(0, 4800).SelectMany(i => new[] { (float)(.8 * Math.Sin(i * 2 * Math.PI * 200 / 48000)), (float)(.2 * Math.Sin(i * 2 * Math.PI * 200 / 48000)) }).ToArray(),
                48000, 2);
            var stereoPeakFile = Path.Combine(home, "立体声峰值.wav");
            SoundFile.Write(stereoPeakFile, stereoPeakClip);
            var stereoPeakInfo = new FileInfo(stereoPeakFile);
            var stereoPeaks = SoundFile.Peaks(stereoPeakFile, PeakCache.Bins);
            Check(stereoPeaks.Length == PeakCache.Bins * 2, "stereo peaks keep one row per channel");
            float peakLeft = stereoPeaks.Take(PeakCache.Bins).Max(), peakRight = stereoPeaks.Skip(PeakCache.Bins).Max();
            Check(Math.Abs(peakLeft - .8f) < .02f && Math.Abs(peakRight - .2f) < .02f && peakLeft > peakRight * 3.5f,
                $"per-channel peaks keep channel balance L={peakLeft:0.00} R={peakRight:0.00}");
            PeakCache.Put(stereoPeakFile, stereoPeakInfo.LastWriteTimeUtc.Ticks, stereoPeakInfo.Length, 2, stereoPeaks);
            var cachedStereoPeaks = PeakCache.Get(stereoPeakFile, stereoPeakInfo.LastWriteTimeUtc.Ticks, stereoPeakInfo.Length, 2);
            Check(cachedStereoPeaks != null && cachedStereoPeaks.Length == PeakCache.Bins * 2 &&
                cachedStereoPeaks.Zip(stereoPeaks).All(p => Math.Abs(p.First - Math.Clamp(p.Second, 0, 1)) <= 1f / 255 + 1e-4f), "stereo peak cache roundtrip");
            typeof(PeakCache).GetField("entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.SetValue(null, null);
            var reloadedPeaks = PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1);
            Check(reloadedPeaks != null && reloadedPeaks.SequenceEqual(cachedPeaks!), "waveform cache reloads from disk");
            var reloadedStereo = PeakCache.Get(stereoPeakFile, stereoPeakInfo.LastWriteTimeUtc.Ticks, stereoPeakInfo.Length, 2);
            Check(reloadedStereo != null && reloadedStereo.SequenceEqual(cachedStereoPeaks!), "stereo waveform cache reloads from disk");
            typeof(PeakCache).GetField("entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.SetValue(null, null);
            File.WriteAllText(Path.Combine(home, "peaks.bin"), "CYEKPK1\nlegacy");
            Check(PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1) == null &&
                new FileInfo(Path.Combine(home, "peaks.bin")).Length == 0, "legacy peak cache file is discarded");
            PeakCache.Put(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1, rawPeaks);
            var peakHeader = File.ReadAllBytes(Path.Combine(home, "peaks.bin"));
            Check(peakHeader.Length > 8 && peakHeader.AsSpan(0, 8).SequenceEqual("CYEKPK2\n"u8), "peak cache rewrites the current format");

            string cachePath = Path.Combine(home, "peaks.bin");
            void ReloadCache() => typeof(PeakCache).GetField("entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.SetValue(null, null);
            File.WriteAllBytes(cachePath, [.. peakHeader, 5, 0, 0, 0, 1]);
            ReloadCache();
            Check(PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1) != null &&
                new FileInfo(cachePath).Length == peakHeader.Length, "incomplete cache tail preserves earlier records");
            using (var oversized = File.OpenWrite(cachePath)) oversized.SetLength((128L << 20) + 1);
            ReloadCache();
            Check(PeakCache.Get(peaksFile, peakInfo.LastWriteTimeUtc.Ticks, peakInfo.Length, 1) == null &&
                new FileInfo(cachePath).Length == 0, "oversized peak cache is rebuilt without reading the payload");
            PeakCache.Put(new string('音', 1500), 1, 1, 1, rawPeaks);
            Check(new FileInfo(cachePath).Length == 0, "oversized UTF-8 keys cannot corrupt later thumbnail records");

            CheckCacheLimits(cachePath, rawPeaks);
            var scanRoot = Directory.CreateDirectory(Path.Combine(home, "ScanTest")).FullName;
            var scanSub = Directory.CreateDirectory(Path.Combine(scanRoot, "Sub")).FullName;
            SoundFile.Write(Path.Combine(scanSub, "hit.wav"), input);
            SoundFile.Write(Path.Combine(scanSub, "stereo.wav"), stereoPeakClip);
            File.WriteAllText(Path.Combine(scanSub, "broken.wav"), "not a wav");
            File.WriteAllText(Path.Combine(scanSub, "skip.txt"), "ignored");
            var scan1 = Library.Scan([scanRoot], new Progress<ScanProgress>(), CancellationToken.None);
            Check(scan1.Failed == 1 && scan1.Items.Count == 2, "scan finds supported files recursively and counts unreadable ones");
            var scannedStereo = scan1.Items.Single(x => x.Name == "stereo");
            Check(scannedStereo.Channels == 2 && scannedStereo.ChannelCount == "2 ch" && scannedStereo.Rate == 48000 && scannedStereo.Bits == 24 &&
                Math.Abs(scannedStereo.Seconds - .1) < .001, "scan reads header metadata and channel count");
            var scannedHit = scan1.Items.Single(x => x.Name == "hit");
            Check(scannedHit.Modified == File.GetLastWriteTimeUtc(scannedHit.Path).Ticks && scannedHit.Bytes == new FileInfo(scannedHit.Path).Length,
                "enumerated timestamps match file metadata");
            Check(File.Exists(Path.Combine(home, "index.bin")) && !File.Exists(Path.Combine(home, "index.json")), "scan stores binary index");
            var hitBytes = File.ReadAllBytes(scannedHit.Path);
            hitBytes[24] = 0x00; hitBytes[25] = 0x7D;
            File.WriteAllBytes(scannedHit.Path, hitBytes);
            File.SetLastWriteTimeUtc(scannedHit.Path, new DateTime(scannedHit.Modified, DateTimeKind.Utc));
            var scan2 = Library.Scan([scanRoot], new Progress<ScanProgress>(), CancellationToken.None);
            Check(scan2.Items.Single(x => x.Name == "hit").Rate == 48000, "unchanged file reuses cached header without reopening");
            File.Delete(Path.Combine(home, "index.bin"));
            Library.Store("index.json", new List<Entry> { new(scannedHit.Path, scannedHit.Modified, scannedHit.Bytes, 123.456, 48000, 1, 24) });
            var scan3 = Library.Scan([scanRoot], new Progress<ScanProgress>(), CancellationToken.None);
            Check(Math.Abs(scan3.Items.Single(x => x.Name == "hit").Seconds - 123.456) < 1e-9 &&
                File.Exists(Path.Combine(home, "index.bin")) && !File.Exists(Path.Combine(home, "index.json")), "legacy JSON index migrates to binary cache");
            using (var stream = File.Open(Path.Combine(home, "index.bin"), FileMode.Open, FileAccess.ReadWrite))
            using (var index = new BinaryReader(stream))
            {
                stream.Position = 12;
                index.ReadString();
                stream.Position += 16;
                stream.Write(BitConverter.GetBytes(double.NaN));
            }
            var scan4 = Library.Scan([scanRoot, scanSub], new SyncProgress(), CancellationToken.None);
            Check(scan4.Items.Count == 2 && scan4.Items.All(e => double.IsFinite(e.Seconds)) && scan4.Failed == 1,
                "corrupt cached duration is reprobed and overlapping roots stay deduplicated");
            var indexBytes = File.ReadAllBytes(Path.Combine(home, "index.bin"));
            indexBytes.AsSpan(12, 5).Fill(255);
            File.WriteAllBytes(Path.Combine(home, "index.bin"), indexBytes);
            var repairedIndex = Library.Scan([scanRoot], new SyncProgress(), default);
            Check(repairedIndex.Items.Count == 2 && repairedIndex.Failed == 1, "bad path length in index triggers header reprobe");
            string indexPath = Path.Combine(home, "index.bin");
            var good = File.ReadAllBytes(indexPath);
            CheckIndexRecovery(indexPath, scanRoot, scannedHit, good);
            var malformed = new Dictionary<string, byte[]>
            {
                ["truncated header"] = good[..10], ["truncated row"] = good[..^1],
                ["magic"] = [0, .. good[1..]], ["count"] = [.. good[..8], .. BitConverter.GetBytes(int.MaxValue), .. good[12..]],
                ["trailing garbage"] = [.. good, 0], ["length"] = [.. good[..12], 129, 128, 8, .. good[13..]],
                ["UTF-8"] = [.. good[..13], 255, .. good[14..]]
            };
            foreach (var (kind, damaged) in malformed)
            {
                File.WriteAllBytes(indexPath, damaged);
                var recovered = Library.Scan([scanRoot], new SyncProgress(), default);
                Check(recovered.Items.Count == 2 && recovered.Failed == 1 && File.ReadAllBytes(indexPath).SequenceEqual(good),
                    $"damaged binary index repaired after {kind}");
            }
            File.Delete(indexPath);
            Library.Store("index.json", new[] { new Entry(scannedHit.Path, scannedHit.Modified, scannedHit.Bytes, -4, 0, -1, 7) });
            var migrated = Library.Scan([scanRoot], new SyncProgress(), default);
            Check(migrated.Items.Single(x => x.Name == "hit").Rate == 32000 && !File.Exists(Path.Combine(home, "index.json")),
                "invalid legacy metadata is reprobed before migration");
            File.WriteAllBytes(indexPath, [0, 1]);
            Library.Scan([], new SyncProgress(), default);
            Check(File.ReadAllBytes(indexPath).SequenceEqual("CYEKIDX2\0\0\0\0"u8.ToArray()), "empty scan repairs a damaged index too");
            Library.Scan([scanRoot], new SyncProgress(), default);
            File.WriteAllText(Path.Combine(home, "bad-session.json"), """{"Dials":"oops"}""");
            Check(Library.Load<Session>("bad-session.json").Speed == 1, "wrong session value type falls back safely");
            var extreme = new Session { Pitch = double.NaN, Speed = double.PositiveInfinity, Bounds = [0, 1, double.NaN, 8],
                A = double.NaN, B = 7, End = -1, Dials = Enumerable.Repeat(double.NaN, 10000).ToArray(), ExactRating = 17, Rating = 3 };
            extreme.Sanitize();
            Check(extreme.Pitch == 0 && extreme.Speed == 1 && extreme.Dials.Length == 7 && extreme.Dials.All(double.IsFinite) &&
                extreme.Dials[2] == .71 && extreme.Bounds.Length == 0 && extreme.A == 0 && extreme.B == 1 &&
                extreme.End == 1 && extreme.ExactRating == 5 && extreme.Rating == 0, "session trims dial arrays and repairs nonfinite playback values");
            var badDials = new Session { Bounds = [-10, 0, -2, 60], Dials = [-5000, -2, 32, 6, double.NaN, -4, 50, 0], ExactRating = -1, Rating = 9 };
            badDials.Sanitize();
            Check(badDials.Bounds.Length == 0 && badDials.Dials.SequenceEqual([-1200, .25, 12, 5, 0, 0, 18]) &&
                badDials.ExactRating == 0 && badDials.Rating == 5, "session validates positive bounds and individual rack dial ranges");
            var extremes = new Library { RackDb = double.NaN, MonitorDb = 7, Ratings = new() { ["a"] = 9, ["b"] = 3 } };
            extremes.Normalize();
            Check(extremes.RackDb == -12 && extremes.MonitorDb == 0 && extremes.Ratings.Count == 1 && extremes.Ratings["b"] == 3,
                "library repairs invalid volume and rating values");
            File.WriteAllText(Path.Combine(home, "case.json"),
                """{"Roots":[null,"","X:\\Sounds","x:\\sounds\\"],"Tags":{"A.wav":["bad"],"a.wav":[null,"ok"]},"Ratings":{"A.wav":2,"a.wav":4},"Folders":[{"Id":"ABC"},{"Id":"abc"}]}""");
            var mixed = Library.Load<Library>("case.json");
            Check(mixed.Roots.Count == 1 && mixed.Ratings["A.WAV"] == 4 && mixed.Tags["a.wav"].SequenceEqual(["ok"]) &&
                mixed.Folders.Count == 1, "legacy case variants and null settings load without losing valid data");
            var brokenSession = new Session { Rate = 48000, Dials = null!, OutputRate = int.MaxValue,
                Eq = new(null!, new(true, 9e25, int.MaxValue, -1, (EqChannel)99))
                { Bands = [null!, new((EqShape)99, 500), .. Enumerable.Repeat(new EqBand(EqShape.Bell, 0, 999, 0), 40)] } };
            brokenSession.Sanitize();
            Check(brokenSession.Dials.Length == 0 && brokenSession.OutputRate == 0 && brokenSession.Eq.Bands.Length == 22 &&
                brokenSession.Eq.High == new Cut(true, 20000, 12, .25) && brokenSession.Eq.Bands.All(b => b.Q == .25 && b.Hz == 20 && b.Gain == 18),
                "malformed session repairs missing EQ, routes, slopes, frequency, Q and output rate");
            var waveType = typeof(Clip).Assembly.GetType("CYEKSoundFactory.WavePeaks")!;
            var longPair = new Clip("peaks", new float[520002], 48000, 2);
            longPair.Data[1] = -1;
            longPair.Data[257] = -.7f;
            longPair.Data[300] = .9f;
            longPair.Data[^1] = .3f;
            waveType.GetMethod("Prepare")!.Invoke(null, [longPair, CancellationToken.None]);
            var table = waveType.GetMethod("For")!.Invoke(null, [longPair]);
            var range = ((float Min, float Max))waveType.GetMethod("Range")!.Invoke(null, [longPair, table, 1, 1, longPair.Frames])!;
            Check(table != null && range == (-.7f, .3f), "wave block extrema respect channel, partial edges and zoom boundaries");
            var metaLib = new Library();
            metaLib.Tags["a.wav"] = ["金属", "撞击"];
            metaLib.Notes["a.wav"] = "备注";
            metaLib.Favorites.Add("a.wav");
            Library.Store("metadata-test.json", metaLib);
            var metaBack = Library.Load<Library>("metadata-test.json");
            CheckSessionRollback(home, input);
            Check(metaBack.Tags["a.wav"].SequenceEqual(new[] { "金属", "撞击" }) && metaBack.Notes["a.wav"] == "备注" && metaBack.Favorites.Contains("a.wav"), "metadata library persistence");
            Check(Updates.Order("v0.1beta") < Updates.Order("v0.1beta2") && Updates.Order("v0.1beta2") < Updates.Order("v0.1") &&
                Updates.Order("v0.1") < Updates.Order("v0.1.1beta") && Updates.Order("v0.1.2beta") < Updates.Order("v0.2beta") &&
                Updates.Order("v0.1.1beta") < Updates.Order("v0.1.2beta") && Updates.Order("v0.1.2beta") < Updates.Order("v0.1.3beta") &&
                Updates.Order("v0.1.3beta") < Updates.Order("v0.1.4beta") && Updates.Order("v0.1.4beta") < Updates.Order("v0.1.5beta") &&
                Updates.Order("v0.1.5beta") < Updates.Order("v0.1.6beta") &&
                Updates.Order("v0.1.6beta") < Updates.Order("v0.1.7beta") && Updates.Order("v0.1.7beta") < Updates.Order("v0.2beta"), "release version ordering");
            var exportHome = Directory.CreateDirectory(Path.Combine(home, "ExportClean")).FullName;
            var oldWav = Path.Combine(exportHome, "old.wav");
            var recentWav = Path.Combine(exportHome, "recent.wav");
            var pinnedWav = Path.Combine(exportHome, "pinned.wav");
            var lockedWav = Path.Combine(exportHome, "locked.wav");
            foreach (var wavPath in new[] { oldWav, recentWav, pinnedWav, lockedWav }) SoundFile.Write(wavPath, input);
            var nowUtc = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(oldWav, nowUtc.AddDays(-40));
            File.SetLastWriteTimeUtc(pinnedWav, nowUtc.AddDays(-40));
            File.SetLastWriteTimeUtc(lockedWav, nowUtc.AddDays(-40));
            File.SetLastWriteTimeUtc(recentWav, nowUtc.AddHours(-1));
            var cleanStore = new ExportStore();
            var synced = ExportManager.Sync(cleanStore, [exportHome]);
            Check(synced.Count == 4 && cleanStore.Items.Count == 4 && synced.Any(e => e.Path == oldWav), "export scan indexes existing wav files");
            cleanStore.Items.Single(e => e.Path == pinnedWav).Pinned = true;
            using (var hold = new FileStream(lockedWav, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var cleaned = ExportManager.Clean(cleanStore, [exportHome], nowUtc.AddDays(-7), false);
                Check(cleaned.Deleted == 1 && !File.Exists(oldWav) && File.Exists(recentWav) && File.Exists(pinnedWav) &&
                    File.Exists(lockedWav) && cleaned.Locked == 1,
                    "cleanup removes old unpinned exports, keeps recent and pinned files and skips locked files");
            }
            var cleanedAll = ExportManager.Clean(cleanStore, [exportHome], nowUtc, true);
            Check(cleanedAll.Deleted == 2 && !File.Exists(recentWav) && !File.Exists(lockedWav) && File.Exists(pinnedWav) &&
                cleanStore.Items.All(e => e.Path == pinnedWav), "clean all keeps pinned exports and removes locked files once free");
            var safeDir = Directory.CreateDirectory(Path.Combine(home, "MixedExports")).FullName;
            string foreign = Path.Combine(safeDir, "untouched.wav"), ours = Path.Combine(safeDir, "recorded.wav");
            SoundFile.Write(foreign, input);
            ExportManager.WriteClip(ours, input);
            var safeStore = new ExportStore();
            ExportManager.Record(safeStore, ours, input, false, ExportManager.Hash(input), nowUtc);
            var priorRecord = safeStore.Items.Single();
            bool storeLocked = false;
            using (File.Open(Path.Combine(home, "exports.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { ExportManager.Record(safeStore, ours, input, true, priorRecord.Hash, nowUtc.AddDays(1)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { storeLocked = true; }
            }
            Check(storeLocked && safeStore.Items.Single().Kind == "Clip" && safeStore.Items.Single().LastUsedUtc == nowUtc &&
                !Directory.EnumerateFiles(home, "exports.json*.tmp").Any(), "failed record update rolls back memory and removes temporary JSON");
            var safeClean = ExportManager.Clean(safeStore, [safeDir], nowUtc, true, managedOnly: true);
            Check(safeClean.Deleted == 1 && File.Exists(foreign) && !File.Exists(ours), "managed cleanup leaves unrelated WAV files alone");
            ExportManager.WriteClip(ours, input);
            ExportManager.Record(safeStore, ours, input, false, ExportManager.Hash(input), nowUtc);
            File.SetLastWriteTimeUtc(ours, nowUtc.AddHours(-5));
            Check(ExportManager.Clean(safeStore, [safeDir], nowUtc, true, managedOnly: true).Deleted == 0 && File.Exists(ours),
                "a replaced managed WAV is protected from cleanup");
            string canceledOutput = Path.Combine(safeDir, "cancel.wav");
            bool stoppedWrite = false;
            try { ExportManager.WriteClip(canceledOutput, input, new CancellationToken(true)); }
            catch (OperationCanceledException) { stoppedWrite = true; }
            Check(stoppedWrite && !File.Exists(canceledOutput) && !Directory.EnumerateFiles(safeDir, "*.tmp").Any(),
                "cancelled write publishes no WAV or temporary file");
            var freshExportLib = new Library();
            Check(!freshExportLib.AutoCleanExports && freshExportLib.ExportRetentionDays == 30 && freshExportLib.ExportDirectory == null &&
                freshExportLib.ExportMode == ExportModes.Fixed && freshExportLib.ExportLocations.Count == 0,
                "auto cleanup defaults are off, 30 days, fixed mode and no fixed location");
            var legacyFixedDir = Directory.CreateDirectory(Path.Combine(home, "LegacyFixed")).FullName;
            var legacyLib = new Library { ExportDirectory = legacyFixedDir };
            legacyLib.Normalize();
            Check(legacyLib.ExportLocations.Count == 1 && legacyLib.ExportLocations[0].Path == legacyFixedDir &&
                legacyLib.ExportLocations[0].Name == "LegacyFixed" && legacyLib.ExportLocations[0].AutoClean &&
                legacyLib.CurrentExportLocation == legacyLib.ExportLocations[0].Id && legacyLib.ExportDirectory == null,
                "legacy export directory migrates into the first fixed location");
            var locA = Directory.CreateDirectory(Path.Combine(home, "LocA")).FullName;
            var locB = Directory.CreateDirectory(Path.Combine(home, "LocB")).FullName;
            var nestedLoc = Path.Combine(locA, "nested");
            var multiLib = new Library();
            var fixedA = ExportStorage.AddFixed(multiLib, locA, "A");
            var fixedB = ExportStorage.AddFixed(multiLib, locB, "B");
            fixedB.AutoClean = false;
            var checkedDirs = ExportManager.CheckedDirectories(multiLib);
            var managedDirs = ExportManager.ManagedDirectories(multiLib);
            Check(multiLib.CurrentExportLocation == fixedA.Id && checkedDirs.Contains(locA) && !checkedDirs.Contains(locB) &&
                managedDirs.Contains(locA) && managedDirs.Contains(locB) && ExportStorage.Overlaps(locA, nestedLoc) &&
                !ExportStorage.Overlaps(locA, locB) && ExportStorage.FolderName(locB) == "LocB",
                "fixed locations track checked cleanup scope and overlap rules");
            multiLib.ProjectDirectory = nestedLoc;
            Check(ExportStorage.ProjectConflict(multiLib, nestedLoc) is { } c1 && c1.Contains("固定存放模式") &&
                ExportStorage.ProjectConflict(multiLib, Path.GetDirectoryName(locA)!) is { } c2 && c2.Contains("固定存放模式") &&
                ExportStorage.ProjectConflict(multiLib, Path.Combine(home, "FreeProject")) == null && ExportStorage.FixedConflict(multiLib, nestedLoc) is { } c3 && c3.Contains("项目模式") &&
                ExportStorage.FixedConflict(multiLib, Path.Combine(home, "FreeFixed")) == null,
                "fixed and project folders block equal, parent and child overlaps in both directions");
            var historyLib = new Library();
            Check(ExportStorage.Overlaps(@"G:\", @"G:\Media") && !ExportStorage.Overlaps(@"G:\Media", @"G:\Media2"),
                "drive root conflicts with descendants but not similarly named siblings");
            Check(ExportManager.SafeName(new string('声', 79) + "🎧尾") == new string('声', 79) &&
                ExportManager.SafeName(new string('声', 78) + "🎧尾").EndsWith("🎧"), "export name never splits a surrogate pair");
            Check(new Entry(path, 0, 0, 3601.5, 48000, 1, 24).Duration == "1:00:01.500", "hour-long files retain their hours");
            var conflictPath = Path.Combine(home, "existing.wav");
            File.WriteAllBytes(conflictPath, [7, 8, 9]);
            bool refusedReplace = false;
            try { ExportManager.WriteClip(conflictPath, input); } catch (IOException) { refusedReplace = true; }
            Check(refusedReplace && File.ReadAllBytes(conflictPath).SequenceEqual(new byte[] { 7, 8, 9 }) &&
                !Directory.EnumerateFiles(home, "*.tmp.wav").Any(), "conflicting drag export preserves existing file and removes its temporary WAV");
            for (int i = 0; i < 15; i++) ExportStorage.RememberProjectDirectory(historyLib, Path.Combine(home, "Proj", i.ToString()));
            ExportStorage.RememberProjectDirectory(historyLib, Path.Combine(home, "Proj", "14"));
            Check(historyLib.ProjectDirectory == Path.Combine(home, "Proj", "14") && historyLib.ProjectHistory.Count == 12 &&
                historyLib.ProjectHistory[0] == Path.Combine(home, "Proj", "14") &&
                historyLib.ProjectHistory.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 12,
                "project directory history deduplicates and keeps the latest twelve entries");
            var reaperFixtureDir = Directory.CreateDirectory(Path.Combine(home, "RBridge")).FullName;
            var reaperFixtureMedia = Directory.CreateDirectory(Path.Combine(reaperFixtureDir, "Media")).FullName;
            var reaperFixtureProject = Path.Combine(reaperFixtureDir, "song.rpp");
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            File.WriteAllText(ReaperBridge.BridgeFile, System.Text.Json.JsonSerializer.Serialize(new
            {
                time = nowSec,
                active = reaperFixtureProject,
                projects = new[]
                {
                    new { path = reaperFixtureProject, name = "song", dir = reaperFixtureDir, media = reaperFixtureMedia, saved = true, files = new[] { "A_FX_12345678.wav" } }
                }
            }));
            var parsedBridge = ReaperBridge.Read();
            Check(parsedBridge != null && parsedBridge.Active == reaperFixtureProject && parsedBridge.Projects.Count == 1 &&
                parsedBridge.Projects[0].MediaDirectory == reaperFixtureMedia && parsedBridge.Projects[0].References("a_fx_12345678.wav") &&
                ReaperBridge.IsFresh(parsedBridge, nowSec) && !ReaperBridge.IsFresh(parsedBridge, nowSec + 30),
                "reaper bridge JSON exposes projects, media directory and heartbeat freshness");
            var savedRunning = ReaperBridge.RunningOverride;
            ReaperBridge.RunningOverride = () => true;
            var bridgeDetect = ReaperBridge.Detect(new Library { ReaperResourceDir = Path.Combine(home, "NoReaper") });
            Check(bridgeDetect.Running && bridgeDetect.Fresh && bridgeDetect.Connected && bridgeDetect.Active?.DisplayName == "song" &&
                bridgeDetect.MediaDirectory == reaperFixtureMedia, "reaper detection exposes the active project media directory");
            File.WriteAllText(ReaperBridge.BridgeFile, System.Text.Json.JsonSerializer.Serialize(new
            {
                time = nowSec,
                active = "",
                projects = new[] { new { path = "", name = "", dir = "", media = "", saved = false, files = Array.Empty<string>() } }
            }));
            var unsavedDetect = ReaperBridge.Detect(new Library { ReaperResourceDir = Path.Combine(home, "NoReaper") });
            Check(!unsavedDetect.Connected && unsavedDetect.Message.Contains("尚未保存"), "unsaved active REAPER project is detected");
            ReaperBridge.RunningOverride = savedRunning;
            var resDir = Directory.CreateDirectory(Path.Combine(home, "ReaperResource")).FullName;
            Directory.CreateDirectory(Path.Combine(resDir, "Scripts"));
            File.WriteAllText(Path.Combine(resDir, "Scripts", "__startup.lua"), "local existing = 1\n");
            ReaperBridge.Install(resDir);
            ReaperBridge.Install(resDir);
            var startupText = File.ReadAllText(Path.Combine(resDir, "Scripts", "__startup.lua"));
            var bridgeLuaText = File.ReadAllText(Path.Combine(resDir, "Scripts", ReaperBridge.BridgeFileName));
            Check(ReaperBridge.IsInstalled(resDir) && startupText.Contains("local existing = 1") &&
                System.Text.RegularExpressions.Regex.Matches(startupText, "CYEK Sound Factory REAPER bridge >>>").Count == 1 &&
                bridgeLuaText.Contains("reaper.EnumProjects") && bridgeLuaText.Contains("GetProjectPathEx"),
                "reaper bridge install writes the script and updates startup exactly once");
            var verifyDir = Directory.CreateDirectory(Path.Combine(home, "VerifyMedia")).FullName;
            var preselected = Path.Combine(verifyDir, "B_Clip_aaaaaaaa.wav");
            File.WriteAllBytes(preselected, [1, 2, 3]);
            var receiver = new ReaperBridgeProject { Path = Path.Combine(home, "Other", "o.rpp"), Name = "other", Saved = true, MediaDirectory = verifyDir, Files = ["B_Clip_aaaaaaaa.wav"] };
            Check(!ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false, receiver).RemovedPreselected && File.Exists(preselected),
                "REAPER name reference in a shared media directory never deletes the only copy");
            receiver.MediaDirectory = Directory.CreateDirectory(Path.Combine(home, "Other", "Media")).FullName;
            var receiverCopy = Path.Combine(receiver.MediaDirectory, Path.GetFileName(preselected));
            Check(!ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false, receiver).RemovedPreselected && File.Exists(preselected),
                "a REAPER reference by name alone does not prove auto-copy");
            File.WriteAllBytes(receiverCopy, [3, 2, 1]);
            Check(!ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false, receiver).RemovedPreselected && File.Exists(preselected),
                "same length but different media is not a copy");
            File.Copy(preselected, receiverCopy, true);
            Check(!ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false,
                new ReaperBridgeProject { Saved = false, MediaDirectory = receiver.MediaDirectory, Files = receiver.Files }).RemovedPreselected &&
                File.Exists(preselected), "an unsaved receiving project cannot authorize cleanup");
            Check(!ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false,
                new ReaperBridgeProject { Saved = true, MediaDirectory = receiver.MediaDirectory, Files = receiver.Files }).RemovedPreselected &&
                File.Exists(preselected), "saved flag without a project path cannot authorize cleanup");
            var verifiedCopy = ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false, receiver);
            Check(!verifiedCopy.Matched && verifiedCopy.RemovedPreselected && !File.Exists(preselected) && verifiedCopy.Message.Contains("已清理"),
                "mismatched reaper drop removes the unused preselected copy when REAPER copied it");
            File.WriteAllBytes(preselected, [1, 2, 3]);
            receiver.Files.Clear();
            var verifiedKeep = ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, false, receiver);
            Check(!verifiedKeep.Matched && !verifiedKeep.RemovedPreselected && File.Exists(preselected) && verifiedKeep.Message.Contains("已保留"),
                "mismatched reaper drop keeps the file when REAPER did not copy it");
            var verifiedMatch = ReaperBridge.VerifyDrop(reaperFixtureProject, preselected, true,
                new ReaperBridgeProject { Path = reaperFixtureProject, Name = "song", Saved = true });
            Check(verifiedMatch.Matched && !verifiedMatch.RemovedPreselected, "same project REAPER drop matches");
            File.Delete(ReaperBridge.BridgeFile);
            var hashA = ExportManager.Hash(input);
            var hashB = ExportManager.Hash(input);
            var hashC = ExportManager.Hash(stereo);
            Check(hashA.Length == 8 && hashA == hashB && hashA != hashC &&
                ExportManager.FileName(input, true, hashA).EndsWith($"_FX_{hashA}.wav") &&
                ExportManager.FileName(input, false, hashA).EndsWith($"_Clip_{hashA}.wav"), "export content hash and names are deterministic");
            Library.Store("exports.json", new ExportStore());
            var install = Directory.CreateDirectory(Path.Combine(home, "Installed")).FullName;
            var update = Directory.CreateDirectory(Path.Combine(home, "Update")).FullName;
            foreach (var name in Updates.Files)
            {
                File.WriteAllText(Path.Combine(install, name), "old");
                File.WriteAllText(Path.Combine(update, name), "new");
            }
            string userFile = Path.Combine(install, "MyFile.txt");
            File.WriteAllText(userFile, "preserve");
            var zip = Path.Combine(home, "sample.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(update, zip);
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(zip)));
            bool bad = false;
            try { Updates.Validate(zip, new string('0', 64)); } catch (InvalidDataException) { bad = true; }
            Check(bad, "tampered download rejected");
            try { Updates.Install(install, zip, digest, () => throw new IOException("failed launch")); } catch (IOException) { }
            Check(Updates.Files.All(n => File.ReadAllText(Path.Combine(install, n)) == "old"), "failed restart rolls back application files");
            bool launched = false;
            Updates.Install(install, zip, digest, () => launched = true);
            Check(launched && File.ReadAllText(userFile) == "preserve" && Updates.Files.All(n => File.ReadAllText(Path.Combine(install, n)) == "new"), "update replaces only application files");
            // ---------- 窗口收纳：模型与几何 ----------
            var dockDefaults = new Library();
            Check(dockDefaults.DockEdge == "right" && dockDefaults.DockEnabledEdges.SequenceEqual(["right"]) && dockDefaults.DockAutoCollapse &&
                dockDefaults.DockHoverExpand && dockDefaults.DockLeaveMs == 500 && dockDefaults.DockHoverMs == 120 && dockDefaults.DockAnimMs == 180 &&
                dockDefaults.DockUndockDistance == 48 && dockDefaults.DockBarWidth == 28 && dockDefaults.DockHotkey == null &&
                !dockDefaults.DockArmed && !dockDefaults.DockCollapsed,
                "dock defaults: right edge only, 500/120/180/48/28, hotkey off");
            var dockSanitized = new Library
            {
                DockEdge = "diagonal", DockEnabledEdges = ["Left", "bogus", "left", "TOP"], DockLeaveMs = -5,
                DockHoverMs = 99999, DockAnimMs = -1, DockUndockDistance = 9999, DockBarWidth = 4, DockHotkey = "S"
            };
            dockSanitized.Normalize();
            Check(dockSanitized.DockEnabledEdges.SequenceEqual(["left", "top"]) && dockSanitized.DockEdge == "left" &&
                dockSanitized.DockLeaveMs == 0 && dockSanitized.DockHoverMs == 2000 && dockSanitized.DockAnimMs == 0 &&
                dockSanitized.DockUndockDistance == 500 && dockSanitized.DockBarWidth == 16 && dockSanitized.DockHotkey == null,
                "dock prefs normalize directions, ranges and reject modifier-less hotkeys");
            var dockWorkRect = new Rect(0, 0, 1920, 1040);
            var dockBaseRect = new Rect(300, 120, 1000, 700);
            var dockFlushL = DockGeometry.Flush(dockBaseRect, DockEdge.Left, dockWorkRect);
            var dockFlushR = DockGeometry.Flush(dockBaseRect, DockEdge.Right, dockWorkRect);
            var dockFlushT = DockGeometry.Flush(dockBaseRect, DockEdge.Top, dockWorkRect);
            var dockFlushB = DockGeometry.Flush(dockBaseRect, DockEdge.Bottom, dockWorkRect);
            Check(dockFlushL == new Rect(0, 120, 1000, 700) && dockFlushR == new Rect(920, 120, 1000, 700) &&
                dockFlushT == new Rect(300, 0, 1000, 700) && dockFlushB == new Rect(300, 340, 1000, 700),
                "dock flush aligns the window to each work-area edge");
            Check(DockGeometry.BarRect(dockFlushL, DockEdge.Left, 28) == new Rect(0, 120, 28, 700) &&
                DockGeometry.BarRect(dockFlushR, DockEdge.Right, 28) == new Rect(1892, 120, 28, 700) &&
                DockGeometry.BarRect(dockFlushT, DockEdge.Top, 28) == new Rect(300, 0, 1000, 28) &&
                DockGeometry.BarRect(dockFlushB, DockEdge.Bottom, 28) == new Rect(300, 1012, 1000, 28),
                "dock bar rects sit on all four edges");
            Check(DockGeometry.EdgeDistance(new Rect(950, 120, 1000, 700), DockEdge.Right, dockWorkRect) == 30 &&
                DockGeometry.Contains(dockFlushL, 10, 200) && !DockGeometry.Contains(dockFlushL, -1, 200) &&
                DockGeometry.Lerp(dockBaseRect, dockFlushL, .5) == new Rect(150, 120, 1000, 700),
                "dock geometry distance, hit and interpolation helpers");
            var dockMotion = DockMotions.Default;
            Check(dockMotion.Ease(0) == 0 && Math.Abs(dockMotion.Ease(1) - 1) < 1e-9 && dockMotion.Ease(.5) > .9 &&
                dockMotion.ScaleMin is > 0 and < 1 && dockMotion.OpacityMin is > 0 and < 1 && dockMotion.Drift > 0,
                "default dock motion eases out with a light scale, fade and drift");
            Check(DockHotkeys.TryParse("Ctrl+Alt+S", out var dockKey) && dockKey == new DockHotkey(true, true, false, false, "S") &&
                DockHotkeys.Format(dockKey) == "Ctrl+Alt+S" && DockHotkeys.Modifiers(dockKey) == 3 &&
                DockHotkeys.TryVirtualKey(dockKey.Key, out int dockSVk) && dockSVk == 0x53 &&
                DockHotkeys.TryParse("ctrl+shift+f9", out var dockF) && dockF.Key == "F9" &&
                DockHotkeys.TryVirtualKey("F9", out int dockF9Vk) && dockF9Vk == 0x78 &&
                DockHotkeys.TryParse("Alt+MouseX1", out var dockMouse) && dockMouse.IsMouse &&
                DockHotkeys.MouseVirtualKey(dockMouse.Key) == 0x05 && DockHotkeys.Display(dockMouse) == "Alt + 鼠标侧键 1" &&
                !DockHotkeys.TryParse("S", out _) && !DockHotkeys.TryParse("Ctrl+Alt", out _) && !DockHotkeys.TryParse("Ctrl+Nope", out _),
                "dock hotkeys parse keyboard and mouse chords with required modifiers");
            Check(DockHotkeys.TokenFromWpfKey(Key.D4) == "4" && DockHotkeys.TokenFromWpfKey(Key.A) == "A" &&
                DockHotkeys.TokenFromWpfKey(Key.F12) == "F12" && DockHotkeys.TokenFromWpfKey(Key.LeftCtrl) == null &&
                DockHotkeys.TryParse("Ctrl+4", out var dockDigit) && DockHotkeys.TryVirtualKey(dockDigit.Key, out int dockD4Vk) && dockD4Vk == 0x34,
                "dock hotkey key tokens cover letters, digits and function keys");
            Check(DockEdges.Enabled(new Library { DockEnabledEdges = ["bogus"] }).SequenceEqual([DockEdge.Right]) &&
                DockEdges.Primary(new Library { DockEnabledEdges = ["left", "bottom"], DockEdge = "bottom" }) == DockEdge.Bottom &&
                DockEdges.Label(DockEdge.Top) == "上边缘", "dock direction fallbacks and labels");
            if (args.Length == 1 && args[0] == "--live")
            {
                var actual = Updates.Latest().GetAwaiter().GetResult()!;
                Check(actual.Tag == Updates.Tag, "GitHub release discovered");
                var downloaded = Updates.Download(actual, new Progress<double>()).GetAwaiter().GetResult();
                Check(File.Exists(downloaded), "GitHub update ZIP verified");
            }
            else if (args.Length > 0 && !args.SequenceEqual(["--offline"])) RunWindow(home);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Console.WriteLine("Test directory " + home); }
    }
    static void CheckEqualizer()
    {
        var tone = new Clip("Test", Enumerable.Range(0, 48000).Select(i => (float)(.05 * Math.Sin(Math.Tau * i / 48))).ToArray(), 48000, 1);
        static double Power(IEnumerable<float> data) => data.Skip(24000).Average(v => v * (double)v);
        foreach (var shape in Enum.GetValues<EqShape>())
        {
            var band = new EqBand(shape, 1000, 6, .71);
            var eq = Equalizer.Flat with { Bands = [band] };
            var y = Engine.Render(tone, new(Eq: eq));
            double db = 10 * Math.Log10(Power(y.Data) / Power(tone.Data));
            double graph = Equalizer.Response(eq.Design(48000), 48000, 1000);
            bool match = shape == EqShape.Notch ? db < -90 && graph < -90 : Math.Abs(db - graph) < .01;
            double expected = shape switch { EqShape.Bell => 6, EqShape.LowShelf or EqShape.HighShelf => 3,
                EqShape.BandPass => 0, EqShape.Notch => db, _ => -3.01 };
            Check(match && Math.Abs(db - expected) < .02, $"graph and audio {shape} {db:F2} dB");
        }
        foreach (var route in Enum.GetValues<EqChannel>())
        {
            foreach (bool inverted in new[] { false, true })
            {
                var stereo = new Clip("Pair", tone.Data.SelectMany(v => new[] { v, inverted ? -v : v }).ToArray(), 48000, 2);
                var eq = Equalizer.Flat with { Bands = [new(EqShape.Bell, 1000, -12, 2, route)] };
                var y = Engine.Render(stereo, new(Eq: eq));
                double Db(int channel) => 10 * Math.Log10(Power(y.Data.Where((_, i) => i % 2 == channel)) / Power(tone.Data));
                bool both = route == EqChannel.Stereo || route == (inverted ? EqChannel.Side : EqChannel.Mid);
                Check(Math.Abs(Db(0) + (both || route == EqChannel.Left ? 12 : 0)) < .001 &&
                    Math.Abs(Db(1) + (both || route == EqChannel.Right ? 12 : 0)) < .001, $"route {route} inverted={inverted}");
            }
        }
        var pair = new Clip("LR", tone.Data.SelectMany(v => new[] { v, -v }).ToArray(), 48000, 2);
        var cut = Equalizer.Flat with { Low = new(true, 3000, 24, .71, EqChannel.Mid) };
        Check(Engine.Render(pair, new(Eq: cut)).Data.SequenceEqual(pair.Data), "Mid cut preserves Side");
        var side = cut with { Low = cut.Low with { Channel = EqChannel.Side } };
        Check(Power(Engine.Render(pair, new(Eq: side)).Data) < Power(pair.Data) * .001, "Side cut attenuates Side");
        var muted = Equalizer.Flat with { Bands = [new(EqShape.Notch, 1000, Enabled:false)] };
        Check(Engine.Render(tone, new(Eq: muted)).Data.SequenceEqual(tone.Data), "bypassed point transparent");
        foreach (int rate in new[] { 22050, 44100, 48000, 96000, 192000 })
        {
            var extremes = Equalizer.Flat with { Bands = Enum.GetValues<EqShape>().Select((shape, i) =>
                new EqBand(shape, i%2 == 0 ? 20 : 20000, 18, 12, Slope: 48)).ToArray() };
            Check(Engine.Render(tone with {Rate = rate}, new(Eq:extremes)).Data.All(float.IsFinite), $"finite at {rate}");
        }
        var legacy = System.Text.Json.JsonSerializer.Deserialize<Equalizer>(
            """{"Low":{"Enabled":true,"Hz":80,"Slope":12,"Q":1},"High":{"Enabled":false,"Hz":18000,"Slope":24,"Q":0.71}}""")!;
        Check(legacy.Low.Channel == EqChannel.Stereo && legacy.Bands.Length == 0 && legacy.Active, "old EQ settings load");
    }

    static void RunWindow(string home)
    {
        var app = new App();
        app.InitializeComponent();

        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false, Width = 1707, Height = 1018 };
        T Find<T>(string id) where T : FrameworkElement => (T)w.FindName(id);
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Shot(string name)
        {
            w.UpdateLayout();
            var image = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(name + ".png"); enc.Save(output);
        }
        Exception? error = null;
        w.ContentRendered += async (_, _) =>
        {
            try
            {
                if (Environment.GetCommandLineArgs().Contains("--eq"))
                {
                    Check(Find<TextBlock>("VersionText").Text == Updates.BuildLabel && w.Title.Contains(Updates.BuildLabel)
                        && Updates.BuildLabel.Contains("EQ") && Updates.BuildLabel.StartsWith(Updates.Tag), "EQ build label and base version");
                    var rand = new Random(240);
                    var noise = new Clip("Foley · Stereo", Enumerable.Range(0, 96000)
                        .Select(i => (float)((rand.NextDouble() - .5) * .18 + .1*Math.Sin(i/15.0))).ToArray(), 48000, 2);
                    Call("LoadRack", noise);
                    Click("FilterMode");
                    var graph = Find<EqGraph>("Curve");
                    var output = Find<WaveView>("Output");
                    Equalizer Now() => (Equalizer)Call("CurrentEq")!;
                    w.UpdateLayout();
                    Check(graph.IsVisible && Find<Button>("BandRoute").IsEnabled, "graph and stereo routing available");
                    object? GraphCall(string name, params object[] args) => typeof(EqGraph).GetMethod(name,
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(graph, args);
                    GraphCall("RightClickAt", new Point(graph.ActualWidth*.54, graph.ActualHeight*.66));
                    await Task.Delay(260);
                    var first = Now().Bands.Single();
                    Check(first.Shape == EqShape.Bell && first.Gain < 0 && first.Hz > 500 && first.Hz < 2000 &&
                        output.Audio != null && !output.Audio.Data.SequenceEqual(noise.Data), "new band renders with both original cuts off");
                    graph.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 1, 120) { RoutedEvent = UIElement.MouseWheelEvent });
                    Check(Now().Bands[0].Q > first.Q, "wheel changes selected point Q");
                    Call("UndoRack");
                    Check(Now().Bands.Single() == first, "undo wheel restores previous point");
                    Call("RedoRack");
                    Check(Now().Bands.Single().Q > first.Q, "redo wheel");
                    Call("ApplyBand", Now().Bands[0] with { Channel = EqChannel.Side, Q = 2.5 });
                    Call("SelectBand", 0);
                    Call("ApplyBand", Now().Points()[0] with { Enabled = true, Hz = 105, Channel = EqChannel.Mid });
                    Call("AddBand", 3800d, 5d);
                    Call("AddBand", 12000d, -3d);
                    Call("ApplyBand", Now().Bands[2] with { Shape = EqShape.HighShelf, Q = .71 });
                    Call("SelectBand", 2);
                    await Task.Delay(380);
                    Shot("Inline");
                    Click("EqExpand");
                    await Task.Delay(400);
                    Shot("Expanded");
                    Check(graph.ActualHeight > 320 && Find<Grid>("EqStage").IsVisible, "expanded EQ editor");
                    var eqBus = (CYEKSoundFactory.Monitor)typeof(MainWindow).GetField("monitor",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                    Click("EqPlay");
                    Check(eqBus.IsPlaying(true), "expanded playback");
                    Click("EqStop");
                    Check(!eqBus.IsPlaying(true), "expanded stop");
                    var popup = (ContextMenu)typeof(MainWindow).GetMethod("BandPopup",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                        .Invoke(null, [Find<Button>("BandRoute"), System.Windows.Controls.Primitives.PlacementMode.Top])!;
                    Call("AddRoutes", popup, Now().Bands[0]);
                    popup.IsOpen = true;
                    await Task.Delay(120);
                    popup.UpdateLayout();
                    Check(popup.Items.Count == 5 && ((MenuItem)popup.Items[4]).IsChecked && popup.ActualHeight > 100,
                        "five channel menu choices with active Side");
                    ((MenuItem)popup.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    popup.IsOpen = false;
                    Check(Now().Bands[0].Channel == EqChannel.Mid, "channel menu routes only selected point");
                    Call("UndoRack");
                    await Task.Delay(260);
                    var finalEq = Now();
                    Check(output.Audio!.Data.SequenceEqual(Engine.Render(noise, new(Eq:finalEq)).Data), "processed waveform uses final routed EQ");
                    Call("ChangeTheme","paper");
                    w.Width = 800; await Task.Delay(200);
                    Shot("PaperEQ");
                    Check(graph.ActualWidth > 650 && Now().Bands.SequenceEqual(finalEq.Bands), "narrow light theme preserves bands");
                    Click("BandDelete");
                    Check(Now().Bands.Length == 2, "delete one point");
                    Call("UndoRack");
                    Check(Now().Bands.SequenceEqual(finalEq.Bands), "undo restores bands including routing");
                    await Task.Delay(240);
                    var rendered = (Clip)Call("Pick", true)!;
                    var wav = Path.Combine(home, "routed-eq.wav");
                    SoundFile.Write(wav, rendered);
                    Check(SoundFile.Read(wav).Data.Zip(rendered.Data).All(pair => Math.Abs(pair.First - pair.Second) < 2e-7),
                        "exported WAV matches routed audition PCM");
                    await (Task)Call("SaveSession")!;
                    Click("ClearButton");
                    Check(!graph.Expanded && Now().Bands.Length == 0, "clear exits expanded view and resets EQ");
                    Call("PrepareResume");
                    await (Task)Call("RestoreSession")!;
                    await Task.Delay(350);
                    Check(Now().Bands.SequenceEqual(finalEq.Bands) && Now().Low.Channel == EqChannel.Mid &&
                        output.Audio!.Data.SequenceEqual(Engine.Render(noise,new(Eq:finalEq)).Data), "session restores routing and PCM");
                    Call("LoadRack", new Clip("Mono",noise.Data,48000,1));
                    Check(!Find<Button>("BandRoute").IsEnabled && Now().Bands.Length == 0, "mono route guard");
                    Call("SelectBand", 0);
                    Call("ApplyBand", Now().Points()[0] with { Enabled = true, Slope = 6 });
                    graph.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 1, 120) { RoutedEvent = UIElement.MouseWheelEvent });
                    Check(Now().Low.Q == .71 && !Find<Dial>("BandQ").IsEnabled, "first-order cut ignores Q wheel");
                    Call("ApplyBand", Now().Points()[0] with { Slope = 12 });
                    graph.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 1, 120) { RoutedEvent = UIElement.MouseWheelEvent });
                    Check(Now().Low.Q > .71 && Now().High.Q == .71, "wheel targets selected cut only");
                    for (int i = 0; i < Equalizer.MaxBands; i++) Call("AddBand", 200d + i*100, -1d);
                    Check(Now().Points().Length == Equalizer.MaxBands && !Find<Button>("BandAdd").IsEnabled, "24 band limit");
                    Call("ResetRack", w, new RoutedEventArgs());
                    Check(!Now().Active && Now().Bands.Length == 0, "rack reset clears all bands");
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--themes"))
                {
                    var broken = new Library { ThemeId="missing", MotionId="bad", ThemeOverrides=new() { ["mint"]=new("!","#112233","#000000") } };
                    broken.Normalize();
                    Check(broken.ThemeId=="mint" && broken.MotionId==null && broken.ThemeOverrides.Count==0,"theme fallback");
                    foreach(var m in DockMotions.All)
                        Check(Enumerable.Range(0,101).All(n => m.Ease(n/100d) is >= 0 and <= 1 &&
                            DockMotions.Content(m,n/100d,true).Opacity is >= 0 and <= 1), "motion bounds "+m.Id);
                    Check(DockMotions.Resolve(Themes.All[0],"spring",true).Id=="none","reduce motion wins");
                    var wave=Find<WaveView>("Preview");
                    var sample=new Clip("UI", Enumerable.Range(0,48000).Select(i=>(float)(Math.Sin(i*.4)*Math.Exp(-i/12000d))).ToArray(),48000,1);
                    wave.Set(sample);
                    wave.SelectRegion(.2,.7);
                    var player=(CYEKSoundFactory.Monitor)typeof(MainWindow).GetField("monitor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                    player.Start(sample,false,true,.2,.7);
                    var pos=player.Position(false);
                    foreach(var t in Themes.All)
                    {
                        Call("ChangeTheme",t.Id);w.UpdateLayout();
                        Check(ReferenceEquals(w.Icon,AppIcons.BuiltIn(t.Id)) && Themes.Current==t &&
                            ((SolidColorBrush)Find<Button>("PreviewPlay").Background).Color==Themes.Parse(t.Preview) &&
                            ((SolidColorBrush)Find<Button>("RackPlay").Background).Color==Themes.Parse(t.Rack) &&
                            DockMotions.Active.Id==t.Motion,"apply "+t.Id);
                        Shot("Theme-"+t.Id);
                    }
                    Check(wave.Audio==sample && wave.A==.2 && wave.B==.7 && player.IsPlaying(false) && player.Position(false)==pos,"selection, audio and transport unchanged");
                    Call("ChangeTheme","mint");
                    foreach(bool commit in new[]{false,true})
                    {
                        Exception? failure=null;
                        _=w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(() =>
                        {
                            var dlg=app.Windows.OfType<Window>().First(x=>x.Title=="主题设置");
                            try
                            {
                                dlg.UpdateLayout();
                                Tagged<Button>(dlg,"theme-paper")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                var a=Tagged<TextBox>(dlg,"color-PreviewInk")!;
                                var saveTheme=Tagged<Button>(dlg,"theme-apply")!;
                                a.Text="#not";
                                Check(!saveTheme.IsEnabled,"reject invalid preview color");
                                a.Text="#174755";
                                Tagged<ComboBox>(dlg,"theme-motion")!.SelectedIndex=2;
                                Tagged<Button>(dlg,"theme-demo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                Check(Themes.Current.Id=="paper" && Themes.Ink("PreviewInk").Color==Themes.Parse("#174755") &&
                                    Library.Load<Library>("library.json").ThemeId=="mint","preview without saving");
                                dlg.UpdateLayout();
                                var snap=new RenderTargetBitmap((int)dlg.ActualWidth,(int)dlg.ActualHeight,96,96,PixelFormats.Pbgra32);
                                snap.Render(dlg);
                                var png=new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(snap));
                                using(var dst=File.Create("ThemeSettings.png")) png.Save(dst);
                                if(commit) saveTheme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            catch(Exception ex){failure=ex;}
                            finally{if(dlg.IsVisible)dlg.Close();}
                        }));
                        Call("ShowThemeSettings");
                        if(failure!=null)throw failure;
                        var prefs=Library.Load<Library>("library.json");
                        Check(Find<Grid>("Shell").RenderTransform.Value.IsIdentity && Find<Grid>("Shell").Opacity==1,
                            "dock preview restores window content");
                        Check(prefs.ThemeId==(commit?"paper":"mint") && Themes.Current.Id==prefs.ThemeId &&
                            (commit ? prefs.ThemeOverrides["paper"].Preview=="#174755" && prefs.MotionId=="spring" :
                             prefs.ThemeOverrides.Count==0 && DockMotions.Active.Id=="apple"),"appearance commit="+commit);
                    }
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--icons"))
                {
                    foreach (var style in AppIcons.Styles)
                    {
                        var frame = AppIcons.BuiltIn(style.Id);
                        Check(frame.PixelWidth == 256 && frame.Decoder?.Frames.Count == 10 &&
                            ReferenceEquals(AppIcons.Resolve(new(), style.Id), frame), "theme icon " + style.Id);
                    }
                    var userIco = Path.Combine(home, "trial.ico");
                    using (var asset = typeof(AppIcons).Assembly.GetManifestResourceStream("Icons/09-SagePaper.ico")!)
                    using (var dst = File.Create(userIco)) asset.CopyTo(dst);
                    Check(AppIcons.Import(userIco).Length > 2000, "ICO import");
                    var userJpg = Path.Combine(home, "test.jpg");
                    var jpeg = new JpegBitmapEncoder();
                    jpeg.Frames.Add(BitmapFrame.Create(new CroppedBitmap(AppIcons.BuiltIn("mint"), new Int32Rect(0,64,256,128))));
                    using (var dst = File.Create(userJpg)) jpeg.Save(dst);
                    var padded = AppIcons.Resolve(new() { Id = "custom", CustomPng = AppIcons.Import(userJpg) }, "paper");
                    var alpha = new FormatConvertedBitmap(padded, PixelFormats.Bgra32, null, 0);
                    var bytes = new byte[256*256*4];
                    alpha.CopyPixels(bytes,1024,0);
                    Check(bytes[3] == 0 && bytes[128*1024+128*4+3] > 0, "JPG import preserves aspect ratio with transparent margins");
                    var userFile = Path.Combine(home, "icon-test.png");
                    var iconEncoder = new PngBitmapEncoder();
                    iconEncoder.Frames.Add(BitmapFrame.Create(AppIcons.BuiltIn("fruit")));
                    using (var iconStream = File.Create(userFile)) iconEncoder.Save(iconStream);
                    var imported = new AppIconChoice { Id = "custom", CustomPng = AppIcons.Import(userFile) };
                    File.Delete(userFile);
                    Library.Store("icon-test.json", imported);
                    var customImage = AppIcons.Resolve(Library.Load<AppIconChoice>("icon-test.json"), "mint");
                    Check(customImage.PixelWidth == 256 && !ReferenceEquals(customImage, AppIcons.BuiltIn("mint")), "custom icon copied and restored without source");
                    Check(ReferenceEquals(AppIcons.Resolve(new() { Id = "custom", CustomPng = [1,2] }, "paper"), AppIcons.BuiltIn("paper")), "bad custom icon falls back");
                    Check(ReferenceEquals(AppIcons.Resolve(new() { Id = "work" }, "paper"), AppIcons.BuiltIn("work")), "fixed icon ignores theme");
                    Call("BuildDockBar", DockEdge.Right);
                    Call("RefreshAppIcon", "fruit", new AppIconChoice());
                    Check(ReferenceEquals(w.Icon, AppIcons.BuiltIn("fruit")) && ReferenceEquals(Find<Image>("BrandIcon").Source, w.Icon) &&
                        ReferenceEquals(((Image)((Viewbox)Find<StackPanel>("DockBarContent").Children[0]).Child).Source,w.Icon), "title, window and dock theme preview");
                    Call("RefreshAppIcon", "mint", new AppIconChoice());
                    foreach (bool commitIcon in new[] {false,true})
                    {
                        bool live = false;
                        _ = w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var dlg = app.Windows.OfType<Window>().First(x => x.Title == "软件图标");
                            try
                            {
                                dlg.UpdateLayout();
                                var snap = new RenderTargetBitmap((int)dlg.ActualWidth, (int)dlg.ActualHeight,96,96, PixelFormats.Pbgra32);
                                snap.Render(dlg);
                                var png = new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(snap));
                                using (var dst = File.Create("IconPicker.png")) png.Save(dst);
                                Tagged<Button>(dlg, "paper")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                live = ReferenceEquals(w.Icon,AppIcons.BuiltIn("paper"));
                                if (commitIcon) Tagged<Button>(dlg,"save-icon")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            finally { if(dlg.IsVisible) dlg.Close(); }
                        }));
                        Call("ShowIconPicker");
                        Check(live && ReferenceEquals(w.Icon,AppIcons.BuiltIn(commitIcon ? "paper" : "mint")) &&
                            Library.Load<AppIconChoice>(AppIcons.FileName).Id == (commitIcon ? "paper" : "follow"), "icon picker save=" + commitIcon);
                    }
                    return;
                }
                var view = Find<WaveView>("Preview");
                var files = Find<DataGrid>("Files");
                var folders = Find<TreeView>("Folders");
                TreeViewItem? NodeByKey(string key)
                {
                    TreeViewItem? Walk(ItemCollection items)
                    {
                        foreach (var entry in items)
                        {
                            if (entry is not TreeViewItem node) continue;
                            if (node.Tag as string == key) return node;
                            var hit = Walk(node.Items);
                            if (hit != null) return hit;
                        }
                        return null;
                    }
                    // The tree materialises collapsed branches on demand; ask the window first.
                    return (TreeViewItem?)Call("TreeItemFor", key, null!) ?? Walk(folders.Items);
                }
                void PickFolder(string path)
                {
                    var key = Library.RealFolderKey(path);
                    var node = NodeByKey(key) ?? throw new Exception("missing folder node " + path);
                    for (var p = node.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
                    if (!node.IsSelected) node.IsSelected = true;
                    if (!string.Equals(Library.NormalizeFolderKey(Library.Load<Library>("library.json").LastFolder), key, StringComparison.OrdinalIgnoreCase))
                        Call("EnterFolder", key);
                }
                // Start from "all sounds" so the run does not depend on the folder selected last time.
                Call("ShowAll", w, new RoutedEventArgs());
                for (int i = 0; i < 100 && view.Audio == null; i++) await Task.Delay(100);
                Console.WriteLine(Find<TextBlock>("Status").Text);
                Check(files.Items.Count > 0 && view.Audio != null, $"library {files.Items.Count} files");
                await Task.Delay(400);
                var bus = (CYEKSoundFactory.Monitor)typeof(MainWindow).GetField("monitor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                Check(!bus.IsPlaying(false), "no unsolicited playback on startup");
                if (files.Items.Count > 1)
                {
                    files.SelectedIndex = 1;
                    await Task.Delay(300);
                    Check(bus.IsPlaying(false), "automatic preview on selection");
                    var expected = (Entry)files.Items[1];
                    Check(files.SelectedItems.Count == 1 && ReferenceEquals(files.SelectedItem, expected)
                        && view.Audio!.Data.SequenceEqual(SoundFile.Read(expected.Path).Data),
                        "selection and preview switch after the first thumbnail loads");
                    var samples = new float[4096];
                    bus.Read(samples, 0, samples.Length);
                    using var reference = new CYEKSoundFactory.Monitor(offline: true);
                    reference[false].Volume = bus[false].Volume;
                    reference.Start(SoundFile.Read(expected.Path), false, false, 0, 1);
                    var correct = new float[samples.Length];
                    reference.Read(correct, 0, correct.Length);
                    Check(samples.SequenceEqual(correct), "preview outputs the second file's PCM");
                    files.SelectedIndex = 0;
                    files.SelectedIndex = 1;
                    files.SelectedIndex = 0;
                    await Task.Delay(300);
                    Check(view.Audio!.Data.SequenceEqual(SoundFile.Read(((Entry)files.Items[0]).Path).Data), "rapid switches use final selection");
                    bus.Start(view.Audio!, true, true, 0, 1);
                    files.SelectedIndex = 1;
                    await Task.Delay(300);
                    Check(bus.IsPlaying(true), "automatic preview respects rack playback");
                    bus.Stop(true);
                }
                var allEntries = (System.Collections.ICollection)typeof(MainWindow).GetField("entries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                Check(folders.TranslatePoint(new Point(), Find<DockPanel>("Side")).Y <= 56 && Find<TextBlock>("TotalFiles").Text == allEntries.Count.ToString("N0"), "one-row library count and compact folder header");
                Shot("Preview");
                object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, args);
                var launches = new List<System.Diagnostics.ProcessStartInfo>();
                typeof(MainWindow).GetField("explorerLaunch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(w, (Action<System.Diagnostics.ProcessStartInfo>)(p => launches.Add(p)));
                var busy = (long)Call("BeginBusy", "正在加载素材库", "正在建立索引…", true)!;
                Call("SetProgress", 50d, "正在加载音效文件…"); Shot("Progress");
                Check(Find<Grid>("Busy").IsVisible && Find<ProgressBar>("Progress").Value == 50, "centered progress");
                Call("EndBusy", busy);
                Call("ApplyScale", 80); await Task.Delay(120);
                Check(Math.Abs(Find<Grid>("Shell").LayoutTransform.Value.M11 - .8) < .001, "80% UI scale");
                Call("ApplyScale", 100); await Task.Delay(150);
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var note = app.Windows.OfType<Window>().Single(x => x != w);
                    var panel = (StackPanel)note.Content;
                    panel.Children.OfType<CheckBox>().Single().IsChecked = true;
                    panel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                timer.Start(); Call("ShowNotes");
                Check(Library.Load<Library>("library.json").HideNotes, "release notes opt-out");
                bool editorSeen = false;
                var editorTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
                editorTimer.Tick += (_, _) =>
                {
                    editorTimer.Stop();
                    var editor = app.Windows.OfType<Window>().Single(x => x != w && x.Title == "标签与备注");
                    editor.UpdateLayout();
                    var shot = new RenderTargetBitmap((int)editor.ActualWidth, (int)editor.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    shot.Render(editor);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(shot));
                    using (var output = File.Create("MetadataDialog.png")) enc.Save(output);
                    editorSeen = editor.ActualHeight > 200;
                    editor.Close();
                };
                editorTimer.Start();
                Click("TagButton");
                Check(editorSeen, "metadata editor opens from library toolbar");
                view.SelectRegion(.10, .65);
                var handle = Find<Button>("DragClip");
                void CheckPreviewHandle()
                {
                    var pane = Find<DockPanel>("LeftPane");
                    var p = handle.TranslatePoint(new Point(), pane);
                    Check(handle.IsEnabled && handle.IsVisible && p.Y < 15 &&
                        pane.ActualWidth - p.X - handle.ActualWidth < 16 && handle.ActualHeight <= 34,
                        "compact preview WAV handle at top right");
                }
                CheckPreviewHandle();
                var dropZone = Find<Grid>("DropZone");
                dropZone.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                await Task.Delay(250);
                var rack = Find<WaveView>("Output");
                var cut = view.Audio!.Slice(.1, .65);
                Check(rack.Audio != null && rack.Audio.Data.SequenceEqual(cut.Data), "send selection to rack");
                var pitch = Engine.Render(cut, new(PitchCents: 300, Time: 1.1));
                Check(pitch.Data.All(float.IsFinite) && pitch.Data.Any(x => Math.Abs(x) > .001), "pitch actual sample");
                var lib = (Library)typeof(MainWindow).GetField("library", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                var notices = new List<string>();
                string? pickerResult = null;
                typeof(MainWindow).GetField("exportNotice", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(w, (Action<string>)(m => notices.Add(m)));
                typeof(MainWindow).GetField("exportDirectoryPicker", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(w, (Func<string?, string?>)(_ => pickerResult));
                lib.ExportMode = ExportModes.Fixed;
                lib.ExportLocations.Clear();
                lib.CurrentExportLocation = null;
                lib.ProjectDirectory = null;
                lib.ProjectHistory.Clear();
                Call("UpdateModeUi");
                Check(!(bool)Call("EnsureExportTarget")! && notices.Count == 1 && notices[0].Contains("还没有设置固定存放位置") &&
                    Find<TextBlock>("Status").Text.Contains("无法拖出 WAV"),
                    "drag export in fixed mode without a chosen location is blocked and reminds the user");
                bool refused = false;
                try { Call("ExportForDrag", cut, false); }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { refused = true; }
                Check(refused, "export is refused when no fixed location is set");
                var exportDir = Directory.CreateDirectory(Path.Combine(home, "Exports-Test")).FullName;
                pickerResult = exportDir;
                Check((bool)Call("EnsureExportTarget")! && lib.ExportLocations.Count == 1 &&
                    string.Equals(lib.ExportLocations[0].Path, exportDir, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Library.Load<Library>("library.json").ExportLocations.Single().Path, exportDir, StringComparison.OrdinalIgnoreCase) &&
                    notices.Count == 2 && Find<TextBlock>("Status").Text.Contains("固定存放位置"),
                    "choosing a fixed location is persisted and used");
                Check((bool)Call("EnsureExportTarget")! && notices.Count == 2, "a configured fixed location skips the reminder");
                bool canceledPreparation = false;
                try { await (Task)Call("PrepareDragAsync", cut, 0d, 1d, false, new CancellationToken(true))!; }
                catch (OperationCanceledException) { canceledPreparation = true; }
                Check(canceledPreparation && Directory.GetFiles(exportDir).Length == 0, "preparing a cancelled drag cannot publish a file");
                var dry = ShellPath((DataObject)Call("ExportForDrag", cut, false)!);
                Check(string.Equals(Path.GetDirectoryName(dry), exportDir, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(dry) == ExportManager.FileName(cut, false, ExportManager.Hash(cut)) &&
                    SoundFile.Read(dry).Frames == cut.Frames,
                    "CF_HDROP dry selection is a hashed WAV in the fixed location");
                var dryAgain = ShellPath((DataObject)Call("ExportForDrag", cut, false)!);
                Check(dryAgain == dry && Directory.GetFiles(exportDir, "*.wav").Length == 1, "re-exporting the same result reuses the hashed WAV");
                var sameFx = ShellPath((DataObject)Call("ExportForDrag", cut, true)!);
                Check(sameFx == dry && Directory.GetFiles(exportDir, "*.wav").Length == 1, "identical Clip and FX output share one WAV");
                var collision = new Clip("collision", [.2f, .3f, .4f], 48000, 1);
                var collisionPath = Path.Combine(exportDir, ExportManager.FileName(collision, false, ExportManager.Hash(collision)));
                SoundFile.Write(collisionPath, collision with { Data = [.2f, .3f, .5f] });
                bool blockedCollision = false;
                try { Call("ExportForDrag", collision, false); }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is IOException) { blockedCollision = true; }
                Check(blockedCollision && SoundFile.Read(collisionPath).Data[^1] == .5f, "identical WAV size and name cannot substitute different PCM");
                File.Delete(collisionPath);
                var cancelClip = new Clip("临时取消", [.1f, .2f, .3f, .4f], 48000, 1);
                var cancelPath = ShellPath((DataObject)Call("ExportForDrag", cancelClip, false)!);
                Check(File.Exists(cancelPath), "new export is written before the drag starts");
                Call("FinishDrag", false);
                Check(!File.Exists(cancelPath) && Directory.GetFiles(exportDir, "*.wav").Length == 1,
                    "cancelled drag removes the file it just created");
                var keptPath = ShellPath((DataObject)Call("ExportForDrag", cancelClip, false)!);
                Call("FinishDrag", true);
                Check(File.Exists(keptPath), "completed external drag keeps the exported WAV");

                // 项目模式：底部状态栏选择目录；不能与固定位置重叠
                Call("SetExportMode", ExportModes.Project);
                var modeBar = Find<StackPanel>("ModeBar");
                Check(lib.ExportMode == ExportModes.Project && modeBar.Children.Count >= 1 &&
                    ((string)((Button)modeBar.Children[0]).Content).Contains("项目目录"),
                    "project mode shows a directory selector in the status bar");
                Check(!(bool)Call("SetProjectDirectory", exportDir)! && notices.Last().Contains("固定存放模式") && lib.ProjectDirectory == null,
                    "project mode refuses a directory used by fixed storage and suggests switching mode");
                Check(!(bool)Call("SetProjectDirectory", Path.Combine(exportDir, "sub"))! && lib.ProjectDirectory == null,
                    "project mode refuses a subfolder of a fixed location");
                var projectDir = Directory.CreateDirectory(Path.Combine(home, "Project-Test")).FullName;
                pickerResult = projectDir;
                Check(ExportStorage.ProjectConflict(lib, projectDir) == null, "fresh project directory has no fixed overlap");
                Check((bool)Call("EnsureExportTarget")! && lib.ProjectDirectory == projectDir && lib.ProjectHistory.Contains(projectDir) &&
                    string.Equals(Library.Load<Library>("library.json").ProjectDirectory, projectDir, StringComparison.OrdinalIgnoreCase),
                    "choosing a project directory is persisted with recent history");
                lib.ProjectDirectory = Path.Combine(home, "deleted-project");
                bool missingRejected = false;
                try { await (Task)Call("PrepareDragAsync", cut, 0d, 1d, false, CancellationToken.None)!; }
                catch (DirectoryNotFoundException) { missingRejected = true; }
                Check(missingRejected && !Directory.Exists(lib.ProjectDirectory), "missing project directory is not silently recreated");
                lib.ProjectDirectory = projectDir;
                var pendingDrag = (Task)Call("PrepareDragAsync", cut, 0d, 1d, false, CancellationToken.None)!;
                lib.ExportMode = ExportModes.Fixed;
                bool modeCancelled = false;
                try { await pendingDrag; } catch (OperationCanceledException) { modeCancelled = true; }
                Check(modeCancelled && !Directory.EnumerateFiles(projectDir).Any(), "changing mode during preparation rolls back the new file");
                lib.ExportMode = ExportModes.Project;
                var replaced = ShellPath((DataObject)Call("ExportForDrag", cancelClip, false)!);
                File.WriteAllBytes(replaced, [1, 2, 3]);
                Call("FinishDrag", false);
                Check(File.ReadAllBytes(replaced).SequenceEqual(new byte[] { 1, 2, 3 }), "cancel preserves externally replaced WAV");
                var projectDry = ShellPath((DataObject)Call("ExportForDrag", cut, false)!);
                Check(string.Equals(Path.GetDirectoryName(projectDry), projectDir, StringComparison.OrdinalIgnoreCase) && File.Exists(projectDry),
                    "project mode writes the WAV into the chosen project directory");
                Call("FinishDrag", false);
                Check(!File.Exists(projectDry), "cancelled project-mode drag removes the new file");
                var projectKept = ShellPath((DataObject)Call("ExportForDrag", new Clip("项目保留", [.1f, .2f, .3f, .4f, .5f], 48000, 1), false)!);
                Call("FinishDrag", true);
                Check(File.Exists(projectKept), "completed project-mode drag keeps the WAV");
                Check(!(bool)Call("AddFixedFromPicker", projectDir, null)! && notices.Last().Contains("项目模式"),
                    "adding a fixed location overlapping the project directory is refused");
                Check(lib.ExportLocations.All(l => !string.Equals(l.Path, projectDir, StringComparison.OrdinalIgnoreCase)),
                    "refused fixed location is not added to the list");

                // REAPER 模式：桥接心跳、直写 Media、点 5 分支
                Call("SetExportMode", ExportModes.Reaper);
                ReaperBridge.RunningOverride = () => false;
                ReaperBridge.VerifyDelayMs = 0;
                if (File.Exists(ReaperBridge.BridgeFile)) File.Delete(ReaperBridge.BridgeFile);
                Check(!(bool)Call("EnsureExportTarget")! && notices.Last().Contains("未检测到正在运行的 REAPER"),
                    "reaper mode refuses drag without a running REAPER and explains why");
                var reaperMedia = Directory.CreateDirectory(Path.Combine(home, "ReaperProject", "Media")).FullName;
                var reaperProjectDir = Path.Combine(home, "ReaperProject");
                var reaperProjectPath = Path.Combine(reaperProjectDir, "demo.rpp");
                var otherProjectPath = Path.Combine(home, "OtherProject", "other.rpp");
                string BridgeJson(double time, string active, string[] otherFiles) => System.Text.Json.JsonSerializer.Serialize(new
                {
                    time,
                    active,
                    projects = new object[]
                    {
                        new { path = reaperProjectPath, name = "demo", dir = reaperProjectDir, media = reaperMedia, saved = true, files = Array.Empty<string>() },
                        new { path = otherProjectPath, name = "other", dir = Path.Combine(home, "OtherProject"), media = Path.Combine(home, "OtherProject", "Media"), saved = true, files = otherFiles }
                    }
                });
                double bridgeTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime, "", Array.Empty<string>()));
                ReaperBridge.RunningOverride = () => true;
                Check(!(bool)Call("EnsureExportTarget")! && notices.Last().Contains("尚未保存"),
                    "reaper mode rejects an unsaved active project and tells the user to save");
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime, reaperProjectPath, Array.Empty<string>()));
                Check((bool)Call("EnsureExportTarget")!, "reaper mode accepts a fresh bridge heartbeat with a saved active project");
                var reaperClip = new Clip("REAPER 测试", [.2f, .3f, .4f, .5f, .6f], 48000, 1);
                var sameTarget = typeof(ReaperBridge).GetMethod("SameTarget", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                bool CurrentBridge(double baseline, string title, string media) =>
                    (bool)sameTarget.Invoke(null, [ReaperBridge.Read(), title, media, baseline])!;
                Check(CurrentBridge(bridgeTime, reaperProjectPath, reaperMedia) &&
                    !CurrentBridge(bridgeTime + 1, reaperProjectPath, reaperMedia) &&
                    !CurrentBridge(bridgeTime, otherProjectPath, reaperMedia) &&
                    !CurrentBridge(bridgeTime, reaperProjectPath, projectDir), "drag rechecks heartbeat rollback, project and media directory");
                var invalidMedia = ReaperBridge.Read()!;
                invalidMedia.Projects[0].MediaDirectory += "\0";
                Check(!CurrentBridge(double.NaN, reaperProjectPath, reaperMedia) &&
                    !(bool)sameTarget.Invoke(null, [invalidMedia, reaperProjectPath, reaperMedia, bridgeTime])!,
                    "invalid baseline or malformed target path cannot validate a drag");
                var pathless = new ReaperBridgeState { Time = bridgeTime, Active = "",
                    Projects = [new() { Saved = true, MediaDirectory = otherProjectPath, Files = ["orphan.wav"] }] };
                File.WriteAllText(ReaperBridge.BridgeFile, System.Text.Json.JsonSerializer.Serialize(pathless));
                Check(!CurrentBridge(bridgeTime, "", otherProjectPath) && ReaperBridge.Read()!.Projects.Single().References("ORPHAN.wav"),
                    "pathless project retains references but cannot be a saved drag target");
                await (Task)Call("VerifyReaperDrop", "orphan.wav", false, reaperProjectPath, bridgeTime - 1)!;
                Check(Find<TextBlock>("Status").Text.Contains("尚未保存") && Find<TextBlock>("Status").Text.Contains("已保留"),
                    "pathless receiving tab reports unsaved and retained WAV");
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime, reaperProjectPath, []));
                var reaperPath = ShellPath((DataObject)Call("ExportForDrag", reaperClip, false)!);
                Check(string.Equals(Path.GetDirectoryName(reaperPath), reaperMedia, StringComparison.OrdinalIgnoreCase) && File.Exists(reaperPath),
                    "reaper mode writes directly into the active project's media directory");
                Call("FinishDrag", false);
                Check(!File.Exists(reaperPath), "cancelled reaper-mode drag removes the new media file");
                var reaperCopied = ShellPath((DataObject)Call("ExportForDrag", reaperClip, false)!);
                var otherMedia = Directory.CreateDirectory(Path.Combine(home, "OtherProject", "Media")).FullName;
                File.Copy(reaperCopied, Path.Combine(otherMedia, Path.GetFileName(reaperCopied)));
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 1, otherProjectPath, new[] { Path.GetFileName(reaperCopied) }));
                Call("FinishDrag", true);
                Check(!File.Exists(reaperCopied) && Find<TextBlock>("Status").Text.Contains("已清理"),
                    "drop into another REAPER project drops the unused preselected copy when REAPER auto-copied it");
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 1, reaperProjectPath, Array.Empty<string>()));
                var reaperKept = ShellPath((DataObject)Call("ExportForDrag", reaperClip, false)!);
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 2, otherProjectPath, Array.Empty<string>()));
                Call("FinishDrag", true);
                Check(File.Exists(reaperKept) && string.Equals(Path.GetDirectoryName(reaperKept), reaperMedia, StringComparison.OrdinalIgnoreCase) &&
                    Find<TextBlock>("Status").Text.Contains("已保留"),
                    "drop into another REAPER project keeps the file when REAPER did not copy it");
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 2, reaperProjectPath, Array.Empty<string>()));
                var reaperMatched = ShellPath((DataObject)Call("ExportForDrag", reaperClip, false)!);
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 3, reaperProjectPath, Array.Empty<string>()));
                Call("FinishDrag", true);
                Check(File.Exists(reaperMatched) && Find<TextBlock>("Status").Text.Contains("已拖入 REAPER：demo"),
                    "drop into the preselected REAPER project is confirmed after the drop");
                var ambiguousClip = new Clip("same-name", [.2f, 0, 0, .4f], 48000, 1);
                var ambiguousPath = ShellPath((DataObject)Call("ExportForDrag", ambiguousClip, false)!);
                var baseName = Path.GetFileName(ambiguousPath);
                File.Copy(ambiguousPath, Path.Combine(otherMedia, baseName));
                var both = System.Text.Json.JsonSerializer.Deserialize<ReaperBridgeState>(BridgeJson(bridgeTime + 4, otherProjectPath, [baseName]))!;
                both.Projects[0].Files.Add(baseName);
                File.WriteAllText(ReaperBridge.BridgeFile, System.Text.Json.JsonSerializer.Serialize(both));
                Call("FinishDrag", true);
                Check(File.Exists(ambiguousPath), "two projects referencing the same file name prevent cleanup");
                File.WriteAllText(ReaperBridge.BridgeFile, BridgeJson(bridgeTime + 3, reaperProjectPath, []));
                ReaperBridge.VerifyDelayMs = 450;
                var oldCheck = (Task)Call("VerifyReaperDrop", reaperMatched, false, reaperProjectPath, bridgeTime + 3)!;
                Check(!oldCheck.IsCompleted, "bridge polling yields to the UI");
                Call("ExportForDrag", reaperClip, false);
                await oldCheck;
                Call("FinishDrag", false);
                Check(File.Exists(reaperMatched), "a subsequent drag cancels pending cleanup of a reused WAV");

                // 三个模式设置窗口
                Call("SetExportMode", ExportModes.Fixed);
                void ArmDialog(string title, string file, double minW, double minH, Action<bool> done)
                {
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        var dlg = app.Windows.OfType<Window>().FirstOrDefault(x => x != w && x.Title == title);
                        if (dlg == null) { done(false); return; }
                        dlg.UpdateLayout();
                        var shot = new RenderTargetBitmap((int)dlg.ActualWidth, (int)dlg.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        shot.Render(dlg);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(shot));
                        using (var output = File.Create(file)) enc.Save(output);
                        bool ok = dlg.ActualWidth >= minW && dlg.ActualHeight >= minH;
                        dlg.Close();
                        done(ok);
                    };
                    timer.Start();
                }
                bool fixedDialogSeen = false;
                ArmDialog("固定存放模式设置", "FixedModeSettings.png", 780, 600, ok => fixedDialogSeen = ok);
                Call("ShowFixedModeSettings");
                Check(fixedDialogSeen, "fixed mode settings dialog opens");
                bool projectDialogSeen = false;
                ArmDialog("项目模式设置", "ProjectModeSettings.png", 720, 500, ok => projectDialogSeen = ok);
                Call("ShowProjectModeSettings");
                Check(projectDialogSeen, "project mode settings dialog opens");
                bool reaperDialogSeen = false;
                ArmDialog("REAPER 模式设置", "ReaperModeSettings.png", 720, 520, ok => reaperDialogSeen = ok);
                Call("ShowReaperModeSettings");
                Check(reaperDialogSeen, "REAPER mode settings dialog opens");
                ReaperBridge.RunningOverride = null;
                ReaperBridge.VerifyDelayMs = 450;
                if (File.Exists(ReaperBridge.BridgeFile)) File.Delete(ReaperBridge.BridgeFile);
                Call("UpdateModeUi");
                Call("SetExportMode", ExportModes.Fixed);
                var reverse = Find<System.Windows.Controls.Primitives.ToggleButton>("Reverse");
                reverse.IsChecked = true; reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(400);
                Check(rack.Audio!.Data[0] == cut.Data[^cut.Channels], "reverse UI");
                var wet = SoundFile.Read(ShellPath((DataObject)Call("ExportForDrag", rack.Audio, true)!));
                Check(wet.Frames == cut.Frames && Math.Abs(wet.Data[100] - rack.Audio.Data[100]) < .000001, "CF_HDROP wet WAV");
                Shot("Factory");
                var previewPitch = Find<Dial>("PreviewPitch");
                var rackPitch = (Dial)Find<System.Windows.Controls.Primitives.UniformGrid>("TimeDials").Children[0];
                foreach (var dial in new[] { previewPitch, rackPitch })
                {
                    Check(dial.IsPitch && dial.Min == -1200 && dial.Max == 1200 && dial.Value == 0 && dial.Step == 1 && dial.Format(0) == "0 音分", "centered cents dial");
                    Check(dial.Format(-1200) == "-1200 音分" && dial.Format(1200) == "+1200 音分", "signed octave endpoints");
                }
                previewPitch.SetValueDirect(-1200); rackPitch.SetValueDirect(1200);
                Shot("Cents");
                previewPitch.Reset(); rackPitch.Reset();
                Click("FilterMode");
                void EnableCut(string name, bool on)
                {
                    var toggle = Find<System.Windows.Controls.Primitives.ToggleButton>(name);
                    toggle.IsChecked = on; toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                EnableCut("LowOn", true); EnableCut("HighOn", true);
                await Task.Delay(400);
                Check(rack.Audio != null && !rack.Audio.Data.SequenceEqual(cut.Data) && Find<EqGraph>("Curve").IsVisible, "dual EQ panel");
                var lowQ = Find<DragValue>("LowQ");
                var highQ = Find<DragValue>("HighQ");
                Check(lowQ.IsVisible && highQ.IsVisible && lowQ.Value == .71 && highQ.Value == .71 && lowQ.Format(lowQ.Value) == "Q 0.71" && highQ.Format(highQ.Value) == "Q 0.71", "dual EQ panel shows Q values for both cuts");
                var beforeQ = rack.Audio!.Data;
                var resonanceKnob = (Dial)Find<System.Windows.Controls.Primitives.UniformGrid>("FilterDials").Children[1];
                resonanceKnob.SetValueDirect(3); Call("SyncCutQFromKnob"); Call("EqChange", w, new RoutedEventArgs());
                await Task.Delay(400);
                var syncedEq = (Equalizer)Call("CurrentEq")!;
                Check(lowQ.Value == 3 && highQ.Value == 3 && syncedEq.Low.Q == 3 && syncedEq.High.Q == 3 && rack.Audio != null && !rack.Audio.Data.SequenceEqual(beforeQ), "resonance knob drives both cut Q values");
                Call("SetCutQ", true, 4.0);
                await Task.Delay(400);
                var tunedEq = (Equalizer)Call("CurrentEq")!;
                Check(tunedEq.Low.Q == 4 && tunedEq.High.Q == 3 && lowQ.Value == 4 && highQ.Value == 3, "dual EQ panel adjusts low and high Q independently");
                Shot("EQ");
                var audioBefore = rack.Audio!.Data;
                rack.SelectRegion(.1, .7);
                await (Task)Call("SaveSession")!;
                Click("ClearButton");
                Check(rack.Audio == null && !rack.Selected && Find<Grid>("DropZone").IsVisible && view.Audio != null && reverse.IsChecked == false, "Clear resets rack without affecting preview");
                Click("RackUndo"); await Task.Delay(250);
                Check(rack.Audio != null && rack.A == .1 && rack.B == .7, "undo Clear restores the range changed after the last parameter commit");
                Click("RackRedo"); await Task.Delay(100);
                Call("PrepareResume");
                var restoringOldRack = (Task)Call("RestoreSession")!;
                Call("ClearRack", w, new RoutedEventArgs());
                await restoringOldRack;
                Check(rack.Audio == null && Find<Grid>("DropZone").IsVisible, "late session audio cannot overwrite a newer Clear");
                Call("PrepareResume");
                await (Task)Call("RestoreSession")!;
                await Task.Delay(450);
                Check(rack.Audio!.Data.SequenceEqual(audioBefore) && rack.A == .1 && rack.B == .7 && reverse.IsChecked == true && Find<DragValue>("LowQ").Value == 4 && Find<DragValue>("HighQ").Value == 3, "update restores input, EQ (including cut Q), reversal and selection");
                Check(File.Exists(Path.Combine(home, "UpdateBackup", "library.json")), "library backed up before update");
                rack.Reset();
                w.Width = 853; w.Height = 1018; await Task.Delay(350); Shot("HalfEQ");
                EnableCut("LowOn", false); EnableCut("HighOn", false); Click("FilterMode"); await Task.Delay(400);
                w.Width = 853; w.Height = 1018; await Task.Delay(240);
                Shot("Half");
                CheckPreviewHandle();
                Check(Find<Dial>("PreviewPitch").Value == 0 && Find<Dial>("PreviewSpeed").Value == 1 && Find<Dial>("PreviewSpeed").ActualHeight >= 80, "preview dials displayed and initialized");
                Check(view.ActualWidth > 600 && rack.ActualWidth > 670 && view.ActualHeight > 55 && rack.ActualHeight > 60, "half screen waveform layout");
                Click("BrowseToggle"); await Task.Delay(150); Shot("Folders");
                rack.SelectRegion(.10, .60);
                reverse.IsChecked = false; reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(250);
                Check(rack.Audio!.Data.SequenceEqual(cut.Data) && rack.A == .4 && rack.B == .9, "reverse off and mirror selection");
                Click("Trim"); await Task.Delay(250);
                Check(Math.Abs(rack.Audio!.Frames - cut.Frames * .5) < 2, "rack crop");
                var undo = Find<Button>("RackUndo");
                var redo = Find<Button>("RackRedo");
                Check(undo.IsEnabled && !redo.IsEnabled, "history buttons follow history position");
                Click("RackUndo"); await Task.Delay(400);
                Check(rack.Audio != null && rack.Audio.Data.SequenceEqual(cut.Data) && Math.Abs(rack.A - .4) < 1e-9 && Math.Abs(rack.B - .9) < 1e-9, "undo restores pre-crop input and selection");
                Check(redo.IsEnabled, "redo enabled after undo");
                Click("RackRedo"); await Task.Delay(400);
                Check(Math.Abs(rack.Audio!.Frames - cut.Frames * .5) < 2, "redo restores cropped input");
                Click("RackUndo"); await Task.Delay(400);
                Check(rack.Audio!.Data.SequenceEqual(cut.Data), "undo again restores original input");
                var timeKnob = (Dial)Find<System.Windows.Controls.Primitives.UniformGrid>("TimeDials").Children[1];
                timeKnob.SetValueDirect(1.5); Call("CommitRack");
                Click("RackUndo"); await Task.Delay(400);
                Check(timeKnob.Value == 1 && Math.Abs(rack.Audio!.Frames - cut.Frames) < 2, "undo restores knob value and rendered audio");
                Call("SaveSessionNow");
                var savedSession = Library.Load<Session>("UpdateBackup/session.json");
                Check(savedSession.Source == ((Entry)files.SelectedItem).Path && savedSession.Name == cut.Name && File.Exists(Path.Combine(home, "UpdateBackup", "rack.f32")), "manual exit saves workspace session");
                var savedLocation = lib.LastFolder;
                var pendingFolder = Library.RealFolderKey(Path.Combine(home, "not-yet-indexed"));
                lib.LastFolder = pendingFolder;
                Library.Store("UpdateBackup/session.json", new Session { Query = "时长:<1", Pitch = 9999, Speed = 0, A = 1, B = 1, Start = -.5, End = 3 });
                Call("PrepareResume");
                Check(lib.LastFolder == pendingFolder && Find<TextBox>("Search").Text == "时长:<1",
                    "session query waits for the scan before validating the saved folder");
                lib.LastFolder = savedLocation;
                var repaired = (Session)typeof(MainWindow).GetField("resume", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                Check(Find<Dial>("PreviewPitch").Value == 1200 && Find<Dial>("PreviewSpeed").Value == .25 &&
                    repaired.A == 0 && repaired.B == 1 && repaired.Start == 0 && repaired.End == 1,
                    "invalid saved playback settings and waveform ranges are bounded before restore");
                Library.Store("UpdateBackup/session.json", savedSession);
                Call("PrepareResume");
                var savedRow = files.SelectedItem;
                var newChoice = files.Items.OfType<Entry>().First(x => x != savedRow);
                files.SelectedItem = newChoice;
                Call("Filter");
                Check(files.SelectedItem == newChoice, "a pending resume cannot override a newer selection on re-filter");
                files.SelectedItem = savedRow;
                w.Width = 740; w.Height = 790; await Task.Delay(300); Shot("Small");
                bool helpFits = false;
                _ = w.Dispatcher.InvokeAsync(() =>
                {
                    var guide = app.Windows.OfType<Window>().Single(x => x.Title == "操作指南");
                    guide.UpdateLayout();
                    var scroll = ((DockPanel)guide.Content).Children.OfType<ScrollViewer>().Single();
                    helpFits = guide.Width <= w.Width && guide.Height <= w.Height && scroll.ScrollableHeight > 0 &&
                        scroll.Content is TextBlock text && text.Text.Contains("Ctrl+Shift+C") && text.Text.Contains("采样率:48000") && text.Text.Contains("Ctrl+I") && text.Text.Contains("Ctrl+Shift+I") &&
                        text.Text.Contains("更新前保存失败") && text.Text.Contains("停用预览导出");
                    guide.Close();
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Call("Help", w, new RoutedEventArgs());
                Check(helpFits, "scrollable F1 guide fits the narrow window and lists new commands");
                var clearQuery = Find<Button>("ClearQuery");
                Check(clearQuery.TranslatePoint(new Point(clearQuery.ActualWidth, 0), w).X <
                    Find<Button>("DockPin").TranslatePoint(new Point(), w).X &&
                    !Find<TextBlock>("VersionText").IsVisible, "small window fits the clear button beside dock controls and hides the version before it overlaps meters");
                var selected = (Entry)files.SelectedItem;
                var beforeRate = view.Audio;
                int resets = 0;
                void CountResets(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
                }
                ((System.Collections.Specialized.INotifyCollectionChanged)files.Items).CollectionChanged += CountResets;
                var method = typeof(MainWindow).GetMethod("Rate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                method.Invoke(w, new object[] { selected, 4 });
                Check(Library.Load<Library>("library.json").Ratings[selected.Path] == 4, "rating persisted");
                Call("ToggleFavorite", selected);
                Call("ToggleFavorite", selected);
                ((System.Collections.Specialized.INotifyCollectionChanged)files.Items).CollectionChanged -= CountResets;
                Check(resets == 0 && ReferenceEquals(view.Audio, beforeRate), "rating and favorite edits do not reset the grid or reload audio");
                var stars = Find<System.Windows.Controls.Primitives.UniformGrid>("StarIndex");
                void Star(int n) => ((Button)stars.Children[n - 1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Star(4);
                Check(stars.Children.Count == 5 && files.Items.Count == 1 && files.SelectedItem == selected, "exact star index shows 4-star row");
                Star(3);
                Check(files.Items.Count == 0, "exact star index excludes 4-star rows from 3 stars");
                Star(3);
                Check(files.Items.Count > 0, "repeat star click clears category");
                Find<TextBox>("Search").Text = "__not_a_sound_file__";
                Check(!handle.IsEnabled, "preview export disabled without source");
                Check(files.Items.Count == 0 && rack.Audio != null, "search, rack independence");
                var canceledRoot = Directory.CreateDirectory(Path.Combine(home, "CanceledRoot")).FullName;
                var importing = (Task)Call("ImportFolders", (object)new[] { canceledRoot })!;
                Call("CancelIndex", w, new RoutedEventArgs());
                await importing;
                Check(!lib.Roots.Contains(canceledRoot) && !Library.Load<Library>("library.json").Roots.Contains(canceledRoot) &&
                    Find<TextBox>("Search").Text == "__not_a_sound_file__", "cancelled import keeps previous roots and search");
                var root = Path.Combine(home, "DropTest");
                var nested = Directory.CreateDirectory(Path.Combine(root, "Subfolder")).FullName;
                SoundFile.Write(Path.Combine(nested, "one.wav"), cut);
                var paths = new[] { root, root };
                var onlyFavorites = Find<System.Windows.Controls.Primitives.ToggleButton>("FavOnly");
                onlyFavorites.IsChecked = true;
                onlyFavorites.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using (File.Open(Path.Combine(home, "library.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await (Task)Call("ImportFolders", (object)paths)!;
                    Check(!lib.Roots.Contains(root) && onlyFavorites.IsChecked == true && lib.FavoritesOnly &&
                        Find<TextBox>("Search").Text == "__not_a_sound_file__" && files.Items.Count == 0 &&
                        Find<TextBlock>("Status").Text.Contains("保存设置失败"), "locked import preserves previous catalog and filters");
                }
                await (Task)Call("ImportFolders", (object)paths)!;
                Check(onlyFavorites.IsChecked == false && !Library.Load<Library>("library.json").FavoritesOnly, "folder import also clears favorites-only");
                var rootNode = NodeByKey(Library.RealFolderKey(root));
                var nestedNode = NodeByKey(Library.RealFolderKey(nested));
                Check(Find<TextBox>("Search").Text == "" && rootNode != null && nestedNode != null &&
                    rootNode!.IsSelected && !rootNode.IsExpanded,
                    "folder import clears filters and selects the new root without expanding it");
                var rootRow = files.Items.OfType<FolderRow>().SingleOrDefault();
                Check(rootRow != null && rootRow.Name == "Subfolder" && rootRow.Key == Library.RealFolderKey(nested) && !rootRow.IsVirtual &&
                    files.Items.OfType<FolderRow>().All(r => r.Name != "上一级") &&
                    files.Items.OfType<Entry>().Count() == 0 && Find<StackPanel>("NoFiles").Visibility != Visibility.Visible &&
                    Find<TextBlock>("Location").Text.Contains("1 个文件夹"),
                    "clicking the root folder lists its child folder in the file area without an up row");
                var upButton = Find<Button>("UpButton");
                Check(upButton.Visibility == Visibility.Visible && files.Items.OfType<FolderRow>().Count() == 1,
                    "up button appears outside the list when browsing a folder");
                files.SelectedItem = rootRow!;
                Call("ListMenuOpened", files, new RoutedEventArgs());
                var folderMenu = files.ContextMenu!;
                Check(folderMenu.Items[0] is MenuItem { Header: "添加到快速访问" } &&
                    folderMenu.Items[1] is MenuItem { Header: "定位到文件夹" } &&
                    folderMenu.Items[3] is MenuItem { Visibility: Visibility.Collapsed } &&
                    folderMenu.Items[4] is MenuItem { Visibility: Visibility.Collapsed },
                    "folder row context menu offers quick access and locate without sound-only commands");
                Call("MenuQuickAccess", files, new RoutedEventArgs());
                var folderQuickList = Find<StackPanel>("QuickAccessList");
                ArgumentNullException.ThrowIfNull(rootRow);
                var folderQuick = folderQuickList.Children.OfType<Button>().FirstOrDefault(b => (b.Tag as string) == rootRow.Key);
                Check(folderQuick != null && Library.Load<Library>("library.json").QuickAccess.Contains(rootRow.Key) &&
                    folderQuick!.ToolTip is string ftip && ftip.Contains("单击在列表中打开") && ftip.Contains("文件资源管理器"),
                    "folder row can be added to quick access");
                Call("ListMenuOpened", files, new RoutedEventArgs());
                Check(folderMenu.Items[0] is MenuItem { Header: "从快速访问移除" }, "folder row menu reflects quick access membership");
                Check(folderMenu.Items[1] is MenuItem locateMenu && locateMenu.IsEnabled &&
                    locateMenu.ToolTip is string ltip && ltip.Contains("文件资源管理器"), "locate menu explains it opens file explorer");
                var quickLocate = folderQuick!.ContextMenu!.Items.OfType<MenuItem>().LastOrDefault();
                Check(quickLocate is { Header: "定位文件夹", IsEnabled: true }, "folder shortcut offers explorer locate");
                quickLocate!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(launches.Count == 1 && launches[0].FileName == "explorer.exe" && launches[0].Arguments == $"\"{nested}\"",
                    "quick access locate opens the folder in file explorer");
                launches.Clear();
                folderQuick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(450);
                Check(NodeByKey(Library.RealFolderKey(nested))!.IsSelected && NodeByKey(Library.RealFolderKey(root))!.IsExpanded &&
                    files.Items.OfType<Entry>().Any(e => e.FileName == "one.wav"),
                    "clicking a folder shortcut locates it in the tree and lists its sounds");
                PickFolder(root);
                rootNode!.IsExpanded = false;
                Check(rootNode.IsSelected && !rootNode.IsExpanded && files.Items.OfType<FolderRow>().Single().Name == "Subfolder",
                    "returning to the root folder restores the folder view");
                Call("RemoveQuickAccess", rootRow.Key);
                Check(!Library.Load<Library>("library.json").QuickAccess.Contains(rootRow.Key) &&
                    folderQuickList.Children.OfType<Button>().All(b => (b.Tag as string) != rootRow.Key),
                    "folder quick access entry can be removed");
                files.SelectedIndex = -1;
                PressListKey(Key.PageUp);
                Check(files.SelectedItem is FolderRow && view.Audio == null, "paging in a folder-only view selects its first folder");
                Call("EnterFolder", rootRow!.Key);
                await Task.Delay(500);
                Check(files.Items.OfType<Entry>().Count() == 1 && files.SelectedItem is Entry onlyEntry && onlyEntry.FileName == "one.wav" &&
                    files.Columns[0].Header as string == "文件名" && view.Audio != null &&
                    rootNode!.IsSelected && !rootNode.IsExpanded &&
                    !NodeByKey(Library.RealFolderKey(nested))!.IsSelected &&
                    Library.NormalizeFolderKey(Library.Load<Library>("library.json").LastFolder) == Library.RealFolderKey(nested),
                    "entering a child folder row lists its direct files without touching the left tree");
                upButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(files.Items.OfType<Entry>().Count() == 0 && files.Items.OfType<FolderRow>().Single().Name == "Subfolder" &&
                    rootNode!.IsSelected && !rootNode.IsExpanded &&
                    Library.NormalizeFolderKey(Library.Load<Library>("library.json").LastFolder) == Library.RealFolderKey(root),
                    "clicking the up button returns to the parent folder without touching the left tree");
                upButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(upButton.Visibility != Visibility.Visible &&
                    Library.NormalizeFolderKey(Library.Load<Library>("library.json").LastFolder) == null &&
                    files.Items.OfType<FolderRow>().Count() == 0 && Find<TextBlock>("Location").Text.StartsWith("全部音效"),
                    "going up from a top-level folder returns to all sounds");
                PickFolder(root);
                Check(rootNode!.IsSelected && !rootNode.IsExpanded && files.Items.OfType<FolderRow>().Single().Name == "Subfolder",
                    "selecting a folder on the left shows its children without expanding the tree");
                Call("EnterFolder", Library.RealFolderKey(nested));
                await Task.Delay(300);
                Check(rootNode!.IsSelected && !rootNode.IsExpanded && !NodeByKey(Library.RealFolderKey(nested))!.IsSelected &&
                    files.Items.OfType<Entry>().Count() == 1,
                    "right-side navigation keeps the left selection and expansion untouched");
                Call("BuildTreeForSavedFolder");
                var restoredRoot = NodeByKey(Library.RealFolderKey(root));
                var restoredNode = NodeByKey(Library.RealFolderKey(nested));
                Check(restoredRoot != null && restoredRoot.IsExpanded && restoredNode != null && restoredNode.IsSelected && !restoredNode.IsExpanded &&
                    files.Items.OfType<Entry>().Count() == 1,
                    "startup restore reveals the active folder in the left tree without leaving it selected nowhere");
                Call("EnterFolder", rootRow.Key);
                await Task.Delay(300);
                SoundFile.Write(Path.Combine(nested, "two.wav"), cut);
                await (Task)Call("ImportFolders", (object)new[] { root })!;
                Check(files.Items.OfType<FolderRow>().Count() == 1 && files.Items.OfType<FolderRow>().Single().Name == "Subfolder" &&
                    files.Items.OfType<Entry>().Count() == 0 &&
                    Library.Load<Library>("library.json").Roots.Count(p => p == root) == 1,
                    "folder re-drop indexes new samples without duplication");
                PickFolder(nested);
                await Task.Delay(450);
                Check(files.Items.OfType<Entry>().Count() == 2 && view.Audio != null, "subfolder lists newly indexed sample");
                Check(files.Columns.Count == 9 && (string)files.Columns[2].Header == "通道" && (string)files.Columns[4].Header == "时长" &&
                    files.Columns.Cast<DataGridColumn>().All(c => (string)c.Header != "声道"), "channel count column sits between waveform and duration");
                var stereoHit = new Clip("StereoHit", [.. cut.Data.SelectMany(x => new[] { x, x * .25f })], cut.Rate, 2);
                SoundFile.Write(Path.Combine(nested, "stereo.wav"), stereoHit);
                await (Task)Call("ImportFolders", (object)new[] { root })!;
                PickFolder(nested);
                await Task.Delay(450);
                Check(files.Items.OfType<Entry>().Count() == 3, "folder refresh picks up added stereo sample");
                var stereoEntry = files.Items.OfType<Entry>().Single(x => x.Name == "stereo");
                Check(stereoEntry.Channels == 2 && stereoEntry.ChannelCount == "2 ch" && stereoEntry.FileName == "stereo.wav",
                    "channel count column shows two channels and the full file name");
                w.Width = 1707; w.Height = 1018; await Task.Delay(350);
                files.SelectedItem = stereoEntry;
                files.ScrollIntoView(stereoEntry);
                for (int i = 0; i < 40 && stereoEntry.Peaks == null; i++) await Task.Delay(100);
                Check(stereoEntry.Peaks is { Length: > 0 } stereoRows && stereoRows.Length == PeakCache.Bins * 2 &&
                    stereoRows.Take(PeakCache.Bins).Max() > stereoRows.Skip(PeakCache.Bins).Max() * 2,
                    "list waveform loads stacked peaks for both stereo channels");
                var target = (Entry)files.SelectedItem;
                Check(files.Columns[8].GetCellContent(target) is Stars { DataContext: Entry starRow } && starRow == target &&
                    files.Columns[1].GetCellContent(target) is Spark { DataContext: Entry sparkRow } && sparkRow == target,
                    "lightweight rating and thumbnail cells inherit their current row");
                var recycled = new Spark { DataContext = new Entry(target.Path, target.Modified, target.Bytes, target.Seconds, target.Rate, target.Channels, target.Bits) };
                var host = Find<Grid>("Root");
                host.Children.Add(recycled);
                host.Children.Remove(recycled);
                await Task.Delay(50);
                host.Children.Add(recycled);
                w.UpdateLayout();
                await Task.Delay(60);
                for (int i = 0; i < 40 && ((Entry)recycled.DataContext).Peaks == null; i++) await Task.Delay(50);
                Check(recycled.IsLoaded && ((Entry)recycled.DataContext).Peaks is { Length: > 0 }, "reloaded thumbnail decodes without a data context change");
                host.Children.Remove(recycled);
                await Task.Delay(120);
                var visibleSpark = (Spark)files.Columns[1].GetCellContent(target)!;
                var visibleField = typeof(Spark).GetField("visible", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                visibleSpark.InvalidateVisual();
                w.UpdateLayout();
                Check(visibleField.GetValue(visibleSpark) is float[] retained && retained.Length == PeakCache.Bins * 2 &&
                    ReferenceEquals(retained, target.Peaks), "a visible spark owns its stereo peaks across GC and redraw");
                var timerField = typeof(Spark).GetField("delay", Private)!;
                var sparkTimer = (System.Windows.Threading.DispatcherTimer)timerField.GetValue(recycled)!;
                Check(!recycled.IsLoaded && !sparkTimer.IsEnabled && visibleField.GetValue(recycled) == null, "unload stops thumbnail timer and releases visible samples");
                host.Children.Add(recycled);
                w.UpdateLayout();
                await Task.Delay(60);
                var warm = new Entry(target.Path, target.Modified, target.Bytes, target.Seconds, target.Rate, target.Channels, target.Bits);
                recycled.DataContext = warm;
                Check(warm.Peaks is { Length: 192 } && ReferenceEquals(visibleField.GetValue(recycled), warm.Peaks) &&
                    !sparkTimer.IsEnabled && typeof(Spark).GetField("pending", Private)!.GetValue(recycled) == null,
                    "warm recycled thumbnail is immediately visible without queued work");
                await CheckBusySpark(recycled, target);
                recycled.DataContext = new Entry("missing", 1, 1, 1, 48000, 1, 16);
                Check(sparkTimer.IsEnabled && visibleField.GetValue(recycled) == null, "cache miss schedules decode and clears previous waveform");
                recycled.DataContext = new FolderRow();
                Check(!sparkTimer.IsEnabled && visibleField.GetValue(recycled) == null, "folder reuse cancels the pending timer");
                host.Children.Remove(recycled);
                var previewBeforeSort = view.Audio;
                await (Task)Call("SortFiles", files.Columns[0], false)!;
                Check(files.Items.OfType<Entry>().Select(x => x.Name).SequenceEqual(new[] { "one", "stereo", "two" }) &&
                    files.SelectedItem == target && ReferenceEquals(view.Audio, previewBeforeSort), "sort keeps current selection and preview");
                await (Task)Call("SortFiles", files.Columns[0], false)!;
                Check(((Entry)files.Items[0]).Name == "two", "second column click reverses direction");
                await (Task)Call("SortFiles", files.Columns[2], false)!;
                await (Task)Call("SortFiles", files.Columns[0], true)!;
                Check(files.Items.OfType<Entry>().Select(x => x.Name).SequenceEqual(new[] { "one", "two", "stereo" }),
                    "multi-column order compares numeric channels before name");
                var oldItems = files.Items.Cast<object>().ToArray();
                var oldList = (System.Collections.IList)files.ItemsSource;
                using var enumerator = ((IEnumerable<object>)oldList).GetEnumerator();
                var plain = oldList.GetEnumerator();
                Check(enumerator.MoveNext() && plain.MoveNext() && enumerator.Current == oldItems[0] && plain.Current == oldItems[0] &&
                    files.SelectedItems.Count == 1 && files.SelectedItems[0] == target &&
                    oldList.IndexOf(target) == files.SelectedIndex && files.Items.IndexOf(target) == 2, "sorted Items, IList and selection agree");
                var staleSort = (Task)Call("SortFiles", files.Columns[2], true)!;
                Find<TextBox>("Search").Text = "stereo";
                await staleSort;
                var oldTail = new List<object>();
                while (enumerator.MoveNext()) oldTail.Add(enumerator.Current);
                var plainTail = new List<object>();
                while (plain.MoveNext()) plainTail.Add(plain.Current);
                var copiedList = new object[oldList.Count];
                oldList.CopyTo(copiedList, 0);
                Check(plainTail.SequenceEqual(oldItems.Skip(1)) && oldTail.SequenceEqual(plainTail) &&
                    oldList.IndexOf(target) == 0 && copiedList.SequenceEqual([target]) && files.SelectedIndex == 0 &&
                    files.SelectedItems.Count == 1 && files.SelectedItems[0] == target,
                    "old enumerators finish their snapshot while indexing and copying see the new result");
                Check(files.Items.Count == 1 && files.SelectedItem == target && files.Columns[0].SortDirection == null,
                    "late sort cannot replace new search results");
                Check(previewBeforeSort != null && ReferenceEquals(view.Audio, previewBeforeSort), "refining a search preserves the current preview");
                Find<TextBox>("Search").Text = "";
                Call("ApplyMetadata", target, new[] { "金属", "撞击" }, "测试备注", true);
                var metaSaved = Library.Load<Library>("library.json");
                Check(metaSaved.Tags[target.Path].SequenceEqual(new[] { "金属", "撞击" }) && metaSaved.Notes[target.Path] == "测试备注" && metaSaved.Favorites.Contains(target.Path), "tags, notes and favorites persisted");
                w.UpdateLayout();
                Check(files.Columns[3].GetCellContent(target) is DockPanel tagCell &&
                    tagCell.Children.OfType<TextBlock>().Any(t => t.Text == "金属  撞击") &&
                    tagCell.Children.OfType<TextBlock>().Any(t => t.Text == "✎"), "visible metadata cell updates in place");
                CheckTemplateValues(files, target);
                var settingsPath = Path.Combine(home, "library.json");
                var settingsBytes = File.ReadAllBytes(settingsPath);
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Call("Rate", target, 5);
                    Check(target.Rating == 0 && !lib.Ratings.ContainsKey(target.Path) && Find<TextBlock>("Status").Text.Contains("保存设置失败"),
                        "locked library rejects a rating without changing the row or library");
                    Call("SetFavorite", target, false);
                    Check(target.Favorite && lib.Favorites.Contains(target.Path), "locked library rolls back a favorite edit");
                    Call("ApplyMetadata", target, new[] { "丢弃" }, "丢弃", false);
                    Check(target.Favorite && lib.Favorites.Contains(target.Path) && lib.Notes[target.Path] == "测试备注" &&
                        lib.Tags[target.Path].SequenceEqual(target.Tags) && File.ReadAllBytes(settingsPath).SequenceEqual(settingsBytes) &&
                        !Directory.EnumerateFiles(home, "library.json*.tmp").Any(), "failed metadata transaction leaves disk and bindings intact");
                }
                CheckEditor(w, target, settingsPath, () => Call("EditMetadata", target));
                Call("ApplyMetadata", target, new[] { "金属", "撞击" }, "测试备注", true);
                Check(target.TagsText == "金属  撞击" && target.NoteMark == "✎" && target.TagTip.Contains("测试备注"), "metadata displayed in list");
                Find<TextBox>("Search").Text = "金属";
                Check(files.Items.Count == 1 && files.Items.Contains(target), "search matches tags");
                Find<TextBox>("Search").Text = "测试备注";
                Check(files.Items.Count == 1 && files.Items.Contains(target), "search matches notes");
                Find<TextBox>("Search").Text = "标签：金属 备注:测试 文件名:STEREO";
                Check(files.Items.Count == 1 && files.Items.Contains(target), "qualified search combines fields and accepts both colons");
                Call("ApplyMetadata", target, new[] { "撞击" }, "金属测试", true);
                Check(files.Items.Count == 0, "edited row leaves a tag search even when the note contains the same word");
                await Task.Delay(100);
                var emptyMenu = new RoutedEventArgs(ContextMenuService.ContextMenuOpeningEvent, files);
                Call("ListMenuOpened", files, emptyMenu);
                Check(emptyMenu.Handled && files.SelectedItem == null && Find<TextBlock>("ClipName").ToolTip == null &&
                    Find<TextBlock>("Metadata").Text == "" && Find<TextBlock>("Range").Text == "" && !handle.IsEnabled &&
                    view.Audio == null && Call("Pick", false) == null && !bus.IsPlaying(false) && rack.Audio != null,
                    "empty results clear preview, export, metadata and row actions but preserve rack");
                Find<TextBox>("Search").Text = "文件名:Subfolder";
                Check(files.Items.Count == 0, "file-name search excludes directory names");
                Call("ApplyMetadata", target, new[] { "金属", "撞击" }, "测试备注", true);
                Find<TextBox>("Search").Text = "";
                var favOnly = Find<System.Windows.Controls.Primitives.ToggleButton>("FavOnly");
                favOnly.IsChecked = true; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(files.Items.Count == 1 && files.Items.Contains(target), "favorites-only filter");
                favOnly.IsChecked = false; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Call("ToggleFavorite", target);
                Check(!target.Favorite && !Library.Load<Library>("library.json").Favorites.Contains(target.Path), "favorite toggled off");
                Call("ToggleFavorite", target);
                Check(target.Favorite, "favorite toggled on");
                void PressListKey(Key key)
                {
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, key)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = files };
                    Call("Keys", files, args);
                    Check(args.Handled, "list shortcut " + key);
                }
                files.SelectedItem = target;
                await (Task)Call("SortFiles", files.Columns[8], false)!;
                w.UpdateLayout();
                File.SetAttributes(settingsPath, FileAttributes.ReadOnly);
                try
                {
                    var sorted = files.ItemsSource;
                    var rating = (Stars)files.Columns[8].GetCellContent(target)!;
                    var presenter = (ContentPresenter)files.Columns[0].GetCellContent(target)!;
                    var heart = ((DockPanel)VisualTreeHelper.GetChild(presenter, 0)).Children.OfType<Heart>().Single();
                    PressListKey(Key.D5);
                    PressListKey(Key.F);
                    foreach (FrameworkElement cell in new FrameworkElement[] { rating, heart })
                        cell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Left)
                            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                    Call("MenuFavorite", files, new RoutedEventArgs());
                    favOnly.IsChecked = true; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    w.UpdateLayout();
                    Check(target.Favorite && lib.Favorites.Contains(target.Path) && target.Rating == 0 && !lib.Ratings.ContainsKey(target.Path) &&
                        !lib.FavoritesOnly && favOnly.IsChecked == false && ReferenceEquals(sorted, files.ItemsSource) &&
                        files.Columns[8].SortDirection != null && Pixel(RenderCell(rating), 9, 14) == 0 && Pixel(RenderCell(heart), 10, 10) != 0 &&
                        !Directory.EnumerateFiles(home, "library.json*.tmp").Any(), "read-only library keeps star, heart, menu, keys, filter and sort unchanged");
                }
                finally { File.SetAttributes(settingsPath, FileAttributes.Normal); }
                Call("Filter");
                PressListKey(Key.F);
                Check(!target.Favorite && !Library.Load<Library>("library.json").Favorites.Contains(target.Path), "F removes the current favorite");
                PressListKey(Key.F);
                Check(target.Favorite, "F restores favorite");
                PressListKey(Key.PageDown);
                Check(files.SelectedIndex == files.Items.Count - 1, "PageDown stops at the last item");
                PressListKey(Key.PageUp);
                Check(files.SelectedIndex == 0, "PageUp stops at the first item");
                files.SelectedIndex = -1;
                PressListKey(Key.PageDown);
                Check(files.SelectedIndex == 0, "paging without selection starts at first row");
                PressListKey(Key.Down);
                PressListKey(Key.Up);
                Check(files.SelectedIndex == 0, "arrows follow paged selection");
                files.SelectedItem = target;
                var copied = new List<string>();
                typeof(MainWindow).GetField("copyText", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(w, (Action<string>)copied.Add);
                var copyMenu = Find<TextBlock>("ClipName").ContextMenu!;
                foreach (MenuItem command in copyMenu.Items) command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(copied.SequenceEqual([target.Path, target.FileName]), "preview menu copies full path or file name");
                var query = Find<TextBox>("Search");
                foreach (var key in new[] { Key.F, Key.PageUp, Key.PageDown, Key.R, Key.Space })
                {
                    var typed = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, key)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = query };
                    Call("Keys", query, typed);
                    Check(!typed.Handled && target.Favorite && files.SelectedItem == target, "search editor owns " + key);
                }
                var composition = new TextComposition(InputManager.Current, query, "");
                void Composition(RoutedEvent stage) => query.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = stage });
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "临时拼音";
                await Task.Delay(250);
                Check(files.Items.Count == 3, "composition text does not publish intermediate results");
                query.Text = "金属";
                Composition(TextCompositionManager.PreviewTextInputEvent);
                await Task.Delay(300);
                Check(files.Items.Count == 1 && files.Items.Contains(target), "IME completion applies final query");
                foreach (var key in new[] { Key.Escape, Key.Enter })
                {
                    Composition(TextCompositionManager.PreviewTextInputStartEvent);
                    query.Text = "two";
                    var leave = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, key)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = query };
                    Call("Keys", query, leave);
                    Check(leave.Handled && files.Items.OfType<Entry>().Single().Name == "two", $"unfinished composition flushes on {key}");
                    query.Text = "one";
                    Check(files.Items.OfType<Entry>().Single().Name == "one", $"ordinary text works after {key} without a final IME event");
                }
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "临时";
                query.Text = "two";
                Composition(TextCompositionManager.PreviewTextInputUpdateEvent);
                await Task.Delay(300);
                Check(files.Items.OfType<Entry>().Single().Name == "two", "empty IME update ends a cancelled preedit");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "one";
                files.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                await Task.Delay(300);
                Check(files.Items.OfType<Entry>().Single().Name == "one", "click outside search releases a composition without a focus event");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "two";
                query.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, query, files)
                    { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
                Check(files.Items.OfType<Entry>().Single().Name == "two", "losing search focus flushes the final editor text");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "临时";
                Call("ClearListFilters");
                query.Text = "two";
                Check(files.Items.OfType<Entry>().Single().Name == "two", "Ctrl+L reset releases an unfinished composition");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "stereo";
                await (Task)Call("SortFiles", files.Columns[2], false)!;
                Check(files.SelectedItem == target && files.Items.Count == 1 && files.Columns[2].SortDirection != null,
                    "sort flushes a pending IME query before ordering");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "通道：2 标签：金属";
                var imeEsc = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 1, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = query };
                typeof(KeyEventArgs).GetMethod("MarkImeProcessed", Private)!.Invoke(imeEsc, null);
                Call("Keys", query, imeEsc);
                await Task.Delay(300);
                Check(!imeEsc.Handled && files.Items.Count == 1 && files.SelectedItem == target &&
                    files.Columns[2].SortDirection == null, "IME owns processed Esc and releases mixed Chinese punctuation and digits");
                Composition(TextCompositionManager.PreviewTextInputStartEvent);
                query.Text = "通道：1";
                Call("WindowDeactivatedHook", w, EventArgs.Empty);
                await Task.Delay(300);
                Check(files.Items.Count == 2 && !files.Items.Contains(target), "window deactivation releases composition even without LostKeyboardFocus");
                foreach (string bad in new[] { "通道:0", "采样率:-1", "通道:two", "采样率:48k", "格式:." })
                {
                    query.Text = bad;
                    Check(files.Items.Count == 0, $"invalid technical filter does not match the fixture {bad}");
                }
                query.Text = $"格式：.WAV 通道:2 采样率:{target.Rate} 标签:金属";
                Check(files.Items.Count == 1 && files.SelectedItem == target, "technical fields combine with tags");
                Call("ShowListStats", w, new RoutedEventArgs());
                var summaryText = Find<TextBlock>("Status").Text;
                Check(summaryText.Contains("音效 1") && summaryText.Contains("收藏 1") && summaryText.Contains("未评分 1"), "list stats reflect filtered rows");
                favOnly.IsChecked = true; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                query.Text = $"格式:.wAv 通道:02 采样率:{target.Rate} 缺少:星级";
                await (Task)Call("SortFiles", files.Columns[4], false)!;
                Check(files.Items.Count == 1 && files.SelectedItem == target, "mixed-case extension, favorites, missing rating and numeric filters sort together");
                favOnly.IsChecked = false; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                query.Text = "格式:wa";
                Check(files.Items.Count == 0, "format requires exact extension");
                query.Text = "格式:wav";
                var allWav = files.ItemsSource;
                query.Text = "格式:wav 时长:>0";
                Check(ReferenceEquals(allWav, files.ItemsSource), "unchanged full-scope refinement shares its ItemsSource");
                query.Text = "通道:1";
                Check(files.Items.Count == 2 && !files.Items.Contains(target), "mono filter excludes stereo");
                query.Text = "缺少:星级 时长:>0 格式:wav";
                await (Task)Call("SortFiles", files.Columns[2], false)!;
                await (Task)Call("SortFiles", files.Columns[0], true)!;
                async Task WaitForSort()
                {
                    var field = typeof(MainWindow).GetField("sortJob", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    for (int i = 0; i < 100 && field.GetValue(w) != null; i++) await Task.Delay(10);
                }
                Call("Rate", target, 4);
                await WaitForSort();
                Check(files.Items.Cast<Entry>().Select(x => x.Name).SequenceEqual(["one", "two"]) &&
                    files.Columns[0].SortDirection != null && files.Columns[2].SortDirection != null, "rating out of an unrated search keeps multi-column order");
                Call("Rate", target, 0);
                await WaitForSort();
                Check(files.Items.Cast<Entry>().Last() == target, "clearing rating restores sorted membership");
                query.Text = "";
                files.SelectedItem = target;
                w.UpdateLayout();
                Check(files.Columns[3].GetCellContent(target) is DockPanel { ToolTip: string tip } && tip == target.TagTip &&
                    files.Columns[8].GetCellContent(target) is Stars { DataContext: Entry updated } && updated == target && updated.Rating == 0,
                    "rebound metadata tooltip and stars belong to the current item");
                CheckTextInheritance(files, target);
                var priorRows = new HashSet<DataGridRow>();
                bool reused = false;
                foreach (var term in new[] { "one", "", "stereo", "通道:1", "", "two", "" })
                {
                    query.Text = term;
                    w.UpdateLayout();
                    for (int i = 0; i < files.Items.Count; i++)
                    {
                        var row = (DataGridRow)files.ItemContainerGenerator.ContainerFromIndex(i)!;
                        reused |= !priorRows.Add(row);
                        var item = (Entry)files.Items[i];
                        CheckSoundText(files, item);
                        var nameCell = (ContentPresenter)files.Columns[0].GetCellContent(row)!;
                        var panel = (DockPanel)VisualTreeHelper.GetChild(nameCell, 0);
                        if (!ReferenceEquals(row.DataContext, item) || row.IsSelected != (files.SelectedItem == item) ||
                            ItemsControl.GetAlternationIndex(row) != i % 2 ||
                            row.Background != files.FindResource(row.IsSelected ? "Selected" : i % 2 == 0 ? "ListBg" : "Panel") ||
                            panel.ToolTip as string != item.Path || panel.Children.OfType<Heart>().Single().DataContext != item ||
                            panel.Children.OfType<TextBlock>().Last().Text != item.FileName ||
                            files.Columns[8].GetCellContent(row)?.DataContext != item ||
                            files.Columns[3].GetCellContent(row)?.ToolTip as string != item.TagTip ||
                            ((TextBlock)files.Columns[2].GetCellContent(row)!).Text != item.ChannelCount)
                            throw new Exception($"recycled row mismatch {term} {i} {item.Name}, alt={ItemsControl.GetAlternationIndex(row)}, color={row.Background}");
                    }
                }
                Check(reused, "recycled rows retain correct alternation, selection, names, hearts, stars, channel counts and tooltips");
                await CheckLargeNameSort(w, files);
                var stableSource = files.ItemsSource;
                var stableView = System.Windows.Data.CollectionViewSource.GetDefaultView(stableSource);
                var snapshots = new List<WeakReference>();
                for (int i = 0; i < 20; i++)
                {
                    Call("SetMinimum", 1);
                    w.UpdateLayout();
                    snapshots.Add(new(typeof(SoundGrid).GetProperty("Snapshot", Private)!.GetValue(files)));
                    Call("SetMinimum", 0);
                    w.UpdateLayout();
                    if (!ReferenceEquals(files.ItemsSource, stableSource) ||
                        !ReferenceEquals(System.Windows.Data.CollectionViewSource.GetDefaultView(files.ItemsSource), stableView))
                        throw new Exception("Grid binding replaced during star filtering");
                }
                await Task.Delay(100);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Check(snapshots.All(r => !r.IsAlive) && files.Items.Count == 3, "one view releases every retired rating result");
                files.SelectedItem = target;
                Call("ListMenuOpened", files, new RoutedEventArgs());
                Check(files.ContextMenu!.Items.OfType<MenuItem>().Last().Header as string == "取消收藏此音效", "context menu follows the recycled selection");
                query.Text = "时长:>0.001 时长：<100 文件名:stereo";
                Check(files.Items.Count == 1 && files.Items.Contains(target), "duration comparisons combine with field search");
                query.Text = "时长:<0";
                Check(files.Items.Count == 0, "strict duration bound");
                query.Text = "缺少:标签 缺少：备注";
                Check(files.Items.Count == 2 && !files.Items.Contains(target), "missing tags and note filter");
                query.Text = "缺少:星级";
                Check(files.Items.Contains(target), "unrated entry visible");
                Call("Rate", target, 3);
                Check(!files.Items.Contains(target), "rating removes entry from missing-star results");
                Call("Rate", target, 0);
                Check(files.Items.Contains(target), "removing rating restores missing-star match");
                favOnly.IsChecked = true; favOnly.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Call("SetMinimum", 5);
                Call("ClearListFilters");
                Check(query.Text == "" && files.Items.Count == 3 && !lib.FavoritesOnly && lib.LastFolder == Library.RealFolderKey(nested),
                    "clear filters keeps the browse folder and clears favorites, query and stars");
                query.Text = "stereo";
                Call("LocateFolder", "v:missing");
                Check(query.Text == "stereo" && files.Items.Count == 1, "stale shortcut leaves query and results intact");
                query.Text = "";
                files.SelectedItem = target;
                await Task.Delay(250);
                Shot("Metadata");

                // Context menu entries, quick access panel and locate-folder.
                Call("ListMenuOpened", files, new RoutedEventArgs());
                var listMenu = files.ContextMenu!;
                Check(listMenu.Items.Count == 5 && listMenu.Items[0] is MenuItem { Header: "添加到快速访问" } &&
                    listMenu.Items[1] is MenuItem { Header: "定位到文件夹" }, "sound list context menu offers quick access and locate folder");
                Call("MenuQuickAccess", files, new RoutedEventArgs());
                Check(Library.Load<Library>("library.json").QuickAccess.Contains(target.Path), "quick access entry is persisted");
                var quickList = Find<StackPanel>("QuickAccessList");
                var quickScroll = Find<ScrollViewer>("QuickAccessScroll");
                var quickButton = quickList.Children.OfType<Button>().FirstOrDefault(b => (b.Tag as string) == target.Path);
                Check(quickButton != null && quickButton.Content is StackPanel, "quick access item appears in the sidebar");
                var side = Find<DockPanel>("Side");
                Check(quickScroll.TranslatePoint(new Point(), side).Y < Find<System.Windows.Controls.Primitives.UniformGrid>("StarIndex").TranslatePoint(new Point(), side).Y,
                    "quick access panel sits above the star index");
                Click("QuickAccessToggle");
                Check(quickScroll.Visibility == Visibility.Collapsed && !Library.Load<Library>("library.json").QuickAccessOpen, "quick access panel collapses");
                Click("QuickAccessToggle");
                Check(quickScroll.Visibility == Visibility.Visible && Library.Load<Library>("library.json").QuickAccessOpen, "quick access panel expands again");
                Call("SelectFolderNode", Library.RealFolderKey(root));
                Check(files.Items.OfType<Entry>().Count() == 0 && files.Items.OfType<FolderRow>().Single().Name == "Subfolder",
                    "moving to root hides nested files and shows its child folder");
                quickButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(500);
                Check(files.SelectedItem is Entry jumped && jumped.Path == target.Path && Library.NormalizeFolderKey(Library.Load<Library>("library.json").LastFolder) == Library.RealFolderKey(nested),
                    "quick access jumps to the sound and its folder");
                files.SelectedItem = target;
                Call("MenuLocateFolder", files, new RoutedEventArgs());
                Check(launches.Count == 1 && launches[0].FileName == "explorer.exe" && launches[0].Arguments == $"/select,\"{target.Path}\"",
                    "locate on a sound opens file explorer with the file selected");
                Check(files.SelectedItem is Entry kept && kept.Path == target.Path && files.Items.OfType<Entry>().Count() == 3,
                    "locate in explorer leaves the list selection and view unchanged");
                launches.Clear();
                Call("RemoveQuickAccess", target.Path);
                Check(!Library.Load<Library>("library.json").QuickAccess.Contains(target.Path) && quickList.Children.OfType<Button>().All(b => (b.Tag as string) != target.Path),
                    "quick access entry can be removed");
                Call("AddQuickAccess", target.Path);

                // Index-only virtual folders: create, rename, drag-reparent, aggregate view, alias rename, delete.
                var virtualKey = (string)Call("CreateVirtualFolder", null!, "精选")!;
                var virtualNode = NodeByKey(virtualKey);
                Check(Library.Load<Library>("library.json").Folders.Any(v => v.Name == "精选") && !Directory.Exists(Path.Combine(root, "精选")) && virtualNode != null &&
                    virtualNode.Header is StackPanel vheader && vheader.Children.OfType<TextBlock>().Any(t => t.Text == "精选"),
                    "virtual folder is created in the index only and appears in the tree");
                Check((bool)Call("RenameFolder", virtualKey, "金属精选")!, "virtual folder rename succeeds");
                Check(Library.Load<Library>("library.json").Folders.Any(v => v.Name == "金属精选") && NodeByKey(virtualKey) != null, "virtual folder rename persists");
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var currentModel = Call("BuildFolderModel");
                    var shortcuts = lib.QuickAccess.ToArray();
                    var shortcutRows = quickList.Children.Cast<UIElement>().ToArray();
                    Call("RemoveQuickAccess", target.Path);
                    Call("AddQuickAccess", virtualKey);
                    Click("QuickAccessToggle");
                    Check(lib.QuickAccessOpen && lib.QuickAccess.SequenceEqual(shortcuts) && quickList.Children.Cast<UIElement>().SequenceEqual(shortcutRows) &&
                        Library.Load<Library>("library.json").QuickAccess.SequenceEqual(shortcuts), "locked shortcut edits preserve order, expansion and buttons");
                    var priorSelection = files.SelectedItem;
                    Check(!(bool)Call("RenameFolder", virtualKey, "未保存")! &&
                        !(bool)Call("RenameFolder", Library.RealFolderKey(nested), "未保存")! &&
                        !(bool)Call("TryMoveFolder", Library.RealFolderKey(nested), virtualKey)! &&
                        (string)Call("CreateVirtualFolder", null!, "未保存")! == "" &&
                        !(bool)Call("DeleteVirtualFolder", virtualKey)! &&
                        lib.Folders.Any(v => v.Name == "金属精选") && !lib.Folders.Any(v => v.Name == "未保存") &&
                        !lib.FolderNames.ContainsKey(nested) && !lib.FolderParents.ContainsKey(nested) &&
                        ReferenceEquals(Call("BuildFolderModel"), currentModel) && files.SelectedItem == priorSelection &&
                        Find<TextBlock>("Status").Text.Contains("保存设置失败"),
                        "locked folder edits leave aliases, hierarchy, selection and cached model intact");
                }
                Check((bool)Call("TryMoveFolder", Library.RealFolderKey(nested), virtualKey)!, "folder can be dropped into a virtual folder");
                var movedModel = Call("BuildFolderModel");
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Call("RestoreFolderPosition", Library.RealFolderKey(nested));
                    Check(lib.FolderParents[nested] == virtualKey && ReferenceEquals(movedModel, Call("BuildFolderModel")),
                        "failed restore keeps the redirected path and model");
                }
                Check(NodeByKey(Library.RealFolderKey(nested))?.Parent is TreeViewItem vparent && ReferenceEquals(vparent, NodeByKey(virtualKey)),
                    "dropped folder becomes a child of the virtual folder");
                Check(!(bool)Call("TryMoveFolder", virtualKey, Library.RealFolderKey(nested))!, "moving a folder under its own descendant is rejected");
                Call("SelectFolderNode", virtualKey);
                await Task.Delay(450);
                Check(files.Items.OfType<Entry>().Count() == 3 &&
                    files.Items.OfType<FolderRow>().Any(r => r.Key == Library.RealFolderKey(nested)) &&
                    Find<TextBlock>("Location").Text.Contains("金属精选"), "virtual folder gathers sounds filed under it and lists its child folder");
                await (Task)Call("SortFiles", files.Columns[4], false)!;
                Check(files.Items.Count == 4 && files.Items[0] is FolderRow, "sort pins child folders above sounds");
                var linkedFolderRow = files.Items.OfType<FolderRow>().Single(r => r.Key == Library.RealFolderKey(nested));
                files.SelectedItem = linkedFolderRow;
                w.UpdateLayout();
                CheckGridThemes(w, files, id => Call("ChangeTheme", id));
                CheckTemplateValues(files, linkedFolderRow);
                Call("ShowListStats", w, new RoutedEventArgs());
                Check(Find<TextBlock>("Status").Text.Contains("音效 3") &&
                    files.Columns[8].GetCellContent(linkedFolderRow) is Stars { ToolTip: null },
                    "folder rows are excluded from totals and have no rating tooltip");
                Call("CopyPath", files, new RoutedEventArgs());
                Check(copied.Count == 2, "folder selection cannot copy the last preview path");
                var locationText = Find<TextBlock>("Location");
                locationText.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = UIElement.MouseRightButtonUpEvent });
                var totalSeconds = files.Items.OfType<Entry>().Sum(x => x.Seconds);
                Check(copied.Count == 3 && copied.Last() == "音效数\t总时长（秒）\t收藏数\t未评分数\r\n" +
                    FormattableString.Invariant($"3\t{Math.Round(totalSeconds, 3):0.000}\t1\t3") &&
                    locationText.ToolTip!.ToString()!.Contains("Ctrl+Shift+I"), "right-click copies a two-line TSV summary excluding folder rows");
                Call("ListMenuOpened", files, new RoutedEventArgs());
                Check(folderMenu.Items[1] is MenuItem { Header: "定位到文件夹", Visibility: Visibility.Visible, IsEnabled: true },
                    "folder row in a virtual folder still offers locate");
                Call("MenuLocateFolder", files, new RoutedEventArgs());
                await Task.Delay(250);
                Check(launches.Count == 1 && launches[0].FileName == "explorer.exe" && launches[0].Arguments == $"\"{nested}\"" &&
                    NodeByKey(Library.RealFolderKey(nested)) is { IsSelected: false } &&
                    NodeByKey(virtualKey)!.IsSelected && files.Items.OfType<Entry>().Count() == 3 &&
                    Find<TextBlock>("Location").Text.Contains("金属精选"),
                    "locating a folder row opens file explorer without changing the in-app view");
                launches.Clear();
                Check((bool)Call("RenameFolder", linkedFolderRow.Key, "临时别名")!, "rename selected folder in a mixed sorted list");
                await WaitForSort();
                w.UpdateLayout();
                Check(files.SelectedItem is FolderRow { Name: "临时别名" } renamedChild && renamedChild.Key == linkedFolderRow.Key &&
                    files.SelectedItems.Count == 1 && files.SelectedIndex == 0 && files.Columns[4].SortDirection != null &&
                    view.Audio == null && !handle.IsEnabled, "alias refresh keeps the child selected without activating preview or export");
                Call("ClearFolderAlias", nested);
                await WaitForSort();
                Call("SelectFolderNode", virtualKey);
                await Task.Delay(400);
                Check(files.Items.OfType<Entry>().Count() == 3 &&
                    files.Items.OfType<FolderRow>().Any(r => r.Key == Library.RealFolderKey(nested)) &&
                    Find<TextBlock>("Location").Text.Contains("金属精选"), "virtual folder view restores after locating a child folder");
                Find<TextBox>("Search").Text = "stereo";
                Check(files.Items.OfType<FolderRow>().Count() == 0 && files.Items.OfType<Entry>().Count() == 1 &&
                    files.Items.OfType<Entry>().Single().Name == "stereo", "searching hides folder rows and keeps matching sounds");
                Find<TextBox>("Search").Text = "";
                Shot("Folders");
                Check((bool)Call("RenameFolder", Library.RealFolderKey(nested), "撞击层")!, "real folder display rename succeeds");
                Check(Library.Load<Library>("library.json").FolderNames[nested] == "撞击层" && Directory.Exists(nested) && Path.GetFileName(nested) == "Subfolder",
                    "real folder rename is only a display alias and leaves the disk untouched");
                Call("ClearFolderAlias", nested);
                Check(!Library.Load<Library>("library.json").FolderNames.ContainsKey(nested), "custom folder name can be cleared");
                Check((bool)Call("TryMoveFolder", Library.RealFolderKey(nested), Library.RealFolderKey(root))!, "folder can be moved back to its natural parent");
                Check(!files.Items.OfType<Entry>().Any(), "category membership cache invalidates when a folder moves out");
                Check(NodeByKey(Library.RealFolderKey(nested))?.Parent is TreeViewItem rparent && ReferenceEquals(rparent, NodeByKey(Library.RealFolderKey(root))),
                    "restored folder returns under the root folder");
                var parentKey = Library.RealFolderKey(root);
                var subKey = Library.RealFolderKey(nested);
                Check((bool)Call("TryMoveFolder", subKey, null)! && (bool)Call("TryMoveFolder", parentKey, subKey)!,
                    "a detached child can temporarily host its original parent");
                Call("RestoreFolderPosition", subKey);
                Check(lib.FolderParents[nested] == "" && lib.FolderParents[root] == subKey &&
                    Library.Load<Library>("library.json").FolderParents[nested] == "" && Find<TextBlock>("Status").Text.Contains("自己的子文件夹"),
                    "restore refuses a parent cycle without changing the saved hierarchy");
                Call("RestoreFolderPosition", parentKey);
                Call("RestoreFolderPosition", subKey);
                Check(!lib.FolderParents.ContainsKey(nested) && !lib.FolderParents.ContainsKey(root) &&
                    ((FolderModel)Call("BuildFolderModel")!).Parent[subKey] == parentKey, "restore succeeds after moving the parent out");
                Call("AddQuickAccess", virtualKey);
                var virtualQuick = quickList.Children.OfType<Button>().FirstOrDefault(b => (b.Tag as string) == virtualKey);
                var virtualQuickMenu = virtualQuick?.ContextMenu?.Items.OfType<MenuItem>().LastOrDefault();
                Check(virtualQuick != null && virtualQuickMenu is { Header: "定位文件夹", IsEnabled: false },
                    "virtual folder shortcut disables explorer locate");
                Call("ExploreFolderKey", virtualKey);
                Check(launches.Count == 0 && Find<TextBlock>("Status").Text.Contains("没有对应的磁盘目录"),
                    "virtual folder reports that it has no disk path");
                Call("RemoveQuickAccess", virtualKey);
                Call("AddQuickAccess", virtualKey);
                var childKey = (string)Call("CreateVirtualFolder", virtualKey, "子分类")!;
                var grandchild = (string)Call("CreateVirtualFolder", childKey, "下级")!;
                Call("AddQuickAccess", grandchild);
                Call("SelectFolderNode", childKey);
                Check((bool)Call("DeleteVirtualFolder", childKey)! && lib.LastFolder == virtualKey && NodeByKey(virtualKey)?.IsSelected == true &&
                    ((FolderModel)Call("BuildFolderModel")!).Parent[grandchild] == virtualKey &&
                    lib.Folders.Single(v => v.Id == grandchild[2..]).Parent == virtualKey && lib.QuickAccess.Contains(grandchild),
                    "deleting the browsed parent promotes its cloned child and preserves its shortcut");
                Call("DeleteVirtualFolder", grandchild);
                Check((bool)Call("DeleteVirtualFolder", virtualKey)!, "virtual folder deletion succeeds");
                Check(!lib.QuickAccess.Contains(virtualKey), "deleted category removes its shortcut");
                Check(NodeByKey(virtualKey) == null && Library.Load<Library>("library.json").Folders.All(v => v.Name != "金属精选"), "deleted virtual folder disappears");
                PickFolder(nested);
                await Task.Delay(450);

                query.Text = "文件名:stereo";
                var beforeRemoval = files.SelectedItem;
                var priorRoots = lib.Roots;
                var previousModel = Call("BuildFolderModel");
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await (Task)Call("ScanRoots", lib.Roots.Where(p => p != root).ToArray(), lib.LastFolder, false)!;
                    Check(ReferenceEquals(priorRoots, lib.Roots) && lib.LastFolder == Library.RealFolderKey(nested) &&
                        ReferenceEquals(Call("BuildFolderModel"), previousModel) && files.SelectedItem == beforeRemoval &&
                        Find<TextBlock>("Status").Text.Contains("保存设置失败"), "failed root removal keeps original folder, query, selection and model");
                    await (Task)Call("Rescan")!;
                    await Task.Delay(250);
                    Check(files.SelectedItem is Entry same && same.Path == target.Path && files.SelectedItem != beforeRemoval &&
                        Find<TextBlock>("Status").Text.Contains("保存设置失败"), "refresh updates catalog without hiding the save warning on preview load");
                }
                Check((bool)Call("SaveLibrary")! && !Find<TextBlock>("Status").Text.Contains("保存设置失败") &&
                    Library.Load<Library>("library.json").Roots.Contains(root), "retry clears warning without applying the failed root removal");
                var beforeRefresh = files.SelectedItem;
                var moved = Path.Combine(nested, "renamed.wav");
                File.Move(target.Path, moved);
                await (Task)Call("Rescan")!;
                Check(files.SelectedItem == null && view.Audio == null && !handle.IsEnabled && files.Items.Count == 0 &&
                    query.Text == "文件名:stereo" && !files.Items.Contains(beforeRefresh),
                    "refresh removes externally renamed preview and keeps query");
                File.Move(moved, target.Path);
                await (Task)Call("Rescan")!;
                Check(files.SelectedItem is Entry restored && restored.Path == target.Path && restored.Favorite &&
                    !ReferenceEquals(restored, target), "refresh restores path metadata on a new row identity");
                query.Text = "";
                await (Task)Call("SortFiles", files.Columns[0], false)!;
                var editNode = NodeByKey(Library.RealFolderKey(nested))!;
                Call("BeginRename", editNode);
                var editBox = ((StackPanel)editNode.Header).Children.OfType<TextBox>().Single();
                var editKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, Key.Space)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = editBox };
                Call("Keys", w, editKey);
                Check(!editKey.Handled, "inline rename owns spaces instead of toggling playback");
                editBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                Check(NodeByKey(Library.RealFolderKey(nested))!.Header is StackPanel renamed &&
                    renamed.Children.OfType<TextBlock>().Any(t => t.Text == "Subfolder"), "Escape restores the original folder label");
                PressListKey(Key.F2);
                var commitBox = ((StackPanel)NodeByKey(Library.RealFolderKey(nested))!.Header).Children.OfType<TextBox>().Single();
                commitBox.Text = "回车确认";
                commitBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                Check(lib.FolderNames[nested] == "回车确认", "F2 then Enter commits the folder alias");
                await WaitForSort();
                Check(files.Columns[0].SortDirection != null && files.SelectedItem is Entry afterRename && afterRename.Path == target.Path &&
                    files.Items.OfType<Entry>().Select(x => x.Name).SequenceEqual(["one", "stereo", "two"]),
                    "renaming the active folder preserves sort and selection");
                Call("ClearFolderAlias", nested);
                for (int i = 0; i < 50 && view.Audio == null; i++) await Task.Delay(50);
                await Task.Delay(150);
                Call("Play", false, 0.25d, false);
                await Task.Delay(60);
                Check(bus.IsPlaying(false), "waveform click starts preview playback");
                var startPosition = bus.Position(false)!.Value;
                var scratch = new float[4800];
                bus.Read(scratch, 0, scratch.Length);
                Check(bus.Position(false)!.Value > startPosition + .01, "playback advances from the clicked start position");
                await Task.Delay(60);
                var headField = typeof(WaveView).GetField("head", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var markField = typeof(WaveView).GetField("mark", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Check(Math.Abs((double)markField.GetValue(view)! - startPosition) < .002 &&
                    (double)headField.GetValue(view)! > startPosition + .01,
                    "white start marker stays fixed while the yellow playhead advances");
                var ownHandle = new WindowInteropHelper(w).Handle;
                Check(!(bool)Call("PauseForExternalApp", ownHandle)! && bus.IsPlaying(false),
                    "focus inside the same app does not isolate playback");
                var tray = FindWindow("Shell_TrayWnd", null);
                Check(tray != IntPtr.Zero, "taskbar window found for focus isolation test");
                var frozenBefore = bus.Position(false)!.Value;
                bool pausedByFocus = (bool)Call("PauseForExternalApp", tray)!;
                Check(pausedByFocus && bus.IsPaused(false) && !bus.IsPlaying(false) &&
                    Math.Abs(bus.Position(false)!.Value - frozenBefore) < 1e-9,
                    "switching to another app pauses playback in place");
                Call("Toggle", false);
                Check(bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - frozenBefore) < 1e-9,
                    "play resumes from the paused spot after returning");
                Call("ToggleStop", false);
                Check(!bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - startPosition) < .001,
                    "space stops playback back at the recorded start");
                await Task.Delay(90);
                var head = (double)headField.GetValue(view)!;
                var mark = (double)markField.GetValue(view)!;
                Check(Math.Abs(head - startPosition) < .002 && Math.Abs(mark - startPosition) < .002,
                    "stopped cursor stays visible at the recorded start");
                Call("ToggleStop", false);
                Check(bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - startPosition) < .001,
                    "space restarts from the recorded start position");
                bus.Read(scratch, 0, scratch.Length);
                var playhead = bus.Position(false)!.Value;
                Call("Toggle", false);
                Check(bus.IsPaused(false) && !bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - playhead) < 1e-9,
                    "pause key freezes the cursor in place");
                Call("Toggle", false);
                Check(bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - playhead) < 1e-9,
                    "pause key resumes from the frozen position");
                bus.Read(scratch, 0, scratch.Length);
                Check(bus.Position(false)!.Value > playhead, "resumed playback advances past the frozen position");
                Call("Toggle", false);
                Call("ToggleStop", false);
                Check(!bus.IsPaused(false) && !bus.IsPlaying(false) && Math.Abs(bus.Position(false)!.Value - startPosition) < .001,
                    "space stops a paused deck back at the recorded start");

                bool externalCover = WindowLayer.ForegroundFullscreen(new WindowInteropHelper(w).Handle, Environment.ProcessId, out _);
                Check(Library.Load<Library>("library.json").AlwaysOnTop && (w.Topmost || externalCover), "always-on-top starts enabled");
                Call("FlipTopmost");
                Check(!Library.Load<Library>("library.json").AlwaysOnTop && !w.Topmost,
                    "layout menu toggle disables always-on-top and persists");
                Call("FlipTopmost");
                Check(Library.Load<Library>("library.json").AlwaysOnTop && (w.Topmost || externalCover),
                    "layout menu toggle restores always-on-top");
                var yieldField = typeof(MainWindow).GetField("yieldTopmost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Call("YieldTopmostForExplorer");
                Check(!w.Topmost && (bool)yieldField.GetValue(w)!, "opening file explorer yields always-on-top so the located folder is visible");
                Call("CancelTopmostYield");
                await Task.Delay(80);
                Check(!(bool)yieldField.GetValue(w)! && (w.Topmost || externalCover), "always-on-top resumes after file explorer");
                w.Opacity = 0;
                double areaWidth = SystemParameters.WorkArea.Width, areaHeight = SystemParameters.WorkArea.Height;
                Call("SetWindowFraction", 1 / 3d);
                await Task.Delay(250);
                int third = MainWindow.PresetPercent(Math.Floor(areaWidth / 3));
                Check(Math.Abs(w.Width - Math.Floor(areaWidth / 3)) < 1 && Math.Abs(w.Height - areaHeight) < 1 &&
                    Math.Abs(w.Left - SystemParameters.WorkArea.Left) < 1 && Math.Abs(w.Top - SystemParameters.WorkArea.Top) < 1 &&
                    Math.Abs(Find<Grid>("Shell").LayoutTransform.Value.M11 - third / 100d) < .001 &&
                    Library.Load<Library>("library.json").UiPercent == third,
                    $"one-third preset sizes the window and scales the layout to {third}%");
                Call("SetWindowFraction", 1 / 4d);
                await Task.Delay(250);
                int quarter = MainWindow.PresetPercent(Math.Floor(areaWidth / 4));
                Check(Math.Abs(w.Width - Math.Floor(areaWidth / 4)) < 1 &&
                    Math.Abs(Find<Grid>("Shell").LayoutTransform.Value.M11 - quarter / 100d) < .001 &&
                    Library.Load<Library>("library.json").UiPercent == quarter,
                    $"one-quarter preset sizes the window and scales the layout to {quarter}%");
                typeof(MainWindow).GetField("halfShift", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(w, true);
                Call("HalfWindow", w, new RoutedEventArgs());
                await Task.Delay(250);
                Check(Math.Abs(w.Width - Math.Floor(areaWidth / 2)) < 1 &&
                    Math.Abs(w.Left - (SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width - w.Width)) < 1,
                    "shift-click half-screen button docks to the right edge");
                Call("HalfWindow", w, new RoutedEventArgs());
                await Task.Delay(250);
                Check(Math.Abs(w.Width - Math.Floor(areaWidth / 2)) < 1 &&
                    Math.Abs(w.Left - SystemParameters.WorkArea.Left) < 1,
                    "click half-screen button docks to the left edge");
                w.WindowState = WindowState.Normal;
                w.Opacity = 1;
                w.Left = -5000; w.Top = 0;
                Call("ApplyScale", 100);
                w.Width = 1707; w.Height = 1018;
                await Task.Delay(200);
                w.Width = 853; w.Height = 1018;
                Call("ApplyScale", 90);
                await Task.Delay(350);
                Shot("Third");
                w.Width = 640; w.Height = 1018;
                Call("ApplyScale", 70);
                await Task.Delay(350);
                Shot("Quarter");
                Call("ApplyScale", 100);
                w.Width = 1707; w.Height = 1018;
                await Task.Delay(150);

                // ---------- 窗口收纳：贴边、悬停拉出、自动收起、四方向 ----------
                lib.DockEnabledEdges = ["right", "left", "top", "bottom"];
                lib.DockEdge = "right";
                lib.DockAutoCollapse = true;
                lib.DockHoverExpand = true;
                lib.DockLeaveMs = 500;
                lib.DockHoverMs = 120;
                lib.DockAnimMs = 180;
                lib.DockUndockDistance = 48;
                lib.DockBarWidth = 28;
                lib.DockArmed = false;
                lib.DockCollapsed = false;
                lib.DockHotkey = null;
                lib.AlwaysOnTop = false;
                Call("ApplyDockPreferencesAfterEdit");
                w.WindowState = WindowState.Normal;
                w.Left = -5000; w.Top = 50; w.Width = 1600; w.Height = 1000;
                await Task.Delay(150);
                Check(Find<Button>("DockPin").ToolTip is string pinTip && pinTip.Contains("收纳"), "title bar exposes a dock pin button");

                var dockWork = new Rect(-5300, 0, 2000, 1100);
                double dcx = -4500, dcy = 500;
                long dnow = 10000;
                bool dbuttons = false, dblocked = false, dcovered = false;
                DockProbe.WorkArea = () => dockWork;
                DockProbe.Cursor = () => (dcx, dcy);
                DockProbe.Hit = (_, _) => Find<Border>("DockBar").Visibility == Visibility.Visible;
                DockProbe.Clock = () => dnow;
                DockProbe.ButtonsDown = () => dbuttons;
                DockProbe.Blocked = () => dblocked;
                DockProbe.Covered = () => dcovered;
                Call("SyncTopmost");
                Check(!w.Topmost, "dock test starts from a non-topmost window with the setting off");

                Call("DockToEdge", DockEdge.Right);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsing && lib.DockArmed && !lib.DockCollapsed &&
                    lib.DockEdge == "right", "dock command arms the window and starts the collapse animation");
                var shellHost = Find<Grid>("ShellHost");
                var dockBar = Find<Border>("DockBar");
                Check(shellHost.Visibility == Visibility.Visible && dockBar.Visibility == Visibility.Visible &&
                    Math.Abs(shellHost.TransformToAncestor(Find<Grid>("Root")).Transform(new Point(0, 0)).X) < 1,
                    "collapse animation prepares the shell overlay and edge bar");
                double dockStartWidth = w.Width;
                dnow += 90;
                Call("StepDockAnimation");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsing && w.Width < dockStartWidth - 100 && w.Width > 28 &&
                    shellHost.Opacity is > .18 and < 1 && dockBar.Opacity > .5,
                    $"collapse animation shrinks toward the edge with eased content fade (width {w.Width:0.#})");
                Shot("DockAnimating");
                Call("SyncTopmost");
                Check(w.Topmost || externalCover, "docking temporarily forces always-on-top even when the setting is off");
                dnow += 100;
                Call("StepDockAnimation");
                var dockExpandedRight = new Rect(dockWork.Right - 1600, 50, 1600, 1000);
                var dockBarRight = new Rect(dockWork.Right - 28, 50, 28, 1000);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Width == 28 && w.Height == 1000 &&
                    Math.Abs(w.Left - dockBarRight.X) < 0.01 && Math.Abs(w.Top - 50) < 0.01 && lib.DockCollapsed &&
                    shellHost.Visibility == Visibility.Collapsed && dockBar.Visibility == Visibility.Visible &&
                    Library.Load<Library>("library.json").DockCollapsed && Library.Load<Library>("library.json").DockArmed,
                    "collapse finishes as a 28px edge bar and persists the docked state");
                Shot("DockBar");
                Call("SaveSessionNow");
                var dockSession = Library.Load<Session>("UpdateBackup/session.json");
                Check(dockSession.Bounds.Length == 4 && Math.Abs(dockSession.Bounds[0] - dockExpandedRight.X) < 1 &&
                    Math.Abs(dockSession.Bounds[2] - 1600) < 1 && Math.Abs(dockSession.Bounds[3] - 1000) < 1 && !dockSession.Maximized,
                    "session snapshot keeps the expanded bounds while collapsed");

                // 悬停边条拉出
                int dockActivations = 0;
                void CountDockActivation(object? s, EventArgs e) => dockActivations++;
                w.Activated += CountDockActivation;
                dcx = dockBarRight.X + 14; dcy = 500;
                dnow += 10; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed, "hover waits before pulling the window out");
                dnow += 60; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed, "hover delay not elapsed keeps the bar parked");
                dnow += 70; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanding, "holding the pointer on the edge bar starts the expand animation");
                dnow += 90; Call("StepDockAnimation");
                Check(w.Width > 100 && w.Width < 1600, "expand animation grows the window out from the edge");
                dnow += 100; Call("StepDockAnimation");
                w.Activated -= CountDockActivation;
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded && Math.Abs(w.Left - dockExpandedRight.X) < 0.5 &&
                    w.Width == 1600 && w.Height == 1000 && Math.Abs(w.Top - 50) < 0.5 && !lib.DockCollapsed &&
                    shellHost.Visibility == Visibility.Visible && dockBar.Visibility == Visibility.Collapsed && w.MinWidth >= 700 &&
                    dockActivations == 0,
                    "hover expand restores the expanded window without stealing focus and resets the chrome");

                // 自动收起：延迟、菜单/鼠标/拖放锁定
                dcx = -100; dcy = 100;
                dnow += 10; Call("PollDock");
                dnow += 300; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "pointer outside shorter than the leave delay does not collapse");
                dblocked = true; dnow += 500; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "open menu or dialog blocks auto collapse");
                dblocked = false; dnow += 10; Call("PollDock");
                dbuttons = true; dnow += 600; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "held mouse button blocks auto collapse");
                dbuttons = false; dnow += 10; Call("PollDock");
                Call("LockDockDrag"); dnow += 600; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "active WAV drag locks the dock open");
                Call("UnlockDockDrag"); dnow += 10; Call("PollDock");
                dnow += 499; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "auto collapse fires only after the full leave delay");
                dnow += 1; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsing, "auto collapse starts after leaving the window for the delay");
                dnow += 180; Call("StepDockAnimation");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Width == 28, "auto collapse finishes into the edge bar");

                // 拖动＜阈值回弹，超过阈值取消收纳；取消后恢复置顶设置
                Call("ExpandDock", false);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanding, "expand can be started programmatically");
                dnow += 180; Call("StepDockAnimation");
                dcx = -4500; dcy = 500;
                Call("SyncTopmost");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded && (w.Topmost || externalCover),
                    "docked expanded window stays topmost with the setting off");
                dbuttons = true; w.Left = dockExpandedRight.X - 20; dnow += 10; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "small drag within the threshold keeps docking during the drag");
                dbuttons = false; dnow += 10; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded && Math.Abs(w.Left - dockExpandedRight.X) < 1,
                    "releasing a small drag snaps back flush to the edge");
                dbuttons = true; w.Left = dockExpandedRight.X - 60; dnow += 10; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.None && !lib.DockArmed && !lib.DockCollapsed &&
                    w.Left < dockExpandedRight.X - 50, "dragging the expanded window away cancels docking and keeps its position");
                dbuttons = false;
                Check(!w.Topmost, "cancelling docking restores the saved always-on-top preference");
                Check(!Library.Load<Library>("library.json").DockArmed, "cancelled docking is persisted");

                // 四个方向（即时动画）
                lib.DockAnimMs = 0;
                lib.DockEnabledEdges = ["right", "left", "top", "bottom"];
                w.Left = -5000; w.Top = 50; w.Width = 1600; w.Height = 1000;
                lib.AlwaysOnTop = false;
                Call("DockToEdge", DockEdge.Right);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Width == 28 && w.Height == 1000 &&
                    Math.Abs(w.Left - (dockWork.Right - 28)) < 0.01, "right dock with zero animation lands as a full-height bar");
                Check(w.Topmost || externalCover, "instant dock still applies temporary topmost");
                Call("DockToEdge", DockEdge.Left);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Width == 28 && w.Height == 1000 &&
                    Math.Abs(w.Left - dockWork.Left) < 0.01, "left dock lands as a bar on the left work-area edge");
                Call("DockToEdge", DockEdge.Top);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Height == 28 && w.Width == 1600 &&
                    Math.Abs(w.Top - dockWork.Top) < 0.01, "top dock lands as a bar on the top work-area edge");
                Call("DockToEdge", DockEdge.Bottom);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Height == 28 && w.Width == 1600 &&
                    Math.Abs(w.Top - (dockWork.Bottom - 28)) < 0.01, "bottom dock lands as a bar on the bottom work-area edge");
                Shot("DockBarHorizontal");
                lib.DockEnabledEdges = ["right"];
                Call("UpdateDockButton");
                Call("DockToEdge", DockEdge.Left);
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && Math.Abs(w.Top - (dockWork.Bottom - 28)) < 0.01 &&
                    Find<TextBlock>("Status").Text.Contains("未启用") && Find<TextBlock>("Status").Text.Contains("左边缘"),
                    "docking to a disabled direction is refused with a hint");
                // 收起状态吞掉快捷键
                var dockSource = PresentationSource.FromVisual(w);
                bool dockSwallowed = false;
                if (dockSource != null)
                {
                    var dockKeyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, dockSource, Environment.TickCount, Key.Space)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    Call("Keys", w, dockKeyArgs);
                    dockSwallowed = dockKeyArgs.Handled;
                }
                Check(dockSwallowed, "collapsed dock bar swallows keyboard shortcuts instead of acting invisibly");

                // 禁用悬停 / 禁用自动收起 / 手动收起
                lib.DockHoverExpand = false;
                lib.DockEnabledEdges = ["right", "left", "top", "bottom"];
                dcx = dockWork.Left + 80; dcy = dockWork.Bottom - 14;
                dnow += 10; Call("PollDock");
                dnow += 1000; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed, "hover expand can be disabled while the bar stays parked");
                lib.DockHoverExpand = true;
                dcx = -100; dcy = 100; dnow += 10; Call("PollDock");
                dcx = dockWork.Left + 80; dcy = dockWork.Bottom - 14;
                dnow += 10; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed, "hover countdown starts only after the pointer returns to the bar");
                dnow += 130; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded && Math.Abs(w.Height - 1000) < 1,
                    "re-entering the bar pulls the window out again");
                dcx = -100; dcy = 100; dnow += 10; Call("PollDock");
                lib.DockAutoCollapse = false;
                dnow += 5000; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "auto collapse can be turned off without affecting manual collapse");
                dcx = -4500; dcy = 500;
                Call("CollapseDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed, "manual collapse still works when auto collapse is off");
                lib.DockAutoCollapse = true;

                // 布局预设取消收纳
                w.Opacity = 0;
                Call("HalfWindow", w, new RoutedEventArgs());
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.None && !lib.DockArmed && !lib.DockCollapsed,
                    "layout presets cancel docking");
                w.WindowState = WindowState.Normal;
                w.Opacity = 1;
                Call("ApplyScale", 100);
                w.Left = -5000; w.Top = 50; w.Width = 1600; w.Height = 1000;

                // 启动恢复：先展开，宽限后鼠标不在窗口才收起
                lib.DockAnimMs = 180;
                lib.DockEnabledEdges = ["right"];
                lib.DockEdge = "right";
                lib.DockAutoCollapse = true;
                lib.DockHoverExpand = true;
                lib.DockArmed = true;
                lib.DockCollapsed = true;
                w.MinWidth = 740; w.MinHeight = 720;
                dnow += 1000;
                Call("RestoreDockOnStartup");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded && !lib.DockCollapsed &&
                    Math.Abs(w.Left - dockExpandedRight.X) < 0.5 && w.Width == 1600 && w.Top == 50 &&
                    Find<TextBlock>("Status").Text.Contains("鼠标离开后自动收起"),
                    "startup dock restore shows the expanded window first");
                dcx = -100; dcy = 100;
                dnow += 1000; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "startup grace keeps the restored window expanded while it settles");
                dnow += 3500; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Expanded, "startup restore begins the leave countdown after the grace period");
                dnow += 500; Call("PollDock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsing, "restored docked window collapses after the mouse stays away");
                dnow += 180; Call("StepDockAnimation");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.Collapsed && w.Width == 28 && w.Top == 50,
                    "restored dock settles as an edge bar");
                Call("Undock");
                Check((DockPhase)Call("get_CurrentDockPhase")! == DockPhase.None && !w.Topmost, "undock leaves the expanded window and restores z-order");

                DockProbe.WorkArea = null; DockProbe.Cursor = null; DockProbe.Hit = null; DockProbe.Clock = null;
                DockProbe.ButtonsDown = null; DockProbe.Blocked = null; DockProbe.Covered = null;
                lib.DockEnabledEdges = ["right"];
                lib.DockEdge = "right";
                lib.DockAutoCollapse = true;
                lib.DockHoverExpand = true;
                lib.DockLeaveMs = 500; lib.DockHoverMs = 120; lib.DockAnimMs = 180;
                lib.DockUndockDistance = 48; lib.DockBarWidth = 28;
                lib.DockArmed = false; lib.DockCollapsed = false; lib.DockHotkey = null;
                lib.AlwaysOnTop = true;
                lib.Save();
                Call("ApplyDockPreferencesAfterEdit");
                Call("SyncTopmost");
                w.WindowState = WindowState.Normal;
                w.Left = -5000; w.Top = 50; w.Width = 1600; w.Height = 1000;
                Call("ApplyScale", 100);
                await Task.Delay(80);

                // 窗口收纳设置窗口
                bool dockDialogDefaults = false, dockDialogBlocked = false, dockDialogSaved = false, dockDialogDone = false;
                Exception? dockDialogError = null;
                T? Tagged<T>(DependencyObject parent, string tag) where T : FrameworkElement
                {
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    {
                        var child = VisualTreeHelper.GetChild(parent, i);
                        if (child is T match && match.Tag as string == tag) return match;
                        var nested = Tagged<T>(child, tag);
                        if (nested != null) return nested;
                    }
                    return null;
                }
                int dockDialogTries = 0;
                var dockDialogTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                dockDialogTimer.Tick += (_, _) =>
                {
                    if (dockDialogDone) { dockDialogTimer.Stop(); return; }
                    var dlg = app.Windows.OfType<Window>().FirstOrDefault(x => x != w && x.Title == "窗口收纳设置");
                    if (dlg == null) { if (++dockDialogTries > 40) dockDialogTimer.Stop(); return; }
                    try
                    {
                        dlg.UpdateLayout();
                        var shot = new RenderTargetBitmap((int)dlg.ActualWidth, (int)dlg.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        shot.Render(dlg);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(shot));
                        using (var output = File.Create("DockSettings.png")) enc.Save(output);
                        var edgeRight = Tagged<CheckBox>(dlg, "dock-edge-right");
                        var edgeLeft = Tagged<CheckBox>(dlg, "dock-edge-left");
                        var leaveBox = Tagged<TextBox>(dlg, "dock-leave-ms");
                        var hoverBox = Tagged<TextBox>(dlg, "dock-hover-ms");
                        var animBox = Tagged<TextBox>(dlg, "dock-anim-ms");
                        var undockBox = Tagged<TextBox>(dlg, "dock-undock-px");
                        var barBox = Tagged<TextBox>(dlg, "dock-bar-px");
                        var autoBox = Tagged<CheckBox>(dlg, "dock-auto-collapse");
                        var hoverCheck = Tagged<CheckBox>(dlg, "dock-hover-expand");
                        var saveBtn = Tagged<Button>(dlg, "dock-save");
                        dockDialogDefaults = edgeRight?.IsChecked == true && edgeLeft?.IsChecked == false &&
                            leaveBox?.Text == "500" && hoverBox?.Text == "120" && animBox?.Text == "180" &&
                            undockBox?.Text == "48" && barBox?.Text == "28" && autoBox?.IsChecked == true &&
                            hoverCheck?.IsChecked == true && dlg.ActualWidth >= 700 && dlg.ActualHeight >= 600;
                        if (saveBtn == null || edgeRight == null || edgeLeft == null) { dlg.Close(); return; }
                        edgeRight.IsChecked = false;
                        saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        dockDialogBlocked = dlg.IsVisible;
                        edgeRight.IsChecked = true;
                        edgeLeft.IsChecked = true;
                        if (leaveBox != null) leaveBox.Text = "700";
                        if (hoverBox != null) hoverBox.Text = "90";
                        if (animBox != null) animBox.Text = "140";
                        if (undockBox != null) undockBox.Text = "60";
                        if (barBox != null) barBox.Text = "34";
                        if (autoBox != null) autoBox.IsChecked = false;
                        saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var savedDock = Library.Load<Library>("library.json");
                        dockDialogSaved = !dlg.IsVisible && savedDock.DockEnabledEdges.SequenceEqual(["left", "right"]) &&
                            savedDock.DockLeaveMs == 700 && savedDock.DockHoverMs == 90 && savedDock.DockAnimMs == 140 &&
                            savedDock.DockUndockDistance == 60 && savedDock.DockBarWidth == 34 && !savedDock.DockAutoCollapse &&
                            savedDock.DockHoverExpand && savedDock.DockHotkey == null && !savedDock.DockArmed;
                        dockDialogDone = true;
                    }
                    catch (Exception ex) { dockDialogError = ex; }
                    finally
                    {
                        dockDialogTimer.Stop();
                        if (dlg.IsVisible) dlg.Close();
                    }
                };
                dockDialogTimer.Start();
                Call("ShowDockSettings");
                if (dockDialogError != null) throw new Exception("dock settings dialog failed", dockDialogError);
                Check(dockDialogDefaults, "dock settings dialog opens with documented defaults");
                Check(dockDialogBlocked, "dock settings refuses to save with no enabled direction");
                Check(dockDialogSaved && dockDialogDone, "dock settings save directions, timings, flags and bar width to disk");
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    DuringDialog(w, w.Close, "保存工作区失败", d => d.Close());
                    Check(w.IsLoaded && w.IsVisible && Find<TextBlock>("Status").Text.Contains("保存工作区失败"),
                        "failed close warns before teardown and permits returning to work");
                }
                Check((bool)Call("SaveSessionNow")!, "session save retries after lock is released");
                using (var job = new CancellationTokenSource())
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var exportField = typeof(MainWindow).GetField("exportJob", Private)!;
                    exportField.SetValue(w, job);
                    w.Close();
                    w.Close();
                    Check(job.IsCancellationRequested && w.IsVisible, "repeated close cancels export before teardown");
                    DuringDialog(w, () =>
                    {
                        Call("EndExport");
                        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    }, "保存工作区失败", d => d.Close());
                    Check(w.IsVisible && !(bool)typeof(MainWindow).GetField("closeAfterExport", Private)!.GetValue(w)!,
                        "returning from failed export close consumes the deferred request");
                    exportField.SetValue(w, job);
                    Call("EndExport");
                }
                await Task.Delay(80);
                Check(w.IsVisible, "another export does not replay a cancelled close");
                var sessionFile = Path.Combine(home, "UpdateBackup", "session.json");
                int launchesForUpdate = 0;
                using (File.Open(sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool warned = false;
                    try { await (Task)Call("RestartForUpdate", (Action)(() => launchesForUpdate++))!; }
                    catch (IOException ex) { warned = ex.Message.Contains("已取消更新"); }
                    Check(warned && launchesForUpdate == 0 && w.IsVisible, "failed update backup stops before installer and allows retry");
                }
                using (var job = new CancellationTokenSource())
                {
                    var field = typeof(MainWindow).GetField("exportJob", Private)!;
                    field.SetValue(w, job);
                    bool blocked = false;
                    try { await (Task)Call("RestartForUpdate", (Action)(() => launchesForUpdate++))!; }
                    catch (InvalidOperationException) { blocked = true; }
                    finally { field.SetValue(w, null); }
                    Check(blocked && launchesForUpdate == 0 && !job.IsCancellationRequested, "restart refuses an active export without cancelling it");
                }
                bool installerFailed = false;
                try { await (Task)Call("RestartForUpdate", (Action)(() => throw new IOException("test installer")))!; }
                catch (IOException ex) { installerFailed = ex.Message == "test installer"; }
                Check(installerFailed && w.IsVisible && !(bool)typeof(MainWindow).GetField("preparingRestart", Private)!.GetValue(w)!,
                    "installer failure releases the restart guard for retry");
                lib.DockAnimMs = 800;
                DockProbe.WorkArea = () => dockWork;
                try { Call("DockToEdge", DockEdge.Right); }
                finally { DockProbe.WorkArea = null; }
                var animation = (System.Windows.Threading.DispatcherTimer)typeof(MainWindow).GetField("dockAnimTimer", Private)!.GetValue(w)!;
                Check(animation.IsEnabled, "real dock animation timer active before restart");
                var marker = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                using var readyToExit = new ManualResetEventSlim();
                // Keep pumping long enough to verify the real Closed path.
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var restart = (Task)Call("RestartForUpdate", (Action)(() =>
                {
                    if (!readyToExit.Wait(5000)) throw new TimeoutException();
                    launchesForUpdate++;
                    File.SetLastWriteTimeUtc(sessionFile, marker);
                }))!;
                bool duplicateBlocked = false;
                try { await (Task)Call("RestartForUpdate", (Action)(() => launchesForUpdate++))!; }
                catch (InvalidOperationException) { duplicateBlocked = true; }
                Check(duplicateBlocked && launchesForUpdate == 0, "duplicate restart cannot launch or release the active backup guard");
                w.Close();
                Check(w.IsVisible, "manual close cannot race update backup or launch");
                readyToExit.Set();
                await restart;
                Check(!animation.IsEnabled && Library.Load<Session>("UpdateBackup/session.json").Bounds[2] == 1600,
                    "exit during dock motion stops timer and saves expanded width");
                Check(!w.IsVisible && launchesForUpdate == 1 && File.GetLastWriteTimeUtc(sessionFile) == marker,
                    "update handshake exits with one committed session and no second write");
            }
            catch (Exception e) { error = e; }
            finally
            {
                if (w.IsVisible) w.Close();
                if (app.ShutdownMode == ShutdownMode.OnExplicitShutdown) app.Shutdown();
            }
        };
        app.Run(w);
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
