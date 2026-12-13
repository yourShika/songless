using Avalonia.Controls;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>Writes the page again once the switch that was just tapped has come to rest.</summary>
    private void WriteSoon() => DispatcherTimer.RunOnce(() => { if (Parent is not null) Write(); }, TimeSpan.FromMilliseconds(320));

    /// <summary>Opens one of its pages by name.</summary>
    public SettingsSheet To(string page)
    {
        if (page == "suggestions") Open(L.T("Suggestions"), Suggested);
        if (page == "player") Open(L.T("Now Playing"), NowPlaying);
        if (page == "lyrics") Open(L.T("Lyrics Style"), LyricsStylePage);
        if (page == "playback") Open(L.T("Playback"), Playback);
        if (page == "auto") Open(L.T("Auto Mode"), AutoModePage);
        if (page == "links") Open(L.T("Shortcuts & Links"), LinksPage);
        if (page == "about") Open(L.F("About %@", "Songless"), About);
        if (page == "log") Open(L.T("Diagnostics Log"), LogPage);
        if (page == "news") Open(L.T("What's New"), WhatsNew);
        return this;
    }

    /// <summary>What Songless shows on Home by itself, and the songs and artists it doesn't suggest any more
    /// (SuggestionsSettingsPage.swift).</summary>
    private void Suggested(Stack into)
    {
        var s = Model.Settings;
        var center = Model.Suggestions;
        Section(into, L.T("On Home"), L.T("The last albums, playlists and queues, with the song and the place in it. Nothing is loaded for it."),
            Switch(L.T("Continue Listening"), s.ContinueListening, on => { s.ContinueListening = on; center.SettingsChanged(); }));
        Section(into, null, L.T("New every day: songs you know, and about a third that are new to you, from every service. Made once a day with a few lookups."),
            Switch(L.T("Your Mix"), s.DailyMix, on => { s.DailyMix = on; center.SettingsChanged(); }));
        Section(into, null, L.T("Keeps songs that were suggested to you and that you heard to the end."),
            Switch(L.T("Finds"), s.Finds, on => { s.Finds = on; center.SettingsChanged(); }));
        Section(into, null, L.T("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time.")
                + (s.ReleaseRadar ? "\n" + L.T("Your phone shows a notification when Release Radar found something, once a day at most.") : ""),
            Switch(L.T("Release Radar"), s.ReleaseRadar, on => { s.ReleaseRadar = on; center.SettingsChanged(); WriteSoon(); }),
            s.ReleaseRadar ? Switch(L.T("Notify About New Releases"), s.ReleaseNotices, TellReleases) : null);

        var (artists, songs) = (center.BlockedArtists, center.BlockedSongs);
        var rows = artists.Select(a => Unsuggested(a.Id, a.Name, L.T("Artist"), null))
            .Concat(songs.Select(b => Unsuggested(b.Id, b.Song.DisplayTitle, b.Song.ArtistLine, b.Song))).ToList();
        if (rows.Count > 1)
            rows.Add(Link(L.T("Suggest All Again"), () => Ask.Show(L.T("Suggest all of them again?"), L.T("Every song and artist on the list can be suggested again, also on the devices that share a hub with this one."),
                (L.T("Suggest All Again"), false, () => { center.UnblockAll(); Write(); }), (L.T("Cancel"), false, null))));
        Section(into, L.T("Not Suggested"), L.T(rows.Count == 0
            ? "Nothing here. Choose Don't Suggest Again in the menu of a song or an artist, and radio, Shuffle & Discover, Your Mix and Release Radar leave it out."
            : "Radio, Shuffle & Discover, Your Mix, Finds and Release Radar leave these out. Your own playlists play them as ever."), [.. rows]);
    }

    /// <summary>Once Android allows it; says where to allow it otherwise.</summary>
    private async void TellReleases(bool on)
    {
        Model.Settings.ReleaseNotices = on;
        Keep();
        if (!on || await Platform.Current.AllowNoticesAsync()) return;
        Model.Settings.ReleaseNotices = false;
        Keep();
        WriteSoon();
        Model.Show(L.T("Allow notifications for Songless in your phone's settings first."), "bell.slash.fill");
    }

    private Control Unsuggested(string id, string title, string detail, Track? song)
    {
        Control cover = song is not null ? new ArtworkView(song.Artwork) { CornerRadius = 5 } : Ui.Rounded(Ui.Icon("music.mic", 19, Look.Secondary).Center(), Look.Fill, 5);
        return Ui.Row(12, cover.Frame(40, 40), Ui.Column(1, Ui.Text(title), Ui.Text(detail, Style.Subheadline, Look.Secondary)).Grow(),
            new Press { Height = 44, Shrink = 1, Dim = 0.5, Child = Ui.Text(L.T("Suggest Again"), Style.Subheadline, Look.Accent), OnTap = () => { Model.Suggestions.Unblock(id); Write(); } }
                .Named(L.T("Suggest Again") + ": " + title)).Pad(16, 8, 16, 8);
    }
}
