namespace OpenMusic.Core.Support;

/// <summary>
/// "Bohemian Rhapsody von Queen", "das Album Discovery", "songs by Queen": what somebody asked to hear, taken apart, and
/// the candidate that fits it best, for <c>songless://play?q=</c> (iOS <c>MusicRequest.swift</c>). The cases of both are
/// Tests/SonglessLogicTests/Fixtures/music-requests.json.
/// </summary>
public sealed record MusicRequest
{
    public enum Kind { Any, Song, Artist, Album, Playlist, Liked, Downloads, Anything }

    public Kind Wanted { get; private init; }
    /// <summary>The name asked for, without "the album" or "songs by".</summary>
    public string Name { get; private init; } = "";
    /// <summary>Whose it is, from "… von …" or "… by …".</summary>
    public string? By { get; private init; }
    /// <summary>The words as they came (spoken: without "play" and the app's name).</summary>
    public string Words { get; private init; } = "";

    private MusicRequest() { }

    /// <param name="text">What was asked for.</param>
    /// <param name="spoken">An answer by voice, which can hold "play …" and "… on Songless"; typed words are taken as they
    /// are ("Play Hard" is a song).</param>
    /// <returns>Null when there are no words in it.</returns>
    public static MusicRequest? Parse(string text, bool spoken = false)
    {
        var rest = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.', ',', '!', '?', '"', '“', '”', '„', '\'');
        if (spoken)
        {
            rest = Dropping(Verbs, rest) ?? rest;
            rest = Dropping(Places, rest) ?? rest;
            foreach (var ending in Endings)
            {
                if (!rest.ToLowerInvariant().EndsWith(" " + ending, StringComparison.Ordinal)) continue;
                rest = rest[..^(ending.Length + 1)];
                break;
            }
        }
        if (!rest.Any(char.IsLetterOrDigit)) return null;
        var plain = rest.ToLowerInvariant();
        foreach (var (special, names) in Special)
            if (names.Contains(plain)) return new MusicRequest { Wanted = special, Name = rest, Words = rest };
        var kind = Kind.Any;
        var name = rest;
        foreach (var (what, prefixes) in Kinds)
        {
            // "Song 2" is a title, not the song called "2".
            if (Dropping(prefixes, rest) is not { } after || after.Count(char.IsLetter) < 2) continue;
            (kind, name) = (what, after);
            break;
        }
        // "Title by Artist": the last one counts ("Stand by Me by Ben E. King").
        string? by = null;
        var lower = name.ToLowerInvariant();
        if (kind != Kind.Artist)
        {
            var (from, to) = (-1, 0);
            foreach (var mark in ByMarks)
            {
                var at = lower.LastIndexOf(mark, StringComparison.Ordinal);
                if (at > 0 && at + mark.Length < lower.Length && at > from) (from, to) = (at, at + mark.Length);
            }
            if (from > 0) (name, by) = (name[..from], name[to..]);
        }
        return new MusicRequest { Wanted = kind, Name = name, By = by, Words = rest };
    }

    /// <summary>What to ask the services for.</summary>
    public string Query => By is { } by ? $"{Name} {by}" : Name;

    // MARK: The best match

    /// <param name="What">Song, Artist, Album or Playlist.</param>
    /// <param name="IsTop">The service's own first choice.</param>
    /// <param name="IsOwn">One of the listener's Songless playlists.</param>
    public sealed record Candidate(Kind What, string Title, string Artists = "", bool IsTop = false, bool IsOwn = false);

    /// <summary>The candidate that fits best, or -1 when there is none to play. Own playlists need a fitting name; when
    /// nothing fits by name, the service's own order decides (it knows typing errors and nicknames).</summary>
    public int Best(IReadOnlyList<Candidate> candidates)
    {
        var (best, top) = (-1, 0);
        for (var i = 0; i < candidates.Count; i++)
            if (Score(candidates[i]) is { } score && score > top) (best, top) = (i, score);
        if (best >= 0) return best;
        int First(Func<Candidate, bool> fits)
        {
            for (var i = 0; i < candidates.Count; i++) if (!candidates[i].IsOwn && fits(candidates[i])) return i;
            return -1;
        }
        foreach (var fits in new Func<Candidate, bool>[] { c => c.What == Wanted, c => c.IsTop, c => c.What == Kind.Song, _ => true })
            if (First(fits) is >= 0 and var found) return found;
        return -1;
    }

