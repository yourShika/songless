using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// Clean Up for one Songless playlist (iOS: PlaylistTidy.swift): the same song twice, other versions of a song, and songs
/// that can't be played, each with what to do about it. Nothing changes before the listener says so, and nothing is asked
/// of a service but for a replacement the listener wants.
/// </summary>
public sealed class PlaylistTidy
{
    public enum Kind
    {
        Duplicate,
        Version,
        Unplayable,
    }

    /// <summary>One song of the list, with its checkbox.</summary>
    public sealed class Song(Track track, Kind kind, int group)
    {
        public Track Track { get; } = track;
        public Kind Kind { get; } = kind;
        /// <summary>The songs that are the same; rows of one group stand together.</summary>
        public int Group { get; } = group;
        /// <summary>Why it is the one to keep, or why it can't be played.</summary>
        public string Note { get; init; } = "";
        /// <summary>It is taken out (or, with a <see cref="Replacement"/>, replaced).</summary>
        public bool IsChecked { get; set; }
        public Track? Replacement { get; internal set; }
        /// <summary>The replacement may be another recording.</summary>
        public bool IsUnsure { get; internal set; }
        /// <summary>Looked for, and nothing found.</summary>
        public bool HasNone { get; internal set; }
    }

    private static AppServices S => App.Services;

    public Guid Mix { get; }
    public IReadOnlyList<Song> Songs { get; private set; } = [];
    public bool IsSearching { get; private set; }

    private PlaylistTidy(Guid mix) => Mix = mix;

    public static async Task<PlaylistTidy> LookAsync(Mix mix)
    {
        var center = DownloadCenter.Shared;
        var tracks = mix.Tracks;
        var downloaded = center.Store.All.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        // A download that failed for another reason than the connection or YouTube's bot check says something about the song.
        var failures = center.Failures.Where(f => !DownloadQueue.IsBotCheck(f.Value)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var liked = tracks.Where(LikedSongs.IsLiked).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var songs = await Task.Run(() =>
        {
            var found = SameSongs.Find(tracks);
            // Playable before all, then what is on this PC, then what is liked; else the one that comes first.
            int Worth(int i) => (tracks[i].IsPlayable ? 4 : 0) + (downloaded.Contains(tracks[i].Id) ? 2 : 0) + (liked.Contains(tracks[i].Id) ? 1 : 0);
            string Why(int i) => downloaded.Contains(tracks[i].Id) ? Strings.T("downloaded") : liked.Contains(tracks[i].Id) ? Strings.T("liked") : "";
            var all = new List<Song>();
            var group = 0;
            foreach (var places in found.Duplicates)
            {
                group++;
                var keep = SameSongs.Best(places, Worth);
                all.AddRange(places.Select(i => new Song(tracks[i], Kind.Duplicate, group) { IsChecked = i != keep, Note = Why(i) }));
            }
            foreach (var places in found.Versions)
            {
                group++;
                all.AddRange(places.Select(i => new Song(tracks[i], Kind.Version, group) { Note = Why(i) }));
            }
            foreach (var track in tracks)
                if ((!track.IsPlayable || failures.ContainsKey(track.Id)) && !downloaded.Contains(track.Id))
                    all.Add(new Song(track, Kind.Unplayable, ++group) { Note = failures.GetValueOrDefault(track.Id) ?? "" });
            return all;
        });
        return new PlaylistTidy(mix.Id) { Songs = songs };
    }

    /// <summary>A song is in two groups when it is there twice and can't be played: its checkboxes go together.</summary>
    public void Check(Song song, bool on)
    {
        foreach (var same in Songs.Where(s => s.Track.Id == song.Track.Id)) same.IsChecked = on;
    }

    /// <summary>Looks for the songs that can't be played, as Convert Playlist does: on the main service first, then on the
    /// others. A sure match is taken, an unsure one is offered.</summary>
    public async Task SearchAsync(CancellationToken ct)
    {
        var searchable = S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search) && (p.IsSignedIn || ServiceSets.WorksSignedOut(p.Id))).ToList();
        var songs = Songs.Where(s => s.Kind == Kind.Unplayable && s.Replacement is null).ToList();
        if (searchable.Count == 0 || songs.Count == 0 || IsSearching) return;
        IsSearching = true;
        try
        {
            // By name: the song itself is what can't be played.
            var names = songs.Select(s => ListedSongs.Of(new PlaylistFileEntry
            {
                Title = s.Track.Title, Artist = string.Join(", ", s.Track.Artists.Select(a => a.Name)), Album = s.Track.Album?.Title ?? "", Duration = s.Track.Duration,
            }, searchable[0].Id)).ToList();
            var session = new ConvertSession("", $"tidy:{Mix}", names, searchable[0], new ConvertMemory(null), new ConvertJobs(null), Log.Info) { Others = searchable.Skip(1).ToList() };
            await session.MatchAsync(ct: ct);
            var here = S.Mixes.Get(Mix)?.Tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var (song, row) in songs.Zip(session.Rows))
            {
                // Not the song itself again, and nothing the playlist has already.
                var match = row.Choice is { IsPlayable: true, IsListed: false } choice && !here.Contains(choice.Id) ? choice : null;
                song.HasNone = match is null;
                song.Replacement = match;
                song.IsUnsure = row.Confidence != SongMatching.Confidence.Confident;
                song.IsChecked = match is not null && !song.IsUnsure;
            }
        }
        finally
        {
            IsSearching = false;
        }
    }

    public int Removals => Songs.Where(s => s is { IsChecked: true, Replacement: null }).DistinctBy(s => s.Track.Id).Count();
    public int Replacements => Songs.Count(s => s is { IsChecked: true, Replacement: not null });

    /// <summary>The list as it will be: checked songs out, replaced ones in the same place.</summary>
    public IReadOnlyList<Track> Result()
    {
        var replaced = Songs.Where(s => s is { IsChecked: true, Replacement: not null }).DistinctBy(s => s.Track.Id).ToDictionary(s => s.Track.Id, s => s.Replacement!);
        var removed = Songs.Where(s => s is { IsChecked: true, Replacement: null } && !replaced.ContainsKey(s.Track.Id)).Select(s => s.Track.Id).ToHashSet(StringComparer.Ordinal);
        return [.. (S.Mixes.Get(Mix)?.Tracks ?? []).Where(t => !removed.Contains(t.Id)).Select(t => replaced.GetValueOrDefault(t.Id) ?? t).DistinctBy(t => t.Id)];
    }
}
