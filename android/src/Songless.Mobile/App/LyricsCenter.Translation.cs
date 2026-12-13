using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

// Translated lyrics below each line (LyricsTranslator.swift). What came with the lyrics or from another device through
// Songless Hub goes first; otherwise the phone makes it, where Android has a translator of its own.
public sealed partial class LyricsCenter
{
    private readonly Dictionary<string, (TranslationState? State, string? From)> _states = [];
    /// <summary>Translations that aren't in the shared records: made in a Private Session, or the collection didn't take them.</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _made = [];

    /// <summary>The language translations are in.</summary>
    public string Target => model.Settings.LyricsTranslateTo is { Length: > 0 } code && LyricsTranslation.Languages.Contains(code) ? code : L.Current;

    private string TranslationKey(Track track) => TranslationRecord.Id(Target, track.Id);

    public ShownLyrics Shown(Track track, Lyrics found)
    {
        var lyrics = found.Moved(Offset(track));
        if (!model.Settings.LyricsTranslate) return new(lyrics, null);
        if (LyricsTranslation.Included(lyrics) is { } both) return new(both.Lyrics, both.Below);
        var key = TranslationKey(track);
        var lines = _made.GetValueOrDefault(key) ?? model.SharedRecords.Get(LyricsCollections.Translations).Get(key)?.Lines;
        return lines is not null && LyricsTranslation.Covers(lyrics, lines) ? new(lyrics, LyricsTranslation.Below(lyrics, lines)) : new(lyrics, null);
    }

    /// <summary>Null state: being made right now. Nothing at all: nobody asked yet.</summary>
    public (TranslationState? State, string? From)? Translating(Track track) => _states.TryGetValue(TranslationKey(track), out var state) ? state : null;

    /// <summary>Another try, after a fault or once the phone has the languages.</summary>
    public void Forget(Track track) => _states.Remove(TranslationKey(track));

    /// <summary>Makes the translation of the lyrics on screen, unless there is one or it is known that there can't be.</summary>
    public async Task TranslateAsync(Track track, Lyrics found)
    {
        var (key, to) = (TranslationKey(track), Target);
        if (!model.Settings.LyricsTranslate || _states.ContainsKey(key) || Shown(track, found).Below is not null) return;
        var texts = LyricsTranslation.Texts(found);
        if (texts.Count == 0) return;
        _states[key] = (null, null);
        Changed?.Invoke(track.Id);
        Translation answer;
        try { answer = await Platform.Current.TranslateAsync([.. texts.Select(t => t.Text)], to); }
        catch (Exception e)
        {
            Log.Info($"lyrics: couldn't translate to {to}: {e.GetType().Name}");
            answer = new(TranslationState.Failed);
        }
        _states[key] = (answer.State, answer.From);
        if (answer is { State: TranslationState.Done, Lines: { } lines })
        {
            var record = new TranslationRecord { From = answer.From, Lines = texts.Zip(lines).ToDictionary(t => t.First.Key, t => t.Second) };
            // In a Private Session nothing is kept.
            if (!model.SharedRecords.Get(LyricsCollections.Translations).Set(key, record).IsDone())
            {
                if (_made.Count >= 30) _made.Clear();
                _made[key] = record.Lines;
            }
        }
        Changed?.Invoke(track.Id);
    }

    public void SetTranslates(bool on, Track? shown = null)
    {
        model.Settings.LyricsTranslate = on;
        Renew(shown);
    }

    public void SetTarget(string code, Track? shown = null)
    {
        model.Settings.LyricsTranslateTo = code;
        Renew(shown);
    }

    private void Renew(Track? shown)
    {
        model.Settings.Save();
        if (shown is not null) Changed?.Invoke(shown.Id);
    }

    /// <summary>The languages to choose from, by their names in the app's language.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages =>
        [.. LyricsTranslation.Languages.Select(code => (code, LanguageName(code))).OrderBy(l => l.Item2, StringComparer.Create(L.Culture, ignoreCase: true))];

    public static string LanguageName(string code) => code switch
    {
        "ar" => L.T("Arabic"), "de" => L.T("German"), "en" => L.T("English"), "es" => L.T("Spanish"), "fr" => L.T("French"), "hi" => L.T("Hindi"),
        "id" => L.T("Indonesian"), "it" => L.T("Italian"), "ja" => L.T("Japanese"), "ko" => L.T("Korean"), "nl" => L.T("Dutch"), "pl" => L.T("Polish"),
        "pt" => L.T("Portuguese"), "ru" => L.T("Russian"), "th" => L.T("Thai"), "tr" => L.T("Turkish"), "uk" => L.T("Ukrainian"), "vi" => L.T("Vietnamese"),
        "zh-Hans" => L.T("Chinese (Simplified)"), "zh-Hant" => L.T("Chinese (Traditional)"), _ => code,
    };
}
