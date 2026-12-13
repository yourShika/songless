using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>
/// Clean Up for one Songless playlist (PlaylistTidy.swift, PlaylistTidy.cs): the same song twice, other versions of a song, and songs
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
        /// <summary>It may play all the same: a replacement isn't taken by itself.</summary>
        public bool IsGuess { get; init; }
        /// <summary>It is taken out (or, with a <see cref="Replacement"/>, replaced).</summary>
        public bool IsChecked { get; set; }
        public Track? Replacement { get; internal set; }
        /// <summary>The replacement may be another recording.</summary>
        public bool IsUnsure { get; internal set; }
        /// <summary>Looked for, and nothing found.</summary>
        public bool HasNone { get; internal set; }
    }

    private static AppModel S => AppModel.Current;

    public Guid Mix { get; }
    public IReadOnlyList<Song> Songs { get; private set; } = [];
    public bool IsSearching { get; private set; }

    private PlaylistTidy(Guid mix) => Mix = mix;

    public static async Task<PlaylistTidy> LookAsync(Mix mix)
    {
        var tracks = mix.Tracks;
        var downloaded = SongFacts.Downloads().Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        // Only downloads that failed because of the song: a lost connection or a full disk says nothing about it.
        var failures = SongFacts.Unplayable().ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var known = (await S.Smart.LikedSongsAsync(read: false)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var liked = tracks.Where(t => known.Contains(t.Id) || S.IsLiked(t)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var songs = await Task.Run(() =>
        {
            var found = SameSongs.Find(tracks);
            // Else the one that comes first.
            int Worth(int i) => SameSongs.Worth(tracks[i], downloaded.Contains(tracks[i].Id), failures.ContainsKey(tracks[i].Id), liked.Contains(tracks[i].Id));
            string Why(int i) => downloaded.Contains(tracks[i].Id) ? L.T("downloaded") : liked.Contains(tracks[i].Id) ? L.T("liked") : "";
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
            // A copy that goes anyway needs no replacement: its checkbox is the same one.
            var going = all.Where(s => s.IsChecked).Select(s => s.Track.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var track in tracks)
                if (!SameSongs.Plays(track, downloaded.Contains(track.Id), failures.ContainsKey(track.Id)))
                    all.Add(new Song(track, Kind.Unplayable, ++group)
                    {
                        Note = failures.GetValueOrDefault(track.Id) ?? "", IsChecked = going.Contains(track.Id),
                        // Its service still lists it, and the download only got no audio: the listener decides.
                        IsGuess = track.IsPlayable && YouTubeRefusals.From(failures.GetValueOrDefault(track.Id) ?? "") is null,
                    });
            return all;
        });
        return new PlaylistTidy(mix.Id) { Songs = songs };
    }

    /// <summary>A song is in two groups when it is there twice and can't be played: its checkboxes go together.</summary>
    public void Check(Song song, bool on)
    {
        foreach (var same in Songs.Where(s => s.Track.Id == song.Track.Id)) same.IsChecked = on;
    }

    /// <summary>It can't be played, stays in the list, and wasn't replaced yet.</summary>
    public static bool IsSearchable(Song song) => song is { Kind: Kind.Unplayable, Replacement: null, IsChecked: false };

    /// <summary>Looks for the songs that can't be played, as Convert Playlist does: on the main service first, then on the
    /// others. A sure match is taken, an unsure one is offered.</summary>
    public async Task SearchAsync(CancellationToken ct)
    {
        var searchable = S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search) && (p.IsSignedIn || p.Id != ProviderId.Spotify)).ToList();
        var songs = Songs.Where(IsSearchable).ToList();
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
            // Only what stays in the playlist is there already.
            var going = Songs.Where(s => s.IsChecked).Select(s => s.Track.Id).Concat(songs.Select(s => s.Track.Id)).ToHashSet(StringComparer.Ordinal);
            var here = S.Mixes.Get(Mix)?.Tracks.Select(t => t.Id).Where(id => !going.Contains(id)).ToHashSet(StringComparer.Ordinal) ?? [];
            var asked = songs.Select(s => s.Track.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (song, row) in songs.Zip(session.Rows))
            {
                // Not the song itself again, and nothing the playlist has already.
                var match = row.Choice is { IsPlayable: true, IsListed: false } choice && !here.Contains(choice.Id) && !asked.Contains(choice.Id) ? choice : null;
                song.HasNone = match is null;
                song.Replacement = match;
                song.IsUnsure = row.Confidence != SongMatching.Confidence.Confident;
                if (match is not null && !song.IsUnsure && !song.IsGuess) Check(song, true);
            }
        }
        finally
        {
            IsSearching = false;
        }
    }

    public int Removals => Songs.Where(s => s.IsChecked).DistinctBy(s => s.Track.Id).Count() - Replacements;
    public int Replacements => Songs.Where(s => s is { IsChecked: true, Replacement: not null }).DistinctBy(s => s.Track.Id).Count();

    /// <summary>The list as it will be: checked songs out, replaced ones in the same place.</summary>
    public IReadOnlyList<Track> Result()
    {
        var replaced = Songs.Where(s => s is { IsChecked: true, Replacement: not null }).DistinctBy(s => s.Track.Id).ToDictionary(s => s.Track.Id, s => s.Replacement!);
        var removed = Songs.Where(s => s is { IsChecked: true, Replacement: null } && !replaced.ContainsKey(s.Track.Id)).Select(s => s.Track.Id).ToHashSet(StringComparer.Ordinal);
        return [.. (S.Mixes.Get(Mix)?.Tracks ?? []).Where(t => !removed.Contains(t.Id)).Select(t => replaced.GetValueOrDefault(t.Id) ?? t).DistinctBy(t => t.Id)];
    }
}
