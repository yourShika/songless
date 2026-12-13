using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// A playlist from text somebody wrote or copied, or from pictures of one (screenshots from a phone, the clipboard,
/// dropped files): <see cref="SongListText"/> makes songs of it, the listener corrects the lines, and Convert Playlist's
/// session looks them up and shows every match first. iOS: PlaylistImportSheet.
/// </summary>
public static class SongListImport
{
    private static AppServices S => App.Services;
    private static ShellPage Shell => ShellPage.Current;
    private static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".heic"];

    /// <param name="pictures">Pictures to read at once (the self-test).</param>
    public static async Task ShowAsync(IReadOnlyList<string>? pictures = null)
    {
        var searchable = S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();
        if (searchable.Count == 0) return;
        var found = new SongListText.Found(null, []);

        var text = new TextBox
        {
            Header = T("Songs, one per line"), PlaceholderText = T("One song per line, such as Artist - Title"),
            AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 190, IsSpellCheckEnabled = false,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(text, "SongListText");
        var choose = new Button { Content = T("Choose Pictures…") };
        AutomationProperties.SetAutomationId(choose, "SongListPictures");
        var paste = new Button { Content = T("Paste Picture") };
        AutomationProperties.SetAutomationId(paste, "SongListPaste");
        var busy = new ProgressRing { Width = 20, Height = 20, IsActive = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(choose);
        buttons.Children.Add(paste);
        buttons.Children.Add(busy);
        var titleFirst = new CheckBox { Content = T("The title comes first") };
        AutomationProperties.SetAutomationId(titleFirst, "SongListTitleFirst");

        var name = new TextBox { Header = T("Playlist Name"), PlaceholderText = T("New Playlist") };
        AutomationProperties.SetAutomationId(name, "SongListName");
        var service = new ComboBox { Header = T("Find Songs On"), MinWidth = 180 };
        foreach (var p in searchable) service.Items.Add(new ComboBoxItem { Content = p.Id.DisplayName(), Tag = p });
        service.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(service, "SongListService");
        var options = new Grid { ColumnSpacing = 12 };
        options.ColumnDefinitions.Add(new ColumnDefinition());
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        options.Children.Add(name);
        Grid.SetColumn(service, 1);
        options.Children.Add(service);

        var status = PageParts.Secondary("");
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "SongListStatus");
        var songs = new StackPanel { Spacing = 4 };
        var list = new ScrollViewer { Content = songs, MaxHeight = 130, Padding = new Thickness(0, 0, 16, 0), IsTabStop = true, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(list, T("Songs"));

        var body = new StackPanel { Spacing = 12, Width = 490, AllowDrop = true, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        body.Children.Add(PageParts.Secondary(T("Lists from messages and notes, and screenshots of playlists in Spotify, YouTube Music or Apple Music. Pictures are read on this PC.")));
        body.Children.Add(text);
        body.Children.Add(buttons);
        body.Children.Add(titleFirst);
        body.Children.Add(status);
        body.Children.Add(list);
        body.Children.Add(options);
        var dialog = new ContentDialog
        {
            Title = T("Playlist from Text or Picture"),
            Content = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = T("Find Songs"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        void Read()
        {
            found = SongListText.Parse(text.Text, titleFirst.IsChecked == true);
            name.PlaceholderText = found.Name ?? T("New Playlist");
            dialog.IsPrimaryButtonEnabled = found.Songs.Count > 0 && !busy.IsActive;
            status.Text = text.Text.Trim().Length == 0 ? "" : found.Songs.Count switch { 0 => T("No songs found."), 1 => T("1 song"), var n => F("{0} songs", n) };
            status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            songs.Children.Clear();
            const int shown = 100;
            foreach (var song in found.Songs.Take(shown))
                songs.Children.Add(new TextBlock
                {
                    Text = song.Title.Length == 0 ? song.Link : song.Artist.Length == 0 ? song.Title : $"{song.Title} – {song.Artist}",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            if (found.Songs.Count > shown) songs.Children.Add(PageParts.Secondary(F("and {0} more", found.Songs.Count - shown)));
            list.Visibility = found.Songs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task Pictures(int count, Func<int, Task<IRandomAccessStream?>> picture)
        {
            if (busy.IsActive || count == 0) return;
            busy.IsActive = true;
            choose.IsEnabled = paste.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            IReadOnlyList<PlaylistFileEntry> read = [];
            string? title = null;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    using var stream = await picture(i);
                    if (stream is null) continue;
                    var seen = SongListText.Parse(await LinesAsync(stream));
                    read = SongListText.Joined(read, seen.Songs);
                    title ??= seen.Name;
                }
                catch (Exception e)
                {
                    Log.Info($"song list: a picture can't be read ({e.GetType().Name})");
                }
            }
            Log.Info($"song list: {count} pictures read, {read.Count} songs");
            busy.IsActive = false;
            choose.IsEnabled = paste.IsEnabled = true;
            if (read.Count > 0)
            {
                var first = titleFirst.IsChecked == true;
                var before = text.Text.Trim();
                var known = before.Length == 0 ? [] : SongListText.Parse(before, first).Songs;
                var added = SongListText.TextOf(SongListText.Joined(known, read).Skip(known.Count), first);
                if (name.Text.Length == 0 && title is not null) name.Text = title;
                text.Text = (before.Length == 0 ? added : before + "\n" + added).Replace("\r\n", "\n").Replace('\n', '\r');
            }
            Read();
            if (read.Count > 0) return;
            status.Text = T("No songs found in the picture. A screenshot of the list with titles and artists works best.");
            status.Visibility = Visibility.Visible;
        }

        Task PictureFiles(IReadOnlyList<StorageFile> files) => Pictures(files.Count, async i => await files[i].OpenReadAsync());

        async Task PastePicture()
        {
            var clip = Clipboard.GetContent();
            if (clip.Contains(StandardDataFormats.Bitmap))
            {
                var bitmap = await clip.GetBitmapAsync();
                await Pictures(1, async _ => await bitmap.OpenReadAsync());
            }
            else if (clip.Contains(StandardDataFormats.StorageItems)) await PictureFiles(PicturesOf(await clip.GetStorageItemsAsync()));
            else
            {
                status.Text = T("There is no picture in the clipboard.");
                status.Visibility = Visibility.Visible;
            }
        }

        text.TextChanged += (_, _) => Read();
        titleFirst.Click += (_, _) => Read();
        // Ctrl+V in the text field takes a picture too.
        text.Paste += (_, e) =>
        {
            var clip = Clipboard.GetContent();
            if (clip.Contains(StandardDataFormats.Text) || !clip.Contains(StandardDataFormats.Bitmap) && !clip.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            _ = PastePicture();
        };
        paste.Click += (_, _) => _ = PastePicture();
        choose.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary };
            foreach (var type in PictureTypes) picker.FileTypeFilter.Add(type);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow?.Hwnd ?? 0);
            await PictureFiles(await picker.PickMultipleFilesAsync());
        };
        body.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
        };
        body.Drop += async (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems)) await PictureFiles(PicturesOf(await e.DataView.GetStorageItemsAsync()));
        };
        Read();
        if (pictures is not null)
        {
            var files = new List<StorageFile>();
            foreach (var path in pictures) files.Add(await StorageFile.GetFileFromPathAsync(path));
            _ = PictureFiles(files);
        }

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary || found.Songs.Count == 0) return;
        if ((service.SelectedItem as ComboBoxItem)?.Tag is not IMusicProvider target) return;
        var called = name.Text.Trim() is { Length: > 0 } typed ? typed : found.Name ?? T("New Playlist");
        await PlaylistTransfer.ReviewListAsync(called, found.Songs, target, searchable);
    }

    private static List<StorageFile> PicturesOf(IReadOnlyList<IStorageItem> items) =>
        [.. items.OfType<StorageFile>().Where(f => PictureTypes.Contains(f.FileType.ToLowerInvariant()))];

    // MARK: Reading a picture

    /// <summary>The lines of text in a picture with their places, read by Windows itself (nothing is sent anywhere).</summary>
    internal static async Task<List<SeenLine>> LinesAsync(IRandomAccessStream stream)
    {
        // Every installed language reads it, the listener's own first: names with their letters come out right in one of them.
        var engines = OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).OfType<OcrEngine>().ToList();
        if (OcrEngine.TryCreateFromUserProfileLanguages() is { } own) engines.Insert(0, own);
        if (engines.Count == 0) return [];
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double width = decoder.PixelWidth, height = decoder.PixelHeight;
        // Small pictures (sent through a messenger) are read better enlarged.
        var scale = Math.Min(Math.Min(width < 1100 ? 2 : 1, OcrEngine.MaxImageDimension / Math.Max(width, height)), 1 + 1100 / width);
        var transform = new BitmapTransform { ScaledWidth = (uint)(width * scale), ScaledHeight = (uint)(height * scale), InterpolationMode = BitmapInterpolationMode.Cubic };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        List<SeenLine> best = [];
        var most = -1;
        foreach (var engine in engines.DistinctBy(e => e.RecognizerLanguage.LanguageTag))
        {
            var lines = Lines(await engine.RecognizeAsync(bitmap), bitmap.PixelWidth, bitmap.PixelHeight);
            var letters = lines.Sum(l => l.Text.Count(char.IsLetter));
            if (letters > most) (best, most) = (lines, letters);
        }
        return best;
    }

    /// <summary>Windows puts everything at one height into one line, also the columns of a table: words far apart are lines
    /// of their own.</summary>
    private static List<SeenLine> Lines(OcrResult result, double width, double height)
    {
        var lines = new List<SeenLine>();
        foreach (var line in result.Lines)
        {
            var run = new List<OcrWord>();
            void Add()
            {
                if (run.Count == 0) return;
                var (left, top) = (run.Min(w => w.BoundingRect.Left), run.Min(w => w.BoundingRect.Top));
                var (right, bottom) = (run.Max(w => w.BoundingRect.Right), run.Max(w => w.BoundingRect.Bottom));
                lines.Add(new SeenLine(string.Join(' ', run.Select(w => w.Text)), left / width, top / height, (right - left) / width, (bottom - top) / height));
                run.Clear();
            }
            foreach (var word in line.Words.OrderBy(w => w.BoundingRect.Left))
            {
                if (run.Count > 0 && word.BoundingRect.Left - run[^1].BoundingRect.Right > 1.8 * Math.Max(word.BoundingRect.Height, run[^1].BoundingRect.Height)) Add();
                run.Add(word);
            }
            Add();
        }
        return lines;
    }
}
