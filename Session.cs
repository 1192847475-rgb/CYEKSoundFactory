using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CYEKSoundFactory;

public class PaneLayout
{
    public double LibraryFraction { get; set; }
    public double PreviewFraction { get; set; }
    public double FolderWidth { get; set; }
    public bool? ShowFolders { get; set; }
}

public class Session
{
    public string? Source { get; set; }
    public string Query { get; set; } = "";
    public int ExactRating { get; set; }
    public int Rating { get; set; }
    public double A { get; set; }
    public double B { get; set; } = 1;
    public double Pitch { get; set; }
    public double Speed { get; set; } = 1;
    public bool Loop { get; set; }
    public bool RackLoop { get; set; }
    public string? Name { get; set; }
    public int Rate { get; set; }
    public int Channels { get; set; }
    public double[] Dials { get; set; } = [];
    public Equalizer Eq { get; set; } = Equalizer.Flat;
    public int OutputRate { get; set; }
    public bool Reverse { get; set; }
    public bool Normalize { get; set; }
    public bool Bypass { get; set; }
    public bool Detailed { get; set; }
    public double Start { get; set; }
    public double End { get; set; } = 1;
    public bool RackActive { get; set; }
    public bool Maximized { get; set; }
    public double[] Bounds { get; set; } = [];

    public void Sanitize()
    {
        Query ??= "";
        Dials ??= [];
        if (Dials.Length > 7) Dials = Dials[..7];
        if (Bounds is not { Length: 4 } || !Bounds.All(double.IsFinite) || Bounds[2] <= 0 || Bounds[3] <= 0) Bounds = [];
        if (!(A >= 0 && A < B && B <= 1)) { A = 0; B = 1; }
        if (!(Start >= 0 && Start < End && End <= 1)) { Start = 0; End = 1; }
        Pitch = Bound(Pitch, -1200, 1200, 0);
        Speed = Bound(Speed, .25, 3, 1);
        Rating = Math.Clamp(Rating, 0, 5);
        ExactRating = Math.Clamp(ExactRating, 0, 5);
        if (ExactRating > 0) Rating = 0;
        for (int i = 0; i < Dials.Length; i++)
            Dials[i] = i switch
            {
                0 => Bound(Dials[i], -1200, 1200, 0),
                1 => Bound(Dials[i], .25, 4, 1),
                2 => Bound(Dials[i], .25, 12, .71),
                3 => Bound(Dials[i], 0, 5, 0),
                6 => Bound(Dials[i], -36, 18, 0),
                _ => Bound(Dials[i], 0, 1, 0)
            };
        if (OutputRate is not (0 or 22050 or 44100 or 48000 or 88200 or 96000 or 192000)) OutputRate = 0;
        Eq ??= Equalizer.Flat;
        static EqChannel Route(EqChannel c) => Enum.IsDefined(c) ? c : EqChannel.Stereo;
        static int Slope(int value) => value is 6 or 12 or 24 or 36 or 48 ? value : 12;
        static double Bound(double v, double min, double max, double fallback) =>
            double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
        double limit = Math.Max(20, Equalizer.Limit(Rate));
        Cut Fix(Cut? c, Cut fallback) => c == null ? fallback : new(c.Enabled, Bound(c.Hz, 20, limit, fallback.Hz),
            Slope(c.Slope), Bound(c.Q, .25, 12, .71), Route(c.Channel));
        Eq = new(Fix(Eq.Low, Equalizer.Flat.Low), Fix(Eq.High, Equalizer.Flat.High))
        {
            Bands = (Eq.Bands ?? []).Where(b => b != null && Enum.IsDefined(b.Shape)).Take(Equalizer.MaxBands - 2)
                .Select(b => b with
                {
                    Channel = Route(b.Channel), Hz = Bound(b.Hz, 20, limit, 1000), Gain = Bound(b.Gain, -18, 18, 0),
                    Q = Bound(b.Q, .25, b.IsCut ? 12 : 30, 1), Slope = Slope(b.Slope)
                }).ToArray()
        };
    }
}

