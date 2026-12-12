using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// Stats › Import Listening History: one dialog that asks for the files of a data export (Spotify, Google Takeout), reads
/// them, shows what is in them, and only then counts them (<see cref="PlayImports"/>). iOS: HistoryImportSheet.
/// </summary>
public static class HistoryImport
{
    private static AppServices S => App.Services;

    /// <param name="files">Files to read at once (the self-test).</param>
    public static async Task ShowAsync(IReadOnlyList<string>? files = null)
    {
        ImportedHistory? ready = null;
        var fresh = 0;
        var cancel = new CancellationTokenSource();

        var choose = new Button { Content = T("Choose Files…") };
        AutomationProperties.SetAutomationId(choose, "HistoryImportChoose");
        var bar = new ProgressBar { Maximum = 1, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(bar, T("Reading the files…"));
        AutomationProperties.SetAutomationId(bar, "HistoryImportProgress");
        var problem = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = true, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(problem, "HistoryImportProblem");
        var found = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(found, "HistoryImportPreview");
        AutomationProperties.SetLiveSetting(found, AutomationLiveSetting.Polite);

        var start = new StackPanel { Spacing = 12 };
        start.Children.Add(PageParts.Secondary(T("The .zip as you got it, or the .json and .html files in it. They are read on this PC.")));
        start.Children.Add(HowTo(ProviderId.Spotify, T("On Spotify's privacy page, ask for your extended streaming history: every play since your first day, usually within a few weeks. The account data comes in a few days and holds the last year."),
            T("Open Spotify's Privacy Page"), "https://www.spotify.com/account/privacy/"));
        start.Children.Add(HowTo(ProviderId.YouTubeMusic, T("In Google Takeout, pick only YouTube and YouTube Music, in it only the history, and JSON as its format. Google doesn't say how long a song played: Songless counts up to 3 minutes, and leaves out what you skipped within 30 seconds."),
            T("Open Google Takeout"), "https://takeout.google.com/"));

        var body = new StackPanel { Spacing = 14, Width = 470, AllowDrop = true, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        body.Children.Add(choose);
        body.Children.Add(bar);
        body.Children.Add(problem);
        body.Children.Add(found);
        body.Children.Add(start);
        var dialog = new ContentDialog
        {
            Title = T("Import Listening History"),
            Content = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = T("Add to Stats"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        async Task Read(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0 || bar.Visibility == Visibility.Visible) return;
            ready = null;
            dialog.IsPrimaryButtonEnabled = choose.IsEnabled = false;
            problem.Visibility = found.Visibility = Visibility.Collapsed;
            bar.Value = 0;
            bar.Visibility = Visibility.Visible;
            var progress = new Progress<double>(value => bar.Value = value);
            try
            {
                (DateTimeOffset, DateTimeOffset)[] hidden = [.. S.Private.Windows];
                var (reading, history) = await Task.Run(() =>
                {
                    var read = ListeningFiles.Read(paths, progress, cancel.Token, hidden);
                    return (read, read.Import.History(read.Name));
                });
                if (history is null)
                {
                    problem.Message = reading.Import.Files > 0 ? T("There are no plays in it that Songless can count.")
                        : reading.Unread.Count > 0 ? F("Couldn't read {0}.", reading.Unread[0]) : T("That isn't a listening history from Spotify or YouTube Music.");
                    problem.Visibility = Visibility.Visible;
                    return;
                }
                fresh = await S.PlayImports.CountNewAsync(history);
                Show(found, history, reading, fresh);
                found.Visibility = Visibility.Visible;
                start.Visibility = Visibility.Collapsed;
                ready = history;
                dialog.PrimaryButtonText = fresh > 0 ? T("Add to Stats") : T("Nothing New to Add");
                dialog.IsPrimaryButtonEnabled = fresh > 0;
                Log.Info($"history import: {reading.Import.Files} files, {history.Plays.Count} plays, {fresh} new");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is OutOfMemoryException or IOException or InvalidDataException)
            {
                problem.Message = T("These files can't be read.");
                problem.Visibility = Visibility.Visible;
                Log.Info($"history import: {e.GetType().Name}");
            }
            finally
            {
                bar.Visibility = Visibility.Collapsed;
                choose.IsEnabled = true;
                // Being off for a moment sent the keyboard to Cancel.
                if (dialog.XamlRoot is not null) choose.Focus(FocusState.Programmatic);
            }
        }

        choose.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads };
            foreach (var type in (string[])[".zip", ".json", ".html"]) picker.FileTypeFilter.Add(type);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow?.Hwnd ?? 0);
            await Read([.. (await picker.PickMultipleFilesAsync()).Select(f => f.Path)]);
        };
        body.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
        };
        body.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            await Read([.. (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(f => f.Path).Where(p => p.Length > 0)]);
        };
        if (files is not null) dialog.Opened += (_, _) => _ = Read(files);
        var answer = await Dialogs.ShowAsync(dialog);
        cancel.Cancel();
        if (answer != ContentDialogResult.Primary || ready is null) return;
        await S.PlayImports.AddAsync(ready with { Added = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        ShellPage.Current.ShowNotice(F("{0} plays added to Stats", fresh.ToString("N0", CultureInfo.CurrentCulture)), InfoBarSeverity.Success);
    }

    /// <summary>"Mar 4, 2015 – Dec 1, 2025"</summary>
    internal static string Span(ImportedHistory history)
    {
        if (history.First is not { } first || history.Last is not { } last) return "";
        string a = first.ToLocalTime().ToString("d", CultureInfo.CurrentCulture), b = last.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
        return a == b ? a : $"{a} – {b}";
    }

    internal static string Services(ImportedHistory history) => string.Join(", ", history.Services.Select(s => s.DisplayName()));

    private static StackPanel HowTo(ProviderId service, string text, string link, string address)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = service.DisplayName(), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(PageParts.Secondary(text));
        panel.Children.Add(new HyperlinkButton { Content = link, NavigateUri = new Uri(address), Padding = new Thickness(0, 4, 0, 4) });
        return panel;
    }

