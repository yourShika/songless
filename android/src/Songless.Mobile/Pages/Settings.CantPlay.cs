using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.Pages;

/// <summary>Settings › Playback, When a Song Can't Play: per service where its songs play from, and what steps in.</summary>
public sealed partial class SettingsSheet
{
    private Control? _cantPlay, _onlyFirst;

    /// <summary>Playback, opened at When a Song Can't Play.</summary>
    public SettingsSheet ToCantPlay()
    {
        Open(L.T("Playback"), Playback);
        // Once it is laid out: its place is known then.
        Dispatcher.UIThread.Post(() =>
        {
            if (_cantPlay?.TranslatePoint(default, (Visual)_scroll.Content!) is { } at) _scroll.Offset = new Vector(0, Math.Max(0, at.Y - 10));
        }, DispatcherPriority.Loaded);
        return this;
    }

    /// <summary>The way there from a service's own page.</summary>
    private void CantPlayLink(Stack into) => Section(into, null, null, new RowPress
    {
        OnTap = () => ToCantPlay(), Height = 52,
        Child = Ui.Row(12, Ui.Text(L.T("When a Song Can't Play")).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
    }.Named(L.T("When a Song Can't Play")));

    private void CantPlay(Stack into)
    {
        into.Children.Add(_cantPlay = Ui.Text(L.T("When a Song Can't Play"), Style.Headline, Look.Secondary).Pad(16, 0, 16, 8));
        // A song this service has plays from there before the choices below are asked.
        into.Children.Add(_onlyFirst = Ui.Text(L.F("“Only This Service” is on: songs play from %@ first.", ProviderIdExtensions.Parse(Model.Settings.MainService)?.DisplayName() ?? ""), Style.Footnote, Look.Secondary, lines: 4)
            .Pad(16, 0, 16, 10));
        FollowOnly();
        Section(into, null, L.T("Playing from Spotify needs Premium and the open Spotify app."), SourceRow("Spotify Songs", ProviderId.Spotify,
            (SongSource.ThenCopy, "Spotify, Then YouTube Music"), (SongSource.OwnOnly, "Spotify Only"), (SongSource.YouTube, "Always YouTube Music")));
        Section(into, null, L.T("SoundCloud has only a preview of some songs, and some are protected or blocked there."), SourceRow("SoundCloud Songs", ProviderId.SoundCloud,
            (SongSource.ThenCopy, "SoundCloud, Then YouTube Music"), (SongSource.OwnOnly, "SoundCloud Only"), (SongSource.YouTube, "Always YouTube Music")));
        Section(into, null, L.T("Some songs are age-restricted, blocked or removed on YouTube."), SourceRow("YouTube Music Songs", ProviderId.YouTubeMusic,
            (SongSource.ThenCopy, "YouTube Music, Then SoundCloud"), (SongSource.OwnOnly, "YouTube Music Only")));
        PlayedSongsRows(into);
        into.Children.RemoveAt(into.Children.Count - 1); // its gap: this belongs to all of them
        into.Children.Add(Ui.Text(L.T("Songless only takes the same version, never a remix or an 8D edit in its place. If there is none, the song is skipped and stays in the queue."),
            Style.Footnote, Look.Secondary, lines: 8).Pad(16, 14, 16, 28));
    }

    /// <summary>The switch above was turned: the page stays as it is, so the switch slides.</summary>
    private void FollowOnly()
    {
        if (_onlyFirst is not null) _onlyFirst.IsVisible = Model.Settings.OnlyMainService && ProviderIdExtensions.Parse(Model.Settings.MainService) is ProviderId.YouTubeMusic or ProviderId.SoundCloud;
    }

    /// <summary>One service's row: its choice stands below the name, where all of it has room.</summary>
    private ValueRow SourceRow(string title, ProviderId service, params (SongSource Source, string Name)[] choices) => new(L.T(title),
        () => L.T(choices.First(c => c.Source == Model.SourceOf(service)).Name),
        () => [.. choices.Select(c => new MenuLine(L.T(c.Name), null, () =>
        {
            Model.SetSource(service, c.Source);
            // Only This Service says where Spotify's songs play.
            Write();
        }, Checked: c.Source == Model.SourceOf(service)))], below: true);
}
