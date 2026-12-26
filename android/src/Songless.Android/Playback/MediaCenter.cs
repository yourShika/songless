using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using AndroidPlayback = Android.Media.Session.PlaybackState;
using AndroidState = Android.Media.Session.PlaybackStateCode;
using CorePlayback = OpenMusic.Core.PlaybackState;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>What Android knows of the music: the media session (lock screen, quick settings, headset buttons, watches),
/// its notification, who may play right now (audio focus), and a service that keeps the app alive while a song plays.</summary>
public sealed class MediaCenter : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
{
    private const string Channel = "playback", LikeAction = "like";
    public const int NoticeId = 1;

    private readonly Context _context;
    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly MediaSession _session;
    private readonly AudioManager _audio;
    private readonly NotificationManager _notices;
    private readonly AudioFocusRequestClass _focus;
    private readonly Noisy _noisy;
    private readonly DispatcherTimer _rest;
    private Bitmap? _cover;
    private string? _coverFor;
    private readonly PowerManager.WakeLock _awake;
    private bool _focused, _resume, _listening;
    /// <summary>Android took the sound for a while (a call) and says when it is back, whether something played or not.</summary>
    private bool _away;
    private double _told;
    private DateTime _toldAt;

    public static MediaCenter? Current { get; private set; }

    /// <summary>Android refused the sound to Songless, or took it away (a call), and hasn't given it back since.</summary>
    public bool SoundTaken { get; private set; }

    /// <summary>What a call paused stays paused once it is over: a song another device sent, that plays on there.</summary>
    public void StayPaused()
    {
        _resume = false;
        if (!_player.IsPlaying) StateChanged();
    }

    /// <summary>The transition editor closed during a call: the music it paused plays once the call is over. False: no call.</summary>
    public bool PlayAfterCall()
    {
        if (!_away) return false;
        _resume = true;
        StateChanged();
        return true;
    }

    /// <summary>The media session, for Android Auto (<see cref="CarService"/>).</summary>
    public MediaSession.Token Token => _session.SessionToken;

    /// <summary>The cover of the song now, once it is loaded (for <see cref="HomeWidget"/>).</summary>
    public Bitmap? CoverNow => _player.Current is { } track && _coverFor == track.Id ? _cover : null;

