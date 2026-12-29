using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CYEKSoundFactory;

static class Paint
{
    public static Brush Mint => Themes.Ink("AccentInk");
    public static Brush Amber => Themes.Ink("Warning");
    public static Brush Dim => Themes.Ink("Dim");
    public static Brush Line => Themes.Ink("GridInk");
    public static Brush Bg => Themes.Ink("Plot");
    public static Brush White => Themes.Ink("TextInk");
    public static void Text(DrawingContext dc, Visual owner, string text, double x, double y, Brush brush, double size = 11, bool centered = false)
    {
        var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Consolas, Microsoft YaHei UI"), size, brush, VisualTreeHelper.GetDpi(owner).PixelsPerDip);
        dc.DrawText(t, new Point(x - (centered ? t.Width / 2 : 0), y));
    }
}

public class WaveView : FrameworkElement
{
    public bool Factory { get; set; }
    public Clip? Audio { get; private set; }
    public double A { get; private set; }
    public double B { get; private set; } = 1;
    public bool Selected => A > 0 || B < 1;
    public event Action? Changed, Released, DragOut;
    public event Action<double>? Seek;
    double head = -1, start, span = 1, anchor, downX, mark = -1;
    bool export, selecting;
    // The waveform is rasterised once per size/zoom and then blitted for every
    // cursor or selection frame, so playhead updates no longer replay hundreds of lines.
    ImageSource? cached;
    Size cachedSize;
    internal void RefreshStyle() { cached = null; InvalidateVisual(); }
    public void Set(Clip? clip, bool reset = true)
    {
        Audio = clip; cached = null;
        if (reset) Reset();
        InvalidateVisual();
    }
    public void Reset()
    {
        A = start = 0; B = span = 1; cached = null; InvalidateVisual(); Changed?.Invoke();
    }
    public void SelectRegion(double a, double b)
    {
        if (!double.IsFinite(a) || !double.IsFinite(b) || a < 0 || b > 1 || b <= a) throw new ArgumentOutOfRangeException(nameof(a));
        A = a; B = b;
        if (a < start || b > start + span) { start = 0; span = 1; cached = null; }
        InvalidateVisual(); Changed?.Invoke();
    }
    public void CursorAt(double p) { if (head != p) { head = p; InvalidateVisual(); } }
    // White line = recorded playback start (selection anchor), yellow line = playhead.
    public void ShowCursors(double playhead, double startMark)
    {
        if (head == playhead && mark == startMark) return;
        head = playhead; mark = startMark; InvalidateVisual();
    }
    double X(double f) => (f - start) * ActualWidth / span;
    double Fraction(double x) => Math.Clamp(start + x / ActualWidth * span, 0, 1);
    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 2 || h < 20) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawRectangle(Paint.Bg, null, new Rect(RenderSize));
        var accent = Themes.Ink(Factory ? "RackInk" : "PreviewInk");
        if (Audio is { } clip)
        {
            if (cached == null || cachedSize != RenderSize)
            {
                cachedSize = RenderSize;
                var drawing = new DrawingGroup();
                using (var g = drawing.Open())
                {
                    double height = (h - 16) / clip.Channels;
                    int div = Math.Max(2, (int)(w / 82));
                    var line = new Pen(Themes.Snapshot("GridInk"), .7);
                    if (Themes.Current.Id == "paper") line.DashStyle = DashStyles.Dash;
                    line.Freeze();
                    for (int i = 0; i <= div; i++)
                    {
                        double x = w * i / div;
                        g.DrawLine(line, new(x, 0), new(x, h - 15));
                        if (i < div) Paint.Text(g, this, ((start + span * i / div) * clip.Seconds).ToString("0.000") + "s", x + 4, h - 15, Paint.Dim, 10);
                    }
                    var peaks = WavePeaks.For(clip);
                    // The bitmap is rebuilt on theme changes. A frozen snapshot
                    // avoids registering a mutable pen with every sample line.
                    var pen = new Pen(Themes.Snapshot(Factory ? "RackInk" : "PreviewInk"), 1.1);
                    pen.Freeze();
                    for (int c = 0; c < clip.Channels; c++)
                    {
                        double cy = (c + .5) * height;
                        g.DrawLine(line, new(0, cy), new(w, cy));
                        for (int x = 0; x < w; x++)
                        {
                            int lo = (int)(Fraction(x) * clip.Frames), hi = Math.Min(clip.Frames, Math.Max(lo + 1, (int)(Fraction(x + 1) * clip.Frames)));
                            var (min, max) = WavePeaks.Range(clip, peaks, c, lo, hi);
                            g.DrawLine(pen, new(x, cy - Math.Min(1, max) * height * .48 - .35), new(x, cy - Math.Max(-1, min) * height * .48 + .35));
                        }
                    }
                }
                // Keep the shared theme brushes mutable (freezing the group would freeze them).
                var dpi = VisualTreeHelper.GetDpi(this);
                var image = new RenderTargetBitmap(
                    Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX)),
                    Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY)),
                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                var visual = new DrawingVisual();
                using (var vg = visual.RenderOpen()) vg.DrawDrawing(drawing);
                image.Render(visual);
                image.Freeze();
                cached = image;
            }
            dc.DrawImage(cached, new Rect(RenderSize));
            if (Selected)
            {
                double a = X(A), b = X(B);
                dc.DrawRectangle(Themes.Ink("Mask"), null, new(0, 0, Math.Max(0, a), h - 16));
                dc.DrawRectangle(Themes.Ink("Mask"), null, new(b, 0, Math.Max(0, w - b), h - 16));
                dc.DrawRectangle(Themes.Ink(Factory ? "RackFill" : "PreviewFill"), new Pen(accent, 1), new(a, 0, b - a, h - 16));
                foreach (double p in new[] { a, b }) dc.DrawRectangle(accent, null, new(p - 2, 0, 4, 10));
            }
            if (mark >= 0) dc.DrawLine(new Pen(Paint.White, 1.4), new(X(mark), 0), new(X(mark), h - 16));
            if (head >= 0 && (mark < 0 || Math.Abs(head - mark) > 1e-6))
                dc.DrawLine(new Pen(Themes.Ink("CursorInk"), 1.7), new(X(head), 0), new(X(head), h - 16));
        }
        else Paint.Text(dc, this, "选择一个音效以预览", w / 2, h / 2 - 9, Paint.Dim, 13, true);
        dc.Pop();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Audio == null) return;
        double x = e.GetPosition(this).X;
        double before = Fraction(x);
        span = Math.Clamp(span * (e.Delta > 0 ? .7 : 1 / .7), .001, 1);
        start = Math.Clamp(before - span * x / ActualWidth, 0, 1 - span);
        cached = null; InvalidateVisual(); e.Handled = true;
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) { Reset(); Released?.Invoke(); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Audio == null) return;
        downX = e.GetPosition(this).X; anchor = Fraction(downX);
        bool inside = Selected && anchor > A && anchor < B;
        export = inside && Keyboard.Modifiers == ModifierKeys.None && Math.Min(Math.Abs(downX - X(A)), Math.Abs(downX - X(B))) > 5;
        selecting = false;
        if (Selected && Math.Abs(downX - X(A)) <= 5) anchor = B;
        else if (Selected && Math.Abs(downX - X(B)) <= 5) anchor = A;
        CaptureMouse();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X, t = Fraction(x);
        Cursor = Selected && t > A && t < B ? Cursors.Hand : Cursors.Cross;
        if (!IsMouseCaptured || (!selecting && Math.Abs(x - downX) < 3)) return;
        if (export) { ReleaseMouseCapture(); DragOut?.Invoke(); return; }
        selecting = true;
        if (t == anchor) return;
        SelectRegion(Math.Min(t, anchor), Math.Max(t, anchor));
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (selecting) Released?.Invoke();
        else Seek?.Invoke(Fraction(downX));
    }
}

