using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>Why a cover didn't come.</summary>
public enum ArtworkFailure
{
    /// <summary>The server has no such picture (404, 410): it isn't asked for it again.</summary>
    Missing,
    /// <summary>Something came that is no picture, or one too big: another size may be fine.</summary>
    Broken,
    /// <summary>No connection, a timeout, a busy server: it may work in a moment.</summary>
    Passing,
}

/// <summary>
/// What to ask for next while a cover doesn't come: another size when the one picked doesn't exist or isn't a picture, the
/// same one after a growing wait when the failure may pass, and the other sizes once at the very end. Then it's over, until
/// the network comes back or the cover is wanted anew. The iPhone's twin is Sources/SonglessLogic/ArtworkPlan.swift; both
/// run the cases in Tests/SonglessLogicTests/Fixtures/artwork-plan.json.
/// </summary>
public sealed class ArtworkPlan
{
    /// <summary>Seconds before each new try.</summary>
    public static IReadOnlyList<double> Waits { get; } = [1, 3, 10, 30];

    private readonly List<Uri> _left;
    private readonly HashSet<Uri> _broken = [];
    private int _tries;
    private bool _last;

    /// <param name="addresses">The size picked, then the others, best first (<see cref="ArtworkSizes.Order"/>).</param>
    public ArtworkPlan(IEnumerable<Uri> addresses)
    {
        _left = [.. addresses];
        Next = _left.FirstOrDefault();
    }

    /// <summary>The address to ask for; null: it's over.</summary>
    public Uri? Next { get; private set; }

    /// <summary>Seconds to wait before asking.</summary>
    public double Wait { get; private set; }

    /// <summary>None of its sizes exists: nothing to ask for ever again.</summary>
    public bool IsHopeless => _left.Count == 0;

    public void Failed(ArtworkFailure failure)
    {
        if (Next is not { } asked) return;
        Wait = 0;
        var at = _left.IndexOf(asked);
        if (failure == ArtworkFailure.Passing && !_last && _tries < Waits.Count)
        {
            Wait = Waits[_tries++];
            return;
        }
        if (failure == ArtworkFailure.Passing) _last = true;
        if (failure == ArtworkFailure.Missing) _left.RemoveAt(at);
        else at++;
        if (failure == ArtworkFailure.Broken) _broken.Add(asked);
        Next = _left.Skip(at).FirstOrDefault(a => !_broken.Contains(a));
    }

    /// <summary>The network is back, or the cover is wanted anew: from the start, without what doesn't exist.</summary>
    public void StartOver()
    {
        _broken.Clear();
        (_tries, _last, Wait) = (0, false, 0);
        Next = _left.FirstOrDefault();
    }

    public static ArtworkFailure FailureOf(int status) => status is 404 or 410 ? ArtworkFailure.Missing : ArtworkFailure.Passing;
}

/// <summary>The other sizes of a cover. YouTube offers its thumbnails by name without saying which of them exist: many videos
/// have no <c>sddefault</c>, the one a large player asks for.</summary>
public static partial class ArtworkSizes
{
    /// <summary>More than this many aren't tried.</summary>
    public const int Most = 4;

    /// <summary><paramref name="asked"/>, then what comes closest: the next larger ones, then the smaller ones, largest first.
    /// <paramref name="given"/> are the artwork's own sizes; without them the ones its server is known to have by name.</summary>
    public static IReadOnlyList<Uri> Order(Uri asked, IReadOnlyList<ArtworkImage>? given = null)
    {
        var others = given is { Count: > 1 } && given.Any(i => i.Url == asked) ? given : Named(asked);
        var width = others.FirstOrDefault(i => i.Url == asked)?.Width ?? 0;
        return [.. others.Where(i => i.Url != asked && i.Url.IsAbsoluteUri && i.Url.Scheme is "https" or "http")
            .OrderBy(i => (i.Width ?? 0) > width ? 0 : 1).ThenBy(i => (i.Width ?? 0) > width ? i.Width : -(i.Width ?? 0))
            .Select(i => i.Url).Prepend(asked).Distinct().Take(Most)];
    }

    private static readonly int[] GoogleSizes = [60, 120, 226, 544, 1080];
    private static readonly (string Name, int Width)[] VideoSizes = [("mqdefault", 320), ("hqdefault", 480), ("sddefault", 640)];
    private static readonly (string Name, int Width)[] CloudSizes = [("t67x67", 67), ("large", 100), ("t300x300", 300), ("t500x500", 500)];

    /// <summary>The sizes a server keeps under names that follow from one another, the asked one with its width.</summary>
    private static List<ArtworkImage> Named(Uri asked)
    {
        if (!asked.IsAbsoluteUri) return [];
        var (text, host) = (asked.OriginalString, asked.Host);
        var found = new List<ArtworkImage>();
        void Add(string address, int width)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var url)) found.Add(new ArtworkImage(url, width));
        }
        if (On(host, "ytimg.com") && Video().Match(text) is { Success: true } video)
        {
            // The large ones not every video has: only ever asked for by name.
            if (video.Groups[3].Value is "maxresdefault" or "hq720") found.Add(new ArtworkImage(asked, 1280));
            foreach (var (name, width) in VideoSizes) Add($"{video.Groups[1].Value}/vi/{video.Groups[2].Value}/{name}.jpg", width);
        }
        else if ((On(host, "googleusercontent.com") || On(host, "ggpht.com")) && Google().Match(text) is { Success: true } google)
        {
            var width = int.Parse(google.Groups[2].Success ? google.Groups[2].Value : google.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            found.Add(new ArtworkImage(asked, width));
            foreach (var size in GoogleSizes)
                if (size != width) Add(google.Groups[1].Value + (google.Groups[2].Success ? $"=w{size}-h{size}" : $"=s{size}") + google.Groups[4].Value, size);
        }
        else if (On(host, "sndcdn.com") && Cloud().Match(text) is { Success: true } cloud)
        {
            foreach (var (name, width) in CloudSizes) Add($"{cloud.Groups[1].Value}-{name}.{cloud.Groups[3].Value}", width);
        }
        return found;
    }

    private static bool On(string host, string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);

    [GeneratedRegex(@"^(https?://[^/]+)/vi(?:_webp)?/([^/?]+)/([a-z0-9]+)\.")]
    private static partial Regex Video();
    [GeneratedRegex(@"^([^=]+)=(?:w([0-9]{1,5})-h[0-9]{1,5}|s([0-9]{1,5}))((?:-[^=/?]*)?)$")]
    private static partial Regex Google();
    [GeneratedRegex(@"^(.+)-(t67x67|large|t300x300|t500x500|crop|original)\.([a-z]+)$")]
    private static partial Regex Cloud();
}
