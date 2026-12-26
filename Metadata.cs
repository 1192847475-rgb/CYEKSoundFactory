using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CYEKSoundFactory;

public partial class MainWindow
{
    bool favOnly;

    void InitMetadata()
    {
        favOnly = library.FavoritesOnly;
        FavOnly.IsChecked = favOnly;
    }

    void FavFilterChanged(object sender, RoutedEventArgs e)
    {
        favOnly = FavOnly.IsChecked == true;
        library.FavoritesOnly = favOnly;
        SaveLibrary();
        Filter();
    }

    void ToggleFavorite(Entry item) => SetFavorite(item, !item.Favorite);

    void SetFavorite(Entry item, bool value)
    {
        if (item.Favorite == value) return;
        item.Favorite = value;
        if (value) library.Favorites.Add(item.Path); else library.Favorites.Remove(item.Path);
        SaveLibrary();
        if (!Matches(item)) Filter(); else Files.Items.Refresh();
    }

    void MenuFavorite(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Entry item) ToggleFavorite(item);
    }

    void ListRightDown(object sender, MouseButtonEventArgs e)
    {
        var row = ParentOf<DataGridRow>(e.OriginalSource);
        if (row != null) row.IsSelected = true;
    }

    void EditTags(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is Entry item) EditMetadata(item);
        else Status.Text = "请先选择音效";
    }

    void EditMetadata(Entry item)
    {
        var panel = new StackPanel { Margin = new Thickness(26, 20, 26, 22) };
        var dialog = new Window
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 560,
            Title = "标签与备注",
            Background = Themes.Ink("Panel"),
            Foreground = Paint.White,
            Content = panel,
            ShowInTaskbar = false,
            FontFamily = FontFamily,
            FontSize = 14
        };
        void Label(string text, int gap = 12) => panel.Children.Add(new TextBlock
        {
            Text = text, Foreground = Paint.Mint, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, gap, 0, 6)
        });
        panel.Children.Add(new TextBlock { Text = item.FileName, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Paint.White });
        panel.Children.Add(new TextBlock { Text = item.Path, FontSize = 11, Foreground = Paint.Dim, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        Label("标签", 16);
        Border Frame(TextBox box)
        {
            var frame = new Border
            {
                Background = Themes.Ink("Plot"), BorderBrush = Themes.Ink("Line"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = box
            };
            box.Background = Brushes.Transparent; box.BorderThickness = new Thickness(0);
            box.GotKeyboardFocus += (_, _) => frame.BorderBrush = Paint.Mint;
            box.LostKeyboardFocus += (_, _) => frame.BorderBrush = Themes.Ink("Line");
            return frame;
        }
        var tagBox = new TextBox
        {
            Text = string.Join("  ", item.Tags), Foreground = Paint.White, CaretBrush = Paint.White,
            Padding = new Thickness(8, 6, 8, 6), FontSize = 14
        };
        panel.Children.Add(Frame(tagBox));
        panel.Children.Add(new TextBlock { Text = "用逗号或空格分隔多个标签，搜索框可直接搜标签和备注", FontSize = 12, Foreground = Paint.Dim, Margin = new Thickness(0, 5, 0, 0) });
        Label("备注");
        var noteBox = new TextBox
        {
            Text = item.Note ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Foreground = Paint.White,
            CaretBrush = Paint.White, Padding = new Thickness(8, 6, 8, 6), FontSize = 14
        };
        panel.Children.Add(Frame(noteBox));
        var favorite = new CheckBox
        {
            Content = "收藏此音效", IsChecked = item.Favorite, Foreground = Paint.White,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 16, 0, 16)
        };
        panel.Children.Add(favorite);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", Width = 92, Height = 34, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "保存", Width = 92, Height = 34, IsDefault = true, Background = Themes.Ink("Accent"), Foreground = Themes.Ink("OnAccent"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0) };
        save.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel); buttons.Children.Add(save);
        panel.Children.Add(buttons);
        tagBox.Focus();
        tagBox.CaretIndex = tagBox.Text.Length;
        if (dialog.ShowDialog() != true) return;
        var tags = ParseTags(tagBox.Text);
        string note = noteBox.Text.Trim();
        bool isFavorite = favorite.IsChecked == true;
        if (item.Tags.SequenceEqual(tags) && (item.Note ?? "") == note && item.Favorite == isFavorite) return;
        ApplyMetadata(item, tags, note, isFavorite);
    }

    static string[] ParseTags(string text) =>
        text.Split([',', '，', ';', '；', '、', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Length > 24 ? t[..24] : t)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();

    void ApplyMetadata(Entry item, string[] tags, string note, bool favorite)
    {
        if (tags.Length == 0) library.Tags.Remove(item.Path); else library.Tags[item.Path] = tags;
        if (note.Length == 0) library.Notes.Remove(item.Path); else library.Notes[item.Path] = note;
        if (favorite) library.Favorites.Add(item.Path); else library.Favorites.Remove(item.Path);
        item.Tags = tags; item.Note = note.Length == 0 ? null : note; item.Favorite = favorite;
        SaveLibrary();
        if (Matches(item)) Files.Items.Refresh(); else Filter();
    }

    bool Matches(Entry x) =>
        Matches(x, Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries), BuildFolderModel());

    bool Matches(Entry x, string[] tokens, FolderModel model) =>
        (exact > 0 ? x.Rating == exact : x.Rating >= minimum)
        && (!favOnly || x.Favorite)
        && InScope(x, SelectedFolderKey, model)
        && tokens.All(t => x.Path.Contains(t, StringComparison.OrdinalIgnoreCase)
            || x.Tags.Any(g => g.Contains(t, StringComparison.OrdinalIgnoreCase))
            || (x.Note?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false));
}
