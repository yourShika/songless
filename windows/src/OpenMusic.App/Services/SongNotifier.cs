using OpenMusic.Core;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace OpenMusic.App.Services;

/// <summary>
/// A Windows notification with the new song (cover, title, artist) when the song changes while Songless is minimized or
/// in the tray (Settings › General › Song Notifications, on by default). Uses the Windows App SDK's AppNotification,
/// registered the first time one is shown. Registering an unpackaged app writes its notification sender to the
/// registry, so isolated, demo and snapshot runs never do it. If Windows refuses, notifications stay off for the run.
/// </summary>
internal sealed partial class SongNotifier
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly PlayerController _player;
    private readonly AppSettings _settings;
    private readonly Func<bool> _inBackground;
    private readonly bool _allowed;
    private bool? _registered;
    private string? _shownId;
    private int _generation;
    /// <summary>What the button of the last question does.</summary>
    private Action? _answer;

    public SongNotifier(PlayerController player, AppSettings settings, Func<bool> inBackground, bool allowed)
    {
        _player = player;
        _settings = settings;
        _inBackground = inBackground;
        _allowed = allowed;
        Current = this;
        player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.Track or PlayerChange.State) Changed();
        });
    }

    private void Changed()
    {
        if (_player.Current is not { } track || !_player.IsPlaying) return;
        if (track.Id == _shownId) return;
        _shownId = track.Id;
        if (!_settings.Values.SongNotifications || !_inBackground()) return;
        _ = ShowAsync(track, ++_generation);
    }

    private bool Register()
    {
        if (_registered is { } known) return known;
        if (!_allowed)
        {
            Log.Info("notifications: not in an isolated or demo run");
            return (_registered = false).Value;
        }
        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                Log.Info("notifications: not supported on this PC");
                return (_registered = false).Value;
            }
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += (_, args) => Invoked(args);
            manager.Register();
            _registered = true;
            Log.Info("notifications: registered");
        }
        catch (Exception e)
        {
            Log.Error($"notifications: couldn't register ({e.GetType().Name}: {e.Message})");
            _registered = false;
        }
        return _registered.Value;
    }

    /// <summary>A question with one button, while the window isn't in front (continuing the music after unlocking).</summary>
    public void Ask(string text, string button, Action run)
    {
        if (!Register()) return;
        try
        {
            _answer = run;
            var notification = new AppNotificationBuilder()
                .AddText(text)
                .AddButton(new AppNotificationButton(button).AddArgument("answer", "yes"))
                .MuteAudio()
                .BuildNotification();
            notification.Tag = "continue";
            notification.Group = "songless";
            notification.ExpiresOnReboot = true;
            notification.Expiration = DateTimeOffset.Now.AddMinutes(30);
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception e)
        {
            Log.Error($"notifications: couldn't ask ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>Something new, told once; a click opens <paramref name="page"/> (Release Radar, off until switched on).</summary>
    public void Tell(string title, string text, string page)
    {
        if (!Register()) return;
        try
        {
            var notification = new AppNotificationBuilder().AddText(title).AddText(text).AddArgument("open", page).MuteAudio().BuildNotification();
            notification.Tag = page;
            notification.Group = "songless";
            notification.Expiration = DateTimeOffset.Now.AddDays(1);
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception e)
        {
            Log.Error($"notifications: couldn't tell ({e.GetType().Name}: {e.Message})");
        }
    }

    private async Task ShowAsync(Track track, int generation)
    {
        if (!Register()) return;
        var cover = await CoverFileAsync(track);
        // Another song started while the cover loaded: this one is stale.
        if (generation != _generation) return;
        try
        {
            var builder = new AppNotificationBuilder()
                .AddText(track.DisplayTitle, new AppNotificationTextProperties().SetMaxLines(1))
                .AddText(track.ArtistLine.Length > 0 ? track.ArtistLine : track.Provider.DisplayName())
                .MuteAudio();
            if (cover is not null) builder.SetAppLogoOverride(cover, AppNotificationImageCrop.Default);
            if (track.Album?.Title is { Length: > 0 } album) builder.SetAttributionText(album);
            AddButtons(builder, track);
            var notification = builder.BuildNotification();
            // One at a time: the next song replaces this one in Notification Center.
            notification.Tag = "now-playing";
            notification.Group = "songless";
            notification.ExpiresOnReboot = true;
            notification.Expiration = DateTimeOffset.Now.AddHours(1);
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception e)
        {
            Log.Error($"notifications: couldn't show ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>The cover as a local file (notifications of unpackaged apps can't load web images), the newest 8 kept.</summary>
    private static async Task<Uri?> CoverFileAsync(Track track)
    {
        if (track.Artwork?.Url(256) is not { } url) return null;
        if (OpenMusic.Core.Library.OwnCover.IsOwn(url))
        {
            if (App.Services.Own.PictureOf(url) is not { } own) return null;
            if (own.File is { } drawn && File.Exists(drawn)) return new Uri(drawn);
            if (own.Web is not { } web) return null;
            url = web;
        }
        if (url.IsFile) return url;
        try
        {
            var folder = Path.Combine(AppPaths.Root, "cache", "notifications");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{OpenMusic.Core.Mock.SeededRandom.Fnv1a(url.AbsoluteUri):x16}.img");
            if (!File.Exists(path))
            {
                var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
                foreach (var old in new DirectoryInfo(folder).GetFiles("*.img").OrderByDescending(f => f.LastWriteTimeUtc).Skip(8)) old.Delete();
            }
            return new Uri(path);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
