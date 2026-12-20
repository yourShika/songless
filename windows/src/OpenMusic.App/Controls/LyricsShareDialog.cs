using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// Share Lyrics (iOS <c>LyricsCardSheet</c>, LyricsShareCard.swift): pick up to six lines, see them on a card in the
/// song's colors (dark or light), then copy the card as a picture, save it as a PNG, or hand it to Windows' Share.
/// </summary>
internal static class LyricsShareDialog
{
    public const int MaxLines = 6;

    public static async Task ShowAsync(XamlRoot root, Track track, Lyrics lyrics, int currentLine)
    {
        var accent = App.Services.PlayerViewModel.Palette.Accent;
        var dark = true;
        var lines = lyrics.Lines.Select((l, i) => (Index: i, l.Text)).Where(l => l.Text.Trim().Length > 0).ToList();
        var cardHost = new Border { Width = 360, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAutomationId(cardHost, "ShareCard");
        var cover = track.Artwork?.Url(300);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 360, MinWidth = 300, Margin = new Thickness(-4, 0, 0, 0) };
        AutomationProperties.SetAutomationId(list, "ShareLines");
        AutomationProperties.SetName(list, T("Share Lyrics"));
        foreach (var line in lines) list.Items.Add(new ListViewItem { Content = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap }, Tag = line.Index });
        var picked = new List<int>();

        void Draw()
        {
            var text = picked.Order().Select(i => lyrics.Lines[i].Text).ToList();
            cardHost.Child = Card(track, text.Count == 0 ? [T("Pick the lines for your card.")] : text, cover, accent, dark);
        }

