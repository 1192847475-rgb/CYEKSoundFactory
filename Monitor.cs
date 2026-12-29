using NAudio.Wave;
using NAudio.Wave.SampleProviders;
namespace CYEKSoundFactory;

// Two independent transports, with one exclusive route to the sound card.
// The callback never mixes the two sources. Switching pauses the previous deck.
public sealed class Monitor(bool offline = false) : ISampleProvider, IDisposable
{
    // 36 ms total (12 ms per buffer) was below the Windows timer quantum, so the
    // feeder thread woke late and starved waveOut under UI or DSP load. 50 ms
    // buffers keep enough queued audio to absorb scheduling jitter and GC pauses.
    public const int OutputLatencyMs = 200;
    public const int OutputBuffers = 4;

    public sealed class Deck
    {
        public volatile bool Loop;
        public volatile float Volume = .25119f;
        internal Clip? Audio;
        internal double Pos, Begin, End, Anchor;
        internal bool Paused;
        internal void Clear() { Audio = null; Pos = Begin = End = Anchor = 0; Paused = false; }
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    WaveOutEvent? device;
    readonly object gate = new();
    readonly Deck preview = new(), factory = new();
    Deck? active;
    LevelMeter levels = new();
    public (double Lufs, double Peak) Levels { get { lock (gate) return levels.Read(); } }
    public Deck this[bool rack] => rack ? factory : preview;
    public bool IsPlaying(bool rack) { lock (gate) return active == this[rack]; }
    public bool IsPaused(bool rack) { lock (gate) return this[rack].Paused; }
    public double? Position(bool rack)
    {
        lock (gate)
        {
            var deck = this[rack];
            return deck.Audio == null ? null : deck.Pos / deck.Audio.Frames;
        }
    }
    // Recorded playback start position (white marker): stays put while the
    // playhead advances, and is restored when playback stops.
    public double? Anchor(bool rack)
    {
        lock (gate)
        {
            var deck = this[rack];
            return deck.Audio == null ? null : deck.Anchor / deck.Audio.Frames;
        }
    }
    // Pause only when this deck owns the output; used when another app takes focus.
    public bool PauseIfPlaying(bool rack)
    {
        lock (gate)
        {
            var deck = this[rack];
            if (active != deck) return false;
            active = null;
            deck.Paused = true;
            return true;
        }
    }

    // seek starts playback at that point and records it as the deck's anchor:
    // stopping returns there, so Space replays from the same spot (REAPER-style
    // edit cursor). keepAnchor keeps the existing anchor for pauses, rerenders
    // and resumes.
    public void Start(Clip clip, bool rack, bool loop, double a, double b, double? seek = null, bool keepAnchor = false)
    {
        if (clip.Channels is not (1 or 2) || clip.Rate <= 0 || clip.Frames == 0)
            throw new ArgumentException("音频数据无效", nameof(clip));
        if (!offline && device == null)
        {
            var player = new WaveOutEvent { DesiredLatency = OutputLatencyMs, NumberOfBuffers = OutputBuffers };
            try
            {
                player.Init(new SampleToWaveProvider16(this));
                player.Play();
                device = player;
            }
            catch { player.Dispose(); throw; }
        }
        lock (gate)
        {
            var d = this[rack];
            // Anchors are frame offsets. A new rate or stretch changes the
            // number of frames but should keep the same point on the waveform.
            if (keepAnchor && d.Audio is { } previous && previous.Frames != clip.Frames)
                d.Anchor = d.Anchor / previous.Frames * clip.Frames;
            d.Audio = clip;
            d.Loop = loop;
            d.Paused = false;
            Place(d, clip, a, b, seek, keepAnchor);
            if (active != d)
            {
                if (active != null) active.Paused = true;
                levels = new LevelMeter();
            }
            active = d;
        }
    }

    public void Pause(bool rack) { lock (gate) { var d = this[rack]; if (active == d) { active = null; d.Paused = true; } } }
    // Stop keeps the clip loaded and rewinds to the anchor so the cursor stays visible.
    public void Stop(bool rack)
    {
        lock (gate)
        {
            var d = this[rack];
            if (active == d) active = null;
            d.Paused = false;
            d.Pos = d.Anchor;
        }
    }
    // Clear drops the clip and the recorded position, e.g. when switching samples.
    public void Clear(bool rack)
    {
        lock (gate)
        {
            var d = this[rack];
            if (active == d) active = null;
            d.Clear();
        }
    }
    static void Place(Deck d, Clip clip, double a, double b, double? seek, bool keepAnchor)
    {
        if (!(a >= 0 && a < b && b <= 1)) { a = 0; b = 1; }
        d.Begin = Math.Clamp(Math.Round(a * clip.Frames), 0, clip.Frames - 1);
        d.End = Math.Clamp(Math.Round(b * clip.Frames), d.Begin + 1, clip.Frames);
        double target = seek is double s ? s * clip.Frames : d.Begin;
        d.Pos = !double.IsFinite(target) || target < d.Begin || target >= d.End ? d.Begin : target;
        if (!keepAnchor || d.Anchor < d.Begin || d.Anchor >= d.End) d.Anchor = d.Pos;
    }
    public void SelectionChanged(bool rack, double a, double b)
    {
        lock (gate)
        {
            var d = this[rack];
            if (d.Audio is { } clip) Place(d, clip, a, b, d.Pos / clip.Frames, true);
        }
    }
    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        lock (gate)
        {
            if (active is not { } d || d.Audio is not { } clip)
            {
                for (int i = 0; i < count; i += 2) levels.Add(0, 0);
                return count;
            }
            int ch = clip.Channels;
            for (int i = offset; i + 1 < offset + count; i += 2)
            {
                if (d.Pos >= d.End)
                {
                    if (!d.Loop) { active = null; d.Paused = false; d.Pos = d.Anchor; for (int j = i; j < offset + count; j += 2) levels.Add(0, 0); break; }
                    d.Pos = d.Begin + (d.Pos - d.End) % (d.End - d.Begin);
                }
                int frame = (int)d.Pos;
                int next = Math.Min(frame + 1, (int)d.End - 1);
                float frac = (float)(d.Pos - frame);
                for (int c = 0; c < 2; c++)
                {
                    float y = clip.Data[frame * ch + c % ch];
                    buffer[i + c] = (y + frac * (clip.Data[next * ch + c % ch] - y));
                }
                levels.Add(buffer[i], buffer[i + 1]);
                buffer[i] *= d.Volume; buffer[i + 1] *= d.Volume;
                d.Pos += clip.Rate / 48000.0;
            }
        }
        return count;
    }
    public void Dispose() { Clear(false); Clear(true); device?.Dispose(); }
}
