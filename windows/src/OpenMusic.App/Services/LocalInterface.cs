using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.LocalApi;
using Microsoft.UI.Dispatching;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Stream Deck &amp; OBS: runs the local interface (<see cref="LocalServer"/>, docs/local-api.md) while it's
/// switched on and tells it what plays, and writes the text and cover files for OBS. Both are about this PC's own player,
/// and neither does anything while it's off. Everything here happens on the UI thread unless it says otherwise.
/// </summary>
public sealed class LocalInterface : ILocalHost
{
    /// <summary>A demo run in the real data folder has its own keys and files.</summary>
    private string SecretName => _services.IsDemo ? "local-api-demo" : "local-api";
    private const int CoverPixels = 640;
    /// <summary>While music plays the position is told again, so nobody's count drifts away.</summary>
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PortRetry = TimeSpan.FromSeconds(15);

    private readonly AppServices _services;
    private readonly AppSettings _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _allowed;
    private readonly DispatcherQueueTimer _beat;
    private readonly DispatcherQueueTimer _retry;
    private LocalServer? _server;
    private LocalTokens? _tokens;
    /// <summary>The port it runs on or failed on; 0 while off.</summary>
    private int _port;
    private bool _changing, _pending;

    public LocalInterface(AppServices services, DispatcherQueue dispatcher, bool allowed)
    {
        (_services, _settings, _dispatcher, _allowed) = (services, services.Settings, dispatcher, allowed);
        _beat = dispatcher.CreateTimer();
        _beat.Interval = Beat;
        _beat.Tick += (_, _) => Tell();
        _retry = dispatcher.CreateTimer();
        _retry.Interval = PortRetry;
        _retry.IsRepeating = false;
        _retry.Tick += (_, _) => TryAgain();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ClearFiles();
        if (!allowed) return;
        _settings.Changed += Update;
        services.Player.AddChangeHandler(_ => Changed());
        services.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.Volume) or nameof(PlayerController.SleepTimer)) Changed();
        };
        services.PlayerViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.IsLiked) or nameof(PlayerViewModel.CanLike) or nameof(PlayerViewModel.Palette)
                or nameof(PlayerViewModel.Artwork)) Changed();
        };
        services.Private.Changed += Changed;
        services.Sync.Changed += Changed; // a Private Session of a device this PC plays with
        TitleNoise.EnabledChanged += () => _dispatcher.TryEnqueue(Changed);
        Update();
    }

    // MARK: Server

    /// <summary>Switched on, off, failed, or the files can't be written (Settings shows it).</summary>
    public event Action? StatusChanged;

    public bool IsRunning => _server is not null;

    /// <summary>It's on but can't run: another program has the port.</summary>
    public bool PortTaken { get; private set; }

    public int Port => _server?.Port ?? _settings.Values.LocalInterfacePort;

    /// <summary>The keys, made the first time they're needed.</summary>
    public LocalTokens Tokens => _tokens ??= LocalTokens.Decode(_services.Secrets.Read(SecretName)) ?? NewTokens();

    /// <summary>Every link and program with the old ones stops working.</summary>
    public LocalTokens NewTokens()
    {
        _tokens = LocalTokens.Create();
        if (!_services.Secrets.Write(SecretName, _tokens.Encode())) Log.Error("local interface: couldn't save its tokens; they last until Songless quits");
        _server?.Replace(_tokens);
        return _tokens;
    }

    public string Link(string command) => $"http://127.0.0.1:{Port}/api/command/{command}{(command.Contains('?') ? '&' : '?')}token={Tokens.Control}";

    /// <summary>The overlay page with the choices made in Settings. The token stands after the #, which browsers don't send.</summary>
    public string OverlayLink()
    {
        var choices = string.Join('&', _settings.Values.Overlay.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return $"http://127.0.0.1:{Port}/overlay{(choices.Length > 0 ? "?" + choices : "")}#token={Tokens.View}";
    }

    public void TryAgain()
    {
        if (!PortTaken) return;
        _port = 0;
        Update();
    }

    /// <summary>Follows the settings: starts, stops or moves to another port, one step at a time.</summary>
    private async void Update()
    {
        UpdateFiles();
        if (_changing) return; // looked at again when that step is done
        _changing = true;
        try
        {
            while (true)
            {
                var wanted = _settings.Values.LocalInterface ? Math.Clamp(_settings.Values.LocalInterfacePort, 1024, 65535) : 0;
                if (wanted == _port) break;
                _port = wanted;
                _retry.Stop();
                PortTaken = false;
                if (_server is { } old)
                {
                    _server = null;
                    await old.DisposeAsync();
                    Log.Info("local interface: off");
                }
                if (wanted != 0) await StartAsync(wanted);
                StatusChanged?.Invoke();
            }
        }
        catch (Exception e)
        {
            Log.Error("local interface", e);
        }
        finally
        {
            _changing = false;
        }
        Changed();
    }

    private async Task StartAsync(int port)
    {
        try
        {
            var (tokens, status) = (Tokens, Status());
            _server = await Task.Run(() => LocalServer.StartAsync(this, tokens, status, port));
            Log.Info($"local interface: on, port {port}");
        }
        catch (Exception e)
        {
            // Another program has the port (or Windows keeps it): Settings says so; asked again now and then.
            PortTaken = true;
            Log.Info($"local interface: port {port} can't be used ({e.GetType().Name})");
            _retry.Start();
        }
    }

    // MARK: What plays

    private bool IsWanted => _server is not null || _settings.Values.ObsFiles;

    /// <summary>A Private Session of a device this PC plays in sync with began or ended.</summary>
    public void PrivacyChanged() => Changed();

    /// <summary>Something changed: told once the rest of the same change is in (a new song changes several things).</summary>
    private void Changed()
    {
        if (_pending || !IsWanted) return;
        _pending = _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _pending = false;
            Tell();
            WriteFiles();
        });
    }

    private void Tell()
    {
        if (_server is { } server && _services.Player.IsPlaying) _beat.Start();
        else _beat.Stop();
        _server?.Publish(Status());
    }

    private LocalStatus Status()
    {
        var player = _services.Player;
        var vm = _services.PlayerViewModel;
        var current = player.Current;
        var length = player.Duration ?? current?.Duration;
        var accent = vm.Palette.Accent;
        return new LocalStatus
        {
            State = current is null ? "stopped" : !player.IsPlaying ? "paused" : player.State == PlaybackState.Playing ? "playing" : "loading",
            Private = _services.Private.IsOn,
            PrivateElsewhere = _services.IsPrivateNow && !_services.Private.IsOn,
            Track = current is null ? null : LocalTrack.From(current, length, vm.Artwork),
            Position = current is null ? 0 : Math.Round(player.CurrentTime, 2),
            Duration = current is null ? null : length,
            At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Rate = player.Rate,
            Volume = (int)Math.Round(player.Volume * 100),
            Muted = player.Volume <= 0.001,
            Liked = current is not null && vm.CanLike ? vm.IsLiked : null,
            Shuffle = player.ShuffleMode switch { ShuffleMode.Off => "off", ShuffleMode.Discover => "discover", _ => "on" },
            Repeat = player.RepeatMode switch { RepeatMode.One => "one", RepeatMode.All => "all", _ => "off" },
            Flow = _settings.Values.Flow.Flow,
            Sleep = player.SleepTimer switch
            {
                { Kind: SleepTimerKind.EndOfTrack } => new LocalSleep(AtEnd: true),
                { Kind: SleepTimerKind.At, Deadline: { } deadline } => new LocalSleep(AtEnd: false, deadline.ToUnixTimeMilliseconds()),
                _ => null,
            },
            Color = current is null ? null : $"#{accent.R:x2}{accent.G:x2}{accent.B:x2}",
            Next = [.. player.UpNext.Take(5).Select(e => LocalTrack.From(e.Track))],
        };
    }

    // MARK: ILocalHost (from the server's threads)

    void ILocalHost.Log(string line) => Log.Info("local interface: " + line);

    public Task<bool> RunAsync(LocalCommand command) => OnUi(() => Task.FromResult(Run(command)));

    public Task<byte[]?> CoverAsync() => OnUi(CurrentCoverAsync);

    private Task<T> OnUi<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
        {
            try { done.SetResult(await work()); }
            catch (Exception e) { done.SetException(e); }
        })) done.SetException(new InvalidOperationException("quitting"));
        return done.Task;
    }

    private bool Run(LocalCommand command)
    {
        var player = _services.Player;
        var vm = _services.PlayerViewModel;
        switch (command)
        {
            case LocalCommand.SeekTo { Seconds: var seconds }:
                if (player.Current is null) return false;
                player.Seek(Math.Clamp(seconds, 0, Math.Max(0, (player.Duration ?? player.Current.Duration ?? double.MaxValue) - 1)));
                return true;
            case LocalCommand.SeekBy { Seconds: var seconds }:
                if (player.Current is null) return false;
                Transport.SeekByHere(seconds);
                return true;
            case LocalCommand.SetLiked { On: var on }:
                if (player.Current is null || !vm.CanLike) return false;
                if ((on ?? !vm.IsLiked) != vm.IsLiked) _ = vm.ToggleLike();
                return true;
            case LocalCommand.SetVolume { Level: var level }:
                Transport.VolumeHere = level;
                return true;
            case LocalCommand.VolumeBy { Change: var change }:
                Transport.VolumeHere += change;
                return true;
            case LocalCommand.Mute { On: var on }:
                if ((on ?? player.Volume > 0.001) != player.Volume <= 0.001) Transport.ToggleMuteHere();
                return true;
            case LocalCommand.Link { Command: var link }:
                if (player.Current is null && link is SonglessCommand.Control or SonglessCommand.Radio) return false;
                if (link is SonglessCommand.Like && (player.Current is null || !vm.CanLike)) return false;
                if (App.MainWindow is not { } window) return false;
                // Playing something leaves the window where it is; only what is there to be looked at brings it up.
                if (link is not (SonglessCommand.Open or SonglessCommand.Search))
                {
                    window.Shell.RunCommand(link);
                    return true;
                }
                window.BringToFront();
                window.Shell.OnceOpened(() => window.Shell.RunCommand(link));
                return true;
            default:
                return false;
        }
    }

    // MARK: Cover

    private (Uri Url, Task<byte[]?> Png)? _cover;

    private Task<byte[]?> CurrentCoverAsync()
    {
        if (_services.Player.Current is not { } track || (track.Artwork?.Url(CoverPixels) ?? _services.PlayerViewModel.Artwork) is not { } url)
            return Task.FromResult<byte[]?>(null);
        if (_cover is { } known && known.Url == url && !(known.Png.IsCompleted && known.Png.Result is null)) return known.Png;
        var png = PngAsync(url);
        _cover = (url, png);
        return png;
    }

    private static async Task<byte[]?> PngAsync(Uri url)
    {
        try
        {
            var pixels = MockArtwork.IsMock(url) ? await ArtworkLoader.RenderBgraAsync(url, CoverPixels) : await ArtworkLoader.Shared.PixelsAsync(url, CoverPixels);
            if (pixels is null) return null;
            return await Task.Run(async () =>
            {
                using var stream = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, CoverPixels, CoverPixels, 96, 96, pixels);
                await encoder.FlushAsync();
                var data = new byte[stream.Size];
                stream.Seek(0);
                await stream.ReadAsync(data.AsBuffer(), (uint)data.Length, InputStreamOptions.None);
                return data;
            });
        }
        catch (Exception e)
        {
            Log.Info($"local interface: no cover: {e.GetType().Name}");
            return null;
        }
    }

    // MARK: Files for OBS

    private ObsFiles? _files;
    /// <summary>What the files hold, so they're only written when it changes.</summary>
    private LocalTrack? _written;
    private bool _wroteOnce;
    private int _coverTurn;
    private Task _writing = Task.CompletedTask;

    /// <summary>The last write failed (a folder that's gone or read-only).</summary>
    public bool FilesFailed { get; private set; }

    public string FilesFolder => _settings.Values.ObsFolder is { Length: > 0 } chosen ? ObsFiles.FolderIn(chosen) : Path.Combine(AppPaths.Root, _services.IsDemo ? "obs-demo" : "obs");

    private void UpdateFiles()
    {
        var wanted = _allowed && _settings.Values.ObsFiles ? FilesFolder : null;
        if (_files?.Folder == wanted) return;
        if (_files is { } old) Write(old, old.Clear);
        _files = wanted is null ? null : new ObsFiles(wanted);
        _wroteOnce = false;
        FilesFailed = false;
    }

    private void WriteFiles()
    {
        if (_files is not { } files) return;
        var player = _services.Player;
        var show = player.Current is not null && !_services.IsPrivateNow && (player.IsPlaying || !_settings.Values.ObsFilesEmptyPaused);
        // Without the length, which often becomes known a moment later.
        var track = show ? LocalTrack.From(player.Current!, cover: _services.PlayerViewModel.Artwork) with { Duration = null } : null;
        if (_wroteOnce && track == _written) return;
        var newCover = !_wroteOnce || track?.Id != _written?.Id || track?.Cover != _written?.Cover;
        (_written, _wroteOnce) = (track, true);
        Write(files, () => files.WriteTexts(track));
        if (newCover) _ = WriteCoverAsync(files, track);
    }

    private async Task WriteCoverAsync(ObsFiles files, LocalTrack? track)
    {
        var turn = ++_coverTurn;
        for (var tries = 1; ; tries++)
        {
            var png = track is null ? null : await CurrentCoverAsync();
            // The next song, or this one's late cover, came while it loaded: that one is on the way.
            if (turn != _coverTurn || !ReferenceEquals(files, _files)) return;
            Write(files, () => files.WriteCover(png));
            if (png is not null || track?.Cover is null || tries == 3) return;
            await Task.Delay(Beat); // it couldn't be loaded right now
            if (turn != _coverTurn) return;
        }
    }

    /// <summary>In order, off the UI thread.</summary>
    private void Write(ObsFiles files, Action write) => _writing = _writing.ContinueWith(_ =>
    {
        var failed = false;
        try
        {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            failed = true;
            Log.Info($"obs files: couldn't write: {e.GetType().Name}");
        }
        _dispatcher.TryEnqueue(() =>
        {
            if (failed == FilesFailed || !ReferenceEquals(files, _files)) return;
            FilesFailed = failed;
            StatusChanged?.Invoke();
        });
    }, TaskScheduler.Default);

    /// <summary>Quitting: OBS shows no song that doesn't play any more.</summary>
    private void ClearFiles()
    {
        if (_files is not { } files) return;
        try
        {
            _writing.Wait(500);
            files.Clear();
        }
        catch (Exception)
        {
            // Too late to say so.
        }
    }
}
