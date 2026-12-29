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
        Line("从预览或加工区拖出 WAV 时，CYEK Studio 可读取选区起止、采样率、声道和来源区。原素材库路径及加工参数留在本机。", 14, Paint.White);
        Line("在 Studio 里先保存工程，切到音效模式，再将 WAV 拖入编排网格。点击「素材来源」查看本次导出的选区。", 14, Paint.White);
        Line("素材库与搜索", 15, Paint.Mint, 16);
        Line("支持按时长、采样率、声道和缺失标记筛选，优化大库搜索、排序和波形缓存。按 Ctrl+I 查看结果统计。", 14, Paint.White);
        Line("原有项目模式、固定存放模式及 REAPER 拖出流程继续可用。", 14, Paint.White);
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
