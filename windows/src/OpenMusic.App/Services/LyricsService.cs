using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>Lyrics as they are shown: the lines at the times the listener set, and what stands below each.</summary>
public sealed record ShownLyrics(Lyrics Lyrics, IReadOnlyList<string?>? Below);

/// <summary>
/// A song's lyrics the way the listener set them (iOS LyricsTools.swift, AppModel+Lyrics): what its provider has (synced
/// when the service or LRCLIB has them) or the version they chose, moved earlier or later, with a translation below each
/// line when there is one. Found lyrics are cached for the session and kept on this PC (<see cref="Library"/>). UI thread.
/// </summary>
public sealed class LyricsService
{
    private readonly PlayerController _player;
    private readonly SharedCollection<LyricsRecord> _records;
    private readonly SharedCollection<TranslationRecord> _translations;
    private readonly AppSettings _settings;
    private readonly PrivateSession _private;
    private readonly bool _sample;
    /// <summary>As their source times them, by <see cref="Key"/>.</summary>
    private readonly Dictionary<string, Lyrics?> _cache = [];
    /// <summary>Timings and versions set in a Private Session: gone with it.</summary>
    private readonly Dictionary<string, LyricsRecord> _unsaved = [];
    private string? _failed;

    public LyricsService(PlayerController player, SharedRecordStore records, AppSettings settings, PrivateSession session, string directory, bool sample)
    {
        _player = player;
        _records = records.Get(LyricsCollections.Lyrics);
        _translations = records.Get(LyricsCollections.Translations);
        _settings = settings;
        _private = session;
        IsPrivate = () => session.IsOn;
        _sample = sample;
        Library = new LyricsLibrary(directory);
        // Sample songs start without any.
        if (sample) _ = Library.ClearAsync();
        _records.Changed += change => { foreach (var id in change.Ids) Changed?.Invoke(id); };
        _translations.Changed += change =>
        {
            foreach (var id in change.Ids)
                if (id.IndexOf(':') is > 0 and var colon) Changed?.Invoke(id[(colon + 1)..]);
        };
        session.Changed += () =>
        {
            if (session.IsOn || _unsaved.Count == 0) return;
            var ids = _unsaved.Keys.ToList();
            _unsaved.Clear();
            foreach (var id in ids) Changed?.Invoke(id);
        };
    }

    /// <summary>The lyrics kept on this PC, for the search and for songs heard again.</summary>
    public LyricsLibrary Library { get; }

    /// <summary>Nothing is kept of what plays now: a Private Session here, or on a device that plays in sync.</summary>
    public Func<bool> IsPrivate { get; set; }

    /// <summary>The listener's other devices are asked before a service is.</summary>
    internal PackExchange? Packs { get; set; }

    /// <summary>A song's lyrics are shown differently from now on (its id), or everyone's (null: a setting).</summary>
    public event Action<string?>? Changed;

    /// <summary>A Private Session ended: what only stood in for an answer (<see cref="IsProvisional"/>) is worth asking for
    /// again.</summary>
    public event Action? AskAgain;

    private bool? _wasPrivate;

    /// <summary>A Private Session began or ended, here or in the group that plays in sync.</summary>
    internal void PrivacyChanged()
    {
        if (IsPrivate() is var now && now == _wasPrivate) return;
        _wasPrivate = now;
        if (now) StopAsking();
        else AskAgain?.Invoke();
    }

    /// <summary>One of the listener's files, or what stands in for it, whose lyrics nobody could be asked for: what shows, or
    /// that there are none, is no answer.</summary>
    public bool IsProvisional(Track track) => OwnShare.IsOwnOrFor(track) && Choice(track) != LyricsChoice.Off && !_cache.ContainsKey(Key(track));

    /// <summary>The last request for this song's lyrics failed (no "no lyrics" then).</summary>
    public bool Failed(Track track) => _failed == track.Id;

    // MARK: What the listener set

    public LyricsRecord? Record(Track track) => _private.IsOn && _unsaved.TryGetValue(track.Id, out var unsaved) ? unsaved : _records.Get(track.Id);

    public LyricsChoice? Choice(Track track) => LyricsChoice.Parse(Record(track)?.Choice);

    public int Offset(Track track) => LyricsOffset.Clamped(Record(track)?.OffsetMs ?? 0);

    /// <summary>Which lyrics belong to the song: the same key, the same lyrics.</summary>
    public string Key(Track track) => Choice(track) is { } choice ? $"{track.Id}|{choice.Text}" : HasOnlyItsWords(track) ? track.Id + "|file" : track.Id;

