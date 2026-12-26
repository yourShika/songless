using Avalonia.Threading;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>What waits survives a lost connection and a restart: it is kept beside the songs, the listener's own and what a
/// setting asked for apart, since those wait for Wi-Fi. And what goes with a saved song: its cover and its lyrics.</summary>
public sealed partial class DownloadCenter
{
    private readonly DownloadLine _line;
    private DispatcherTimer? _lineSoon;
    /// <summary>What is written to the disk, one after the other.</summary>
    private Task _disk = Task.CompletedTask;
    /// <summary>The list of saved songs or the line couldn't be written.</summary>
    private readonly RefusedWrites _refused = new();
    /// <summary>The checks don't wait a minute.</summary>
    internal TimeSpan TriesAgainAfter { get; set; } = RefusedWrites.Again;
    /// <summary>Songs that are being removed: one of them may be downloaded again, under the same file name.</summary>
    private Task _removing = Task.CompletedTask;

    /// <summary>Off this thread: a list may hold thousands of songs, and removing them deletes as many files.</summary>
    private Task OnDisk(Action write) => _disk = _disk.ContinueWith(_ =>
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("downloads", e); }
    }, TaskScheduler.Default);

    private void ResumeLine(DownloadQueueFile.Saved own, DownloadQueueFile.Saved auto)
    {
        if (_line.NamesSaved) SaveLine();
        _queue.Enqueue(own.Songs, IsDownloaded);
        foreach (var track in auto.Songs)
            if (!InLine.Contains(SongId(track)) && !IsDownloaded(track)) _auto.Add(SongId(track));
        _queue.Enqueue(auto.Songs, IsDownloaded);
        _inLine = null;
        if (_queue.Waiting.Count == 0) return;
        if ((own.PausedUntil ?? auto.PausedUntil) is { } until) _queue.PauseUntil(until);
        Log.Info($"downloads: {_queue.Waiting.Count} songs were still waiting and go on");
    }

    /// <summary>A moment after a change: a long playlist changes it song by song.</summary>
    private void SaveLine() => WriteLineIn(TimeSpan.FromSeconds(1));

    private void WriteLineIn(TimeSpan wait)
    {
        if (_lineSoon is null)
        {
            _lineSoon = new DispatcherTimer();
            _lineSoon.Tick += (_, _) => WriteLine();
        }
        // Not put off while one is due, so songs finishing quickly still get saved.
        if (_lineSoon.IsEnabled && _lineSoon.Interval <= wait) return;
        _lineSoon.Stop();
        _lineSoon.Interval = wait;
        _lineSoon.Start();
    }

    private void WriteLine()
    {
        _lineSoon?.Stop();
        var pause = Later(_queue.PausedUntil);
        // Running ones first: they had begun.
        var songs = _queue.Running.Concat(_queue.Waiting).Where(j => !j.Smart).Select(j => j.Asked).ToLookup(t => _auto.Contains(SongId(t)));
        List<Track>[] lines = [[.. songs[false]], [.. songs[true]]];
        var itself = Smart.Ids;
        OnDisk(() => DiskSaid(_line.Write(lines, pause, itself)));
    }

    /// <summary>What the disk refused, null when everything is on it. Then it is tried again after a minute, with the next
    /// change and when the app goes to the background, and the listener is told once. Any thread.</summary>
    private void DiskSaid(Exception? refused)
    {
        if (refused is not null) Log.Error("the list of downloads", refused);
        Dispatcher.UIThread.Post(() =>
        {
            if (refused is null)
            {
                _refused.Wrote();
                return;
            }
            WriteLineIn(TriesAgainAfter);
            if (_refused.Refused(isSeen: Platform.Current.IsInForeground))
                _model.Show(IsDiskFull(refused) ? Why(refused) : AppModel.Describe(refused), "exclamationmark.triangle");
        });
    }

    /// <summary>The app is on screen again: what the disk refused while nobody looked is tried once more, and told if it still
    /// doesn't work.</summary>
    public void CameBack()
    {
        if (_refused.CameBack()) WriteLine();
    }

    /// <summary>The app goes to the background, or ends.</summary>
    public void Flush()
    {
        if (_lineSoon is { IsEnabled: true }) WriteLine();
        else OnDisk(WriteIndex);
        _disk.Wait(TimeSpan.FromSeconds(2));
    }

    private void WriteIndex()
    {
        try { Store.Flush(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DiskSaid(e); }
    }

    // MARK: What goes with a song

    private const int CoverSize = 600;
    /// <summary>A kept cover's URLs at every size, and its file.</summary>
    private volatile Dictionary<Uri, string>? _covers;

    private string CoverPath(DownloadedSong song) => Path.Combine(Store.Folder, Path.GetFileNameWithoutExtension(song.File) + "-cover.jpg");

    /// <summary>Its cover is put beside it, and its lyrics are looked up once, which keeps them.</summary>
    private async Task WithItAsync(DownloadedSong song)
    {
        if (_model.IsDemo) return;
        try
        {
            if (ArtworkLoader.AddressOf(song.Track.Artwork, CoverSize) is { } url && await ArtworkLoader.Shared.FileAsync(url, song.Track.Artwork) is { } picture)
            {
                var path = CoverPath(song);
                await Task.Run(() =>
                {
                    File.WriteAllBytes(path + SongFetch.PartEnding, picture);
                    File.Move(path + SongFetch.PartEnding, path, true);
                });
                if (Get(song.Id) is null) DeleteCover(song);
                _covers = null;
            }
            if (!_model.Settings.KeepLyrics || _model.IsPrivateNow) return;
            await _model.Lyrics.LoadAsync(song.PlayableTrack);
            // Without a connection a SoundCloud song plays as itself, from its copy.
            if (song.Source is not null && song.Track.Provider != OpenMusic.Core.ProviderId.Spotify) await _model.Lyrics.LoadAsync(song.Track);
        }
        catch (Exception e) { Log.Error("what goes with a download", e); }
    }

    private void DeleteCover(DownloadedSong song) => Delete(CoverPath(song));

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The kept cover for one of its URLs, for when the network doesn't bring it. Any thread.</summary>
    internal string? CoverFor(Uri url)
    {
        if (_covers is not { } covers)
        {
            covers = [];
            foreach (var song in Store.All)
                if (song.Track.Artwork is { } artwork && CoverPath(song) is var path && File.Exists(path))
                    foreach (var pixels in ArtworkLoader.Sizes)
                        if (artwork.Url(pixels) is { } at) covers[at] = path;
            _covers = covers;
        }
        return covers.GetValueOrDefault(url);
    }
}
