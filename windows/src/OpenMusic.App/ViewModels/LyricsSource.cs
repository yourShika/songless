using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.ViewModels;

/// <summary>Whose lyrics a <see cref="Controls.LyricsView"/> shows: this PC's song (<see cref="PlayerViewModel"/>) or the
/// one another device plays (<see cref="RemoteLyrics"/>).</summary>
public interface ILyricsSource : INotifyPropertyChanged
{
    /// <summary>The song the lyrics belong to.</summary>
    Track? LyricsTrack { get; }
    ObservableCollection<LyricRow> LyricLines { get; }
    Lyrics? CurrentLyrics { get; }
    int CurrentLyricIndex { get; }
    bool HasLyrics { get; }
    bool LyricsFailed { get; }
    string LyricsStatus { get; }
    event Action<int>? LyricIndexChanged;
    ArtworkPalette Palette { get; }
    event Action<ArtworkPalette>? PaletteChanged;
    void SeekToLyric(LyricRow row);
    void RetryLyrics();
    /// <summary>The lyrics as their source times them; null while there are none.</summary>
    Lyrics? FoundLyrics { get; }
    /// <summary>Where the song is now, in seconds.</summary>
    double LyricsTime { get; }
}

/// <summary>The rows of an <see cref="ILyricsSource"/>.</summary>
internal static class LyricRows
{
    /// <summary>Puts the lyrics into the rows. Rows that only got other times or another translation stay where they are, so
    /// nothing blinks while the listener moves the lyrics.</summary>
    internal static void Put(ObservableCollection<LyricRow> rows, ShownLyrics shown, ILyricsSource? source = null)
    {
        var lines = shown.Lyrics.Lines;
        if (rows.Count == lines.Count && rows.Select(r => r.Line.Text).SequenceEqual(lines.Select(l => l.Text)))
        {
            for (var i = 0; i < rows.Count; i++) rows[i].Line = lines[i];
        }
        else
        {
            rows.Clear();
            for (var i = 0; i < lines.Count; i++) rows.Add(new LyricRow(lines[i], i) { Source = source });
        }
        for (var i = 0; i < rows.Count; i++) rows[i].Below = shown.Below?[i];
    }
}

public sealed partial class PlayerViewModel : ILyricsSource
{
    Track? ILyricsSource.LyricsTrack => _player.Current;
    double ILyricsSource.LyricsTime => _player.ExactTime;
    public Lyrics? FoundLyrics { get; private set; }
    private string? _lyricsKey;

    /// <summary>The listener moved the lyrics, chose others, or wants them translated.</summary>
    private void OnLyricsChanged(string? id)
    {
        if (_player.Current is not { } track || (id is not null && id != track.Id)) return;
        if (FoundLyrics is null || _lyricsKey != _lyrics.Key(track))
        {
            if (id is not null) _ = LoadLyrics(track);
            return;
        }
        ShowLyrics(track, FoundLyrics);
    }

    /// <summary>What shows only stood in for the answer (<see cref="LyricsService.AskAgain"/>). Lyrics stay until there are
    /// others.</summary>
    private async void AskAgain()
    {
        if (_player.Current is not { } track || !_lyrics.IsProvisional(track)) return;
        if (FoundLyrics is null)
        {
            _ = LoadLyrics(track);
            return;
        }
        var request = ++_lyricsRequest;
        var lyrics = await _lyrics.LoadAsync(track);
        if (request != _lyricsRequest) return;
        if (lyrics is { Lines.Count: > 0 }) TakeLyrics(track, lyrics);
        else if (!_lyrics.IsProvisional(track)) _ = LoadLyrics(track);
    }

    private void TakeLyrics(Track track, Lyrics lyrics)
    {
        FoundLyrics = lyrics;
        ShowLyrics(track, lyrics);
        HasLyrics = true;
        LyricsStatus = lyrics.IsSynced ? "" : Strings.T("These lyrics aren't synced");
    }

    private void ShowLyrics(Track track, Lyrics found)
    {
        var shown = _lyrics.Shown(track, found);
        _currentLyrics = shown.Lyrics;
        LyricRows.Put(LyricLines, shown);
        OnPropertyChanged(nameof(CurrentLyrics));
        UpdateLyricIndex();
    }
}

/// <summary>
/// The lyrics of the song another device plays, running along with its clock: the position comes from what it published
/// and the hub's time, so seeks and pauses there show here. Asks for lyrics only while they are on screen
/// (<see cref="IsShown"/>), and through the same cache as this PC's own songs.
/// </summary>
public sealed partial class RemoteLyrics : ObservableObject, ILyricsSource
{
    private readonly DispatcherQueueTimer _tick;
    private (H.DeviceView Device, H.PlaybackState State)? _remote;
    private Track? _track;
    private Track? _asked;
    private int _request;
    private bool _shown;

    public RemoteLyrics()
    {
        App.Services.Lyrics.Changed += OnLyricsChanged;
        App.Services.Lyrics.AskAgain += AskAgain;
        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(150);
        _tick.Tick += (_, _) => UpdateIndex();
    }

    public Track? LyricsTrack => _track;
    public ObservableCollection<LyricRow> LyricLines { get; } = [];
    public Lyrics? CurrentLyrics { get; private set; }
    public Lyrics? FoundLyrics { get; private set; }
    public double LyricsTime => _remote is { } remote ? App.Services.Hub.LivePosition(remote.State) : 0;
    private string? _key;

