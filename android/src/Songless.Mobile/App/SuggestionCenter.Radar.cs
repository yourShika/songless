using System.Globalization;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Release Radar: new albums and singles of the artists the listener hears and follows. At most
/// <see cref="ReleaseRadar.PerDay"/> artists a day, one at a time with a pause between them and only while
/// <see cref="OwnLoads"/> lets it; YouTube is left alone for the day once it asks for a check. Kept in release-radar.json,
/// on this phone only.</summary>
public sealed partial class SuggestionCenter
{
    private ReleaseRadar _radar = new();
    private JsonFileStore<ReleaseRadar.State>? _radarFile;
    private bool _looking;
    /// <summary>The first look since the start: what an earlier one left untold is told then.</summary>
    private bool _firstLook = true;
    /// <summary>Who is followed on the services today, and whether all of them said so.</summary>
    private (string Day, List<ReleaseRadar.Artist> Artists, bool IsWhole)? _followed;

    public event Action? RadarChanged;

    private void StartRadar()
    {
        if (!M.IsDemo)
        {
            _radarFile = new JsonFileStore<ReleaseRadar.State>(Path.Combine(Platform.Current.DataDirectory, "release-radar.json"),
                bytes => JsonSerializer.Deserialize(bytes, ReleaseRadar.Json.Default.State) ?? throw new JsonException("empty"));
            // Damaged: the artists are asked again, nothing of the listener's is lost with it.
            _radar = new ReleaseRadar(_radarFile.Load());
            if (_radarFile.Problem is { } problem) Log.Info($"release radar: {problem.Error}");
        }
        BlocksChanged += () => RadarChanged?.Invoke();
        M.SessionChanged += () => _followed = null;
    }

    /// <summary>What came out, newest first.</summary>
    public IReadOnlyList<ReleaseRadar.Release> Releases => Shown(_radar.Shown(Today, Blocks));

    /// <summary>Without the other services' with Only This Service.</summary>
    private List<ReleaseRadar.Release> Shown(IEnumerable<ReleaseRadar.Release> releases)
    {
        var main = M.MainService;
        return [.. releases.Where(r => main.Shows(r.Item.Provider))];
    }

    public static string Today => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task LookForReleasesAsync()
    {
        // Not in a Private Session either: what was found waits untold until it is over. The demo's releases are made up.
        if (_looking || !Settings.ReleaseRadar || M.Private.IsOn || M.IsDemo) return;
        TellReleases();
        if (_radar.IsDone(Today) || !M.OwnLoads.MayLoad) return;
        _looking = true;
        var found = 0;
        try
        {
            using var quiet = YouTubeBotCheck.Background();
            var artists = await ArtistsAsync();
            foreach (var artist in _radar.Due(artists, Today))
            {
                if (!Settings.ReleaseRadar || !M.OwnLoads.MayLoad || M.Provider(artist.Provider) is not { } provider) break;
                var day = Today;
                var youTube = artist.Provider == ProviderId.YouTubeMusic;
                if (youTube && YouTubeBotCheck.IsPaused) _radar.StopYouTube(day);
                // Stopped meanwhile, or the day's artists are done.
                if (!_radar.Due([artist], day).Contains(artist)) continue;
                try
                {
                    found += _radar.Learn(await provider.NewReleasesAsync(artist.Id), artist, day).Count;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (!Platform.Current.IsOnline) break;
                    Log.Error("release radar: " + artist.Provider.RawValue(), e);
                    _radar.Missed(artist, day);
                    if (youTube && (YouTubeBotCheck.IsBotCheck(e.Message) || e is YouTubeChangedException)) _radar.StopYouTube(day);
                }
                SaveRadar();
                if (found > 0) RadarChanged?.Invoke();
                await Task.Delay(TimeSpan.FromSeconds(20 + Random.Shared.Next(0, 15)));
            }
            if (Platform.Current.IsOnline && _followed?.Day == Today && _radar.Due(artists, Today).Count == 0)
            {
                _radar.Finish(Today);
                SaveRadar();
            }
            if (found > 0) Log.Info($"release radar: {found} new");
            TellReleases();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error("release radar", e);
        }
        finally
        {
            _looking = false;
        }
    }

