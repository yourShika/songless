using System.Text;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>
/// Picks the YouTube video whose loop becomes a song's Canvas, from the video's title, channel, length and kind (Swift:
/// <c>CanvasMatching</c>, same rules; both read <c>Fixtures/canvas-matching.json</c>).
///
/// Official music videos (OMV) are the best source, but much music has none: its video was uploaded as an ordinary one by
/// the artist, the label or a fan. So any video counts when its title names the song (and the artist) clearly, the kind of
/// recording is the same, and it is no lyric video, audio upload, hour-long loop or game play. Whether its picture moves is
/// checked later.
/// </summary>
public static partial class CanvasMatching
{
    public const string Official = "MUSIC_VIDEO_TYPE_OMV";
    private const string ArtTrack = "MUSIC_VIDEO_TYPE_ATV";
    private const string Podcast = "MUSIC_VIDEO_TYPE_PODCAST_EPISODE";

    /// <summary>A video found for a song: how well it fits (higher is better), and why.</summary>
    public sealed record Pick(Track Video, int Score, string Why);

    /// <summary>A video that was turned down, and why (for the diagnostics log).</summary>
    public sealed record Rejection(Track Video, string Why);

    private static string? Kind(Track t) => t.Extra.GetValueOrDefault("musicVideoType");

    public static bool IsOfficial(Track video) => Kind(video) == Official;

    // MARK: Words

    private static string Fold(string text) => SongMatching.Fold(text);

    private static List<string> Words(string text) => SongMatching.Words(text);

    /// <summary>Chinese, Japanese or Korean script: words run together without spaces there.</summary>
    private static bool IsCjk(string word) => word.Any(c => c >= 0x2E80);

    private static bool Matches(string want, string have) =>
        want == have || (IsCjk(want) && IsCjk(have) && have.Contains(want, StringComparison.Ordinal));

    private static bool Found(string word, IEnumerable<string> pool) => pool.Any(w => Matches(word, w));

    private static bool HasPhrase(IReadOnlyList<string> words, IReadOnlyList<string> phrase)
    {
        for (var i = 0; i + phrase.Count <= words.Count; i++)
            if (phrase.Select((p, k) => words[i + k] == p).All(same => same)) return phrase.Count > 0;
        return false;
    }

    private static HashSet<string> Set(params string[] words) => new(words.Select(Fold), StringComparer.Ordinal);

    /// <summary>Words a title carries that don't name the song.</summary>
    private static readonly HashSet<string> Junk = Set(
        "official", "music", "video", "mv", "pv", "videoclip", "clip", "hd", "hq", "4k", "1080p", "720p", "full", "ver",
        "version", "original", "song", "amv", "mad", "mmd", "op", "ed", "opening", "ending", "feat", "ft", "featuring", "x",
        "vs", "and", "with", "by", "the", "prod", "new", "channel", "ch", "topic",
        "オリジナル曲", "オリジナル", "公式", "ミュージックビデオ", "手描き", "チャンネル");

    /// <summary>Subtitle uploads name their languages: not words of the song.</summary>
    private static readonly HashSet<string> SubtitleWords = Set(
        "eng", "english", "indo", "esp", "espanol", "sub", "subs", "subbed", "vietsub", "engsub", "romaji", "subtitulado",
        "legendado", "traduzione", "altyazili", "altyazılı", "rus");

    private sealed record Rule(string Reason, string[] Words, string[][] Phrases, string[] Parts)
    {
        private readonly HashSet<string> _words = Set(Words);
        private readonly string[] _parts = [.. Parts.Select(Fold)];

        public IReadOnlySet<string> FoldedWords => _words;
        public IReadOnlyList<string> FoldedParts => _parts;

        public bool Applies(string folded, IReadOnlyList<string> titleWords) =>
            titleWords.Any(_words.Contains) || Phrases.Any(p => HasPhrase(titleWords, p)) || _parts.Any(p => folded.Contains(p, StringComparison.Ordinal));
    }

