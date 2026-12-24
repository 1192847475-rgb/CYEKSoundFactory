using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    TextBox DockNumberField(int value, string tag)
    {
        return new TextBox
        {
            Text = value.ToString(),
            Tag = tag,
            Width = 66,
            Height = 28,
            Foreground = Paint.White,
            Background = Paint.Color("#11141B"),
            BorderBrush = Paint.Color("#3A4350"),
            CaretBrush = Brushes.White,
            Padding = new Thickness(6, 0, 6, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13
        };
    }

    static TextBlock DockText(string text, Brush brush, double size = 13, bool wrap = false) => new()
    {
        Text = text,
        Foreground = brush,
        FontSize = size,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center
    };

    static Border DockSeparator() => new()
    {
        Height = 1,
        Background = Paint.Color("#2A303B"),
        Margin = new Thickness(0, 12, 0, 10)
    };

    internal void ShowDockSettings()
    {
        if (dockSettingsOpen) return;
        dockSettingsOpen = true;
        try
        {
            BuildAndShowDockSettings();
        }
        finally { dockSettingsOpen = false; }
    }

    void BuildAndShowDockSettings()
    {
        var body = new StackPanel();
        var hint = DockText("", Paint.Dim, 12, true);
        hint.Margin = new Thickness(0, 8, 0, 0);
        hint.MinHeight = 18;

        void SetHint(string text, Brush? brush = null)
        {
            hint.Text = text;
            hint.Foreground = brush ?? Paint.Dim;
        }

        // ---------- header ----------
        body.Children.Add(DockText("窗口收纳", Paint.Mint, 17));
        var head = (TextBlock)body.Children[0];
        head.FontWeight = FontWeights.SemiBold;
        var desc = DockText("把窗口贴到屏幕边缘，鼠标离开后自动收成细边条，悬停或点击边条再拉出。收起的只是界面，播放中的声音不会停止；切换并点击其他软件时仍按原有规则自动暂停。", Paint.Dim, 12, true);
        desc.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(desc);

        body.Children.Add(DockSeparator());

        // ---------- directions ----------
        body.Children.Add(DockText("收纳方向（至少启用一个）", Paint.White, 13));
        var edgeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var edgeChecks = new Dictionary<DockEdge, CheckBox>();
        var enabledEdges = DockEdges.Enabled(library);
        foreach (var edge in DockEdges.All)
        {
            var check = new CheckBox
            {
                Content = DockEdges.Label(edge),
                IsChecked = enabledEdges.Contains(edge),
                Foreground = Paint.White,
                Tag = "dock-edge-" + DockEdges.Key(edge),
                Margin = new Thickness(0, 0, 22, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            edgeChecks[edge] = check;
            edgeRow.Children.Add(check);
        }
        body.Children.Add(edgeRow);
        var edgeTip = DockText($"标题栏收纳按钮与「布局 → 窗口收纳」只会列出已启用的方向；只启用一个方向时，点击按钮会直接收纳到{DockEdges.Label(DockEdges.Parse(library.DockEdge))}。", Paint.Dim, 12, true);
        edgeTip.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(edgeTip);

        body.Children.Add(DockSeparator());

        // ---------- collapse / expand ----------
        body.Children.Add(DockText("收起与拉出", Paint.White, 13));
        var autoCheck = new CheckBox
        {
            Content = "鼠标离开窗口后自动收起（持续一段时间才触发，拖放、按鼠标或打开菜单时不会收起）",
            IsChecked = library.DockAutoCollapse,
            Foreground = Paint.White,
            Tag = "dock-auto-collapse",
            Margin = new Thickness(0, 9, 0, 0)
        };
        var hoverCheck = new CheckBox
        {
            Content = "鼠标悬停在边条上自动拉出（不抢焦点；点击边条会激活窗口）",
            IsChecked = library.DockHoverExpand,
            Foreground = Paint.White,
            Tag = "dock-hover-expand",
            Margin = new Thickness(0, 7, 0, 0)
        };
        body.Children.Add(autoCheck);
        body.Children.Add(hoverCheck);

        var nums = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        nums.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(255) });
        nums.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nums.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leaveBox = DockNumberField(library.DockLeaveMs, "dock-leave-ms");
        var hoverBox = DockNumberField(library.DockHoverMs, "dock-hover-ms");
        var animBox = DockNumberField(library.DockAnimMs, "dock-anim-ms");
        var undockBox = DockNumberField(library.DockUndockDistance, "dock-undock-px");
        var barBox = DockNumberField(library.DockBarWidth, "dock-bar-px");
        (string label, TextBox box, string unit, string tip)[] rows =
        [
            ("离开后延迟（毫秒）", leaveBox, "0 – 5000", "鼠标离开窗口多久后开始收起"),
            ("悬停拉出延迟（毫秒）", hoverBox, "0 – 2000", "鼠标在边条上停留多久后拉出"),
            ("收纳 / 展开动画（毫秒，0 关闭）", animBox, "0 – 2000", "默认 180 毫秒，Apple 式轻推动效"),
            ("拖动离开边缘（像素）后取消收纳", undockBox, "0 – 500", "展开态把窗口拖离边缘超过此距离即退出收纳"),
            ("边条宽度（像素）", barBox, "16 – 96", "收起后贴在屏幕边缘的细条厚度")
        ];
        for (int i = 0; i < rows.Length; i++)
        {
            nums.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var label = DockText(rows[i].label, Paint.White, 13);
            label.ToolTip = rows[i].tip;
            var box = rows[i].box;
            box.ToolTip = rows[i].tip;
            var unit = DockText(rows[i].unit, Paint.Dim, 12);
            unit.Margin = new Thickness(9, 0, 0, 0);
            Grid.SetRow(label, i);
            Grid.SetRow(box, i);
            Grid.SetRow(unit, i);
            Grid.SetColumn(unit, 2);
            box.HorizontalAlignment = HorizontalAlignment.Left;
            box.VerticalAlignment = VerticalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(box, 1);
            nums.Children.Add(label);
            nums.Children.Add(box);
            nums.Children.Add(unit);
        }
        body.Children.Add(nums);

        body.Children.Add(DockSeparator());

        // ---------- global hotkey ----------
        body.Children.Add(DockText("全局热键（默认不启用）", Paint.White, 13));
        string? hotkeyText = library.DockHotkey;
        bool recording = false;
        var hotkeyCheck = new CheckBox
        {
            Content = "启用全局热键，在其他软件前台时也能切换收纳 / 展开",
            IsChecked = !string.IsNullOrWhiteSpace(hotkeyText),
            Foreground = Paint.White,
            Tag = "dock-hotkey-enabled",
            Margin = new Thickness(0, 9, 0, 0)
        };
        body.Children.Add(hotkeyCheck);
        var hotkeyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var hotkeyShow = DockText("", Paint.White, 13);
        hotkeyShow.MinWidth = 230;
        var record = DialogButton("录制…", () => { }, "点击后按下组合键或鼠标组合");
        record.Tag = "dock-hotkey-record";
        var clear = DialogButton("清除", () => { }, "清除已录制热键");
        clear.Tag = "dock-hotkey-clear";
        hotkeyRow.Children.Add(hotkeyShow);
        hotkeyRow.Children.Add(record);
        hotkeyRow.Children.Add(clear);
        body.Children.Add(hotkeyRow);
        var hotkeyTip = DockText("支持键盘组合（如 Ctrl + Alt + S、Ctrl + Shift + F9）或鼠标组合（按住 Ctrl / Alt / Shift / Win 再按中键或侧键）。必须包含至少一个 Ctrl / Alt / Shift / Win；Esc 取消录制。", Paint.Dim, 12, true);
        hotkeyTip.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(hotkeyTip);

        void RefreshHotkey()
        {
            if (string.IsNullOrWhiteSpace(hotkeyText)) { hotkeyShow.Text = "未录制"; hotkeyShow.Foreground = Paint.Dim; return; }
            if (DockHotkeys.TryParse(hotkeyText, out var hk))
            {
                hotkeyShow.Text = DockHotkeys.Display(hk) + "   (" + DockHotkeys.Format(hk) + ")";
                hotkeyShow.Foreground = Paint.Mint;
            }
            else
            {
                hotkeyShow.Text = hotkeyText;
                hotkeyShow.Foreground = Paint.White;
            }
        }
        RefreshHotkey();

        void StopRecording(string? message = null)
        {
            recording = false;
            record.Content = "录制…";
            if (message != null) SetHint(message);
        }

        string? HotkeyFromParts(ModifierKeys mods, string token)
        {
            var parts = new List<string>();
            if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            if (parts.Count == 0) return null;
            parts.Add(token);
            return string.Join("+", parts);
        }

        record.Click += (_, _) =>
        {
            if (recording) { StopRecording(); return; }
            recording = true;
            record.Content = "请按键…";
            SetHint("正在录制：按下带 Ctrl / Alt / Shift / Win 的组合键，或按住修饰键按鼠标中键 / 侧键；Esc 取消。", Paint.Amber);
        };
        clear.Click += (_, _) =>
        {
            StopRecording();
            hotkeyText = null;
            hotkeyCheck.IsChecked = false;
            RefreshHotkey();
        };

        // ---------- dialog shell ----------
        var actions = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var reset = new Button { Content = "恢复默认", Width = 92, Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
        reset.Tag = "dock-reset";
        DockPanel.SetDock(reset, Dock.Left);
        actions.Children.Add(reset);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", Width = 84, Height = 30, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "保存", Width = 84, Height = 30, IsDefault = true };
        save.Tag = "dock-save";
        right.Children.Add(cancel);
        right.Children.Add(save);
        actions.Children.Add(right);

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 10, 0)
        };

        var root = new DockPanel { Margin = new Thickness(22, 16, 18, 16) };
        DockPanel.SetDock(actions, Dock.Bottom);
        DockPanel.SetDock(hint, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(hint);
        root.Children.Add(scroll);

        var dialog = MakeDialog("窗口收纳设置", 720, 660, root);
        dialog.MinHeight = 560;
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { StopRecording("已取消录制。"); return; }
            var token = DockHotkeys.TokenFromWpfKey(e.Key);
            if (token == null) return;
            var text = HotkeyFromParts(Keyboard.Modifiers, token);
            if (text == null)
            {
                SetHint("全局热键需要包含至少一个修饰键（Ctrl / Alt / Shift / Win）。", Paint.Amber);
                return;
            }
            hotkeyText = text;
            hotkeyCheck.IsChecked = true;
            StopRecording();
            RefreshHotkey();
            SetHint("已录制全局热键：" + hotkeyText);
        };
        dialog.PreviewMouseDown += (_, e) =>
        {
            if (!recording) return;
            var token = e.ChangedButton switch
            {
                MouseButton.Middle => "MouseMiddle",
                MouseButton.XButton1 => "MouseX1",
                MouseButton.XButton2 => "MouseX2",
                _ => null
            };
            if (token == null) return;
            e.Handled = true;
            var text = HotkeyFromParts(Keyboard.Modifiers, token);
            if (text == null)
            {
                SetHint("鼠标热键需要同时按住 Ctrl / Alt / Shift / Win 至少一个修饰键。", Paint.Amber);
                return;
            }
            hotkeyText = text;
            hotkeyCheck.IsChecked = true;
            StopRecording();
            RefreshHotkey();
            SetHint("已录制全局热键：" + hotkeyText);
        };

        int ReadNumber(TextBox box, int fallback, int min, int max) =>
            int.TryParse(box.Text.Trim(), out int n) ? Math.Clamp(n, min, max) : fallback;

        reset.Click += (_, _) =>
        {
            foreach (var edge in DockEdges.All) edgeChecks[edge].IsChecked = edge == DockEdge.Right;
            autoCheck.IsChecked = true;
            hoverCheck.IsChecked = true;
            leaveBox.Text = DockPrefs.DefaultLeaveMs.ToString();
            hoverBox.Text = DockPrefs.DefaultHoverMs.ToString();
            animBox.Text = DockPrefs.DefaultAnimMs.ToString();
            undockBox.Text = DockPrefs.DefaultUndockDistance.ToString();
            barBox.Text = DockPrefs.DefaultBarWidth.ToString();
            hotkeyCheck.IsChecked = false;
            hotkeyText = null;
            StopRecording();
            RefreshHotkey();
            SetHint("已恢复默认值，点击「保存」后生效。");
        };

        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) =>
        {
            var edges = DockEdges.All.Where(e => edgeChecks[e].IsChecked == true).Select(DockEdges.Key).ToList();
            if (edges.Count == 0)
            {
                SetHint("至少启用一个收纳方向。", Paint.Amber);
                return;
            }
            if (hotkeyCheck.IsChecked == true && string.IsNullOrWhiteSpace(hotkeyText))
            {
                SetHint("请先录制全局热键，或取消勾选「启用全局热键」。", Paint.Amber);
                return;
            }
            library.DockEnabledEdges = edges;
            if (!edges.Contains(library.DockEdge)) library.DockEdge = edges[0];
            library.DockAutoCollapse = autoCheck.IsChecked == true;
            library.DockHoverExpand = hoverCheck.IsChecked == true;
            library.DockLeaveMs = ReadNumber(leaveBox, DockPrefs.DefaultLeaveMs, 0, 5000);
            library.DockHoverMs = ReadNumber(hoverBox, DockPrefs.DefaultHoverMs, 0, 2000);
            library.DockAnimMs = ReadNumber(animBox, DockPrefs.DefaultAnimMs, 0, 2000);
            library.DockUndockDistance = ReadNumber(undockBox, DockPrefs.DefaultUndockDistance, 0, 500);
            library.DockBarWidth = ReadNumber(barBox, DockPrefs.DefaultBarWidth, 16, 96);
            library.DockHotkey = hotkeyCheck.IsChecked == true ? hotkeyText : null;
            DockPrefs.Sanitize(library);
            SaveLibrary();
            ApplyDockPreferencesAfterEdit();
            dialog.DialogResult = true;
            dialog.Close();
        };

        dialog.ShowDialog();
    }

    void ApplyDockPreferencesAfterEdit()
    {
        dockSettingsOpen = false;
        bool ok = ApplyDockHotkey();
        if (!ok && dockHotkeyError != null) Status.Text = dockHotkeyError;
        if (dockPhase == DockPhase.None)
        {
            UpdateDockButton();
            return;
        }
        if (IsDockAnimating) FinishDockAnimation();
        if (!DockEdges.Enabled(library).Contains(dockEdge))
        {
            Undock();
            return;
        }
        var work = DockWorkArea();
        dockExpanded = DockGeometry.Flush(dockExpanded, dockEdge, work);
        dockBarRect = DockGeometry.BarRect(dockExpanded, dockEdge, library.DockBarWidth);
        if (dockPhase == DockPhase.Collapsed)
        {
            BuildDockBar(dockEdge);
            ApplyWindowRect(dockBarRect);
        }
        UpdateDockButton();
    }
}
