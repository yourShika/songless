using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.ViewModels;

/// <summary>
/// What the now-playing bar, the lyrics and Up Next pane, Now Playing and the mini player show, from the
/// <see cref="PlayerController"/>. One instance for the app (<see cref="AppServices.PlayerViewModel"/>); everything runs
/// on the UI thread.
/// </summary>
public sealed partial class PlayerViewModel : ObservableObject
{
    public const string PlayGlyph = "";
    public const string PauseGlyph = "";

    private readonly PlayerController _player;
    private readonly LyricsService _lyrics;
    private string? _lyricsTrackId;
    private string? _likedTrackId;
    /// <summary>Bumped per lyrics request: only the latest one may fill the list (A, B, A again before A's first
    /// answer would otherwise add A's lines twice).</summary>
    private int _lyricsRequest;
    private Lyrics? _currentLyrics;

    public PlayerController Player => _player;

    /// <summary>The current song's lyrics, once loaded (karaoke times its words from them).</summary>
    public Lyrics? CurrentLyrics => _currentLyrics;

    public ObservableCollection<LyricRow> LyricLines { get; } = [];
    public ObservableCollection<QueueRow> UpNext { get; } = [];
    public ObservableCollection<QueueRow> History { get; } = [];
    /// <summary>One list: the songs of this queue before the current one, shown above it (the last
    /// <see cref="PlayedShown"/> of them).</summary>
    public ObservableCollection<QueueRow> Before { get; } = [];
    /// <summary>The pane builds every row it shows (with its cover): a queue of thousands made it hang. It shows the songs to
    /// come in steps of this many (Show More), and this many of the songs played.</summary>
    public const int QueueStep = 150, PlayedShown = 100;
    private int _upNextShown = QueueStep;
    private PlaybackContext? _shownFor;
    /// <summary>Songs to come that the pane doesn't show yet.</summary>
    [ObservableProperty] public partial int UpNextHidden { get; set; }

    /// <summary>The next step of the songs to come.</summary>
    public void ShowMoreUpNext()
    {
        _upNextShown += QueueStep;
        SyncQueue();
    }
    /// <summary>The queue is the list being played: one list of all its songs with the current one in it (the pane opens
    /// there), instead of Played Before and Playing Next apart. Autoplay's songs follow at its end.</summary>
    [ObservableProperty] public partial bool OneList { get; set; }
    /// <summary>The current queue entry; the pane scrolls to it when it changes.</summary>
    [ObservableProperty] public partial Guid? CurrentUid { get; set; }

    /// <summary>Raised when the highlighted lyric line changes (views scroll it into place).</summary>
    public event Action<int>? LyricIndexChanged;

    public PlayerViewModel(PlayerController player, LyricsService lyrics)
    {
        _player = player;
        _lyrics = lyrics;
        lyrics.Changed += OnLyricsChanged;
        lyrics.AskAgain += AskAgain;
        _player.PropertyChanged += OnPlayerChanged;
        // Also when only a mark came or went (a song that will be skipped): the queue itself is the same then.
        _player.AddChangeHandler(change =>
        {
            if (change == PlayerChange.Queue) ScheduleQueueSync();
        });
        // Settings › Now Playing › Clean Up Song Titles: the bar, Now Playing and the queue show the other title at once.
        TitleNoise.EnabledChanged += OnTitleNoiseChanged;
        FlowMarker.Changed += SyncFlowLine;
        // The playing song's cover is tried again whether or not a view shows it; its colors come with it.
        ArtworkLoader.Shared.Want(url => ArtworkLoader.IsFrom(Artwork, url) || ArtworkLoader.IsFrom(_paletteUrl, url));
        ArtworkLoader.Shared.Arrived += url =>
        {
            if (ReferenceEquals(Palette, ArtworkPalette.Neutral) && ArtworkLoader.IsFrom(_paletteUrl, url)) _ = ShowPaletteAsync(_paletteUrl!);
        };
        SyncAll();
    }

    private void OnTitleNoiseChanged()
    {
        Title = _player.Current?.DisplayTitle ?? Strings.T("Not Playing");
        SyncQueue();
    }

