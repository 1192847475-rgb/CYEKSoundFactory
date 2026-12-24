using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    int lowSlope, highSlope;
    double lowQ = .71, highQ = .71;
    void InitEq()
    {
        void Setup(DragValue dial, bool low)
        {
            dial.Min = 20; dial.Max = 20000; dial.Step = 1; dial.Log = true;
            dial.Default = low ? 80 : 12000; dial.Format = f => $"{f:0} Hz";
            dial.Cursor = Cursors.SizeNS;
            dial.ToolTip = "上下拖动、滚轮调节或双击复位";
            dial.Changed += () => SetFrequency(low, dial.Value);
            dial.Committed += CommitRack;
        }
        void SetupQ(DragValue dial, bool low)
        {
            dial.Min = .25; dial.Max = 12; dial.Step = .01; dial.Log = true;
            dial.Default = .71; dial.Format = f => $"Q {f:0.00}";
            dial.Cursor = Cursors.SizeNS;
            dial.ToolTip = (low ? "低切" : "高切") + " Q 值 · 上下拖动、滚轮调节或双击复位（6 dB/oct 无共振）";
            dial.Reset();
            dial.Changed += () => SetCutQ(low, dial.Value);
            dial.Committed += CommitRack;
        }
        Setup(LowHz, true); Setup(HighHz, false);
        SetupQ(LowQ, true); SetupQ(HighQ, false);
        Curve.Moved += SetFrequency;
        Curve.Committed += CommitRack;
    }
    void SetCutQ(bool low, double value)
    {
        if (input == null) return;
        value = Math.Clamp(value, .25, 12);
        if (low) { LowOn.IsChecked = true; lowQ = value; LowQ.SetValueDirect(value); }
        else { HighOn.IsChecked = true; highQ = value; HighQ.SetValueDirect(value); }
        knobs[2].SetValueDirect(value);
        EqChange(this, null!);
    }
    // The Resonance knob is a macro over both cuts; the dual-cut panel can fine-tune each Q.
    void SyncCutQFromKnob()
    {
        lowQ = highQ = knobs[2].Value;
        LowQ.SetValueDirect(lowQ);
        HighQ.SetValueDirect(highQ);
    }
    void SetFrequency(bool low, double value)
    {
        if (input == null) return;
        double maximum = Equalizer.Limit(input.Rate);
        if (low)
        {
            LowOn.IsChecked = true;
            LowHz.SetValueDirect(Math.Clamp(value, 20, Math.Max(20, Math.Floor(HighHz.Value / 1.05))));
        }
        else
        {
            HighOn.IsChecked = true;
            HighHz.SetValueDirect(Math.Clamp(value, Math.Min(maximum, Math.Ceiling(LowHz.Value * 1.05)), maximum));
        }
        EqChange(this, null!);
    }
    void ResetEq()
    {
        LowOn.IsChecked = HighOn.IsChecked = false;
        LowHz.Max = HighHz.Max = Equalizer.Limit(input!.Rate);
        LowHz.Reset();
        HighHz.SetValueDirect(Math.Min(HighHz.Max, HighHz.Default));
        lowSlope = 24; highSlope = 12;
        lowQ = highQ = knobs[2].Default;
        LowQ.SetValueDirect(lowQ); HighQ.SetValueDirect(highQ);
    }
    Equalizer CurrentEq() => new(new(LowOn.IsChecked == true, LowHz.Value, lowSlope, lowQ),
        new(HighOn.IsChecked == true, HighHz.Value, highSlope, highQ));
    void DrawEq()
    {
        var eq = CurrentEq();
        LowSlope.Content = $"{lowSlope} dB/oct ▾";
        HighSlope.Content = $"{highSlope} dB/oct ▾";
        LowQ.Opacity = lowSlope > 6 ? 1 : .45;
        HighQ.Opacity = highSlope > 6 ? 1 : .45;
        Curve.Display(eq, input!.Rate); MiniCurve.Display(eq, input.Rate);
        Curve.Opacity = MiniCurve.Opacity = Bypass.IsChecked == true ? .45 : 1;
    }
    void EqChange(object sender, RoutedEventArgs e)
    {
        Bypass.IsChecked = false; FxChange(sender, e);
    }
    void EqToggle(object sender, RoutedEventArgs e)
    {
        EqChange(sender, e);
        CommitRack();
    }
    void ShowEq(object sender, RoutedEventArgs e)
    {
        bool show = EqPanel.Visibility != Visibility.Visible;
        KnobStrip.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        EqPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FilterMode.Content = show ? "‹  旋钮" : "双切 EQ";
        SizeEditors();
    }
    void SizeEditors()
    {
        bool narrow = stacked == true;
        bool detailed = EqPanel.Visibility == Visibility.Visible;
        int extra = detailed ? 65 : 0;
        Decks.RowDefinitions[2].MinHeight = narrow ? 282 + extra : 0;
        Shell.RowDefinitions[3].MinHeight = (narrow ? 484 : 315) + extra;
        double minW = 740 * Scale;
        double minH = ((narrow ? 825 : 715) + extra) * Scale;
        if (!IsDockArmed)
        {
            MinWidth = minW;
            MinHeight = minH;
            return;
        }
        // While docked the window must stay allowed to shrink to the edge bar,
        // so remember the expanded minimums and only apply them when expanded.
        dockSavedMinW = minW;
        dockSavedMinH = minH;
        dockHasSavedDims = true;
        if (IsDockAnimating) return;
        MinWidth = IsDockCollapsed ? 0 : minW;
        MinHeight = IsDockCollapsed ? 0 : minH;
    }
    void SlopeMenu(object sender, RoutedEventArgs e)
    {
        bool low = sender == LowSlope;
        var menu = new ContextMenu { PlacementTarget = (Button)sender };
        foreach (int db in new[] { 6, 12, 24, 36, 48 })
        {
            var option = new MenuItem { Header = $"{db} dB/oct", IsChecked = db == (low ? lowSlope : highSlope) };
            option.Click += (_, _) =>
            {
                if (low) { lowSlope = db; LowOn.IsChecked = true; }
                else { highSlope = db; HighOn.IsChecked = true; }
                EqChange(this, e);
                CommitRack();
            };
            menu.Items.Add(option);
        }
        menu.IsOpen = true;
    }
}
