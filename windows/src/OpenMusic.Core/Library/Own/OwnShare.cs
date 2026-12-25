namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnShare.swift; both run Fixtures/own-files.json, standIns and canvases.

/// <summary>Where an own song's Canvas may come from (<see cref="OwnShare.Canvas"/>).</summary>
public enum OwnCanvas
{
    /// <summary>Nowhere: there is none.</summary>
    None,
    /// <summary>Only from this device: nobody is asked.</summary>
    Saved,
    /// <summary>Looked for as for any song.</summary>
    Look,
}

/// <summary>The service's song a file is matched to, where the file itself can't go (docs/own-files.md, "Matching").</summary>
public static class OwnShare
{
    /// <summary>The match's id in an own song's <see cref="Track.Extra"/>: what a device that knows nothing else falls back
    /// on.</summary>
    public const string LinkKey = "own.link";

    /// <summary>What plays when the file isn't here: the match with the listener's title and cover, marked as every stand-in
    /// is. Null without a match: nothing is looked for then.</summary>
    public static Track? StandIn(Track song, OwnMatch? match) => match?.Song is { IsOwn: false } copy ? StandIns.StandIn(copy, song) : null;

    /// <summary><paramref name="copy"/>, the match or what plays in its place, standing in for one of the listener's files. It
    /// keeps the match's id (<see cref="LinkKey"/>): a download of the match is found under that.</summary>
    public static Track StandIn(Track song, Track copy, Track match)
    {
        var stand = StandIns.StandIn(copy, song);
        return stand with { Extra = new Dictionary<string, string>(stand.Extra) { [LinkKey] = match.Id } };
    }

    /// <summary>A song of <see cref="ProviderId.Local"/> plays from its match at once when its file isn't here, and only then. The
    /// main service has no say in it.</summary>
    public static bool PlaysElsewhere(bool isHere, OwnMatch? match) => !isHere && Shared(match) is not null;

    /// <summary>What links, <c>.songless</c> files, Discord and Overtone say: the service's song itself. Null without a match:
    /// there is nothing to share.</summary>
    public static Track? Shared(OwnMatch? match) => match?.Song is { IsOwn: false } song ? song : null;

    /// <summary>The match a song brought along (<see cref="LinkKey"/>), with the song's own names: only its id is known.</summary>
    public static OwnMatch? Brought(Track song)
    {
        if (!song.IsOwn || song.Extra.GetValueOrDefault(LinkKey) is not { } link || link.IndexOf(':') is not (> 0 and var colon) || link.Length == colon + 1
            || ProviderIdExtensions.ParseService(link[..colon]) is not { } service) return null;
        var pictures = song.Artwork?.Images.Where(i => OwnCover.IsWeb(i.Url)).ToList() ?? [];
        return new OwnMatch(new Track
        {
            Provider = service, ProviderID = link[(colon + 1)..], Title = song.Title, Artists = [.. song.Artists.Select(a => new ArtistRef(null, a.Name))],
            Album = song.Album is { } album ? new AlbumRef(null, album.Title) : null, Duration = song.Duration, Artwork = pictures.Count > 0 ? new Artwork(pictures) : null,
        }, ByHand: false, At: 0);
    }

    /// <summary>Where the Canvas of one of the listener's files (or of what stands in for one) may come from.</summary>
    /// <param name="isChosen">The listener chose one.</param>
    /// <param name="hasArtist">Without one the video of any song of that name would be found.</param>
    /// <param name="isRemoved">They took the match away.</param>
    /// <param name="looksUp">Look Up Online is on.</param>
    public static OwnCanvas Canvas(bool isChosen, bool hasArtist, bool isRemoved, bool looksUp, bool isPrivate)
    {
        if (!isChosen && (!hasArtist || isRemoved)) return OwnCanvas.None;
        if (isPrivate) return OwnCanvas.Saved;
        return isChosen || looksUp ? OwnCanvas.Look : OwnCanvas.Saved;
    }

    /// <summary>One of the listener's files, or a service's song that stands in for one: neither is ever downloaded.</summary>
    public static bool IsOwnOrFor(Track track) =>
        track.IsOwn || track.Extra.GetValueOrDefault("substituteFor")?.StartsWith(OwnSong.IdPrefix, StringComparison.Ordinal) == true;
}
