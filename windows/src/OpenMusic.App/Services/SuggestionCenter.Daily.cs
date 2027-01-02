using System.Globalization;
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
    private const string YearPrefix = "yearMix:";

    private SharedCollection<DailyMixRecord> _daily = null!;
    private DispatcherQueueTimer? _hour;
    private bool _makingMix;
    /// <summary>The day nothing new could be had, and how often that was.</summary>
    private (string Day, int Times) _withoutNew;
    private bool _tooLittle;
    /// <summary>Today's mix, which couldn't be kept yet.</summary>
    private (string Day, DailyMixRecord Mix)? _unkept;
    /// <summary>Today's mix is made once more after a change of the Main Service.</summary>
    private readonly DailyMixAgain _again = new();
    /// <summary>How many radios were asked for Your Mix since the start (for the self-test).</summary>
    internal int RadiosAsked { get; private set; }

    /// <summary>Your Mix changed: a new one is here, or it is known that there can't be one yet.</summary>
    public event Action? DailyChanged;

    /// <param name="Day">As <see cref="DailyMix.Day"/>.</param>
    /// <param name="Fresh">The ids of the songs new to the listener.</param>
    public sealed record DayMix(string Day, IReadOnlyList<Track> Tracks, IReadOnlySet<string> Fresh)
    {
        /// <summary>Set for the mix of a year (<see cref="OfYear"/>).</summary>
        public int? Year { get; init; }
        public string Title => Year is { } year ? Strings.F("Your {0} Mix", year.ToString(CultureInfo.InvariantCulture)) : Strings.T("Your Mix");
        public bool IsToday => Day == DailyMix.Day(DateTimeOffset.Now);
        public PlaybackContext Context => new(PlaybackContextKind.Other, Title, Year is null ? DailyPrefix + Day : YearPrefix + Day);
        public bool IsNew(Track track) => Fresh.Contains(track.Id);
    }

    private static bool IsYourMix(string context) => context.StartsWith(DailyPrefix, StringComparison.Ordinal);

    /// <summary>Today's mix, or the last one while there is none yet (offline, or it is still being made).</summary>
    public DayMix? Mix => Latest(null);

    private DayMix? Latest(string? but) => _daily.All.Where(d => d.Key != but && d.Value.Tracks.Count > 0 && DayText.Number(d.Key) is not null)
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
        _chosen = Chosen;
        _daily = S.SharedRecords.Get(SuggestionSpecs.Daily);
        _daily.Changed += _ => OnUI(() => DailyChanged?.Invoke());
        BlocksChanged += () => _ = LookAtYearMixAsync();
        StartFinds();
        StartRadar();
    }

    /// <summary>The window is there: the mix and the day's releases, then a look every quarter of an hour whether a new day
    /// has begun.</summary>
    public async Task StartDayAsync()
    {
        _ = LookAtYearMixAsync();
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
        _ = LookAtYearMixAsync();
        _ = MakeMixAsync();
        _ = LookForReleasesAsync();
    }

    /// <summary>The Main Service as it is saved, when it was looked at last: a backup may bring the same one.</summary>
    private (string, bool) _chosen;

    private (string, bool) Chosen => (S.Settings.Values.MainService, S.Settings.Values.OnlyMainService);

    /// <summary>The Main Service or Only This Service changed.</summary>
    public void MainServiceChanged()
    {
        if (_chosen != Chosen) LookAtMix();
        _chosen = Chosen;
        SettingsChanged();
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

    /// <summary>Another Main Service is in effect: today's mix is made once more when it has songs that isn't showing. The
    /// old one stays until then.</summary>
    private void LookAtMix()
    {
        var (day, main) = (DailyMix.Day(DateTimeOffset.Now), S.MainService);
        if (_unkept is { } made && made.Mix.Tracks.Any(t => !main.Shows(t.Provider))) _unkept = null;
        _again.Changed(main, day, _daily.ChangedAt(day), _daily.Get(day)?.Tracks ?? []);
    }

    /// <summary>Today's mix is there, and stays.</summary>
    private bool HasMix(string day) => _daily.Contains(day) && !_again.IsWanted(day, _daily.ChangedAt(day));

    private async Task MakeMixAsync(bool byHand = false)
    {
        var day = DailyMix.Day(DateTimeOffset.Now);
        if (_makingMix || !S.Settings.Values.DailyMix || HasMix(day)) return;
        if (S.IsPrivateNow) return;
        if (_unkept is { } made && made.Day == day && Keep(day, made.Mix, S.MainService)) return;
        if (!MayMakeMix(byHand)) return;
        _makingMix = true;
        DailyChanged?.Invoke();
        var main = S.MainService;
        try
        {
            using var quiet = YouTubeBotCheck.Background();
            var source = await SourceAsync();
            var playing = PlayingServices();
            HashSet<ProviderId> shown = [.. main.Shown(playing, id => id)];
            var yesterday = Latest(but: day)?.Tracks.Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal) ?? [];
            var now = DateTimeOffset.Now;
            var blocks = Blocks;
            var known = await Task.Run(() =>
            {
                var keys = source.Keys();
                keys.UnionWith(yesterday);
                return keys;
            });
            var (familiar, services) = await Task.Run(() => DailyMix.Familiar(source, day, now, shown, playing, yesterday, blocks, main.Main));
            HashSet<ProviderId> radioServices = [.. ServiceSets.Browse(ProviderCapabilities.Radio).Select(p => p.Id).Where(services.Contains)];
            _tooLittle = familiar.Count < DailyMix.Minimum;
            if (_tooLittle) return;
            if (_daily.Contains(day) && !services.IsSubsetOf(shown))
            {
                // Nothing at all is known of the service shown now: another one from the others would be no better.
                _again.Made(main, day, _daily.ChangedAt(day));
                return;
            }
            var radios = new List<IReadOnlyList<Track>>();
            foreach (var seed in DailyMix.Seeds(familiar, radioServices))
            {
                if (seed.Provider == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused) continue;
                if (radios.Count > 0) await Task.Delay(S.Mock is not null ? 10 : Random.Shared.Next(1500, 4000));
                // Another device was quicker, or a service this mix is made of was hidden meanwhile: no further one is asked.
                if (HasMix(day) || (S.MainService is var chosen && chosen != main && services.Any(s => !chosen.Shows(s)))) return;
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
            if (HasMix(day)) return; // another device was quicker
            if (DailyMix.Arrange(familiar, radios, known, day, services, Blocks) is not { } mix) return;
            if (mix.Fresh.Count == 0)
            {
                // Nothing new to be had: tried twice more in the next half hour, then the mix goes without.
                _withoutNew = _withoutNew.Day == day ? (day, _withoutNew.Times + 1) : (day, 1);
                if (_withoutNew.Times < 3) return;
            }
            if (Keep(day, new DailyMixRecord { Tracks = mix.Tracks, Fresh = mix.Fresh, At = Now }, main))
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
            // Another service was chosen meanwhile.
            if (S.MainService != main)
            {
                LookAtMix();
                NewDay();
            }
        }
    }

    private bool MayMakeMix(bool byHand) => byHand ? DownloadCenter.Shared.IsOnline && !S.IsPrivateNow : OwnAccord.MayLoad(NewDay);

    /// <summary>False: not now, a Private Session began with the last radio. The mix is kept in mind until that is over, so
    /// nobody is asked for it again.</summary>
    private bool Keep(string day, DailyMixRecord mix, MainService main)
    {
        var kept = _daily.Set(day, mix);
        _unkept = kept is SharedWrite.Paused ? (day, mix) : null;
        if (kept.IsDone()) _again.Made(main, day, _daily.ChangedAt(day));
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
        var name = mix.Year is not null ? mix.Title : DateTime.TryParse(mix.Day, System.Globalization.CultureInfo.InvariantCulture, out var day)
            ? $"{Strings.T("Your Mix")}, {day.ToString("M", System.Globalization.CultureInfo.CurrentCulture)}" : Strings.T("Your Mix");
        return S.Mixes.Create(name, [.. mix.Tracks.Select(t => t.Chosen())]);
    }
}
