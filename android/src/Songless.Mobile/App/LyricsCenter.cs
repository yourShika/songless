using System.Globalization;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Devices;

namespace Songless.Mobile.App;

/// <summary>Lyrics as they are shown: the lines at the times the listener set, and what stands below each.</summary>
public sealed record ShownLyrics(Lyrics Lyrics, IReadOnlyList<string?>? Below);

/// <summary>A song's lyrics the way the listener set them (LyricsTools.swift): what its service has or the version they
/// chose, moved earlier or later, with a translation below each line when there is one. Found ones are kept on the phone.</summary>
public sealed partial class LyricsCenter(AppModel model, string directory)
{
    /// <summary>As their source times them, by <see cref="Key"/>.</summary>
    private readonly Dictionary<string, Lyrics?> _known = [];
    /// <summary>What stands in for the answer (offline, nobody could be asked) while its song plays.</summary>
    private readonly Dictionary<string, StandIn> _standIns = [];
    /// <param name="IsOwn">For one of the listener's files, or what stands in for it.</param>
    /// <param name="IsOver">A Private Session ended since: it still shows, and is asked for again.</param>
    private sealed record StandIn(string Song, Lyrics? Lyrics, bool IsOwn, bool IsOver = false);
    /// <summary>How many Private Sessions ended.</summary>
    private int _ended;
    private readonly Dictionary<string, Task<Lyrics?>> _running = [];
    /// <summary>Set in a Private Session: gone with it.</summary>
    private readonly Dictionary<string, LyricsRecord> _unsaved = [];
    private SharedCollection<LyricsRecord>? _records;

    public LyricsLibrary Library { get; } = new(directory);
    /// <summary>The song whose lyrics are shown differently from now on.</summary>
    public event Action<string>? Changed;

    // MARK: What the listener set

    private SharedCollection<LyricsRecord> Records => _records ??= Watched();

