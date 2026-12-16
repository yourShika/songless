using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Translated lyrics, and the lyrics kept on this PC (iOS LyricsSettingsSections).</summary>
public sealed partial class SettingsPage
{
    private static Grid SoundPictureCard() => Card("\uE790", T("Sound Picture"), T("Songs without a Canvas get a moving picture of their own, in the cover's colors. It follows the beat once Flow has measured the song, otherwise the colors just wander."),
        Toggle(S.Settings.Values.SoundPicture, on =>
        {
            S.Settings.Values.SoundPicture = on;
            S.Settings.Save();
        }, "SoundPictureSwitch"));

    private static void AddLyricsCards(StackPanel body)
    {
        var values = S.Settings.Values;
        body.Children.Add(Card("\uE8D6", T("Lyrics in Media Controls"), T("The line being sung shows where the artist does: in Windows' media controls and in the mini player."),
            Toggle(S.LiveLyrics.IsOn, on => S.LiveLyrics.SetOn(on), "LiveLyricsSwitch")));
        List<(string, string)> languages = [("", T("App Language")), .. LyricsService.Languages];
        var box = Combo(languages, values.LyricsTranslateTo, code => S.Lyrics.SetTarget(code), "LyricsLanguageBox");
        AutomationProperties.SetName(box, T("Translate into"));
        box.IsEnabled = values.LyricsTranslate;
        body.Children.Add(Card("", T("Translate Lyrics"), T("A translation shows below each line when the lyrics bring one, or when your iPhone made one: it reaches this PC through Songless Hub. Windows can't translate lyrics by itself, and Songless doesn't send them to a translation service."),
            Toggle(values.LyricsTranslate, on =>
            {
                box.IsEnabled = on;
                S.Lyrics.SetTranslates(on);
            }, "LyricsTranslateSwitch")));
        body.Children.Add(Card("", T("Translate into"), T("The language below the lines"), box));

        var delete = new Button { Content = T("Delete"), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(delete, T("Delete Kept Lyrics"));
        AutomationProperties.SetAutomationId(delete, "DeleteKeptLyrics");
        var keep = Toggle(values.LyricsKeep, on =>
        {
            values.LyricsKeep = on;
            S.Settings.Save();
        }, "LyricsKeepSwitch");
        var side = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { delete, keep } };
        body.Children.Add(Card("", T("Keep Lyrics on This PC"), T("The lyrics of the last 1000 songs you listened to stay here, so Search finds a song by a line and they show without internet."), side));
        async Task ShowSize()
        {
            var (songs, bytes) = await S.Lyrics.Library.SizeAsync();
            delete.Visibility = songs > 0 ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(delete, $"{PageParts.Songs(songs)}, {DownloadCenter.FormatBytes(bytes)}");
        }
        delete.Click += async (_, _) =>
        {
            var ask = new ContentDialog
            {
                XamlRoot = delete.XamlRoot, Title = T("Delete the lyrics kept on this PC?"), PrimaryButtonText = T("Delete"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(ask) != ContentDialogResult.Primary) return;
            await S.Lyrics.Library.ClearAsync();
            await ShowSize();
        };
        _ = ShowSize();
    }
}
