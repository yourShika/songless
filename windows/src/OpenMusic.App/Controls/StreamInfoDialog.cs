using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>Stream Info: how the playing song plays (Ctrl+I, the playing song's menu). It follows the song while it's
/// open.</summary>
internal static class StreamInfoDialog
{
    public static async Task ShowAsync()
    {
        var player = App.Services.Player;
        if (StreamInfo.Elsewhere is { } device)
        {
            ShellPage.Current.ShowNotice(Strings.F("This song is on {0}. Stream Info is for songs on this PC.", device), InfoBarSeverity.Informational);
            return;
        }
        if (player.Current is null)
        {
            ShellPage.Current.ShowNotice(Strings.T("Nothing is playing"), InfoBarSeverity.Informational);
            return;
        }
        // Asking Windows for the devices takes a moment; the dialog doesn't wait for it.
        var output = "…";
        var title = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        var artist = new TextBlock { Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.Wrap };
        var art = new ArtworkView { Width = 56, Height = 56, CornerRadius = new CornerRadius(6) };
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, artist } };
        Grid.SetColumn(names, 1);
        var head = new Grid
        {
            ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 12),
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }, Children = { art, names },
        };
        var rows = new StackPanel();
        // In a narrow window the dialog is narrower than its usual width.
        var wide = ShellPage.Current.ActualWidth >= 600;
        var body = new StackPanel { MinWidth = wide ? 420 : 0, Children = { head, rows } };
        AutomationProperties.SetAutomationId(body, "StreamInfo");
        IReadOnlyList<StreamInfo.Line> lines = [];
        Track? shown = null;

        void Draw()
        {
            if (player.Current is not { } track) return;
            var now = StreamInfo.Lines(track, output);
            if (ReferenceEquals(shown, track) && now.SequenceEqual(lines)) return;
            (shown, lines) = (track, now);
            title.Text = track.DisplayTitle;
            artist.Text = track.ArtistLine;
            art.Source = track.Artwork?.Url(120);
            rows.Children.Clear();
            foreach (var line in now) rows.Children.Add(Row(line, wide));
        }

        // The codec and the measured silence arrive a moment after the song starts.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Draw();
        var dialog = new ContentDialog
        {
            Title = Strings.T("Stream Info"),
            Content = new ScrollViewer { Content = body, MaxHeight = 520, Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = Strings.T("Copy"),
            CloseButtonText = Strings.T("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "StreamInfoDialog");
        dialog.PrimaryButtonClick += (_, e) =>
        {
            e.Cancel = true; // copied, and still open
            if (shown is null) return;
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(StreamInfo.AsText(shown, lines));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            dialog.PrimaryButtonText = Strings.T("Copied");
        };
        Draw();
        timer.Start();
        _ = AskOutputAsync();
        try { await Dialogs.ShowAsync(dialog); }
        finally { timer.Stop(); }

        async Task AskOutputAsync()
        {
            try { output = await StreamInfo.OutputAsync(); }
            catch (Exception e)
            {
                Log.Info($"stream info: no output device ({e.Message})");
                output = "";
            }
            Draw();
        }
    }

    private static Grid Row(StreamInfo.Line line, bool wide)
    {
        var row = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = wide ? new GridLength(180) : new GridLength(2, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = line.Title, Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.Wrap });
        var value = new TextBlock { Text = line.Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetName(value, $"{line.Title}: {line.Value}");
        AutomationProperties.SetAutomationId(value, "StreamInfo-" + line.Id);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        return row;
    }
}
