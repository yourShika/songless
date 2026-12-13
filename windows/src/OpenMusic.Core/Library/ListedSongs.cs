using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>Songs from a list to look up (a text, a screenshot), not from a service: <see cref="ConvertSession"/> searches
/// for them, first on the service a song's link names, and remembers the choice by artist and title. Port of
/// <c>Track(listed:)</c> in Sources/SonglessLogic/SongListText.swift.</summary>
public static class ListedSongs
{
    private const string TextPrefix = "text:";
    private const string LinkedKey = "listedID";

    public static Track Of(PlaylistFileEntry entry, ProviderId service) => new()
    {
        ProviderID = TextPrefix + (entry.Artist + "|" + entry.Title).ToLowerInvariant() + (entry.Title.Length == 0 ? entry.Link : ""),
        Provider = entry.LinkedService ?? service,
        Title = entry.Title.Length == 0 ? entry.Link : entry.Title,
        Artists = entry.Target(service).Artists,
        Album = entry.Album.Length == 0 ? null : new AlbumRef(null, entry.Album),
        Duration = entry.Duration,
        Extra = entry.LinkedId is { } id ? new Dictionary<string, string> { [LinkedKey] = id } : new Dictionary<string, string>(),
    };

    extension(PlaylistFileEntry entry)
    {
        /// <summary>The song's id on <see cref="PlaylistFileEntry.LinkedService"/>, when the link names one (YouTube's
        /// <c>v</c>, Spotify's track).</summary>
        public string? LinkedId
        {
            get
            {
                if (!Uri.TryCreate(entry.Link, UriKind.Absolute, out var uri)) return null;
                var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return entry.LinkedService switch
                {
                    ProviderId.YouTubeMusic when uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) => parts.LastOrDefault(),
                    ProviderId.YouTubeMusic => uri.Query.TrimStart('?').Split('&').FirstOrDefault(q => q.StartsWith("v=", StringComparison.Ordinal) && q.Length > 2)?[2..],
                    ProviderId.Spotify => parts.SkipWhile(p => p != "track").Skip(1).FirstOrDefault(),
                    _ => null,
                };
            }
        }
    }

    extension(Track track)
    {
        public bool IsListed => track.ProviderID.StartsWith(TextPrefix, StringComparison.Ordinal);

        /// <summary>The song's id on its service, when the list's link names one.</summary>
        public string? ListedId => track.IsListed ? track.Extra.GetValueOrDefault(LinkedKey) : null;

        /// <summary>Only a name so far, from a list or an imported history: it has to be looked up before it can play or go
        /// into a playlist.</summary>
        public bool IsNameOnly => track.IsListed || ImportedSong.IsNameOnly(track);

        /// <summary>The song as <see cref="ConvertSession"/> gets it: one of an imported history that has only a name is
        /// looked up like a list's, first on <paramref name="service"/>; any other is on its service already and stays as it
        /// is.</summary>
        public Track LookedUpOn(ProviderId service) =>
            ImportedSong.IsNameOnly(track) ? Of(PlaylistFileEntry.Of(track) with { Link = "" }, service) : track;

        /// <summary>The list only has a link for it: there is nothing to search with.</summary>
        public bool IsOnlyLink => track.IsListed && track.Artists.Count == 0 && track.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }
}
