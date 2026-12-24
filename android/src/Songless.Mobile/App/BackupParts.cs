using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>The app's settings to and from a backup's (docs/backup.md). A setting this app doesn't have is left out of the
/// file, so the other device keeps its own; one that came with a restored backup is kept and written back.</summary>
public static class BackupParts
{
    /// <summary>One line for each setting the app has: its key, its value into the backup's state, and a restored one out of
    /// it, told to whoever shows or plays by it.</summary>
    private static readonly (string Key, Action<AppModel, BackupState> Fill, Action<AppModel, BackupState> Take)[] Own =
    [
        ("playback.autoplay", (m, s) => s.Autoplay = m.Settings.Autoplay, (m, s) => m.Player.Autoplay = m.Settings.Autoplay = s.Autoplay),
        ("playback.normalizeVolume", (m, s) => s.NormalizeVolume = m.Settings.Normalize, (m, s) => m.Player.NormalizationEnabled = m.Settings.Normalize = s.NormalizeVolume),
        ("playback.crossfadeSeconds", (m, s) => s.CrossfadeSeconds = m.Settings.Crossfade, (m, s) => m.Player.CrossfadeDuration = m.Settings.Crossfade = s.CrossfadeSeconds),
        ("playback.youtubeStandIn", (m, s) => s.YouTubeStandIn = m.Settings.YouTubeStandIn, (m, s) => m.Settings.YouTubeStandIn = s.YouTubeStandIn),
        ("nowPlaying.songColoredProgress", (m, s) => s.SongColoredProgress = m.Settings.SongColoredProgress, (m, s) => m.Settings.SongColoredProgress = s.SongColoredProgress),
        ("nowPlaying.cleanTitles", (m, s) => s.CleanTitles = m.Settings.CleanTitles, (m, s) => TitleNoise.Enabled = m.Settings.CleanTitles = s.CleanTitles),
        ("nowPlaying.lyricsStyle", (m, s) => s.LyricsStyle = m.Settings.LyricsStyle, (m, s) => m.Settings.LyricsStyle = s.LyricsStyle),
        ("lyrics.keep", (m, s) => s.LyricsKeep = m.Settings.KeepLyrics, (m, s) => m.Settings.KeepLyrics = s.LyricsKeep),
        ("own.lookup", (m, s) => s.OwnLookup = m.Settings.OwnLookup, (m, s) => m.Own.SetLookUp(s.OwnLookup)),
        ("app.accent", (m, s) => s.Accent = m.Settings.Accent, (m, s) => { Look.SetAccent(m.Settings.Accent = s.Accent); m.FollowSong(); }),
        ("app.language", (m, s) => s.Language = m.Settings.Language is "system" ? "" : m.Settings.Language, (m, s) => L.Apply(m.Settings.Language = s.Language is "" ? "system" : s.Language)),
        ("downloads.liked", (m, s) => s.DownloadLiked = m.Settings.DownloadLiked, (m, s) => m.Downloads.DownloadLiked = s.DownloadLiked),
        ("downloads.kept", (m, s) => s.Kept = [.. m.Settings.KeptCollections], (m, s) => m.Downloads.RestoreKept(s.Kept)),
        // The core keeps this one with the iPhone's own.
        (Cellular, (m, s) => s.Carried[Cellular] = m.Settings.OverCellular, (m, s) => m.Downloads.OverCellular = s.Carried[Cellular] is true),
        // So are Auto Mode's. The outputs it opens for are this phone's pairings and stay here.
        ("autoMode.opens", (m, s) => s.Carried["autoMode.opens"] = m.Settings.AutoModeOpens, (m, s) => m.Settings.AutoModeOpens = s.Carried["autoMode.opens"] is true),
        ("autoMode.resumes", (m, s) => s.Carried["autoMode.resumes"] = m.Settings.AutoModeResumes, (m, s) => m.Settings.AutoModeResumes = s.Carried["autoMode.resumes"] is true),
        ("autoMode.closes", (m, s) => s.Carried["autoMode.closes"] = m.Settings.AutoModeCloses, (m, s) => m.Settings.AutoModeCloses = s.Carried["autoMode.closes"] is not false),
        ("autoMode.keepsScreenOn", (m, s) => s.Carried["autoMode.keepsScreenOn"] = m.Settings.AutoModeKeepsScreenOn, (m, s) => m.Settings.AutoModeKeepsScreenOn = s.Carried["autoMode.keepsScreenOn"] is not false),
        ("autoMode.like", (m, s) => s.Carried["autoMode.like"] = m.Settings.AutoModeLike, (m, s) => m.Settings.AutoModeLike = s.Carried["autoMode.like"] is not false),
        ("autoMode.plainBackground", (m, s) => s.Carried["autoMode.plainBackground"] = m.Settings.AutoModePlainBackground, (m, s) => m.Settings.AutoModePlainBackground = s.Carried["autoMode.plainBackground"] is true),
        ("autoMode.button", (m, s) => s.Carried["autoMode.button"] = m.Settings.AutoModeButton, (m, s) => m.Settings.AutoModeButton = AutoModeButton.Valid(s.Carried["autoMode.button"] as string)),
        ("downloads.smartLimit", (m, s) => s.SmartLimit = m.Downloads.Smart.Limit, (_, _) => { }),
        ("downloads.smartSources", (m, s) => s.SmartSources = [.. m.Downloads.Smart.Sources], (_, _) => { }),
        ("downloads.smartPlaylists", (m, s) => s.SmartPlaylists = [.. m.Settings.SmartPlaylists], (_, _) => { }),
        // All four at once.
        ("downloads.smart", (m, s) => s.SmartDownloads = m.Settings.SmartDownloads, (m, s) => m.Downloads.Smart.Restore(s.SmartDownloads, s.SmartLimit, s.SmartSources, s.SmartPlaylists)),
        ("downloads.fromDevices", (m, s) => s.SongsFromDevices = m.Settings.SongsFromDevices, (m, s) => m.Settings.SongsFromDevices = s.SongsFromDevices),
        ("playback.crossfadeCurve", (m, s) => s.CrossfadeCurve = m.Settings.CrossfadeCurve, (m, s) => m.Settings.CrossfadeCurve = s.CrossfadeCurve),
        ("playback.gaplessAlbums", (m, s) => s.GaplessAlbums = m.Settings.GaplessAlbums, (m, s) => m.Settings.GaplessAlbums = s.GaplessAlbums),
        ("playback.fadeOnPause", (m, s) => s.FadeOnPause = m.Settings.FadeOnPause, (m, s) => m.Settings.FadeOnPause = s.FadeOnPause),
        ("playback.skipSilence", (m, s) => s.SkipSilence = m.Settings.SkipSilence, (m, s) => m.Settings.SkipSilence = s.SkipSilence),
        ("playback.softNext", (m, s) => s.SoftNext = m.Settings.SoftNext, (m, s) => m.Settings.SoftNext = s.SoftNext),
        ("playback.soundCloudFallback", (m, s) => s.SoundCloudFallback = m.Settings.SoundCloudFallsBack, (m, s) => m.Settings.SoundCloudFallback = s.SoundCloudFallback),
        ("playback.soundCloudStandIn", (m, s) => s.SoundCloudStandIn = m.Settings.SoundCloudStandIn, (m, s) => m.Settings.SoundCloudStandIn = s.SoundCloudStandIn),
        ("playback.sleepTimerMinutes", (m, s) => s.SleepTimerMinutes = (int)Math.Round(m.Settings.SleepMinutes), (m, s) => m.Settings.SleepMinutes = s.SleepTimerMinutes),
        ("playback.keepScreenOn", (m, s) => s.KeepScreenOnMinutes = m.Settings.KeepScreenOnMinutes, (m, s) => m.Settings.KeepScreenOnMinutes = s.KeepScreenOnMinutes),
        // The state has the app's own Flow and equalizer: a restore changes them in place, and the last line tells.
        ("playback.flow", (m, s) => s.Flow = m.Settings.Flow, (_, _) => { }),
        ("playback.flowDefault", (_, _) => { }, (_, _) => { }),
        ("playback.transitions", (_, _) => { }, (_, _) => { }),
        ("playback.pairTransitions", (_, _) => { }, (_, _) => { }),
        ("playback.flowVersion", (_, _) => { }, (_, _) => { }),
        ("playback.flowCharacter", (_, _) => { }, (_, _) => { }),
        ("playback.flowLength", (_, _) => { }, (_, _) => { }),
        ("playback.flowIntensity", (_, _) => { }, (_, _) => { }),
        ("playback.flowBassHandover", (_, _) => { }, (_, _) => { }),
        ("playback.flowProtectVocals", (_, _) => { }, (_, _) => { }),
        ("playback.flowHarmony", (_, _) => { }, (_, _) => { }),
        ("playback.flowEvenLoudness", (_, _) => { }, (_, _) => { }),
        ("playback.flowNaturalOutros", (_, _) => { }, (_, _) => { }),
        ("playback.flowPlaylists", (_, _) => { }, (m, _) => m.Settings.Flow.Changed?.Invoke()),
        ("playback.flowMarker", (m, s) => s.FlowMarker = m.Settings.FlowMarker, (m, s) => m.Settings.FlowMarker = s.FlowMarker),
        ("eq.on", (m, s) => s.Equalizer = m.Settings.Equalizer, (_, _) => { }),
        ("eq.preset", (_, _) => { }, (_, _) => { }),
        ("eq.gains", (_, _) => { }, (m, _) => m.ApplySound()),
        ("eq.allDevices", (m, s) => s.SameEqualizer = m.Settings.SameEqualizer, (m, s) => m.Settings.SameEqualizer = s.SameEqualizer),
        ("playback.canvas", (m, s) => s.Canvas = m.Settings.Canvas, (m, s) => m.Canvases.Turn(s.Canvas)),
        // They join what an earlier backup left.
        ("canvas.choices.v1", (m, s) => { foreach (var (song, choice) in m.Canvases.Saved()) s.CanvasChoices[song] = choice; }, (m, s) => m.Canvases.Restore(s.CanvasChoices)),
        ("nowPlaying.soundPicture", (m, s) => s.SoundPicture = m.Settings.SoundPicture, (m, s) => m.Settings.SoundPicture = s.SoundPicture),
        ("lyrics.translate", (m, s) => s.LyricsTranslate = m.Settings.LyricsTranslate, (m, s) => m.Settings.LyricsTranslate = s.LyricsTranslate),
        ("lyrics.translateTo", (m, s) => s.LyricsTranslateTo = m.Settings.LyricsTranslateTo, (m, s) => m.Settings.LyricsTranslateTo = s.LyricsTranslateTo),
        ("home.stats", (m, s) => s.HomeStats = m.Settings.HomeStats, (m, s) => m.Settings.HomeStats = s.HomeStats),
        ("suggest.continueListening", (m, s) => s.ContinueListening = m.Settings.ContinueListening, (m, s) => m.Settings.ContinueListening = s.ContinueListening),
        ("suggest.dailyMix", (m, s) => s.DailyMix = m.Settings.DailyMix, (m, s) => m.Settings.DailyMix = s.DailyMix),
        ("suggest.finds", (m, s) => s.Finds = m.Settings.Finds, (m, s) => m.Settings.Finds = s.Finds),
        ("suggest.releaseRadar", (m, s) => s.ReleaseRadar = m.Settings.ReleaseRadar, (m, s) => m.Settings.ReleaseRadar = s.ReleaseRadar),
        ("suggest.releaseNotices", (m, s) => s.ReleaseNotices = m.Settings.ReleaseNotices, (m, s) => m.Settings.ReleaseNotices = s.ReleaseNotices),
        ("services.main", (m, s) => s.MainService = MainService.Valid(m.Settings.MainService), (m, s) => m.Settings.MainService = s.MainService),
        ("services.onlyMain", (m, s) => s.OnlyMainService = m.Settings.OnlyMainService, (m, s) => m.Settings.OnlyMainService = s.OnlyMainService),
        ("mixes.removed", (m, s) => s.RemovedMixes = m.Mixes.Removed.ToDictionary(), (m, s) => m.Mixes.MergeRemoved(s.RemovedMixes)),
        // Newer settings the backup carries (audit 2026-12-20, BUG-27).
        ("nowPlaying.lockScreenLyrics", (m, s) => s.LockScreenLyrics = m.Settings.LiveLyrics, (m, s) => { m.Settings.LiveLyrics = s.LockScreenLyrics; m.LiveLyrics.Update(); }),
        ("lyrics.size", (m, s) => s.LyricsSize = m.Settings.LyricsSize, (m, s) => m.Settings.LyricsSize = s.LyricsSize),
        ("lyrics.align", (m, s) => s.LyricsAlign = m.Settings.LyricsAlign, (m, s) => m.Settings.LyricsAlign = s.LyricsAlign),
        ("playback.keepScreenOnWithLyrics", (m, s) => s.Carried["playback.keepScreenOnWithLyrics"] = m.Settings.KeepScreenOnWithLyrics,
            (m, s) => m.Settings.KeepScreenOnWithLyrics = s.Carried.GetValueOrDefault("playback.keepScreenOnWithLyrics") is not false),
        ("playback.shownOnly", (m, s) => s.ShownOnly = [.. new[] { m.Settings.SpotifyPlayback == "youtube" ? "spotify" : null, m.Settings.SoundCloudAlwaysYouTube ? "soundcloud" : null }.OfType<string>()],
            (m, s) => { m.Settings.SpotifyPlayback = s.ShownOnly.Contains("spotify") ? "youtube" : "connect"; m.Settings.SoundCloudAlwaysYouTube = s.ShownOnly.Contains("soundcloud"); }),
        ("playback.playedSongsLimit", (m, s) => s.PlayedSongsLimit = m.Settings.PlayedSongsLimit,
            (m, s) => { m.Settings.PlayedSongsLimit = s.PlayedSongsLimit; m.Played.Limit = s.PlayedSongsLimit * PlayedSongs.Megabyte; }),
        // What the listener took out of History, so Spotify's recently played doesn't bring it back on the new phone (audit
        // 2026-12-20, BUG-27). A copy: reading a backup adds to the state, the phone's own takes it only with the rest.
        ("history.clearedAt", (m, s) => s.HistoryForgetting = Copy(m.Settings.HistoryForgetting), (m, s) => m.Settings.HistoryForgetting = Copy(s.HistoryForgetting)),
        ("history.forgotten", (m, s) => s.HistoryForgetting = Copy(m.Settings.HistoryForgetting), (m, s) => m.Settings.HistoryForgetting = Copy(s.HistoryForgetting)),
    ];