    /// <summary>The numbers of what was read.</summary>
    private static void Show(StackPanel panel, ImportedHistory history, ListeningFiles.Reading reading, int fresh)
    {
        panel.Children.Clear();
        panel.Children.Add(new TextBlock { Text = Services(history), Style = PageParts.Style("SubtitleTextBlockStyle") });
        panel.Children.Add(PageParts.Secondary(Span(history)));
        Row(panel, T("Plays"), history.Plays.Count);
        Row(panel, T("Songs"), history.Songs.Count);
        Row(panel, T("Artists"), history.Artists);
        Row(panel, T("Hours"), history.Minutes / 60);
        Line(panel);
        Row(panel, T("New in Your Stats"), fresh, strong: true);
        if (fresh < history.Plays.Count) Row(panel, T("Counted Already"), history.Plays.Count - fresh);
        panel.Children.Add(PageParts.Secondary(T("A play Songless counted itself, or one from another import, counts once.")));
        var import = reading.Import;
        (string, int)[] left = [(T("Under 30 Seconds"), reading.Short), (T("Podcasts and Videos"), import.NotSongs), (T("From Private Sessions"), import.Hidden), (T("Not Readable"), import.Unreadable)];
        if (left.Any(l => l.Item2 > 0))
        {
            Line(panel);
            panel.Children.Add(new TextBlock { Text = T("Left Out"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var (name, count) in left.Where(l => l.Item2 > 0)) Row(panel, name, count);
        }
        Names(panel, T("Not Readable"), reading.Unread);
        Names(panel, T("Files without a Listening History"), reading.Failed);
    }

    private static void Names(StackPanel panel, string title, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        Line(panel);
        panel.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var name in names.Take(20)) panel.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
    }

    private static void Line(StackPanel panel) => panel.Children.Add(new Border
    {
        Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
    });

    private static void Row(StackPanel panel, string name, long value, bool strong = false)
    {
        var weight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = name, FontWeight = weight });
        var number = new TextBlock { Text = value.ToString("N0", CultureInfo.CurrentCulture), FontWeight = weight };
        Grid.SetColumn(number, 1);
        row.Children.Add(number);
        panel.Children.Add(row);
    }
}
