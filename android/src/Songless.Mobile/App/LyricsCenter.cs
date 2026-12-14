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
        model.Private.Changed += () =>
        {
            if (model.Private.IsOn) return;
            var ids = _unsaved.Keys.ToList();
            _unsaved.Clear();
            _made.Clear();
            foreach (var id in ids) Changed?.Invoke(id);
        };
        return records;
    }

    private LyricsRecord? Record(Track track) => model.Private.IsOn && _unsaved.TryGetValue(track.Id, out var unsaved) ? unsaved : Records.Get(track.Id);

    public LyricsChoice? Choice(Track track) => LyricsChoice.Parse(Record(track)?.Choice);

    public int Offset(Track track) => LyricsOffset.Clamped(Record(track)?.OffsetMs ?? 0);

    /// <summary>Which lyrics belong to the song: the same key, the same lyrics.</summary>
    private string Key(Track track) => Choice(track) is { } choice ? $"{track.Id}|{choice.Text}" : track.Id;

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
        if (model.Private.IsOn)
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

    public bool Knows(Track track) => Choice(track) == LyricsChoice.Off || _known.ContainsKey(Key(track));

    /// <summary>As their source times them; <see cref="Shown"/> has them as the listener wants them.</summary>
    public Lyrics? Cached(Track track) => Choice(track) == LyricsChoice.Off ? null : _known.GetValueOrDefault(Key(track));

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
        var renews = !model.Private.IsOn;
        Task<LyricsLookup.Answer> Found() => LyricsLookup.FoundAsync(track.Id, Library, async () =>
        {
            if (model.Provider(track.Provider) is not { } provider || !provider.Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return null;
            if (await SongPacks.AskLyricsAsync(Packs, track.Id, null) is { } there) return Keep(track, there.Lyrics, null, there.At);
            var lyrics = await provider.LyricsAsync(track);
            if (lyrics is not null) Keep(track, lyrics, null);
            return lyrics;
        }, renews);
        var answer = Choice(track) is not { LrcLib: { } id } choice ? await Found() : await LyricsLookup.ChosenAsync(track.Id, choice.Text, Library, async () =>
        {
            if (await SongPacks.AskLyricsAsync(Packs, track.Id, choice.Text) is { } there) return Keep(track, there.Lyrics, choice.Text, there.At);
            if (await Client().GetAsync(id) is not { } record || LrcLibClient.LyricsFrom(record) is not { } lyrics) return null;
            Keep(track, lyrics, choice.Text);
            return lyrics;
        }, Found, renews);
        // What only stands in for the answer isn't remembered: coming back to the song asks again.
        if (!answer.IsStandIn) _known[key] = answer.Lyrics;
        if (_known.Count > 60) _known.Remove(_known.Keys.First());
        return answer.Lyrics;
    }

    /// <summary>They stay on the phone, unless the listener doesn't want that or listens privately.</summary>
    /// <param name="at">When they were found, when another device did.</param>
    private Lyrics Keep(Track track, Lyrics lyrics, string? choice, DateTimeOffset? at = null)
    {
        if (model.Settings.KeepLyrics && !model.Private.IsOn && !model.IsDemo && lyrics.Lines.Count > 0) _ = Library.KeepAsync(track, lyrics, choice, at);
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
