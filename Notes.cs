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
            Background = Paint.Color("#1B1F28"),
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
        Line(Updates.Tag + "  测试版", 26, Paint.White);
        Line("浏览与试听", 15, Paint.Mint, 20);
        Line("文件夹检索和星级评分，选区独立循环，实时 LUFS-M 与 dBFS 电平表。", 14, Paint.White);
        Line("编辑与拖出", 15, Paint.Mint, 16);
        Line("反转、音分移调、时间拉伸、双切 EQ 和动态处理。拖出选区即可生成 24 位 WAV。", 14, Paint.White);
        Line("界面与更新", 15, Paint.Mint, 16);
        Line("在「布局」中调整界面缩放。点击左上角软件名称检查 GitHub 新版本。更新前请另存加工结果。", 14, Paint.White);
        var skip = new CheckBox { Content = "以后都不提示", Foreground = Paint.White, IsChecked = library.HideNotes, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 25, 0, 15) };
        panel.Children.Add(skip);
        var ok = new Button { Content = "确定", Width = 124, Height = 36, IsDefault = true, Focusable = true, HorizontalAlignment = HorizontalAlignment.Center, Background = Paint.Mint, Foreground = Paint.Bg };
        ok.Click += (_, _) => { library.HideNotes = skip.IsChecked == true; SaveLibrary(); dialog.DialogResult = true; };
        panel.Children.Add(ok);
        dialog.ShowDialog();
    }
}