        list.SelectionChanged += (_, e) =>
        {
            foreach (var item in e.AddedItems.OfType<ListViewItem>())
            {
                if (picked.Count >= MaxLines)
                {
                    list.SelectedItems.Remove(item);
                    continue;
                }
                if (item.Tag is int i && !picked.Contains(i)) picked.Add(i);
            }
            foreach (var item in e.RemovedItems.OfType<ListViewItem>())
                if (item.Tag is int i) picked.Remove(i);
            Draw();
        };
        if (currentLine >= 0 && list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is int index && index == currentLine) is { } start)
        {
            list.SelectedItems.Add(start);
            list.Loaded += (_, _) => list.ScrollIntoView(start, ScrollIntoViewAlignment.Leading);
        }

        // Dark or light background.
        var darkButton = new RadioButton { Content = T("Dark"), IsChecked = true, GroupName = "ShareBackground", MinWidth = 0 };
        var lightButton = new RadioButton { Content = T("Light"), GroupName = "ShareBackground", MinWidth = 0 };
        AutomationProperties.SetAutomationId(darkButton, "ShareDark");
        AutomationProperties.SetAutomationId(lightButton, "ShareLight");
        darkButton.Checked += (_, _) => { dark = true; Draw(); };
        lightButton.Checked += (_, _) => { dark = false; Draw(); };
        var background = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        background.Children.Add(new TextBlock { Text = T("Background"), VerticalAlignment = VerticalAlignment.Center });
        background.Children.Add(darkButton);
        background.Children.Add(lightButton);

        var status = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var actions = Actions(() => PngAsync(cardHost, picked), status, "Share", track.DisplayTitle, $"{track.DisplayTitle} – {T("Lyrics")}", "Lyrics.png");

        var side = new StackPanel { Spacing = 10 };
        side.Children.Add(background);
        side.Children.Add(list);
        side.Children.Add(new TextBlock { Text = F("Up to {0} lines.", MaxLines), Style = Ui.Style("OpenMusicSecondaryCaptionStyle") });
        var left = new StackPanel { Spacing = 12 };
        left.Children.Add(cardHost);
        left.Children.Add(actions);
        left.Children.Add(status);
        var layout = new Grid { ColumnSpacing = 24 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(side, 1);
        layout.Children.Add(left);
        layout.Children.Add(side);
        Draw();

        var dialog = new ContentDialog
        {
            Title = T("Share Lyrics"),
            Content = layout,
            CloseButtonText = T("Done"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        AutomationProperties.SetAutomationId(dialog, "ShareLyricsDialog");
        await Dialogs.ShowAsync(dialog);
    }

    /// <summary>Copy, Save… and Share… for a card (also Share as Picture). <paramref name="png"/> draws it; nothing happens
    /// while it gives nothing.</summary>
    internal static StackPanel Actions(Func<Task<byte[]?>> png, TextBlock status, string id, string title, string suggestedName, string sharedName)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Action("\uE8C8", T("Copy"), id + "Copy", async () =>
        {
            if (await png() is not { } picture) return;
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(picture.AsBuffer());
            stream.Seek(0);
            var data = new DataPackage();
            data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(data);
            status.Text = T("Picture copied");
        }));
        actions.Children.Add(Action("\uE74E", T("Save…"), id + "Save", async () =>
        {
            if (await png() is not { } picture) return;
            var picker = new Windows.Storage.Pickers.FileSavePicker 
            {
                // "AC/DC" can't be part of a file's name.
                SuggestedFileName = string.Join(" ", suggestedName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)),
            };
            picker.FileTypeChoices.Add("PNG", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow!.Hwnd);
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await Windows.Storage.FileIO.WriteBytesAsync(file, picture);
            status.Text = F("Saved {0}", file.Name);
        }));
        actions.Children.Add(Action("\uE72D", T("Share…"), id + "Share", async () =>
        {
            if (await png() is not { } picture) return;
            var folder = Path.Combine(Path.GetTempPath(), "Songless");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, sharedName);
            await File.WriteAllBytesAsync(path, picture);
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            ShareSheet.Show(App.MainWindow!.Hwnd, title, file);
        }));
        return actions;
    }

    private static Button Action(string glyph, string label, string id, Func<Task> run)
    {
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = label } } },
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        button.Click += async (_, _) =>
        {
            try
            {
                await run();
            }
            catch (Exception e)
            {
                Log.Error("share a picture", e);
            }
        };
        return button;
    }

    /// <summary>The card: the lines large, the song above them, the song's color behind (iOS <c>LyricsShareCard</c>).</summary>
    public static FrameworkElement Card(Track track, IReadOnlyList<string> lines, Uri? cover, Color accent, bool dark)
    {
        var ink = new SolidColorBrush(dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black);
        var root = new Grid { CornerRadius = new CornerRadius(24), Background = new SolidColorBrush(dark ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White) };
        var tint = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        tint.GradientStops.Add(new GradientStop { Color = ArtworkPalette.WithAlpha(accent, dark ? 0.85 : 0.45), Offset = 0 });
        tint.GradientStops.Add(new GradientStop { Color = ArtworkPalette.WithAlpha(accent, dark ? 0.35 : 0.15), Offset = 1 });
        root.Children.Add(new Border { Background = tint });
        var content = new StackPanel { Spacing = 18, Padding = new Thickness(24) };
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new Grid { Width = 48, Height = 48, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x1A, ink.Color.R, ink.Color.G, ink.Color.B)) };
        art.Children.Add(new FontIcon { Glyph = "", FontSize = 20, Foreground = ink, Opacity = 0.6 });
        if (cover is not null) art.Children.Add(new ArtworkView { Source = cover, Pixels = 144 });
        header.Children.Add(art);
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = track.DisplayTitle, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        titles.Children.Add(new TextBlock { Text = track.ArtistLine, FontSize = 14, Foreground = ink, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        content.Children.Add(header);
        var text = new StackPanel { Spacing = 6 };
        foreach (var line in lines)
            text.Children.Add(new TextBlock { Text = line, FontSize = 24, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI Variable Display"), Foreground = ink, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(text);
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Opacity = 0.6 };
        brand.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = ink, FontWeight = FontWeights.Bold });
        brand.Children.Add(new TextBlock { Text = "Songless", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = ink });
        content.Children.Add(brand);
        root.Children.Add(content);
        return root;
    }

    /// <summary>The card as a PNG at three times its size (nothing while no line is picked).</summary>
    private static async Task<byte[]?> PngAsync(Border host, List<int> picked)
    {
        if (picked.Count == 0 || host.Child is not FrameworkElement card || card.ActualWidth <= 0) return null;
        var scale = host.XamlRoot?.RasterizationScale ?? 1;
        var bytes = await PngAsync(card, (int)(card.ActualWidth * 3 * scale), exact: false);
        Log.Info($"share lyrics: {picked.Count} lines");
        return bytes;
    }

    /// <summary>Any card as a PNG, <paramref name="width"/> pixels wide; <paramref name="exact"/>: also when Windows draws it
    /// at another size (its display scale).</summary>
    internal static async Task<byte[]?> PngAsync(FrameworkElement card, int width, bool exact = true)
    {
        if (card.ActualWidth <= 0) return null;
        var bitmap = new RenderTargetBitmap();
        var height = (int)Math.Round(width * card.ActualHeight / card.ActualWidth);
        await bitmap.RenderAsync(card, width, height);
        var pixels = await bitmap.GetPixelsAsync();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        if (exact && bitmap.PixelWidth != width)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)width;
            encoder.BitmapTransform.ScaledHeight = (uint)height;
            encoder.BitmapTransform.InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
        Log.Info($"share: card {bitmap.PixelWidth}×{bitmap.PixelHeight}, asked for {width}×{height}");
        return bytes;
    }
}

/// <summary>Windows' Share for a desktop window (IDataTransferManagerInterop).</summary>
internal static class ShareSheet
{
    private static Windows.Storage.StorageFile? _file;
    private static string _title = "";
    private static readonly HashSet<IntPtr> Hooked = [];

    public static void Show(IntPtr hwnd, string title, Windows.Storage.StorageFile file)
    {
        _file = file;
        _title = title;
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        if (Hooked.Add(hwnd)) manager.DataRequested += OnDataRequested;
        DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
    }

    private static void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (_file is null) return;
        var data = args.Request.Data;
        data.Properties.Title = _title;
        data.SetStorageItems([_file]);
        data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(_file));
    }
}
