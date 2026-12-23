using Avalonia.Threading;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>What waits survives a lost connection and a restart: it is kept beside the songs, the listener's own and what a
/// setting asked for apart, since those wait for Wi-Fi. And what goes with a saved song: its cover and its lyrics.</summary>
public sealed partial class DownloadCenter
{
    private readonly DownloadQueueFile _line, _autoLine;
    private DispatcherTimer? _lineSoon;
    /// <summary>What is written to the disk, one after the other.</summary>
    private Task _disk = Task.CompletedTask;
    /// <summary>The list of saved songs couldn't be written (1): the listener was told, once until it works again.</summary>
    private int _refused;
    /// <summary>Songs that are being removed: one of them may be downloaded again, under the same file name.</summary>
    private Task _removing = Task.CompletedTask;

    /// <summary>Off this thread: a list may hold thousands of songs, and removing them deletes as many files.</summary>
    private Task OnDisk(Action write) => _disk = _disk.ContinueWith(_ =>
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("downloads", e); }
    }, TaskScheduler.Default);

    private void ResumeLine()
    {
        var (own, auto) = (_line.Load(), _autoLine.Load());
        _queue.Enqueue(own.Songs, IsDownloaded);
        foreach (var track in auto.Songs)
            if (!InLine.Contains(track.Id) && !IsDownloaded(track)) _auto.Add(track.Id);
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
        var songs = _queue.Running.Concat(_queue.Waiting).Where(j => !j.Smart).Select(j => j.Track).ToLookup(t => _auto.Contains(SongId(t)));
        var (own, auto) = (songs[false].ToList(), songs[true].ToList());
        OnDisk(() =>
        {
            // A saved song is in the store's list before the line lets go of it: fetched again rather than lost, whenever
            // Android ends the app. So without that list the line stays as it is, until the disk takes both.
            if (!WriteIndex())
            {
                Dispatcher.UIThread.Post(() => WriteLineIn(TimeSpan.FromMinutes(1)));
                return;
            }
            Directory.CreateDirectory(Path.Combine(Store.Folder, "auto"));
            _line.Save(own, pause);
            _autoLine.Save(auto, pause);
        });
    }

    /// <summary>The list of saved songs is on the disk as it is now. False when the disk refuses: the store keeps it for the
    /// next try.</summary>
    private bool WriteIndex()
    {
        try { Store.Flush(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            IndexFailed(e);
            return false;
        }
        Volatile.Write(ref _refused, 0);
        return true;
    }

    /// <summary>Any thread.</summary>
    private void IndexFailed(Exception e)
    {
        Log.Error("the list of downloads", e);
        if (Interlocked.Exchange(ref _refused, 1) == 0) Dispatcher.UIThread.Post(() =>
            _model.Show(IsDiskFull(e) ? Why(e) : AppModel.Describe(e), "exclamationmark.triangle"));
    }

    /// <summary>The app goes to the background, or ends.</summary>
    public void Flush()
    {
        if (_lineSoon is { IsEnabled: true }) WriteLine();
        else OnDisk(() => WriteIndex());
        _disk.Wait(TimeSpan.FromSeconds(2));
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
            if (song.Track.Artwork?.Url(CoverSize) is { } url && await ArtworkLoader.Shared.FileAsync(url) is { } picture)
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
