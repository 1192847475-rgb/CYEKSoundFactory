using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace CYEKSoundFactory;

public record Release(string Tag, string File, string Digest, long Bytes);

public static class Updates
{
    public const string Repo = "1192847475-rgb/CYEKSoundFactory";
    public const string Tag = "v0.1.7beta";
#if DEBUG
    public const string BuildLabel = Tag + " · Debug";
#else
    public const string BuildLabel = Tag;
#endif
    public const string ProgramName = "CYEKSoundFactory.exe";
    const long Limit = 128L * 1024 * 1024;
    static readonly HttpClient web = new() { Timeout = TimeSpan.FromMinutes(4) };
    static Updates() { web.DefaultRequestHeaders.UserAgent.ParseAdd("CYEKSoundFactory/0.1"); }
    public static readonly string[] Files = [ProgramName,
        "CYEKSoundFactory.dll",
        "CYEKSoundFactory.runtimeconfig.json",
        "CYEKSoundFactory.deps.json",
        "SoundTouch.Net.dll",
        "NAudio.Core.dll",
        "NAudio.WinMM.dll",
        "libsndfile_x64.dll",
        "COPYING",
        "LICENSE",
        "NAudio-LICENSE.txt",
        "THIRD-PARTY.md"];
    public static Version? Order(string tag)
    {
        var m = Regex.Match(tag, @"^v(\d{1,5})\.(\d{1,5})(?:\.(\d{1,5}))?(?:-?beta\.?(\d{0,5}))?$");
        if (!m.Success) return null;
        int Part(int i) => int.TryParse(m.Groups[i].Value, out var n) ? n : 0;
        return new Version(Part(1), Part(2), Part(3), m.Groups[4].Success ? Part(4) : 100000);
    }

