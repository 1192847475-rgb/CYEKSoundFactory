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
        if (favOnly == library.FavoritesOnly) return;
        library.FavoritesOnly = favOnly;
        if (!SaveLibrary())
        {
            FavOnly.IsChecked = library.FavoritesOnly = favOnly = !favOnly;
            return;
        }
        Filter();
    }

    void ToggleFavorite(Entry item) => SetFavorite(item, !item.Favorite);

    void SetFavorite(Entry item, bool value)
    {
        if (item.Favorite == value) return;
        if (value) library.Favorites.Add(item.Path); else library.Favorites.Remove(item.Path);
        if (!SaveLibrary())
        {
            if (value) library.Favorites.Remove(item.Path); else library.Favorites.Add(item.Path);
            return;
        }
        InvalidateSearch();
        item.Favorite = value;
        if (typingJob != null || !Matches(item) || favOnly && !Files.Items.Contains(item)) RefilterEdited();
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

    Action<string> copyText = Clipboard.SetText;
    void CopyPath(object sender, RoutedEventArgs e) => CopyEntry(false);
    void CopyFileName(object sender, RoutedEventArgs e) => CopyEntry(true);
    void CopyEntry(bool nameOnly)
    {
        if (Files.SelectedItem is not Entry item) return;
        var text = nameOnly ? item.FileName : item.Path;
        CopyText(text, "已复制  " + text);
    }
    void CopyText(string text, string message)
    {
        try { copyText(text); Status.Text = message; }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "剪贴板正忙，请重试"; }
    }

    (int Count, double Seconds, int Favorites, int Unrated) ListStats()
    {
        int count = 0, favorites = 0, unrated = 0;
        double seconds = 0;
        if (Files.ItemsSource is IEnumerable<object> rows)
            foreach (var row in rows)
                if (row is Entry item)
                {
                    count++;
                    seconds += item.Seconds;
                    if (item.Favorite) favorites++;
                    if (item.Rating == 0) unrated++;
                }
        return (count, Math.Round(seconds, 3), favorites, unrated);
    }

    void CopyListStats(object sender, RoutedEventArgs e)
    {
        var (count, seconds, favorites, unrated) = ListStats();
        CopyText("音效数\t总时长（秒）\t收藏数\t未评分数\r\n" +
            FormattableString.Invariant($"{count}\t{seconds:0.000}\t{favorites}\t{unrated}"), "已复制列表统计，可粘贴到表格");
        e.Handled = true;
    }

    void ShowListStats(object sender, RoutedEventArgs e)
    {
        var (count, seconds, favorites, unrated) = ListStats();
        Status.Text = $"音效 {count:N0} · 总时长 {Math.Floor(seconds / 3600):0}:{(int)(seconds / 60 % 60):00}:{seconds % 60:00.000} · 收藏 {favorites:N0} · 未评分 {unrated:N0}";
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
        var error = new TextBlock { Foreground = Paint.Amber, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        save.Click += (_, _) =>
        {
            var tags = ParseTags(tagBox.Text);
            string note = noteBox.Text.Trim();
            bool isFavorite = favorite.IsChecked == true;
            if (item.Tags.SequenceEqual(tags) && (item.Note ?? "") == note && item.Favorite == isFavorite ||
                ApplyMetadata(item, tags, note, isFavorite))
                dialog.DialogResult = true;
            else error.Text = Status.Text + "。请检查写入权限或可用空间后重试。";
        };
        buttons.Children.Add(cancel); buttons.Children.Add(save);
        panel.Children.Add(buttons);
        tagBox.Focus();
        tagBox.CaretIndex = tagBox.Text.Length;
        dialog.ShowDialog();
    }

    static string[] ParseTags(string text) =>
        text.Split([',', '，', ';', '；', '、', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => Library.LimitText(t, 24))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();

    bool ApplyMetadata(Entry item, string[] tags, string note, bool favorite)
    {
        if (!SaveMetadata(item, tags, note, favorite)) return false;
        InvalidateSearch();
        item.Tags = tags; item.Note = note.Length == 0 ? null : note; item.Favorite = favorite;
        if (typingJob != null || !Matches(item) || !Files.Items.Contains(item)) RefilterEdited();
        return true;
    }

    // Publish observable row changes only after the atomic replacement succeeds.
    bool SaveMetadata(Entry item, string[] tags, string? note, bool favorite)
    {
        string path = item.Path;
        var oldTags = library.Tags.GetValueOrDefault(path);
        var oldNote = library.Notes.GetValueOrDefault(path);
        bool oldFavorite = library.Favorites.Contains(path);
        void Set(string[]? values, string? text, bool fav)
        {
            if (values == null) library.Tags.Remove(path); else library.Tags[path] = values;
            if (text == null) library.Notes.Remove(path); else library.Notes[path] = text;
            if (fav) library.Favorites.Add(path); else library.Favorites.Remove(path);
        }
        Set(tags.Length == 0 ? null : tags, string.IsNullOrEmpty(note) ? null : note, favorite);
        if (SaveLibrary()) return true;
        Set(oldTags, oldNote, oldFavorite);
        return false;
    }

    bool Matches(Entry x) =>
        (exact > 0 ? x.Rating == exact : x.Rating >= minimum)
        && (!favOnly || x.Favorite)
        && InScope(x, SelectedFolderKey, BuildFolderModel())
        && MatchesSearch(x, SearchTerms(Search.Text));

    // A path contributes 16 bytes, independent of its length. A missing bigram
    // rules it out; hits still go through the original ordinal substring test.
    // Surrogates and metadata are never excluded by this path-only screen.
    readonly record struct PathMask(ulong First, ulong Second)
    {
        public bool Covers(PathMask other) => (First & other.First) == other.First && (Second & other.Second) == other.Second;

        public static PathMask Create(string text)
        {
            ulong first = 0, second = 0;
            int previous = 0, before = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsSurrogate(c)) return new(ulong.MaxValue, ulong.MaxValue);
                int current = char.ToUpperInvariant(c);
                // Keep punctuation and path separators from saturating the
                // masks. Unindexed characters still participate in the exact
                // check. Separate Han singles/pairs from Latin pairs/triples.
                if (c is >= '\u4e00' and <= '\u9fff')
                {
                    second |= 1UL << (48 + ((c ^ (c >> 4)) & 15));
                    if (previous is >= '\u4e00' and <= '\u9fff')
                        second |= 1UL << (32 + (((previous * 31 + current) ^ (previous >> 4) ^ (current >> 5)) & 15));
                }
                else if (current is >= 'A' and <= 'Z' && previous is >= 'A' and <= 'Z')
                {
                    int pair = previous * 31 + current;
                    second |= 1UL << (int)(unchecked((uint)pair * 2654435761u) >> 27);
                    if (before is >= 'A' and <= 'Z')
                        first |= 1UL << (int)(unchecked((uint)(before * 961 + pair) * 2654435761u) >> 26);
                }
                before = previous;
                previous = current;
            }
            return new(first, second);
        }
    }

    // When one extension dominates, only the exceptions need a substring
    // check for queries contained in that extension. Never assume all files
    // are WAV, or that a sample proves a match.
    sealed record PathIndex(PathMask[] Masks, string Extension, int[] Exceptions)
    {
        public static PathIndex Build(List<Entry> rows, CancellationToken token)
        {
            var masks = new PathMask[rows.Count];
            Parallel.For(0, rows.Count, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 },
                i => masks[i] = PathMask.Create(rows[i].Path));
            var extension = Enumerable.Range(0, 32)
                .Select(i => Path.GetExtension(rows[i * (rows.Count / 32)].Path))
                .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                .MaxBy(g => g.Count())!.Key;
            var exceptions = new List<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                if (rows[i].Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                exceptions.Add(i);
                if (exceptions.Count > rows.Count / 10) return new(masks, "", []);
            }
            return new(masks, extension, exceptions.ToArray());
        }
    }

    PathIndex? pathIndex;
    async Task IndexPaths(List<Entry> rows, CancellationToken token)
    {
        if (rows.Count < 24000) return;
        try
        {
            var index = await Task.Run(() => PathIndex.Build(rows, token), token);
            if (ReferenceEquals(rows, entries) && !token.IsCancellationRequested) pathIndex = index;
        }
        catch (OperationCanceledException) { }
    }

    enum SearchField { Any, File, Tag, Note, Shorter, Longer, Format, Channels, Rate, Unrated, Untagged, MissingNote }
    readonly record struct Term(SearchField Field, string Text, double Number = 0)
    {
        // Unified ideographs have no case variants. Ordinal search can use
        // vectorized char comparisons even in paths containing non-ASCII text.
        public StringComparison Comparison { get; } = Text.All(c => c is >= '\u4e00' and <= '\u9fff')
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    }
    static Term[] SearchTerms(string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t =>
        {
            int colon = t.AsSpan().IndexOfAny(':', '：');
            if (colon > 0 && colon < t.Length - 1)
            {
                var value = t[(colon + 1)..];
                if (t[..colon] == "时长" && value.Length > 1 && value[0] is '<' or '>' &&
                    double.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture, out var seconds) && double.IsFinite(seconds))
                    return new Term(value[0] == '<' ? SearchField.Shorter : SearchField.Longer, value, seconds);
                if (t[..colon] == "格式" && value.TrimStart('.').Length > 0)
                    return new Term(SearchField.Format, value.TrimStart('.'));
                if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number) && number > 0)
                {
                    if (t[..colon] == "通道") return new Term(SearchField.Channels, value, number);
                    if (t[..colon] == "采样率") return new Term(SearchField.Rate, value, number);
                }
                if (t[..colon] == "缺少")
                {
                    if (value == "星级") return new Term(SearchField.Unrated, value);
                    if (value == "标签") return new Term(SearchField.Untagged, value);
                    if (value == "备注") return new Term(SearchField.MissingNote, value);
                }
                var field = t[..colon] switch
                {
                    "文件名" => SearchField.File, "标签" => SearchField.Tag, "备注" => SearchField.Note,
                    _ => SearchField.Any
                };
                if (field != SearchField.Any) return new Term(field, value);
            }
            return new Term(SearchField.Any, t);
        }).ToArray();

    static bool MatchesSearch(Entry x, Term[] terms)
    {
        foreach (var term in terms)
        {
            var field = term.Field;
            var cmp = term.Comparison;
            var text = term.Text;
            switch (field)
            {
                case SearchField.Shorter: if (x.Seconds >= term.Number) return false; continue;
                case SearchField.Longer: if (x.Seconds <= term.Number) return false; continue;
                case SearchField.Format:
                    if (!Path.GetExtension(x.Path.AsSpan()).TrimStart('.').Equals(text, StringComparison.OrdinalIgnoreCase)) return false;
                    continue;
                case SearchField.Channels: if (x.Channels != term.Number) return false; continue;
                case SearchField.Rate: if (x.Rate != term.Number) return false; continue;
                case SearchField.Unrated: if (x.Rating != 0) return false; continue;
                case SearchField.Untagged: if (x.Tags.Length != 0) return false; continue;
                case SearchField.MissingNote: if (!string.IsNullOrWhiteSpace(x.Note)) return false; continue;
            }
            if (field == SearchField.Any && x.Path.Contains(text, cmp)) continue;
            if (field == SearchField.File && Path.GetFileName(x.Path.AsSpan()).Contains(text, cmp)) continue;
            if (x.Tags.Length == 0 && x.Note == null) return false;
            if ((field is SearchField.Any or SearchField.Note) && x.Note?.Contains(text, cmp) == true) continue;
            if (field is SearchField.Any or SearchField.Tag)
            {
                bool found = false;
                foreach (var tag in x.Tags)
                    if (tag?.Contains(text, cmp) == true) { found = true; break; }
                if (found) continue;
            }
            return false;
        }
        return true;
    }
}