    [ObservableProperty] public partial string Title { get; set; } = Strings.T("Not Playing");
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial string AlbumTitle { get; set; } = "";
    [ObservableProperty] public partial Uri? Artwork { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand), nameof(NextCommand), nameof(PreviousCommand))]
    public partial bool HasTrack { get; set; }
    [ObservableProperty] public partial string SourceLabel { get; set; } = "";
    /// <summary>Shuffle &amp; Discover put the current song in: the "Shuffle +" badge shows.</summary>
    [ObservableProperty] public partial bool IsDiscovery { get; set; }
    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial string PlayPauseGlyphText { get; set; } = PlayGlyph;
    [ObservableProperty] public partial string PlayPauseLabel { get; set; } = Strings.T("Play");
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial double DurationSeconds { get; set; } = 1;
    [ObservableProperty] public partial string PositionText { get; set; } = "0:00";
    [ObservableProperty] public partial string DurationText { get; set; } = "";
    [ObservableProperty] public partial ShuffleMode ShuffleMode { get; set; }
    /// <summary>Shuffle &amp; Discover adds nothing while the playlist repeats: the shuffle button says so.</summary>
    [ObservableProperty] public partial bool DiscoverRests { get; set; }
    /// <summary>The playlist starts over at its end: Autoplay adds nothing, and an empty Up Next says so.</summary>
    [ObservableProperty] public partial bool RepeatsPlaylist { get; set; }
    [ObservableProperty] public partial bool IsRepeatOn { get; set; }
    [ObservableProperty] public partial string RepeatGlyph { get; set; } = "";
    [ObservableProperty] public partial string RepeatLabel { get; set; } = "";
    [ObservableProperty] public partial bool HasLyrics { get; set; }
    /// <summary>The song has no lyrics at all (looked up and none found): Now Playing drops its lyrics card.</summary>
    [ObservableProperty] public partial bool NoLyrics { get; set; }
    /// <summary>The lyrics couldn't be asked for (offline, the service is down): "Try Again" instead of "no lyrics".</summary>
    [ObservableProperty] public partial bool LyricsFailed { get; set; }
    [ObservableProperty] public partial string LyricsStatus { get; set; } = "";
    [ObservableProperty] public partial int CurrentLyricIndex { get; set; } = -1;
    [ObservableProperty] public partial string UpNextHeader { get; set; } = Strings.T("Playing Next");
    [ObservableProperty] public partial bool IsLoading { get; set; }
    /// <summary>Where the song plays from, for the service mark's tooltip: "From Spotify", or for a stand-in "Playing from
    /// YouTube Music instead of Spotify" (empty with nothing loaded). Set before <see cref="Service"/>.</summary>
    [ObservableProperty] public partial string ServiceName { get; set; } = "";
    /// <summary>Just the service's name, for Now Playing's chip ("YouTube Music").</summary>
    [ObservableProperty] public partial string ServiceShortName { get; set; } = "";
    /// <summary>A stand-in from YouTube Music plays: Now Playing shows which recording (<see cref="VersionLabel"/>) and lets
    /// the listener choose another.</summary>
    [ObservableProperty] public partial bool HasVersions { get; set; }
    [ObservableProperty] public partial string VersionLabel { get; set; } = "";
    [ObservableProperty] public partial string VersionName { get; set; } = "";
    [ObservableProperty] public partial ProviderId? Service { get; set; }

    /// <summary>"Playing from search “taylor swift”", "Playing from Chill Mix", "Autoplay": where the queue came from, in
    /// the language in use (the core's <see cref="PlaybackContext.Label"/> is English, for the other apps).</summary>
    public static string ContextLabel(PlaybackContext? context) => context switch
    {
        null => "",
        { Kind: PlaybackContextKind.Autoplay } => Strings.T("Autoplay"),
        { Kind: PlaybackContextKind.Search } c => Strings.F("Playing from search “{0}”", c.Title),
        { Kind: PlaybackContextKind.Radio } c => ContextTitle(c) is var name && name.EndsWith("Radio", StringComparison.Ordinal)
            ? Strings.F("Playing from {0}", name) : Strings.F("Playing from {0} Radio", name),
        { Kind: PlaybackContextKind.LikedSongs } => Strings.F("Playing from {0}", Strings.T("Liked Songs")),
        var c => Strings.F("Playing from {0}", c.Title),
    };

    /// <summary>The context's name as shown: a song's radio is named after the song, so it reads the song's
    /// <see cref="Track.DisplayTitle"/> (<see cref="TitleNoise"/>); the context itself keeps the title as sent.</summary>
    public static string ContextTitle(PlaybackContext context) =>
        context.Kind == PlaybackContextKind.Radio ? TitleNoise.Display(context.Title) : context.Title;

    /// <summary>The current cover's colors (the Songless palette when nothing plays or before the cover is sampled).</summary>
    public ArtworkPalette Palette { get; private set; } = ArtworkPalette.Songless;

    /// <summary>The palette changed: views crossfade to it (animate false when it's the first one shown).</summary>
    public event Action<ArtworkPalette>? PaletteChanged;

    /// <summary>The song changed: true when the queue moved forward (the next cover slides in from the right), false
    /// for Previous.</summary>
    public event Action<bool>? TrackChanged;

    private int _lastIndex = -1;
    private string? _paletteTrackId;
    private int _paletteRequest;

    private async Task LoadPaletteAsync(Track? track)
    {
        var request = ++_paletteRequest;
        _paletteTrackId = track?.Id;
        var url = _paletteUrl = track?.Artwork?.Url(64) ?? (track is null ? null : Artwork);
        var palette = url is null ? null : ArtworkPalette.Cached(url) ?? await ArtworkPalette.LoadAsync(url);
        if (request != _paletteRequest) return;
        Show(palette ?? (track is null ? ArtworkPalette.Songless : ArtworkPalette.Neutral));
    }

    /// <summary>The small cover the colors are taken from.</summary>
    private Uri? _paletteUrl;

    private async Task ShowPaletteAsync(Uri url)
    {
        var request = _paletteRequest;
        if (await ArtworkPalette.LoadAsync(url) is { } palette && request == _paletteRequest) Show(palette);
    }

    private void Show(ArtworkPalette next)
    {
        if (ReferenceEquals(next, Palette)) return;
        Palette = next;
        OnPropertyChanged(nameof(Palette));
        PaletteChanged?.Invoke(next);
    }

    /// <summary>0…100 for the volume slider.</summary>
    public double Volume
    {
        get => Math.Round(_player.Volume * 100);
        set
        {
            if (Math.Abs(_player.Volume * 100 - value) < 0.5) return;
            _player.Volume = (float)(value / 100);
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public string VolumeGlyph => _player.Volume switch
    {
        <= 0 => "",
        < 0.34f => "",
        < 0.67f => "",
        _ => "",
    };

    // Nothing loaded: the transport is disabled, as in Media Player, rather than inviting a Play that can't start.
    /// <summary>The heart beside the song: shown when the service can like songs for the signed-in account.</summary>
    [ObservableProperty] public partial bool CanLike { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeGlyph), nameof(LikeLabel))]
    public partial bool IsLiked { get; set; }

    public string LikeGlyph => IsLiked ? "\uEB52" : "\uEB51";
    public string LikeLabel => Shortcuts.Tip(IsLiked ? Strings.T("Remove from Liked Songs") : Strings.T("Like"), "like");

    private int _likeGeneration;

    /// <summary>The current song's liked state, asked once per song (the menu's Like asks the same).</summary>
    private async Task LoadLikedAsync(Track? track)
    {
        var generation = ++_likeGeneration;
        // A stand-in's heart is the song's it stands in for.
        if (track is not null) track = MediaMenus.LikeTarget(track);
        CanLike = track is not null && MediaMenus.CanLikeOn(track.Provider);
        IsLiked = false;
        if (!CanLike || track is null) return;
        try
        {
            var liked = await App.Services.Player.Provider(track.Provider)!.IsLikedAsync(track);
            if (generation == _likeGeneration) IsLiked = liked;
        }
        catch (Exception)
        {
            // Unknown: an outline heart, as for a song not liked.
        }
    }

    /// <summary>The account changed (sign-in, switch, sign-out): ask again, for the account signed in now.</summary>
    public void RefreshLiked() => _ = LoadLikedAsync(_player.Current);

    [RelayCommand]
    public async Task ToggleLike()
    {
        if (_player.Current is not { } playing || !CanLike) return;
        var track = MediaMenus.LikeTarget(playing);
        _likeGeneration++; // a read still in flight is older than this choice
        var want = !IsLiked;
        IsLiked = want; // at once; put back if the service refuses
        if (!await MediaMenus.SetLikedAsync(track, want) && _player.Current?.Id == playing.Id) IsLiked = !want;
    }

    [RelayCommand(CanExecute = nameof(HasTrack))] public void PlayPause() => _player.TogglePlayPause();
    [RelayCommand(CanExecute = nameof(HasTrack))] public void Next() => _player.Next();
    [RelayCommand(CanExecute = nameof(HasTrack))] public void Previous() => _player.Previous();
    /// <summary>Off, Shuffle, Shuffle &amp; Discover.</summary>
    [RelayCommand]
    public void CycleShuffle() => _player.ShuffleMode = _player.ShuffleMode switch
    {
        ShuffleMode.Off => ShuffleMode.On,
        ShuffleMode.On => ShuffleMode.Discover,
        _ => ShuffleMode.Off,
    };

    public string ShuffleLabel => Shortcuts.Tip(ShuffleMode switch
    {
        ShuffleMode.Discover => Strings.T(DiscoverRests ? "Shuffle & Discover: rests while the playlist repeats" : "Shuffle & Discover"),
        ShuffleMode.On => Strings.T("Shuffle: On"),
        _ => Strings.T("Shuffle: Off"),
    }, "shuffle");

    [RelayCommand]
    public void CycleRepeat() => _player.RepeatMode = _player.RepeatMode switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    };

    public void Seek(double seconds) => _player.Seek(seconds);

    public void Play(QueueRow row) => Transport.Jump(row.Entry.Uid);

    /// <summary>Picked by itself: it doesn't play from the playlist it was heard in then.</summary>
    public void PlayFromHistory(QueueRow row) => Transport.PlayNow(row.Entry.Track, null);

    public void SeekToLyric(LyricRow row)
    {
        if (row.Line.Time is not { } t) return;
        _player.Seek(t);
        if (!_player.IsPlaying) _player.Resume();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerController.CurrentTime):
                SyncTime();
                break;
            case nameof(PlayerController.Duration):
                SyncTime();
                break;
            case nameof(PlayerController.State):
            case nameof(PlayerController.IsPlaying):
                SyncState();
                break;
            case nameof(PlayerController.IsWaitingForConnection):
                SyncArtist();
                break;
            case nameof(PlayerController.Current):
                SyncTrack();
                break;
            case nameof(PlayerController.Queue):
            case nameof(PlayerController.CurrentIndex):
            case nameof(PlayerController.ListeningHistory):
            case nameof(PlayerController.Autoplay):
                ScheduleQueueSync();
                break;
            case nameof(PlayerController.ShuffleMode):
                DiscoverRests = _player.DiscoverRests;
                ShuffleMode = _player.ShuffleMode;
                break;
            case nameof(PlayerController.DiscoverRests):
                DiscoverRests = _player.DiscoverRests;
                break;
            case nameof(PlayerController.RepeatsPlaylist):
                RepeatsPlaylist = _player.RepeatsPlaylist;
                break;
            case nameof(PlayerController.RepeatMode):
                SyncRepeat();
                SyncFlowLine();
                break;
            case nameof(PlayerController.Volume):
                OnPropertyChanged(nameof(Volume));
                OnPropertyChanged(nameof(VolumeGlyph));
                break;
        }
    }

    private void SyncAll()
    {
        SyncTrack();
        SyncState();
        SyncTime();
        SyncRepeat();
        DiscoverRests = _player.DiscoverRests;
        RepeatsPlaylist = _player.RepeatsPlaylist;
        ShuffleMode = _player.ShuffleMode;
        SyncQueue();
    }

    private void SyncTrack()
    {
        var track = _player.Current;
        HasTrack = track is not null;
        Title = track?.DisplayTitle ?? Strings.T("Not Playing");
        SyncArtist();
        AlbumTitle = track?.Album?.Title ?? "";
        ArtworkLoader.Shared.Know(track?.Artwork);
        Artwork = track?.Artwork?.Url(600);
        if (track is { Artwork: null }) _ = FillArtworkAsync(track);
        SourceLabel = Source();
        IsDiscovery = _player.CurrentEntry is { IsDiscovery: true };
        ServiceShortName = track?.Provider.DisplayName() ?? "";
        HasVersions = OpenMusic.Core.Library.StandIns.HasVersions(track);
        VersionLabel = HasVersions ? OpenMusic.Core.Library.StandIns.VersionLabel(track!, _player.SongFor(track!)) ?? Strings.T("Original") : "";
        VersionName = HasVersions ? Strings.F("Version: {0}", VersionLabel) : "";
        // A stand-in (a Spotify or SoundCloud song playing from YouTube Music) says so: iOS PlayingService.
        ServiceName = track is null ? ""
            : track.Extra.ContainsKey("substituteFor") && track.Extra.GetValueOrDefault("substituteFrom") is { } raw && ProviderIdExtensions.Parse(raw) is { } from && from != track.Provider
                ? Strings.F("Playing from {0} instead of {1}", track.Provider.DisplayName(), from.DisplayName())
                : Strings.F("From {0}", track.Provider.DisplayName());
        Service = track?.Provider;
        if (track?.Id != _paletteTrackId)
        {
            var index = _player.CurrentIndex ?? -1;
            var forward = index >= _lastIndex || _lastIndex < 0;
            _lastIndex = index;
            if (_paletteTrackId is not null || track is not null) TrackChanged?.Invoke(forward);
            _ = LoadPaletteAsync(track);
        }
        if (track?.Id != _lyricsTrackId) _ = LoadLyrics(track);
        if (track?.Id != _likedTrackId)
        {
            _likedTrackId = track?.Id;
            _ = LoadLikedAsync(track);
        }
    }

    /// <summary>The line below the title: the artists, or that the player waits for the connection.</summary>
    private void SyncArtist() => Artist = _player.IsWaitingForConnection ? Strings.T("Waiting for connection") : _player.Current?.ArtistLine ?? "";

    private void SyncState()
    {
        IsPlaying = _player.IsPlaying;
        IsLoading = _player.State is PlaybackState.Loading or PlaybackState.Buffering;
        PlayPauseGlyphText = IsPlaying ? PauseGlyph : PlayGlyph;
        PlayPauseLabel = Shortcuts.Tip(IsPlaying ? Strings.T("Pause") : Strings.T("Play"), "playpause");
    }

    private void SyncTime()
    {
        var duration = _player.Duration ?? _player.Current?.Duration;
        DurationSeconds = duration is > 0 and var d ? d : 1;
        PositionText = Format.Time(_player.CurrentTime);
        DurationText = duration is null ? "" : Format.Remaining(_player.CurrentTime, duration);
        // Last: full screen shows the texts when this changes.
        Position = Math.Min(_player.CurrentTime, DurationSeconds);
        UpdateLyricIndex();
    }

    internal void SyncRepeat()
    {
        var mode = _player.RepeatMode;
        IsRepeatOn = mode != RepeatMode.Off;
        RepeatGlyph = mode == RepeatMode.One ? "" : "";
        RepeatLabel = Shortcuts.Tip(mode switch { RepeatMode.All => Strings.T("Repeat: All"), RepeatMode.One => Strings.T("Repeat: One"), _ => Strings.T("Repeat: Off") }, "repeat");
    }

    private bool _queueSyncPending;

    /// <summary>Queue changes come in bursts (a play replaces the queue, sets the cursor, loads radio): rebuild the lists
    /// once per burst, on the next dispatcher turn.</summary>
    private void ScheduleQueueSync()
    {
        if (_queueSyncPending) return;
        _queueSyncPending = true;
        App.Services.Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _queueSyncPending = false;
            SyncQueue();
        });
    }

    private void SyncQueue()
    {
        // Another list plays: its first step again.
        if (!ReferenceEquals(_shownFor, _player.CurrentContext)) (_shownFor, _upNextShown) = (_player.CurrentContext, QueueStep);
        var upNext = _player.UpNext;
        // A copy that took a song's place reads the same: its row stays.
        Sync(UpNext, [.. upNext.Take(_upNextShown)], (a, b) => a == b, (row, entry) => row.Reads(entry));
        for (var i = 0; i < UpNext.Count; i++) (UpNext[i].Entry, UpNext[i].WhySkipped) = (upNext[i], App.Services?.WhySkipped(upNext[i]));
        SyncFlowLine();
        UpNextHidden = Math.Max(0, upNext.Count - _upNextShown);
        Sync(History, [.. _player.ListeningHistory.Take(30).Select(p => new QueueEntry(p.Track, context: p.Context))], (a, b) => a.Track == b.Track && a.Context == b.Context);
        OneList = _player.CurrentEntry is not null;
        Sync(Before, [.. OneList ? _player.PreviousEntries.TakeLast(PlayedShown) : []], (a, b) => a == b);
        CurrentUid = _player.CurrentEntry?.Uid;
        SourceLabel = Source();
        IsDiscovery = _player.CurrentEntry is { IsDiscovery: true };
        var next = _player.UpNext.FirstOrDefault(e => !e.IsDiscovery);
        var heading = Strings.T(OneList ? "Queue" : "Playing Next");
        UpNextHeader = next?.IsAutoplay == true ? Strings.T("Autoplay")
            : _player.CurrentContext is { Kind: not PlaybackContextKind.Autoplay } context ? $"{heading} · {ContextTitle(context)}"
            : heading;
    }

    /// <summary>The next song's row says how Flow brings it in, as far as it is planned. Not a song that repeats: it isn't in
    /// the list.</summary>
    private void SyncFlowLine()
    {
        var mark = FlowMarker.Mark is { Begun: false } planned && planned.TrackId == _player.Current?.Id && _player.RepeatMode != RepeatMode.One ? planned : null;
        // The first one that isn't skipped.
        var next = UpNext.FirstOrDefault(row => !_player.IsPassedOver(row.Entry.Uid));
        for (var i = 0; i < UpNext.Count; i++)
        {
            var shown = mark is not null && UpNext[i] == next && next.Entry.Track.Id == mark.NextId ? mark : null;
            (UpNext[i].FlowBrief, UpNext[i].FlowLine) = shown is null ? ("", "") : (FlowText.Line(shown, way: false), FlowText.Line(shown));
        }
    }

    /// <summary>A party's wishes came, went or got another name: the rows that show one, and where the song comes from.</summary>
    internal void RefreshWishes()
    {
        foreach (var row in UpNext) row.Wish = App.Services.Party.WishLabel(row.Entry.Uid) ?? "";
        SourceLabel = Source();
    }

    /// <summary>Where the current song comes from; one of Shuffle &amp; Discover's isn't in the playlist at all.</summary>
    /// <summary>Playing in sync with other devices; the services are still being made when the first song is shown.</summary>
    private static string? InSync() => App.Services?.Sync?.Label;

    private string Source() => InSync() is { } together ? together : _player.CurrentEntry is { } entry && App.Services.Party?.WishLabel(entry.Uid) is { } wish ? wish : _player.CurrentEntry is { IsDiscovery: true } ? Strings.T("Discovered for you") : ContextLabel(_player.CurrentContext);

    /// <summary>Changes only the rows that changed: rebuilding the whole list on every queue change made it blink, also
    /// when nothing in it was different.</summary>
    private static void Sync(ObservableCollection<QueueRow> rows, IReadOnlyList<QueueEntry> entries, Func<QueueEntry, QueueEntry, bool> same,
        Func<QueueRow, QueueEntry, bool>? reads = null)
    {
        bool Same(QueueRow row, QueueEntry entry) => same(row.Entry, entry) || reads?.Invoke(row, entry) == true;
        var start = 0;
        while (start < rows.Count && start < entries.Count && Same(rows[start], entries[start])) start++;
        var end = 0; // rows that stay at the end
        while (end < rows.Count - start && end < entries.Count - start && Same(rows[rows.Count - 1 - end], entries[entries.Count - 1 - end])) end++;
        if (rows.Count - start - end <= 200 && entries.Count - start - end <= 200)
        {
            for (var i = rows.Count - end - 1; i >= start; i--)
                if (!entries.Skip(start).Take(entries.Count - end - start).Any(e => Same(rows[i], e)))
                    rows.RemoveAt(i);
            for (var i = start; i < entries.Count - end; i++)
            {
                var from = i;
                while (from < rows.Count - end && !Same(rows[from], entries[i])) from++;
                if (from >= rows.Count - end) rows.Insert(i, new QueueRow(entries[i]));
                else if (from != i) rows.Move(from, i);
            }
            while (rows.Count > entries.Count) rows.RemoveAt(entries.Count - end);
            return;
        }
        // A long list in another order (a big playlist shuffled): its rows anew.
        while (rows.Count > start + end) rows.RemoveAt(rows.Count - end - 1);
        for (var i = start; i < entries.Count - end; i++) rows.Insert(i, new QueueRow(entries[i]));
    }

    /// <summary>A song without artwork (handed over from another device): show its listing's once it's found.</summary>
    private async Task FillArtworkAsync(Track track)
    {
        var art = await TrackArtwork.FindAsync(track);
        if (art is not null && _player.Current?.Id == track.Id && Artwork is null)
        {
            Artwork = art.Url(600);
            _paletteTrackId = null;
            _ = LoadPaletteAsync(track with { Artwork = art });
        }
    }

    private async Task LoadLyrics(Track? track)
    {
        _lyricsTrackId = track?.Id;
        var request = ++_lyricsRequest;
        _currentLyrics = null;
        FoundLyrics = null;
        _lyricsKey = track is null ? null : _lyrics.Key(track);
        LyricLines.Clear();
        CurrentLyricIndex = -1;
        HasLyrics = false;
        NoLyrics = false;
        LyricsFailed = false;
        if (track is null)
        {
            LyricsStatus = "";
            return;
        }
        var cached = _lyrics.Cached(track);
        LyricsStatus = cached is null ? Strings.T("Loading lyrics…") : "";
        var lyrics = cached ?? await _lyrics.LoadAsync(track);
        if (request != _lyricsRequest) return;
        if (lyrics is null && _lyrics.Failed(track))
        {
            LyricsStatus = Strings.T("Lyrics couldn't be loaded");
            LyricsFailed = true;
            return;
        }
        if (lyrics is null || lyrics.Lines.Count == 0)
        {
            LyricsStatus = Strings.T("No lyrics for this song");
            NoLyrics = true;
            return;
        }
        TakeLyrics(track, lyrics);
    }

    /// <summary>Asks for the song's lyrics again after a failure (Try Again, or the connection is back).</summary>
    public void RetryLyrics()
    {
        if (LyricsFailed) _ = LoadLyrics(_player.Current);
    }

    private double _lyricTime;

    private void UpdateLyricIndex()
    {
        if (_currentLyrics is not { IsSynced: true } lyrics) return;
        // Show a line a moment early, as it reads more naturally with the singing.
        var time = _player.CurrentTime;
        var index = lyrics.LineIndex(time + 0.25) ?? -1;
        var jumped = LineFollow.Jumped(_lyricTime, time);
        _lyricTime = time;
        if (index == CurrentLyricIndex && !jumped) return;
        CurrentLyricIndex = index;
        foreach (var row in LyricLines)
        {
            row.IsCurrent = row.Index == index;
            row.IsPast = row.Index < index;
        }
        LyricIndexChanged?.Invoke(index);
    }
}