    /// <summary>Videos that are not the song's video.</summary>
    private static readonly Rule[] Rejections =
    [
        new("lyric video", ["lyric", "lyrics", "letra", "paroles", "lirik", "songtext", "tekst", "текст", "lyricvideo"], [], ["歌詞", "가사"]),
        new("audio upload", ["audio"], [["full", "album"]], []),
        new("long upload", ["hour", "hours", "loop", "playlist", "megamix", "medley", "mashup"], [], ["時間", "耐久", "作業用", "メドレー"]),
        new("game play", ["osu", "beatsaber", "pp", "fc", "taiko"], [["beat", "saber"], ["full", "combo"]], ["譜面", "音ゲー", "太鼓"]),
        // One picture with a ring or a spectrum that jumps to the bass.
        new("visualizer", ["visualizer", "visualiser", "visualization", "visualisation", "spectrum"], [["audio", "visual"]], []),
        new("tutorial or reaction", ["reaction", "tutorial", "react"], [], ["弾き方", "練習", "解説", "歌い方", "楽譜", "耳コピ"]),
    ];

    /// <summary>Kinds of recording: a video must be the same kind as the song.</summary>
    private static readonly Rule[] VersionRules =
    [
        new("cover", ["cover", "covered", "acapella", "カバー"], [], ["アカペラ", "a cappella", "歌ってみた", "弾いてみた", "踊ってみた", "叩いてみた", "カバー", "合唱", "커버"]),
        new("instrumental", ["instrumental", "inst", "karaoke", "piano", "オルゴール"], [], ["off vocal", "カラオケ", "ピアノ", "オフボーカル"]),
        new("live", ["live"], [], ["ライブ"]),
        new("sped up", ["nightcore"], [], ["sped up", "speed up"]),
        new("slowed", ["slowed", "reverb"], [], []),
        new("remix", ["remix", "rmx", "bootleg"], [], []),
        new("acoustic", ["acoustic", "unplugged"], [], []),
    ];

    private static readonly HashSet<string> VersionWords = [.. VersionRules.SelectMany(r => r.FoldedWords), "sped", "up", "speed", "off", "vocal"];
    private static readonly string[] VersionParts = [.. VersionRules.SelectMany(r => r.FoldedParts)];

    /// <summary>"X version" that is the usual cut, not another arrangement.</summary>
    private static readonly HashSet<string> PlainVersions = Set("full", "official", "original", "music", "album", "mv", "pv", "long", "new", "short", "tv", "this", "the");

    /// <summary>The kinds of recording a title names: "cover", "live", … and "ballade version" for "(Ballade Version)".</summary>
    public static IReadOnlySet<string> Versions(string title)
    {
        var folded = Fold(title);
        var words = Words(folded);
        var found = new HashSet<string>(VersionRules.Where(r => r.Applies(folded, words)).Select(r => r.Reason), StringComparer.Ordinal);
        for (var i = 1; i < words.Count; i++)
            if (words[i] is "version" or "ver" && !PlainVersions.Contains(words[i - 1]) && !int.TryParse(words[i - 1], out _)) found.Add(words[i - 1] + " version");
        return found;
    }

    /// <summary>Why a video can't be a Canvas whatever song it is for (a lyric video, an audio upload, …), or null.</summary>
    public static string? Unusable(string title, double? duration)
    {
        var folded = Fold(title);
        var words = Words(folded);
        return Rejections.FirstOrDefault(r => r.Applies(folded, words))?.Reason ?? (duration > 900 ? "long upload" : null);
    }

    private const string Credit = @"(?:feat\.|ft\.|fit\.|prod\.(?:\s*by\b)?|(?:feat|ft|featuring|prod(?:uced)?\s+by)\b)";