public class Dial : FrameworkElement
{
    public string Label { get; set; } = "";
    public double Min { get; set; }
    public double Max { get; set; } = 1;
    public double Default { get; set; }
    public double Step { get; set; } = .01;
    public bool Log { get; set; }
    public string Tint { get; set; } = "RackInk";
    public Func<double, string> Format { get; set; } = x => x.ToString("0.00");
    public double Value { get; private set; }
    public event Action? Changed;
    public event Action? Committed;
    public bool IsPitch { get; set; }
    Point down;
    double initial;
    public void SetValueDirect(double value)
    {
        Value = Math.Clamp(double.IsFinite(value) ? value : Default, Min, Max);
        InvalidateVisual();
    }
    public void Reset() { Value = Default; InvalidateVisual(); }
    double Fraction(double v) => Log ? Math.Log(v / Min) / Math.Log(Max / Min) : (v - Min) / (Max - Min);
    void Adjust(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        double value = Log ? Min * Math.Pow(Max / Min, fraction) : Min + (Max - Min) * fraction;
        Value = Math.Clamp(Math.Round(value / Step) * Step, Min, Max);
        InvalidateVisual(); Changed?.Invoke();
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Reset(); Changed?.Invoke(); Committed?.Invoke(); return; }
        down = e.GetPosition(this); initial = Fraction(Value); CaptureMouse();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Committed?.Invoke();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var delta = e.GetPosition(this) - down;
        bool fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        double distance = IsPitch && Math.Abs(delta.X) > Math.Abs(delta.Y) ? delta.X : -delta.Y;
        Adjust(initial + distance / (fine ? (IsPitch ? Max - Min : 850) : 145));
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        bool fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        double amount = IsPitch ? (fine ? 1 : 100) / (Max - Min) : (fine ? .002 : .025);
        Adjust(Fraction(Value) + Math.Sign(e.Delta) * amount);
        Committed?.Invoke();
        e.Handled = true;
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var ink = Themes.Ink(Tint);
        double cx = ActualWidth * .5, cy = ActualHeight * .5, r = Math.Min(26, Math.Min(cx - 7, cy - 22));
        if (r < 3) return;
        Point At(double t, double radius) => new(cx + Math.Sin((t - .5) * 4.72) * radius, cy - Math.Cos((t - .5) * 4.72) * radius);
        void Arc(double a, double b, Brush brush)
        {
            if (b - a < .001) return;
            var path = new StreamGeometry();
            using (var pen = path.Open())
            {
                pen.BeginFigure(At(a, r), false, false);
                pen.ArcTo(At(b, r), new Size(r, r), 0, b - a > Math.PI / 4.72, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(brush, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
        }
        var f = Fraction(Value); var zero = Min < 0 ? Fraction(0) : 0;
        if (Themes.Current.Id == "paper")
        {
            var corners = new Pen(ink, 2.5);
            foreach (int dx in new[] {-1,1}) foreach (int dy in new[] {-1,1})
            {
                var pt = new Point(cx + dx*r, cy + dy*r);
                dc.DrawLine(corners,pt,new Point(pt.X-dx*r*.45,pt.Y));
                dc.DrawLine(corners,pt,new Point(pt.X,pt.Y-dy*r*.45));
            }
            dc.PushOpacity(.22);
            dc.DrawRectangle(ink,null,new Rect(cx-r,cy+r-2*r*f,2*r,2*r*f));
            dc.Pop();
            dc.DrawLine(new Pen(ink,1.4),new(cx-r,cy+r-2*r*f),new(cx+r,cy+r-2*r*f));
        }
        else
        {
        Arc(0, 1, Themes.Ink("Track")); Arc(Math.Min(zero, f), Math.Max(zero, f), ink);
        dc.DrawEllipse(Themes.Ink("ButtonBg"), new Pen(Paint.Bg, 1), new(cx, cy), r - 3, r - 3);
        dc.DrawLine(new Pen(ink, 2), At(f, r * .43), At(f, r - 4));
        }
        Paint.Text(dc, this, Label, cx, cy - r - 21, Paint.White, 13, true);
        Paint.Text(dc, this, Format(Value), cx, cy + r, ink, 13, true);
    }
}

public class DragValue : Dial
{
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Paint.Text(dc, this, Label + " " + Format(Value), ActualWidth / 2, ActualHeight / 2 - 8, Paint.White, 13, true);
    }
}