    /// <summary>The listener moved the lyrics, chose others, or wants them translated.</summary>
    private void OnLyricsChanged(string? id)
    {
        if (_track is not { } track || _asked is null || (id is not null && id != track.Id)) return;
        if (FoundLyrics is null || _key != App.Services.Lyrics.Key(track))
        {
            if (id is null) return;
            if (_shown) _ = LoadAsync(track);
            else _asked = null;
            return;
        }
        ShowLyrics(track, FoundLyrics);
    }

    /// <summary>As for this PC's own song (<see cref="PlayerViewModel"/>).</summary>
    private async void AskAgain()
    {
        var service = App.Services.Lyrics;
        if (_track is not { } track || _asked is null || !service.IsProvisional(track)) return;
        if (!_shown)
        {
            _asked = null;
            return;
        }
        if (FoundLyrics is null)
        {
            _ = LoadAsync(track);
            return;
        }
        var request = ++_request;
        var lyrics = await service.LoadAsync(track);
        if (request != _request) return;
        if (lyrics is { Lines.Count: > 0 }) Take(track, lyrics);
        else if (!service.IsProvisional(track)) _ = LoadAsync(track);
    }

    private void Take(Track track, Lyrics lyrics)
    {
        FoundLyrics = lyrics;
        ShowLyrics(track, lyrics);
        LyricsStatus = lyrics.IsSynced ? "" : Strings.T("These lyrics aren't synced");
        HasLyrics = true;
    }

    private void ShowLyrics(Track track, Lyrics found)
    {
        var shown = App.Services.Lyrics.Shown(track, found);
        CurrentLyrics = shown.Lyrics;
        LyricRows.Put(LyricLines, shown, this);
        OnPropertyChanged(nameof(CurrentLyrics));
        UpdateIndex();
    }
    [ObservableProperty] public partial bool HasLyrics { get; set; }
    [ObservableProperty] public partial bool LyricsFailed { get; set; }
    [ObservableProperty] public partial string LyricsStatus { get; set; } = "";
    [ObservableProperty] public partial int CurrentLyricIndex { get; set; } = -1;
    public event Action<int>? LyricIndexChanged;
    public ArtworkPalette Palette { get; private set; } = ArtworkPalette.Songless;
    public event Action<ArtworkPalette>? PaletteChanged;

    /// <summary>The lyrics are on screen.</summary>
    public bool IsShown
    {
        get => _shown;
        set
        {
            if (_shown == value) return;
            _shown = value;
            Follow();
        }
    }

    /// <summary>What the other device plays now; null: nothing to follow.</summary>
    public void Show((H.DeviceView Device, H.PlaybackState State)? remote)
    {
        _remote = remote;
        var track = remote?.State.Track is { } song ? HubTracks.FromHub(song) : null;
        if (track?.Id != _track?.Id)
        {
            _track = track;
            _asked = null;
            Clear("");
        }
        Follow();
    }

    public void Show(ArtworkPalette palette)
    {
        Palette = palette;
        PaletteChanged?.Invoke(palette);
    }

    private void Follow()
    {
        if (_shown && _track is { } track && _asked?.Id != track.Id) _ = LoadAsync(track);
        if (_shown && _remote?.State.IsPlaying == true) _tick.Start();
        else _tick.Stop();
        UpdateIndex();
    }

    private void Clear(string status)
    {
        _request++;
        CurrentLyrics = null;
        FoundLyrics = null;
        LyricLines.Clear();
        CurrentLyricIndex = -1;
        HasLyrics = false;
        LyricsFailed = false;
        LyricsStatus = status;
    }

    private async Task LoadAsync(Track track)
    {
        _asked = track;
        var service = App.Services.Lyrics;
        _key = service.Key(track);
        var cached = service.Cached(track);
        Clear(cached is null ? Strings.T("Loading lyrics…") : "");
        var request = _request;
        var lyrics = cached ?? await service.LoadAsync(track);
        if (request != _request) return;
        if (lyrics is null && service.Failed(track))
        {
            LyricsStatus = Strings.T("Lyrics couldn't be loaded");
            LyricsFailed = true;
            return;
        }
        if (lyrics is null || lyrics.Lines.Count == 0)
        {
            LyricsStatus = Strings.T("No lyrics for this song");
            return;
        }
        Take(track, lyrics);
    }

    public void RetryLyrics()
    {
        if (LyricsFailed && _track is { } track) _ = LoadAsync(track);
    }

    private double _time;

    private void UpdateIndex()
    {
        if (CurrentLyrics is not { IsSynced: true } lyrics || _remote is not { } remote) return;
        // A moment early, as with this PC's own songs.
        var time = App.Services.Hub.LivePosition(remote.State);
        var index = lyrics.LineIndex(time + 0.25) ?? -1;
        var jumped = LineFollow.Jumped(_time, time);
        _time = time;
        if (index == CurrentLyricIndex && !jumped) return;
        CurrentLyricIndex = index;
        foreach (var row in LyricLines)
        {
            row.IsCurrent = row.Index == index;
            row.IsPast = row.Index < index;
        }
        LyricIndexChanged?.Invoke(index);
    }

    public void SeekToLyric(LyricRow row)
    {
        if (row.Line.Time is not { } time || _remote is not { } remote) return;
        _ = App.Services.Hub.RemoteAsync(remote.Device.Id, H.CommandKinds.Seek, positionMs: (long)(Math.Max(0, time) * 1000));
        if (!remote.State.IsPlaying) _ = App.Services.Hub.RemoteAsync(remote.Device.Id, H.CommandKinds.Play);
    }
}
