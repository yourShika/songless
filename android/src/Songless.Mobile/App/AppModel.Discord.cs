using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>The song that plays shows on the listener's Discord profile.</summary>
    public bool Discord { get; set; }

    /// <summary>The line being sung shows under the title (<see cref="DiscordLyrics"/>); null: on.</summary>
    public bool? DiscordLyrics { get; set; }
}

public partial class Platform
{
    /// <summary>Discord's library is in this build.</summary>
    public virtual bool HasDiscord => false;

    /// <summary>What its license asks to be shown.</summary>
    public virtual string? DiscordNotices => null;

    /// <summary>The way to the Discord app on this phone.</summary>
    public virtual IDiscordStatus OpenDiscord() => throw new DllNotFoundException();
}

public sealed partial class AppModel
{
    public DiscordPresence Discord { get; private set; } = null!;
}

/// <summary>Settings › Discord: the song on the listener's Discord profile, through the Discord app on this phone and without
/// a sign-in. Off until it's turned on. What is sent and when: <see cref="DiscordStatus"/>. In the demo it only says in the
/// log what it would send. With synced lyrics the line being sung shows under the title; the song's lyrics are fetched once if
/// they aren't here yet.</summary>
public sealed class DiscordPresence
{
    private readonly AppModel _model;
    private readonly DiscordStatus _status;
    private readonly DispatcherTimer _timer;
    /// <summary>The songs whose lyrics were asked for in this run: each once.</summary>
    private readonly HashSet<string> _asked = [];

    public DiscordPresence(AppModel model)
    {
        _model = model;
        var source = new LocalNowPlayingSource(model.Player);
        _status = new DiscordStatus(source, Log.Info) { IsPrivate = () => model.IsPrivateNow, LyricsOf = LyricsOf, ShowsLyrics = () => ShowsLyrics, MatchOf = model.Own.MatchOf };
        _status.ReachedChanged += () => Changed?.Invoke();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _status.Tick();
            // Nothing plays: nothing to wake the phone for. (While a song shows it is busy, so its lines keep coming.)
            if (!_status.IsBusy) _timer!.Stop();
        });
        _timer.Stop();
        source.Changed += () => Soon();
        TitleNoise.EnabledChanged += () => Soon();
        model.PrivacyChanged += () => Soon(now: true);
        if (IsOn) Start();
    }

    public static bool IsAvailable => Platform.Current.HasDiscord;
    public bool IsOn => IsAvailable && _model.Settings.Discord;
    public event Action? Changed;

    /// <summary>Settings › Discord › Lyrics in the Status.</summary>
    public bool ShowsLyrics => _model.Settings.DiscordLyrics != false;

    public void ShowLyrics(bool on)
    {
        _model.Settings.DiscordLyrics = on;
        _model.Settings.Save();
        Soon();
    }

    public string Words => !IsOn ? L.T("Off") : _status.Reached switch
    {
        true => L.T("Connected to Discord. Your profile shows what Songless plays."),
        false => L.T("Can't reach Discord. Open the Discord app on this phone once; Songless keeps trying."),
        null => L.T("On. Your profile shows the next song you play."),
    };

    public void Turn(bool on)
    {
        _model.Settings.Discord = on;
        _model.Settings.Save();
        if (on) Start();
        else
        {
            _timer.Stop();
            _status.Stop();
        }
        Changed?.Invoke();
    }

    private void Start()
    {
        _status.Start(() => _model.IsDemo ? new DiscordLog(Log.Info) : Platform.Current.OpenDiscord());
        if (_status.IsRunning) _timer.Start();
    }

    private void Soon(bool now = false)
    {
        if (!_status.IsRunning) return;
        _status.Soon(now);
        _timer.Start();
    }

    /// <summary>The song's lyrics as the listener has them (none when they're turned off for it), as Lyrics on the Lock
    /// Screen reads them (<see cref="LiveLyrics"/>).</summary>
    private (Lyrics, double)? LyricsOf(Track track)
    {
        var lyrics = _model.Lyrics;
        if (lyrics.Cached(track) is { } found) return (found, lyrics.Offset(track) / 1000.0);
        if (!lyrics.Knows(track) && _asked.Add(track.Id)) _ = Fetch(track);
        return null;
    }

    private async Task Fetch(Track track)
    {
        try
        {
            await _model.Lyrics.LoadAsync(track);
        }
        catch (Exception e)
        {
            Log.Error("discord lyrics", e);
        }
    }
}
