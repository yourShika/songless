using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>The song that plays shows on the listener's Discord profile.</summary>
    public bool Discord { get; set; }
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
/// log what it would send.</summary>
public sealed class DiscordPresence
{
    private readonly AppModel _model;
    private readonly DiscordStatus _status;
    private readonly DispatcherTimer _timer;

    public DiscordPresence(AppModel model)
    {
        _model = model;
        var source = new LocalNowPlayingSource(model.Player);
        _status = new DiscordStatus(source, Log.Info) { IsPrivate = () => model.Private.IsOn };
        _status.ReachedChanged += () => Changed?.Invoke();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _status.Tick();
            // Nothing plays: nothing to wake the phone for.
            if (!_status.IsBusy) _timer!.Stop();
        });
        _timer.Stop();
        source.Changed += () => Soon();
        TitleNoise.EnabledChanged += () => Soon();
        model.Private.Changed += () => Soon(now: true);
        if (IsOn) Start();
    }

    public static bool IsAvailable => Platform.Current.HasDiscord;
    public bool IsOn => IsAvailable && _model.Settings.Discord;
    public event Action? Changed;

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
}
