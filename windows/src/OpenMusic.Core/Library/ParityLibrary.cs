using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// What the listener took out of History stays out: Spotify's recently played would bring it back otherwise (iOS
/// <c>HistoryForgetting</c>, <c>history.clearedAt</c> and <c>history.forgotten</c>). History keeps one entry per song,
/// so removing a song forgets its Spotify plays up to then (and 10 minutes after: Spotify's time of a play can differ
/// from ours by a few minutes), not only the one shown.
/// </summary>
public sealed class HistoryForgetting
{
    public static readonly TimeSpan Slack = TimeSpan.FromMinutes(10);
    public const int MaxForgotten = 300;

    /// <summary>Unix seconds of the last Clear History; plays at or before it stay out.</summary>
    [JsonPropertyName("clearedAt")] public double ClearedAt { get; set; }
    /// <summary>"&lt;track id&gt;@&lt;unix seconds&gt;", newest last.</summary>
    [JsonPropertyName("forgotten")] public List<string> Forgotten { get; set; } = [];

    public void Forget(IEnumerable<PlayedTrack> entries)
    {
        Forgotten.AddRange(entries.Select(e => $"{e.Track.Id}@{e.PlayedAt.ToUnixTimeSeconds()}"));
        if (Forgotten.Count > MaxForgotten) Forgotten.RemoveRange(0, Forgotten.Count - MaxForgotten);
    }

    public void ForgetAll(DateTimeOffset now)
    {
        ClearedAt = now.ToUnixTimeSeconds();
        Forgotten.Clear();
    }

    public bool IsForgotten(PlayedTrack play)
    {
        var at = play.PlayedAt.ToUnixTimeSeconds();
        if (at <= ClearedAt) return true;
        foreach (var id in Forgotten)
        {
            var sign = id.LastIndexOf('@');
            if (sign <= 0 || !string.Equals(id[..sign], play.Track.Id, StringComparison.Ordinal)) continue;
            // The iPhone writes fractions of a second ("…@1765432100.25").
            if (double.TryParse(id[(sign + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var removed)
                && at <= removed + Slack.TotalSeconds) return true;
        }
        return false;
    }
}

/// <summary>An album, a service's playlist or a Songless playlist whose new songs download by themselves (Keep
/// Downloaded; iOS <c>KeptCollection</c>). Its id is the iPhone's: <c>mix:&lt;UUID&gt;</c>, or the item's id.</summary>
public sealed record KeptCollection
{
    /// <summary>"album", "playlist" or "mix".</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("provider")] public string? Provider { get; init; }
    [JsonPropertyName("providerID")] public string ProviderID { get; init; } = "";
    [JsonPropertyName("title")] public string Title { get; init; } = "";

    [JsonIgnore]
    public string Id => Kind == "mix" ? "mix:" + ProviderID.ToUpperInvariant() : $"{Kind}:{Provider}:{ProviderID}";

    public static KeptCollection Of(Album album) => new() { Kind = "album", Provider = album.Provider.RawValue(), ProviderID = album.ProviderID, Title = album.Title };
    public static KeptCollection Of(Playlist playlist) => new() { Kind = "playlist", Provider = playlist.Provider.RawValue(), ProviderID = playlist.ProviderID, Title = playlist.Title };
    public static KeptCollection Of(Mix mix) => new() { Kind = "mix", ProviderID = mix.Id.ToString(), Title = mix.Title };

    [JsonIgnore] public ProviderId? Service => Provider is null ? null : ProviderIdExtensions.Parse(Provider);
}

/// <summary>How a downloaded collection stands: how many of its playable songs are saved, waiting or downloading. The listener's
/// own files don't count (<see cref="OwnShare.IsOwnOrFor"/>): with nothing else there is no row and no menu item.</summary>
public readonly record struct CollectionDownloads(int Done, int Busy, int Total)
{
    public bool IsComplete => Total > 0 && Done == Total;
    public bool IsDownloading => Busy > 0;

    public static CollectionDownloads Of(IEnumerable<Track> tracks, Func<Track, bool> isDownloaded, Func<Track, bool> isPending)
    {
        int done = 0, busy = 0, total = 0;
        foreach (var t in tracks)
        {
            if (!t.IsPlayable || OwnShare.IsOwnOrFor(t)) continue;
            total++;
            if (isDownloaded(t)) done++;
            else if (isPending(t)) busy++;
        }
        return new(done, busy, total);
    }

    /// <summary>The songs Download and Keep Downloaded may put into the queue.</summary>
    public static IEnumerable<Track> Downloadable(IEnumerable<Track> tracks) => tracks.Where(t => !OwnShare.IsOwnOrFor(t));
}

public static class MixSharing
{
    /// <summary>A Songless playlist has no page on the web: it shares as its title and its songs, each with its link
    /// (iOS <c>Mix.shareText</c>).</summary>
    /// <param name="matchOf">The service's song one of the listener's files stands for (<see cref="OwnShare.Shared"/>): its link.</param>
    public static string ShareText(Mix mix, Func<Track, Track?>? matchOf = null)
    {
        var lines = mix.Tracks.Select(track =>
        {
            var name = track.Artists.Count == 0 ? track.Title : $"{track.Title} — {track.ArtistLine}";
            return WebLinks.For(MediaItem.Of(track.IsOwn ? matchOf?.Invoke(track) ?? track : track)) is { } url ? $"{name} {url.AbsoluteUri}" : name;
        });
        return string.Join("\n", new[] { mix.Title, "" }.Concat(lines));
    }

    /// <summary>The name Save Queue as Playlist gives (iOS LyricsAndQueue): "&lt;context&gt; Queue" when the queue came from
    /// an album or playlist, else "Queue of &lt;date&gt;". <paramref name="format"/> fills in the localized text.</summary>
    public static string QueueTitle(PlaybackContext? context, DateTimeOffset now, Func<string, string> ofContext, Func<DateTimeOffset, string> ofDate) =>
        context is { Kind: not PlaybackContextKind.Autoplay, Title.Length: > 0 } c ? ofContext(c.Title) : ofDate(now);
}