    private SharedCollection<LyricsRecord> Watched()
    {
        var records = model.SharedRecords.Get(LyricsCollections.Lyrics);
        records.Changed += change => { foreach (var id in change.Ids) Changed?.Invoke(id); };
        model.SharedRecords.Get(LyricsCollections.Translations).Changed += change =>
        {
            foreach (var id in change.Ids)
                if (id.IndexOf(':') is > 0 and var colon) Changed?.Invoke(id[(colon + 1)..]);
        };
        // Coming back to the song asks again.
        model.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PlayerController.Current)) return;
            var now = model.Player.Current?.Id;
            foreach (var key in _standIns.Keys.Where(k => now is null || !k.StartsWith(now, StringComparison.Ordinal)).ToList()) _standIns.Remove(key);
        };
        model.PrivacyChanged += () =>
        {
            if (model.IsPrivateNow)
            {
                StopAsking();
                return;
            }
            _ended++;
            var ids = _unsaved.Keys.ToList();
            _unsaved.Clear();
            _made.Clear();
            foreach (var (key, held) in _standIns.Where(s => s.Value is { IsOwn: true, IsOver: false }).ToList())
            {
                _standIns[key] = held with { IsOver = true };
                ids.Add(held.Song);
            }
            foreach (var id in ids.Distinct()) Changed?.Invoke(id);
        };
        return records;
    }

    private LyricsRecord? Record(Track track) => model.IsPrivateNow && _unsaved.TryGetValue(track.Id, out var unsaved) ? unsaved : Records.Get(track.Id);

    public LyricsChoice? Choice(Track track) => LyricsChoice.Parse(Record(track)?.Choice);

    public int Offset(Track track) => LyricsOffset.Clamped(Record(track)?.OffsetMs ?? 0);

    /// <summary>Which lyrics belong to the song: the same key, the same lyrics.</summary>
    private string Key(Track track) => Choice(track) is { } choice ? $"{track.Id}|{choice.Text}" : IsForOnlyItsWords(track) ? track.Id + "|file" : track.Id;

    /// <summary>It stands in for one of the listener's files without a match on purpose: only the file's own lyrics count.</summary>
    private bool IsForOnlyItsWords(Track track) => !track.IsOwn && OwnShare.IsOwnOrFor(track) && model.Own.Links.HasOnlyItsWords(track.Chosen());

    /// <summary>One of the listener's files has another match: its lyrics are looked for anew.</summary>
    internal void MatchChanged(string id)
    {
        _known.Remove(id);
        _standIns.Remove(id);
        Changed?.Invoke(id);
        // What plays in its place.
        if (model.Player.Current is { IsOwn: false } now && SongKey.Of(now) == id) Changed?.Invoke(now.Id);
    }

    public void SetOffset(Track track, int milliseconds) =>
        Set(track, (Record(track) ?? new LyricsRecord()) with { OffsetMs = LyricsOffset.Clamped(milliseconds) is var ms and not 0 ? ms : null });

    /// <summary>"Sung now": the line shown at <paramref name="shown"/> starts where the song is.</summary>
    public void Sync(Track track, double shown, double now) => SetOffset(track, LyricsOffset.Synced(shown, Offset(track), now));

    /// <summary>Takes a version; null is what Songless finds. Another version has its own times, so the old move goes.</summary>
    public void Choose(Track track, LyricsChoice? choice, LrcLibClient.Record? record = null)
    {
        Forget(track);
        var lyrics = choice is { LrcLib: not null } && record is not null ? LrcLibClient.LyricsFrom(record) : null;
        if (lyrics is not null) _known[$"{track.Id}|{choice!.Text}"] = lyrics;
        if (Set(track, new LyricsRecord { Choice = choice?.Text }) && lyrics is not null) Keep(track, lyrics, choice!.Text);
    }

    private bool Set(Track track, LyricsRecord record)
    {
        if (model.IsPrivateNow)
        {
            _unsaved[track.Id] = record;
            Changed?.Invoke(track.Id);
            return true;
        }
        if (record.IsEmpty)
        {
            Records.Remove(track.Id);
            return true;
        }
        if (Records.Set(track.Id, record).IsDone()) return true;
        model.Show(L.T("This couldn't be saved: there are too many songs with their own lyrics settings."), "exclamationmark.triangle");
        return false;
    }

    // MARK: Finding them

    public bool Knows(Track track) => Choice(track) == LyricsChoice.Off || Key(track) is var key && (_known.ContainsKey(key) || _standIns.GetValueOrDefault(key) is { IsOver: false });

    /// <summary>It is known that the song has none; that nobody could be asked doesn't say so.</summary>
    public bool HasNone(Track track) => Choice(track) == LyricsChoice.Off || _known.TryGetValue(Key(track), out var known) && known is null;

    /// <summary>As their source times them; <see cref="Shown"/> has them as the listener wants them.</summary>
    public Lyrics? Cached(Track track) => Choice(track) == LyricsChoice.Off ? null : Key(track) is var key && _known.TryGetValue(key, out var known) ? known : _standIns.GetValueOrDefault(key)?.Lyrics;

    /// <summary>As their source times them. Throws when they couldn't be asked for.</summary>
    public async Task<Lyrics?> LoadAsync(Track track)
    {
        if (Knows(track)) return Cached(track);
        var key = Key(track);
        if (!_running.TryGetValue(key, out var task)) _running[key] = task = FindAsync(track, key);
        try { return await task; }
        finally { _running.Remove(key); }
    }

    private async Task<Lyrics?> FindAsync(Track track, string key)
    {
        var (renews, ended) = (!model.IsPrivateNow, _ended);
        Task<LyricsLookup.Answer> Found() => track.IsOwn ? FoundForOwnAsync(track, renews) : OwnShare.IsOwnOrFor(track) ? FoundForStandInAsync(track, renews) : LyricsLookup.FoundAsync(track.Id, Library, async () =>
        {
            if (model.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
            if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
            var lyrics = await provider.LyricsAsync(track);
            if (lyrics is not null) Keep(track, lyrics, null);
            return lyrics;
        }, renews);
        var held = false;
        var answer = Choice(track) is not { LrcLib: { } id } choice ? await Found() : await LyricsLookup.ChosenAsync(track.Id, choice.Text, Library, async () =>
        {
            if (await SongPacks.AskLyricsAsync(Packs, track.Id, choice.Text) is { } there) return Keep(track, there.Lyrics, choice.Text, there.At);
            // For one of the listener's files it isn't fetched in a Private Session; it is the next time after that.
            if (held = model.IsPrivateNow && OwnShare.IsOwnOrFor(track)) return null;
            if (await Client().GetAsync(id) is not { } record || LrcLibClient.LyricsFrom(record) is not { } lyrics) return null;
            Keep(track, lyrics, choice.Text);
            return lyrics;
        }, Found, renews);
        if (held) answer = answer with { IsStandIn = true };
        // A Private Session ended on the way.
        if (answer.IsStandIn && ended != _ended && OwnShare.IsOwnOrFor(track) && Key(track) == key) return await FindAsync(track, key);
        // What only stands in for the answer isn't remembered for long: coming back to the song asks again.
        if (answer.IsStandIn) _standIns[key] = new(track.Id, answer.Lyrics, OwnShare.IsOwnOrFor(track));
        else _known[key] = answer.Lyrics;
        if (_known.Count > 60) _known.Remove(_known.Keys.First());
        return answer.Lyrics;
    }

    /// <summary>A file's own lyrics go first (beside it, then the timed ones in it), then what the other devices, LRCLIB and the
    /// match have, and last the plain ones in the file. With Look Up Online off or in a Private Session nobody is asked, nor
    /// after Remove Match.</summary>
    private async Task<LyricsLookup.Answer> FoundForOwnAsync(Track track, bool renews)
    {
        var (timed, plain) = await model.Own.LyricsAsync(track);
        if (timed is not null) return new(timed);
        if (model.Own.Links.HasOnlyItsWords(track)) return new(plain);
        var asked = true;
        try
        {
            var found = await LyricsLookup.FoundAsync(track.Id, Library, async () =>
            {
                if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
                if (!(asked = model.Own.MayAskNow)) return null;
                Lyrics? lyrics;
                // By the time it ends it may be allowed again.
                var stop = Asks;
                try { lyrics = await model.Own.LyricsFromLrcLibAsync(track); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested || !model.Own.MayAskNow)
                {
                    asked = false;
                    return null;
                }
                if (lyrics is null && model.Own.MatchOf(track) is { } match && model.Provider(match.Provider) is { } provider && provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics))
                    (lyrics, asked) = await FromServiceAsync(provider, match);
                return lyrics is { Lines.Count: > 0 } ? Keep(track, lyrics, null) : null;
            }, renews);
            if (model.Own.Links.HasOnlyItsWords(track)) return new(plain); // the match was removed meanwhile
            if (asked || found.Lyrics is not null) return found.Lyrics is null ? new(plain) : found;
            // Nobody was asked: what is kept, of any age. That is no answer, and it is asked the next time.
            return new(await Library.StandInAsync(track.Id, renews) ?? plain, IsStandIn: true);
        }
        catch (Exception e) when (plain is not null && e is not OperationCanceledException)
        {
            return new(plain, IsStandIn: true);
        }
    }

    /// <summary>For a service's song that stands in for one of the listener's files: looked for as any song's, but as with the file
    /// no service is asked with Look Up Online off or in a Private Session, and after Remove Match only the file's own words
    /// count.</summary>
    private async Task<LyricsLookup.Answer> FoundForStandInAsync(Track track, bool renews)
    {
        var file = track.Chosen();
        if (!model.Own.Links.HasOnlyItsWords(file))
        {
            var asked = true;
            var found = await LyricsLookup.FoundAsync(track.Id, Library, async () =>
            {
                if (model.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
                if (!(asked = model.Own.LooksUp)) return null;
                if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
                (var lyrics, asked) = await FromServiceAsync(provider, track);
                return lyrics is null ? null : Keep(track, lyrics, null);
            }, renews);
            if ((asked || found.Lyrics is not null) && !model.Own.Links.HasOnlyItsWords(file)) return found;
            // Its service wasn't asked: what is kept of it, of any age.
            if (!model.Own.Links.HasOnlyItsWords(file) && await Library.StandInAsync(track.Id, renews) is { } kept) return new(kept, IsStandIn: true);
        }
        // Else as the file itself, whose lyrics the listener's other devices may have.
        var its = await FoundForOwnAsync(file, renews);
        return model.Own.Links.HasOnlyItsWords(file) ? its : its with { IsStandIn = true };
    }

    private CancellationTokenSource _asks = new();

    /// <summary>Until <see cref="StopAsking"/>.</summary>
    internal CancellationToken Asks
    {
        get
        {
            _ = Records; // from here on it hears of Private Sessions
            return _asks.Token;
        }
    }

    /// <summary>A Private Session began, or Look Up Online was turned off: what is still asked about the listener's files ends
    /// there. (One lookup can be several requests.)</summary>
    internal void StopAsking()
    {
        _asks.Cancel();
        _asks = new();
    }

    /// <returns>Asked: false when that isn't allowed, or wasn't any more on the way.</returns>
    private async Task<(Lyrics? Lyrics, bool Asked)> FromServiceAsync(IMusicProvider provider, Track song)
    {
        if (!model.Own.LooksUp) return (null, false);
        var stop = Asks;
        try { return (await provider.LyricsAsync(song, stop), true); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, false); }
    }

    /// <summary>They stay on the phone, unless the listener doesn't want that or listens privately.</summary>
    /// <param name="at">When they were found, when another device did.</param>
    private Lyrics Keep(Track track, Lyrics lyrics, string? choice, DateTimeOffset? at = null)
    {
        if (model.Settings.KeepLyrics && !model.IsPrivateNow && !model.IsDemo && lyrics.Lines.Count > 0) _ = Library.KeepAsync(track, lyrics, choice, at);
        return lyrics;
    }

    /// <summary>The listener's other devices are asked before a service is.</summary>
    internal PackExchange? Packs { get; set; }

    /// <summary>LRCLIB; the demo asks nobody.</summary>
    public LrcLibClient Client() => model.IsDemo ? new LrcLibClient(fetch: SampleLyrics.Fetch) : new LrcLibClient();

    /// <summary>"+0,3 s" with the app's decimal separator.</summary>
    public static string OffsetLabel(int ms) => L.F("%@ s", LyricsOffset.Text(ms, L.Culture.NumberFormat.NumberDecimalSeparator));
}

