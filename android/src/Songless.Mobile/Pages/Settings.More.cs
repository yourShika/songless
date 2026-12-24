using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    private static ValueRow Value(string title, Func<string> value, Func<IReadOnlyList<MenuLine>> lines) => new(title, value, lines);

    /// <summary>A row with its value on the right; a tap opens the choices as a menu.</summary>
    private sealed class ValueRow : Panel
    {
        private readonly string _title;
        private readonly Func<string> _read;
        private readonly bool _below;
        private readonly RowPress _row;
        private TextBlock? _value;
        private bool _isBelow;

        /// <param name="below">The value always stands under the title, not only when there is no room beside it.</param>
        public ValueRow(string title, Func<string> value, Func<IReadOnlyList<MenuLine>> lines, bool below = false)
        {
            (_title, _read, _below) = (title, value, below);
            Children.Add(_row = new RowPress { OnTap = () => Menus.Show(this, [.. lines().Select(l => l.Act is { } act ? l with { Act = () => { act(); Read(); } } : l)]) });
            Read();
        }

        public void Read()
        {
            var value = _read();
            var below = _below || !FitsBeside(value);
            if (_value is null || below != _isBelow)
            {
                _isBelow = below;
                _value = Ui.Text("", below ? Style.Subheadline : Style.Body, Look.Secondary);
                var chevron = Ui.Icon("chevron.up.chevron.down", 14, Look.Tertiary);
                _row.Height = below ? 64 : 54;
                _row.Child = (below ? Ui.Row(12, Ui.Column(1, Ui.Text(_title), _value).Grow(), chevron) : Ui.Row(12, Ui.Text(_title).Grow(), _value, chevron)).PadX(16);
            }
            _value.Text = value;
            _row.Named($"{_title}, {value}");
        }

        /// <summary>Large text or a long name: then the title isn't cut off for the value.</summary>
        private bool FitsBeside(string value)
        {
            // The screen less the card's edges, the row's, the arrows and what is between them.
            var room = (Shell.Current?.Bounds.Width ?? 0) - 32 - 32 - 14 - 24;
            return room <= 0 || Wide(_title) + Wide(value) <= room;

            static double Wide(string text)
            {
                var words = Ui.Text(text);
                words.Measure(Avalonia.Size.Infinity);
                return words.DesiredSize.Width;
            }
        }
    }

    private static string Clock(DateTimeOffset at) => at.LocalDateTime.ToString("t", L.Culture);

    // MARK: Main page

    private static readonly (PrivateSession.Length Length, string Name)[] PrivateLengths =
        [(PrivateSession.Length.Hour, "For 1 Hour"), (PrivateSession.Length.ThreeHours, "For 3 Hours"), (PrivateSession.Length.UntilTomorrow, "Until Tomorrow"), (PrivateSession.Length.UntilOff, "Until I Turn It Off")];

    /// <summary>Private Session: for a while, or to end it.</summary>
    private static Control PrivateRow()
    {
        var session = Model.Private;
        var row = Value(L.T("Private Session"), () => !session.IsOn ? L.T("Off") : session.IsUntilOff ? L.T("On") : L.F("Until %@", Clock(session.Until!.Value)),
            () => session.IsOn ? [new(L.T("End Private Session"), "eye", session.Stop)] : [.. PrivateLengths.Select(p => new MenuLine(L.T(p.Name), null, () => session.Start(p.Length)))]);
        return row.While(() => session.Changed += row.Read, () => session.Changed -= row.Read);
    }

    private Control LinksRow() => Tile(L.T("Shortcuts & Links"), "square.2.layers.3d.fill", Look.Tint("indigo"), null, () => Open(L.T("Shortcuts & Links"), LinksPage));

    // MARK: Playback and Now Playing

    private static void PlaybackMore(Stack into)
    {
        var sleep = Value(L.T("Sleep Timer"), () => Model.Player.SleepTimer switch
        {
            { Kind: SleepTimerKind.EndOfTrack } => L.T("End of Song"), { Kind: SleepTimerKind.EndOfList } => L.T("End of Playlist or Album"),
            { Deadline: { } at } => L.F("Until %@", Clock(at)), _ => L.T("Off"),
        }, Menus.SleepLines);
        Section(into, null, L.T("Stops the music after a while, or at the end of the song."), sleep.OnPlayer(sleep.Read, nameof(PlayerController.SleepTimer)));
    }

    /// <summary>Main Service and Only This Service.</summary>
    private void MainServiceRows(Stack into)
    {
        var s = Model.Settings;
        Section(into, L.T("Where Songs Come From"), L.T("A song that several services have shows as this one's."),
            Value(L.T("Main Service"), () => ProviderIdExtensions.Parse(s.MainService)?.DisplayName() ?? L.T("All Services"),
                () => [Line("", L.T("All Services")), .. Model.Providers.Select(p => Line(p.Id.RawValue(), p.Id.DisplayName()))]));
        // The switch belongs to a chosen service: it comes and goes with it.
        if (ProviderIdExtensions.Parse(s.MainService) is not { } main) return;
        var plays = main != ProviderId.Spotify ? L.T("Songs from other services play from here when it has them, otherwise from their own service.")
            : !Model.SpotifyPlaysItself ? L.T("Every song plays from where it does now: Spotify's from YouTube Music, the others from their own service.")
            : L.T("Songs from YouTube Music and SoundCloud still play from there. Spotify needs Premium, and Flow, Crossfade and the equalizer don't reach it.");
        Section(into, null, L.T("Home, New, search and suggestions show only this service. Your playlists, library, history and downloads stay.") + "\n" + plays,
            Switch(L.T("Only This Service"), s.OnlyMainService, on => { s.OnlyMainService = on; Keep(); Model.UseMainService(); FollowOnly(); }));

        MenuLine Line(string id, string name) => new(name, null, () =>
        {
            if (s.MainService == id) return;
            s.MainService = id;
            Keep();
            Model.UseMainService();
            Write();
        }, Checked: s.MainService == id);
    }

    /// <summary>Keep Played Songs: how much of what was played stays on the phone, and emptying it.</summary>
    private static void PlayedSongsRows(Stack into)
    {
        var songs = Model.Played;
        var off = L.T("Off");
        var size = Value(L.T("Keep Played Songs"), () => PlayedSongs.Label(Model.Settings.PlayedSongsLimit, off),
            () => [.. PlayedSongs.Limits.Union([Model.Settings.PlayedSongsLimit]).Order().Select(limit => new MenuLine(PlayedSongs.Label(limit, off), null, () =>
            {
                Model.Settings.PlayedSongsLimit = limit;
                songs.Limit = limit * PlayedSongs.Megabyte;
                Keep();
            }) { Checked = limit == Model.Settings.PlayedSongsLimit })]);
        var used = Ui.Text("", Style.Body, Look.Secondary);
        var clear = Link(L.T("Clear"), songs.Clear);
        void Count() => (used.Text, clear.IsEnabled, clear.Opacity) = (DownloadCenter.Songs(songs.Count) + " · " + DownloadCenter.Size(songs.TotalBytes), songs.Count > 0, songs.Count > 0 ? 1 : 0.4);
        void Later() => Avalonia.Threading.Dispatcher.UIThread.Post(Count);
        used.AttachedToVisualTree += (_, _) => { songs.Changed += Later; Count(); };
        used.DetachedFromVisualTree += (_, _) => songs.Changed -= Later;
        Section(into, null, L.T("A YouTube Music song you play again comes from this device instead of YouTube. YouTube then blocks this network less often, and these songs also play while it does or while you're offline."),
            size, Fact(L.T("Storage Used"), used), clear);
    }

    private static string ScreenTime(int minutes) => minutes switch { 0 => L.T("Off"), ScreenKeeper.Always => L.T("Always"), 60 => L.T("1 Hour"), _ => L.F("%lld min", minutes) };

    private void NowPlayingMore(Stack into)
    {
        var s = Model.Settings;
        Section(into, null, L.T(s.KeepScreenOnMinutes == ScreenKeeper.Always
                ? "While music plays with Songless open, the screen stays on and never dims."
                : "While music plays, the screen stays on for this long after your last touch, then it turns off as the phone is set. With Now Playing open it stays on."),
            Value(L.T("Keep Screen On"), () => ScreenTime(s.KeepScreenOnMinutes), () => [.. ScreenKeeper.Choices.Select(m => new MenuLine(ScreenTime(m), null, () =>
            {
                s.KeepScreenOnMinutes = m;
                Keep();
                Shell.Current.NowPlaying.Watch();
                Write();
            }, Checked: s.KeepScreenOnMinutes == m))]),
            Switch(L.T("Also While Lyrics Are Shown"), s.KeepScreenOnWithLyrics, on => { s.KeepScreenOnWithLyrics = on; Keep(); Shell.Current.NowPlaying.Watch(); }));
    }

    private static void CanvasRow(Stack into)
    {
        if (!Model.Canvases.IsAvailable) return;
        Section(into, null, L.T("Loops a few seconds of the song's music video behind Now Playing. Each clip is kept on the phone, so it shows at once next time."),
            Switch("Canvas", Model.Settings.Canvas, Model.Canvases.Turn));
    }

    private static void PictureRow(Stack into) => Section(into, null, L.T(Model.Canvases.IsAvailable
        ? "Songs without a Canvas get a moving picture of their own, in the cover's colors. It follows the beat once Flow has measured the song, otherwise the colors just wander."
        : "Songs get a moving picture of their own behind Now Playing, in the cover's colors. The colors wander slowly while the music plays."),
        Switch(L.T("Sound Picture"), Model.Settings.SoundPicture, on => { Model.Settings.SoundPicture = on; Keep(); Shell.Current.NowPlaying.Watch(); }));

    // MARK: Accounts

    /// <summary>What an account is for, and YouTube's when it needs a look.</summary>
    private void AccountMore(Stack into, ProviderId id)
    {
        CantPlayLink(into);
        if (id == ProviderId.YouTubeMusic)
        {
            if (Model.YouTube is { SignInNeedsCheck: true } youtube)
                Section(into, L.T("Check your sign-in"), youtube.SignInCheckUnreadable
                        ? L.T("YouTube changed something. Songless needs an update.") + "\n" + L.T("Your sign-in stays saved.")
                        : L.T("YouTube didn't confirm this sign-in. It stays saved. Check again, or sign in again if your library doesn't load."),
                    Link(L.T("Check Again"), async () => { try { await youtube.CheckSignInAgainAsync(); } catch (Exception e) { Model.Report(e); } Write(); }),
                    youtube.SignInCheckUnreadable ? null : Link(L.T("Sign In Again"), () => Platform.Current.ShowSignIn(id, Model)));
            Section(into, null, L.T("Your account is used for your library, likes and playlists. Songs play without it, so signing in doesn't get around age limits or YouTube asking to confirm you're not a bot."),
                new RowPress { OnTap = () => Open(L.T("Advanced"), Cookie), Height = 52, Child = Ui.Row(12, Ui.Text(L.T("Advanced")).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16) }.Named(L.T("Advanced")));
        }
        else if (id == ProviderId.SoundCloud)
        {
            into.Children.Add(Ui.Text(L.T("SoundCloud works without an account: search, playlists, artists and playback. Sign in to see your likes, playlists and the songs and artists you follow, and to like songs."),
                Style.Footnote, Look.Secondary, lines: 14).Pad(16, 0, 16, 28));
        }
        else if (Model.Provider(id)?.IsSignedIn == true && Model.SpotifyPlaysItself) SpotifyDevices(into);
    }

    /// <summary>For those whose sign-in page doesn't work: the cookie of a browser that is signed in.</summary>
    private void Cookie(Stack into)
    {
        var field = new Field("Cookie") { Background = Brushes.Transparent };
        Section(into, L.T(Model.YouTube?.IsSignedIn == true ? "Replace with a browser cookie" : "Sign in with a browser cookie"),
            L.T("In a browser signed in to music.youtube.com, open the developer tools, copy the Cookie request header from any request to music.youtube.com, and paste it here. It's stored only on this phone, encrypted."),
            field, Link(L.T("Use Cookie"), async () =>
            {
                if (Model.YouTube is not { } youtube || string.IsNullOrWhiteSpace(field.Text)) return;
                var header = field.Text;
                field.Text = "";
                try { await youtube.SignInWithCookieHeaderAsync(header); Model.Show(L.T("Signed in."), "checkmark"); GoBack(); }
                catch (Exception e) { Model.Report(e); }
            }));
    }

    // MARK: About

    private void News(Stack into) => Section(into, null, Model.Settings.LastUpdateCheck is { } at ? L.F("Last checked %@", at.LocalDateTime.ToString("g", L.Culture)) : null,
        Tile(L.T("What's New"), "sparkles", Look.Tint("purple"), null, () => Open(L.T("What's New"), WhatsNew)));

    private static void WhatsNew(Stack into)
    {
        var known = Model.Updates.Known;
        into.Children.Add(Parts.Loading(async () => known.Count > 0 ? known : await Model.Updates.LoadKnownAsync(), list =>
        {
            var versions = new Stack();
            foreach (var release in list) Section(versions, L.F("Version %@", release.Version.ToString()), null, Ui.Text(AppUpdates.PlainNotes(release.Notes), Style.Subheadline, lines: 400).Pad(16, 14, 16, 14));
            return versions;
        }));
    }

    private void AboutMore(Stack into)
    {
        Section(into, null, L.T("The Diagnostics Log shows what Songless asked Spotify, YouTube and SoundCloud and what came back, to find out why a song didn't play."),
            Tile(L.T("Diagnostics Log"), "list.bullet.rectangle.fill", Look.Tint("gray"), null, () => Open(L.T("Diagnostics Log"), LogPage)));
        Section(into, null, L.T("Open source under the MIT License. Songless began as a fork of OpenMusic (© 2026 The OpenMusic Authors, MIT). Lyrics come from the services or LRCLIB."),
            Tile(L.T("Source Code"), "link", Look.Tint("gray"), null, () => Platform.Current.OpenLink(new Uri("https://github.com/yourShika/songless"))));
    }

    /// <summary>The log, newest at the bottom, live: each second the new lines are added, the older ones stay as they are.</summary>
    private void LogPage(Stack into)
    {
        const int piece = 20;
        var font = new FontFamily("monospace, Consolas");
        var host = new Stack();
        var (last, inPiece) = (-1, piece);
        TextBlock? open = null;
        void Fresh()
        {
            host.Children.Clear();
            (last, inPiece, open) = (-1, piece, null);
            Add();
        }
        void Add()
        {
            var lines = Diagnostics.Snapshot;
            if (lines.Count == 0)
            {
                if (host.Children.Count == 0) host.Children.Add(Words(L.T("Nothing logged yet. Play a song, then come back.")));
                return;
            }
            if (lines[^1].Id == last) return;
            if (last < 0) host.Children.Clear();
            var atEnd = _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - 40;
            foreach (var line in lines.Where(l => l.Id > last))
            {
                if (inPiece >= piece || open is null)
                {
                    host.Children.Add(open = new TextBlock { FontFamily = font, FontSize = 11, LineHeight = 15, TextWrapping = TextWrapping.Wrap, Foreground = line.Earlier ? Look.Secondary : Look.Label, Margin = new Thickness(0, 0, 0, 3) });
                    inPiece = 0;
                }
                open.Text = open.Text is { Length: > 0 } before ? before + "\n" + line.Text : line.Text;
                inPiece++;
            }
            last = lines[^1].Id;
            if (atEnd) Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Loaded);
        }
        Press? more = null;
        more = Glassy.Circle("ellipsis", () => Menus.Show(more!,
        [
            new(L.T("Copy"), "doc.on.doc", () => { Platform.Current.Copy(Diagnostics.Text); Model.Show(L.T("Copied"), "doc.on.doc"); }),
            new(L.T("Share"), "square.and.arrow.up", () => Platform.Current.Share(Diagnostics.Text, L.T("Diagnostics Log"))),
            new(L.T("Clear"), "trash", () => { Diagnostics.Clear(); Fresh(); }, Destructive: true),
        ]), L.T("More")) as Press;
        _bar.Children.Add(more!.At(HorizontalAlignment.Right));
        Add();
        var tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Add());
        tick.Stop();
        into.Children.Add(host.While(tick.Start, tick.Stop));
        Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Loaded);
    }

    // MARK: Shortcuts & Links (ShortcutsHelpPage.swift)

    private static readonly string[] LinkTitles = ["Controls", "Play Music", "Switches"];

    private static readonly (string Link, string Symbol, string Title, string Steps)[] Recipes =
    [
        ("songless://liked?shuffle=1", "alarm", "Wake up with music", "Make an automation that starts when the alarm is turned off, and let it open this link."),
        ("songless://resume", "car", "Music when the car connects", "Make an automation for your car's Bluetooth, and let it open this link: the music goes on where you stopped."),
        ("songless://sleep?minutes=30", "moon.zzz", "Fall asleep to music", "Make an automation that starts with your bedtime, and let it open this link: the music stops after half an hour."),
    ];

    private static void LinksPage(Stack into)
    {
        for (var i = 0; i < SonglessCommand.Help.Count; i++)
            Section(into, L.T(LinkTitles[i]), i == SonglessCommand.Help.Count - 1 ? L.T("Tap a link to copy it. Automation apps, widgets and NFC tags can open such a link. Hold down the Songless icon on the Home screen for the shortcuts that are there already.") : null,
                [.. SonglessCommand.Help[i].Select(h => LinkRow(h.Link, Ui.Text(L.T(h.What), lines: 3)))]);
        Section(into, L.T("Recipes"), L.T("For an app that runs automations, such as the phone maker's own routines, MacroDroid or Tasker. The link opens Songless, so the phone has to be unlocked."),
            [.. Recipes.Select(r => LinkRow(r.Link, Ui.Text(L.T(r.Title)), Ui.Text(L.T(r.Steps), Style.Subheadline, Look.Secondary, lines: 6), r.Symbol))]);
    }

    private static Control LinkRow(string link, Control title, Control? text = null, string? symbol = null)
    {
        var words = Ui.Column(3, title, text, new TextBlock { Text = link, FontFamily = new FontFamily("monospace, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Look.Secondary });
        return new RowPress
        {
            OnTap = () => { Platform.Current.Copy(link); Haptics.Selection(); Model.Show(L.T("Copied"), "doc.on.doc"); },
            Child = Ui.Row(14, symbol is null ? null : Ui.Icon(symbol, 20, Look.Accent).Top(), words.Grow()).Pad(16, 11, 16, 11),
        }.Named(link);
    }
}
