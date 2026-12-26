using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

public sealed class BandParameter : Dial
{
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualHeight >= 80) { base.OnRender(dc); return; }
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Paint.Text(dc, this, Format(Value), ActualWidth / 2, ActualHeight / 2 - 8, Themes.Ink(Tint), 13, true);
    }
}

public partial class MainWindow
{
    EqBand[] extraBands = [];
    EqChannel lowChannel, highChannel;
    int bandIndex;
    static readonly int[] Slopes = [6, 12, 24, 36, 48];

    void InitBands()
    {
        Curve.Selected += SelectBand;
        Curve.Changed += EditBand;
        Curve.Committed += CommitRack;
        Curve.Added += AddBand;
        Curve.Menu += PointMenu;
        Curve.Removed += RemoveBand;
        void Bind(BandParameter dial, double min, double max, double step, bool log, Func<double, string> format,
            Func<EqBand, double, EqBand> change)
        {
            dial.Height = 30;
            dial.Min = min; dial.Max = max; dial.Step = step; dial.Log = log;
            dial.Format = format;
            dial.Cursor = Cursors.SizeNS;
            dial.ToolTip = "拖动或滚轮调节，Shift 微调，双击复位";
            dial.Changed += () => EditBand(bandIndex, change(FocusedBand(), dial.Value) with { Enabled = true });
            dial.Committed += CommitRack;
        }
        Bind(BandHz, 20, 20000, 1, true, f => $"{f:0} Hz", (b, v) => b with { Hz = v });
        Bind(BandGain, -18, 18, .1, false, g => $"{g:+0.0;-0.0;0} dB", (b, v) => b with { Gain = v });
        Bind(BandQ, .25, 30, .01, true, q => $"Q {q:0.00}", (b, v) => b with { Q = v });
    }

    void ResetBands()
    {
        extraBands = [];
        lowChannel = highChannel = EqChannel.Stereo;
        bandIndex = 0;
        Curve.ShowSpectrum(null, null);
    }

    void RestoreBands(Equalizer eq)
    {
        extraBands = eq.Bands ?? [];
        lowChannel = eq.Low.Channel;
        highChannel = eq.High.Channel;
        bandIndex = Math.Min(bandIndex, extraBands.Length + 1);
    }

    EqBand FocusedBand() => CurrentEq().Points()[bandIndex];

    void SelectBand(int index)
    {
        if (input == null || index < 0 || index >= extraBands.Length + 2) return;
        bandIndex = index;
        rackActive = true;
        DrawEq();
    }

    void DrawBands(Equalizer eq)
    {
        var band = eq.Points()[bandIndex];
        BandList.Content = $"{bandIndex + 1:00} ▾";
        BandOn.IsChecked = band.Enabled;
        BandType.Content = band.IsCut ? $"{band.Label} {band.Slope} ▾" : $"{band.Label} ▾";
        BandHz.Max = LowHz.Max;
        BandHz.Default = Math.Min(BandHz.Max, bandIndex switch { 0 => 80, 1 => 12000, _ => 1000 });
        BandQ.Max = band.IsCut ? 12 : 30;
        BandQ.Default = band.Shape == EqShape.Bell ? 1 : .71;
        BandHz.SetValueDirect(band.Hz);
        BandGain.SetValueDirect(band.HasGain ? band.Gain : 0);
        BandQ.SetValueDirect(band.Q);
        void Enable(Dial dial, bool enabled)
        {
            dial.IsEnabled = enabled;
            dial.Opacity = enabled ? 1 : .3;
        }
        Enable(BandGain, band.HasGain);
        Enable(BandQ, band.HasQ);
        Enable(LowQ, lowSlope != 6);
        Enable(HighQ, highSlope != 6);
        void Channel(Button button, EqChannel route)
        {
            button.IsEnabled = input?.Channels == 2;
            button.Content = button.IsEnabled ? route + " ▾" : "Mono";
            button.Foreground = EqGraph.Ink(route);
        }
        Channel(LowRoute, lowChannel);
        Channel(HighRoute, highChannel);
        Channel(BandRoute, band.Channel);
        BandDelete.Content = bandIndex < 2 ? "复位" : "删除";
        BandAdd.IsEnabled = extraBands.Length < Equalizer.MaxBands - 2;
    }

