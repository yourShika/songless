using Avalonia.Threading;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>What waits survives a lost connection and a restart: it is kept beside the songs, the listener's own and what a
/// setting asked for apart, since those wait for Wi-Fi. And what goes with a saved song: its cover and its lyrics.</summary>
public sealed partial class DownloadCenter
{
    private readonly DownloadQueueFile _line, _autoLine;
    private DispatcherTimer? _lineSoon;
    private Task _lineWrite = Task.CompletedTask;

    private void ResumeLine()
    {
        var (own, auto) = (_line.Load(), _autoLine.Load());
        _queue.Enqueue(own.Songs, Store.IsDownloaded);
        foreach (var track in auto.Songs)
            if (!_queue.IsQueued(track.Id) && !Store.IsDownloaded(track)) _auto.Add(track.Id);
        _queue.Enqueue(auto.Songs, Store.IsDownloaded);
        if (_queue.Waiting.Count == 0) return;
        if ((own.PausedUntil ?? auto.PausedUntil) is { } until) _queue.PauseUntil(until);
        Log.Info($"downloads: {_queue.Waiting.Count} songs were still waiting and go on");
    }

    /// <summary>A moment after a change: a long playlist changes it song by song.</summary>
    private void SaveLine()
    {
        if (_lineSoon is null)
        {
            _lineSoon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _lineSoon.Tick += (_, _) => WriteLine();
        }
        // Not put off while one is due, so songs finishing quickly still get saved.
        if (!_lineSoon.IsEnabled) _lineSoon.Start();
    }

    private void WriteLine()
    {
        _lineSoon?.Stop();
        var pause = Later(_queue.PausedUntil);
        // Running ones first: they had begun.
        var songs = _queue.Running.Concat(_queue.Waiting).Where(j => !j.Smart).Select(j => j.Track).ToLookup(t => _auto.Contains(SongId(t)));
        var (own, auto) = (songs[false].ToList(), songs[true].ToList());
        _lineWrite = _lineWrite.ContinueWith(_ =>
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(Store.Folder, "auto"));
                _line.Save(own, pause);
                _autoLine.Save(auto, pause);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("waiting downloads", e); }
        }, TaskScheduler.Default);
    }

    /// <summary>The app goes to the background, or ends.</summary>
    public void Flush()
    {
        if (_lineSoon is { IsEnabled: true }) WriteLine();
        _lineWrite.Wait(TimeSpan.FromSeconds(2));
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
                if (Store.Get(song.Id) is null) DeleteCover(song);
                _covers = null;
            }
            if (!_model.Settings.KeepLyrics || _model.Private.IsOn) return;
            await _model.Lyrics.LoadAsync(song.PlayableTrack);
            // Without a connection a SoundCloud song plays as itself, from its copy.
            if (song.Source is not null && song.Track.Provider != OpenMusic.Core.ProviderId.Spotify) await _model.Lyrics.LoadAsync(song.Track);
        }
        catch (Exception e) { Log.Error("what goes with a download", e); }
    }

    private void DeleteCover(DownloadedSong song)
    {
        try { File.Delete(CoverPath(song)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
