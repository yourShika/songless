using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Your Mix: made once a day from what is known here (the plays, the likes, the Songless playlists) and at most six radios
/// asked one after another. A mix another device made today is shown instead. Nothing is made while
/// <see cref="OwnAccord"/> holds it back (a Private Session, no or a metered connection, a game); what is there stays.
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
    /// <summary>Today's mix, which couldn't be kept yet.</summary>
    private (string Day, DailyMixRecord Mix)? _unkept;
    /// <summary>How many radios were asked for Your Mix since the start (for the self-test).</summary>
    internal int RadiosAsked { get; private set; }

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
    /// <summary>Self-test: the look every quarter of an hour, now.</summary>
    internal void TestNewDay() => NewDay();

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
        // Online again, or the Private Session (here, or of a device this PC plays in sync with) is over.
        OwnAccord.Resumed += NewDay;
        OwnAccord.Changed += () => DailyChanged?.Invoke(); // why there is none yet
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

    /// <summary>The listener opened Your Mix: today's is made now, also on a metered connection, with Energy Saver on and
    /// during a game.</summary>
    public void OpenedMix()
    {
        if (_hour is not null) _ = MakeMixAsync(byHand: true);
    }

    private async Task MakeMixAsync(bool byHand = false)
    {
        var day = DailyMix.Day(DateTimeOffset.Now);
        if (_makingMix || !S.Settings.Values.DailyMix || _daily.Contains(day)) return;
        if (S.IsPrivateNow) return;
        if (_unkept is { } made && made.Day == day && Keep(day, made.Mix)) return;
        if (!MayMakeMix(byHand)) return;
        _makingMix = true;
        DailyChanged?.Invoke();
        try
        {
            using var quiet = YouTubeBotCheck.Background();
            var source = await SourceAsync();
            var playing = PlayingServices();
            var main = S.MainService;
            HashSet<ProviderId> services = [.. main.Shown(playing, id => id)];
            HashSet<ProviderId> radioServices = [.. ServiceSets.Suggesting(ProviderCapabilities.Radio).Select(p => p.Id)];
            var yesterday = Mix?.Tracks.Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal) ?? [];
            var now = DateTimeOffset.Now;
            var blocks = Blocks;
            Task<List<Track>> FamiliarAsync(IReadOnlySet<ProviderId> from) => Task.Run(() => DailyMix.Familiar(source, day, now, from, yesterday, blocks, main.Main));
            var known = await Task.Run(() =>
            {
                var keys = source.Keys();
                keys.UnionWith(yesterday);
                return keys;
            });
            var familiar = await FamiliarAsync(services);
            // Too little is known of the one service that is shown: from all of them, rather than none.
            if (familiar.Count < DailyMix.Minimum && services.Count < playing.Count)
            {
                services = playing;
                familiar = await FamiliarAsync(services);
                radioServices = [.. ServiceSets.Browse(ProviderCapabilities.Radio).Select(p => p.Id)];
            }
            _tooLittle = familiar.Count < DailyMix.Minimum;
            if (_tooLittle) return;
            var radios = new List<IReadOnlyList<Track>>();
            foreach (var seed in DailyMix.Seeds(familiar, radioServices))
            {
                if (seed.Provider == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused) continue;
                if (radios.Count > 0) await Task.Delay(S.Mock is not null ? 10 : Random.Shared.Next(1500, 4000));
                // A Private Session began meanwhile, or the connection is metered now: no further one is asked.
                if (!MayMakeMix(byHand))
                {
                    if (radios.Count == 0) return;
                    break;
                }
                RadiosAsked++;
                try
                {
                    radios.Add(await S.ProviderFor(seed.Provider).RadioAsync(seed));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"your mix: no radio from {seed.Provider.RawValue()}: {Log.Redact(e.Message)}");
                }
            }
            if (_daily.Contains(day)) return; // another device was quicker
            if (DailyMix.Arrange(familiar, radios, known, day, services, Blocks) is not { } mix) return;
            if (mix.Fresh.Count == 0)
            {
                // Nothing new to be had: tried twice more in the next half hour, then the mix goes without.
                _withoutNew = _withoutNew.Day == day ? (day, _withoutNew.Times + 1) : (day, 1);
                if (_withoutNew.Times < 3) return;
            }
            if (Keep(day, new DailyMixRecord { Tracks = mix.Tracks, Fresh = mix.Fresh, At = Now }))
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

    private bool MayMakeMix(bool byHand) => byHand ? DownloadCenter.Shared.IsOnline && !S.IsPrivateNow : OwnAccord.MayLoad(NewDay);

    /// <summary>False: not now, a Private Session began with the last radio. The mix is kept in mind until that is over, so
    /// nobody is asked for it again.</summary>
    private bool Keep(string day, DailyMixRecord mix)
    {
        var kept = _daily.Set(day, mix);
        _unkept = kept is SharedWrite.Paused ? (day, mix) : null;
        return kept.IsDone();
    }

    /// <summary>The plays (imported ones too), the likes (all of them once Liked Songs was loaded, else the newest) and the
    /// Songless playlists.</summary>
    private async Task<DailyMix.Source> SourceAsync()
    {
        var plays = S.PlayImports.IsEmpty ? [.. S.PlayLog.Plays] : (await S.PlayImports.JoinedAsync()).Plays;
        var liked = await LibraryViewModel.KnownLikedSongsAsync(DailyMix.Day(DateTimeOffset.Now));
        var since = DateTimeOffset.Now.AddYears(-2);
        return new DailyMix.Source([.. plays.Where(p => p.At > since).Select(p => new DailyMix.Heard(p.Track, p.At))], liked, [.. OwnPlaylists.SelectMany(m => m.Tracks)]);
    }

    /// <summary>The services whose songs play here now.</summary>
    private HashSet<ProviderId> PlayingServices() => [.. S.Providers.Where(p => p.IsSignedIn || ServiceSets.WorksSignedOut(p.Id)).Select(p => p.Id)];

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
        return S.Mixes.Create(name, [.. mix.Tracks.Select(t => t.Chosen())]);
    }
}
