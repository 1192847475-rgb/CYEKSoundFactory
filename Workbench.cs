using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace CYEKSoundFactory;
public partial class MainWindow
{
    Clip? source, audition, input, result;
    CancellationTokenSource previewJob = new(), rackJob = new(), dropJob = new();
    static readonly SemaphoreSlim DecodeGate = new(1, 1);
    readonly List<Dial> knobs = [];
    int outputRate, dropId;
    bool rackActive;
    Point? handlePoint;
    Clip? dragged;

    void InitRack()
    {
        void PreviewControl(Dial d, string name, double min, double max, double value, Func<double, string> fmt)
        {
            d.Label = name; d.Min = min; d.Max = max; d.Default = value; d.Format = fmt; d.Reset();
            d.ToolTip = "上下拖动或滚轮调节 · 双击复位"; d.Cursor = Cursors.SizeNS;
            d.Changed += async () => { rackActive = false; await RenderPreview(false); };
        }
        const int octave = 1200;
        static string Cents(double x) => $"{x:+0;-0;0} 音分";
        PreviewControl(PreviewPitch, "音高", -octave, octave, 0, Cents);
        PreviewControl(PreviewSpeed, "速率", .25, 3, 1, x => $"{x:0.00}×");
        void Add(Panel panel, string label, double min, double max, double def, double step, Func<double, string> fmt, bool log = false, Action? prepare = null)
        {
            var dial = new Dial
            {
                Label = label,
                Min = min,
                Max = max,
                Step = step,
                Default = def,
                Format = fmt,
                Log = log,
                Cursor = Cursors.SizeNS,
                Tint = panel == FilterDials ? "FilterInk" : panel == TimeDials ? "RackInk" : "EffectsInk",
                ToolTip = label + "  ·  上下拖动或滚轮调节，Shift 微调，双击复位"
            };
            dial.Reset(); dial.Changed += () => { prepare?.Invoke(); FxChange(this, null!); }; dial.Committed += CommitRack;
            panel.Children.Add(dial); knobs.Add(dial);
        }
        Add(TimeDials, "音高", -octave, octave, 0, 1, Cents);
        foreach (var pitch in new[] { PreviewPitch, knobs[0] })
        {
            pitch.IsPitch = true;
            pitch.Step = 1;
            pitch.ToolTip = "音高 ±1200 音分 · 左右或上下拖动 · 滚轮 100 音分 · Shift 微调 1 音分 · 双击回中";
        }
        Add(TimeDials, "时长", .25, 4, 1, .01, x => $"{x:0.00}×", true);
        InitEq();
        Add(FilterDials, "共振", .25, 12, .71, .01, x => $"Q {x:0.00}", true, SyncCutQFromKnob);
        knobs[2].ToolTip = "共振 Q · 同时设置固定低切与高切 Q，参数 EQ 面板可分别微调";
        Add(FilterDials, "共振峰", 0, 5, 0, .05, x => x == 0 ? "OFF" : $"{" AEIOU"[Math.Clamp((int)Math.Round(x), 1, 5)]} {x:0.0}");
        Add(MixDials, "压缩", 0, 1, 0, .01, x => $"{x:0%}");
        Add(MixDials, "失真", 0, 1, 0, .01, x => $"{x:0%}");
        Add(MixDials, "增益", -36, 18, 0, .1, x => $"{x:0.#} dB");
        Preview.Changed += () =>
        {
            if (source is { } c) Range.Text = $"{c.Seconds * Preview.A:0.000} – {c.Seconds * Preview.B:0.000}  /  {c.Seconds * (Preview.B - Preview.A):0.000}s";
            rackActive = false; monitor.SelectionChanged(false, Preview.A, Preview.B);
        };
        Output.Changed += () => { rackActive = true; monitor.SelectionChanged(true, Output.A, Output.B); ShowOutputRange(); Trim.IsEnabled = Output.Selected && result != null; };
        foreach (var wave in new[] { Preview, Output })
        {
            wave.DragOut += () => Drag(wave.Factory);
            wave.Seek += x => Play(wave.Factory, x);
            wave.Released += () => { if (monitor.IsPlaying(wave.Factory)) Play(wave.Factory); };
        }
        DragClip.IsEnabled = false;
    }

