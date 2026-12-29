using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CYEKSoundFactory;

public sealed class ReaperBridgeProject
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("dir")] public string Directory { get; set; } = "";
    [JsonPropertyName("media")] public string MediaDirectory { get; set; } = "";
    [JsonPropertyName("saved")] public bool Saved { get; set; }
    [JsonPropertyName("files")] public List<string> Files { get; set; } = [];

    [JsonIgnore] public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name : System.IO.Path.GetFileNameWithoutExtension(Path);

    public bool References(string fileName) =>
        Files.Any(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
}

public sealed class ReaperBridgeState
{
    [JsonPropertyName("time")] public double Time { get; set; }
    [JsonPropertyName("active")] public string Active { get; set; } = "";
    [JsonPropertyName("projects")] public List<ReaperBridgeProject> Projects { get; set; } = [];
}

public sealed class ReaperStatus
{
    public bool Running { get; init; }
    public bool Installed { get; init; }
    public bool Fresh { get; init; }
    public bool Connected { get; init; }
    public string? ResourceDir { get; init; }
    public ReaperBridgeState? State { get; init; }
    public ReaperBridgeProject? Active { get; init; }
    public string Message { get; init; } = "";
    public string? MediaDirectory =>
        Active != null && !string.IsNullOrWhiteSpace(Active.MediaDirectory) ? Active.MediaDirectory : null;
}

// Local file bridge for REAPER mode: a deferred ReaScript (installed once as a
// startup script) publishes the open projects and their media folders, and the
// factory reads that JSON before and after a drag-out. OLE drag-and-drop itself
// cannot tell which project tab received the drop.
public static class ReaperBridge
{
    public const string MarkerBegin = "-- >>> CYEK Sound Factory REAPER bridge >>>";
    public const string MarkerEnd = "-- <<< CYEK Sound Factory REAPER bridge <<<";
    public const string ScriptVersion = "cyek-reaper-bridge-v1";
    public const string BridgeFileName = "cyek_reaper_bridge.lua";
    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(6);
    // Tests replace these to simulate REAPER without launching it.
    public static Func<bool>? RunningOverride;
    public static int VerifyDelayMs = 450;
    internal static readonly object DropGate = new();

    public static string BridgeFile => Path.Combine(Library.Home, "reaper-bridge.json");

