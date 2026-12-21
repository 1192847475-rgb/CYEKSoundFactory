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
        Line("本次更新", 15, Paint.Mint, 20);
        Line("拖出目录与文件管理：拖出 WAV 前需先在「设置 → 拖出目录…」选择保存目录；未设置时拖出会先提醒选择。拖出文件按内容哈希命名（同一样本、同样参数复用同一文件），取消拖出或拖回加工区不留下新文件。", 14, Paint.White);
        Line("「设置 → 拖出文件管理…」可查看拖出文件数量、占用与最近使用时间，固定重要文件，按 7 天 / 30 天或全部清理（清理前二次确认、占用中的文件自动跳过，固定项受保护）；可选自动清理 7–180 天前未使用且未固定的文件（默认关闭，下次启动时执行）。", 14, Paint.White);
        Line("双切 EQ 增加 Q 值：低切、高切各有独立 Q（0.25–12，默认 0.71，6 dB/oct 时变暗）；主界面「共振」旋钮同时设置两侧 Q，面板内可分别微调，撤销重做与工作区恢复均包含两侧 Q。", 14, Paint.White);
        Line("定位文件夹修复：开启「始终置于 DAW 上层」时，用资源管理器打开目标前会临时让出置顶，目标窗口显示后再恢复；虚拟分类文件夹定位项继续置灰。", 14, Paint.White);
        Line("编辑与拖出", 15, Paint.Mint, 16);
        Line("反转、音分移调、时间拉伸、双切 EQ（低切 / 高切各自可调频率、Q 与斜率）和动态处理。拖出选区即可生成 24 位 WAV。", 14, Paint.White);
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
