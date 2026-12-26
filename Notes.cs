using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CYEKSoundFactory;
public partial class MainWindow
{
    void ShowNotes()
    {
        var panel = new StackPanel { Margin = new Thickness(28, 22, 28, 24) };
        var dialog = new Window
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 510,
            Title = "音效工厂 · 版本说明",
            Background = Themes.Ink("Panel"),
            Foreground = Paint.White,
            Content = panel,
            ShowInTaskbar = false,
            FontFamily = FontFamily,
            FontSize = 14
        };
        void Line(string text, int size, Brush ink, int gap = 8) =>
            panel.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = ink,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, gap, 0, 0)
            });
        Line("CYEKSoundFactory    /    音效工厂", 16, Paint.Mint, 0);
        Line(Updates.BuildLabel, 26, Paint.White);
        Line("本次更新", 15, Paint.Mint, 20);
        Line("参数 EQ：最多 24 个频点（含固定低切与高切），支持钟形、低架、高架、陷波、带通与低切 / 高切。右键空白处加点，拖动调频率与增益，滚轮调 Q，右键频点切换类型、声道或旁通。", 14, Paint.White);
        Line("声道路由：立体声可按 Stereo、Left、Right、Mid、Side 独立处理；点「放大」对照原始与加工频谱，Ctrl+Z / Ctrl+Y 撤销重做。", 14, Paint.White);
        Line("编辑与拖出", 15, Paint.Mint, 16);
        Line("保留九款主题与图标、窗口收纳与全局热键等全部功能。拖出选区可生成 24 位 WAV。", 14, Paint.White);
        Line("窗口收纳：标题栏图钉或「布局 → 窗口收纳」可把窗口贴到屏幕边缘，鼠标离开后自动收成细边条，悬停或点击边条再拉出；「窗口收纳设置…」可启用方向、调整延迟与动画、边条宽度并录制全局热键（默认关闭）。", 14, Paint.White);
        Line("界面与更新", 15, Paint.Mint, 16);
        Line("在「布局」中调整界面缩放。点击左上角软件名称检查 GitHub 新版本。更新前请另存加工结果。", 14, Paint.White);
        var skip = new CheckBox { Content = "以后都不提示", Foreground = Paint.White, IsChecked = library.HideNotes, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 25, 0, 15) };
        panel.Children.Add(skip);
        var ok = new Button { Content = "确定", Width = 124, Height = 36, IsDefault = true, Focusable = true, HorizontalAlignment = HorizontalAlignment.Center, Background = Themes.Ink("Accent"), Foreground = Themes.Ink("OnAccent") };
        ok.Click += (_, _) => { library.HideNotes = skip.IsChecked == true; SaveLibrary(); dialog.DialogResult = true; };
        panel.Children.Add(ok);
        dialog.ShowDialog();
    }
}