    public MediaCenter(Context context, AppModel model)
    {
        Current = this;
        (_context, _model, _player) = (context, model, model.Player);
        _audio = (AudioManager)context.GetSystemService(Context.AudioService)!;
        _notices = (NotificationManager)context.GetSystemService(Context.NotificationService)!;
        _notices.CreateNotificationChannel(new NotificationChannel(Channel, L.T("Playback"), NotificationImportance.Low) { LockscreenVisibility = NotificationVisibility.Public });
        _session = new MediaSession(context, "Songless");
        _session.SetCallback(new Callback(this));
        _session.SetSessionActivity(OpenApp());
        // A headset's Play after a restart, with Songless not running, still reaches it (PlayTile.cs).
        var buttons = new ComponentName(context, Java.Lang.Class.FromType(typeof(MediaButtons)));
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) _session.SetMediaButtonBroadcastReceiver(buttons);
#pragma warning disable CA1422
        else _session.SetMediaButtonReceiver(PendingIntent.GetBroadcast(context, 0, new Intent(Intent.ActionMediaButton).SetComponent(buttons), PendingIntentFlags.Immutable));
#pragma warning restore CA1422
        _focus = new AudioFocusRequestClass.Builder(AudioFocus.Gain)!
            .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build()!)!
            .SetOnAudioFocusChangeListener(this)!.Build()!;
        _awake = ((PowerManager)context.GetSystemService(Context.PowerService)!).NewWakeLock(WakeLockFlags.Partial, "songless:spotify")!;
        _awake.SetReferenceCounted(false);
        _noisy = new Noisy(() =>
        {
            if (_player.IsPlaying && !IsElsewhere) _player.Pause();
            // Unplugged during a call: after it, silence instead of the loudspeaker.
            else _resume = false;
            // The transition editor is open: its preview stops, and the music it paused stays paused.
            _model.EditorPause.Paused();
            Listen(_player.IsPlaying);
        });
        // Paused for long: the service may go.
        _rest = new DispatcherTimer(TimeSpan.FromMinutes(10), DispatcherPriority.Background, (_, _) => Rest());
        _rest.Stop();
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.Current)) SongChanged();
            if (e.PropertyName is nameof(PlayerController.State) or nameof(PlayerController.IsPlaying) or nameof(PlayerController.Duration)) StateChanged();
            // A jump: Android counts on from the time it was told.
            if (e.PropertyName is nameof(PlayerController.CurrentTime) && _player.IsPlaying
                && Math.Abs(_player.ExactTime - _told - (DateTime.UtcNow - _toldAt).TotalSeconds) > 1.5) StateChanged();
        };
        // A cover that came only now, for the song still playing.
        ArtworkLoader.Came += url =>
        {
            if (_cover is not null || _player.Current is not { } track || ArtworkLoader.AddressOf(track.Artwork, 600) != url) return;
            _coverFor = null;
            SongChanged();
        };
        _model.LikeChanged += id => { if (id == _player.Current?.Id) StateChanged(); };
        // Lyrics on the Lock Screen: the sung line where the artist stands, the artist where the album does.
        _model.LiveLyrics.Changed += () =>
        {
            if (_player.Current is not { } track) return;
            Describe(track);
            Notify();
        };
        if (_player.Current is not null) SongChanged();
        else HomeWidget.Refresh(_context);
    }

    private PendingIntent OpenApp() => PendingIntent.GetActivity(_context, 0,
        new Intent(_context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;

    // MARK: The song

    private async void SongChanged()
    {
        if (_player.Current is not { } track)
        {
            _session.Active = false;
            PlaybackService.End(_context);
            _notices.Cancel(NoticeId);
            Listen(false);
            HomeWidget.Refresh(_context);
            return;
        }
        Describe(track);
        StateChanged();
        _ = _model.CheckLikedAsync(track);
        if (_coverFor == track.Id) return;
        var cover = await LoadCoverAsync(track);
        if (_player.Current?.Id != track.Id) return;
        (_cover, _coverFor) = (cover, track.Id);
        Describe(track);
        Notify();
    }

    private static async Task<Bitmap?> LoadCoverAsync(Track track)
    {
        try
        {
            if (ArtworkLoader.AddressOf(track.Artwork, 600) is not { } url || await ArtworkLoader.Shared.LoadAsync(url, 600, track.Artwork) is not { } picture) return null;
            using var bytes = new MemoryStream();
            picture.Save(bytes);
            return await BitmapFactory.DecodeByteArrayAsync(bytes.GetBuffer(), 0, (int)bytes.Length);
        }
        catch (Exception e)
        {
            Log.Error("cover for the notification", e);
            return null;
        }
    }

    private void Describe(Track track)
    {
        var about = new MediaMetadata.Builder()
            .PutString(MediaMetadata.MetadataKeyTitle, track.DisplayTitle)!
            .PutString(MediaMetadata.MetadataKeyArtist, _model.LiveLyrics.Line ?? track.ArtistLine)!
            .PutString(MediaMetadata.MetadataKeyAlbum, _model.LiveLyrics.Line is null ? track.Album?.Title : track.ArtistLine)!
            .PutLong(MediaMetadata.MetadataKeyDuration, (long)((_player.Duration ?? track.Duration ?? 0) * 1000))!;
        if (_coverFor == track.Id && _cover is not null) about.PutBitmap(MediaMetadata.MetadataKeyAlbumArt, _cover);
        _session.SetMetadata(about.Build());
    }

    // MARK: Playing or not

    private void StateChanged()
    {
        if (_player.Current is not { } track) return;
        var plays = _player.IsPlaying;
        var state = _player.State switch
        {
            CorePlayback.Loading or CorePlayback.Buffering when plays => AndroidState.Buffering,
            CorePlayback.Failed => AndroidState.Error,
            _ => plays ? AndroidState.Playing : AndroidState.Paused,
        };
        (_told, _toldAt) = (_player.ExactTime, DateTime.UtcNow);
        var builder = new AndroidPlayback.Builder()
            .SetActions(AndroidPlayback.ActionPlay | AndroidPlayback.ActionPause | AndroidPlayback.ActionPlayPause | AndroidPlayback.ActionSkipToNext
                | AndroidPlayback.ActionSkipToPrevious | AndroidPlayback.ActionSeekTo | AndroidPlayback.ActionStop
                | AndroidPlayback.ActionPlayFromMediaId | AndroidPlayback.ActionPlayFromSearch)!
            .SetState(state, (long)(_told * 1000), plays ? 1 : 0)!;
        if (_model.CanLike(track))
            builder.AddCustomAction(new AndroidPlayback.CustomAction.Builder(LikeAction, L.T("Like"), _model.IsLiked(track) ? Resource.Drawable.ic_heart_fill : Resource.Drawable.ic_heart).Build());
        _session.SetPlaybackState(builder.Build());
        _session.Active = true;
        Describe(track);
        Listen(plays);
        if (plays)
        {
            _rest.Stop();
            PlaybackService.Begin(_context);
        }
        // Paused by a call, it goes on afterwards: the service stays for a long call too, since Android may not let it start
        // again from the background.
        else if (PlaybackService.IsRunning && !_resume) _rest.Start();
        else _rest.Stop();
        Notify();
    }

    private void Rest()
    {
        _rest.Stop();
        if (!_player.IsPlaying && !_resume) PlaybackService.End(_context);
    }

    public Notification Notice()
    {
        var track = _player.Current;
        var plays = _player.IsPlaying;
        Notification.Action Act(int icon, string name, string action) => new Notification.Action.Builder(
            Android.Graphics.Drawables.Icon.CreateWithResource(_context, icon), name,
            PendingIntent.GetService(_context, action.GetHashCode(), new Intent(_context, typeof(PlaybackService)).SetAction(action), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)).Build()!;
        return new Notification.Builder(_context, Channel)
            .SetSmallIcon(Resource.Drawable.ic_notice)!
            .SetContentTitle(track?.DisplayTitle ?? "Songless")!
            .SetContentText(_model.LiveLyrics.Line ?? track?.ArtistLine)!
            .SetSubText(_model.LiveLyrics.Line is null ? null : track?.ArtistLine)!
            .SetLargeIcon(_coverFor == track?.Id ? _cover : null)!
            .SetContentIntent(OpenApp())!
            .SetOngoing(plays)!
            .SetShowWhen(false)!
            .SetVisibility(NotificationVisibility.Public)!
            .AddAction(Act(Resource.Drawable.ic_previous, L.T("Previous"), PlaybackService.Previous))!
            .AddAction(Act(plays ? Resource.Drawable.ic_pause : Resource.Drawable.ic_play, L.T(plays ? "Pause" : "Play"), PlaybackService.Toggle))!
            .AddAction(Act(Resource.Drawable.ic_next, L.T("Next"), PlaybackService.Next))!
            .SetStyle(new Notification.MediaStyle().SetMediaSession(_session.SessionToken)!.SetShowActionsInCompactView(0, 1, 2))!
            .Build()!;
    }

    private void Notify()
    {
        if (PlaybackService.IsRunning) _notices.Notify(NoticeId, Notice());
        HomeWidget.Refresh(_context);
    }

    public void Do(string? action)
    {
        switch (action)
        {
            case PlaybackService.Toggle: _player.TogglePlayPause(); break;
            case PlaybackService.Next: _player.Next(); break;
            case PlaybackService.Previous: _player.Previous(); break;
        }
    }

    // MARK: Focus

    /// <summary>The Spotify app plays this song, here or on another device. The sound is its own: asked for by Songless too,
    /// each would silence the other.</summary>
    private bool IsElsewhere => _model.SpotifyPlaysItself && _player.Current?.Provider == ProviderId.Spotify;

    /// <summary>Asks for the sound while a song plays, and hears of unplugged headphones.</summary>
    private void Listen(bool plays)
    {
        var elsewhere = IsElsewhere;
        // Nothing sounds here, and the song's end must still be seen with the screen off.
        // Held until a while past the song's end (a long mix too, not 15 minutes only); taken again with each state the
        // player tells, which sets the time anew (not reference counted).
        if (plays && elsewhere)
            _awake.Acquire((long)(Math.Max(15 * 60, (_player.Duration ?? 0) - _player.ExactTime + 10 * 60) * 1000));
        else if (_awake.IsHeld) _awake.Release();
        if (elsewhere && _focused)
        {
            _audio.AbandonAudioFocusRequest(_focus);
            (_focused, _away) = (false, false);
        }
        if (plays && !_focused && !elsewhere)
        {
            _focused = _audio.RequestAudioFocus(_focus) == AudioFocusRequest.Granted;
            SoundTaken = !_focused;
            _away = false;
            // Refused (a call is on): no sound over it.
            if (!_focused)
            {
                Log.Info("audio focus refused: paused");
                Dispatcher.UIThread.Post(() => { if (!_focused && _player.IsPlaying && !IsElsewhere) _player.Pause(); });
            }
        }
        // Played during the call too: nothing waits for its end any more.
        if (plays) (_resume, _away) = (false, false);
        // Headphones pulled out during a call still count: what was paused by the call stays paused. So does what the transition
        // editor paused.
        var hears = plays || _resume || _model.EditorPause.IsOwed;
        if (hears == _listening) return;
        _listening = hears;
        if (hears) _context.RegisterReceiver(_noisy, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
        else _context.UnregisterReceiver(_noisy);
    }

    public void OnAudioFocusChange(AudioFocus change)
    {
        if (IsElsewhere) return;
        switch (change)
        {
            // A call, a voice message: on again afterwards. (Short sounds: Android turns the music down itself.)
            // Set first: pausing tells the state at once, and that keeps the service and the headphone receiver for later.
            case AudioFocus.LossTransient:
                _away = true;
                _model.EditorPause.SoundTaken();
                if (!_player.IsPlaying) break;
                SoundTaken = true;
                _resume = true;
                _player.Pause();
                break;
            case AudioFocus.Loss:
                (_focused, _resume, _away) = (false, false, false);
                SoundTaken = true;
                _model.EditorPause.Paused();
                if (_player.IsPlaying) _player.Pause();
                else StateChanged();
                break;
            case AudioFocus.Gain:
                (SoundTaken, _away) = (false, false);
                if (!_resume) break;
                _resume = false;
                // While the transition is edited it stays quiet, and plays once the editor closes.
                _player.GoOn();
                break;
        }
    }

    private sealed class Noisy(Action unplugged) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == AudioManager.ActionAudioBecomingNoisy) unplugged();
        }
    }

    private sealed class Callback(MediaCenter center) : MediaSession.Callback
    {
        // A headset or the system's resume offer can start the app: the last queue back first, then it goes on.
        public override async void OnPlay()
        {
            await center._model.ReadyAsync();
            center._player.Resume();
        }
        public override void OnPause() => center._model.Pause();
        public override void OnStop() => center._model.Pause();
        public override void OnSkipToNext() => center._player.Next();
        public override void OnSkipToPrevious() => center._player.Previous();
        public override void OnSeekTo(long pos) => center._player.Seek(pos / 1000.0);
        public override void OnPlayFromMediaId(string? mediaId, Bundle? extras) => CarService.Play(center._model, mediaId);
        public override void OnPlayFromSearch(string? query, Bundle? extras) => CarService.PlaySearch(center._model, query);
        public override void OnCustomAction(string action, Bundle? extras)
        {
            if (action == LikeAction && center._player.Current is { } track) center._model.ToggleLike(track);
        }
    }
}