    public static async Task<Release?> Latest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        try
        {
            var json = await web.GetStringAsync($"https://api.github.com/repos/{Repo}/releases?per_page=50", timeout.Token);
            return Select(json);
        }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode is 403 or 429)
        {
            return Select(await web.GetStringAsync($"https://raw.githubusercontent.com/{Repo}/codex/core/releases.json", timeout.Token));
        }
    }
    public static Release? Select(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var entry in doc.RootElement.EnumerateArray().Where(e => !e.GetProperty("draft").GetBoolean())
            .OrderByDescending(e => Order(e.GetProperty("tag_name").GetString()!)))
        {
            string tag = entry.GetProperty("tag_name").GetString()!;
            if (Order(tag) == null) continue;
            string file = $"CYEKSoundFactory-{tag}-win-x64.zip";
            foreach (var asset in entry.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != file || asset.GetProperty("state").GetString() != "uploaded") continue;
                var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : "";
                long size = asset.GetProperty("size").GetInt64();
                if (size <= 0 || size > Limit || !Regex.IsMatch(digest ?? "", "^sha256:[a-fA-F0-9]{64}$"))
                    throw new InvalidDataException("发布包缺少有效的 SHA-256 或大小异常。");
                return new(tag, file, digest![7..], size);
            }
        }
        return null;
    }
    public static async Task<string> Download(Release release, IProgress<double> progress)
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("CYEK-").FullName, "package.zip");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        using var input = await web.GetStreamAsync($"https://github.com/{Repo}/releases/download/{release.Tag}/{release.File}", ct);
        await using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] block = new byte[65536];
            int n;
            while ((n = await input.ReadAsync(block, ct)) > 0)
            {
                if (output.Length + n > release.Bytes) throw new InvalidDataException("下载大小超出预期");
                await output.WriteAsync(block.AsMemory(0, n), ct);
                progress.Report(output.Length * 100d / release.Bytes);
            }
            if (output.Length != release.Bytes) throw new InvalidDataException("文件下载不完整");
        }
        Validate(path, release.Digest);
        return path;
    }
    public static void Validate(string path, string digest)
    {
        using var stream = File.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败，已中止安装。");
        stream.Position = 0;
        using var archive = new ZipArchive(stream);
        if (!archive.Entries.Select(e => e.FullName).Order().SequenceEqual(Files.Order()) ||
            archive.Entries.Sum(e => e.Length) > Limit)
            throw new InvalidDataException("更新包文件清单不符合预期。");
    }
    public static void StartInstaller(string path, string digest)
    {
        var temp = Path.GetDirectoryName(path)!;
        var root = AppContext.BaseDirectory;
        foreach (var name in Files) File.Copy(Path.Combine(root, name), Path.Combine(temp, name));
        var start = new ProcessStartInfo(Path.Combine(temp, ProgramName)) { UseShellExecute = false, WorkingDirectory = temp };
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, id);
        foreach (var arg in new[] { "--apply", Environment.ProcessId.ToString(), digest, id }) start.ArgumentList.Add(arg);
        using var helper = Process.Start(start) ?? throw new IOException("无法启动更新程序");
        if (!ready.WaitOne(10000)) throw new IOException("更新程序未就绪，请手动下载。");
    }
    public static void Install(string root, string zip, string digest, Action restart)
    {
        Validate(zip, digest);
        var stage = Directory.CreateTempSubdirectory("CYEK-stage-").FullName;
        ZipFile.ExtractToDirectory(zip, stage);
        string backup = Directory.CreateTempSubdirectory("CYEK-backup-").FullName;
        foreach (string name in Files) File.Copy(Path.Combine(root, name), Path.Combine(backup, name));
        var replaced = new Stack<string>();
        bool keepBackup = false;
        try
        {
            foreach (string name in Files)
            {
                string dest = Path.Combine(root, name);
                string tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(Path.Combine(stage, name), tmp);
                File.Move(tmp, dest, true);
                replaced.Push(name);
            }
            restart();
        }
        catch
        {
            try { foreach (var name in replaced) File.Copy(Path.Combine(backup, name), Path.Combine(root, name), true); }
            catch (Exception err) { keepBackup = true; throw new IOException("未能完全恢复。原程序备份位于 " + backup, err); }
            throw;
        }
        finally
        {
            foreach (var dir in new[] { stage, backup })
            {
                if (dir == backup && keepBackup) continue;
                try { foreach (var name in Files) File.Delete(Path.Combine(dir, name)); Directory.Delete(dir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    public static void Apply(string[] args)
    {
        try
        {
            using var parent = Process.GetProcessById(int.Parse(args[1]));
            var app = parent.MainModule!.FileName;
            if (!Path.GetFileName(app).Equals(ProgramName, StringComparison.OrdinalIgnoreCase)) return;
            var root = Path.GetDirectoryName(app)!;
            using var ready = EventWaitHandle.OpenExisting(args[3]);
            ready.Set();
            if (!parent.WaitForExit(30000)) throw new IOException("原进程尚未退出，未覆盖软件。");
            var zip = Path.Combine(AppContext.BaseDirectory, "package.zip");
            Install(root, zip, args[2], () =>
            {
                using var process = Process.Start(new ProcessStartInfo(app, "--resume") { WorkingDirectory = root, UseShellExecute = false })
                    ?? throw new IOException("新版启动失败");
                if (process.WaitForExit(1800) && process.ExitCode != 0) throw new IOException("新版启动失败，恢复旧版本。");
            });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "更新失败"); }
    }
}

public partial class MainWindow
{
    bool checking, preparingRestart, installerReady;

    async Task RestartForUpdate(Action startInstaller)
    {
        if (preparingRestart) throw new InvalidOperationException("正在准备更新，请勿重复启动。");
        if (exportJob != null || managingExports) throw new InvalidOperationException("请等待导出结束后重试更新。");
        preparingRestart = true;
        try
        {
            BusyTitle.Text = "正在备份工作区";
            try { await SaveSession(); }
            catch (Exception ex) { throw new IOException("工作区保存失败，已取消更新。请检查写入权限或可用空间。\n" + ex.Message, ex); }
            if (!IsVisible) return;
            BusyTitle.Text = "正在准备安装";
            await Task.Run(startInstaller);
            installerReady = true;
            Close();
        }
        finally { preparingRestart = installerReady = false; }
    }

    async void CheckUpdates(object sender, RoutedEventArgs e) => await UpdateCheck(true);
    async Task UpdateCheck(bool manual)
    {
        if (checking) return;
        checking = true;
        long id = manual ? BeginBusy("正在检查更新", "GitHub Releases · " + Updates.Tag) : 0;
        try
        {
            var release = await Updates.Latest();
            if (!IsVisible) return;
            if (id != 0) EndBusy(id);
            if (release == null || Updates.Order(release.Tag) <= Updates.Order(Updates.Tag))
            {
                if (manual) MessageBox.Show(this, release == null ? "没有找到可用的 Windows 版本。" : Updates.Tag + " 已是最新版本。", "检查更新");
                return;
            }
            if (!manual && Busy.IsVisible) return;
            if (MessageBox.Show(this, $"发现 {release.Tag}，下载并覆盖更新？\n更新前将备份库、布局和当前加工样本，重新启动后恢复工作区。", "CYEKSoundFactory", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            id = BeginBusy("正在下载 " + release.Tag, release.File);
            var path = await Updates.Download(release, new Progress<double>(p => { if (id == busyId) SetProgress(p, release.File); }));
            if (!IsVisible) return;
            await RestartForUpdate(() => Updates.StartInstaller(path, release.Digest));
        }
        catch (Exception error)
        {
            if (IsVisible && (manual || id != 0)) MessageBox.Show(this, error.Message, "更新未完成");
            else Status.Text = "未能检查更新，可点击左上角重试。";
        }
        finally { if (id != 0) EndBusy(id); checking = false; }
    }
}
