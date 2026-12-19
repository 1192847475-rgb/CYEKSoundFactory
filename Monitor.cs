using NAudio.Wave;
using NAudio.Wave.SampleProviders;
namespace CYEKSoundFactory;

// Two independent transports, with one exclusive route to the sound card.
// The callback never mixes the two sources. Switching pauses the previous deck.
public sealed class Monitor(bool offline = false) : ISampleProvider, IDisposable
{
    public sealed class Deck
    {
        public volatile bool Loop;
        public volatile float Volume = .25119f;
        internal Clip? Audio;
        internal double Pos, Begin, End;
        internal void Clear() { Audio = null; Pos = Begin = End = 0; }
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
    public double? Position(bool rack)
    {
        lock (gate)
        {
            var deck = this[rack];
            return deck.Audio == null ? null : deck.Pos / deck.Audio.Frames;
        }
    }

    public void Start(Clip clip, bool rack, bool loop, double a, double b, double? seek = null)
    {
        if (!offline && device == null)
        {
            var player = new WaveOutEvent { DesiredLatency = 36, NumberOfBuffers = 3 };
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
            d.Audio = clip;
            d.Loop = loop;
            SetBounds(d, clip, a, b, seek);
            if (active != d) levels = new LevelMeter();
            active = d;
        }
    }

    public void Pause(bool rack) { lock (gate) { if (active == this[rack]) active = null; } }
    public void Stop(bool rack)
    {
        lock (gate)
        {
            if (active == this[rack]) active = null;
            this[rack].Clear();
        }
    }
    static void SetBounds(Deck d, Clip clip, double a, double b, double? seek)
    {
        d.Begin = Math.Clamp(Math.Round(a * clip.Frames), 0, clip.Frames - 1);
        d.End = Math.Clamp(Math.Round(b * clip.Frames), d.Begin + 1, clip.Frames);
        double target = seek * clip.Frames ?? d.Begin;
        d.Pos = target < d.Begin || target >= d.End ? d.Begin : target;
    }
    public void SelectionChanged(bool rack, double a, double b)
    {
        lock (gate)
        {
            var d = this[rack];
            if (active == d && d.Audio is { } clip)
                SetBounds(d, clip, a, b, d.Pos / clip.Frames);
            else d.Clear();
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
            for (int i = offset; i < offset + count; i += 2)
            {
                if (d.Pos >= d.End)
                {
                    if (!d.Loop) { active = null; d.Clear(); for (int j = i; j < offset + count; j += 2) levels.Add(0, 0); break; }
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
    public void Dispose() { Stop(false); Stop(true); device?.Dispose(); }
}