/// <summary>LRCLIB for the demo: three made-up versions with neutral lines.</summary>
internal static class SampleLyrics
{
    internal static Task<(int, byte[])> Fetch(HttpRequestMessage request, CancellationToken ct)
    {
        string Synced(int step) => string.Join("\\n", Enumerable.Range(0, 24).Select(i => i * step + 6)
            .Select((at, i) => string.Create(CultureInfo.InvariantCulture, $"[{at / 60:00}:{at % 60:00}.00]Test line number {i + 1}")));
        string[] versions =
        [
            $$"""{"id":101,"trackName":"Sample Song","artistName":"Sample Artist","albumName":"Sample Album","duration":214,"syncedLyrics":"{{Synced(7)}}"}""",
            $$"""{"id":102,"trackName":"Sample Song (Live)","artistName":"Sample Artist","albumName":"Live Sample","duration":251,"syncedLyrics":"{{Synced(9)}}"}""",
            """{"id":103,"trackName":"Sample Song","artistName":"Sample Artist","duration":213,"plainLyrics":"First test line\nSecond test line\nThird test line"}""",
        ];
        var body = int.TryParse(request.RequestUri!.Segments[^1], out var id) ? versions.ElementAtOrDefault(id - 101) : $"[{string.Join(',', versions)}]";
        return Task.FromResult((body is null ? 404 : 200, System.Text.Encoding.UTF8.GetBytes(body ?? "")));
    }
}