    async Task RenderPreview(bool auto)
    {
        if (source == null) return;
        RenewJob(ref previewJob); var token = previewJob.Token;
        var clip = source;
        var s = new Settings(PreviewPitch.Value, 1 / PreviewSpeed.Value);
        audition = null;
        DragClip.IsEnabled = false;
        try
        {
            if (s != new Settings()) await Task.Delay(45, token);
            var next = await Task.Run(() => Engine.Render(clip, s, token), token);
            if (token.IsCancellationRequested) return;
            audition = next;
            DragClip.IsEnabled = true;
            if (auto && !monitor.IsPlaying(true)) Play(false);
            else if (monitor.IsPlaying(false)) Play(false, monitor.Position(false), keepAnchor: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = ex.Message; }
    }
    void ShowOutputRange()
    {
        if (Output.Audio is not { } clip) return;
        OutputInfo.Text = Output.Selected
            ? $"{Output.A * clip.Seconds:0.000} – {Output.B * clip.Seconds:0.000} / {(Output.B - Output.A) * clip.Seconds:0.000}s"
            : $"{clip.Seconds:0.000} s   /   {clip.Rate / 1000d:0.##} kHz   /   24 bit";
    }
    void LoopChanged(object sender, RoutedEventArgs e)
    {
        var rack = sender == RackLoop;
        monitor[rack].Loop = (rack ? RackLoop : PreviewLoop).IsChecked == true;
    }
    void UpdateTransport()
    {
        Meters.Display(monitor.Levels);
        PreviewPlay.Content = monitor.IsPlaying(false) ? "\uE769" : "\uE768";
        RackPlay.Content = monitor.IsPlaying(true) ? "\uE769" : "\uE768";
        Preview.ShowCursors(monitor.Position(false) ?? -1, monitor.Anchor(false) ?? -1);
        Output.ShowCursors(monitor.Position(true) ?? -1, monitor.Anchor(true) ?? -1);
    }
    void Stop(object sender, RoutedEventArgs e)
    {
        if (sender == PreviewStop || sender == this) monitor.Stop(false);
        if (sender == RackStop || sender == EqStop || sender == this) monitor.Stop(true);
    }
    void PlayPreview(object sender, RoutedEventArgs e) => Toggle(false);
    void PlayRack(object sender, RoutedEventArgs e) => Toggle(true);
    // Play / pause button and the pause key: freezes at the current playhead and
    // resumes from there, leaving the recorded start position untouched.
    void Toggle(bool rack)
    {
        rackActive = rack;
        if (monitor.IsPlaying(rack)) monitor.Pause(rack);
        else Play(rack, monitor.Position(rack), keepAnchor: true);
    }
    // Space: play from the recorded start position, or stop back to it.
    void ToggleStop(bool rack)
    {
        rackActive = rack;
        if (monitor.IsPlaying(rack) || monitor.IsPaused(rack)) monitor.Stop(rack);
        else Play(rack, monitor.Position(rack), keepAnchor: true);
    }
    void Play(bool rack, double? seek = null, bool keepAnchor = false)
    {
        var wave = rack ? Output : Preview;
        var clip = rack ? result : audition;
        if (clip == null) return;
        if (seek is double f && (f < wave.A || f >= wave.B)) seek = wave.A;
        rackActive = rack;
        try { monitor.Start(clip, rack, (rack ? RackLoop : PreviewLoop).IsChecked == true, wave.A, wave.B, seek, keepAnchor); }
        catch (Exception ex) { Status.Text = "音频设备无法播放  " + ex.Message; }
    }
    Clip? Pick(bool rack)
    {
        var wave = rack ? Output : Preview;
        return (rack ? result : audition)?.Slice(wave.A, wave.B);
    }
    async Task LoadSelection(bool rack)
    {
        if ((rack ? result : audition) is not { } audio)
        {
            Status.Text = "请先选择音效，等待处理就绪。";
            return;
        }
        var wave = rack ? Output : Preview;
        double a = wave.A, b = wave.B;
        if (audio.Data.Length < 2_000_000 || (a == 0 && b == 1))
        {
            LoadRack(Pick(rack)!);
            return;
        }
        int seq = ++dropId;
        RenewJob(ref dropJob);
        var token = dropJob.Token;
        try
        {
            var cut = await Task.Run(() => audio.Slice(a, b), token);
            if (seq == dropId && ReferenceEquals(audio, rack ? result : audition) && wave.A == a && wave.B == b)
                LoadRack(cut);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (seq == dropId) Status.Text = ex.Message; }
    }
    async void SendClick(object sender, RoutedEventArgs e) => await LoadSelection(false);
    void LoadRack(Clip clip)
    {
        RememberRackRange();
        LoadRackCore(clip);
        CommitRack();
    }
    void LoadRackCore(Clip clip, bool render = true)
    {
        dropId++;
        RenewJob(ref dropJob);
        rackJob.Cancel();
        monitor.Clear(true); input = clip; result = null;
        DropZone.Visibility = Visibility.Collapsed;
        RackTools.Visibility = RackBody.Visibility = Visibility.Visible;
        RackTitle.Text = clip.Name; RackTitle.ToolTip = clip.Name;
        Output.Set(null);
        ResetRackCore();
        if (render) FxChange(this, null!);
    }
    void ClearRack(object sender, RoutedEventArgs e)
    {
        RememberRackRange();
        ClearRackCore();
        CommitRack();
    }
    void ClearRackCore()
    {
        dropId++; RenewJob(ref dropJob); rackJob.Cancel();
        monitor.Clear(true);
        input = result = null; Output.Set(null);
        if (EqPanel.Visibility == Visibility.Visible) ShowEq(this, null!);
        ResetBands();
        foreach (var d in knobs) d.Reset();
        Reverse.IsChecked = Norm.IsChecked = Bypass.IsChecked = RackLoop.IsChecked = false;
        monitor[true].Loop = false;
        LowOn.IsChecked = HighOn.IsChecked = false;
        LowHz.Reset(); HighHz.Reset(); lowSlope = 24; highSlope = 12;
        lowQ = highQ = knobs[2].Default; LowQ.Reset(); HighQ.Reset();
        outputRate = 0; OutputHz.Content = "原采样率  ▾"; OutputInfo.Text = "";
        DragRack.IsEnabled = Trim.IsEnabled = false; RackTitle.ToolTip = null;
        rackActive = false; RackTitle.Text = "";
        DropZone.Visibility = Visibility.Visible;
        RackTools.Visibility = RackBody.Visibility = Visibility.Collapsed;
    }
    void ResetRack(object sender, RoutedEventArgs e)
    {
        RememberRackRange();
        ResetRackCore();
        FxChange(this, e);
        CommitRack();
    }
    void ResetRackCore()
    {
        foreach (var d in knobs) d.Reset();
        Reverse.IsChecked = Norm.IsChecked = Bypass.IsChecked = false;
        ResetEq(); outputRate = 0; OutputHz.Content = "原采样率  ▾";
        Output.Reset();
    }
    void ReverseChange(object sender, RoutedEventArgs e)
    {
        RememberRackRange();
        Bypass.IsChecked = false;
        // Mirroring the range keeps a highlighted hit selected after reversal.
        if (Output.Selected) Output.SelectRegion(1 - Output.B, 1 - Output.A);
        FxChange(sender, e);
        CommitRack();
    }
    void NormChange(object sender, RoutedEventArgs e) { FxChange(sender, e); CommitRack(); }
    void BypassChange(object sender, RoutedEventArgs e) { FxChange(sender, e); CommitRack(); }
    void RateClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OutputHz };
        foreach (var hz in new[] { 0, 22050, 44100, 48000, 88200, 96000, 192000 })
        {
            string text = hz == 0 ? "原采样率" : $"{hz / 1000d:0.##} kHz";
            var m = new MenuItem { Header = text, IsChecked = hz == outputRate };
            m.Click += (_, _) => { outputRate = hz; OutputHz.Content = text + "  ▾"; FxChange(sender, e); CommitRack(); };
            menu.Items.Add(m);
        }
        menu.IsOpen = true;
    }
    async void Crop(object sender, RoutedEventArgs e)
    {
        if (Output.Selected) await LoadSelection(true);
    }
    // Coalesce rapid mouse moves. Only one DSP worker runs, even on long samples.
    bool rendering;
    int revision;
    void FxChange(object sender, RoutedEventArgs e)
    {
        if (input == null) return;
        rackActive = true;
        DrawEq();
        revision++;
        result = null; DragRack.IsEnabled = Trim.IsEnabled = false;
        OutputInfo.Text = "处理中…";
        if (rendering) rackJob.Cancel();
        else RenderLatest();
    }
    async void RenderLatest()
    {
        if (input == null) return;
        rendering = true;
        var clip = input;
        int job = revision;
        if (rackJob.IsCancellationRequested) RenewJob(ref rackJob);
        var token = rackJob.Token;
        var eq = CurrentEq();
        var settings = Bypass.IsChecked == true ? new Settings() : new Settings(
            knobs[0].Value, knobs[1].Value, knobs[6].Value, Reverse.IsChecked == true, Norm.IsChecked == true,
            eq.Active ? eq : null, knobs[3].Value, knobs[4].Value, knobs[5].Value, outputRate);
        try
        {
            if (settings != new Settings()) await Task.Delay(14, token);
            var next = await Task.Run(() => WavePeaks.Prepare(Engine.Render(clip, settings, token), token), token);
            if (token.IsCancellationRequested || job != revision) return;
            result = next;
            Output.Set(next, false);
            RefreshSpectrum();
            ShowOutputRange();
            DragRack.IsEnabled = job == revision; Trim.IsEnabled = job == revision && Output.Selected;
            if (monitor.IsPlaying(true))
            {
                monitor.Start(next, true, RackLoop.IsChecked == true, Output.A, Output.B, monitor.Position(true), keepAnchor: true);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) { Status.Text = ex.Message; OutputInfo.Text = "处理失败"; } }
        finally
        {
            rendering = false;
            if (job != revision && input != null) RenderLatest();
        }
    }

    void HandleDown(object sender, MouseButtonEventArgs e) => handlePoint = e.GetPosition((UIElement)sender);
    void HandleMove(object sender, MouseEventArgs e)
    {
        if (handlePoint is not Point point || e.LeftButton != MouseButtonState.Pressed || (point - e.GetPosition((UIElement)sender)).Length < 5) return;
        handlePoint = null;
        if (sender is UIElement element) element.ReleaseMouseCapture();
        Drag(sender == DragRack);
    }
    void EndExport()
    {
        exportJob = null;
        if (!closeAfterExport) return;
        closeAfterExport = false;
        Dispatcher.InvokeAsync(() => { if (IsLoaded) Close(); });
    }

    async void Drag(bool rack)
    {
        if (preparingRestart || exportJob != null || managingExports || (rack ? result : audition) is not { } audio) return;
        var wave = rack ? Output : Preview;
        double a = wave.A, b = wave.B;
        using var job = exportJob = new();
        bool dropped = false, dockLocked = false, published = false;
        void Released(object sender, MouseButtonEventArgs e) => job.Cancel();
        try
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed) return;
            LockDockDrag();
            dockLocked = true;
            Status.Text = "正在准备 WAV…  保持按住鼠标，松开或按 Esc 取消";
            PreviewMouseLeftButtonUp += Released;
            if (!CaptureMouse()) throw new OperationCanceledException();
            if (library.ExportMode != ExportModes.Reaper)
            {
                var mode = library.ExportMode;
                string? directory = mode == ExportModes.Project ? library.ProjectDirectory : ExportStorage.CurrentFixed(library)?.Path;
                bool available = await Task.Run(() => Directory.Exists(directory), job.Token);
                job.Token.ThrowIfCancellationRequested();
                string? current = mode == ExportModes.Project ? library.ProjectDirectory : ExportStorage.CurrentFixed(library)?.Path;
                if (mode != library.ExportMode || directory != current || !IsMouseCaptured) throw new OperationCanceledException();
                if (!available)
                {
                    ReleaseMouseCapture();
                    if (mode == ExportModes.Project) EnsureProjectTarget(true); else EnsureFixedTarget(true);
                    return;
                }
            }
            var prepared = await PrepareDragAsync(audio, a, b, rack, job.Token);
            published = true;
            var data = PublishWave(prepared);
            if (job.IsCancellationRequested || !IsMouseCaptured || Mouse.LeftButton != MouseButtonState.Pressed ||
                !ReferenceEquals(audio, rack ? result : audition) || a != wave.A || b != wave.B)
            {
                Status.Text = "已取消拖出";
                return;
            }
            PreviewMouseLeftButtonUp -= Released;
            ReleaseMouseCapture();
            dragged = prepared.Clip;
            internalDrop = false;
            Status.Text = prepared.Path;
            var effect = DragDrop.DoDragDrop(rack ? DragRack : DragClip, data, DragDropEffects.Copy);
            dropped = effect != DragDropEffects.None;
        }
        catch (OperationCanceledException) { Status.Text = "已取消拖出"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            PreviewMouseLeftButtonUp -= Released;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (dockLocked) UnlockDockDrag();
            dragged = null;
            try
            {
                if (published) await FinishDrag(dropped && !internalDrop);
            }
            catch (Exception ex) { Status.Text = "清理拖出文件失败  " + ex.Message; }
            internalDrop = false;
            EndExport();
        }
    }

    async void SaveClick(object sender, RoutedEventArgs e)
    {
        bool rack = sender == DragRack;
        if (preparingRestart || exportJob != null || managingExports || (rack ? result : audition) is not { } audio) return;
        var wave = rack ? Output : Preview;
        double a = wave.A, b = wave.B;
        var dialog = new SaveFileDialog { FileName = SaveFilename(audio, rack), DefaultExt = ".wav", Filter = "PCM 24-bit WAV|*.wav", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        string path = dialog.FileName;
        using var job = exportJob = new();
        try
        {
            Status.Text = "正在另存 WAV…  按 Esc 取消";
            await Task.Run(() => ExportManager.WriteClip(path, audio.Slice(a, b), job.Token), job.Token);
            Status.Text = "已保存  " + path;
        }
        catch (OperationCanceledException) { Status.Text = "已取消另存"; }
        catch (IOException) when (File.Exists(path)) { Status.Text = "文件已存在或未能完成写入，请换一个新文件名。"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { EndExport(); }
    }
    void RackOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Any(Library.Supported))
        {
            e.Effects = DragDropEffects.Copy; e.Handled = true;
        }
    }
    async void RackDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.FirstOrDefault(Library.Supported) is not string path) return;
        e.Handled = true;
        if (dragged != null) { internalDrop = true; LoadRack(dragged); return; }
        int seq = ++dropId;
        RenewJob(ref dropJob); var token = dropJob.Token;
        try
        {
            var loaded = await ReadAudio(path, token, () => seq == dropId);
            if (seq == dropId && !token.IsCancellationRequested) LoadRack(loaded);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (seq == dropId) Status.Text = ex.Message; }
    }
}
