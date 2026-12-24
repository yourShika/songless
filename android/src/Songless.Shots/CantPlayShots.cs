using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using OpenMusic.Providers.SoundCloud;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

/// <summary>Pictures (<c>cantplay-*</c>): When a Song Can't Play in the settings, the queue with a song that will be skipped, and
/// the notes.</summary>
internal static class CantPlayShots
{
    public static void Run(Action<string, double, Action> take, Action<double> pump, AppModel model, Shell shell, IReadOnlySet<string> only)
    {
        if (only.Count > 0 && !only.Any(n => n.StartsWith("cantplay"))) return;
        var (s, player) = (model.Settings, model.Player);
        void Close() { shell.CloseOverlays(); pump(0.5); }

        s.SpotifyPlayback = "connect";
        var sheet = new SettingsSheet();
        take("cantplay-settings", 1.2, () => model.ShowSheet(sheet = new SettingsSheet().ToCantPlay()));
        take("cantplay-settings-end", 0.6, () => Scroll(sheet, 560));
        take("cantplay-settings-choices", 0.8, () => { Scroll(sheet, -5000); Scroll(sheet, 700); pump(0.2); Tap(sheet, L.T("SoundCloud Songs")); });
        Close(); Close();
        take("cantplay-settings-top", 1.2, () => model.ShowSheet(new SettingsSheet().ToPlayback()));
        Close();
        (s.MainService, s.OnlyMainService) = (ProviderId.YouTubeMusic.RawValue(), true);
        take("cantplay-settings-only", 1.2, () => model.ShowSheet(new SettingsSheet().ToCantPlay()));
        Close();
        (s.MainService, s.OnlyMainService) = ("", false);
        take("cantplay-soundcloud-page", 1.2, () => model.ShowSheet(new SettingsSheet().To(ProviderId.SoundCloud)));
        Close();
        take("cantplay-spotify-page", 1.2, () => model.ShowSheet(new SettingsSheet().To(ProviderId.Spotify)));
        Close();
        s.SpotifyPlayback = "youtube";

        var songs = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(6).ToList();
        var gone = songs[1] with { Provider = ProviderId.SoundCloud, ProviderID = "shot-gone", Title = "Nowhere Else", Artists = [new ArtistRef(null, "Sample Artist")] };
        var copied = songs[1] with { Provider = ProviderId.SoundCloud, ProviderID = "shot-copy" };
        var aged = songs[1] with { ProviderID = "shot-aged", Title = "Nowhere Else", Artists = [new ArtistRef(null, "Sample Artist")] };
        ReportingEngine.Broken[gone.Id] = ReportingEngine.Broken[copied.Id] = new SoundCloudUnavailable(SoundCloudUnavailableReason.Missing);
        ReportingEngine.Broken[aged.Id] = ProviderException.Unplayable("Sign in to confirm your age");
        shell.NowPlaying.Show(false);
        player.Play([songs[0], aged, songs[2]]);
        take("cantplay-note-youtube", 0.9, () => { });
        pump(3);
        player.Play([songs[0], copied, songs[2]]);
        pump(0.6);
        take("cantplay-note-copy", 0.7, player.Next);
        pump(3);
        player.Play([songs[0], gone, .. songs.Skip(2)]);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Queue);
        take("cantplay-note-skipped", 0.9, () => { });
        pump(6);
        FlowMarker.Mark = new FlowMark { TrackId = songs[0].Id, NextId = songs[2].Id, Start = 150, End = 161, NextStart = 1, NextEnd = 12, Length = 11, Blend = FlowBlend.Harmonic };
        take("cantplay-queue", 1.2, () => { });
        take("cantplay-queue-menu", 1, () =>
        {
            var row = shell.NowPlaying.GetVisualDescendants().OfType<Press>().First(p => AutomationProperties.GetName(p)?.StartsWith("Nowhere Else", StringComparison.Ordinal) == true);
            row.OnHold!(row);
        });
        Close();
        take("cantplay-versions", 1.5, () => Songless.Mobile.Views.Menus.Show(shell, Songless.Mobile.Views.Menus.VersionsAsync(copied).GetAwaiter().GetResult(), Songless.Mobile.Views.Menus.Header(MediaItem.Of(copied), true), true));
        Close();
        FlowMarker.Mark = null;
        ReportingEngine.Broken.Clear();
        shell.NowPlaying.Show(false);
        player.Pause();
        pump(0.6);
    }

    private static void Scroll(Control page, double by)
    {
        if (page.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll) scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + by, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
    }

    private static void Tap(Control page, string name) => page.GetVisualDescendants().OfType<Press>().First(p => AutomationProperties.GetName(p) is { } said && (said == name || said.StartsWith(name + ", ", StringComparison.Ordinal))).OnTap!();
}
