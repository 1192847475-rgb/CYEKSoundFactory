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
        Line("存放模式：设置 → 存放模式提供 REAPER 模式、固定存放模式、项目模式三种互不影响的方式，切换不迁移旧文件。", 14, Paint.White);
        Line("REAPER 模式：在「设置 → REAPER 模式设置…」安装桥接脚本并重启 REAPER；拖出时直接把 WAV 写入当前活动工程的媒体目录（由 REAPER 管理，工程清理用 REAPER 的「清理当前工程目录」）。底部状态栏提供 REAPER 检测按钮；未检测到 REAPER、桥接未生效或工程未保存时提示原因并拒绝拖出。拖到另一个工程标签页时，若 REAPER 已自动复制到目标工程媒体目录则清理原工程预放副本，否则保留文件避免工程缺素材。", 14, Paint.White);
        Line("固定存放模式：管理多个固定位置（当前位置用于拖出，每行勾选是否参与自动清理，默认全选）；移除位置可选仅移除列表或移除列表并清理文件夹；清理可选勾选位置或全部位置的 7 天 / 30 天 / 全部清理，固定项保护、占用中跳过。旧版拖出目录与拖出文件管理自动迁移进来。", 14, Paint.White);
        Line("项目模式：底部状态栏随时选择当前项目目录，或展开最近存放位置快速切换；自由存放、由用户手动管理、不参与自动清理；目录与固定位置相同或互为父子时会被拦截并提示切换模式。", 14, Paint.White);
        Line("编辑与拖出", 15, Paint.Mint, 16);
        Line("反转、音分移调、时间拉伸、双切 EQ（低切 / 高切各自可调频率、Q 与斜率）和动态处理。拖出选区即可生成 24 位 WAV。", 14, Paint.White);
        Line("窗口收纳：标题栏图钉或「布局 → 窗口收纳」可把窗口贴到屏幕边缘，鼠标离开后自动收成细边条，悬停或点击边条再拉出；「窗口收纳设置…」可启用方向、调整延迟与动画、边条宽度并录制全局热键（默认关闭）。", 14, Paint.White);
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
