using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Discord Status: shows the song on the listener's Discord profile through Discord's Social SDK
/// (<see cref="DiscordSdk"/>) and the Discord app on this PC, without a sign-in and without Overtone. Off until it's turned
/// on. While it's on, <see cref="OvertoneClient"/> stays quiet, so a song never shows twice. What is sent and when:
/// <see cref="DiscordStatus"/>. Never in demo runs; with <c>--discord-log</c> one writes to the log what it would send.
/// With synced lyrics the line being sung shows under the title; the song's lyrics are fetched once if they aren't here yet.
/// </summary>
public sealed class DiscordPresence
{
    private readonly AppSettings _settings;
    private readonly DiscordStatus _status;
    private readonly DispatcherQueueTimer _timer;
    private readonly bool _allowed;
    private readonly bool _logOnly;
    private readonly LyricsService _lyrics;
    /// <summary>The songs whose lyrics were asked for in this run: each once.</summary>
    private readonly HashSet<string> _asked = [];

    public DiscordPresence(INowPlayingSource source, AppSettings settings, LyricsService lyrics, DispatcherQueue dispatcher, bool allowed, bool logOnly)
    {
        _settings = settings;
        _lyrics = lyrics;
        _logOnly = logOnly;
        _allowed = logOnly || allowed && DiscordSdk.IsAvailable;
        _status = new DiscordStatus(source, Log.Info) { LyricsOf = LyricsOf, ShowsLyrics = () => ShowsLyrics, MatchOf = track => App.Services.Own.MatchOf(track) };
        _status.ReachedChanged += () => StatusChanged?.Invoke();
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) => _status.Tick();
        source.Changed += () => dispatcher.TryEnqueue(() => _status.Soon());
        TitleNoise.EnabledChanged += () => dispatcher.TryEnqueue(() => _status.Soon());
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

    /// <summary>Settings › Discord Status › Lyrics in the Status.</summary>
    public bool ShowsLyrics
    {
        get => _settings.Values.DiscordLyrics != false;
        set
        {
            _settings.Values.DiscordLyrics = value;
            _settings.Save();
            _status.Soon();
        }
    }

    /// <summary>Private Session: no status while it's on.</summary>
    public Func<bool>? IsPrivate { get => _status.IsPrivate; set => _status.IsPrivate = value; }

    public void PrivacyChanged() => _status.Soon(now: true);

    public event Action? StatusChanged;

    public string StatusText =>
        !DiscordSdk.IsAvailable ? Strings.T("Discord isn't part of this build of Songless.")
        : !_allowed ? Strings.T("Off in demo runs.")
        : !Enabled ? Strings.T("Off")
        : _status.Reached switch
        {
            true => Strings.T("Connected to Discord. Your profile shows what Songless plays."),
            false => Strings.T("Can't reach Discord. Start the Discord app on this PC; Songless keeps trying."),
            null => Strings.T("On. Your profile shows the next song you play."),
        };

    public void Start()
    {
        if (!Enabled) return;
        _status.Start(() => _logOnly ? new DiscordLog(Log.Info) : new DiscordSdk());
        if (_status.IsRunning) _timer.Start();
    }

    private void Stop()
    {
        _timer.Stop();
        _status.Stop();
    }

    /// <summary>The song's lyrics as the listener has them (none when they're turned off for it), as Lyrics in Media Controls
    /// reads them (<see cref="LiveLyrics"/>).</summary>
    private (Lyrics, double)? LyricsOf(Track track)
    {
        if (_lyrics.Cached(track) is { } lyrics) return (lyrics, _lyrics.Offset(track) / 1000.0);
        if (_asked.Add(track.Id)) _ = Fetch(track);
        return null;
    }

    private async Task Fetch(Track track)
    {
        try
        {
            await _lyrics.LoadAsync(track);
        }
        catch (Exception e)
        {
            Log.Error($"discord lyrics: {e.GetType().Name}: {e.Message}");
        }
    }
}
