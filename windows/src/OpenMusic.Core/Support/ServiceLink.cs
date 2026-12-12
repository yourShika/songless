namespace OpenMusic.Core.Support;

/// <summary>What a shared Spotify, YouTube (Music) or SoundCloud link points at (Swift: <c>ServiceLink</c>).</summary>
public abstract record ServiceLink
{
    private ServiceLink() { }

    public enum Kind { Track, Album, Playlist, Artist }

    /// <summary>A song, album, playlist or artist by its service's id.</summary>
    public sealed record Item(Kind What, ProviderId Service, string Id) : ServiceLink;

    /// <summary>A soundcloud.com page: SoundCloud itself says what it is.</summary>
    public sealed record SoundCloudPage(Uri Url) : ServiceLink;

    /// <summary>A short link (spotify.link, on.soundcloud.com, …) that has to be followed first.</summary>
    public sealed record Short(Uri Url) : ServiceLink;

    /// <summary>The first link in <paramref name="text"/> (a pasted message often has words around it), or null.</summary>
    public static ServiceLink? Find(string text)
    {
        var trimmed = text.Trim();
        if (Parse(trimmed) is { } link) return link;
        foreach (var word in trimmed.Split([' ', '\t', '\r', '\n', '"', '<', '>'], StringSplitOptions.RemoveEmptyEntries))
            if (Parse(word) is { } found) return found;
        return null;
    }

    public static ServiceLink? Parse(string text)
    {
        // spotify:track:ID
        var parts = text.Split(':');
        if (parts.Length == 3 && parts[0] == "spotify" && Spotify(parts[1], parts[2]) is { } uri) return uri;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.IsFile || url.Scheme.Length == 0) return null;
        return Parse(url);
    }

    public static ServiceLink? Parse(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        if (host.Length == 0) return null;
        var path = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var query = Query(url);
        string? Value(string name) => query.TryGetValue(name, out var v) && v.Length > 0 ? v : null;

        switch (host)
        {
            // Share Links' own link: the page it carries.
            case "open" when url.Scheme is "songless" or "openmusic":
                return Value("url") is { } page ? Parse(page) : null;
            case "open.spotify.com" or "play.spotify.com":
            {
                // /intl-de/track/ID
                var rest = path.Length > 0 && path[0].StartsWith("intl-", StringComparison.Ordinal) ? path[1..] : path;
                return rest.Length >= 2 ? Spotify(rest[0], rest[1]) : null;
            }
            case "spotify.link" or "spotify.app.link" or "on.soundcloud.com" or "snd.sc":
                return new Short(url);
            case "youtu.be":
                return path.Length > 0 ? new Item(Kind.Track, ProviderId.YouTubeMusic, path[0]) : null;
            case "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com":
                switch (path.FirstOrDefault())
                {
                    case "watch":
                        if (Value("v") is { } v) return new Item(Kind.Track, ProviderId.YouTubeMusic, v);
                        return Value("list") is { } list ? new Item(Kind.Playlist, ProviderId.YouTubeMusic, list) : null;
                    case "shorts" or "embed" or "live":
                        return path.Length >= 2 ? new Item(Kind.Track, ProviderId.YouTubeMusic, path[1]) : null;
                    case "playlist":
                        return Value("list") is { } id ? new Item(Kind.Playlist, ProviderId.YouTubeMusic, id) : null;
                    case "browse":
                        if (path.Length < 2) return null;
                        var browse = path[1];
                        if (browse.StartsWith("MPREb_", StringComparison.Ordinal)) return new Item(Kind.Album, ProviderId.YouTubeMusic, browse);
                        if (browse.StartsWith("VL", StringComparison.Ordinal)) return new Item(Kind.Playlist, ProviderId.YouTubeMusic, browse[2..]);
                        if (browse.StartsWith("UC", StringComparison.Ordinal)) return new Item(Kind.Artist, ProviderId.YouTubeMusic, browse);
                        return null;
                    case "channel":
                        return path.Length >= 2 ? new Item(Kind.Artist, ProviderId.YouTubeMusic, path[1]) : null;
                    default:
                        return null;
                }
            case "soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com":
                if (path.Length == 0 || path[0] is "discover" or "search" or "you" or "stream" or "upload") return null;
                return new SoundCloudPage(new Uri("https://soundcloud.com/" + string.Join('/', path.Select(Uri.EscapeDataString))));
            default:
                return null;
        }
    }

    private static Item? Spotify(string kind, string id)
    {
        id = id.Split('?')[0];
        if (id.Length == 0 || !id.All(char.IsLetterOrDigit)) return null;
        return kind switch
        {
            "track" => new Item(Kind.Track, ProviderId.Spotify, id),
            "album" => new Item(Kind.Album, ProviderId.Spotify, id),
            "playlist" => new Item(Kind.Playlist, ProviderId.Spotify, id),
            "artist" => new Item(Kind.Artist, ProviderId.Spotify, id),
            _ => null,
        };
    }

    /// <summary>A URL's query as name → value (decoded; the first of a repeated name).</summary>
    public static Dictionary<string, string> Query(Uri url)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = url.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var name = Decode(eq < 0 ? pair : pair[..eq]);
            var value = eq < 0 ? "" : Decode(pair[(eq + 1)..]);
            output.TryAdd(name, value);
        }
        return output;
    }

    private static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    /// <summary>The service the link is for.</summary>
    public ProviderId Provider => this switch
    {
        Item i => i.Service,
        SoundCloudPage => ProviderId.SoundCloud,
        Short s => s.Url.Host.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? ProviderId.Spotify : ProviderId.SoundCloud,
        _ => throw new InvalidOperationException(),
    };
}
