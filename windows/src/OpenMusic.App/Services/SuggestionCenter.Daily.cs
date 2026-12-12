using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Your Mix: made once a day from what is known here (the plays, the likes, the Songless playlists) and at most six radios
/// asked one after another. A mix another device made today is shown instead. Nothing is made in a Private Session, offline
/// or while a game runs; what is there stays.
/// </summary>
public sealed partial class SuggestionCenter
{
    private const string DailyPrefix = "daily:";

    private SharedCollection<DailyMixRecord> _daily = null!;
    private DispatcherQueueTimer? _hour;
    private bool _makingMix;
    /// <summary>The day nothing new could be had, and how often that was.</summary>
    private (string Day, int Times) _withoutNew;
    private bool _tooLittle;

    /// <summary>Your Mix changed: a new one is here, or it is known that there can't be one yet.</summary>
    public event Action? DailyChanged;

    /// <param name="Day">As <see cref="DailyMix.Day"/>.</param>
    /// <param name="Fresh">The ids of the songs new to the listener.</param>
    public sealed record DayMix(string Day, IReadOnlyList<Track> Tracks, IReadOnlySet<string> Fresh)
    {
        public bool IsToday => Day == DailyMix.Day(DateTimeOffset.Now);
        public PlaybackContext Context => new(PlaybackContextKind.Other, Strings.T("Your Mix"), DailyPrefix + Day);
        public bool IsNew(Track track) => Fresh.Contains(track.Id);
    }

    private static bool IsYourMix(string context) => context.StartsWith(DailyPrefix, StringComparison.Ordinal);

    /// <summary>Today's mix, or the last one while there is none yet (offline, or it is still being made).</summary>
    public DayMix? Mix => _daily.All.Where(d => d.Value.Tracks.Count > 0 && DayText.Number(d.Key) is not null)
        .OrderByDescending(d => d.Key, StringComparer.Ordinal).Select(d => MixOf(d.Key, d.Value)).FirstOrDefault();

#if DEBUG
    /// <summary>Self-test: as on the first day, with nothing heard or liked yet.</summary>
    internal void TestFirstDay()
    {
        _tooLittle = true;
        _daily.Remove([.. _daily.All.Keys]);
    }
#endif

    private static DayMix MixOf(string day, DailyMixRecord record) => new(day, record.Tracks, record.Fresh.ToHashSet(StringComparer.Ordinal));

    /// <summary>Too little was heard or liked so far to make one.</summary>
    public bool KnowsTooLittle => _tooLittle && _daily.Count == 0;
    public bool IsMakingMix => _makingMix;

    partial void StartParts()
    {
        _daily = S.SharedRecords.Get(SuggestionSpecs.Daily);
        _daily.Changed += _ => OnUI(() => DailyChanged?.Invoke());
        StartFinds();
        StartRadar();
    }

    /// <summary>The window is there: the mix and the day's releases, then a look every quarter of an hour whether a new day
    /// has begun.</summary>
    public async Task StartDayAsync()
    {
        // First the page, the picture and the playlists; and another device may have made today's mix already.
        await Task.Delay(TimeSpan.FromSeconds(S.Mock is not null ? 1 : 12));
        for (var waited = 0; waited < 20 && S.Hub.IsPaired && !S.Hub.IsConnected; waited++) await Task.Delay(1000);
        NewDay();
        _hour = S.Dispatcher.CreateTimer();
        _hour.Interval = TimeSpan.FromMinutes(15);
        _hour.Tick += (_, _) => NewDay();
        _hour.Start();
        DownloadCenter.Shared.OnlineChanged += Resume;
        S.Private.Changed += Resume;

        // Online again, or the Private Session is over.
        void Resume()
        {
            if (DownloadCenter.Shared.IsOnline && !S.Private.IsOn) NewDay();
        }
    }

    private void NewDay()
    {
        _ = MakeMixAsync();
        _ = LookForReleasesAsync();
    }

    /// <summary>A switch in Settings changed, or a backup was restored.</summary>
    public void SettingsChanged()
    {
        DailyChanged?.Invoke();
        FindsChanged?.Invoke();
        RadarChanged?.Invoke();
        NewDay();
    }