    /// <summary>One of the listener's files without a match on purpose: only its own lyrics count.</summary>
    private bool HasOnlyItsWords(Track track) => OwnShare.IsOwnOrFor(track) && Own?.Links.HasOnlyItsWords(track.Chosen()) == true;

    /// <summary>One of the listener's files has another match: its lyrics are looked for anew.</summary>
    internal void MatchChanged(string id)
    {
        _cache.Remove(id);
        Changed?.Invoke(id);
        // What plays in its place.
        if (_player.Current is { IsOwn: false } now && SongKey.Of(now) == id) Changed?.Invoke(now.Id);
    }

    /// <summary>Moves the lyrics. False when it couldn't be saved (too many songs with their own settings).</summary>
    public bool SetOffset(Track track, int ms) => Set(track, (Record(track) ?? new LyricsRecord()) with { OffsetMs = LyricsOffset.Clamped(ms) is var clamped and not 0 ? clamped : null });

    /// <summary>"Sung now": the line shown at <paramref name="shown"/> starts where the song is.</summary>
    public bool Sync(Track track, double shown, double now) => SetOffset(track, LyricsOffset.Synced(shown, Offset(track), now));

    /// <summary>Takes a version; null is what Songless finds. Another version has its own times, so the old move goes.</summary>
    public bool Choose(Track track, LyricsChoice? choice, LrcLibClient.Record? record = null)
    {
        if (choice is { LrcLib: not null } && record is not null && LrcLibClient.LyricsFrom(record) is { } lyrics)
        {
            _cache[$"{track.Id}|{choice.Text}"] = lyrics;
            if (!Set(track, new LyricsRecord { Choice = choice.Text })) return false;
            Keep(track, lyrics, choice.Text);
            return true;
        }
        return Set(track, new LyricsRecord { Choice = choice?.Text });
    }

    private bool Set(Track track, LyricsRecord record)
    {
        if (_private.IsOn)
        {
            _unsaved[track.Id] = record;
            Changed?.Invoke(track.Id);
            return true;
        }
        if (record.IsEmpty)
        {
            _records.Remove(track.Id);
            return true;
        }
        return _records.Set(track.Id, record).IsDone();
    }

    // MARK: Finding them

    public Lyrics? Cached(Track track) => Choice(track) == LyricsChoice.Off ? null : _cache.GetValueOrDefault(Key(track));

