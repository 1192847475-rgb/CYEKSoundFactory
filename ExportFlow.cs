using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    readonly ExportStore exportStore = ExportManager.Load();
    internal Func<string?, string?>? exportDirectoryPicker = null;
    internal Action<string>? exportNotice = null;
    PreparedWave? publishedWave;
    bool managingExports;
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

    bool EnsureFixedTarget(bool unavailable = false)
    {
        var current = ExportStorage.CurrentFixed(library);
        if (!unavailable && current != null && Directory.Exists(current.Path)) return true;
        bool missing = current != null;
        NotifyStorage(missing ? "之前设置的固定存放位置已不存在，请重新选择保存拖出 WAV 的目录。" : "还没有设置固定存放位置。");
        string? picked = PickStorageFolder(null, "选择固定存放位置");
        if (!string.IsNullOrWhiteSpace(picked) && AddFixedFromPicker(picked, out _)) return true;
        Status.Text = "未设置固定存放位置，无法拖出 WAV。可在「设置 → 固定存放模式设置…」中添加。";
        return false;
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

    bool EnsureProjectTarget(bool unavailable = false)
    {
        if (!unavailable && !string.IsNullOrWhiteSpace(library.ProjectDirectory) && Directory.Exists(library.ProjectDirectory)) return true;
        bool missing = !string.IsNullOrWhiteSpace(library.ProjectDirectory);
        NotifyStorage(missing ? "之前设置的项目目录已不存在，请重新选择。" : "还没有设置项目目录。");
        string? initial = unavailable || missing ? null : library.ProjectHistory.FirstOrDefault(Directory.Exists);
        string? picked = PickStorageFolder(initial, "选择项目存放目录");
        if (!string.IsNullOrWhiteSpace(picked) && SetProjectDirectory(picked)) return true;
        Status.Text = "未设置项目目录，无法拖出 WAV。可在底部状态栏或「设置 → 项目模式设置…」中选择。";
        return false;
    }

    // ---------- REAPER 模式 ----------
    internal string ReaperRejectReason(ReaperStatus status)
    {
        if (!status.Running && !status.Fresh) return "未检测到正在运行的 REAPER，请先打开 REAPER 或切换存放模式。";
        if (!status.Installed && !status.Fresh) return "尚未安装 REAPER 桥接脚本，请在「设置 → REAPER 模式设置…」中安装并重启 REAPER。";
        if (!status.Fresh) return "REAPER 桥接脚本尚未生效，请重启 REAPER 后再试。";
        if (status.Active is not { Saved: true }) return "当前 REAPER 工程尚未保存，请先按 Ctrl+S 保存工程后再拖出。";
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

    internal bool EnsureExportTarget() => library.ExportMode switch
    {
        ExportModes.Project => EnsureProjectTarget(),
        ExportModes.Reaper => EnsureReaperTarget(),
        _ => EnsureFixedTarget()
    };

    CancellationTokenSource? bridgeCheck;
    CancellationTokenSource? exportJob;
    bool closeAfterExport;
    sealed record DragTarget(string Directory, string Mode, string? Project = null, double Heartbeat = 0);
    sealed record PreparedWave(Clip Clip, string Path, bool Existed, DragTarget Target, int StartFrame, bool Rack, bool Referenced = false);

    DragTarget CaptureTarget(ReaperStatus? detected = null)
    {
        // Serialize cancellation with the final compare-and-delete of an older drop.
        lock (ReaperBridge.DropGate) bridgeCheck?.Cancel();
        if (library.ExportMode == ExportModes.Reaper)
        {
            var status = detected ?? ReaperBridge.Detect(library);
            if (!status.Connected) throw new InvalidOperationException(ReaperRejectReason(status));
            return new(Path.GetFullPath(status.MediaDirectory!), ExportModes.Reaper, status.Active!.Path, status.State!.Time);
        }
        if (library.ExportMode == ExportModes.Project)
        {
            if (string.IsNullOrWhiteSpace(library.ProjectDirectory)) throw new InvalidOperationException("请先设置项目目录。");
            if (ExportStorage.ProjectConflict(library, library.ProjectDirectory) is { } conflict)
                throw new InvalidOperationException(conflict);
            return new(Path.GetFullPath(library.ProjectDirectory), ExportModes.Project);
        }
        var location = ExportStorage.CurrentFixed(library);
        if (location == null)
            throw new InvalidOperationException("请先在「设置 → 固定存放模式设置…」中添加并选择固定存放位置。");
        if (ExportStorage.FixedConflict(library, location.Path) is { } overlap) throw new InvalidOperationException(overlap);
        return new(Path.GetFullPath(location.Path), ExportModes.Fixed);
    }

    PreparedWave PrepareWave(DragTarget target, Clip audio, double a, double b, bool rack, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clip = audio.Slice(a, b);
        string hash = ExportManager.Hash(clip, token);
        if (target.Mode == ExportModes.Reaper) Directory.CreateDirectory(target.Directory);
        else if (!Directory.Exists(target.Directory)) throw new DirectoryNotFoundException("存放目录已不存在或无法访问。");
        bool managed = target.Mode == ExportModes.Fixed;
        var reusable = managed ? ExportManager.FindReusable(exportStore, target.Directory, hash, ExportManager.ExpectedBytes(clip)) : null;
        var path = reusable?.Path ?? Path.Combine(target.Directory, ExportManager.FileName(clip, rack, hash));
        bool existed = File.Exists(path);
        if (existed && !SoundFile.SameWave(path, clip, token))
            throw new IOException("同名文件内容不同，已保留原文件。请另存为新文件。");
        token.ThrowIfCancellationRequested();
        if (!existed) ExportManager.WriteClip(path, clip, token);
        try
        {
            if (managed && (!existed || reusable?.Managed == true))
                ExportManager.Record(exportStore, path, clip, rack, hash, DateTime.UtcNow);
            // Slice uses nearest-even rounding in the rendered buffer, before cropping.
            int start = Math.Clamp((int)Math.Round(a * audio.Frames), 0, audio.Frames - 1);
            return new(clip, path, existed, target, start, rack);
        }
        catch
        {
            if (!existed && File.Exists(path) && SoundFile.SameWave(path, clip, default)) File.Delete(path);
            throw;
        }
    }

    DataObject PublishWave(PreparedWave wave)
    {
        Dispatcher.VerifyAccess();
        publishedWave = wave;
        return CyekWaveDrop.Create(wave.Path, wave.Clip, wave.StartFrame, wave.Rack);
    }

    public DataObject ExportForDrag(Clip clip, bool rack)
    {
        Dispatcher.VerifyAccess();
        if (exportJob != null || managingExports) throw new InvalidOperationException("正在准备导出。");
        return PublishWave(PrepareWave(CaptureTarget(), clip, 0, 1, rack, default));
    }

    async Task<PreparedWave> PrepareDragAsync(Clip audio, double a, double b, bool rack, CancellationToken token)
    {
        ReaperStatus? status = null;
        if (library.ExportMode == ExportModes.Reaper)
        {
            var config = new Library { ReaperResourceDir = library.ReaperResourceDir };
            status = await Task.Run(() => ReaperBridge.Detect(config), token);
            token.ThrowIfCancellationRequested();
            if (library.ExportMode != ExportModes.Reaper) throw new OperationCanceledException();
            if (!status.Connected)
            {
                var message = ReaperRejectReason(status);
                NotifyStorage(message);
                throw new InvalidOperationException(message);
            }
        }
        var target = CaptureTarget(status);
        var wave = await Task.Run(() => PrepareWave(target, audio, a, b, rack, token), token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (target.Mode == ExportModes.Reaper)
            {
                var latest = await Task.Run(ReaperBridge.Read, token);
                if (!ReaperBridge.SameTarget(latest, target.Project!, target.Directory, target.Heartbeat))
                    throw new InvalidOperationException("REAPER 工程已切换或心跳已失效，请重新拖出。");
                wave = wave with
                {
                    Target = target with { Heartbeat = latest!.Time },
                    Referenced = latest.Projects.Any(p => p.References(Path.GetFileName(wave.Path)))
                };
            }
            token.ThrowIfCancellationRequested();
            var directory = target.Mode == ExportModes.Project ? library.ProjectDirectory : ExportStorage.CurrentFixed(library)?.Path;
            if (target.Mode != library.ExportMode || target.Mode != ExportModes.Reaper &&
                (directory == null || !string.Equals(Path.GetFullPath(directory), target.Directory, StringComparison.OrdinalIgnoreCase)))
                throw new OperationCanceledException();
            return wave;
        }
        catch
        {
            await Task.Run(() => UndoWave(wave));
            throw;
        }
    }

    async Task VerifyReaperDrop(string path, bool existed, string expectedProject, double baseline)
    {
        lock (ReaperBridge.DropGate) bridgeCheck?.Cancel();
        using var check = bridgeCheck = new();
        var token = check.Token;
        var previous = Status.Text;
        try
        {
            int budget = ReaperBridge.VerifyDelayMs <= 0 ? 0 : ReaperBridge.VerifyDelayMs + 900;
            long deadline = Environment.TickCount64 + budget;
            do
            {
                if (budget > 0) await Task.Delay(120, token);
                var state = budget == 0 ? ReaperBridge.Read() : await Task.Run(ReaperBridge.Read, token);
                if (state == null || state.Time <= baseline ||
                    !ReaperBridge.IsFresh(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) continue;
                var receiver = state.Projects.FirstOrDefault(p => string.Equals(p.Path, state.Active, StringComparison.OrdinalIgnoreCase));
                bool ambiguous = state.Projects.Any(p => p != receiver && p.References(Path.GetFileName(path)));
                string Verify() => receiver is not { Saved: true }
                    ? "已拖出 WAV：REAPER 当前工程尚未保存，文件已保留。"
                    : ReaperBridge.VerifyDrop(expectedProject, path, existed || ambiguous, receiver, token).Message;
                var message = budget == 0 ? Verify() : await Task.Run(Verify, token);
                if (!token.IsCancellationRequested && Status.Text == previous) Status.Text = message;
                return;
            } while (Environment.TickCount64 < deadline);
            if (!token.IsCancellationRequested && Status.Text == previous)
                Status.Text = "已拖出 WAV：暂未读取到新的 REAPER 状态，文件已保留。";
        }
        catch (OperationCanceledException) { }
        finally { if (bridgeCheck == check) bridgeCheck = null; }
    }

    // The dispatcher owns the drag state. Workers receive an immutable
    // snapshot and have exclusive access to the store until EndExport.
    Task FinishDrag(bool dropped)
    {
        Dispatcher.VerifyAccess();
        var wave = publishedWave;
        publishedWave = null;
        if (wave == null) return Task.CompletedTask;
        if (!dropped)
        {
            if (exportJob != null) return Task.Run(() => UndoWave(wave));
            UndoWave(wave);
        }
        else if (wave.Target.Project is { } expected)
        {
            // Ignore heartbeats produced while the mouse was still moving.
            double baseline = exportJob == null ? wave.Target.Heartbeat : Math.Max(wave.Target.Heartbeat, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _ = VerifyReaperDrop(wave.Path, wave.Existed || wave.Referenced, expected, baseline);
        }
        return Task.CompletedTask;
    }

    void UndoWave(PreparedWave wave)
    {
        if (wave.Existed || wave.Referenced) return;
        // An external editor may have replaced the file during the drag.
        if (File.Exists(wave.Path))
        {
            if (!SoundFile.SameWave(wave.Path, wave.Clip, default)) return;
            File.Delete(wave.Path);
        }
        if (wave.Target.Mode == ExportModes.Fixed) ExportManager.Remove(exportStore, wave.Path);
    }

    async Task RunAutoCleanExports()
    {
        if (!library.AutoCleanExports || exportJob != null || managingExports) return;
        using var job = exportJob = new();
        int days = Math.Clamp(library.ExportRetentionDays <= 0 ? 30 : library.ExportRetentionDays, 1, 3650);
        var dirs = ExportManager.CheckedDirectories(library);
        try
        {
            var result = await Task.Run(() => ExportManager.Clean(exportStore, dirs, DateTime.UtcNow.AddDays(-days), false, job.Token, managedOnly: true));
            if (result.Deleted > 0)
                Status.Text = $"已自动清理 {result.Deleted} 个过期拖出文件（{ExportManager.FormatSize(result.FreedBytes)}）";
        }
        catch (OperationCanceledException) { Status.Text = "已停止清理"; }
        catch (Exception ex) { Status.Text = "自动清理失败  " + ex.Message; }
        finally { EndExport(); }
    }
}
