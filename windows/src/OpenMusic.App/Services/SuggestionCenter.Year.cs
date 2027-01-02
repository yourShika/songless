using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The mix of the year: in December, the songs played most this year on every service (<see cref="YearMix"/>). Put
/// together here from the plays, once a day, without asking a service. iOS: SuggestionCenter+Year.swift.</summary>
public sealed partial class SuggestionCenter
{
    private DayMix? _ofYear;
    /// <summary>What <see cref="_ofYear"/> was made of.</summary>
    private (string Day, string Services, SuggestionBlocks Blocks)? _ofYearFrom;
    private bool _makingOfYear;

    private static DateTimeOffset YearNow => Pages.ShelvesPage.TestNow ?? DateTimeOffset.Now;

    /// <summary>This year's mix in December; null in the other months, and with too little heard.</summary>
    public DayMix? OfYear => _ofYear is { } mix && mix.Year == YearMix.Year(YearNow) ? mix : null;

    /// <summary>Makes the year's mix when a new day began, or other services or songs may be in it.</summary>
    internal async Task LookAtYearMixAsync()
    {
        if (_makingOfYear) return;
        if (YearMix.Year(YearNow) is not { } year)
        {
            // The new year began while the app is open: it leaves Home.
            if (_ofYear is null) return;
            (_ofYear, _ofYearFrom) = (null, null);
            DailyChanged?.Invoke();
            return;
        }
        HashSet<ProviderId> services = [.. S.MainService.Shown(PlayingServices(), id => id), ProviderId.Local];
        var from = (DailyMix.Day(YearNow), string.Join(',', services.Order()), Blocks);
        if (_ofYearFrom == from) return;
        _makingOfYear = true;
        var before = _ofYear;
        try
        {
            var plays = S.PlayImports.IsEmpty ? [.. S.PlayLog.Plays] : (await S.PlayImports.JoinedAsync()).Plays;
            var songs = await Task.Run(() => YearMix.Songs(plays, year, services, from.Blocks));
            _ofYear = songs.Count == 0 ? null : new DayMix(year.ToString(CultureInfo.InvariantCulture), songs, new HashSet<string>()) { Year = year };
            // Too little so far: looked at again in a quarter of an hour.
            _ofYearFrom = songs.Count == 0 ? null : from;
        }
        catch (Exception e)
        {
            Log.Error($"year mix: {e.GetType().Name}: {Log.Redact(e.Message)}");
        }
        finally
        {
            _makingOfYear = false;
        }
        if (before is not null || _ofYear is not null) DailyChanged?.Invoke();
    }

    /// <summary>The playlist kept of this year's mix before, also on another day.</summary>
    internal Mix? Kept(DayMix mix) => mix.Year is null ? null
        : S.Mixes.All.FirstOrDefault(p => p.Title == mix.Title && p.Tracks.FirstOrDefault()?.Id == mix.Tracks[0].Chosen().Id);

    /// <summary>"50 songs · Your most played songs of the year, from every service."</summary>
    internal static string YearText(DayMix mix) =>
        OpenMusic.App.ViewModels.Format.SongCount(mix.Tracks.Count) + " · " + Strings.T("Your most played songs of the year, from every service.");
}