    /// <summary>The song's lyrics as their source times them (<see cref="Shown"/> has them as the listener wants them).</summary>
    public async Task<Lyrics?> LoadAsync(Track track)
    {
        var choice = Choice(track);
        if (choice == LyricsChoice.Off) return null;
        var key = Key(track);
        if (_cache.TryGetValue(key, out var hit)) return hit;
        Task<LyricsLookup.Answer> Find() => Own is { } own && OwnShare.IsOwnOrFor(track) ? track.IsOwn ? OwnAsync(track, own) : StandInAsync(track, own) : LyricsLookup.FoundAsync(track.Id, Library, async () =>
        {
            if (_player.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
            if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
            var lyrics = await provider.LyricsAsync(track);
            if (lyrics is not null) Keep(track, lyrics, null);
            return lyrics;
        }, renews: !IsPrivate());
        LyricsLookup.Answer? answer = null;
        var held = false;
        try
        {
            answer = choice?.LrcLib is not { } id ? await Find() : await LyricsLookup.ChosenAsync(track.Id, choice.Text, Library, async () =>
            {
                if (await SongPacks.AskLyricsAsync(Packs, track.Id, choice.Text) is { } there) return Keep(track, there.Lyrics, choice.Text, there.At);
                // For one of the listener's files it isn't fetched in a Private Session; it is the next time after that.
                if (held = IsPrivate() && OwnShare.IsOwnOrFor(track)) return null;
                if (await Client().GetAsync(id) is not { } record || LrcLibClient.LyricsFrom(record) is not { } lyrics) return null;
                Keep(track, lyrics, choice.Text);
                return lyrics;
            }, Find, renews: !IsPrivate());
            if (held) answer = answer with { IsStandIn = true };
        }
        catch (Exception e)
        {
            Log.Error($"lyrics: {e.GetType().Name}: {e.Message}");
        }
        // A failure (offline) isn't remembered, nor what stands in for the answer: coming back to the song asks again.
        if (answer is { IsStandIn: false }) _cache[key] = answer.Lyrics;
        if (answer is null) _failed = track.Id;
        else if (_failed == track.Id) _failed = null;
        return answer?.Lyrics;
    }

    /// <summary>The listener's own files (set at launch).</summary>
    internal OwnFiles? Own { get; set; }

    /// <summary>For one of the listener's files: what is beside it, what is in it with times, what is kept or on another device,
    /// LRCLIB, its match on YouTube Music, and at last what is in it without times.</summary>
    private async Task<LyricsLookup.Answer> OwnAsync(Track track, OwnFiles own)
    {
        var (beside, timed, plain) = await own.LyricsAsync(track);
        if ((beside ?? timed) is { } here) return new(here);
        if (own.Links.HasOnlyItsWords(track)) return new(plain);
        var asked = true;
        try
        {
            var found = await LyricsLookup.FoundAsync(track.Id, Library, async () =>
            {
                if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
                if (!(asked = own.MayAskLyrics(track))) return null;
                // By now it may be allowed again.
                var stop = Asks;
                try
                {
                    if (await own.LyricsOnlineAsync(track) is { } online) return online;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested || !own.MayAsk)
                {
                    asked = false;
                    return null;
                }
                if (own.MatchOf(track) is not { Provider: ProviderId.YouTubeMusic } match || _player.Provider(match.Provider) is not { } provider
                    || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
                (var theirs, asked) = await FromServiceAsync(provider, match, own);
                return theirs is null ? null : Keep(track, theirs, null);
            }, renews: !IsPrivate());
            if (own.Links.HasOnlyItsWords(track)) return new(plain); // the match was removed meanwhile
            if (asked || found.Lyrics is not null) return found.Lyrics is null ? new(plain) : found;
            // Not asked (offline, Look Up Online off): what is kept, of any age. The next time it may be.
            return new(await Library.StandInAsync(track.Id, renews: !IsPrivate()) ?? plain, IsStandIn: true);
        }
        catch (Exception e) when (plain is not null && e is not OperationCanceledException)
        {
            return new(plain, IsStandIn: true);
        }
    }

    /// <summary>For a service's song that stands in for one of the listener's files: looked for as any song's, but as with the file
    /// no service is asked with Look Up Online off or in a Private Session, and after Remove Match only the file's own words
    /// count.</summary>
    private async Task<LyricsLookup.Answer> StandInAsync(Track track, OwnFiles own)
    {
        var file = track.Chosen();
        if (!own.Links.HasOnlyItsWords(file))
        {
            var asked = true;
            var found = await LyricsLookup.FoundAsync(track.Id, Library, async () =>
            {
                if (_player.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
                if (!(asked = MayAskFor(own))) return null;
                if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
                (var lyrics, asked) = await FromServiceAsync(provider, track, own);
                return lyrics is null ? null : Keep(track, lyrics, null);
            }, renews: !IsPrivate());
            if ((asked || found.Lyrics is not null) && !own.Links.HasOnlyItsWords(file)) return found;
            // Its service wasn't asked: what is kept of it, of any age.
            if (!own.Links.HasOnlyItsWords(file) && await Library.StandInAsync(track.Id, renews: !IsPrivate()) is { } kept) return new(kept, IsStandIn: true);
        }
        // Else as the file itself, whose lyrics the listener's other devices may have.
        var its = await OwnAsync(file, own);
        return own.Links.HasOnlyItsWords(file) ? its : its with { IsStandIn = true };
    }

    private bool MayAskFor(OwnFiles own) => own.LooksUp && !IsPrivate();

    private CancellationTokenSource _asks = new();

    /// <summary>Until <see cref="StopAsking"/>.</summary>
    internal CancellationToken Asks => _asks.Token;

    /// <summary>A Private Session began, or Look Up Online was turned off: what is still asked about the listener's files ends
    /// there. (One lookup can be several requests.)</summary>
    internal void StopAsking()
    {
        _asks.Cancel();
        _asks = new();
    }

    /// <returns>Asked: false when that isn't allowed, or wasn't any more on the way.</returns>
    private async Task<(Lyrics? Lyrics, bool Asked)> FromServiceAsync(IMusicProvider provider, Track song, OwnFiles own)
    {
        if (!MayAskFor(own)) return (null, false);
        var stop = Asks;
        try { return (await provider.LyricsAsync(song, stop), true); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, false); }
    }

    /// <summary>Lyrics found for a song that doesn't play now (Get Covers and Lyrics).</summary>
    internal async Task KeepAsync(Track track, Lyrics lyrics)
    {
        if (_settings.Values.LyricsKeep && !IsPrivate() && lyrics.Lines.Count > 0) await Library.KeepAsync(track, lyrics, null, null);
        if (_cache.TryGetValue(track.Id, out var known) && known is null) _cache.Remove(track.Id);
    }

    /// <summary>They stay on this PC, unless the listener doesn't want that or listens privately.</summary>
    /// <param name="at">When they were found, when another device did.</param>
    private Lyrics Keep(Track track, Lyrics lyrics, string? choice, DateTimeOffset? at = null)
    {
        if (_settings.Values.LyricsKeep && !IsPrivate() && lyrics.Lines.Count > 0) _ = Library.KeepAsync(track, lyrics, choice, at);
        return lyrics;
    }

    /// <summary>The client for LRCLIB; the demo asks nobody.</summary>
    public LrcLibClient Client() => _sample ? new LrcLibClient(fetch: SampleLyrics.Fetch) : new LrcLibClient();

    // MARK: Showing them

    /// <summary>The language translations are in.</summary>
    public string Target => _settings.Values.LyricsTranslateTo is { Length: > 0 } code && LyricsTranslation.Languages.Contains(code) ? code : Strings.Current;

    public ShownLyrics Shown(Track track, Lyrics found)
    {
        var lyrics = found.Moved(Offset(track));
        if (!_settings.Values.LyricsTranslate) return new(lyrics, null);
        if (LyricsTranslation.Included(lyrics) is { } both) return new(both.Lyrics, both.Below);
        return _translations.Get(TranslationRecord.Id(Target, track.Id)) is { } record && LyricsTranslation.Covers(lyrics, record.Lines)
            ? new(lyrics, LyricsTranslation.Below(lyrics, record.Lines))
            : new(lyrics, null);
    }

    /// <summary>A translation is wanted and these lyrics have none.</summary>
    public bool MissesTranslation(Track track, Lyrics found) => _settings.Values.LyricsTranslate && Shown(track, found).Below is null;

    public void SetTranslates(bool on)
    {
        _settings.Values.LyricsTranslate = on;
        _settings.Save();
        Changed?.Invoke(null);
    }

    public void SetTarget(string code)
    {
        _settings.Values.LyricsTranslateTo = code;
        _settings.Save();
        Changed?.Invoke(null);
    }

    /// <summary>The languages to choose from, by their names in the app's language.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            return [.. LyricsTranslation.Languages.Select(code => (code, LanguageName(code))).OrderBy(l => l.Item2, StringComparer.Create(culture, ignoreCase: true))];
        }
    }

