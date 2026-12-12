using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;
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
}

public sealed partial class PlayerViewModel : ILyricsSource
{
    Track? ILyricsSource.LyricsTrack => _player.Current;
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
        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(150);
        _tick.Tick += (_, _) => UpdateIndex();
    }

    public Track? LyricsTrack => _track;
    public ObservableCollection<LyricRow> LyricLines { get; } = [];
    public Lyrics? CurrentLyrics { get; private set; }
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
        CurrentLyrics = lyrics;
        for (var i = 0; i < lyrics.Lines.Count; i++) LyricLines.Add(new LyricRow(lyrics.Lines[i], i) { Source = this });
        LyricsStatus = lyrics.IsSynced ? "" : Strings.T("These lyrics aren't synced");
        HasLyrics = true;
        UpdateIndex();
    }

    public void RetryLyrics()
    {
        if (LyricsFailed && _track is { } track) _ = LoadAsync(track);
    }

    private void UpdateIndex()
    {
        if (CurrentLyrics is not { IsSynced: true } lyrics || _remote is not { } remote) return;
        // A moment early, as with this PC's own songs.
        var index = lyrics.LineIndex(App.Services.Hub.LivePosition(remote.State) + 0.25) ?? -1;
        if (index == CurrentLyricIndex) return;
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
        _ = App.Services.Hub.RemoteAsync(remote.Device.Id, H.CommandKinds.Seek, positionMs: (long)(time * 1000));
        if (!remote.State.IsPlaying) _ = App.Services.Hub.RemoteAsync(remote.Device.Id, H.CommandKinds.Play);
    }
}
