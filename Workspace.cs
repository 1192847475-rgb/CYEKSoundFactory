using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shell;

namespace CYEKSoundFactory;
public record ScanProgress(int Count, int Total, string Name);

public partial class MainWindow
{
    long busyId;
    double Scale = 1;
    long BeginBusy(string title, string details, bool cancellable = false)
    {
        BusyTitle.Text = title;
        CancelScan.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        Busy.Visibility = Visibility.Visible;
        SetProgress(null, details);
        return ++busyId;
    }
    void SetProgress(double? percent, string details)
    {
        Progress.IsIndeterminate = percent == null;
        Progress.Value = percent ?? 0;
        BusyValue.Text = percent == null ? "…" : $"{percent:0}%";
        BusyDetails.Text = details;
    }
    void EndBusy(long id)
    {
        if (busyId != id) return;
        busyId++;
        Busy.Visibility = Visibility.Collapsed;
        Progress.IsIndeterminate = false;
    }
    void CancelIndex(object sender, RoutedEventArgs e) => scan.Cancel();
    async Task<Clip> ReadAudio(string path, CancellationToken token, Func<bool> current)
    {
        long busy = 0;
        int last = 0;
        var name = Path.GetFileName(path);
        var report = new Progress<int>(p =>
        {
            last = p;
            if (busy != 0 && busyId == busy && !token.IsCancellationRequested) SetProgress(p, name);
        });
        // One decode at a time: rapid selection changes cancel the previous read
        // at the next chunk instead of stacking large temporary buffers.
        var read = Task.Run(async () =>
        {
            await DecodeGate.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                return WavePeaks.Prepare(SoundFile.Read(path, report, token), token);
            }
            finally { DecodeGate.Release(); }
        }, token);
        try
        {
            if (await Task.WhenAny(read, Task.Delay(90)) != read && current() && !token.IsCancellationRequested && !Busy.IsVisible)
            {
                busy = BeginBusy("正在加载音频", name);
                SetProgress(last, name);
            }
            var clip = await read;
            token.ThrowIfCancellationRequested();
            return clip;
        }
        finally { if (busy != 0) EndBusy(busy); }
    }
    void ApplyScale(int percent)
    {
        library.UiPercent = Math.Clamp(percent, 70, 125);
        Scale = library.UiPercent / 100d;
        Shell.LayoutTransform = new ScaleTransform(Scale, Scale);
        WindowChrome.GetWindowChrome(this).CaptionHeight = IsDockCollapsed ? 0 : 48 * Scale;
        LayoutWorkspace();
    }
    void MenuClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom, MinWidth = 198, FontSize = 14 };
        void Add(string title, Action action, bool? selected = null, string key = "")
        {
            var item = new MenuItem
            {
                Header = title,
                IsCheckable = selected.HasValue,
                IsChecked = selected == true,
                InputGestureText = key,
                Padding = new Thickness(10, 6, 16, 6)
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        MenuItem Sub(string title)
        {
            var parent = new MenuItem { Header = title, Padding = new Thickness(10, 6, 16, 6) };
            menu.Items.Add(parent);
            return parent;
        }
        void Child(MenuItem parent, string title, Action action, bool? selected = null, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = title,
                IsCheckable = selected.HasValue,
                IsChecked = selected == true,
                IsEnabled = enabled,
                Padding = new Thickness(10, 6, 16, 6)
            };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }
        void Sep() => menu.Items.Add(new Separator());
        switch (button.Tag as string)
        {
            case "General":
                Add("添加音效文件夹…", () => AddFolder(this, e));
                Add("刷新素材库", () => Refresh(this, e), null, "F5");
                Add("定位搜索框", () => { Search.Focus(); Search.SelectAll(); }, null, "Ctrl+F");
                Sep(); Add("打开拖出目录", OpenModeDirectory);
                Add("退出", Close); break;
            case "Layout":
                Add("全屏", () => FullWindow(this, e));
                Add("半屏", () => HalfWindow(this, e));
                Add("三分之一屏", () => ThirdWindow(this, e));
                Add("四分之一屏", () => QuarterWindow(this, e));
                Add("显示素材库目录", () => ToggleFolders(this, e), showFolders);
                Add("始终置于 DAW 上层", FlipTopmost, library.AlwaysOnTop);
                var dockMenu = Sub("窗口收纳");
                foreach (var edge in DockEdges.Enabled(library))
                {
                    var target = edge;
                    Child(dockMenu, "收纳到" + DockEdges.Label(target), () => DockToEdge(target), IsDockArmed && dockEdge == target);
                }
                Child(dockMenu, "取消收纳", Undock, null, IsDockArmed);
                Add("窗口收纳设置…", ShowDockSettings);
                Add("恢复默认布局", () => { library.Wide = new(); library.Narrow = new(); stacked = null; ApplyScale(100); SaveLibrary(); });
                Sep();
                foreach (int n in new[] { 70, 80, 90, 100, 110, 125 })
                    Add($"界面缩放    {n}%", () => { ApplyScale(n); SaveLibrary(); }, library.UiPercent == n);
                break;
            case "Theme":
                foreach (var style in Themes.All)
                    Add(style.Name, () => ChangeTheme(style.Id), library.ThemeId == style.Id);
                Sep();
                var motions = Sub("收纳动效");
                Child(motions, "跟随主题", () => ChangeMotion(null), library.MotionId == null);
                foreach (var motion in DockMotions.All)
                    Child(motions, motion.Label, () => ChangeMotion(motion.Id), library.MotionId == motion.Id);
                Add("减少动态效果", () => { library.ReduceMotion = !library.ReduceMotion; ApplyAppearance(); SaveLibrary(); }, library.ReduceMotion);
                Add("软件图标…", ShowIconPicker);
                Add("主题设置…", ShowThemeSettings); break;
            case "Settings":
                Add("软件图标…", ShowIconPicker);
                Add("选择时自动试听", () => { Auto.IsChecked = !library.Auto; AutoChanged(this, e); }, library.Auto);
                Add("启动时检查更新", () => { library.AutoUpdate = !library.AutoUpdate; SaveLibrary(); }, library.AutoUpdate);
                Add("启动时显示版本说明", () => { library.HideNotes = !library.HideNotes; SaveLibrary(); }, !library.HideNotes);
                Sep();
                var modes = Sub("存放模式");
                Child(modes, "REAPER 模式", () => SetExportMode(ExportModes.Reaper), library.ExportMode == ExportModes.Reaper);
                Child(modes, "固定存放模式", () => SetExportMode(ExportModes.Fixed), library.ExportMode == ExportModes.Fixed);
                Child(modes, "项目模式", () => SetExportMode(ExportModes.Project), library.ExportMode == ExportModes.Project);
                Add("固定存放模式设置…", ShowFixedModeSettings);
                Add("项目模式设置…", ShowProjectModeSettings);
                Add("REAPER 模式设置…", ShowReaperModeSettings);
                Sep(); Add("重置监听音量至 −12 dB", () => { Volume.Value = RackVolume.Value = -12; SaveLibrary(); }); break;
            case "About":
                Add("版本说明   " + Updates.Tag, ShowNotes);
                Add("检查更新…", () => CheckUpdates(this, e));
                Add("在 GitHub 查看项目", () => OpenWeb("")); break;
            case "Help":
                Add("操作指南和快捷键", () => Help(this, e), null, "F1");
                Add("反馈问题", () => OpenWeb("/issues"));
                Add("下载历史版本", () => OpenWeb("/releases")); break;
        }
        menu.IsOpen = true;
    }
    void OpenWeb(string suffix)
    {
        try { Process.Start(new ProcessStartInfo("https://github.com/" + Updates.Repo + suffix) { UseShellExecute = true }); }
        catch (Exception error) { Status.Text = error.Message; }
    }
}
