using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;


namespace CYEKSoundFactory;

public sealed record AppIconChoice
{
    // follow uses the active theme. A named choice or custom image stays fixed.
    public string Id { get; init; } = "follow";
    public byte[]? CustomPng { get; init; }
}

public static class AppIcons
{
    public const string FileName = "app-icon.json";
    public static readonly (string Id, string Name, string Resource)[] Styles =
    [
        ("mint", "深海薄荷", "01-DeepMint"),
        ("live", "石墨网格", "02-Graphite"),
        ("work", "岩灰工作台", "03-Workbench"),
        ("prism", "光谱", "04-Spectrum"),
        ("studio", "晨雾", "05-Mist"),
        ("oled", "黑曜石", "06-Obsidian"),
        ("tape", "琥珀磁带", "07-AmberTape"),
        ("fruit", "果橙", "08-Tangerine"),
        ("paper", "米纸青苔 · CY", "10-CY-Layers"),
        ("paper-wave", "米纸波形", "09-SagePaper")
    ];
    static readonly Dictionary<string, BitmapFrame> Cache = new();

    public static BitmapFrame BuiltIn(string? id)
    {
        var entry = Styles.FirstOrDefault(s => s.Id == id);
        if (entry.Id == null) entry = Styles[0];
        if (Cache.TryGetValue(entry.Id, out var frame)) return frame;
        using var stream = typeof(AppIcons).Assembly.GetManifestResourceStream("Icons/" + entry.Resource + ".ico")
            ?? throw new FileNotFoundException(entry.Resource);
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame = decoder.Frames.MaxBy(f => f.PixelWidth)!;
        frame.Freeze();
        return Cache[entry.Id] = frame;
    }

    public static BitmapSource Resolve(AppIconChoice choice, string? themeId)
    {
        if (choice is { Id: "custom", CustomPng: { Length: > 0 and <= 600000 } bytes })
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                if (frame.PixelWidth == 256 && frame.PixelHeight == 256) { frame.Freeze(); return frame; }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* Damaged preference: use the theme icon. */ }
        }
        return BuiltIn(Styles.Any(s => s.Id == choice.Id) ? choice.Id : themeId);
    }

    public static byte[] Import(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length is 0 or > 16777216) throw new InvalidDataException("请选择 16 MB 以内的图片。");
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder or IconBitmapDecoder))
            throw new InvalidDataException("支持 PNG、JPG 和 ICO。");
        var frame = decoder.Frames.MaxBy(f => (long)f.PixelWidth * f.PixelHeight)!;
        if (Math.Max(frame.PixelWidth, frame.PixelHeight) > 4096)
            throw new InvalidDataException("图片长边不能超过 4096 像素。");
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        var scale = 256d / Math.Max(frame.PixelWidth, frame.PixelHeight);
        double w = scale * frame.PixelWidth, h = scale * frame.PixelHeight;
        using (var dc = visual.RenderOpen()) dc.DrawImage(frame, new Rect((256 - w) / 2, (256 - h) / 2, w, h));
        var square = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        square.Render(visual);
        var pixels = new byte[256 * 256 * 4];
        square.CopyPixels(pixels, 1024, 0);
        if (!pixels.Any(b => b != 0)) throw new InvalidDataException("图片完全透明，请换一张图片。");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(square));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}

public partial class MainWindow
{
    AppIconChoice iconChoice = Library.Load<AppIconChoice>(AppIcons.FileName);
    internal void RefreshAppIcon(string? previewTheme = null, AppIconChoice? previewChoice = null)
    {
        var source = AppIcons.Resolve(previewChoice ?? iconChoice, previewTheme ?? library.ThemeId);
        Icon = BrandIcon.Source = source;
        if (DockBarContent.Children.Count > 0) BuildDockBar(dockEdge);
    }