    /// <summary>"Japanisch" for ja in German. Windows names languages in its own display language only, so the names are
    /// the app's texts.</summary>
    public static string LanguageName(string code) => code switch
    {
        "ar" => Strings.T("Arabic"), "de" => Strings.T("German"), "en" => Strings.T("English"), "es" => Strings.T("Spanish"),
        "fr" => Strings.T("French"), "hi" => Strings.T("Hindi"), "id" => Strings.T("Indonesian"), "it" => Strings.T("Italian"),
        "ja" => Strings.T("Japanese"), "ko" => Strings.T("Korean"), "nl" => Strings.T("Dutch"), "pl" => Strings.T("Polish"),
        "pt" => Strings.T("Portuguese"), "ru" => Strings.T("Russian"), "th" => Strings.T("Thai"), "tr" => Strings.T("Turkish"),
        "uk" => Strings.T("Ukrainian"), "vi" => Strings.T("Vietnamese"), "zh-Hans" => Strings.T("Chinese (Simplified)"),
        "zh-Hant" => Strings.T("Chinese (Traditional)"), _ => code,
    };

    /// <summary>"+0,3 s" with the app's decimal separator.</summary>
    public static string OffsetLabel(int ms) => Strings.F("{0} s", LyricsOffset.Text(ms, CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator));

#if DEBUG
    /// <summary>Debug self-test: these are the song's lyrics from now on.</summary>
    internal void Fake(Track track, Lyrics lyrics) => _cache[Key(track)] = lyrics;

    /// <summary>Debug self-test: a translation as an iPhone would have made it, in neutral words.</summary>
    internal void FakeTranslation(Track track, Lyrics lyrics) => _translations.Set(TranslationRecord.Id(Target, track.Id), new TranslationRecord
    {
        From = "en",
        Lines = LyricsTranslation.Texts(lyrics).Select((t, i) => (t.Key, Text: $"({Target}) {i + 1}")).ToDictionary(t => t.Key, t => t.Text),
    });
#endif
}

/// <summary>LRCLIB for the demo: three made-up versions with neutral lines, nothing is asked.</summary>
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
        var last = request.RequestUri!.Segments[^1];
        var body = int.TryParse(last, out var id) ? versions.ElementAtOrDefault(id - 101) : $"[{string.Join(",", versions)}]";
        return Task.FromResult((body is null ? 404 : 200, System.Text.Encoding.UTF8.GetBytes(body ?? "")));
    }
}
