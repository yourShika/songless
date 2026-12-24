using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Playback: where songs come from, and what happens when one can't play, service by service. The one
/// place for both, as on the phones.</summary>
public sealed partial class SettingsPage
{
    /// <summary>What follows the page's name to open Playback at When a Song Can't Play.</summary>
    private const string CantPlaySection = "playback#cant-play";

    /// <summary>What the search finds there, in English; the last ones are what these were called before.</summary>
    private static readonly string[] CantPlayParts =
    [
        "When a Song Can't Play", "Spotify Songs", "SoundCloud Songs", "YouTube Music Songs", "Keep Played Songs",
        "Spotify, Then YouTube Music", "Spotify Only", "Always YouTube Music", "SoundCloud, Then YouTube Music", "SoundCloud Only", "YouTube Music, Then SoundCloud", "YouTube Music Only",
        "Spotify Connect, Then YouTube Music", "Spotify Connect Only", "SoundCloud Previews", "Play from SoundCloud Instead", "Always Play from YouTube Music", "SoundCloud: Always Play from YouTube Music",
    ];

    private void BuildSources()
    {
        var values = S.Settings.Values;
        Body.Children.Add(Header(T("Where Songs Come From")));
        var only = Note("OnlyMainServiceNote");
        void Describe()
        {
            var from = MainService.Valid(values.MainService);
            only.Visibility = values.OnlyMainService && (from == ProviderId.YouTubeMusic.RawValue() || from == ProviderId.SoundCloud.RawValue()) ? Visibility.Visible : Visibility.Collapsed;
            if (only.Visibility == Visibility.Visible)
                only.Text = F("“Only This Service” is on: songs play from {0} first.", S.Providers.FirstOrDefault(p => p.Id.RawValue() == from)?.Id.DisplayName() ?? from);
        }
        foreach (var card in MainServiceCards(Describe)) Body.Children.Add(card);

        var header = Header(T("When a Song Can't Play"));
        AutomationProperties.SetAutomationId(header, "CantPlayHeader");
        Body.Children.Add(header);
        Body.Children.Add(only);
        Describe();
        Body.Children.Add(Card(BrandMarks.For(ProviderId.Spotify, 20), T("Spotify Songs"), T("Playing from Spotify needs Premium and the open Spotify app."), Combo(
            [("fallback", T("Spotify, Then YouTube Music")), ("connect", T("Spotify Only")), ("youtube", T("Always YouTube Music"))],
            values.SpotifyPlayback == "youtube" ? "youtube" : values.SpotifyFallback ? "fallback" : "connect",
            tag => Change(() =>
            {
                // SoundCloud followed this switch until it was chosen by itself: it stays as it is now.
                values.SoundCloudPreviewFallback ??= values.SpotifyFallback;
                values.SpotifyPlayback = tag == "youtube" ? "youtube" : "connect";
                if (tag != "youtube") values.SpotifyFallback = tag == "fallback";
            }), "SpotifyPlaybackRoute")));
        Body.Children.Add(Card(BrandMarks.For(ProviderId.SoundCloud, 20), T("SoundCloud Songs"),
            T("SoundCloud has only a preview of some songs, and some are protected or blocked there."), Combo(
            [("fallback", T("SoundCloud, Then YouTube Music")), ("only", T("SoundCloud Only")), ("youtube", T("Always YouTube Music"))],
            values.SoundCloudAlwaysYouTube ? "youtube" : values.SoundCloudPreviewFallback ?? values.SpotifyFallback ? "fallback" : "only",
            tag => Change(() =>
            {
                values.SoundCloudAlwaysYouTube = tag == "youtube";
                if (tag != "youtube") values.SoundCloudPreviewFallback = tag == "fallback";
            }), "SoundCloudPlaybackRoute")));
        Body.Children.Add(Card(BrandMarks.For(ProviderId.YouTubeMusic, 20), T("YouTube Music Songs"), T("Some songs are age-restricted, blocked or removed on YouTube."), Combo(
            [("fallback", T("YouTube Music, Then SoundCloud")), ("only", T("YouTube Music Only"))],
            values.SoundCloudStandIn ? "fallback" : "only",
            tag => Change(() => values.SoundCloudStandIn = tag == "fallback"), "YouTubePlaybackRoute")));
        Body.Children.Add(PlayedSongsCard());
        var last = Note("CantPlayNote");
        last.Text = T("Songless only takes the same version, never a remix or an 8D edit in its place. If there is none, the song is skipped and stays in the queue.");
        Body.Children.Add(last);
        if (_section == "cant-play") header.Loaded += (_, _) => header.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }

    /// <summary>What waits in the queue is looked for again at once: also a song that was going to be skipped.</summary>
    private static void Change(Action set)
    {
        set();
        S.Settings.Save();
        S.Player.SourcesChanged();
    }

    private static TextBlock Note(string id)
    {
        var note = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        AutomationProperties.SetAutomationId(note, id);
        return note;
    }

    /// <summary>On a service's own page: the way to these choices.</summary>
    private static Button CantPlayRow(ProviderId service)
    {
        var row = NavCard("\uE768", T("When a Song Can't Play"), T("Playback"), () => ShellPage.Current.Navigate("settings", CantPlaySection));
        AutomationProperties.SetAutomationId(row, "CantPlay-" + service.RawValue());
        return row;
    }
}
