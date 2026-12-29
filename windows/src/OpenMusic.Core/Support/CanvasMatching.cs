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

    [GeneratedRegex(@"\s" + Credit, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditMark();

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

    private static readonly (char Open, char Close)[] Brackets = [('(', ')'), ('（', '）'), ('[', ']'), ('{', '}'), ('【', '】'), ('「', '」'), ('『', '』')];
    private static readonly (char Open, char Close)[] RoundAndSquare = [('(', ')'), ('[', ']')];

    private static string WithoutBrackets(string text, IEnumerable<(char Open, char Close)> brackets)
    {
        foreach (var (open, close) in brackets)
            while (text.IndexOf(open) is var a and >= 0 && text.IndexOf(close, a) is var b and >= 0) text = text.Remove(a, b - a + 1).Insert(a, " ");
        return text;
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
    /// slowed song, the original (its picture fits just as well), else the title exactly as written, or its other reading when
    /// "One - Two" names nobody that is known.</summary>
    public static IReadOnlyList<string> Queries(Track song)
    {
        return [.. new[] { Query(song), SecondQuery(song) }.Where(q => q.Length > 0).DistinctBy(q => string.Join(' ', Words(Fold(q))), StringComparer.Ordinal)];
    }

    /// <summary>Sped up or slowed, and nothing else: the same song at another speed.</summary>
    private static bool IsOtherSpeed(Track song) => Versions(song.Title) is { Count: > 0 } kinds && kinds.All(k => k is "sped up" or "slowed");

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

    /// <summary>Seconds within which a video whose name goes on ("Stay teledysk 2020") is still taken for the song.</summary>
    private const double SameLength = 5;

    /// <summary>Words of a video's title that say what kind of upload it is, beyond <see cref="Junk"/>: no other song's name.</summary>
    private static readonly HashSet<string> UploadWords = Set(
        "remaster", "remastered", "restored", "uhd", "8k", "2160p", "1440p", "60fps", "single", "album", "radio", "edit", "extended", "explicit", "clean",
        "censored", "uncensored", "visual", "vertical", "performance", "dance", "short", "film", "upgrade", "upgraded", "upscaled", "teaser", "premiere", "exclusive", "vevo", "deluxe", "bonus", "track",
        "oficial", "ufficiale", "officiel", "officielle", "clipe", "klip", "videoklip", "teledysk", "oficjalny", "oficjalne", "premiera", "offiziell",
        "offizielles", "musikvideo", "resmi", "премьера", "клип", "официальный", "뮤직비디오");

    /// <summary>What a video's name says about the upload in more than a word: "Official Harbor Video", "*OFFICIAL ANTHEM*",
    /// "Dir. by Ida Brook", "from the album Boats".</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}*])\*[^*]+\*(?![\p{L}\p{N}*])|\bofficial(?:\s+[\p{L}\p{N}]+){1,3}?\s+(?:video|clip|film|mv)\b|\bout\s+now\b"
        + @"|\b(?:dir\.|dir(?:ected)?\s+by\b|shot\s+by\b|from\s+the\s+(?:album|ep|movie|film)\b).*$", RegexOptions.CultureInvariant)]
    private static partial Regex UploadNote();

    /// <summary>A video's title and channel held against a song's title and artists.</summary>
    private sealed class Pair
    {
        /// <summary>The song's title and the video's, each other's censored words read.</summary>
        public Reading Song { get; }
        public Reading Video { get; }
        /// <summary>The video's title words that count, its channel's, and all of both.</summary>
        private readonly List<string> _title, _channel, _pool;
        private readonly string _glued, _joined;
        private readonly string _songTitle;
        private readonly Track _song, _video;
        /// <summary>Words of the video's title the song doesn't account for: another song, or a lot of extras.</summary>
        public List<string> Strays { get; }
        /// <summary>Those that stand in the video's name for the song: "Stay With Me" for "Stay".</summary>
        public List<string> Extras { get; }
        /// <summary>For a song called "One - Two": the video has "One" and, instead of "Two", something else.</summary>
        private readonly bool _isOther;
        /// <summary>Who the song is by, as words.</summary>
        public List<List<string>> Artists { get; }
        /// <summary>Which kinds of recording the song's title and the video's name.</summary>
        public IReadOnlySet<string> Wanted { get; }
        public IReadOnlySet<string> Have { get; }

        public Pair(Track video, Track song)
        {
            (_song, _video) = (song, video);
            // (A guest the video names too: "Paper Love w/ Mira" and "Nova Hale, Mira - Paper Love".)
            var named = !song.Title.Contains('/') ? [] : SongMatching.Upload.Split(string.Join(" & ", video.Title.Split([" - ", "(", ")", "[", "]"], StringSplitOptions.None)).Replace("feat.", "&", StringComparison.OrdinalIgnoreCase));
            _songTitle = Spelled(Uncensored(song.Title, video.Title), song.Artists.Concat(video.Artists).Select(a => a.Name).Concat(named));
            var videoTitle = Spelled(Uncensored(video.Title, _songTitle));
            Song = Read(_songTitle, song.Artists, atEnds: !IsUpload(song));
            Video = Read(videoTitle, [.. song.Artists, .. Song.People.Select(p => new ArtistRef(null, p)), .. video.Artists]);
            // Somebody else's upload: the video says who in the song's title is the artist ("Nova Hale // Midnight Train").
            if (Song.People.Count == 0 && IsUpload(song))
                Song = Read(_songTitle, [.. song.Artists, .. video.Artists, .. Video.People.Select(p => new ArtistRef(null, p))], atEnds: true);
            _title = CoreWords(videoTitle);
            _channel = Words(Fold(string.Join(' ', video.Artists.Select(a => a.Name))));
            var all = Words(Fold(videoTitle));
            _pool = [.. all, .. _channel];
            (_glued, _joined) = (Glued(_channel), string.Concat(all));
            Artists = [.. song.Artists.Select(x => Words(Fold(x.Name))).Where(x => x.Count > 0)];
            HashSet<string> accounted = [.. CoreWords(_songTitle)];
            if (!IsUpload(song)) accounted.UnionWith([.. NameWords(Song.Name), .. Artists.SelectMany(a => a), .. Words(Fold(Song.Rest))]);
            Strays = CoreWords(WithoutCredits(videoTitle)).Where(w => !accounted.Any(x => Matches(x, w) || Matches(w, x)) && !_channel.Contains(w)).ToList();
            Extras = InName();
            _isOther = Song.IsOpen && IsOther(videoTitle);
            (Wanted, Have) = Kinds(videoTitle);
        }

        /// <summary>The kinds of recording both titles name, apart from the names in them: an artist called "Live", also where
        /// nothing parts them from the song ("Live 'Harbor Song'"), and a song called "Live Forever".</summary>
        private (IReadOnlySet<string> Wanted, IReadOnlySet<string> Have) Kinds(string videoTitle)
        {
            var (wantedAll, haveAll) = (Versions(Song.Own), Versions(Video.Own));
            if (wantedAll.Count + haveAll.Count == 0) return (wantedAll, haveAll);
            IReadOnlyList<ArtistRef> artists = [.. _song.Artists, .. Song.People.Select(p => new ArtistRef(null, p))];
            var whole = Read(_songTitle, artists);
            var parted = Read(videoTitle, artists, atEnds: true).Own;
            foreach (var title in new[] { whole, Song })
            {
                var name = Words(WithoutBrackets(Fold(title.Name), RoundAndSquare));
                var isArtists = IsArtists(title.Name);
                if (name.Count == 0 || Without(name, title.Own) is not { } own || (Without(name, parted) ?? Without(name, Video.Own) ?? (isArtists ? parted : null)) is not { } said) continue;
                var (wanted, have) = (Versions(own), Versions(said));
                // ("Harbor Song Live" may be the live recording, and its video says so twice.)
                var isKind = isArtists ? SongMatching.IsNote(title.Name) : !Versions(string.Join(' ', name)).SetEquals(Versions(string.Join(' ', name.SkipLast(1))));
                if (!isKind || wanted.SetEquals(have)) return (wanted, have);
            }
            return (wantedAll, !wantedAll.SetEquals(haveAll) && NameWords(Song.Name).All(w => Found(w, Words(Fold(parted)))) ? Versions(parted) : haveAll);
        }

        /// <summary>A song called like its artist. (Not "Nova Hale「Midnight Train」".)</summary>
        private bool IsArtists(string name) => OneName(PlainName(name, RoundAndSquare)) is var one && _song.Artists.Concat(_video.Artists).Any(a => Called(a.Name).Contains(one));

        /// <summary>A text's words without the name, or null when it hasn't got it.</summary>
        private static string? Without(List<string> name, string text)
        {
            var words = Words(Fold(text));
            var at = Enumerable.Range(0, Math.Max(words.Count - name.Count + 1, 0)).FirstOrDefault(i => words.Skip(i).Take(name.Count).SequenceEqual(name), -1);
            return at < 0 ? null : string.Join(' ', words.Take(at).Concat(words.Skip(at + name.Count)));
        }

        private bool IsOther(string videoTitle)
        {
            if (NameWords(Song.Rest).All(w => Found(w, _pool[..^_channel.Count]))) return false;
            var name = NameWords(Song.Name);
            var said = new[] { Video.Name, Video.Rest }.SelectMany(p => WithoutBrackets(UploadNote().Replace(Fold(p), " "), RoundAndSquare).Split('|', '/')).ToList();
            if (said.Any(p => IsAfterGuests(p, name))) return false;
            var parts = said.Select(Words).Select(words => (Words: words, HasName: name.All(w => Found(w, words)))).ToList();
            // Beside its artist and the name, a part of its own is a note: "Nova Hale - Midnight Train - Harbor Sessions". But
            // "Nova Hale - Paper Boats" isn't "Nova Hale - Midnight Train", also with the label behind it.
            var hasArtist = Video.People.Count > 0 && (!IsOfficial(_song) || !videoTitle.TrimEnd().EndsWith(Video.People[^1], StringComparison.Ordinal));
            if (hasArtist && parts.Any(p => p.HasName)) parts.RemoveAll(p => !p.HasName);
            return parts.Any(p => Strays.Any(w => p.Words.Contains(w) && !(p.HasName && (UploadWords.Contains(w) || w.All(char.IsDigit)))));
        }

        /// <summary>"Performer - Song": what an official video is called whose "artist" is a label. The video names nobody else.</summary>
        private bool IsPerformers => IsOfficial(_song) && Video.People.All(p => Called(p).Overlaps(Called(Song.Name)));

        private List<string> InName()
        {
            var name = NameWords(Song.Name);
            var said = new[] { Video.Name, Video.Rest }.SelectMany(p => WithoutBrackets(Fold(p), Brackets).Split('|', '/')).ToList();
            // (Held against all words: "Turn It Off" has its "off".)
            bool HasName(string part) => Words(part) is var words && name.All(w => Found(w, words));
            var own = CoreWords(said.Select(p => UploadNote().Replace(p, " ")).FirstOrDefault(HasName) ?? said.FirstOrDefault(HasName) ?? string.Join(' ', said));
            if (said.Any(p => IsAfterGuests(p, name))) return [];
            return own.Any(IsCjk) ? [] : Strays.Where(w => own.Contains(w) && !UploadWords.Contains(w) && !w.All(char.IsDigit)).ToList();
        }

        /// <summary>"Nova Hale x Mira Stone Paper Love": no dash, but the artist first, the song last, and only guests between.
        /// (Not for a name of one word: "Nova Hale &amp; Mira Paper Love" isn't "Love".)</summary>
        private bool IsAfterGuests(string folded, List<string> name)
        {
            var pieces = SongMatching.Upload.Split(UploadNote().Replace(folded, " "));
            if (name.Count < 2 || pieces.Count < 2 || !_song.Artists.Any(a => Called(a.Name).Contains(OneName(pieces[0])))) return false;
            var last = NameWords(pieces[^1]).Where(w => !UploadWords.Contains(w) && !w.All(char.IsDigit)).ToList();
            return last.Count >= name.Count && last.TakeLast(name.Count).SequenceEqual(name);
        }

        /// <summary>The artist is named in the video's title or is its channel ("NovaHaleOfficial").</summary>
        public bool Names(IReadOnlyList<string> artist)
        {
            if (artist.Count > 1 && artist[0] == "the") artist = [.. artist.Skip(1)];
            if (artist.Count == 0) return false;
            if (artist.All(w => Found(w, _pool))) return true;
            var name = Glued(artist);
            return name.Length >= 3 && (_glued.StartsWith(name, StringComparison.Ordinal) || (name.Length >= 5 && _joined.Contains(name, StringComparison.Ordinal)));
        }

        public bool NamesAnArtist => Artists.Count == 0 || Artists.Any(Names) || Song.People.Any(p => Names(Words(Fold(p))));

        /// <summary>The artist's own channel (the producer's, the label's) uploads the real video.</summary>
        public bool IsTheirChannel(IEnumerable<List<string>> artists) =>
            artists.Any(x => Glued(x) is { Length: >= 3 } name && _glued.StartsWith(name, StringComparison.Ordinal));

        /// <summary>Why the video isn't of this song, or null, and what the title is worth. <c>IsOthers</c>: only the artist is missing.</summary>
        public (string? Why, int Value, bool IsOthers, List<List<string>> Artists) Fit() => IsUpload(_song) ? FitUpload() : FitSong();

        private (string? Why, int Value, bool IsOthers, List<List<string>> Artists) FitUpload()
        {
            (string?, int, bool, List<List<string>>) No(string why, bool others = false) => (why, 0, others, []);
            var want = CoreWords(WithoutCredits(_songTitle)).Distinct(StringComparer.Ordinal).ToList();
            if (want.Count == 0) return No("no words to match");
            List<string> pool = [.. _title, .. _channel];
            var misses = want.Count(w => !Found(w, pool));
            // A Japanese name and its romaji often stand side by side; a video may have only one of them.
            if (misses > (want.Count >= 3 ? 1 : 0)) return No($"title differs ({want.Count - misses} of {want.Count} words)");
            // The word it lacks isn't the song's whole name.
            var differs = Song.IsTranslated ? false
                : Song.IsOpen ? !IsCjkPair(Song.Name, Song.Rest) && !(Keeps(Song.Name, _pool, true) && Keeps(Song.Rest, _pool, true))
                : !Keeps(Song.Name, Words(Fold(Video.Own)), false) && !HasBoth && !IsInTitle;
            if (differs) return No("title differs (another song's name)");
            // Nobody but the uploader says whose song it is: another singer's "Night Sky" is another song.
            if (NamesOnlyOneThing(_song.Title) && !NamesAnArtist)
            {
                var said = Words(Fold(_songTitle));
                var together = string.Concat(said);
                // (Or both titles name the same two: "Night Sky Ida Brook" and "Ida Brook - Night Sky".)
                var isSame = Video.IsOpen && NameWords(Video.Name + " " + Video.Rest).All(w => Found(w, said));
                if (!isSame && !_video.Artists.Select(a => a.Name).Concat(Video.People).Any(p => Words(Fold(p)) is { Count: > 0 } words && words.All(said.Contains)
                        || Called(p).Any(n => n.Length >= 5 && together.Contains(n, StringComparison.Ordinal)))) return No("artist missing", others: true);
            }
            return (null, 60 - 10 * misses, false, []);
        }

        /// <summary>"Mira / Nova Hale - Paper Love" may name a guest first: a video that has both is of this song.</summary>
        private bool HasBoth => NameWords(Song.Rest) is { Count: > 0 } rest && Words(Fold(Video.Own)) is var said && rest.All(w => Found(w, said))
            && NameWords(Song.Name).All(w => Found(w, _pool));

        private static bool IsCjkPair(string a, string b) => IsCjk(WithoutBrackets(a, Brackets)) != IsCjk(WithoutBrackets(b, Brackets));

        private bool Keeps(string text, List<string> pool, bool mayBePeople)
        {
            var words = NameWords(text);
            var misses = words.Count(w => !Found(w, pool));
            if (misses == 0 || (mayBePeople && SongMatching.Upload.Split(Fold(text)).Any(p => Names(Words(p))))) return true;
            if (words.Any(IsCjk) != words.All(IsCjk)) return misses < words.Count;
            // "Lost in the Light" isn't "Lost in the Night": one word less, and another one more.
            var all = Words(Fold(_songTitle));
            return words.Count >= 3 && misses == 1 && NameWords(Video.Name).All(w => Found(w, all) || _channel.Contains(w) || UploadWords.Contains(w) || w.All(char.IsDigit));
        }

        /// <summary>"Nova Hale (Midnight Train)", "Nova Hale ft. Mira Paper Love": when a title's name is only the artist, the
        /// video's name may be what else it says.</summary>
        private bool IsInTitle => Song.People.Count == 0 && IsArtists(Song.Name)
            && Words(Fold(_songTitle)) is var said && NameWords(Video.Name + " " + Video.Rest).All(w => Found(w, said));

        private (string? Why, int Value, bool IsOthers, List<List<string>> Artists) FitSong()
        {
            List<List<string>> names = [NameWords(Song.Name)];
            // "夜 - Yoru": a video may give the romaji name only.
            if (Song.IsTranslated) names.Add(NameWords(Song.Rest));
            names.RemoveAll(n => n.Count == 0);
            // In an open title either part may be a person, also the video's.
            var said = Song.IsOpen ? _pool[..^_channel.Count] : Words(Fold(Video.Own));
            var isNamed = names.Any(n => n.All(w => Found(w, said))) || (!Song.IsOpen && (HasBoth || IsInTitle));
            if (!Song.IsOpen) return !isNamed ? ("title differs", 0, false, Artists) : NamesAnArtist ? (null, 60, false, Artists) : ("artist missing", 0, true, Artists);
            var hasRest = NameWords(Song.Rest).All(w => Found(w, said));
            // "Song - Theme" by its artist: with both, or the song's name alone. More than that is the performer's other song.
            if (isNamed && NamesAnArtist && !_isOther) return (null, 60, false, Artists);
            // "Performer - Song" on somebody else's channel.
            var performer = Words(Fold(Song.Name));
            if (IsPerformers && hasRest && Names(performer)) return (null, 50, false, [.. Artists, performer]);
            return isNamed && hasRest ? ("artist missing", 0, true, Artists) : ("title differs", 0, false, Artists);
        }

        /// <summary>For <see cref="OfficialFallback"/>: how many words of the song's name the video has, when it has more than
        /// half of them, no other name's, and is by the main artist (or the performer an open title names).</summary>
        public (int Hits, int Of)? Half()
        {
            if (Extras.Count > 0 || _isOther) return null;
            List<(string Name, List<string> By)> readings = [(Song.Name, Words(Fold(Performer(_song, Song))))];
            if (Song.IsOpen && IsPerformers) readings.Add((Song.Rest, Words(Fold(Song.Name))));
            var said = Song.IsOpen ? _pool[..^_channel.Count] : Words(Fold(Video.Own));
            foreach (var (name, by) in readings)
            {
                var words = NameWords(name);
                if (words.Any(w => !UploadWords.Contains(w))) words.RemoveAll(UploadWords.Contains);
                var hits = words.Count(w => Found(w, said));
                if (hits * 2 > words.Count && Names(by)) return (hits, words.Count);
            }
            return null;
        }
    }

    /// <summary>How well <paramref name="video"/> stands for <paramref name="song"/> as its Canvas: a pick, or why not. With
    /// <paramref name="otherSpeed"/>, the original's official video stands for a sped up or slowed song: the Canvas is silent.</summary>
    public static (Pick? Pick, string Why) Score(Track video, Track song, bool otherSpeed = false)
    {
        var kind = Kind(video);
        if (kind == Podcast) return (null, "podcast");
        if (Unusable(video.Title, video.Duration) is { } unusable) return (null, unusable);
        if (video.Artists.Any(a => IsVisualizerChannel(a.Name, song))) return (null, "visualizer");
        if (Unusable(string.Join(' ', video.Artists.Select(a => a.Name)), null) == "game play") return (null, "game play");
        var pair = new Pair(video, song);
        IReadOnlySet<string> wanted = otherSpeed ? new HashSet<string>() : pair.Wanted, have = pair.Have;
        if (otherSpeed && kind != Official) return (null, "other version, not official");
        if (!wanted.SetEquals(have)) return (null, $"other version ({string.Join(", ", wanted.Except(have).Concat(have.Except(wanted)).Order(StringComparer.Ordinal))})");
        double? difference = null;
        if (!otherSpeed && video.Duration is > 0 and var a && song.Duration is > 0 and var b)
        {
            difference = a - b;
            // Videos run longer than the song (intros, outros, a story before the music); a shorter one is another cut.
            if (a - b is < -20 or > 150) return (null, FormattableString.Invariant($"length {(a > b ? "+" : "")}{(int)(a - b)} s"));
        }
        var (no, value, _, artists) = pair.Fit();
        if (no is not null) return (null, no);
        // Nor is it when the name goes on and the length says nothing for it.
        if (pair.Extras.Count > 0 && (otherSpeed || difference is < -SameLength or > SameLength)) return (null, $"longer name ({string.Join(' ', pair.Extras.Take(5))})");
        var strays = pair.Strays;
        value -= 4 * Math.Min(strays.Count, 5);
        value += difference is { } d ? Math.Abs(d) switch { <= 3 => 20, <= 10 => 15, <= 30 => 8, <= 60 => 3, _ => 0 } : 5;
        value += kind switch { Official => 15, "MUSIC_VIDEO_TYPE_OFFICIAL_SOURCE_MUSIC" => 5, _ => 0 };
        var folded = Fold(Spelled(video.Title));
        var words = Words(folded);
        if (words.Any(w => w is "mv" or "pv" or "videoclip") || HasPhrase(words, ["music", "video"]) || HasPhrase(words, ["official", "video"])) value += 5;
        if (pair.IsTheirChannel(artists)) value += 10;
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
        var found = videos.ToList();
        var all = found.Where(v => v.ProviderID != song.ProviderID).DistinctBy(v => v.ProviderID).ToList();
        var picks = new List<Pick>();
        // The song plays from this very video and didn't say so (its kind was missing): nothing fits better. One that did say
        // so was tried before anything was searched.
        if (OwnVideoProblem(song) is not null && found.Find(v => v.ProviderID == song.ProviderID && OwnVideoProblem(v) is null) is { } own)
            picks.Add(new Pick(own, 1000, "the song's own video"));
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
    /// the song with most of its words and nothing else, and a live or remixed video for a studio song is still another
    /// version.</summary>
    public static Pick? OfficialFallback(IEnumerable<Track> videos, Track song)
    {
        if (IsUpload(song) || song.Artists.Count == 0) return null;
        foreach (var video in videos)
        {
            if (video.ProviderID == song.ProviderID || Kind(video) != Official) continue;
            if (Unusable(video.Title, video.Duration) is not null || video.Artists.Any(a => IsVisualizerChannel(a.Name, song))) continue;
            var pair = new Pair(video, song);
            if (pair.Have.Except(pair.Wanted).Any()) continue;
            if (video.Duration is > 0 and var a && song.Duration is > 0 and var b && (a - b < -45 || a - b > 300)) continue;
            if (pair.Half() is var (hits, of)) return new Pick(video, 59, $"first official video ({hits} of {of} words)");
        }
        return null;
    }

    // MARK: The chooser

    /// <summary>Where a video that is no pick stands in the chooser: the song at another length (1), as another recording or
    /// with its lyrics (2), somebody else's song of that name (3), everything else (4).</summary>
    private static int Place(Track video, Track song)
    {
        var pair = new Pair(video, song);
        var isSameKind = pair.Wanted.SetEquals(pair.Have) && Unusable(video.Title, null) is null;
        var (why, _, isOthers, _) = pair.Fit();
        var isLonger = isSameKind && pair.Extras.Count > 0 && Math.Abs((video.Duration ?? 0) - (song.Duration ?? 0)) > SameLength;
        return isLonger ? 4 : why is null ? isSameKind ? 1 : 2 : isOthers ? 3 : 4;
    }

    /// <summary>The chooser's list: the videos that fit the song first, best first; then its other videos, and the artist's
    /// other songs last, each as YouTube gave them.</summary>
    public static IReadOnlyList<Track> Sorted(IReadOnlyList<Track> videos, Track song)
    {
        var best = Rank(videos, song).Picks.Select(p => p.Video).ToList();
        var ids = best.Select(v => v.ProviderID).ToHashSet(StringComparer.Ordinal);
        return [.. best, .. videos.Where(v => !ids.Contains(v.ProviderID)).OrderBy(v => Place(v, song))];
    }

    /// <summary>The chooser's search, sorted. Its own first words (<see cref="Query(Track)"/>) that give no video of the song
    /// are followed by the second ones (<see cref="Queries"/>), when the budget for extras has room and
    /// <paramref name="isWanted"/> still says so; what the listener typed is searched for as it is.</summary>
    public static async Task<IReadOnlyList<Track>> SearchAsync(string wanted, Track song, Func<string, Task<IReadOnlyList<Track>>> search, Func<bool>? isWanted = null)
    {
        // (Back on the caller's thread after each search: isWanted reads its text box.)
        var found = await search(wanted);
        var queries = Queries(song);
        if (queries.Count > 1 && wanted == queries[0] && Rank(found, song).Picks.Count == 0 && !found.Any(v => Place(v, song) <= 2)
            && isWanted?.Invoke() != false && YouTubeRequests.TryExtra(YouTubeExtra.Canvas))
        {
            try
            {
                found = [.. found.Concat(await search(queries[1])).DistinctBy(v => v.ProviderID)];
            }
            catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException)
            {
                // The first answer still shows.
            }
        }
        return Sorted(found, song);
    }

    /// <summary>Whether the playing song is itself a video worth trying first (an official video, or an upload that isn't a
    /// lyric video or an hour-long loop); null when it is, else why not.</summary>
    public static string? OwnVideoProblem(Track song)
    {
        if (song.Provider != ProviderId.YouTubeMusic || Kind(song) is not { } kind) return "not a video";
        return kind is ArtTrack or Podcast ? "song without video" : Unusable(song.Title, song.Duration);
    }
}
