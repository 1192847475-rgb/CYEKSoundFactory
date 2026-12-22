using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    ExportStore exportStore = ExportManager.Load();
    internal Func<string?, string?>? exportDirectoryPicker = null;
    internal Action<string>? exportNotice = null;
    internal string? lastExportPath;
    internal bool lastExportExisted;
    internal string lastExportMode = ExportModes.Fixed;
    internal string? lastExportProject;
    double lastReaperBridgeTime;
    bool internalDrop;

    static string SaveFilename(Clip clip, bool rack) =>
        $"{ExportManager.SafeName(clip.Name)}_{(rack ? "FX" : "Clip")}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.wav";

    void NotifyStorage(string message)
    {
        if (exportNotice != null) exportNotice(message);
        else MessageBox.Show(this, message, "CYEKSoundFactory", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    string? PickStorageFolder(string? initial, string title)
    {
        if (exportDirectoryPicker != null) return exportDirectoryPicker(initial);
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    // ---------- 固定存放模式 ----------
    internal bool AddFixedFromPicker(string picked, out ExportLocation? location)
    {
        location = null;
        string full = ExportStorage.NormPath(picked);
        if (ExportStorage.FixedConflict(library, full) is { } conflict)
        {
            NotifyStorage(conflict);
            Status.Text = conflict;
            return false;
        }
        bool isNew = !library.ExportLocations.Any(l => string.Equals(ExportStorage.NormPath(l.Path), full, StringComparison.OrdinalIgnoreCase));
        location = ExportStorage.AddFixed(library, full);
        library.CurrentExportLocation = location.Id;
        SaveLibrary();
        UpdateModeUi();
        Status.Text = (isNew ? "已添加固定存放位置  " : "当前固定存放位置  ") + location.Path;
        return true;
    }

    bool EnsureFixedTarget()
    {
        var current = ExportStorage.CurrentFixed(library);
        if (current != null && Directory.Exists(current.Path)) return true;
        bool missing = current != null;
        NotifyStorage(missing ? "之前设置的固定存放位置已不存在，请重新选择保存拖出 WAV 的目录。" : "还没有设置固定存放位置。");
        string? picked = PickStorageFolder(missing ? current!.Path : null, "选择固定存放位置");
        if (!string.IsNullOrWhiteSpace(picked) && AddFixedFromPicker(picked, out _)) return true;
        Status.Text = "未设置固定存放位置，无法拖出 WAV。可在「设置 → 固定存放模式设置…」中添加。";
        return false;
    }

    DataObject ExportFixed(Clip clip, bool rack)
    {
        var location = ExportStorage.CurrentFixed(library);
        if (location == null || !Directory.Exists(location.Path))
            throw new InvalidOperationException("请先在「设置 → 固定存放模式设置…」中添加并选择固定存放位置。");
        string directory = Path.GetFullPath(location.Path);
        Directory.CreateDirectory(directory);
        string hash = ExportManager.Hash(clip);
        long expected = ExportManager.ExpectedBytes(clip);
        var reusable = ExportManager.FindReusable(exportStore, directory, hash, expected);
        string path;
        bool existed;
        if (reusable != null)
        {
            path = reusable.Path;
            existed = true;
        }
        else
        {
            string candidate = Path.Combine(directory, ExportManager.FileName(clip, rack, hash));
            existed = File.Exists(candidate) && new FileInfo(candidate).Length == expected;
            if (!existed) ExportManager.WriteClip(candidate, clip);
            path = candidate;
        }
        ExportManager.Record(exportStore, path, clip, rack, hash, DateTime.UtcNow);
        lastExportMode = ExportModes.Fixed;
        lastExportProject = null;
        lastExportPath = path;
        lastExportExisted = existed;
        return new DataObject(DataFormats.FileDrop, new[] { path });
    }

    // ---------- 项目模式 ----------
    internal bool SetProjectDirectory(string picked)
    {
        string full = ExportStorage.NormPath(picked);
        if (ExportStorage.ProjectConflict(library, full) is { } conflict)
        {
            NotifyStorage(conflict);
            Status.Text = conflict;
            return false;
        }
        ExportStorage.RememberProjectDirectory(library, full);
        SaveLibrary();
        UpdateModeUi();
        Status.Text = "项目目录  " + full;
        return true;
    }

    bool EnsureProjectTarget()
    {
        if (!string.IsNullOrWhiteSpace(library.ProjectDirectory) && Directory.Exists(library.ProjectDirectory)) return true;
        bool missing = !string.IsNullOrWhiteSpace(library.ProjectDirectory);
        NotifyStorage(missing ? "之前设置的项目目录已不存在，请重新选择。" : "还没有设置项目目录。");
        string? initial = missing ? library.ProjectDirectory : library.ProjectHistory.FirstOrDefault(Directory.Exists);
        string? picked = PickStorageFolder(initial, "选择项目存放目录");
        if (!string.IsNullOrWhiteSpace(picked) && SetProjectDirectory(picked)) return true;
        Status.Text = "未设置项目目录，无法拖出 WAV。可在底部状态栏或「设置 → 项目模式设置…」中选择。";
        return false;
    }

    DataObject ExportProject(Clip clip, bool rack)
    {
        if (string.IsNullOrWhiteSpace(library.ProjectDirectory))
            throw new InvalidOperationException("请先设置项目目录（底部状态栏或「设置 → 项目模式设置…」）。");
        string directory = Path.GetFullPath(library.ProjectDirectory);
        if (ExportStorage.ProjectConflict(library, directory) is { } conflict)
            throw new InvalidOperationException(conflict);
        Directory.CreateDirectory(directory);
        string hash = ExportManager.Hash(clip);
        long expected = ExportManager.ExpectedBytes(clip);
        string path = Path.Combine(directory, ExportManager.FileName(clip, rack, hash));
        bool existed = File.Exists(path) && new FileInfo(path).Length == expected;
        if (!existed) ExportManager.WriteClip(path, clip);
        lastExportMode = ExportModes.Project;
        lastExportProject = null;
        lastExportPath = path;
        lastExportExisted = existed;
        return new DataObject(DataFormats.FileDrop, new[] { path });
    }

    // ---------- REAPER 模式 ----------
    internal string ReaperRejectReason(ReaperStatus status)
    {
        if (!status.Running && !status.Fresh) return "未检测到正在运行的 REAPER，请先打开 REAPER 或切换存放模式。";
        if (!status.Installed && !status.Fresh) return "尚未安装 REAPER 桥接脚本，请在「设置 → REAPER 模式设置…」中安装并重启 REAPER。";
        if (!status.Fresh) return "REAPER 桥接脚本尚未生效，请重启 REAPER 后再试。";
        if (status.Active == null) return "当前 REAPER 工程尚未保存，请先按 Ctrl+S 保存工程后再拖出。";
        if (!status.Connected) return "无法读取当前 REAPER 工程的媒体目录。";
        return "";
    }

    bool EnsureReaperTarget()
    {
        var status = ReaperBridge.Detect(library);
        if (status.Connected) return true;
        string reason = ReaperRejectReason(status);
        NotifyStorage(reason);
        Status.Text = reason;
        return false;
    }

    DataObject ExportReaper(Clip clip, bool rack)
    {
        var status = ReaperBridge.Detect(library);
        if (!status.Connected) throw new InvalidOperationException(ReaperRejectReason(status));
        string directory = Path.GetFullPath(status.MediaDirectory!);
        Directory.CreateDirectory(directory);
        string hash = ExportManager.Hash(clip);
        long expected = ExportManager.ExpectedBytes(clip);
        string path = Path.Combine(directory, ExportManager.FileName(clip, rack, hash));
        bool existed = File.Exists(path) && new FileInfo(path).Length == expected;
        if (!existed) ExportManager.WriteClip(path, clip);
        lastExportMode = ExportModes.Reaper;
        lastExportProject = status.Active!.Path;
        lastReaperBridgeTime = status.State?.Time ?? 0;
        lastExportPath = path;
        lastExportExisted = existed;
        return new DataObject(DataFormats.FileDrop, new[] { path });
    }

    internal bool EnsureExportTarget() => library.ExportMode switch
    {
        ExportModes.Project => EnsureProjectTarget(),
        ExportModes.Reaper => EnsureReaperTarget(),
        _ => EnsureFixedTarget()
    };

    public DataObject ExportForDrag(Clip clip, bool rack) => library.ExportMode switch
    {
        ExportModes.Project => ExportProject(clip, rack),
        ExportModes.Reaper => ExportReaper(clip, rack),
        _ => ExportFixed(clip, rack)
    };

    void VerifyReaperDrop(string path, bool existed, string expectedProject, double baseline)
    {
        ReaperBridgeState? state = null;
        int budget = ReaperBridge.VerifyDelayMs <= 0 ? 0 : ReaperBridge.VerifyDelayMs + 900;
        long deadline = Environment.TickCount64 + budget;
        do
        {
            if (ReaperBridge.VerifyDelayMs > 0) Thread.Sleep(120);
            state = ReaperBridge.Read();
            if (state != null && state.Time > baseline && ReaperBridge.IsFresh(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) break;
        } while (Environment.TickCount64 < deadline);

        if (state == null || !ReaperBridge.IsFresh(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            Status.Text = "已拖出 WAV：暂未读取到 REAPER 状态，文件已保留。";
            return;
        }
        ReaperBridgeProject? receiver = null;
        if (!string.IsNullOrWhiteSpace(state.Active))
            receiver = state.Projects.FirstOrDefault(p => string.Equals(p.Path, state.Active, StringComparison.OrdinalIgnoreCase));
        if (receiver == null)
        {
            Status.Text = "已拖出 WAV：REAPER 当前工程尚未保存，文件已保留。";
            return;
        }
        if (string.Equals(receiver.Path, expectedProject, StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "已拖入 REAPER：" + receiver.DisplayName;
            return;
        }
        // Point 5: dropped into another project tab. If REAPER copied the file into
        // the receiver's media folder, our preselected copy is unused and removable;
        // otherwise keep it so the receiving project never loses its media.
        var result = ReaperBridge.VerifyDrop(expectedProject, path, existed, receiver);
        Status.Text = result.Message;
    }

    void FinishDrag(bool dropped)
    {
        var path = lastExportPath;
        bool existed = lastExportExisted;
        string mode = lastExportMode;
        string? expected = lastExportProject;
        double baseline = lastReaperBridgeTime;
        lastExportPath = null;
        lastExportExisted = false;
        lastExportProject = null;
        lastExportMode = ExportModes.Fixed;
        lastReaperBridgeTime = 0;
        if (path == null) return;
        if (!dropped)
        {
            if (existed) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { return; }
            ExportManager.Remove(exportStore, path);
            return;
        }
        if (mode == ExportModes.Reaper && expected != null)
            VerifyReaperDrop(path, existed, expected, baseline);
    }

    ExportCleanResult CleanExportsNow(int days, bool all, bool allLocations = false)
    {
        var directories = allLocations ? ExportManager.ManagedDirectories(library) : ExportManager.CheckedDirectories(library);
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, days));
        var result = ExportManager.Clean(exportStore, directories, cutoff, all);
        if (result.Deleted > 0 || result.Locked > 0)
            Status.Text = $"已清理 {result.Deleted} 个拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）" +
                (result.Locked > 0 ? $"，跳过 {result.Locked} 个占用文件" : "");
        return result;
    }

    void RunAutoCleanExports()
    {
        if (!library.AutoCleanExports) return;
        int days = Math.Clamp(library.ExportRetentionDays <= 0 ? 30 : library.ExportRetentionDays, 1, 3650);
        var result = ExportManager.Clean(exportStore, ExportManager.CheckedDirectories(library), DateTime.UtcNow.AddDays(-days), false);
        if (result.Deleted > 0)
            Status.Text = $"已自动清理 {result.Deleted} 个过期拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）";
    }
}