    private static HistoryForgetting Copy(HistoryForgetting h) => new() { ClearedAt = h.ClearedAt, Forgotten = [.. h.Forgotten] };

    private const string Cellular = "downloads.cellular";
    private static readonly HashSet<string> OwnKeys = [.. Own.Select(o => o.Key)];

    private static BackupState State(AppModel model)
    {
        var state = new BackupState();
        BackupSettings.Read(model.Settings.BackupCarried.Select(p => (p.Key, Value: Plain(p.Value))).Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!), state);
        foreach (var part in Own) part.Fill(model, state);
        return state;
    }

    public static Dictionary<string, object> Write(AppModel model) =>
        BackupSettings.Write(State(model)).Where(p => OwnKeys.Contains(p.Key) || model.Settings.BackupCarried.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value);

    public static void Read(AppModel model, IReadOnlyDictionary<string, object> settings)
    {
        var state = State(model);
        foreach (var key in BackupSettings.Read(settings, state)) Log.Info($"backup: {key} unreadable, kept");
        var main = (model.Settings.MainService, model.Settings.OnlyMainService);
        List<SongSource> Sources() => [.. new[] { ProviderId.Spotify, ProviderId.SoundCloud, ProviderId.YouTubeMusic }.Select(model.SourceOf)];
        var sources = Sources();
        foreach (var part in Own) part.Take(model, state);
        if (main != (model.Settings.MainService, model.Settings.OnlyMainService)) model.UseMainService();
        else if (!sources.SequenceEqual(Sources())) model.Player.SourcesChanged();
        // What joins (Flow's transitions, forgotten history) has joined what an earlier backup left.
        var windows = BackupKeys.All.Where(k => k.Only == BackupPlatform.Windows).Select(k => k.Name).ToHashSet();
        var carried = new Dictionary<string, JsonElement>();
        foreach (var (key, value) in BackupSettings.Write(state))
        {
            if (OwnKeys.Contains(key) || windows.Contains(key) || !settings.ContainsKey(key) && !model.Settings.BackupCarried.ContainsKey(key)) continue;
            if (Element(value) is { } element) carried[key] = element;
        }
        model.Settings.BackupCarried = carried;
        model.Settings.Save();
    }

    private static object? Plain(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.String => element.GetString(),
        _ => null,
    };

    private static JsonElement? Element(object value) => value switch
    {
        bool b => JsonSerializer.SerializeToElement(b, MobileJson.Default.Boolean),
        double d => JsonSerializer.SerializeToElement(d, MobileJson.Default.Double),
        string s => JsonSerializer.SerializeToElement(s, MobileJson.Default.String),
        _ => null,
    };
}
