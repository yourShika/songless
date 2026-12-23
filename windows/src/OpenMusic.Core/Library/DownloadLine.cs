using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>Which saved songs the index on the disk names, and under which file (<c>ListedDownloads</c> in DownloadLine.swift).
/// A nearly full disk may refuse a newer index: what is missing in it is kept with the waiting songs then. Not thread-safe:
/// <see cref="DownloadStore"/> guards it.</summary>
public sealed class ListedDownloads
{
    private Dictionary<string, string> _files = [];

    /// <summary>The index on the disk holds exactly these.</summary>
    public void Wrote(IEnumerable<DownloadedSong> songs) => _files = songs.ToDictionary(s => s.Id, s => s.File, StringComparer.Ordinal);

    /// <summary>The saved songs it doesn't name, oldest first. <paramref name="besides"/>: not these.</summary>
    public List<DownloadedSong> Missing(IEnumerable<DownloadedSong> songs, IReadOnlySet<string> besides) =>
        [.. songs.Where(s => _files.GetValueOrDefault(s.Id) != s.File && !besides.Contains(s.Id)).OrderBy(s => s.Date)];
}

/// <summary>The disk refuses what the downloads write (<c>RefusedWrites</c> in DownloadLine.swift): the listener is told once
/// until it works again, and only while somebody looks. Not thread-safe.</summary>
public sealed class RefusedWrites
{
    /// <summary>How long until it is tried again by itself. The next change and going to the background try it, too.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromMinutes(1);

    private bool _isTold;

    public bool IsRefused { get; private set; }

    /// <summary>A write was refused. True when the listener is to be told now.</summary>
    public bool Refused(bool isSeen)
    {
        IsRefused = true;
        if (_isTold || !isSeen) return false;
        return _isTold = true;
    }

    /// <summary>Everything is on the disk.</summary>
    public void Wrote() => IsRefused = _isTold = false;

    /// <summary>The app is in front again. True when nobody was told yet: it is tried once more now, and told if it still
    /// doesn't work.</summary>
    public bool CameBack() => IsRefused && !_isTold;
}

/// <summary>
/// The waiting songs on the disk, in step with the index of the saved ones: a song is in the index before the list lets go of
/// it, whenever the app ends. While the disk refuses the index, the list is written all the same, or songs queued since would
/// be lost and cancelled ones come back: it names the saved songs the index lacks as well. The next start takes those in
/// (<see cref="Read"/>) without downloading them again. One call at a time.
/// </summary>
/// <param name="files">One list, or several (the listener's own songs first).</param>
public sealed class DownloadLine(DownloadStore store, params DownloadQueueFile[] files)
{
    private volatile bool _namesSaved;

    /// <summary>A list on the disk names saved songs: when one of them is removed, the lists are written again, or it would
    /// come back.</summary>
    public bool NamesSaved => _namesSaved;

    /// <summary>What waited last time, a list for each file. Saved songs the index lacks are in the store afterwards, when
    /// their files are whole; the others are downloaded again.</summary>
    public IReadOnlyList<DownloadQueueFile.Saved> Read()
    {
        List<DownloadQueueFile.Saved> lists = [.. files.Select(f => f.Load())];
        _namesSaved = lists.Any(l => l.Here.Count > 0);
        store.Adopt(lists.SelectMany(l => l.Here));
        return lists;
    }

    /// <summary>Writes the index, then the lists. Returns why the disk refused one of them, null when all are written: whoever
    /// calls it tries again later.</summary>
    /// <param name="lines">The waiting songs of each file.</param>
    /// <param name="itself">Songs Smart Downloads saved by themselves. Nobody asked for them, so they aren't kept in line.</param>
    public Exception? Write(IReadOnlyList<IReadOnlyList<Track>> lines, DateTimeOffset? pausedUntil, IEnumerable<string> itself)
    {
        Exception? refused = null;
        Try(store.Flush);
        var besides = lines.SelectMany(l => l).Select(DownloadStore.SongId).Concat(itself).ToHashSet(StringComparer.Ordinal);
        // Also without a refusal: an index that couldn't be opened at the start is left alone until the next one.
        var here = store.Unlisted(besides);
        if (here.Count > 0) _namesSaved = true;
        for (var i = 0; i < files.Length; i++)
        {
            var (file, songs, saved) = (files[i], lines[i], i == 0 ? here : []);
            if (Try(() => file.Save(songs, pausedUntil, saved)) && i == 0) _namesSaved = here.Count > 0;
        }
        return refused;

        bool Try(Action write)
        {
            try
            {
                write();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                refused ??= e;
                return false;
            }
        }
    }
}