    void EditBand(int index, EqBand band)
    {
        if (input == null || index < 0 || index >= extraBands.Length + 2) return;
        bandIndex = index;
        double hz = Math.Clamp(Math.Round(band.Hz), 20, LowHz.Max);
        band = band with
        {
            Hz = hz,
            Q = Math.Clamp(band.Q, .25, band.IsCut ? 12 : 30),
            Gain = band.HasGain ? Math.Clamp(band.Gain, -18, 18) : 0
        };
        if (index >= 2)
        {
            if (band == extraBands[index - 2]) return;
            EqBand[] next = [.. extraBands];
            next[index - 2] = band;
            extraBands = next;
        }
        else
        {
            bool low = index == 0;
            if (low)
            {
                lowChannel = band.Channel;
                lowSlope = band.Slope;
                LowOn.IsChecked = band.Enabled;
                LowHz.SetValueDirect(lowChannel == highChannel && HighOn.IsChecked == true
                    ? Math.Min(hz, Math.Max(20, Math.Floor(HighHz.Value / 1.05))) : hz);
                if (lowQ != band.Q) knobs[2].SetValueDirect(band.Q);
                LowQ.SetValueDirect(lowQ = band.Q);
            }
            else
            {
                highChannel = band.Channel;
                highSlope = band.Slope;
                HighOn.IsChecked = band.Enabled;
                HighHz.SetValueDirect(lowChannel == highChannel && LowOn.IsChecked == true
                    ? Math.Max(hz, Math.Min(HighHz.Max, Math.Ceiling(LowHz.Value * 1.05))) : hz);
                if (highQ != band.Q) knobs[2].SetValueDirect(band.Q);
                HighQ.SetValueDirect(highQ = band.Q);
            }
        }
        EqChange(this, null!);
    }

    void ApplyBand(EqBand band)
    {
        EditBand(bandIndex, band);
        CommitRack();
        Curve.Focus();
    }

    void AddBand(double hz, double gain)
    {
        if (input == null) return;
        if (extraBands.Length + 2 >= Equalizer.MaxBands)
        {
            Status.Text = "已达到 24 个频段上限（含固定低切、高切）。";
            return;
        }
        extraBands = [.. extraBands, new(EqShape.Bell, Math.Clamp(hz, 20, LowHz.Max), Math.Clamp(gain, -18, 18))];
        bandIndex = extraBands.Length + 1;
        EqChange(this, null!);
        CommitRack();
        Curve.Focus();
    }

    void RemoveBand(int index)
    {
        if (input == null || index < 0 || index >= extraBands.Length + 2) return;
        if (index < 2)
        {
            bandIndex = index;
            ApplyBand(Equalizer.Flat.Points()[index]);
            return;
        }
        extraBands = extraBands.Where((_, i) => i != index - 2).ToArray();
        bandIndex = Math.Min(index, extraBands.Length + 1);
        EqChange(this, null!);
        CommitRack();
        Curve.Focus();
    }

    void BandToggle(object sender, RoutedEventArgs e) => ApplyBand(FocusedBand() with { Enabled = BandOn.IsChecked == true });
    void RemoveBandClick(object sender, RoutedEventArgs e) => RemoveBand(bandIndex);
    void AddBandClick(object sender, RoutedEventArgs e) => AddBand(1000, 0);

    static ContextMenu BandPopup(UIElement target, PlacementMode placement) => new()
    {
        PlacementTarget = target,
        Placement = placement,
        Style = (Style)Application.Current.FindResource("EqMenu")
    };

    static MenuItem Option(string label, bool check, Action? action = null)
    {
        var option = new MenuItem { Header = label, IsChecked = check, Style = (Style)Application.Current.FindResource("EqOption") };
        if (action != null) option.Click += (_, _) => action();
        return option;
    }

