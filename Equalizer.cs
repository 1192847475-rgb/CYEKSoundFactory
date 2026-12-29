using System.Numerics;

namespace CYEKSoundFactory;

public enum EqChannel { Stereo, Left, Right, Mid, Side }
public enum EqShape { Bell, LowShelf, HighShelf, Notch, BandPass, LowCut, HighCut }
public record Cut(bool Enabled, double Hz, int Slope, double Q = .71, EqChannel Channel = EqChannel.Stereo);
public sealed record EqBand(EqShape Shape, double Hz, double Gain = 0, double Q = 1,
    EqChannel Channel = EqChannel.Stereo, bool Enabled = true, int Slope = 12)
{
    public bool IsCut => Shape is EqShape.LowCut or EqShape.HighCut;
    public bool HasGain => Shape is EqShape.Bell or EqShape.LowShelf or EqShape.HighShelf;
    public bool HasQ => !IsCut || Slope != 6;
    public string Label => Shape switch
    {
        EqShape.LowCut => "低切",
        EqShape.HighCut => "高切",
        EqShape.LowShelf => "低架",
        EqShape.HighShelf => "高架",
        EqShape.Notch => "陷波",
        EqShape.BandPass => "带通",
        _ => "钟形"
    };
    public static EqBand From(Cut c, bool low) => new(low ? EqShape.LowCut : EqShape.HighCut,
        c.Hz, 0, c.Q, c.Channel, c.Enabled, c.Slope);
}

public record Equalizer(Cut Low, Cut High)
{
    public static Equalizer Flat => new(new(false, 80, 24), new(false, 12000, 12));
    public static double Limit(int rate) => Math.Min(20000, .47 * rate);

    // Copy on edit. Render workers and undo snapshots keep their original arrays.
    public EqBand[] Bands { get; init; } = [];
    public const int MaxBands = 24;
    public bool Active => Low.Enabled || High.Enabled || Bands.Any(b => b.Enabled);
    public EqBand[] Points() => [EqBand.From(Low, true), EqBand.From(High, false), .. Bands];

    public Section[] Design(int rate) => Points().SelectMany(b => DesignBand(b, rate)).ToArray();

