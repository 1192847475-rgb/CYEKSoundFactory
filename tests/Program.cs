using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CYEKSoundFactory;

class Checks
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder path, uint size);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    static string ShellPath(DataObject data)
    {
        var fmt = new FORMATETC { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        ((System.Runtime.InteropServices.ComTypes.IDataObject)data).GetData(ref fmt, out var storage);
        try
        {
            var name = new StringBuilder(1024);
            if (DragQueryFile(storage.unionmember, 0, name, 1024) == 0) throw new Exception("Invalid Windows file drop");
            return name.ToString();
        }
        finally { ReleaseStgMedium(ref storage); }
    }
    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception(text);
        Console.WriteLine("PASS " + text);
    }
    static double Hz(Clip c)
    {
        int n = 0;
        for (int i = c.Frames / 8; i < c.Frames * 7 / 8; i++)
            if (c.Data[i * c.Channels] < 0 && c.Data[(i + 1) * c.Channels] >= 0) n++;
        return n / (c.Seconds * .75);
    }
    [STAThread]
    static int Main(string[] args)
    {
        string home = Directory.CreateTempSubdirectory("CYEK-Test-").FullName;
        AppContext.SetData("TestHome", home);
        try
        {
            var input = new Clip("Tone", Enumerable.Range(0, 48000).Select(i => (float)(.6 * Math.Sin(i * 2 * Math.PI * 440 / 48000))).ToArray(), 48000, 1);
            var stereo = new Clip("Stereo", [.1f, .2f, .3f, .4f, .5f, .6f], 96000, 2);
            var rev = Engine.Render(stereo, new(Reverse: true));
            Check(rev.Data.SequenceEqual(new[] { .5f, .6f, .3f, .4f, .1f, .2f }), "stereo reverse");
            Check(stereo.Slice(0, 2d / 3).Data.Length == 4 && stereo.Data[0] == .1f, "non destructive crop");
            foreach (var (pitch, time, hz) in new[] { (1200, 1d, 880), (-1200, 1d, 220), (0, 1d, 440), (100, 1d, 466), (0, 1.5, 440), (500, .75, 587) })
            {
                var x = Engine.Render(input, new(PitchCents: pitch, Time: time));
                Check(Math.Abs(x.Seconds - time) < .001 && Math.Abs(Hz(x) - hz) < 8, $"pitch {pitch} cents, {Hz(x):0.0} Hz, {x.Seconds}s");
            }
            foreach (int rate in new[] { 22050, 44100, 96000, 192000 })
            {
                var x = Engine.Render(input, new(OutputRate: rate));
                Check(x.Frames == rate && Math.Abs(Hz(x) - 440) < 3, $"resample {rate} Hz -> {Hz(x)}");
            }
            foreach (var s in new Settings[] { new(Gain: -6), new(Eq: Equalizer.Flat with { High = new(true, 120, 12) }), new(Vowel: 2), new(Drive: .6), new(Comp: .8), new(Normalize: true) })
            {
                var x = Engine.Render(input, s);
                Check(!x.Data.SequenceEqual(input.Data) && x.Data.All(float.IsFinite), "DSP " + s);
            }
            var path = Path.Combine(home, "测试样本.wav");
            SoundFile.Write(path, input.Slice(.1, .90002));
            using (var sf = new SoundFile(path)) Check(sf.Header.Bits == 24 && sf.Header.Frames == 38401 && sf.Header.Rate == 48000, "24-bit WAV header");
            Check(Math.Abs(SoundFile.Read(path).Data[40] - input.Data[4840]) < .000001, "sample roundtrip");
            foreach (int length in new[] { 960, 2400, 4800, 9600 })
            {
                var shortClip = input with { Data = input.Data[..length] };
                var x = Engine.Render(shortClip, new(PitchCents: -400, Time: 1.2));
                Check(x.Data.Any(s => Math.Abs(s) > .01), $"stretch {length / 48}ms");
            }
            foreach (int slope in new[] { 6, 12, 24, 36, 48 })
            {
                var eq = new Equalizer(new(true, 250, slope), new(true, 4000, slope), .71);
                foreach (int hz in new[] { 125, 1000, 8000 })
                {
                    var tone = input with { Data = Enumerable.Range(0, 48000).Select(i => (float)(.5 * Math.Sin(2 * Math.PI * i * hz / 48000))).ToArray() };
                    var processed = Engine.Render(tone, new(Eq: eq));
                    double db = 10 * Math.Log10(processed.Data.Skip(24000).Average(v => v * (double)v) / .125);
                    double graph = Equalizer.Response(eq.Design(48000), 48000, hz);
                    Check(Math.Abs(db - graph) < .02 && (hz == 1000 ? db > -1 : db < -slope + .3), $"EQ {slope} dB/oct @ {hz} Hz = {db:0.00} dB, curve {graph:0.00}");
                }
            }
            var hits = new Clip("TwoHits", [.. input.Data[..4000], .. new float[9000], .. input.Data[..4000]], 48000, 1);
            Check(hits.Regions().Count == 2, "two one-shots");
            using (var device = new CYEKSoundFactory.Monitor())
            {
                device[false].Volume = 0;
                device.Start(input, false, true, 0, 1);
                Thread.Sleep(175);
                Check(device.Position(false) > 0, "Windows silent playback");
                device.Stop(false);
            }
            using (var bus = new CYEKSoundFactory.Monitor(offline: true))
            {
                var dry = new Clip("Preview", [.1f, .2f, .3f, .4f], 48000, 1);
                var fx = new Clip("Rack", [-.1f, -.2f, -.3f, -.4f], 48000, 1);
                float[] read = new float[10];
                bus[false].Volume = 1;
                bus[true].Volume = .5f;
                bus.Start(dry, false, true, .25, .75);
                bus.Read(read, 0, 10);
                Check(read.SequenceEqual(new[] { .2f, .2f, .3f, .3f, .2f, .2f, .3f, .3f, .2f, .2f }), "preview loops inside selection");
                var held = bus.Position(false);
                bus.Start(fx, true, true, 0, 1);
                bus.Read(read, 0, 10);
                Check(read.SequenceEqual(new[] { -.05f, -.05f, -.1f, -.1f, -.15f, -.15f, -.2f, -.2f, -.05f, -.05f }), "rack loop and independent gain, no preview leak");
                Check(!bus.IsPlaying(false) && bus.Position(false) == held, "exclusive playback freezes preview cursor");
                bus[false].Loop = false;
                bus.Stop(false);
                Check(bus.IsPlaying(true) && bus[true].Loop, "preview stop and loop do not affect rack");
                bus.Start(dry, false, false, 0, 1);
                bus.Stop(true);
                bus.Read(read, 0, 10);
                Check(!bus.IsPlaying(false) && read[6] == .4f && read[8] == 0, "rack stop does not cut preview, no loop tail");
                bus.Start(fx, true, true, .5, 1);
                bus.Read(read, 0, 10);
                Check(read[0] == -.15f && read[4] == -.15f && read[8] == -.15f, "rack loops selected frames");
            }
            foreach (bool rack in new[] { false, true })
            {
                using var bus = new CYEKSoundFactory.Monitor(offline: true);
                var clip = new Clip("Sentinels", [-1f, .25f, .5f, 1f], 48000, 1);
                bus[rack].Volume = 1;
                var read = new float[12];
                bus.Start(clip, rack, false, .25, .75, .95);
                bus.Read(read, 0, 12);
                Check(read.SequenceEqual(new[] { .25f, .25f, .5f, .5f, 0, 0, 0, 0, 0, 0, 0, 0 }), $"rack={rack} outside click and bounded one-shot");
                bus.Start(clip, rack, true, 0, 1);
                bus.SelectionChanged(rack, .25, .75);
                bus.Read(read, 0, 12);
                Check(read.SequenceEqual(new[] { .25f, .25f, .5f, .5f, .25f, .25f, .5f, .5f, .25f, .25f, .5f, .5f }), $"rack={rack} selection change and loop boundary");
                bus[rack].Loop = false;
                bus.Read(read, 0, 12);
                Check(read.All(x => x == 0), $"rack={rack} disabling loop at boundary stops");
            }
            var meter = new LevelMeter();
            for (int i = 0; i < 48000; i++)
            {
                double value = .1 * Math.Sin(2 * Math.PI * 997 * i / 48000);
                meter.Add(value, value);
            }
            var level = meter.Read();
            Check(Math.Abs(level.Lufs + 20) < .08 && Math.Abs(level.Peak + 20) < .01, $"K weighted LUFS-M {level.Lufs:F3}, dBFS {level.Peak:F3}");
            for (int i = 0; i < 24000; i++) meter.Add(0, 0);
            Check(double.IsNegativeInfinity(meter.Read().Lufs), "meter silence");
            Check(Updates.Order("v0.1beta") < Updates.Order("v0.1beta2") && Updates.Order("v0.1beta2") < Updates.Order("v0.1") && Updates.Order("v0.1") < Updates.Order("v0.2beta"), "release version ordering");
            var install = Directory.CreateDirectory(Path.Combine(home, "Installed")).FullName;
            var update = Directory.CreateDirectory(Path.Combine(home, "Update")).FullName;
            foreach (var name in Updates.Files)
            {
                File.WriteAllText(Path.Combine(install, name), "old");
                File.WriteAllText(Path.Combine(update, name), "new");
            }
            string userFile = Path.Combine(install, "MyFile.txt");
            File.WriteAllText(userFile, "preserve");
            var zip = Path.Combine(home, "sample.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(update, zip);
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(zip)));
            bool bad = false;
            try { Updates.Validate(zip, new string('0', 64)); } catch (InvalidDataException) { bad = true; }
            Check(bad, "tampered download rejected");
            try { Updates.Install(install, zip, digest, () => throw new IOException("failed launch")); } catch (IOException) { }
            Check(Updates.Files.All(n => File.ReadAllText(Path.Combine(install, n)) == "old"), "failed restart rolls back application files");
            bool launched = false;
            Updates.Install(install, zip, digest, () => launched = true);
            Check(launched && File.ReadAllText(userFile) == "preserve" && Updates.Files.All(n => File.ReadAllText(Path.Combine(install, n)) == "new"), "update replaces only application files");
            if (args.Length == 1 && args[0] == "--live")
            {
                var actual = Updates.Latest().GetAwaiter().GetResult()!;
                Check(actual.Tag == Updates.Tag, "GitHub release discovered");
                var downloaded = Updates.Download(actual, new Progress<double>()).GetAwaiter().GetResult();
                Check(File.Exists(downloaded), "GitHub update ZIP verified");
            }
            else if (args.Length > 0) RunWindow(home);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Console.WriteLine("Test directory " + home); }
    }
    static void RunWindow(string home)
    {
        var app = new App();
        app.InitializeComponent();

        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false, Width = 1707, Height = 1018 };
        T Find<T>(string id) where T : FrameworkElement => (T)w.FindName(id);
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Shot(string name)
        {
            w.UpdateLayout();
            var image = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(name + ".png"); enc.Save(output);
        }
        Exception? error = null;
        w.ContentRendered += async (_, _) =>
        {
            try
            {
                var view = Find<WaveView>("Preview");
                var files = Find<DataGrid>("Files");
                for (int i = 0; i < 100 && view.Audio == null; i++) await Task.Delay(100);
                Console.WriteLine(Find<TextBlock>("Status").Text);
                Check(files.Items.Count > 0 && view.Audio != null, $"library {files.Items.Count} files");
                await Task.Delay(400);
                var bus = (CYEKSoundFactory.Monitor)typeof(MainWindow).GetField("monitor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(w)!;
                Check(!bus.IsPlaying(false), "no unsolicited playback on startup");
                if (files.Items.Count > 1)
                {
                    files.SelectedIndex = 1;
                    await Task.Delay(300);
                    Check(bus.IsPlaying(false), "automatic preview on selection");
                    var expected = (Entry)files.Items[1];
                    Check(files.SelectedItems.Count == 1 && ReferenceEquals(files.SelectedItem, expected)
                        && view.Audio!.Data.SequenceEqual(SoundFile.Read(expected.Path).Data),
                        "selection and preview switch after the first thumbnail loads");
                    var samples = new float[4096];
                    bus.Read(samples, 0, samples.Length);
                    using var reference = new CYEKSoundFactory.Monitor(offline: true);
                    reference[false].Volume = bus[false].Volume;
                    reference.Start(SoundFile.Read(expected.Path), false, false, 0, 1);
                    var correct = new float[samples.Length];
                    reference.Read(correct, 0, correct.Length);
                    Check(samples.SequenceEqual(correct), "preview outputs the second file's PCM");
                    files.SelectedIndex = 0;
                    files.SelectedIndex = 1;
                    files.SelectedIndex = 0;
                    await Task.Delay(300);
                    Check(view.Audio!.Data.SequenceEqual(SoundFile.Read(((Entry)files.Items[0]).Path).Data), "rapid switches use final selection");
                    bus.Start(view.Audio!, true, true, 0, 1);
                    files.SelectedIndex = 1;
                    await Task.Delay(300);
                    Check(bus.IsPlaying(true), "automatic preview respects rack playback");
                    bus.Stop(true);
                }
                Check(Find<TreeView>("Folders").TranslatePoint(new Point(), Find<DockPanel>("Side")).Y <= 56 && Find<TextBlock>("TotalFiles").Text == files.Items.Count.ToString("N0"), "one-row library count and compact folder header");
                Shot("Preview");
                object? Call(string method, params object[] args) => typeof(MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, args);
                var busy = (long)Call("BeginBusy", "正在加载素材库", "正在建立索引…", true)!;
                Call("SetProgress", 50d, "正在加载音效文件…"); Shot("Progress");
                Check(Find<Grid>("Busy").IsVisible && Find<ProgressBar>("Progress").Value == 50, "centered progress");
                Call("EndBusy", busy);
                Call("ApplyScale", 80); await Task.Delay(120);
                Check(Math.Abs(Find<Grid>("Shell").LayoutTransform.Value.M11 - .8) < .001, "80% UI scale");
                Call("ApplyScale", 100); await Task.Delay(150);
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var note = app.Windows.OfType<Window>().Single(x => x != w);
                    var panel = (StackPanel)note.Content;
                    panel.Children.OfType<CheckBox>().Single().IsChecked = true;
                    panel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                timer.Start(); Call("ShowNotes");
                Check(Library.Load<Library>("library.json").HideNotes, "release notes opt-out");
                view.SelectRegion(.10, .65);
                var handle = Find<Button>("DragClip");
                void CheckPreviewHandle()
                {
                    var pane = Find<DockPanel>("LeftPane");
                    var p = handle.TranslatePoint(new Point(), pane);
                    Check(handle.IsEnabled && handle.IsVisible && p.Y < 15 &&
                        pane.ActualWidth - p.X - handle.ActualWidth < 16 && handle.ActualHeight <= 34,
                        "compact preview WAV handle at top right");
                }
                CheckPreviewHandle();
                var dropZone = Find<Grid>("DropZone");
                dropZone.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                await Task.Delay(250);
                var rack = Find<WaveView>("Output");
                var cut = view.Audio!.Slice(.1, .65);
                Check(rack.Audio != null && rack.Audio.Data.SequenceEqual(cut.Data), "send selection to rack");
                var pitch = Engine.Render(cut, new(PitchCents: 300, Time: 1.1));
                Check(pitch.Data.All(float.IsFinite) && pitch.Data.Any(x => Math.Abs(x) > .001), "pitch actual sample");
                var dry = ShellPath(MainWindow.ExportForDrag(cut, false));
                Check(SoundFile.Read(dry).Frames == cut.Frames, "CF_HDROP dry selection");
                var reverse = Find<System.Windows.Controls.Primitives.ToggleButton>("Reverse");
                reverse.IsChecked = true; reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(400);
                Check(rack.Audio!.Data[0] == cut.Data[^cut.Channels], "reverse UI");
                var wet = SoundFile.Read(ShellPath(MainWindow.ExportForDrag(rack.Audio, true)));
                Check(wet.Frames == cut.Frames && Math.Abs(wet.Data[100] - rack.Audio.Data[100]) < .000001, "CF_HDROP wet WAV");
                Shot("Factory");
                var previewPitch = Find<Dial>("PreviewPitch");
                var rackPitch = (Dial)Find<System.Windows.Controls.Primitives.UniformGrid>("TimeDials").Children[0];
                foreach (var dial in new[] { previewPitch, rackPitch })
                {
                    Check(dial.IsPitch && dial.Min == -1200 && dial.Max == 1200 && dial.Value == 0 && dial.Step == 1 && dial.Format(0) == "0 音分", "centered cents dial");
                    Check(dial.Format(-1200) == "-1200 音分" && dial.Format(1200) == "+1200 音分", "signed octave endpoints");
                }
                previewPitch.SetValueDirect(-1200); rackPitch.SetValueDirect(1200);
                Shot("Cents");
                previewPitch.Reset(); rackPitch.Reset();
                Click("FilterMode");
                void EnableCut(string name, bool on)
                {
                    var toggle = Find<System.Windows.Controls.Primitives.ToggleButton>(name);
                    toggle.IsChecked = on; toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                EnableCut("LowOn", true); EnableCut("HighOn", true);
                await Task.Delay(400);
                Check(rack.Audio != null && !rack.Audio.Data.SequenceEqual(cut.Data) && Find<EqGraph>("Curve").IsVisible, "dual EQ panel");
                Shot("EQ");
                var audioBefore = rack.Audio!.Data;
                rack.SelectRegion(.1, .7);
                await (Task)Call("SaveSession")!;
                Click("ClearButton");
                Check(rack.Audio == null && !rack.Selected && Find<Grid>("DropZone").IsVisible && view.Audio != null && reverse.IsChecked == false, "Clear resets rack without affecting preview");
                Call("PrepareResume");
                await (Task)Call("RestoreSession")!;
                await Task.Delay(450);
                Check(rack.Audio!.Data.SequenceEqual(audioBefore) && rack.A == .1 && rack.B == .7 && reverse.IsChecked == true, "update restores input, EQ, reversal and selection");
                Check(File.Exists(Path.Combine(home, "UpdateBackup", "library.json")), "library backed up before update");
                rack.Reset();
                w.Width = 853; w.Height = 1018; await Task.Delay(350); Shot("HalfEQ");
                EnableCut("LowOn", false); EnableCut("HighOn", false); Click("FilterMode"); await Task.Delay(400);
                w.Width = 853; w.Height = 1018; await Task.Delay(240);
                Shot("Half");
                CheckPreviewHandle();
                Check(Find<Dial>("PreviewPitch").Value == 0 && Find<Dial>("PreviewSpeed").Value == 1 && Find<Dial>("PreviewSpeed").ActualHeight >= 80, "preview dials displayed and initialized");
                Check(view.ActualWidth > 600 && rack.ActualWidth > 670 && view.ActualHeight > 55 && rack.ActualHeight > 60, "half screen waveform layout");
                Click("BrowseToggle"); await Task.Delay(150); Shot("Folders");
                rack.SelectRegion(.10, .60);
                reverse.IsChecked = false; reverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(250);
                Check(rack.Audio!.Data.SequenceEqual(cut.Data) && rack.A == .4 && rack.B == .9, "reverse off and mirror selection");
                Click("Trim"); await Task.Delay(250);
                Check(Math.Abs(rack.Audio!.Frames - cut.Frames * .5) < 2, "rack crop");
                w.Width = 740; w.Height = 790; await Task.Delay(300); Shot("Small");
                var selected = (Entry)files.SelectedItem;
                var method = typeof(MainWindow).GetMethod("Rate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                method.Invoke(w, new object[] { selected, 4 });
                Check(Library.Load<Library>("library.json").Ratings[selected.Path] == 4, "rating persisted");
                var stars = Find<System.Windows.Controls.Primitives.UniformGrid>("StarIndex");
                void Star(int n) => ((Button)stars.Children[n - 1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Star(4);
                Check(stars.Children.Count == 5 && files.Items.Count == 1 && files.SelectedItem == selected, "exact star index shows 4-star row");
                Star(3);
                Check(files.Items.Count == 0, "exact star index excludes 4-star rows from 3 stars");
                Star(3);
                Check(files.Items.Count > 0, "repeat star click clears category");
                Find<TextBox>("Search").Text = "__not_a_sound_file__";
                Check(!handle.IsEnabled, "preview export disabled without source");
                Check(files.Items.Count == 0 && rack.Audio != null, "search, rack independence");
                var root = Path.Combine(home, "DropTest");
                var nested = Directory.CreateDirectory(Path.Combine(root, "Subfolder")).FullName;
                SoundFile.Write(Path.Combine(nested, "one.wav"), cut);
                var paths = new[] { root, root };
                await (Task)Call("ImportFolders", (object)paths)!;
                Check(files.Items.Count == 1 && Find<TextBox>("Search").Text == "", "folder import clears filters and scans subfolders");
                SoundFile.Write(Path.Combine(nested, "two.wav"), cut);
                await (Task)Call("ImportFolders", (object)new[] { root })!;
                Check(files.Items.Count == 2 && Library.Load<Library>("library.json").Roots.Count(p => p == root) == 1, "folder re-drop indexes new samples without duplication");
            }
            catch (Exception e) { error = e; }
            finally { w.Close(); }
        };
        app.Run(w);
        if (error != null) throw error;
    }
}
