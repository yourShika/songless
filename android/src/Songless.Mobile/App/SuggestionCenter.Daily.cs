using System.Globalization;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Your Mix: made once a day from what is known here (the plays, the likes, the Songless playlists) and at most six
/// radios asked one after another. A mix another device made today is shown instead. Nothing is made while
/// <see cref="OwnLoads"/> holds it back, unless its page is opened; what is there stays.</summary>
public sealed partial class SuggestionCenter
{
    private const string DailyPrefix = "daily:";
    private const string YearPrefix = "yearMix:";

    private readonly SharedCollection<DailyMixRecord> _daily;
    private DispatcherTimer? _day;
    private bool _tooLittle;
    /// <summary>The day nothing new could be had, and how often that was.</summary>
    private (string Day, int Times) _withoutNew;
    /// <summary>Today's mix, which couldn't be kept yet.</summary>
    private (string Day, DailyMixRecord Mix)? _unkept;
    /// <summary>Today's mix is made once more after a change of the Main Service.</summary>
    private readonly DailyMixAgain _again = new();

    /// <summary>A new mix is here, or it is known why there is none yet.</summary>
    public event Action? DailyChanged;

    /// <param name="Day">As <see cref="DailyMix.Day"/>.</param>
    /// <param name="Fresh">The ids of the songs new to the listener.</param>
    public sealed record DayMix(string Day, IReadOnlyList<Track> Tracks, IReadOnlySet<string> Fresh)
    {
        /// <summary>Set for the mix of a year (<see cref="OfYear"/>).</summary>
        public int? Year { get; init; }
        public string Title => Year is { } year ? L.F("Your %@ Mix", year.ToString(CultureInfo.InvariantCulture)) : L.T("Your Mix");
        public bool IsToday => Day == DailyMix.Day(DateTimeOffset.Now);
        public PlaybackContext Context => new(PlaybackContextKind.Other, Title, Year is null ? DailyPrefix + Day : YearPrefix + Day);
        public bool IsNew(Track track) => Fresh.Contains(track.Id);
    }

    private static bool IsYourMix(string context) => context.StartsWith(DailyPrefix, StringComparison.Ordinal);

    /// <summary>Today's mix, or the last one while there is none yet (offline, or it is still being made).</summary>
    public DayMix? Mix => Latest(null);

    private DayMix? Latest(string? but) => _daily.All.Where(d => d.Key != but && d.Value.Tracks.Count > 0 && DayText.Number(d.Key) is not null)
        .OrderByDescending(d => d.Key, StringComparer.Ordinal).Select(d => new DayMix(d.Key, d.Value.Tracks, d.Value.Fresh.ToHashSet(StringComparer.Ordinal))).FirstOrDefault();

    /// <summary>Too little was heard or liked so far to make one.</summary>
    public bool KnowsTooLittle => _tooLittle && _daily.Count == 0;
    public bool IsMakingMix { get; private set; }

    /// <summary>The start is done: the mix and the day's releases, then a look every quarter of an hour whether a new day has
    /// begun.</summary>
    public async void StartDay()
    {
        if (_day is not null) return;
        _day = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _ = LookAtYearMixAsync();
        // First the page, the pictures and the playlists.
        await Task.Delay(TimeSpan.FromSeconds(M.IsDemo ? 0.3 : 12));
        NewDay();
        _day.Tick += (_, _) => NewDay();
        _day.Start();
        M.OwnLoads.Resumed += NewDay;
        M.OwnLoads.Changed += () => DailyChanged?.Invoke(); // why there is none yet
    }

    /// <summary>Does what is left to do today, while Songless is on screen or plays: Android lets nothing finish otherwise.</summary>
    public void NewDay()
    {
        if (_day is null || !(Platform.Current.IsInForeground || M.Player.IsPlaying)) return;
        _ = LookAtYearMixAsync();
        _ = MakeMixAsync();
        _ = LookForReleasesAsync();
    }

    /// <summary>The listener opened Your Mix: today's is made now, also on mobile data and with Battery Saver on.</summary>
    public void OpenedMix()
    {
        if (_day is not null) _ = MakeMixAsync(byHand: true);
    }

    private bool MayMakeMix(bool byHand) => byHand ? M.OwnLoads.MayLoadByHand : M.OwnLoads.MayLoad;

    /// <summary>The Main Service or Only This Service changed.</summary>
    public void MainServiceChanged()
    {
        LookAtMix();
        SettingsChanged();
    }

    /// <summary>Another Main Service is in effect: today's mix is made once more when it has songs that isn't showing. The
    /// old one stays until then.</summary>
    private void LookAtMix()
    {
        var (day, main) = (DailyMix.Day(DateTimeOffset.Now), M.MainService);
        if (_unkept is { } made && made.Mix.Tracks.Any(t => !main.Shows(t.Provider))) _unkept = null;
        _again.Changed(main, day, _daily.ChangedAt(day), _daily.Get(day)?.Tracks ?? []);
    }

    /// <summary>Today's mix is there, and stays.</summary>
    private bool HasMix(string day) => _daily.Contains(day) && !_again.IsWanted(day, _daily.ChangedAt(day));

