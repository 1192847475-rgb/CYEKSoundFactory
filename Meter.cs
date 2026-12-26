using System.Windows;
using System.Windows.Media;

namespace CYEKSoundFactory;

// BS.1770 K weighting at the monitor's fixed 48 kHz. Meter before listen gain.
public sealed class LevelMeter
{
    public const int Window = 19200;
    readonly double[] power = new double[Window];
    readonly Section[] shelf = [Shelf(), Shelf()], highPass = [Rlb(), Rlb()];
    static Section Shelf() => new(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, .73248077421585);
    static Section Rlb() => new(1, -2, 1, -1.99004745483398, .99007225036621);
    int cursor;
    double sum, peak;
    public void Add(double left, double right)
    {
        peak = Math.Max(peak, Math.Max(Math.Abs(left), Math.Abs(right)));
        double l = highPass[0].Process(shelf[0].Process(left));
        double r = highPass[1].Process(shelf[1].Process(right));
        double energy = l * l + r * r;
        sum += energy - power[cursor];
        power[cursor] = energy;
        if (++cursor == Window) cursor = 0;
    }
    public (double Lufs, double Peak) Read()
    {
        double db = peak < 1e-6 ? double.NegativeInfinity : 20 * Math.Log10(peak);
        peak = 0;
        return (sum < 1e-8 ? double.NegativeInfinity : -.691 + 10 * Math.Log10(sum / Window), db);
    }
}

public sealed class MeterView : FrameworkElement
{
    double loudness = double.NegativeInfinity, peak = double.NegativeInfinity;
    public void Display((double Lufs, double Peak) values)
    {
        double next = Math.Max(values.Peak, peak - .85);
        if (next < -75) next = double.NegativeInfinity;
        if (loudness == values.Lufs && peak == next) return;
        loudness = values.Lufs; peak = next; InvalidateVisual();
    }
    static readonly Brush Track = Themes.Ink("Track"), Red = Themes.Ink("MeterRed");
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        void Row(string label, double value, double y, double warn)
        {
            Paint.Text(dc, this, label, 0, y - 8, Paint.Dim, 12);
            double width = ActualWidth - 112;
            int bars = (int)(width / 5);
            for (int i = 0; i < bars; i++)
            {
                double threshold = -60 + 60.0 * (i + 1) / bars;
                Brush ink = threshold > value ? Track : threshold >= (warn == 0 ? 0 : -9) ? Red : threshold > (warn == 0 ? -8 : -18) ? Themes.Ink("Warning") : Themes.Ink("MeterOk");
                dc.DrawRectangle(ink, null, new Rect(54 + i * 5, y - 3, 3.6, 6));
            }
            Paint.Text(dc, this, double.IsNegativeInfinity(value) ? "−∞" : value.ToString("0.0"), ActualWidth - 27, y - 8, value >= warn ? Red : Paint.White, 12, true);
        }
        Row("LUFS-M", loudness, ActualHeight / 2 - 8, -9);
        Row("ds", peak, ActualHeight / 2 + 8, 0);
    }
}
