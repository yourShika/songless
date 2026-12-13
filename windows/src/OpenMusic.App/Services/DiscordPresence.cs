using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Discord Status: shows the song on the listener's Discord profile through Discord's Social SDK
/// (<see cref="DiscordSdk"/>) and the Discord app on this PC, without a sign-in and without Overtone. Off until it's turned
/// on. While it's on, <see cref="OvertoneClient"/> stays quiet, so a song never shows twice. As on the iPhone
/// (DiscordPresence.swift): nothing while paused or in a Private Session, and at most one update every 4 s (Discord takes
/// about five in 20 s). Never in demo runs; with <c>--discord-log</c> one writes to the log what it would send.
/// </summary>
public sealed class DiscordPresence
{
    private readonly INowPlayingSource _source;
    private readonly AppSettings _settings;
    private readonly DispatcherQueueTimer _timer;
    private readonly bool _allowed;
    private readonly bool _logOnly;
    private IDiscordStatus? _sdk;
    private bool? _reached;
    private string? _shown;
    private bool _sending;
    private DateTime _sentAt, _dueAt = DateTime.MaxValue;

    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(4);

    public DiscordPresence(INowPlayingSource source, AppSettings settings, DispatcherQueue dispatcher, bool allowed, bool logOnly)
    {
        _source = source;
        _settings = settings;
        _logOnly = logOnly;
        _allowed = logOnly || allowed && DiscordSdk.IsAvailable;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => Tick();
        _source.Changed += () => dispatcher.TryEnqueue(() => Soon());
        TitleNoise.EnabledChanged += () => dispatcher.TryEnqueue(() => Soon());
    }

    public bool Enabled
    {
        get => _allowed && _settings.Values.Discord;
        set
        {
            _settings.Values.Discord = value;
            _settings.Save();
            if (value) Start();
            else Stop();
            StatusChanged?.Invoke();
        }
    }

    /// <summary>Private Session: no status while it's on.</summary>
    public Func<bool>? IsPrivate { get; set; }

    public void PrivacyChanged() => Soon(now: true);

    public event Action? StatusChanged;

    public string StatusText =>
        !DiscordSdk.IsAvailable ? Strings.T("Discord isn't part of this build of Songless.")
        : !_allowed ? Strings.T("Off in demo runs.")
        : !Enabled ? Strings.T("Off")
        : _reached switch
        {
            true => Strings.T("Connected to Discord. Your profile shows what Songless plays."),
            false => Strings.T("Can't reach Discord. Start the Discord app on this PC; Songless keeps trying."),
            null => Strings.T("On. Your profile shows the next song you play."),
        };

    public void Start()
    {
        if (!Enabled || _sdk is not null) return;
        try
        {
            _sdk = _logOnly ? new LogOnly() : new DiscordSdk();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Error($"discord: the SDK doesn't load ({e.Message})");
            _reached = false;
            return;
        }
        Log.Info("discord: on");
        _timer.Start();
        Soon(now: true);
    }

    private void Stop()
    {
        if (_sdk is not { } sdk) return;
        _timer.Stop();
        _sdk = null;
        if (_shown is not null) sdk.Clear();
        // Let the last message out before the connection closes.
        sdk.Pump();
        sdk.Dispose();
        (_shown, _reached, _sending, _dueAt) = (null, null, false, DateTime.MaxValue);
        Log.Info("discord: off");
    }

    /// <summary>The status is written shortly: a skip through several songs sends only the last one.</summary>
    private void Soon(bool now = false)
    {
        if (_sdk is null) return;
        var due = DateTime.UtcNow + (now ? TimeSpan.Zero : TimeSpan.FromSeconds(1));
        var allowed = _sentAt + Pause;
        if (due < allowed) due = allowed;
        if (due < _dueAt) _dueAt = due;
    }

    private void Tick()
    {
        if (_sdk is null) return;
        _sdk.Pump();
        if (_sending || DateTime.UtcNow < _dueAt) return;
        _dueAt = DateTime.MaxValue;
        Send(_sdk);
    }

    private void Send(IDiscordStatus sdk)
    {
        if (IsPrivate?.Invoke() == true || _source.Current is not { IsPlaying: true } now)
        {
            if (_shown is null) return;
            _shown = null;
            _sentAt = DateTime.UtcNow;
            sdk.Clear();
            return;
        }
        var rate = now.Rate > 0 ? now.Rate : 1;
        var clock = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var start = clock - Math.Max(0, now.Position) / rate;
        // The same song at the same place (to 3 s) is already there. After a minute it's sent again: a Discord that was
        // restarted meanwhile has forgotten it.
        var signature = FormattableString.Invariant($"{now.Track.Id}|{now.Track.DisplayTitle}|{Math.Round(start / 3)}");
        if (signature == _shown && DateTime.UtcNow - _sentAt < TimeSpan.FromSeconds(55))
        {
            _dueAt = _sentAt + TimeSpan.FromSeconds(60);
            return;
        }
        var song = new DiscordSong(now.Track.DisplayTitle, now.Track.ArtistLine, now.Track.Album?.Title,
            now.Track.Artwork?.Url(544)?.AbsoluteUri, WebLinks.OfPlaying(now.Track)?.AbsoluteUri,
            start, now.Duration is > 0 and var length ? start + length / rate : null);
        _shown = signature;
        _sentAt = DateTime.UtcNow;
        _sending = true;
        sdk.Show(song, why =>
        {
            if (!ReferenceEquals(sdk, _sdk)) return;
            _sending = false;
            var reached = why is null;
            // No Discord app yet, or it closed: again in a while. The SDK connects by itself once it's there.
            if (!reached) _shown = null;
            var again = DateTime.UtcNow + TimeSpan.FromSeconds(reached ? 60 : 10);
            if (again < _dueAt) _dueAt = again;
            if (reached == _reached) return;
            _reached = reached;
            Log.Info(reached ? "discord: the status shows" : $"discord: not reached ({why})");
            StatusChanged?.Invoke();
        });
    }

    private sealed class LogOnly : IDiscordStatus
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
            Log.Info(FormattableString.Invariant($"discord: would show {song with { Start = Math.Round(song.Start), End = song.End is { } end ? Math.Round(end) : null }}"));
            _answer = () => done(null);
        }

        public void Clear() => Log.Info("discord: would clear");

        public void Dispose() => Log.Info("discord: would close");
    }
}
