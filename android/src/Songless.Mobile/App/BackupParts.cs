using System.Text.Json;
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
        ("app.accent", (m, s) => s.Accent = m.Settings.Accent, (m, s) => { Look.SetAccent(m.Settings.Accent = s.Accent); m.FollowSong(); }),
        ("app.language", (m, s) => s.Language = m.Settings.Language is "system" ? "" : m.Settings.Language, (m, s) => L.Apply(m.Settings.Language = s.Language is "" ? "system" : s.Language)),
        ("downloads.liked", (m, s) => s.DownloadLiked = m.Settings.DownloadLiked, (m, s) => m.Downloads.DownloadLiked = s.DownloadLiked),
        ("downloads.kept", (m, s) => s.Kept = [.. m.Settings.KeptCollections], (m, s) => m.Downloads.RestoreKept(s.Kept)),
        // The core keeps this one with the iPhone's own.
        (Cellular, (m, s) => s.Carried[Cellular] = m.Settings.OverCellular, (m, s) => m.Downloads.OverCellular = s.Carried[Cellular] is true),
        ("downloads.smartLimit", (m, s) => s.SmartLimit = m.Downloads.Smart.Limit, (_, _) => { }),
        ("downloads.smartSources", (m, s) => s.SmartSources = [.. m.Downloads.Smart.Sources], (_, _) => { }),
        ("downloads.smartPlaylists", (m, s) => s.SmartPlaylists = [.. m.Settings.SmartPlaylists], (_, _) => { }),
        // All four at once.
        ("downloads.smart", (m, s) => s.SmartDownloads = m.Settings.SmartDownloads, (m, s) => m.Downloads.Smart.Restore(s.SmartDownloads, s.SmartLimit, s.SmartSources, s.SmartPlaylists)),
        ("mixes.removed", (m, s) => s.RemovedMixes = m.Mixes.Removed.ToDictionary(), (m, s) => m.Mixes.MergeRemoved(s.RemovedMixes)),
    ];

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
        foreach (var part in Own) part.Take(model, state);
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
