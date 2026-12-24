using System.Globalization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Discord;

/// <summary>
/// Keeps the song that plays on the listener's Discord profile: decides when something is sent and what. As on the iPhone
/// (DiscordPresence.swift): nothing while paused or in a Private Session, and at most one update every 4 s (Discord takes
/// about five in 20 s). The app around it calls <see cref="Tick"/> a few times a second, always on the same thread, and says
/// when something changed. Windows and Android share it.
/// <para>With synced lyrics the line sung now shows under the title (<see cref="DiscordLyrics"/>), as Overtone does it: a new
/// line goes out as soon as Discord takes the next update, with the text of that moment, and when the line after it starts
/// less than 2 s after that, the update waits for it once, so that line shows when it's sung.</para>
/// </summary>
public sealed class DiscordStatus(INowPlayingSource source, Action<string> log)
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(4);

    /// <summary>A line that starts this soon after the next update could go is waited for.</summary>
    private static readonly TimeSpan Lead = TimeSpan.FromSeconds(2);

    private IDiscordStatus? _sdk;
    /// <summary>What is on the profile: the song at its place, and the line under the title (null: the artist).</summary>
    private string? _shown, _place, _line;
    private bool _sending;
    /// <summary>The coming update waited for a line: the song, and where in it (song seconds, the offset taken off) the
    /// line shows.</summary>
    private (string Song, double At)? _waitedFor;
    private DateTime _sentAt, _dueAt = DateTime.MaxValue;

    /// <summary>The time now; a test brings its own.</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>Private Session: no status while it's on.</summary>
    public Func<bool>? IsPrivate { get; set; }

    /// <summary>A song's lyrics and the seconds the listener moved them by, or null when there are none (yet; the app asks
    /// for them once per song meanwhile). Asked a few times a second while a song shows. Unset: no lyrics in the status.</summary>
    public Func<Track, (Lyrics Lyrics, double Offset)?>? LyricsOf { get; set; }

    /// <summary>The service's song one of the listener's own files is matched to, or null
    /// (<see cref="Library.OwnShare.Shared"/>): the profile shows that one. Without it only what the file is called.</summary>
    public Func<Track, Track?>? MatchOf { get; set; }

    /// <summary>Settings › Discord › Lyrics in the Status; unset counts as on.</summary>
    public Func<bool>? ShowsLyrics { get; set; }

    public bool IsRunning => _sdk is not null;

    /// <summary>Whether Discord took the last song; null before the first one.</summary>
    public bool? Reached { get; private set; }
    public event Action? ReachedChanged;

    /// <summary>A song is on the profile, or something is on its way: <see cref="Tick"/> is needed.</summary>
    public bool IsBusy => _sdk is not null && (_shown is not null || _sending || _dueAt != DateTime.MaxValue || Clock() - _sentAt < TimeSpan.FromSeconds(10));

    public void Start(Func<IDiscordStatus> open)
    {
        if (_sdk is not null) return;
        try
        {
            _sdk = open();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            log($"discord: the SDK doesn't load ({e.Message})");
            Reached = false;
            return;
        }
        log("discord: on");
        Soon(now: true);
    }

    public void Stop()
    {
        if (_sdk is not { } sdk) return;
        _sdk = null;
        if (_shown is not null) sdk.Clear();
        // Let the last message out before the connection closes.
        sdk.Pump();
        sdk.Dispose();
        (_shown, _place, _line, Reached, _sending, _waitedFor, _dueAt) = (null, null, null, null, false, null, DateTime.MaxValue);
        log("discord: off");
    }

    /// <summary>The status is written shortly: a skip through several songs sends only the last one.</summary>
    public void Soon(bool now = false)
    {
        if (_sdk is null) return;
        var due = Clock() + (now ? TimeSpan.Zero : TimeSpan.FromSeconds(1));
        var allowed = _sentAt + Pause;
        if (due < allowed) due = allowed;
        if (due < _dueAt) _dueAt = due;
    }

    public void Tick()
    {
        if (_sdk is null) return;
        _sdk.Pump();
        if (_sending) return;
        var clock = Clock();
        var free = _sentAt + Pause;
        // Another line is sung (or none any more) of the song that shows: out as soon as Discord takes the next update.
        if (_shown is not null && _waitedFor is null && _dueAt > clock && _dueAt > free && Shown(samePlace: false) is { } now && Lyric(now).Line != _line)
        {
            _dueAt = clock > free ? clock : free;
        }
        if (clock < _dueAt) return;
        // The line after it starts right after that: wait for it, once per update, so it shows when it's sung. Not for a
        // new song or a seek, which go first.
        if (_waitedFor is null && Shown(samePlace: true) is { } playing && Lyric(playing) is { Boundary: { } boundary, ShowsAt: { } at } view
            && view.Line != _line && boundary > clock && boundary - free < Lead)
        {
            _waitedFor = (Song(playing), at);
            _dueAt = boundary;
            return;
        }
        _dueAt = DateTime.MaxValue;
        var waited = _waitedFor;
        _waitedFor = null;
        Send(_sdk, waited);
    }

    /// <summary>What plays, when it's the song that is on the profile (and at its place: not after a seek). The song alone
    /// is enough for its lines: a song that drifted from its place (a stall) gets its new times with the next line.</summary>
    private NowPlayingSnapshot? Shown(bool samePlace) =>
        _place is not null && IsPrivate?.Invoke() != true && source.Current is { IsPlaying: true } now
        && (samePlace ? Place(now) == _place : _place.StartsWith(Song(now) + "|", StringComparison.Ordinal)) ? now : null;

    private double Rate(NowPlayingSnapshot now) => now.Rate > 0 ? now.Rate : 1;

    /// <summary>When the song started, in Unix seconds.</summary>
    private double StartOf(NowPlayingSnapshot now) =>
        new DateTimeOffset(Clock(), TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0 - Math.Max(0, now.Position) / Rate(now);

    private static string Song(NowPlayingSnapshot now) => $"{now.Track.Id}|{now.Track.DisplayTitle}";

    /// <summary>The song and where it is (to 3 s).</summary>
    private string Place(NowPlayingSnapshot now) => string.Create(CultureInfo.InvariantCulture, $"{Song(now)}|{Math.Round(StartOf(now) / 3)}");

    /// <summary>The line to show now (null: none, the artist shows) and when the first line not in it shows: by the clock,
    /// and in the song (offset taken off). After a wait for a line, <paramref name="waited"/> is where that line shows.</summary>
    private (string? Line, DateTime? Boundary, double? ShowsAt) Lyric(NowPlayingSnapshot now, (string Song, double At)? waited = null)
    {
        if (ShowsLyrics?.Invoke() == false || LyricsOf?.Invoke(now.Track) is not { } found) return default;
        var rate = Rate(now);
        var seconds = now.Position - found.Offset;
        // The position moves on the engine's ticks (a quarter or half second), so when the waited-for line is due it can
        // still say just before it: that line is what goes out (a millisecond in, so rounding can't keep it out). Not after a
        // seek back or for another song.
        if (waited is { } w && w.Song == Song(now) && w.At + 0.001 - seconds is > 0 and < 1) seconds = w.At + 0.001;
        // One update stands about 4 s: the lines sung in that time go together.
        var view = DiscordLyrics.At(found.Lyrics, seconds, Pause.TotalSeconds * rate);
        // As on screen, a line shows a quarter second before it starts.
        double? showsAt = view.Next is { } next ? next - 0.25 : null;
        DateTime? boundary = showsAt is { } shows ? Clock() + TimeSpan.FromSeconds(Math.Max(0, shows - seconds) / rate) : null;
        return (view.Text, boundary, showsAt);
    }

    /// <summary>What the profile says is playing: for one of the listener's own files, also while a service's copy stands in for
    /// it, the service's song it is, else nothing but its title and artists.</summary>
    private Track Said(Track track) => !Library.OwnShare.IsOwnOrFor(track) ? track : MatchOf?.Invoke(track.Chosen())
        ?? new Track { Provider = ProviderId.Local, ProviderID = "", Title = track.Title, Artists = track.Artists };

    private void Send(IDiscordStatus sdk, (string Song, double At)? waited = null)
    {
        if (IsPrivate?.Invoke() == true || source.Current is not { IsPlaying: true } now)
        {
            if (_shown is null) return;
            (_shown, _place, _line) = (null, null, null);
            _sentAt = Clock();
            sdk.Clear();
            return;
        }
        var rate = Rate(now);
        var start = StartOf(now);
        var place = Place(now);
        // The text of this moment, not of when the update was planned.
        var line = Lyric(now, waited).Line;
        // The same song at the same place (to 3 s) with the same line is already there. After a minute it's sent again: a
        // Discord that was restarted meanwhile has forgotten it.
        var signature = place + "\n" + line;
        if (signature == _shown && Clock() - _sentAt < TimeSpan.FromSeconds(55))
        {
            _dueAt = _sentAt + TimeSpan.FromSeconds(60);
            return;
        }
        var said = Said(now.Track);
        var song = new DiscordSong(said.DisplayTitle, said.ArtistLine, said.Album?.Title,
            said.Artwork?.WebUrl(544)?.AbsoluteUri, WebLinks.OfPlaying(said)?.AbsoluteUri,
            start, now.Duration is > 0 and var length ? start + length / rate : null, line);
        (_shown, _place, _line) = (signature, place, line);
        _sentAt = Clock();
        _sending = true;
        sdk.Show(song, why =>
        {
            if (!ReferenceEquals(sdk, _sdk)) return;
            _sending = false;
            var reached = why is null;
            // No Discord app yet, or it closed: again in a while. The SDK connects by itself once it's there.
            if (!reached) (_shown, _place, _line) = (null, null, null);
            var again = Clock() + TimeSpan.FromSeconds(reached ? 60 : 10);
            if (again < _dueAt) _dueAt = again;
            if (reached == Reached) return;
            Reached = reached;
            log(reached ? "discord: the status shows" : $"discord: not reached ({why})");
            ReachedChanged?.Invoke();
        });
    }
}

/// <summary>In a test run: says in the log what would go to Discord.</summary>
public sealed class DiscordLog(Action<string> log) : IDiscordStatus
{
    private Action? _answer;

    public void Pump()
    {
        var answer = _answer;
        _answer = null;
        answer?.Invoke();
    }

    public void Show(DiscordSong song, Action<string?> done)
    {
        ArgumentNullException.ThrowIfNull(song);
        log(FormattableString.Invariant($"discord: would show {song with { Start = Math.Round(song.Start), End = song.End is { } end ? Math.Round(end) : null }}"));
        _answer = () => done(null);
    }

    public void Clear() => log("discord: would clear");

    public void Dispose() => log("discord: would close");
}