    private async Task MakeMixAsync(bool byHand = false)
    {
        var day = DailyMix.Day(DateTimeOffset.Now);
        if (IsMakingMix || !Settings.DailyMix || HasMix(day) || M.Private.IsOn) return;
        if (_unkept is { } made && made.Day == day && Keep(day, made.Mix, M.MainService)) return;
        if (!MayMakeMix(byHand)) return;
        IsMakingMix = true;
        DailyChanged?.Invoke();
        var main = M.MainService;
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
            HashSet<ProviderId> radioServices = [.. M.BrowseProviders(ProviderCapabilities.Radio).Select(p => p.Id).Where(services.Contains)];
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
                if (M.Provider(seed.Provider) is not { } provider || (seed.Provider == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused)) continue;
                if (radios.Count > 0) await Task.Delay(M.IsDemo ? 10 : Random.Shared.Next(1500, 4000));
                // Another device was quicker, or a service this mix is made of was hidden meanwhile: no further one is asked.
                if (HasMix(day) || (M.MainService is var chosen && chosen != main && services.Any(s => !chosen.Shows(s)))) return;
                // A Private Session began meanwhile, or Wi-Fi went: no further one is asked.
                if (!MayMakeMix(byHand))
                {
                    if (radios.Count == 0) return;
                    break;
                }
                try { radios.Add(await provider.RadioAsync(seed)); }
                catch (Exception e) when (e is not OperationCanceledException) { Log.Error("your mix: no radio from " + seed.Provider.RawValue(), e); }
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
            Log.Error("your mix", e);
        }
        finally
        {
            IsMakingMix = false;
            DailyChanged?.Invoke();
            // Another service was chosen meanwhile.
            if (M.MainService != main)
            {
                LookAtMix();
                NewDay();
            }
        }
    }

    /// <summary>False: not now, a Private Session began with the last radio. The mix is kept in mind until that is over, so
    /// nobody is asked for it again.</summary>
    private bool Keep(string day, DailyMixRecord mix, MainService main)
    {
        var kept = _daily.Set(day, mix);
        _unkept = kept is SharedWrite.Paused ? (day, mix) : null;
        if (kept.IsDone()) _again.Made(main, day, _daily.ChangedAt(day));
        return kept.IsDone();
    }

    /// <summary>The plays, the newest likes and the Songless playlists.</summary>
    private async Task<DailyMix.Source> SourceAsync()
    {
        var plays = await M.CountedPlaysAsync();
        var liked = await M.KnownLikedSongsAsync(DailyMix.Day(DateTimeOffset.Now));
        var since = DateTimeOffset.Now.AddYears(-2);
        return new DailyMix.Source([.. plays.Where(p => p.At > since).Select(p => new DailyMix.Heard(p.Track, p.At))], liked, [.. OwnPlaylists.SelectMany(m => m.Tracks)]);
    }

    /// <summary>The Songless playlists the listener fills; what a smart playlist found is no choice of theirs.</summary>
    private IEnumerable<Mix> OwnPlaylists => M.Mixes.All.Where(m => !M.Mixes.FillsItself(m.Id));

    /// <summary>Plays Your Mix, from <paramref name="song"/> on when there is one.</summary>
    public void PlayMix(Track? song = null, bool shuffled = false)
    {
        if (Mix is not { } mix) { M.Show(L.T("There is no mix for today yet"), "music.note.list"); return; }
        PlayMix(mix, song, shuffled);
    }

    public void PlayMix(DayMix mix, Track? song = null, bool shuffled = false)
    {
        var at = song is null ? -1 : mix.Tracks.ToList().FindIndex(t => t.Id == song.Id);
        M.Play(mix.Tracks, mix.Context, at < 0 ? null : at, shuffled ? true : null);
    }

    /// <summary>Your Mix as a Songless playlist of its own, named after its day.</summary>
    public Mix KeepMix(DayMix mix)
    {
        var name = mix.Year is not null ? mix.Title : DateTime.TryParse(mix.Day, CultureInfo.InvariantCulture, out var day) ? $"{L.T("Your Mix")}, {day.ToString("M", L.Culture)}" : L.T("Your Mix");
        return M.Mixes.Create(name, [.. mix.Tracks.Select(t => t.Chosen())]);
    }

    // MARK: In words

    /// <summary>"40 songs, 13 of them new to you. With …", or why there is no mix.</summary>
    public string MixText
    {
        get
        {
            if (Mix is not { } mix)
                return !Settings.DailyMix ? L.T("Your Mix is switched off in Settings › Suggestions.")
                    : KnowsTooLittle && !IsMakingMix ? L.T("Play or like a few songs first. Then there is a mix of them here every day, with new ones in it.") : WaitText;
            var songs = L.F("%lld songs", mix.Tracks.Count);
            var fresh = mix.Tracks.Count(mix.IsNew);
            var text = fresh switch { 0 => songs + ".", 1 => L.F("%@, one of them new to you.", songs), _ => L.F("%@, %lld of them new to you.", songs, fresh) };
            var artists = mix.Tracks.Where(t => !mix.IsNew(t)).Select(t => t.Artists.FirstOrDefault()?.Name).OfType<string>().Distinct().Take(3).ToList();
            if (artists.Count == 3) text += " " + L.F("With %@, %@ and %@.", artists[0], artists[1], artists[2]);
            if (mix.IsToday) return text;
            if (Settings.DailyMix && !IsMakingMix && M.OwnLoads.Held == OwnLoads.Hold.Offline) return L.T("From another day. Today's comes when you're online.") + " " + text;
            // Switched off, there is no new one to wait for.
            return L.T("From another day.") + " " + (Settings.DailyMix ? WaitText + " " : "") + text;
        }
    }

    /// <summary>What today's mix waits for.</summary>
    private string WaitText => IsMakingMix ? L.T("Today's mix is being put together…") : L.T(M.OwnLoads.Held switch
    {
        OwnLoads.Hold.Private => "No mix is made while Private Session is on.",
        OwnLoads.Hold.Offline => "Today's mix comes when you're online.",
        OwnLoads.Hold.Metered => "Today's mix waits for a connection without a data limit. Open Your Mix to make it now.",
        OwnLoads.Hold.EnergySaver => "Today's mix waits while Battery Saver is on. Open Your Mix to make it now.",
        _ => "Today's mix comes in a moment.",
    });
}