public partial class MainWindow
{
    PaneLayout Profile => stacked == true ? library.Narrow : library.Wide;
    void RememberSplit(object sender, DragCompletedEventArgs e)
    {
        if (e.OriginalSource is not GridSplitter split) return;
        if (split == SideSplit) Profile.FolderWidth = Side.ActualWidth;
        else if (split == PaneSplit) Profile.PreviewFraction = stacked == true ?
            LeftPane.ActualHeight / (LeftPane.ActualHeight + RightPane.ActualHeight) :
            LeftPane.ActualWidth / (LeftPane.ActualWidth + RightPane.ActualWidth);
        else Profile.LibraryFraction = Browser.ActualHeight / (Browser.ActualHeight + Decks.ActualHeight);
        SaveLibrary();
    }
    void RestoreSplits()
    {
        var p = Profile;
        if (p.LibraryFraction is > 0 and < 1)
        {
            Shell.RowDefinitions[1].Height = Star(p.LibraryFraction);
            Shell.RowDefinitions[3].Height = Star(1 - p.LibraryFraction);
        }
        if (p.PreviewFraction is > 0 and < 1)
        {
            if (stacked == true)
            {
                Decks.RowDefinitions[0].Height = Star(p.PreviewFraction);
                Decks.RowDefinitions[2].Height = Star(1 - p.PreviewFraction);
            }
            else
            {
                Decks.ColumnDefinitions[0].Width = Star(p.PreviewFraction);
                Decks.ColumnDefinitions[2].Width = Star(1 - p.PreviewFraction);
            }
        }
    }

