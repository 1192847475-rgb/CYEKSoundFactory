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
        Line("文件夹按层级浏览：左侧文件夹树默认折叠，点击后在右侧列表顶部显示子文件夹，双击进入下一层；列表上方「上一级」按钮（单击）或 Backspace / Alt+↑ 返回上一级；右侧进入子文件夹不会展开或改变左侧文件夹树，启动恢复或导入时会展开并选中当前浏览的文件夹；列表显示完整文件名；可在文件夹区右键新建/重命名（F2）软件内分类文件夹并拖拽归类，右侧列表的文件夹行与音效右键均可加入快速访问或定位文件夹（快速访问以文件夹为主；「定位到文件夹」用文件资源管理器打开所在文件夹，对音效会选中该文件，虚拟分类文件夹的定位项置灰；单击快捷方式仍在列表内定位）。", 14, Paint.White);
        Line("切换到其他软件时自动暂停播放；波形白线为播放起点，黄线为播放位置；半屏按钮单击靠左、Shift 单击靠右。", 14, Paint.White);
        Line("加工区支持撤销 / 重做（Ctrl+Z / Ctrl+Y）。素材可添加标签、备注和收藏，搜索框同时匹配标签与备注。列表新增「通道」列，波形按声道上下排列；播放缓冲加长减少卡顿，大素材库扫描更快。波形缩略图会缓存，退出时自动保存工作区并在下次启动恢复。", 14, Paint.White);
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