    private async Task MakeMixAsync()
    {
        var day = DailyMix.Day(DateTimeOffset.Now);
        if (_makingMix || !S.Settings.Values.DailyMix || S.Private.IsOn || _daily.Contains(day) || !DownloadCenter.Shared.IsOnline) return;
        if (GameMode.HoldsBack(NewDay)) return;
        _makingMix = true;
        DailyChanged?.Invoke();
        try
        {
            using var quiet = YouTubeBotCheck.Background();
            var source = await SourceAsync();
            var services = PlayingServices();
            var yesterday = Mix?.Tracks.Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal) ?? [];
            var now = DateTimeOffset.Now;
            var blocks = Blocks;
            var (familiar, known) = await Task.Run(() =>
            {
                var keys = source.Keys();
                keys.UnionWith(yesterday);
                return (DailyMix.Familiar(source, day, now, services, yesterday, blocks), keys);
            });
            _tooLittle = familiar.Count < DailyMix.Minimum;
            if (_tooLittle) return;
            var radios = new List<IReadOnlyList<Track>>();
            foreach (var seed in DailyMix.Seeds(familiar, RadioServices()))
            {
                if (seed.Provider == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused) continue;
                if (radios.Count > 0) await Task.Delay(S.Mock is not null ? 10 : Random.Shared.Next(1500, 4000));
                try
                {
                    radios.Add(await S.ProviderFor(seed.Provider).RadioAsync(seed));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"your mix: no radio from {seed.Provider.RawValue()}: {Log.Redact(e.Message)}");
                }
            }
            if (S.Private.IsOn || _daily.Contains(day)) return; // another device was quicker
            if (DailyMix.Arrange(familiar, radios, known, day, services, Blocks) is not { } mix) return;
            if (mix.Fresh.Count == 0)
            {
                // Nothing new to be had: tried twice more in the next half hour, then the mix goes without.
                _withoutNew = _withoutNew.Day == day ? (day, _withoutNew.Times + 1) : (day, 1);
                if (_withoutNew.Times < 3) return;
            }
            _daily.Set(day, new DailyMixRecord { Tracks = mix.Tracks, Fresh = mix.Fresh, At = Now });
            Log.Info($"your mix: {mix.Tracks.Count} songs for {day}, {mix.Fresh.Count} of them new, from {radios.Count} radios");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"your mix: {e.GetType().Name}: {Log.Redact(e.Message)}");
        }
        finally
        {
            _makingMix = false;
            DailyChanged?.Invoke();
        }
    }

    /// <summary>The plays (imported ones too), the likes and the Songless playlists.</summary>
    private async Task<DailyMix.Source> SourceAsync()
    {
        var plays = S.PlayImports.IsEmpty ? [.. S.PlayLog.Plays] : (await S.PlayImports.JoinedAsync()).Plays;
        IReadOnlyList<Track> liked = [];
        try
        {
            if (ServiceSets.Library.Count > 0) liked = await LibraryViewModel.LikedSongsAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"your mix: no liked songs: {Log.Redact(e.Message)}");
        }
        var since = DateTimeOffset.Now.AddYears(-2);
        return new DailyMix.Source([.. plays.Where(p => p.At > since).Select(p => new DailyMix.Heard(p.Track, p.At))], liked, [.. S.Mixes.All.SelectMany(m => m.Tracks)]);
    }

    /// <summary>The services whose songs play here now.</summary>
    private HashSet<ProviderId> PlayingServices() => [.. S.Providers.Where(p => p.IsSignedIn || ServiceSets.WorksSignedOut(p.Id)).Select(p => p.Id)];

    private HashSet<ProviderId> RadioServices() =>
        [.. S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Radio) && (p.IsSignedIn || ServiceSets.WorksSignedOut(p.Id))).Select(p => p.Id)];

    /// <summary>Plays Your Mix; says so and returns false when there is none yet.</summary>
    public bool PlayMix(bool shuffled = false)
    {
        if (Mix is not { } mix) return false;
        S.Player.Play(mix.Tracks, shuffled: shuffled, context: mix.Context);
        return true;
    }

    /// <summary>Your Mix as a Songless playlist of its own, named after its day.</summary>
    public OpenMusic.Core.Library.Mix KeepMix(DayMix mix)
    {
        var name = DateTime.TryParse(mix.Day, System.Globalization.CultureInfo.InvariantCulture, out var day)
            ? $"{Strings.T("Your Mix")}, {day.ToString("M", System.Globalization.CultureInfo.CurrentCulture)}" : Strings.T("Your Mix");
        return S.Mixes.Create(name, mix.Tracks);
    }
}