    [GeneratedRegex(@"[(\[]\s*" + Credit + @"[^)\]]*[)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditInBrackets();

    [GeneratedRegex(@"\s" + Credit + @".*?(?=\s[-–—]\s|[(\[|/／【]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditInTitle();

    /// <summary>A title without who else is on it: "feat. X", "FIT. X, Y" (Polish), "(prod. by Z)". Videos name them in other
    /// ways or not at all. What follows after a dash or a bracket stays ("A ft. B - Song").</summary>
    public static string WithoutCredits(string title)
    {
        var bare = CreditInTitle().Replace(CreditInBrackets().Replace(title, " "), " ");
        return string.IsNullOrWhiteSpace(bare) ? title : bare;
    }

    /// <summary>The words of a title that name the song or its artist: no junk, version, subtitle words.</summary>
    private static List<string> CoreWords(string title)
    {
        var all = new List<string>();
        foreach (var word in Words(Fold(title)))
        {
            if (Junk.Contains(word) || VersionWords.Contains(word) || SubtitleWords.Contains(word)) continue;
            var kept = word;
            if (IsCjk(word))
            {
                foreach (var part in VersionParts) kept = kept.Replace(part, "", StringComparison.Ordinal);
                if (kept.Length == 0) continue;
            }
            all.Add(kept);
        }
        return all;
    }

    private static readonly (char Open, char Close)[] Brackets = [('(', ')'), ('[', ']'), ('{', '}'), ('【', '】'), ('「', '」'), ('『', '』')];

    private static string WithoutBrackets(string text, IEnumerable<(char Open, char Close)> brackets)
    {
        foreach (var (open, close) in brackets)
            while (text.IndexOf(open) is var a and >= 0 && text.IndexOf(close, a) is var b and >= 0) text = text.Remove(a, b - a + 1).Insert(a, " ");
        return text;
    }

    /// <summary>The song's name without extras, and its other names after " - " ("共鳴ソナタ - Kyoumei Sonata").</summary>
    private static (List<string> Base, List<List<string>> Others) Names(string title)
    {
        var parts = WithoutBrackets(Fold(title), Brackets).Split([" - ", " – ", " — "], StringSplitOptions.None).Select(Words).ToList();
        return (parts[0], parts.Skip(1).ToList());
    }

    private static readonly string[] ChannelEndings = [.. new[] { "vevo", "official", "music", "topic", "channel", "ch", "ちゃんねる", "チャンネル" }.Select(Fold)];

    /// <summary>Channel names glue words on: "AdoOfficial", "まふまふちゃんねる".</summary>
    private static string Glued(IEnumerable<string> words)
    {
        var name = string.Concat(words);
        foreach (var ending in ChannelEndings)
            if (name.EndsWith(ending, StringComparison.Ordinal) && name.Length > ending.Length + 2) name = name[..^ending.Length];
        return name;
    }

    private static readonly string[] UploadMarks = [" - ", " – ", " — ", "/", "／", "|", "｜", "【", "「", "『"];

    /// <summary>A video's title holds the artist too ("Artist - Song"): its words, not its uploader, say whose song it is.</summary>
    public static bool IsUpload(Track song)
    {
        var kind = Kind(song);
        var uploaded = song.Provider == ProviderId.SoundCloud || (song.Provider == ProviderId.YouTubeMusic && kind is not (null or ArtTrack or Official));
        return uploaded && UploadMarks.Any(m => song.Title.Contains(m, StringComparison.Ordinal));
    }

    // MARK: Search

    /// <summary>What to search for: an upload's title words; else the song's name, its version and the main artist.</summary>
    public static string Query(Track song) => Query(song, versions: true);

    /// <summary>The searches to try, one after the other until one finds a video: the song's own name; then, for a sped up or
    /// slowed song, the original (its picture fits just as well), else the title exactly as written.</summary>
    public static IReadOnlyList<string> Queries(Track song)
    {
        var second = IsOtherSpeed(song) ? Query(song, versions: false)
            : string.Join(' ', new[] { song.Artists.FirstOrDefault()?.Name, song.Title }.Where(s => !string.IsNullOrEmpty(s)));
        return [.. new[] { Query(song), second }.Where(q => q.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Sped up or slowed, and nothing else: the same song at another speed.</summary>
    private static bool IsOtherSpeed(Track song) => Versions(song.Title) is { Count: > 0 } kinds && kinds.All(k => k is "sped up" or "slowed");

    private static string Query(Track song, bool versions)
    {
        var title = WithoutCredits(song.Title);
        if (IsUpload(song))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return string.Join(' ', Words(title.Normalize(NormalizationForm.FormKC)).Where(w =>
                Fold(w) is var f && !Junk.Contains(f) && !SubtitleWords.Contains(f) && (versions || !VersionWords.Contains(f)) && seen.Add(f)));
        }
        var name = WithoutBrackets(title, [('(', ')'), ('[', ']')]);
        if (name.IndexOf(" - ", StringComparison.Ordinal) is var dash and >= 0) name = name[..dash];
        IEnumerable<string?> parts = [name, .. versions ? Versions(song.Title).Order(StringComparer.Ordinal) : Enumerable.Empty<string>(), song.Artists.FirstOrDefault()?.Name];
        return string.Join(' ', parts.SelectMany(p => (p ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    // MARK: Scoring

    /// <summary>Channels that put songs up over one picture with a ring or bars jumping to the bass (promotion channels and
    /// labels), not music videos. An artist's own upload there still counts.</summary>
    private static readonly HashSet<string> VisualizerChannels = Set(
        "trap nation", "bass nation", "chill nation", "rap nation", "house nation", "trap city", "chillnation",
        "mrsuicidesheep", "proximity", "selected", "nocopyrightsounds", "ncs", "monstercat", "monstercat uncaged",
        "monstercat instinct", "monstercat silk", "xkito music", "magic music", "cloudkid", "the vibe guide", "7clouds",
        "taz network", "fluidified", "eton messy", "majestic casual", "nightblue music", "lowly palace", "airwaves",
        "dubstep uk", "trap music now", "bass boosted", "wavemusic", "mrrevillz", "audio library", "gaming music",
        "future house music", "musiccollective", "pandoras box", "elite music", "sensual musique",
        "bass boost", "trapcity", "electro posé", "electro pose", "suicide sheep", "mr suicide sheep");

    public static bool IsVisualizerChannel(string channel, Track song) =>
        Fold(channel) is var name && VisualizerChannels.Contains(name) && !song.Artists.Any(a => Fold(a.Name) == name);

    /// <summary>How well <paramref name="video"/> stands for <paramref name="song"/> as its Canvas: a pick, or why not. With
    /// <paramref name="otherSpeed"/>, the original's official video stands for a sped up or slowed song: the Canvas is silent.</summary>
    public static (Pick? Pick, string Why) Score(Track video, Track song, bool otherSpeed = false)
    {
        var kind = Kind(video);
        if (kind == Podcast) return (null, "podcast");
        if (Unusable(video.Title, video.Duration) is { } unusable) return (null, unusable);
        if (video.Artists.Any(a => IsVisualizerChannel(a.Name, song))) return (null, "visualizer");
        var channelLine = string.Join(' ', video.Artists.Select(a => a.Name));
        if (Unusable(channelLine, null) == "game play") return (null, "game play");
        IReadOnlySet<string> wanted = otherSpeed ? new HashSet<string>() : Versions(song.Title), have = Versions(video.Title);
        if (otherSpeed && kind != Official) return (null, "other version, not official");
        if (!wanted.SetEquals(have)) return (null, $"other version ({string.Join(", ", wanted.Except(have).Concat(have.Except(wanted)).Order(StringComparer.Ordinal))})");
        double? difference = null;
        if (!otherSpeed && video.Duration is > 0 and var a && song.Duration is > 0 and var b)
        {
            difference = a - b;
            // Videos run longer than the song (intros, outros, a story before the music); a shorter one is another cut.
            if (a - b is < -20 or > 150) return (null, FormattableString.Invariant($"length {(a > b ? "+" : "")}{(int)(a - b)} s"));
        }
        var title = CoreWords(video.Title);
        var channel = Words(Fold(channelLine));
        List<string> pool = [.. title, .. channel];
        var value = 0;
        HashSet<string> accounted;
        List<List<string>> artists = [];
        if (IsUpload(song))
        {
            var want = CoreWords(WithoutCredits(song.Title)).Distinct(StringComparer.Ordinal).ToList();
            if (want.Count == 0) return (null, "no words to match");
            var misses = want.Count(w => !Found(w, pool));
            // A Japanese name and its romaji often stand side by side; a video may have only one of them.
            if (misses > (want.Count >= 3 ? 1 : 0)) return (null, $"title differs ({want.Count - misses} of {want.Count} words)");
            value += 60 - 10 * misses;
            accounted = [.. want];
        }
        else
        {
            var (first, others) = Names(WithoutCredits(song.Title));
            var clean = first.Where(w => !Junk.Contains(w)).ToList();
            List<List<string>> names = [clean.Count == 0 ? first : clean];
            // "踊 - Odo": a video may give the romaji name only.
            if (IsCjk(string.Concat(first))) names.AddRange(others.Where(o => !IsCjk(string.Concat(o))).Select(o => o.Where(w => !Junk.Contains(w)).ToList()));
            names.RemoveAll(n => n.Count == 0);
            if (!names.Any(n => n.All(w => Found(w, title)))) return (null, "title differs");
            artists = [.. song.Artists.Select(x => Words(Fold(x.Name))).Where(x => x.Count > 0)];
            var ownChannel = Glued(channel);
            var joined = string.Concat(title);
            bool Named(List<string> artist)
            {
                if (artist.All(w => Found(w, pool))) return true;
                var name = Glued(artist);
                return name.Length >= 3 && (ownChannel.StartsWith(name, StringComparison.Ordinal) || (name.Length >= 5 && joined.Contains(name, StringComparison.Ordinal)));
            }
            if (artists.Count > 0 && !artists.Any(Named)) return (null, "artist missing");
            value += 60;
            accounted = [.. names.SelectMany(n => n), .. artists.SelectMany(n => n), .. others.SelectMany(n => n)];
        }
        // Words of the video's title the song doesn't account for: another song, or a lot of extras.
        accounted.UnionWith(CoreWords(song.Title));
        var strays = CoreWords(WithoutCredits(video.Title)).Where(w => !accounted.Any(x => Matches(x, w) || Matches(w, x)) && !channel.Contains(w)).ToList();
        value -= 4 * Math.Min(strays.Count, 5);
        value += difference is { } d ? Math.Abs(d) switch { <= 3 => 20, <= 10 => 15, <= 30 => 8, <= 60 => 3, _ => 0 } : 5;
        value += kind switch { Official => 15, "MUSIC_VIDEO_TYPE_OFFICIAL_SOURCE_MUSIC" => 5, _ => 0 };
        var folded = Fold(video.Title);
        var words = Words(folded);
        if (words.Any(w => w is "mv" or "pv" or "videoclip") || HasPhrase(words, ["music", "video"]) || HasPhrase(words, ["official", "video"])) value += 5;
        // The artist's own channel (the producer's, the label's) uploads the real video.
        var glued = Glued(channel);
        if (artists.Any(x => Glued(x) is { Length: >= 3 } name && glued.StartsWith(name, StringComparison.Ordinal))) value += 10;
        if (words.Any(w => SubtitleWords.Contains(w) && w is not ("eng" or "english" or "indo" or "esp" or "espanol" or "rus"))
            || folded.Contains(Fold("字幕"), StringComparison.Ordinal) || folded.Contains(Fold("자막"), StringComparison.Ordinal)) value -= 20;
        // Fan edits move, but the artist's own video is better.
        if (words.Any(w => w is "mad" or "amv" or "mmd")) value -= 5;
        var why = $"score {value}" + (strays.Count == 0 ? "" : $", extra words {string.Join(' ', strays.Take(5))}");
        return value >= (kind == Official ? 60 : 70) ? (new Pick(video, value, why), why) : (null, $"weak match ({why})");
    }

    /// <summary>The videos that may become the song's Canvas, best first, and the ones turned down.</summary>
    public static (IReadOnlyList<Pick> Picks, IReadOnlyList<Rejection> Rejected) Rank(IEnumerable<Track> videos, Track song)
    {
        var all = videos.Where(v => v.ProviderID != song.ProviderID).DistinctBy(v => v.ProviderID).ToList();
        var picks = new List<Pick>();
        var rejected = new List<Rejection>();
        foreach (var video in all)
        {
            var (pick, why) = Score(video, song);
            if (pick is not null) picks.Add(pick);
            else rejected.Add(new Rejection(video, why));
        }
        if (picks.Count == 0 && IsOtherSpeed(song)) picks.AddRange(all.Select(v => Score(v, song, otherSpeed: true).Pick).OfType<Pick>());
        if (picks.Count == 0 && OfficialFallback(all, song) is { } fallback) picks.Add(fallback);
        return ([.. picks.OrderByDescending(p => p.Score)], rejected);
    }

    /// <summary>When none fits well enough: the first official video by the song's artist that YouTube gives, which is
    /// mostly the right one (the chooser shows it on top, marked Official). Its length may differ more (a story before the
    /// music, a radio edit) and its name may lack the song's own extras ("Remastered", a translation); it still has to name
    /// the song with some of its words, and a live or remixed video for a studio song is still another version.</summary>
    public static Pick? OfficialFallback(IEnumerable<Track> videos, Track song)
    {
        if (IsUpload(song) || song.Artists.Count == 0) return null;
        var main = Words(Fold(song.Artists[0].Name));
        if (main.Count == 0) return null;
        var titleWords = Names(WithoutCredits(song.Title)).Base.Where(w => !Junk.Contains(w)).ToList();
        if (titleWords.Count == 0) return null;
        var wanted = Versions(song.Title);
        foreach (var video in videos)
        {
            if (video.ProviderID == song.ProviderID || Kind(video) != Official) continue;
            if (Unusable(video.Title, video.Duration) is not null || video.Artists.Any(a => IsVisualizerChannel(a.Name, song))) continue;
            if (Versions(video.Title).Except(wanted).Any()) continue;
            if (video.Duration is > 0 and var a && song.Duration is > 0 and var b && (a - b < -45 || a - b > 300)) continue;
            var title = CoreWords(video.Title);
            var channel = Words(Fold(string.Join(' ', video.Artists.Select(x => x.Name))));
            var named = main.All(w => Found(w, title.Concat(channel)))
                || (Glued(main).Length >= 3 && Glued(channel).StartsWith(Glued(main), StringComparison.Ordinal));
            if (!named) continue;
            var hits = titleWords.Count(w => Found(w, title));
            if (hits == 0 || hits * 2 < titleWords.Count) continue;
            return new Pick(video, 59, $"first official video ({hits} of {titleWords.Count} words)");
        }
        return null;
    }

    /// <summary>The chooser's list: the videos that fit the song first, best first, then the rest as YouTube gave them.</summary>
    public static IReadOnlyList<Track> Sorted(IReadOnlyList<Track> videos, Track song)
    {
        var best = Rank(videos, song).Picks.Select(p => p.Video).ToList();
        var ids = best.Select(v => v.ProviderID).ToHashSet(StringComparer.Ordinal);
        return [.. best, .. videos.Where(v => !ids.Contains(v.ProviderID))];
    }

    /// <summary>Whether the playing song is itself a video worth trying first (an official video, or an upload that isn't a
    /// lyric video or an hour-long loop); null when it is, else why not.</summary>
    public static string? OwnVideoProblem(Track song)
    {
        if (song.Provider != ProviderId.YouTubeMusic || Kind(song) is not { } kind) return "not a video";
        return kind is ArtTrack or Podcast ? "song without video" : Unusable(song.Title, song.Duration);
    }
}