    public static bool IsReaperRunning()
    {
        if (RunningOverride != null) return RunningOverride();
        try
        {
            var processes = Process.GetProcessesByName("reaper");
            try { return processes.Length > 0; }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch { return false; }
    }

    public static ReaperBridgeState? Read()
    {
        try
        {
            if (!File.Exists(BridgeFile)) return null;
            var state = JsonSerializer.Deserialize<ReaperBridgeState>(File.ReadAllBytes(BridgeFile));
            if (state == null) return null;
            state.Projects ??= [];
            state.Active ??= "";
            // Unsaved tabs can still reference the source WAV.
            state.Projects.RemoveAll(p => p == null);
            foreach (var p in state.Projects)
            {
                p.Files ??= [];
                if (string.IsNullOrWhiteSpace(p.Path)) p.Saved = false;
            }
            return state;
        }
        catch { return null; }
    }

    public static bool IsFresh(ReaperBridgeState? state, double nowSeconds)
    {
        if (state == null || !double.IsFinite(state.Time) || state.Time <= 0) return false;
        return Math.Abs(nowSeconds - state.Time) <= FreshFor.TotalSeconds;
    }

    internal static bool SameTarget(ReaperBridgeState? state, string project, string directory, double baseline)
    {
        if (string.IsNullOrWhiteSpace(project) || state == null || !double.IsFinite(baseline) ||
            state.Time < baseline || !IsFresh(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
            !string.Equals(state.Active, project, StringComparison.OrdinalIgnoreCase)) return false;
        var current = state.Projects.FirstOrDefault(p => string.Equals(p.Path, project, StringComparison.OrdinalIgnoreCase));
        return current is { Saved: true, MediaDirectory: { } media } && !media.Contains('\0') && Path.IsPathFullyQualified(media) &&
            string.Equals(Path.GetFullPath(media), directory, StringComparison.OrdinalIgnoreCase);
    }

    public static string? FindResourceDir(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && System.IO.Directory.Exists(configured)) return configured;
        if (AppContext.GetData("TestHome") != null) return null;
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "REAPER");
        if (System.IO.Directory.Exists(appData)) return appData;
        try
        {
            foreach (var process in Process.GetProcessesByName("reaper"))
            {
                using (process)
                {
                    try
                    {
                        var exe = process.MainModule?.FileName;
                        if (string.IsNullOrEmpty(exe)) continue;
                        var dir = Path.GetDirectoryName(exe);
                        if (dir != null && (System.IO.Directory.Exists(Path.Combine(dir, "Scripts")) ||
                            File.Exists(Path.Combine(dir, "reaper.ini")) || File.Exists(Path.Combine(dir, "reaper.exe"))))
                            return dir;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return null;
    }

    public static bool IsInstalled(string? resourceDir)
    {
        if (string.IsNullOrWhiteSpace(resourceDir)) return false;
        var script = Path.Combine(resourceDir, "Scripts", BridgeFileName);
        var startup = Path.Combine(resourceDir, "Scripts", "__startup.lua");
        try
        {
            return File.Exists(script) && File.ReadAllText(script).Contains(ScriptVersion) &&
                File.Exists(startup) && File.ReadAllText(startup).Contains(MarkerBegin);
        }
        catch { return false; }
    }

    public static string Install(string resourceDir)
    {
        resourceDir = ExportStorage.NormPath(resourceDir);
        var scripts = Path.Combine(resourceDir, "Scripts");
        System.IO.Directory.CreateDirectory(scripts);
        var scriptPath = Path.Combine(scripts, BridgeFileName);
        File.WriteAllText(scriptPath, Lua, new UTF8Encoding(false));

        var startupPath = Path.Combine(scripts, "__startup.lua");
        string existing = "";
        try { if (File.Exists(startupPath)) existing = File.ReadAllText(startupPath); } catch { }
        string newline = existing.Contains("\r\n") ? "\r\n" : "\n";
        var block = new StringBuilder();
        block.Append(MarkerBegin).Append(newline);
        block.Append("dofile(reaper.GetResourcePath() .. \"/Scripts/").Append(BridgeFileName).Append("\")").Append(newline);
        block.Append(MarkerEnd);
        int start = existing.IndexOf(MarkerBegin, StringComparison.Ordinal);
        string updated;
        if (start >= 0)
        {
            int end = existing.IndexOf(MarkerEnd, start, StringComparison.Ordinal);
            if (end < 0) updated = existing[..start] + block.ToString() + newline;
            else
            {
                end += MarkerEnd.Length;
                updated = existing[..start] + block.ToString() + existing[end..];
            }
        }
        else
        {
            updated = existing.TrimEnd('\r', '\n');
            if (updated.Length > 0) updated += newline + newline;
            updated += block.ToString() + newline;
        }
        File.WriteAllText(startupPath, updated, new UTF8Encoding(false));
        return scriptPath;
    }

    public static ReaperStatus Detect(Library library)
    {
        var resourceDir = FindResourceDir(library.ReaperResourceDir);
        bool installed = IsInstalled(resourceDir);
        var state = Read();
        bool fresh = IsFresh(state, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        bool running = IsReaperRunning() || fresh;
        ReaperBridgeProject? active = null;
        if (fresh && state != null && !string.IsNullOrWhiteSpace(state.Active))
            active = state.Projects.FirstOrDefault(p => string.Equals(p.Path, state.Active, StringComparison.OrdinalIgnoreCase));
        bool connected = running && fresh && active != null && active.Saved && Path.IsPathFullyQualified(active.MediaDirectory ?? "");

        string message;
        if (!running && !fresh) message = "未检测到正在运行的 REAPER";
        else if (!installed && !fresh) message = "尚未安装 REAPER 桥接脚本";
        else if (!fresh) message = "REAPER 正在运行，但桥接脚本尚未生效（请重启 REAPER）";
        else if (active is not { Saved: true }) message = "当前 REAPER 工程尚未保存（请先按 Ctrl+S 保存工程）";
        else if (!connected) message = "无法读取当前工程的媒体目录";
        else message = "已连接：" + active.DisplayName;

        return new ReaperStatus
        {
            Running = running,
            Installed = installed,
            Fresh = fresh,
            Connected = connected,
            ResourceDir = resourceDir,
            State = state,
            Active = active,
            Message = message
        };
    }

    // Returns true when the drop landed in the project we preselected. Otherwise
    // applies the fallback: if REAPER copied the file into the real target's media
    // folder (auto-copy enabled), remove our unused copy; if not, keep the file so
    // the project that references it never goes offline.
    public static (bool Matched, bool RemovedPreselected, string Message) VerifyDrop(
        string expectedProject, string exportedPath, bool existed, ReaperBridgeProject? receiver, CancellationToken token = default)
    {
        string fileName = Path.GetFileName(exportedPath);
        if (receiver == null)
            return (true, false, "已拖入 REAPER");
        if (string.Equals(receiver.Path, expectedProject, StringComparison.OrdinalIgnoreCase))
            return (true, false, "已拖入 REAPER：" + receiver.DisplayName);
        // The bridge lists base names even for media referenced in place.
        // Only remove our new file if a distinct, identical copy is present.
        if (!existed && receiver.Saved && !string.IsNullOrWhiteSpace(receiver.Path) &&
            receiver.References(fileName) && Path.IsPathFullyQualified(receiver.MediaDirectory ?? ""))
        {
            try
            {
                var copy = Path.GetFullPath(Path.Combine(receiver.MediaDirectory!, fileName));
                if (!copy.Equals(Path.GetFullPath(exportedPath), StringComparison.OrdinalIgnoreCase))
                {
                    using var target = File.OpenRead(copy);
                    bool identical;
                    using (var source = File.OpenRead(exportedPath))
                    {
                        identical = source.Length > 0 && source.Length == target.Length;
                        var a = new byte[65536];
                        var b = new byte[a.Length];
                        while (identical && source.Position < source.Length)
                        {
                            token.ThrowIfCancellationRequested();
                            int n = (int)Math.Min(a.Length, source.Length - source.Position);
                            source.ReadExactly(a, 0, n);
                            target.ReadExactly(b, 0, n);
                            identical = a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n));
                        }
                    }
                    if (identical)
                    {
                        lock (DropGate)
                        {
                            token.ThrowIfCancellationRequested();
                            File.Delete(exportedPath);
                        }
                        return (false, true, $"已拖入另一个工程 {receiver.DisplayName}：已核对媒体副本，原工程中的预放文件已清理。");
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return (false, false, $"已拖入另一个工程 {receiver.DisplayName}：原工程媒体目录中的文件已保留，以免工程缺失素材。");
    }

    public const string Lua = """
-- cyek-reaper-bridge-v1
-- CYEK SoundFactory REAPER bridge. Runs as a background deferred script via
-- Scripts/__startup.lua and publishes open projects to
-- %LOCALAPPDATA%\CYEKSoundFactory\reaper-bridge.json every 0.5 seconds.
if _G.__cyek_bridge_running then return end
_G.__cyek_bridge_running = true

local bridge_dir = os.getenv("LOCALAPPDATA")
if not bridge_dir or bridge_dir == "" then return end
local out_dir = bridge_dir .. "\\CYEKSoundFactory"
local out_path = out_dir .. "\\reaper-bridge.json"
local cache = {}
local last_scan = -1
local last_write = -10

local function esc(s)
  s = tostring(s or "")
  s = s:gsub("\\", "\\\\"):gsub('"', '\\"'):gsub("\n", "\\n"):gsub("\r", "\\r")
  return s
end

local function is_cyek(name)
  return name:match("_FX_%x%x%x%x%x%x%x%x%.wav$") ~= nil
      or name:match("_Clip_%x%x%x%x%x%x%x%x%.wav$") ~= nil
end

local function collect(proj)
  local seen, list = {}, {}
  local nt = reaper.CountTracks(proj)
  for t = 0, nt - 1 do
    local tr = reaper.GetTrack(proj, t)
    local ni = tr and reaper.CountTrackMediaItems(tr) or 0
    for i = 0, ni - 1 do
      local item = reaper.GetTrackMediaItem(tr, i)
      local tk = item and reaper.CountTakes(item) or 0
      for k = 0, tk - 1 do
        local take = reaper.GetMediaItemTake(item, k)
        local src = take and reaper.GetMediaItemTake_Source(take)
        local fn = src and reaper.GetMediaSourceFileName(src)
        if fn and fn ~= "" then
          local base = fn:match("([^\\/]+)$")
          if base and is_cyek(base) and not seen[base] then
            seen[base] = true
            list[#list + 1] = base
          end
        end
      end
    end
  end
  table.sort(list)
  return list
end

local function parent_dir(proj_path)
  if not proj_path or proj_path == "" then return "" end
  return proj_path:match("^(.*)[\\/][^\\/]+$") or ""
end

local function build()
  local _, active_path = reaper.EnumProjects(-1, "")
  active_path = active_path or ""
  local parts = {}
  local i = 0
  while i < 128 do
    local proj, path = reaper.EnumProjects(i, "")
    if not proj then break end
    path = path or ""
    local key = (path ~= "") and path or tostring(proj)
    local dir = parent_dir(path)
    local media = ""
    local ok, mp = pcall(reaper.GetProjectPathEx, proj)
    if ok and mp and mp ~= "" then media = mp end
    if media == "" then media = dir end
    if media ~= "" and not media:match("^%a:[/\\]") and not media:match("^[/\\]") and dir ~= "" then
      media = dir .. "/" .. media
    end
    media = media:gsub("[\\/]+$", "")
    local _, name = reaper.GetSetProjectInfo_String(proj, "PROJECT_NAME", "", false)
    local sc = reaper.GetProjectStateChangeCount(proj)
    local entry = cache[key]
    if not entry or entry.count ~= sc or entry.path ~= path then
      entry = { count = sc, path = path, files = collect(proj) }
      cache[key] = entry
    end
    local files = {}
    for _, f in ipairs(entry.files) do files[#files + 1] = '"' .. esc(f) .. '"' end
    parts[#parts + 1] = string.format(
      '{"path":"%s","name":"%s","dir":"%s","media":"%s","saved":%s,"files":[%s]}',
      esc(path), esc(name or ""), esc(dir), esc(media),
      (path ~= "") and "true" or "false", table.concat(files, ","))
    i = i + 1
  end
  return string.format('{"time":%d,"active":"%s","projects":[%s]}',
    os.time(), esc(active_path), table.concat(parts, ","))
end

local function write_file(text)
  local tmp = out_path .. ".tmp"
  local f = io.open(tmp, "wb")
  if not f then
    os.execute('mkdir "' .. out_dir .. '" >nul 2>nul')
    f = io.open(tmp, "wb")
  end
  if not f then return end
  f:write(text)
  f:close()
  os.remove(out_path)
  os.rename(tmp, out_path)
end

local function tick()
  pcall(function()
    local now = reaper.time_precise()
    if now - last_write >= 0.5 then
      last_write = now
      last_scan = now
      write_file(build())
    end
  end)
  reaper.defer(tick)
end

tick()
""";
}
