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
        File.Copy(Path.Combine(Library.Home, "library.json"), Path.Combine(Backup, "library.json"), true);
        string audio = Path.Combine(Backup, "rack.f32");
        if (clip != null)
        {
            using (var file = File.Create(audio + ".tmp")) file.Write(MemoryMarshal.AsBytes(clip.Data.AsSpan()));
            File.Move(audio + ".tmp", audio, true);
        }
        else if (File.Exists(audio)) File.Delete(audio);
        Library.Store("UpdateBackup/session.json", snapshot);
    }
    async Task SaveSession()
    {
        library.Save();
        var snapshot = CaptureSession();
        var clip = input;
        await Task.Run(() => WriteSession(snapshot, clip));
    }
    // Manual exit uses the same snapshot as the updater, so the next launch resumes where you left off.
    void SaveSessionNow()
    {
        try
        {
            library.Save();
            WriteSession(CaptureSession(), input);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("保存工作区失败: " + ex.Message); }
    }
    void PrepareResume()
    {
        if (!File.Exists(Path.Combine(Backup, "session.json"))) return;
        var state = resume = Library.Load<Session>("UpdateBackup/session.json");
        if (!state.Maximized && state.Bounds is [double x, double y, double w, double h] && w > 0 && h > 0)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowState = WindowState.Normal;
            Width = w; Height = h;
            Left = Math.Clamp(x, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + Math.Max(0, SystemParameters.VirtualScreenWidth - w));
            Top = Math.Clamp(y, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + Math.Max(0, SystemParameters.VirtualScreenHeight - h));
        }
        PreviewPitch.SetValueDirect(state.Pitch); PreviewSpeed.SetValueDirect(state.Speed);
        PreviewLoop.IsChecked = state.Loop; RackLoop.IsChecked = state.RackLoop;
        minimum = state.Rating; exact = state.ExactRating;
        RatingFilter.Content = minimum == 0 ? "☆  全部星级  ▾" : $"★  {minimum} 星及以上  ▾";
        Search.Text = state.Query;
    }
    async Task RestoreSession()
    {
        if (resume is not { } state) return;
        try
        {
            if (state.Name == null) return;
            var data = await Task.Run(() =>
            {
                using var file = File.OpenRead(Path.Combine(Backup, "rack.f32"));
                if (file.Length is <= 0 or > 384000000 || state.Channels is not (1 or 2) ||
                   file.Length % (4 * state.Channels) != 0 || state.Rate <= 0) throw new InvalidDataException();
                float[] samples = new float[file.Length / 4];
                file.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
                return samples;
            });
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
        catch (Exception ex) { MessageBox.Show(this, "加工区恢复失败，备份保留在 " + Backup + "\n" + ex.Message, "工作区恢复"); }
    }
}