    void ShowIconPicker()
    {
        var draft = iconChoice;
        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        var dialog = MakeDialog("软件图标", 548, 550, body);
        var grid = new UniformGrid { Columns = 4, Rows = 3, Margin = new Thickness(0, 12, 0, 10) };
        var status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Height = 48 };
        var choices = new Dictionary<string, Button>();
        void SelectIcon(string id)
        {
            draft = draft with { Id = id };
            RefreshAppIcon(previewChoice: draft);
            dialog.Icon = Icon;
            foreach (var (key, button) in choices)
            {
                button.BorderBrush = key == id ? Paint.Mint : Brushes.Transparent;
                button.Background = key == id ? Themes.Ink("Selected") : Themes.Ink("ButtonBg");
            }
            choices["custom"].IsEnabled = draft.CustomPng != null;
            status.Foreground = Paint.Dim;
            status.Text = id == "follow" ? "图标跟随主题，当前为「" + Themes.Find(library.ThemeId).Name + "」。" :
                id == "custom" ? "将保存图片副本。移动原图后仍可使用。" :
                "已固定为「" + AppIcons.Styles.FirstOrDefault(s => s.Id == id).Name + "」。切换主题时图标保持不变。";
        }
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, caption) in new[] { ("follow", "跟随主题"), ("custom", "我的图片") })
        {
            var mode = DialogButton(caption, () => SelectIcon(key), minWidth: 100);
            mode.Margin = new Thickness(0, 0, 8, 0);
            choices[key] = mode;
            modes.Children.Add(mode);
        }
        modes.Children.Add(DialogButton("导入图片…", () =>
        {
            var picker = new OpenFileDialog { Filter = "图标和图片|*.png;*.jpg;*.jpeg;*.ico", CheckFileExists = true };
            if (picker.ShowDialog(dialog) != true) return;
            try
            {
                draft = draft with { CustomPng = AppIcons.Import(picker.FileName) };
                SelectIcon("custom");
            }
            catch (Exception ex)
            {
                status.Foreground = Paint.Amber;
                status.Text = ex is InvalidDataException ? ex.Message : "无法读取图片，请选择有效的 PNG、JPG 或 ICO。";
            }
        }, "PNG、JPG、ICO，最大 16 MB"));
        body.Children.Add(modes);
        foreach (var style in AppIcons.Styles)
        {
            var col = new StackPanel { Orientation = Orientation.Vertical };
            var image = new Image { Source = AppIcons.BuiltIn(style.Id), Width = 61, Height = 61 };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            col.Children.Add(image);
            col.Children.Add(new TextBlock { Text = style.Name, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
            var button = new Button { Tag = style.Id, Height = 100, Margin = new Thickness(3), Content = col, Focusable = true };
            button.Click += (_, _) => SelectIcon(style.Id);
            choices[style.Id] = button;
            grid.Children.Add(button);
        }
        body.Children.Add(grid);
        body.Children.Add(status);
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = DialogButton("取消", () => dialog.DialogResult = false, minWidth: 80);
        cancel.IsCancel = true;
        foot.Children.Add(cancel);
        var save = DialogButton("应用", () =>
        {
            try { Library.Store(AppIcons.FileName, draft); }
            catch (Exception) { status.Foreground = Paint.Amber; status.Text = "图标保存失败，请检查设置目录的写入权限。"; return; }
            iconChoice = draft;
            dialog.DialogResult = true;
        }, minWidth: 92);
        save.Tag = "save-icon"; save.IsDefault = true;
        save.Background = Themes.Ink("Accent");
        save.Foreground = Themes.Ink("OnAccent");
        foot.Children.Add(save);
        body.Children.Add(foot);
        dockSettingsOpen = true;
        try
        {
            var selected = draft.Id ?? "follow";
            if (!choices.ContainsKey(selected) || (selected == "custom" && draft.CustomPng == null)) selected = "follow";
            SelectIcon(selected);
            dialog.ShowDialog();
        }
        finally { dockSettingsOpen = false; RefreshAppIcon(); }
    }
}
