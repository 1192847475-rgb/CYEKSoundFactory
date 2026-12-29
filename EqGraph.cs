using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

public class EqGraph : FrameworkElement
{
    public bool Mini { get; set; }
    public bool Expanded { get; set; }
    public bool Mono { get; set; }
    int rate = 48000;
    EqBand[] points = Equalizer.Flat.Points();
    int selected, hover = -1;
    int dragging = -1;
    Point down;
    EqBand? initial;
    public event Action<int>? Selected;
    public event Action<int, EqBand>? Changed;
    public event Action? Committed;
    public event Action<double, double>? Added;
    public event Action<int>? Menu;
    public event Action<int>? Removed;

    public void Display(Equalizer value, int sampleRate, int index = 0)
    {
        points = value.Points();
        if (hover >= points.Length) hover = -1;
        if (dragging >= points.Length) ReleaseMouseCapture();
        rate = sampleRate;
        selected = Math.Clamp(index, 0, points.Length - 1);
        InvalidateVisual();
    }

    // Brush with its own opacity, so translucent paints never need a PushOpacity layer.
    static Brush Fade(Brush brush, double opacity)
    {
        var fade = brush.Clone();
        fade.Opacity = opacity;
        fade.Freeze();
        return fade;
    }

    double Max => Equalizer.Limit(rate);
    double Left => Mini ? 3 : Expanded ? 46 : 26;
    double Top => Mini ? 5 : Expanded ? 35 : 10;
    double Bottom => ActualHeight - (Mini ? 5 : Expanded ? 33 : 21);
    double WidthX => Math.Max(1, ActualWidth - 2 * Left);
    double Hz(double x) => 20 * Math.Pow(Max / 20, Math.Clamp((x - Left) / WidthX, 0, 1));
    double X(double hz) => Left + WidthX * Math.Log(Math.Clamp(hz, 20, Max) / 20) / Math.Log(Max / 20);
    double Y(double db) => Top + (18 - Math.Clamp(db, -18, 18)) / 36 * (Bottom - Top);
    double Db(double y) => Math.Clamp(Math.Round(18 - 36 * (y - Top) / (Bottom - Top), 1), -18, 18);
    Point Node(EqBand b) => new(X(b.Hz), Y(b.HasGain ? b.Gain : 0));
    internal static SolidColorBrush Ink(EqChannel c) => Themes.Ink(c switch
    {
        EqChannel.Mid => "EqMid",
        EqChannel.Side => "EqSide",
        EqChannel.Left => "EqLeft",
        EqChannel.Right => "MeterRed",
        _ => "EqStereo"
    });

    // Analyze a bounded set of windows across the sample. Measure channels separately
    // so an out-of-phase stereo recording cannot disappear in a mono summation.
    sealed record Spectrum(int Rate, double[] Bins)
    {
        const int Size = 4096;
        public static Spectrum Analyze(Clip clip)
        {
            var bins = new double[Size / 2];
            var block = new NAudio.Dsp.Complex[Size];
            int windows = Math.Clamp((int)Math.Ceiling(clip.Frames / (Size * .5)), 1, 10);
            for (int w = 0; w < windows; w++)
            {
                int start = (int)((long)w * Math.Max(0, clip.Frames - Size) / Math.Max(1, windows - 1));
                int count = Math.Min(Size, clip.Frames - start);
                for (int c = 0; c < clip.Channels; c++)
                {
                    Array.Clear(block);
                    for (int i = 0; i < count; i++)
                        block[i].X = clip.Data[(start + i) * clip.Channels + c] *
                            (float)(.5 - .5 * Math.Cos(Math.Tau * i / count));
                    NAudio.Dsp.FastFourierTransform.FFT(true, 12, block);
                    for (int i = 0; i < bins.Length; i++)
                    {
                        var v = block[i];
                        bins[i] = Math.Max(bins[i], v.X * v.X + v.Y * v.Y);
                    }
                }
            }
            for (int i = 0; i < bins.Length; i++)
                bins[i] = 10 * Math.Log10(Math.Max(1e-12, bins[i] * 16));
            return new(clip.Rate, bins);
        }

