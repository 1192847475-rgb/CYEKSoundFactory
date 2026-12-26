using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    void ApplyAppearance()
    {
        var style = Themes.Find(library.ThemeId);
        DockMotions.Active = DockMotions.Resolve(style, library.MotionId, library.ReduceMotion);
        PreviewAppearance(style, library.ThemeOverrides.GetValueOrDefault(style.Id));
    }

    void PreviewAppearance(ThemeStyle style, ThemeColors? overrides)
    {
        bool gridChanged = (Themes.Current.Id == "paper") != (style.Id == "paper");
        Themes.Apply(style, overrides);
        Folders.Resources[SystemColors.HighlightBrushKey] = Themes.Snapshot("Selected");
        Folders.Resources[SystemColors.HighlightTextBrushKey] = Themes.Snapshot("SelectedInk");
        Folders.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Themes.Snapshot("Selected");
        Folders.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Themes.Snapshot("SelectedInk");
        RefreshAppIcon(style.Id);
        if (gridChanged) { Preview.RefreshStyle(); Output.RefreshStyle(); }
        Curve.InvalidateVisual();
        MiniCurve.InvalidateVisual();
        foreach (var dial in new[] { BandHz, BandGain, BandQ }) dial.InvalidateVisual();
        foreach (Panel panel in new Panel[] { PreviewDials, TimeDials, FilterDials, MixDials })
            foreach (var dial in panel.Children.OfType<Dial>()) dial.InvalidateVisual();
    }

    void ChangeTheme(string id)
    {
        library.ThemeId = Themes.Find(id).Id;
        ApplyAppearance();
        SaveLibrary();
    }

    void ChangeMotion(string? id)
    {
        library.MotionId = id;
        library.ReduceMotion = false;
        ApplyAppearance();
        SaveLibrary();
    }

    void ShowThemeSettings()
    {
        var style = Themes.Find(library.ThemeId);
        var prefs = new Dictionary<string, ThemeColors>(library.ThemeOverrides);
        var body = new StackPanel { Margin = new Thickness(20, 14, 20, 16) };
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = MakeDialog("主题设置", Math.Min(680, SystemParameters.WorkArea.Width - 20),
            Math.Min(630, SystemParameters.WorkArea.Height - 20), scroll);
        var cards = new UniformGrid { Rows = 3, Columns = 3, Margin = new Thickness(0, 10, 0, 10) };
        var buttons = new Dictionary<string, Button>();
        var inputs = new List<TextBox>();
        bool syncing = false;
        var message = DockText("", Paint.Dim, 12, true);
        var save = DialogButton("应用", () => { }, minWidth: 90);
        save.Tag = "theme-apply";
        save.Background = Themes.Ink("Accent");
        save.Foreground = Themes.Ink("OnAccent");
        save.IsDefault = true;
        var motion = new ComboBox { MinWidth = 134, Height = 29, VerticalContentAlignment = VerticalAlignment.Center, Tag = "theme-motion" };
        motion.Items.Add("跟随主题");
        foreach (var m in DockMotions.All) motion.Items.Add(m.Label);
        motion.SelectedIndex = 1 + Array.FindIndex(DockMotions.All, m => m.Id == library.MotionId);
        var reduce = new CheckBox
        {
            Content = "减少动态效果",
            IsChecked = library.ReduceMotion,
            Foreground = Paint.White,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 4, 0)
        };
        var duration = DockNumberField(library.DockAnimMs, "theme-duration");
        string? Choice() => motion.SelectedIndex > 0 ? DockMotions.All[motion.SelectedIndex - 1].Id : null;
        DockMotion Effective() => DockMotions.Resolve(style, Choice(), reduce.IsChecked == true);
        void Refresh(bool edit)
        {
            if (syncing) return;
            var colors = new ThemeColors(inputs[0].Text.Trim(), inputs[1].Text.Trim(), inputs[2].Text.Trim());
            bool valid = Themes.Valid(colors);
            bool okMs = int.TryParse(duration.Text, out int ms) && ms is >= 0 and <= 2000;
            save.IsEnabled = valid && okMs;
            if (!valid || !okMs)
            {
                message.Foreground = Paint.Amber;
                message.Text = valid ? "时长请输入 0 至 2000 之间的整数。" : "请输入 # 加六位十六进制色值，例如 #5CE1C0。";
                return;
            }
            if (edit)
            {
                if (colors == style.Defaults) prefs.Remove(style.Id);
                else prefs[style.Id] = colors;
            }
            PreviewAppearance(style, colors);
            dialog.Icon = Icon;
            foreach (var (id, b) in buttons)
            {
                b.BorderBrush = id == style.Id ? Themes.Ink("AccentInk") : Brushes.Transparent;
                b.Background = Themes.Ink(id == style.Id ? "Selected" : "ButtonBg");
            }
            bool low = Themes.Contrast(Themes.Parse(colors.Accent), Themes.Parse(style.Panel)) < 3 ||
                Themes.Contrast(Themes.Parse(colors.Preview), Themes.Parse(style.Plot)) < 3 ||
                Themes.Contrast(Themes.Parse(colors.Rack), Themes.Parse(style.Plot)) < 3;
            message.Text = low ? "部分颜色和底色接近，建议调整后再应用。" :
                $"当前预览  ·  {style.Name}    /    {(ms == 0 ? "即时切换" : Effective().Label)}    ·    应用后保存，Esc 取消";
            message.Foreground = low ? Paint.Amber : Paint.Dim;
        }
        void SelectStyle(ThemeStyle next)
        {
            syncing = true;
            style = next;
            var c = prefs.GetValueOrDefault(style.Id) ?? style.Defaults;
            inputs[0].Text = c.Accent; inputs[1].Text = c.Preview; inputs[2].Text = c.Rack;
            syncing = false;
            Refresh(false);
        }
        body.Children.Add(DockText("界面主题", Paint.White, 17));
        foreach (var t in Themes.All)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal };
            stack.Children.Add(new Image { Source = AppIcons.BuiltIn(t.Id), Width = 41, Height = 41, Margin = new Thickness(0, 0, 12, 0) });
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(DockText(t.Name, Paint.White, 14));
            var strip = new UniformGrid { Columns = 4, Width = 85, Height = 7, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var hex in new[] { t.Panel, t.Accent, t.Preview, t.Rack })
                strip.Children.Add(new Border { Background = new SolidColorBrush(Themes.Parse(hex)), Margin = new Thickness(0, 0, 2, 0) });
            labels.Children.Add(strip); stack.Children.Add(labels);
            var b = new Button { Content = stack, Height = 65, Margin = new Thickness(3), Focusable = true, Tag = "theme-" + t.Id };
            b.Click += (_, _) => SelectStyle(t);
            buttons[t.Id] = b; cards.Children.Add(b);
        }
        body.Children.Add(cards);
        var head = new DockPanel();
        var reset = DialogButton("还原本套配色", () => { prefs.Remove(style.Id); SelectStyle(style); });
        DockPanel.SetDock(reset, Dock.Right); head.Children.Add(reset);
        head.Children.Add(DockText("自定义颜色", Paint.White, 15)); body.Children.Add(head);
        var fields = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 16) };
        foreach (var (label, token) in new[] { ("强调色", "Accent"), ("预览波形", "PreviewInk"), ("加工波形", "RackInk") })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var chip = new Border { Width = 18, Height = 18, Background = Themes.Ink(token), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0) };
            row.Children.Add(chip); row.Children.Add(DockText(label, Paint.White, 13));
            var input = DockNumberField(0, "color-" + token); input.Width = 92; input.MaxLength = 7;
            input.Margin = new Thickness(8, 0, 0, 0); input.TextChanged += (_, _) => Refresh(true);
            inputs.Add(input); row.Children.Add(input); fields.Children.Add(row);
        }
        body.Children.Add(fields);
        body.Children.Add(DockSeparator());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 13, 0, 12) };
        controls.Children.Add(DockText("收纳动效   ", Paint.White, 14)); controls.Children.Add(motion);
        controls.Children.Add(DockText("    时长  ", Paint.White, 13)); controls.Children.Add(duration);
        controls.Children.Add(DockText("  ms", Paint.Dim, 12));
        controls.Children.Add(DialogButton("推荐时长", () => duration.Text = DockMotions.Recommended(DockMotions.Resolve(style, Choice(), false).Id).ToString()));
        controls.Children.Add(reduce); body.Children.Add(controls);
        var preview = new Grid { Height = 47, Background = Paint.Bg, ClipToBounds = true };
        var sample = new Border
        {
            Background = Themes.Ink("HeaderBg"),
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(3),
            RenderTransformOrigin = new Point(1, .5),
            Padding = new Thickness(12, 0, 12, 0)
        };
        var text = new StackPanel { Orientation = Orientation.Horizontal };
        text.Children.Add(DockText("●  CYEK SoundFactory      ", Paint.Mint, 14));
        text.Children.Add(DockText("样本预览    ", Themes.Ink("PreviewInk")));
        text.Children.Add(DockText("重采样加工", Themes.Ink("RackInk")));
        sample.Child = text; preview.Children.Add(sample);
        var edge = new Border { Background = Paint.Mint, Width = 6, HorizontalAlignment = HorizontalAlignment.Right };
        preview.Children.Add(edge);
        var previewRow = new DockPanel();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var clock = new Stopwatch();
        var currentMotion = Effective();
        int length = 0;
        var zoom = new ScaleTransform(); var shift = new TranslateTransform();
        var group = new TransformGroup(); group.Children.Add(zoom); group.Children.Add(shift); sample.RenderTransform = group;
        // Animate the content only. ShellHost and the native window stay under WindowDock's control.
        var originalTransform = Shell.RenderTransform;
        var originalOrigin = Shell.RenderTransformOrigin;
        var originalOpacity = Shell.Opacity;
        var offset = new TranslateTransform();
        var demo = new TransformGroup();
        demo.Children.Add(zoom);
        demo.Children.Add(offset);
        var (dx, dy) = DockGeometry.Outward(dockPhase == DockPhase.None ? DockEdge.Right : dockEdge);
        void Stop()
        {
            timer.Stop(); clock.Reset();
            Shell.RenderTransform = originalTransform;
            Shell.RenderTransformOrigin = originalOrigin;
            Shell.Opacity = originalOpacity;
            zoom.ScaleX = zoom.ScaleY = 1; shift.X = 0; sample.Opacity = 1; edge.Opacity = 0;
        }
        void Frame()
        {
            double time = clock.Elapsed.TotalMilliseconds;
            if (time >= 2 * length + 430) { Stop(); return; }
            bool expand = time >= length + 430;
            double t = length == 0 ? 1 : Math.Clamp((time - (expand ? length + 430 : 0)) / length, 0, 1);
            var (scale, opacity, drift) = DockMotions.Content(currentMotion, t, expand);
            var hidden = expand ? 1 - currentMotion.Ease(t) : currentMotion.Ease(t);
            zoom.ScaleX = zoom.ScaleY = scale;
            offset.X = dx * (hidden * Shell.ActualWidth + drift);
            offset.Y = dy * (hidden * Shell.ActualHeight + drift);
            Shell.Opacity = opacity;
            shift.X = hidden * preview.ActualWidth + drift * .3;
            edge.Opacity = hidden;
            sample.Opacity = opacity;
        }
        timer.Tick += (_, _) => Frame();
        var play = DialogButton("预览收纳", () =>
        {
            if (!save.IsEnabled) return;
            currentMotion = Effective(); length = currentMotion.Id == "none" ? 0 : int.Parse(duration.Text);
            Shell.RenderTransformOrigin = new Point(.5, .5);
            Shell.RenderTransform = demo;
            clock.Restart(); Frame(); timer.Start();
        });
        play.Tag = "theme-demo"; DockPanel.SetDock(play, Dock.Right); previewRow.Children.Add(play);
        previewRow.Children.Add(preview); body.Children.Add(previewRow);
        var bottom = new DockPanel { Margin = new Thickness(0, 15, 0, 0) };
        var cancel = DialogButton("取消", () => dialog.DialogResult = false, minWidth: 76); cancel.IsCancel = true;
        DockPanel.SetDock(save, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
        bottom.Children.Add(save); bottom.Children.Add(cancel); bottom.Children.Add(message);
        body.Children.Add(bottom);
        motion.SelectionChanged += (_, _) => Refresh(false);
        duration.TextChanged += (_, _) => Refresh(false);
        reduce.Click += (_, _) => Refresh(false);
        save.Click += (_, _) =>
        {
            if (!save.IsEnabled) return;
            var old = (library.ThemeId, library.ThemeOverrides, library.MotionId, library.ReduceMotion, library.DockAnimMs);
            library.ThemeId = style.Id; library.ThemeOverrides = prefs; library.MotionId = Choice();
            library.ReduceMotion = reduce.IsChecked == true; library.DockAnimMs = int.Parse(duration.Text);
            try { library.Save(); }
            catch (Exception)
            {
                (library.ThemeId, library.ThemeOverrides, library.MotionId, library.ReduceMotion, library.DockAnimMs) = old;
                message.Text = "保存失败，请检查配置目录的写入权限。"; return;
            }
            dialog.DialogResult = true;
        };
        dockSettingsOpen = true;
        try { Stop(); SelectStyle(style); dialog.ShowDialog(); }
        finally { Stop(); dockSettingsOpen = false; ApplyAppearance(); }
    }
}
