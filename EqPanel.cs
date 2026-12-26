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
        InitBands();
    }
    void SetCutQ(bool low, double value)
    {
        if (input == null) return;
        int i = low ? 0 : 1;
        EditBand(i, CurrentEq().Points()[i] with { Enabled = true, Q = value });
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
        int i = low ? 0 : 1;
        EditBand(i, CurrentEq().Points()[i] with { Enabled = true, Hz = value });
    }
    void ResetEq()
    {
        ResetBands();
        LowOn.IsChecked = HighOn.IsChecked = false;
        LowHz.Max = HighHz.Max = Equalizer.Limit(input!.Rate);
        LowHz.Reset();
        HighHz.SetValueDirect(Math.Min(HighHz.Max, HighHz.Default));
        lowSlope = 24; highSlope = 12;
        lowQ = highQ = knobs[2].Default;
        LowQ.SetValueDirect(lowQ); HighQ.SetValueDirect(highQ);
    }
    Equalizer CurrentEq() => new(new(LowOn.IsChecked == true, LowHz.Value, lowSlope, lowQ, lowChannel),
        new(HighOn.IsChecked == true, HighHz.Value, highSlope, highQ, highChannel))
    { Bands = extraBands };
    void DrawEq()
    {
        var eq = CurrentEq();
        LowSlope.Content = $"{lowSlope} dB ▾";
        HighSlope.Content = $"{highSlope} dB ▾";
        DrawBands(eq);
        Curve.Mono = input!.Channels == 1;
        Curve.Display(eq, input.Rate, bandIndex);
        MiniCurve.Display(eq, input.Rate, bandIndex);
        Curve.Opacity = MiniCurve.Opacity = Bypass.IsChecked == true ? .45 : 1;
    }
    void EqChange(object sender, RoutedEventArgs e)
    {
        Bypass.IsChecked = false; FxChange(sender, e);
    }
    void EqToggle(object sender, RoutedEventArgs e)
    {
        bandIndex = sender == LowOn ? 0 : 1;
        EqChange(sender, e);
        CommitRack();
    }
    void ShowEq(object sender, RoutedEventArgs e)
    {
        bool show = EqPanel.Visibility != Visibility.Visible;
        if (!show) SetEqStage(false);
        if (show && input != null)
        {
            rackActive = true;
            DrawEq();
            Status.Text = "EQ  ·  右键空白处加点，拖动调频率和增益，滚轮调 Q，右键频点选声道。";
        }
        KnobStrip.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        EqPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FilterMode.Content = show ? "‹  旋钮" : "参数 EQ";
        SizeEditors();
    }
    void SizeEditors()
    {
        bool narrow = stacked == true;
        bool detailed = EqPanel.Visibility == Visibility.Visible;
        int extra = detailed ? 90 : 0;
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
        SelectBand(sender == LowSlope ? 0 : 1);
        var menu = BandPopup((Button)sender, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        AddTypes(menu, FocusedBand());
        menu.IsOpen = true;
    }
}