    public static Section[] DesignBand(EqBand band, int rate)
    {
        if (!band.Enabled) return [];
        if (band.IsCut) return DesignCut(new(true, band.Hz, band.Slope, band.Q), band.Shape == EqShape.LowCut, rate);
        if (band.HasGain && band.Gain == 0) return [];

        // Normalized biquads. The shelf Q controls the transition/resonance.
        double w = 2 * Math.PI * Math.Clamp(band.Hz, 20, Limit(rate)) / rate;
        double c = Math.Cos(w), alpha = Math.Sin(w) / (2 * band.Q);
        double a = Math.Pow(10, band.Gain / 40), t = 2 * Math.Sqrt(a) * alpha;
        double p = a + 1, m = a - 1;
        static Section Biquad(double b0, double b1, double b2, double a0, double a1, double a2) =>
            new(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
        return [band.Shape switch
        {
            EqShape.Bell => Biquad(1 + alpha*a, -2*c, 1 - alpha*a, 1 + alpha/a, -2*c, 1 - alpha/a),
            EqShape.Notch => Biquad(1, -2*c, 1, 1 + alpha, -2*c, 1 - alpha),
            EqShape.BandPass => Biquad(alpha, 0, -alpha, 1 + alpha, -2*c, 1 - alpha),
            EqShape.LowShelf => Biquad(a*(p-m*c+t), 2*a*(m-p*c), a*(p-m*c-t),
                p+m*c+t, -2*(m+p*c), p+m*c-t),
            EqShape.HighShelf => Biquad(a*(p+m*c+t), -2*a*(m+p*c), a*(p+m*c-t),
                p-m*c+t, 2*(m-p*c), p-m*c-t),
            _ => throw new ArgumentOutOfRangeException(nameof(band))
        }];
    }

    // Bilinear-transform Butterworth sections. The plot evaluates these same coefficients.
    static Section[] DesignCut(Cut cut, bool highPass, int rate)
    {
        List<Section> sections = [];
        int order = cut.Slope / 6;
        double k = Math.Tan(Math.PI * Math.Min(cut.Hz, Limit(rate)) / rate);
        if (order == 1)
        {
            double gain = (highPass ? 1 : k) / (1 + k);
            sections.Add(new(gain, highPass ? -gain : gain, 0, (k - 1) / (1 + k), 0));
        }
        for (int i = 0; i < order / 2; i++)
        {
            double q = .5 / Math.Cos(Math.PI * (2 * i + 1) / (2 * order));
            if (i == order / 2 - 1) q *= cut.Q / .71;
            double norm = 1 / (1 + k / q + k * k);
            double b = (highPass ? 1 : k * k) * norm;
            sections.Add(new(b, (highPass ? -2 : 2) * b, b, 2 * (k * k - 1) * norm, (1 - k / q + k * k) * norm));
        }

        return sections.ToArray();
    }

    // Apply stereo and per-ear processing first, then transform once into Mid/Side.
    public void Process(float[] samples, int channels, int rate, CancellationToken cancel)
    {
        var points = Points();
        Section[] Chain(EqChannel route) => points
            .Where(b => b.Channel == EqChannel.Stereo || b.Channel == route)
            .SelectMany(b => DesignBand(b, rate)).ToArray();
        Section[] Isolated(EqChannel route) => points.Where(b => b.Channel == route)
            .SelectMany(b => DesignBand(b, rate)).ToArray();
        static double Run(Section[] filters, double x)
        {
            foreach (var f in filters) x = f.Process(x);
            return x;
        }

        if (channels == 1)
        {
            var mono = Chain(EqChannel.Mid);
            for (int i = 0; i < samples.Length; i++)
            {
                if ((i & 8191) == 0) cancel.ThrowIfCancellationRequested();
                samples[i] = (float)Run(mono, samples[i]);
            }
            return;
        }
        if (channels != 2) throw new NotSupportedException("EQ 仅支持单声道与立体声。");
        var left = Chain(EqChannel.Left);
        var right = Chain(EqChannel.Right);
        var mid = Isolated(EqChannel.Mid);
        var side = Isolated(EqChannel.Side);
        bool ms = mid.Length + side.Length > 0;
        for (int i = 0; i < samples.Length; i += 2)
        {
            if ((i & 16383) == 0) cancel.ThrowIfCancellationRequested();
            double l = Run(left, samples[i]), r = Run(right, samples[i + 1]);
            if (ms)
            {
                double center = Run(mid, (l + r) * .5);
                double width = Run(side, (l - r) * .5);
                l = center + width;
                r = center - width;
            }
            samples[i] = (float)l;
            samples[i + 1] = (float)r;
        }
    }

    // Same z^-1 evaluation as Section.Magnitude, with the unit phasor and its square
    // computed once per call; the plot samples this per pixel while dragging.
    public static double Response(Section[] sections, int rate, double hz)
    {
        double w = 2 * Math.PI * hz / rate;
        double c1 = Math.Cos(w), s1 = -Math.Sin(w);
        double c2 = c1 * c1 - s1 * s1, s2 = 2 * c1 * s1;
        double db = 0;
        foreach (var s in sections)
            db += s.LogMagnitude(c1, s1, c2, s2);
        return db;
    }
}

public sealed class Section(double b0, double b1, double b2, double a1, double a2)
{
    double x, y;
    public double Process(double sample)
    {
        double output = b0 * sample + x;
        x = b1 * sample - a1 * output + y;
        y = b2 * sample - a2 * output;
        return output;
    }
    public double Magnitude(Complex z) => ((b0 + b1 * z + b2 * z * z) / (1 + a1 * z + a2 * z * z)).Magnitude;
    public double LogMagnitude(double c1, double s1, double c2, double s2)
    {
        double nr = b0 + b1 * c1 + b2 * c2, ni = b1 * s1 + b2 * s2;
        double dr = 1 + a1 * c1 + a2 * c2, di = a1 * s1 + a2 * s2;
        double power = (nr * nr + ni * ni) / (dr * dr + di * di);
        return 10 * Math.Log10(Math.Max(1e-20, power));
    }
}
