using System.Globalization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Discord;

/// <summary>
/// Keeps the song that plays on the listener's Discord profile: decides when something is sent and what. As on the iPhone
/// (DiscordPresence.swift): nothing while paused or in a Private Session, and at most one update every 4 s (Discord takes
/// about five in 20 s). The app around it calls <see cref="Tick"/> a few times a second, always on the same thread, and says
/// when something changed. Windows and Android share it.
/// </summary>
public sealed class DiscordStatus(INowPlayingSource source, Action<string> log)
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(4);

    private IDiscordStatus? _sdk;
    private string? _shown;
    private bool _sending;
    private DateTime _sentAt, _dueAt = DateTime.MaxValue;

    /// <summary>The time now; a test brings its own.</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>Private Session: no status while it's on.</summary>
    public Func<bool>? IsPrivate { get; set; }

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
        (_shown, Reached, _sending, _dueAt) = (null, null, false, DateTime.MaxValue);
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
        if (_sending || Clock() < _dueAt) return;
        _dueAt = DateTime.MaxValue;
        Send(_sdk);
    }

    private void Send(IDiscordStatus sdk)
    {
        if (IsPrivate?.Invoke() == true || source.Current is not { IsPlaying: true } now)
        {
            if (_shown is null) return;
            _shown = null;
            _sentAt = Clock();
            sdk.Clear();
            return;
        }
        var rate = now.Rate > 0 ? now.Rate : 1;
        var clock = new DateTimeOffset(Clock(), TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0;
        var start = clock - Math.Max(0, now.Position) / rate;
        // The same song at the same place (to 3 s) is already there. After a minute it's sent again: a Discord that was
        // restarted meanwhile has forgotten it.
        var signature = string.Create(CultureInfo.InvariantCulture, $"{now.Track.Id}|{now.Track.DisplayTitle}|{Math.Round(start / 3)}");
        if (signature == _shown && Clock() - _sentAt < TimeSpan.FromSeconds(55))
        {
            _dueAt = _sentAt + TimeSpan.FromSeconds(60);
            return;
        }
        var song = new DiscordSong(now.Track.DisplayTitle, now.Track.ArtistLine, now.Track.Album?.Title,
            now.Track.Artwork?.Url(544)?.AbsoluteUri, WebLinks.OfPlaying(now.Track)?.AbsoluteUri,
            start, now.Duration is > 0 and var length ? start + length / rate : null);
        _shown = signature;
        _sentAt = Clock();
        _sending = true;
        sdk.Show(song, why =>
        {
            if (!ReferenceEquals(sdk, _sdk)) return;
            _sending = false;
            var reached = why is null;
            // No Discord app yet, or it closed: again in a while. The SDK connects by itself once it's there.
            if (!reached) _shown = null;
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