    private void SaveRadar()
    {
        try
        {
            _radarFile?.Save(JsonSerializer.SerializeToUtf8Bytes(_radar.Save(), ReleaseRadar.Json.Default.State));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("release radar", e);
        }
    }

    /// <summary>The artists heard (in the imported histories too) and those followed on a service, asked for once a day.</summary>
    private async Task<List<ReleaseRadar.Artist>> ArtistsAsync()
    {
        var plays = await M.CountedPlaysAsync();
        if (_followed is not { } known || known.Day != Today)
        {
            var followed = new List<ReleaseRadar.Artist>();
            var (isWhole, asksLater) = (true, false);
            foreach (var service in M.LibraryProviders.ToList())
            {
                // YouTube asked for a check: left alone, also with this. The list isn't the day's then.
                if (service.Id == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused)
                {
                    (isWhole, asksLater) = (false, true);
                    continue;
                }
                try
                {
                    followed.AddRange(await M.FollowedAsync(service, Today));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    isWhole = false;
                    // It asked for the check just now.
                    asksLater |= service.Id == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused;
                    Log.Error("release radar: followed artists from " + service.Id.RawValue(), e);
                }
            }
            known = (Today, followed, isWhole);
            if (!asksLater) _followed = known;
        }
        var usable = PlayingServices();
        var blocks = Blocks;
        var main = M.MainService;
        var all = await Task.Run(() => ReleaseRadar.Artists(plays, known.Artists, DateTimeOffset.UtcNow, blocks));
        // Only This Service: as they are known there.
        var artists = main is { Only: true, Main: { } one }
            ? await Task.Run(() => ReleaseRadar.Artists([.. plays.Where(p => p.Track.Provider == one)], [.. known.Artists.Where(a => a.Provider == one)], DateTimeOffset.UtcNow, blocks))
            : all;
        // What is known of an artist stays while a service didn't say whether they're followed.
        if (known.IsWhole) _radar.ForgetOthers([.. all, .. artists]);
        var asked = main.Shown(usable, id => id);
        return [.. artists.Where(a => asked.Contains(a.Provider))];
    }

    /// <summary>Once a day at most, when the day's artists were all asked; what was found before Songless was closed, at the
    /// next start. On screen a toast says it, else a notification.</summary>
    private void TellReleases()
    {
        var first = _firstLook;
        _firstLook = false;
        if (M.Private.IsOn || !_radar.HasUntold) return;
        if (!Settings.ReleaseNotices)
        {
            _radar.KeepQuiet();
            SaveRadar();
            return;
        }
        if (!first && !_radar.IsDone(Today)) return;
        var found = Shown(_radar.Tell(Today, Blocks));
        SaveRadar();
        if (found.Count == 0) return;
        var what = $"{found[0].Item.DisplayTitle} · {found[0].Artist}";
        var text = found.Count == 1 ? what : L.F("%@ and more", what);
        var title = L.T("New from your artists");
        if (Platform.Current.IsInForeground) M.Show($"{title}: {text}", "sparkles", L.T("Show"), () => M.OpenFrom("radar"));
        else Platform.Current.Tell(title, text, "radar");
    }

    /// <summary>"14 Mar · Single · Queen": the day first, which a long name would push out of the card.</summary>
    public static string Line(ReleaseRadar.Release release)
    {
        var kind = release.Item is MediaItem.AlbumItem { Album.Kind: not AlbumKind.Album and var k } ? Parts.Kind(k) : null;
        var day = DateTime.TryParseExact(release.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? DayNames.Short(date) : null;
        return string.Join(" · ", new[] { day, kind, release.Artist }.Where(p => !string.IsNullOrEmpty(p)));
    }

    /// <summary>Demo: these came out in the last weeks.</summary>
    internal void SeedReleases(IEnumerable<Album> albums)
    {
        var day = 0;
        foreach (var album in albums.Where(a => a.Artists.Count > 0))
            _radar.Learn([new ArtistRelease(MediaItem.Of(album), DateTime.Now.AddDays(-(day += 3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))],
                new ReleaseRadar.Artist(album.Artists[0].Name, album.Provider, album.Id), Today);
        _radar.KeepQuiet();
    }
}