/// <summary>Keeps the app running while music plays and the screen is off or another app in front.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class PlaybackService : Service
{
    public const string Toggle = "toggle", Next = "next", Previous = "previous";

    public static bool IsRunning { get; private set; }
    /// <summary>Android has it running; between asking for it and that, it may not be stopped (Android ends the app).</summary>
    private static bool _up;
    private static bool _unwanted;

    public static void Begin(Context context)
    {
        _unwanted = false;
        if (IsRunning) return;
        try
        {
            context.StartForegroundService(new Intent(context, typeof(PlaybackService)));
            IsRunning = true;
        }
        catch (Exception e)
        {
            // Not allowed from the background: the song plays as long as Android lets the app live.
            Log.Error("playback service", e);
        }
    }

    public static void End(Context context)
    {
        if (!IsRunning) return;
        if (!_up) { _unwanted = true; return; }
        (IsRunning, _up) = (false, false);
        context.StopService(new Intent(context, typeof(PlaybackService)));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (MediaCenter.Current is not { } center)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        (IsRunning, _up) = (true, true);
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(MediaCenter.NoticeId, center.Notice(), ForegroundService.TypeMediaPlayback);
        else StartForeground(MediaCenter.NoticeId, center.Notice());
        center.Do(intent?.Action);
        if (_unwanted)
        {
            _unwanted = false;
            End(this);
        }
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        (IsRunning, _up) = (false, false);
        base.OnDestroy();
    }

    /// <summary>Swiped out of the recent apps: the music goes on while it plays, else everything ends.</summary>
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        if (!AppModel.Current.Player.IsPlaying) End(this);
        base.OnTaskRemoved(rootIntent);
    }
}