    static string Backup => Path.Combine(Library.Home, "UpdateBackup");
    Session? resume;
    Session CaptureSession()
    {
        // A docked window persists its expanded bounds, never the thin edge bar.
        var bounds = IsDockArmed ? dockExpanded : RestoreBounds;
        var clip = input;
        return new Session
        {
            Source = (Files.SelectedItem as Entry)?.Path,
            Query = Search.Text,
            Rating = minimum,
            ExactRating = exact,
            A = Preview.A,
            B = Preview.B,
            Pitch = PreviewPitch.Value,
            Speed = PreviewSpeed.Value,
            Loop = PreviewLoop.IsChecked == true,
            RackLoop = RackLoop.IsChecked == true,
            Name = clip?.Name,
            Rate = clip?.Rate ?? 0,
            Channels = clip?.Channels ?? 0,
            Dials = knobs.Select(k => k.Value).ToArray(),
            Eq = CurrentEq(),
            OutputRate = outputRate,
            Reverse = Reverse.IsChecked == true,
            Normalize = Norm.IsChecked == true,
            Bypass = Bypass.IsChecked == true,
            Detailed = EqPanel.IsVisible,
            Start = Output.A,
            End = Output.B,
            RackActive = rackActive,
            Maximized = WindowState == WindowState.Maximized && !IsDockArmed,
            Bounds = [bounds.X, bounds.Y, bounds.Width, bounds.Height]
        };
    }
    static void WriteSession(Session snapshot, Clip? clip)
    {
        Directory.CreateDirectory(Backup);
        string settings = Path.Combine(Backup, "library.json");
        string audio = Path.Combine(Backup, "rack.f32");
        // Keep the last input until its replacement session has committed.
        // A locked session.json must not pair old settings with new samples.
        var temp = audio + Guid.NewGuid().ToString("N") + ".tmp";
        var previous = temp + ".bak";
        string staged = temp + ".json", oldSettings = staged + ".bak";
        bool hadInput = File.Exists(audio), hadSettings = File.Exists(settings);
        bool replacedSettings = false, committed = false;
        try
        {
            File.Copy(Path.Combine(Library.Home, "library.json"), staged);
            if (hadSettings) File.Replace(staged, settings, oldSettings);
            else File.Move(staged, settings);
            replacedSettings = true;
            if (clip != null)
            {
                using (var file = File.Create(temp)) file.Write(MemoryMarshal.AsBytes(clip.Data.AsSpan()));
                if (hadInput) File.Replace(temp, audio, previous);
                else File.Move(temp, audio);
            }
            else if (hadInput) File.Move(audio, previous);
            try { Library.Store("UpdateBackup/session.json", snapshot); }
            catch
            {
                if (hadInput) File.Move(previous, audio, true);
                else if (clip != null) File.Delete(audio);
                throw;
            }
            committed = true;
            if (hadInput) File.Delete(previous);
        }
        finally
        {
            if (replacedSettings && !committed)
            {
                if (hadSettings) File.Move(oldSettings, settings, true);
                else File.Delete(settings);
            }
            if (committed && hadSettings) File.Delete(oldSettings);
            if (File.Exists(staged)) File.Delete(staged);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
    async Task SaveSession()
    {
        library.Save();
        var snapshot = CaptureSession();
        var clip = input;
        await Task.Run(() => WriteSession(snapshot, clip));
    }
    // Manual exit uses the same snapshot as the updater, so the next launch resumes where you left off.
    bool SaveSessionNow()
    {
        try
        {
            library.Save();
            WriteSession(CaptureSession(), input);
            return true;
        }
        catch (Exception ex) { Status.Text = "保存工作区失败  " + ex.Message; return false; }
    }
    void PrepareResume()
    {
        if (!File.Exists(Path.Combine(Backup, "session.json"))) return;
        var state = resume = Library.Load<Session>("UpdateBackup/session.json");
        state.Sanitize();
        if (!state.Maximized && state.Bounds is [double x, double y, double w, double h] && double.IsFinite(x) && double.IsFinite(y) &&
            w > 0 && w <= SystemParameters.VirtualScreenWidth && h > 0 && h <= SystemParameters.VirtualScreenHeight)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowState = WindowState.Normal;
            Width = w; Height = h;
            Left = Math.Clamp(x, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + Math.Max(0, SystemParameters.VirtualScreenWidth - w));
            Top = Math.Clamp(y, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + Math.Max(0, SystemParameters.VirtualScreenHeight - h));
        }
        PreviewPitch.SetValueDirect(state.Pitch);
        PreviewSpeed.SetValueDirect(state.Speed);
        PreviewLoop.IsChecked = state.Loop; RackLoop.IsChecked = state.RackLoop;
        minimum = state.Rating; exact = state.ExactRating;
        RatingFilter.Content = minimum == 0 ? "☆  全部星级  ▾" : $"★  {minimum} 星及以上  ▾";
        // At startup the tree does not yet contain nested paths. Filtering now
        // would erase LastFolder before the scan can reveal the saved location.
        silentSearch = true;
        try { Search.Text = state.Query; }
        finally { silentSearch = false; }
    }
    async Task RestoreSession()
    {
        if (resume is not { } state) return;
        int expected = dropId;
        try
        {
            if (state.Name == null) return;
            var data = await Task.Run(() =>
            {
                using var file = File.OpenRead(Path.Combine(Backup, "rack.f32"));
                if (file.Length is <= 0 or > 384000000 || state.Channels is not (1 or 2) ||
                   file.Length % (4 * state.Channels) != 0 || state.Rate is < 1000 or > 768000) throw new InvalidDataException();
                float[] samples = new float[file.Length / 4];
                file.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
                SoundFile.SilenceInvalid(samples);
                return samples;
            });
            if (expected != dropId) return;
            LoadRackCore(new Clip(state.Name, data, state.Rate, state.Channels), false);
            for (int i = 0; i < Math.Min(knobs.Count, state.Dials.Length); i++) knobs[i].SetValueDirect(state.Dials[i]);
            Reverse.IsChecked = state.Reverse; Norm.IsChecked = state.Normalize; Bypass.IsChecked = state.Bypass;
            RestoreBands(state.Eq);
            LowOn.IsChecked = state.Eq.Low.Enabled; HighOn.IsChecked = state.Eq.High.Enabled;
            LowHz.SetValueDirect(state.Eq.Low.Hz); HighHz.SetValueDirect(state.Eq.High.Hz);
            lowSlope = state.Eq.Low.Slope; highSlope = state.Eq.High.Slope;
            lowQ = state.Eq.Low.Q; highQ = state.Eq.High.Q;
            if (lowQ == .71 && highQ == .71 && state.Dials.Length > 2 && state.Dials[2] != .71) lowQ = highQ = Math.Clamp(state.Dials[2], .25, 12);
            LowQ.SetValueDirect(lowQ); HighQ.SetValueDirect(highQ);
            outputRate = state.OutputRate;
            if (outputRate > 0) OutputHz.Content = $"{outputRate / 1000d:0.##} kHz  ▾";
            if (state.Detailed) ShowEq(this, null!);
            Output.SelectRegion(state.Start, state.End);
            FxChange(this, null!); rackActive = state.RackActive;
            ResetHistory();
        }
        catch (Exception ex) { if (expected == dropId) Status.Text = "加工区恢复失败  " + ex.Message; }
    }
}
