using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

public record Cut(bool Enabled, double Hz, int Slope, double Q = .71);
public record Equalizer(Cut Low, Cut High)
{
    public static Equalizer Flat => new(new(false, 80, 24), new(false, 12000, 12));
    public static double Limit(int rate) => Math.Min(20000, .47 * rate);

    // Bilinear-transform Butterworth sections. The plot evaluates these same coefficients.
    public Section[] Design(int rate)
    {
        List<Section> sections = [];
        void Add(Cut cut, bool highPass)
        {
            if (!cut.Enabled) return;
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
        }
        Add(Low, true); Add(High, false);
        return sections.ToArray();
    }

    public static double Response(Section[] sections, int rate, double hz)
    {
        Complex z = Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / rate);
        double db = 0;
        foreach (var s in sections)
            db += 20 * Math.Log10(Math.Max(1e-10, s.Magnitude(z)));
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
}

public class EqGraph : FrameworkElement
{
    public bool Mini { get; set; }
    Equalizer eq = Equalizer.Flat;
    int rate = 48000;
    bool low;
    public event Action<bool, double>? Moved;
    public event Action? Committed;
    public void Display(Equalizer value, int sampleRate)
    {
        eq = value; rate = sampleRate; InvalidateVisual();
    }
    double MarginX => Mini ? 4 : 23;
    double Max => Equalizer.Limit(rate);
    double WidthX => Math.Max(1, ActualWidth - 2 * MarginX);
    double Hz(double x) => 20 * Math.Pow(Max / 20, Math.Clamp((x - MarginX) / WidthX, 0, 1));
    double X(double hz) => MarginX + WidthX * Math.Log(Math.Min(hz, Max) / 20) / Math.Log(Max / 20);
    double Y(double db) => 8 + (12 - Math.Clamp(db, -48, 12)) / 60 * (ActualHeight - (Mini ? 16 : 32));
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualHeight < 36 || ActualWidth < 45) return;
        dc.DrawRoundedRectangle(Paint.Bg, null, new Rect(RenderSize), 5, 5);
        var sections = eq.Design(rate);
        var grid = new Pen(Paint.Line, 1);
        foreach (int db in new[] { 0, -12, -24, -36, -48 })
        {
            dc.DrawLine(grid, new(MarginX, Y(db)), new(ActualWidth - MarginX, Y(db)));
            if (!Mini) Paint.Text(dc, this, db.ToString(), 2, Y(db) - 6, Paint.Dim, 10);
        }
        foreach (int f in new[] { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 })
        {
            if (f > Max) continue;
            dc.DrawLine(grid, new(X(f), 8), new(X(f), Y(-48)));
            if (!Mini && (WidthX > 420 || f is 20 or 100 or 500 or 2000 or 10000))
                Paint.Text(dc, this, f < 1000 ? $"{f}" : $"{f / 1000}k", X(f), ActualHeight - 18, Paint.Dim, 11, true);
        }
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new(MarginX, Y(-48)), true, false);
            for (int j = 0; j <= WidthX; j++)
            {
                var x = MarginX + j;
                g.LineTo(new(x, Y(Equalizer.Response(sections, rate, Hz(x)))), j > 0, false);
            }
            g.LineTo(new(ActualWidth - MarginX, Y(-48)), false, false);
        }
        dc.DrawGeometry(Themes.Ink("PreviewFill"), new Pen(Themes.Ink("PreviewInk"), 2), line);
        foreach (var cut in new[] { eq.Low, eq.High })
        {
            double x = X(cut.Hz), y = Y(Equalizer.Response(sections, rate, Hz(x)));
            var color = cut == eq.Low ? Themes.Ink("PreviewInk") : Themes.Ink("RackInk");
            dc.DrawEllipse(cut.Enabled ? color : Paint.Bg, new Pen(color, 1.6), new(x, y), Mini ? 3 : 5.5, Mini ? 3 : 5.5);
        }
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Mini) return;
        double x = e.GetPosition(this).X;
        low = Math.Abs(X(eq.Low.Hz) - x) < Math.Abs(X(eq.High.Hz) - x);
        CaptureMouse(); MoveCut(x);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) MoveCut(e.GetPosition(this).X); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        Committed?.Invoke();
    }
    void MoveCut(double x)
    {
        double hz = low ? Math.Min(Hz(x), eq.High.Hz / 1.05) : Math.Max(Hz(x), eq.Low.Hz * 1.05);
        Moved?.Invoke(low, Math.Clamp(Math.Round(hz), 20, Max));
    }
}