        public double Value(double from, double to)
        {
            int low = (int)Math.Round(from * Size / Rate);
            int high = Math.Min(Bins.Length - 1, (int)Math.Round(to * Size / Rate));
            double peak = -90;
            for (int i = low; i <= high; i++) peak = Math.Max(peak, Bins[i]);
            return Math.Min(0, peak);
        }
    }

    Spectrum? before, after;
    Clip? previousInput, previousResult;
    int spectrumVersion;
    public async void ShowSpectrum(Clip? input, Clip? result)
    {
        if (previousInput == input && previousResult == result) return;
        int version = ++spectrumVersion;
        if (input != previousInput) before = null;
        if (result != previousResult) after = null;
        previousInput = input;
        previousResult = result;
        InvalidateVisual();
        if (input == null) return;
        var pre = before ?? await Task.Run(() => Spectrum.Analyze(input));
        if (version != spectrumVersion) return;
        before = pre;
        var post = result == null ? null : input == result ? pre : await Task.Run(() => Spectrum.Analyze(result));
        if (version != spectrumVersion) return;
        after = post;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualHeight < 36 || ActualWidth < 45) return;
        dc.DrawRoundedRectangle(Paint.Bg, null, new Rect(RenderSize), 5, 5);
        int n = (int)Math.Ceiling(WidthX);
        var grid = new Pen(Paint.Line, 1);
        var zeroGrid = new Pen(Themes.Ink("Outline"), 1);
        foreach (int db in Expanded ? new[] { -18, -15, -12, -9, -6, -3, 0, 3, 6, 9, 12, 15, 18 } : new[] { -12, 0, 12 })
        {
            dc.DrawLine(db == 0 ? zeroGrid : grid, new(Left, Y(db)), new(Left + WidthX, Y(db)));
            if (!Mini) Paint.Text(dc, this, db.ToString("+0;-0;0"), Left / 2, Y(db) - 7, Paint.Dim, Expanded ? 12 : 10, true);
        }
        // Faded pens instead of per-line opacity layers: each PushOpacity forces
        // WPF to allocate an offscreen surface for the whole graph.
        var majorGrid = new Pen(Fade(Paint.Line, .9), 1);
        var minorGrid = new Pen(Fade(Paint.Line, .35), 1);
        foreach (int f in new[] { 20, 30, 40, 50, 60, 70, 80, 90, 100, 150, 200, 300, 400, 500, 600, 700, 800, 900, 1000, 1500, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000, 15000, 20000 })
        {
            if (f > Max) continue;
            bool major = f is 20 or 50 or 100 or 200 or 500 or 1000 or 2000 or 5000 or 10000 or 20000;
            if (!major && !Expanded) continue;
            dc.DrawLine(major ? majorGrid : minorGrid, new(X(f), Top), new(X(f), Bottom));
            if (!Mini && major && (WidthX > 420 || f is 20 or 100 or 500 or 2000 or 10000))
                Paint.Text(dc, this, f < 1000 ? $"{f}" : $"{f / 1000}k", X(f), Bottom + 4, Paint.Dim, Expanded ? 13 : 11, true);
        }
        void DrawPath(Func<double, double> height, double baseline, Brush ink, double fillOpacity, double strokeOpacity, double thickness)
        {
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(new(Left, baseline), true, false);
                for (int i = 0; i <= n; i++)
                {
                    double x = Left + WidthX * i / n;
                    g.LineTo(new(x, height(x)), i > 0, false);
                }
                g.LineTo(new(Left + WidthX, baseline), false, false);
            }
            path.Freeze();
            dc.DrawGeometry(fillOpacity > 0 ? Fade(ink, fillOpacity) : null, new Pen(Fade(ink, strokeOpacity), thickness), path);
        }
        void SpectrumTrace(Spectrum? s, Brush brush)
        {
            if (s == null) return;
            DrawPath(x => Top - s.Value(Hz(x - .5), Hz(x + .5)) / 90 * (Bottom - Top), Bottom, brush, .28 * .42, .42, 1);
        }
        SpectrumTrace(before, Paint.Dim);
        SpectrumTrace(after, Themes.Ink("PreviewInk"));
        if (Expanded && before != null)
        {
            for (int i = 0; i <= 6; i++)
                Paint.Text(dc, this, (-15 * i).ToString(), ActualWidth - Left / 2, Top + i * (Bottom - Top) / 6 - 7, Paint.Dim, 11, true);
            Paint.Text(dc, this, "dBFS", ActualWidth - Left / 2, 9, Paint.Dim, 11, true);
        }

        // Stereo stages affect every trace. Separate LR and MS traces show each
        // stage's transfer independently, without summing unrelated channels.
        var active = points.Where(b => b.Enabled).ToArray();
        var routes = active.Select(b => b.Channel).Where(c => c != EqChannel.Stereo).Distinct().ToList();
        var current = points[selected];
        if (routes.Count == 0 || current.Channel == EqChannel.Stereo || active.Any(b => b.Channel == EqChannel.Stereo))
            routes.Add(EqChannel.Stereo);
        if (!Mini && current.Enabled)
        {
            var one = Equalizer.DesignBand(current, rate);
            var ink = Ink(current.Channel);
            DrawPath(x => Y(Equalizer.Response(one, rate, Hz(x))), current.IsCut ? Bottom : Y(0), ink, .33 * .65, .65, 1);
        }
        double legend = Left;
        foreach (var route in routes.OrderBy(c => c == current.Channel))
        {
            bool focus = route == current.Channel;
            var filters = active.Where(b => b.Channel == EqChannel.Stereo || b.Channel == route)
                .SelectMany(b => Equalizer.DesignBand(b, rate)).ToArray();
            var ink = Ink(route);
            double layer = focus ? 1 : .74;
            DrawPath(x => Y(Equalizer.Response(filters, rate, Hz(x))), Y(0), ink, (focus ? .09 : .035) * layer, layer, focus ? 2.3 : 1.5);
            if (Expanded)
            {
                dc.DrawLine(new Pen(ink, 2.5), new(legend, 16), new(legend + 16, 16));
                Paint.Text(dc, this, Mono ? "Mono" : route.ToString(), legend + 23, 8, ink, 13);
                legend += 85;
            }
        }
        if (Expanded && before != null)
        {
            Paint.Text(dc, this, "输入", ActualWidth - 155, 8, Paint.Dim, 12);
            Paint.Text(dc, this, "加工后", ActualWidth - 103, 8, Themes.Ink("PreviewInk"), 12);
        }
        if (Mini) return;
        foreach (int i in Enumerable.Range(0, points.Length).OrderBy(i => i == selected))
        {
            var b = points[i];
            var point = Node(b);
            var ink = Ink(b.Channel);
            double r = Expanded ? 8 : 5;
            if (i == selected || i == hover)
            {
                dc.DrawEllipse(Fade(ink, .18), null, point, r + 7, r + 7);
                dc.DrawEllipse(Paint.Bg, new Pen(ink, 1.3), point, r + 3, r + 3);
            }
            dc.DrawEllipse(b.Enabled ? ink : Paint.Bg, new Pen(ink, 1.7), point, r, r);
            if (Expanded && b.Enabled)
                Paint.Text(dc, this, (i + 1).ToString(), point.X, point.Y - 7, Themes.Contrast(ink.Color, Colors.Black) >= 4.5 ? Brushes.Black : Brushes.White, 11, true);
        }
        if (Expanded || hover >= 0 || dragging >= 0)
        {
            var b = points[hover >= 0 && hover < points.Length && dragging < 0 ? hover : selected];
            var pt = Node(b);
            string gain = b.HasGain ? $"  {b.Gain:+0.0;-0.0;0} dB" : b.IsCut ? $"  {b.Slope} dB/oct" : "";
            string label = $"{b.Hz:0} Hz{gain}" + (b.HasQ ? $"  Q {b.Q:0.00}" : "") + (Mono ? "  Mono" : $"  {b.Channel}");
            double w = label.Length * 7.2 + 18;
            double x = Math.Clamp(pt.X - w / 2, 0, Math.Max(0, ActualWidth - w));
            double y = pt.Y < Top + 40 ? pt.Y + 15 : pt.Y - 41;
            dc.DrawRoundedRectangle(Themes.Ink("Panel"), new Pen(Ink(b.Channel), 1), new(x, y, w, 25), 5, 5);
            Paint.Text(dc, this, label, x + w / 2, y + 5, Paint.White, 12, true);
        }
    }

    int Hit(Point p)
    {
        int best = -1;
        double distance = Expanded ? 16 : 11;
        for (int i = 0; i < points.Length; i++)
        {
            double d = (p - Node(points[i])).Length;
            if (d < distance || (d == distance && i == selected)) { best = i; distance = d; }
        }
        return best;
    }

    void Pick(int index)
    {
        selected = index;
        Selected?.Invoke(index);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Mini) return;
        Focus();
        down = e.GetPosition(this);
        int i = Hit(down);
        if (i < 0)
        {
            if (e.ClickCount == 2) Insert(down);
            return;
        }
        Pick(i);
        initial = points[i];
        dragging = i;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Mini) return;
        var p = e.GetPosition(this);
        int hit = Hit(p);
        if (hover != hit)
        {
            hover = hit;
            Cursor = hit < 0 ? Cursors.Cross : points[hit].HasGain ? Cursors.SizeAll : Cursors.SizeWE;
            InvalidateVisual();
        }
        if (dragging < 0 || dragging >= points.Length || !IsMouseCaptured || initial == null) return;
        Vector delta = p - down;
        if (delta.Length < 1 && points[dragging] == initial) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) delta *= .15;
        var pos = Node(initial) + delta;
        var band = points[dragging];
        Changed?.Invoke(dragging, band with
        {
            Enabled = true,
            Hz = Math.Round(Hz(pos.X)),
            Gain = band.HasGain ? Db(pos.Y) : 0
        });
    }

    protected override void OnMouseLeave(MouseEventArgs e) { hover = -1; InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (dragging < 0) return;
        dragging = -1;
        initial = null;
        Committed?.Invoke();
    }

    void Insert(Point p) => Added?.Invoke(Math.Round(Hz(p.X)), Db(p.Y));
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (Mini || IsMouseCaptured) return;
        Focus();
        RightClickAt(e.GetPosition(this));
        e.Handled = true;
    }

    void RightClickAt(Point p)
    {
        int i = Hit(p);
        if (i < 0) Insert(p);
        else { Pick(i); Menu?.Invoke(i); }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Mini) return;
        int hit = Hit(e.GetPosition(this));
        int i = dragging >= 0 ? dragging : hit >= 0 ? hit : selected;
        Pick(i);
        var b = points[i];
        e.Handled = true;
        if (!b.HasQ || e.Delta == 0) return;
        double steps = e.Delta / 120d;
        double q = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            ? b.Q + Math.Sign(steps) * .01 : b.Q * Math.Pow(1.12, steps);
        q = Math.Round(Math.Clamp(q, .25, b.IsCut ? 12 : 30), 2);
        if (q == b.Q) return;
        Changed?.Invoke(i, b with { Q = q, Enabled = true });
        if (dragging < 0) Committed?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Delete && !IsMouseCaptured) { Removed?.Invoke(selected); e.Handled = true; }
    }
}
