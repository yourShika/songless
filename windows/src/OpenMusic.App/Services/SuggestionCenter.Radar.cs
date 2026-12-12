using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// Release Radar: new albums and singles of the artists the listener hears and follows. At most
/// <see cref="ReleaseRadar.PerDay"/> artists a day, one at a time with a pause between them; YouTube is left alone for the
/// day once it asks for a check. Kept in release-radar.json, on this device only.
/// </summary>
public sealed partial class SuggestionCenter
{
    private static readonly TimeSpan BetweenArtists = TimeSpan.FromSeconds(20);

    private ReleaseRadar _radar = new();
    private JsonFileStore<ReleaseRadar.State>? _radarFile;
    private bool _looking;
    /// <summary>The first look since the start: what an earlier one left untold is told then.</summary>
    private bool _firstLook = true;
    private (string Day, List<ReleaseRadar.Artist> Artists)? _followed;

    public event Action? RadarChanged;

    private void StartRadar()
    {
        if (!S.Options.IsDemo)
        {
            _radarFile = new JsonFileStore<ReleaseRadar.State>(Path.Combine(AppServices.DataDirectory, "release-radar.json"),
                bytes => JsonSerializer.Deserialize(bytes, ReleaseRadar.Json.Default.State) ?? throw new JsonException("empty"));
            // Damaged: the artists are asked again, nothing of the listener's is lost with it.
            _radar = new ReleaseRadar(_radarFile.Load());
            if (_radarFile.Problem is { } problem) Log.Info($"release radar: {problem.Error}");
        }
        BlocksChanged += () => RadarChanged?.Invoke();
    }

    /// <summary>What came out, newest first.</summary>
    public IReadOnlyList<ReleaseRadar.Release> Releases => _radar.Shown(Today, Blocks);

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task LookForReleasesAsync()
    {
        if (_looking || !S.Settings.Values.ReleaseRadar) return;
        TellReleases();
        if (!DownloadCenter.Shared.IsOnline || _radar.IsDone(Today)) return;
        _looking = true;
        var found = 0;
        try
        {
            using var quiet = YouTubeBotCheck.Background();
            var artists = await ArtistsAsync();
            foreach (var artist in _radar.Due(artists, Today))
            {
                if (GameMode.HoldsBack(NewDay)) break;
                if (!S.Settings.Values.ReleaseRadar || !DownloadCenter.Shared.IsOnline) break;
                var day = Today;
                var youTube = artist.Provider == ProviderId.YouTubeMusic;
                if (youTube && YouTubeBotCheck.IsPaused) _radar.StopYouTube(day);
                // Stopped meanwhile, or the day's artists are done.
                if (!_radar.Due([artist], day).Contains(artist)) continue;
                try
                {
                    found += _radar.Learn(await S.ProviderFor(artist.Provider).NewReleasesAsync(artist.Id), artist, day).Count;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (!DownloadCenter.Shared.IsOnline) break;
                    Log.Info($"release radar: {artist.Provider.RawValue()}: {Log.Redact(e.Message)}");
                    _radar.Missed(artist, day);
                    if (youTube && (YouTubeBotCheck.IsBotCheck(e.Message) || e is YouTubeChangedException)) _radar.StopYouTube(day);
                }
                SaveRadar();
                if (found > 0) RadarChanged?.Invoke();
                await Task.Delay(S.Mock is not null ? TimeSpan.Zero : BetweenArtists + TimeSpan.FromSeconds(Random.Shared.Next(0, 15)));
            }
            if (DownloadCenter.Shared.IsOnline && _radar.Due(artists, Today).Count == 0)
            {
                _radar.Finish(Today);
                SaveRadar();
            }
            if (found > 0) Log.Info($"release radar: {found} new");
            TellReleases();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"release radar: {e.GetType().Name}: {Log.Redact(e.Message)}");
        }
        finally
        {
            _looking = false;
        }
    }

#if DEBUG
    /// <summary>Self-test: these came out in the last weeks.</summary>
    internal void TestReleases(IEnumerable<Album> albums)
    {
        var day = 0;
        foreach (var album in albums)
            _radar.Learn([new ArtistRelease(Core.MediaItem.Of(album), DateTime.Now.AddDays(-(day += 3)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))],
                new ReleaseRadar.Artist(album.Artists[0].Name, album.Provider, album.Id), Today);
        RadarChanged?.Invoke();
    }
#endif

    private void SaveRadar()
    {
        try
        {
            _radarFile?.Save(JsonSerializer.SerializeToUtf8Bytes(_radar.Save(), ReleaseRadar.Json.Default.State));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"release radar: couldn't save: {e.Message}");
        }
    }

    /// <summary>The artists heard (in the imported histories too) and those followed on a service, asked for once a day.</summary>
    private async Task<List<ReleaseRadar.Artist>> ArtistsAsync()
    {
        var plays = S.PlayImports.IsEmpty ? [.. S.PlayLog.Plays] : (await S.PlayImports.JoinedAsync()).Plays;
        if (_followed is not { } known || known.Day != Today)
        {
            var followed = new List<ReleaseRadar.Artist>();
            foreach (var service in ServiceSets.Library)
            {
                try
                {
                    followed.AddRange(await ViewModels.LibraryViewModel.FollowedAsync(service, Today));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"release radar: no followed artists from {service.Id.RawValue()}: {Log.Redact(e.Message)}");
                }
            }
            _followed = known = (Today, followed);
        }
        var usable = PlayingServices();
        var blocks = Blocks;
        var artists = await Task.Run(() => ReleaseRadar.Artists(plays, known.Artists, DateTimeOffset.UtcNow, blocks));
        _radar.ForgetOthers(artists);
        return [.. artists.Where(a => usable.Contains(a.Provider))];
    }

    /// <summary>Once a day at most, when the day's artists were all asked; what was found before Songless was closed, at the
    /// next start. Never while a game runs.</summary>
    private void TellReleases()
    {
        if (_radar.HasUntold && !S.Settings.Values.ReleaseNotices)
        {
            _radar.KeepQuiet();
            SaveRadar();
        }
        if (_radar.HasUntold && !_firstLook && !_radar.IsDone(Today)) return;
        if (_radar.HasUntold && GameMode.HoldsBack(NewDay)) return;
        _firstLook = false;
        var found = _radar.Tell(Today, Blocks);
        if (found.Count == 0) return;
        SaveRadar();
        var first = found[0];
        var text = found.Count == 1 ? $"{first.Item.DisplayTitle} · {first.Artist}" : Strings.F("{0} and more", $"{first.Item.DisplayTitle} · {first.Artist}");
        SongNotifier.Current?.Tell(Strings.T("New from your artists"), text, "radar");
    }
}