    /// <summary>How well a candidate fits; null when its name has nothing to do with the request.</summary>
    private int? Score(Candidate candidate)
    {
        var title = SongMatching.Normalize(candidate.Title);
        var artists = SongMatching.Normalize(candidate.Artists);
        var (want, whole) = (SongMatching.Normalize(Name), SongMatching.Normalize(Words));
        var whose = By is { } by ? SongMatching.Normalize(by) : "";
        if (want.Length == 0 || title.Length == 0) return null;
        var both = title + " " + artists;
        int score;
        var fitsWhose = true;
        if (title == whole) score = 100;
        else if (title == want)
        {
            score = 95;
            fitsWhose = whose.Length == 0 || Contains(artists, whose);
        }
        else if (Contains(title, want))
        {
            score = 60;
            fitsWhose = whose.Length == 0 || Contains(artists, whose);
        }
        else if (artists.Length > 0 && (Contains(both, whole) || Contains(both, want)))
        {
            // "Queen Bohemian Rhapsody", or an artist's song when the artist was asked for.
            score = Wanted == Kind.Artist ? 40 : 55;
            fitsWhose = whose.Length == 0 || Contains(both, whose);
        }
        else return null;
        if (!fitsWhose) score -= 45;
        if (Wanted != Kind.Any)
        {
            if (candidate.What == Wanted) score += 50;
            else if (Wanted != Kind.Artist || candidate.What != Kind.Song) score -= 50;
        }
        score += candidate.What switch
        {
            Kind.Playlist => candidate.IsOwn ? 8 : 0,
            Kind.Artist => 6,
            Kind.Song => 5,
            Kind.Album => 3,
            _ => 0,
        };
        if (candidate.IsTop) score += 10;
        return score > 0 ? score : null;
    }

    /// <summary>Whether every word of <paramref name="part"/> is in <paramref name="text"/>.</summary>
    private static bool Contains(string text, string part)
    {
        var have = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return part.Length > 0 && part.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(have.Contains);
    }

    // MARK: Words (English, German, Polish)

    private static string? Dropping(string[] prefixes, string text)
    {
        var lower = text.ToLowerInvariant();
        foreach (var prefix in prefixes)
            if (lower.StartsWith(prefix + " ", StringComparison.Ordinal)) return text[(prefix.Length + 1)..];
        return null;
    }

    private static readonly string[] Verbs =
    [
        "kannst du mir", "kannst du", "spiel mir", "spiele mir", "spiel", "spiele", "play me", "play", "puść mi", "puść", "zagraj mi", "zagraj",
        "włącz mi", "włącz", "odtwórz",
    ];

    private static readonly string[] Places =
    [
        "auf songless", "in songless", "mit songless", "on songless", "w songless",
    ];

    private static readonly string[] Endings =
    [
        "auf songless abspielen", "in songless abspielen", "mit songless abspielen", "auf songless spielen", "in songless spielen", "auf songless",
        "in songless", "mit songless", "on songless", "with songless", "using songless", "w songless", "z songless", "abspielen", "vorspielen",
    ];

    private static readonly string[] ByMarks =
    [
        " von ", " by ", " autorstwa ", " zespołu ", " od ",
    ];

    private static readonly (Kind, string[])[] Kinds =
    [
        (Kind.Playlist,
        [
            "meine playlist", "die playlist", "my playlist", "the playlist", "moją playlistę", "moja playlista", "playlistę", "playlista",
            "playlist",
        ]),
        (Kind.Album,
        [
            "das album", "the album", "album",
        ]),
        (Kind.Artist,
        [
            "musik von", "lieder von", "songs von", "etwas von", "was von", "den künstler", "die künstlerin", "die band", "music by", "songs by",
            "something by", "the artist", "the band", "piosenki zespołu", "utwory zespołu", "muzykę zespołu", "coś zespołu", "piosenki", "utwory",
            "künstler", "artist",
        ]),
        (Kind.Song,
        [
            "das lied", "den song", "den titel", "the song", "piosenkę", "utwór", "lied", "song",
        ]),
    ];

    private static readonly (Kind, string[])[] Special =
    [
        (Kind.Liked,
        [
            "meine lieblingssongs", "lieblingssongs", "meine lieblingslieder", "lieblingslieder", "meine likes", "liked songs", "my liked songs",
            "my favorites", "my favourites", "favorites", "favourites", "ulubione", "moje ulubione", "ulubione utwory", "polubione utwory",
            "polubione",
        ]),
        (Kind.Downloads,
        [
            "meine downloads", "downloads", "my downloads", "heruntergeladene songs", "downloaded songs", "pobrane", "moje pobrane",
            "pobrane utwory",
        ]),
        (Kind.Anything,
        [
            "musik", "etwas", "irgendwas", "irgendetwas", "egal", "egal was", "was du willst", "music", "some music", "something", "anything",
            "whatever", "muzykę", "muzyka", "coś", "cokolwiek", "obojętnie",
        ]),
    ];
}