    void AddRoutes(ItemsControl menu, EqBand band)
    {
        foreach (var route in Enum.GetValues<EqChannel>())
        {
            var label = route switch
            {
                EqChannel.Left => "Left   左声道",
                EqChannel.Right => "Right   右声道",
                EqChannel.Mid => "Mid   中间",
                EqChannel.Side => "Side   侧边",
                _ => "Stereo   立体声"
            };
            var option = Option(label, band.Channel == route, () => ApplyBand(band with { Channel = route }));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                Background = EqGraph.Ink(route),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 9, 0)
            });
            row.Children.Add(new TextBlock { Text = label });
            option.Header = row;
            menu.Items.Add(option);
        }
    }

    void AddTypes(ItemsControl menu, EqBand band)
    {
        if (bandIndex >= 2)
        {
            foreach (var shape in Enum.GetValues<EqShape>())
            {
                var next = band with { Shape = shape };
                menu.Items.Add(Option($"{next.Label}    {shape}", shape == band.Shape, () => ApplyBand(next)));
            }
        }
        if (!band.IsCut) return;
        if (bandIndex >= 2) menu.Items.Add(new Separator());
        foreach (int slope in Slopes)
            menu.Items.Add(Option($"{slope} dB/oct", band.Slope == slope, () => ApplyBand(band with { Slope = slope, Enabled = true })));
    }

    void PointMenu(int index)
    {
        var band = FocusedBand();
        var menu = BandPopup(Curve, PlacementMode.MousePoint);
        menu.Items.Add(Option("启用频段", band.Enabled, () => ApplyBand(band with { Enabled = !band.Enabled })));
        var shape = Option(index < 2 ? "切除斜率" : "滤波类型", false);
        AddTypes(shape, band);
        menu.Items.Add(shape);
        if (input?.Channels == 2)
        {
            menu.Items.Add(new Separator());
            AddRoutes(menu, band);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Option(index < 2 ? "复位切除点" : "删除频段    Delete", false, () => RemoveBand(index)));
        menu.IsOpen = true;
    }

    void BandMenu(object sender, RoutedEventArgs e)
    {
        var menu = BandPopup(BandList, PlacementMode.Top);
        foreach (var (b, i) in CurrentEq().Points().Select((b, i) => (b, i)))
        {
            string channel = input?.Channels == 2 ? b.Channel.ToString() : "Mono";
            menu.Items.Add(Option($"{i + 1:00}    {b.Label}    {b.Hz:0} Hz    {channel}" + (b.Enabled ? "" : "    旁通"),
                i == bandIndex, () => SelectBand(i)));
        }
        menu.IsOpen = true;
    }

    void RouteMenu(object sender, RoutedEventArgs e)
    {
        if (input?.Channels != 2) return;
        if (sender == LowRoute || sender == HighRoute) SelectBand(sender == LowRoute ? 0 : 1);
        var menu = BandPopup((Button)sender, sender == BandRoute ? PlacementMode.Top : PlacementMode.Bottom);
        AddRoutes(menu, FocusedBand());
        menu.IsOpen = true;
    }

    void TypeMenu(object sender, RoutedEventArgs e)
    {
        var menu = BandPopup(BandType, PlacementMode.Top);
        AddTypes(menu, FocusedBand());
        menu.IsOpen = true;
    }

    void ExpandEq(object sender, RoutedEventArgs e) => SetEqStage(!Curve.Expanded);
    void SpectrumClick(object sender, RoutedEventArgs e) => RefreshSpectrum();
    void RefreshSpectrum()
    {
        bool show = Curve.Expanded && EqSpectrum.IsChecked == true;
        Curve.ShowSpectrum(show ? input : null, show ? result : null);
    }

    void SetEqStage(bool expand)
    {
        if (expand == Curve.Expanded || (expand && input == null)) return;
        if (Curve.IsMouseCaptured) Curve.ReleaseMouseCapture();
        Curve.Expanded = expand;
        EqSlot.Child = EqStageHost.Child = null;
        (expand ? EqStageHost : EqSlot).Child = EqPanel;
        EqStage.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        EqPanel.Height = expand ? double.NaN : 204;
        EqControls.Height = expand ? 114 : 34;
        EqControls.Margin = expand ? new Thickness(6, 10, 6, 8) : new Thickness(4);
        foreach (var dial in new[] { BandHz, BandGain, BandQ })
        {
            dial.Height = expand ? 106 : 30;
            dial.InvalidateVisual();
        }
        EqExpand.Content = expand ? "收起" : "放大";
        rackActive = true;
        RefreshSpectrum();
        Curve.Focus();
        Curve.InvalidateVisual();
    }
}
