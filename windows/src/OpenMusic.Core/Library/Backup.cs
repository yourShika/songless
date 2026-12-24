using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Settings/BackupService.swift. The file is what the iPhone writes (JSONEncoder, .iso8601 dates,
// sortedKeys), so a backup from the phone opens here and one written here opens there. The keys and their kinds are in
// docs/backup.md; BackupTests checks that this list and the iPhone's are the same.

/// <summary>
/// One file with everything Songless keeps on the device: playlists, history, every play (Stats) and settings
/// (SonglessBackup on the iPhone). Sign-ins are not in it. Settings are the keys of <see cref="BackupKeys"/>, each value
/// written as Swift writes an enum with an associated value: <c>{"bool":{"_0":true}}</c>, <c>{"number":{"_0":6}}</c>,
/// <c>{"text":{"_0":"smooth"}}</c>; a value that isn't one of those (Flow's transitions, the equalizer's gains) is JSON
/// in a text.
/// </summary>
public sealed record SonglessBackup
{
    /// <summary>2 added the plays and the keys beyond <c>playback.*</c> and <c>canvas.*</c>; 1 still opens.</summary>
    public const int CurrentVersion = 2;

    public int Version { get; init; } = CurrentVersion;
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<Mix> Playlists { get; init; } = [];
    public IReadOnlyList<PlayedTrack> History { get; init; } = [];
    /// <summary>The play log (Stats, Recap), oldest first. Empty in a version 1 file.</summary>
    public IReadOnlyList<PlayLog.Play> Plays { get; init; } = [];
    /// <summary>The imported listening histories (<see cref="ImportedHistories"/>) as a text; null when there are none.</summary>
    public string? PlayImports { get; init; }
    /// <summary>bool, double or string values by key.</summary>
    public IReadOnlyDictionary<string, object> Settings { get; init; } = new Dictionary<string, object>();
    /// <summary>Every other collection that is the same on every device (<see cref="SharedRecordStore.Backup"/>): the
    /// records' data (JSON objects) by id, by collection. Empty in a file from before there were any.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Shared { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, string>>();
    /// <summary>Read from a file: songs (in playlists, History and the plays) that couldn't be read and were left out,
    /// for the listener to be told. Never written.</summary>
    public int UnreadableSongs { get; init; }
    /// <summary>Read from a file: entries of its playlists that aren't a playlist this app can read.</summary>
    public int UnreadablePlaylists { get; init; }

    public string Encode()
    {
        var settings = new JsonObject();
        foreach (var (key, value) in Settings.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            JsonNode? inner = value switch
            {
                bool b => new JsonObject { ["bool"] = new JsonObject { ["_0"] = b } },
                string s => new JsonObject { ["text"] = new JsonObject { ["_0"] = s } },
                IConvertible n => new JsonObject { ["number"] = new JsonObject { ["_0"] = Convert.ToDouble(n, CultureInfo.InvariantCulture) } },
                _ => null,
            };
            if (inner is not null) settings[key] = inner;
        }
        var history = new JsonArray();
        foreach (var p in History)
        {
            var entry = new JsonObject();
            if (p.Context is { } context) entry["context"] = JsonNode.Parse(OpenMusicJson.Serialize(context, OpenMusicJsonContext.Default.PlaybackContext));
            entry["playedAt"] = MixStore.Iso(p.PlayedAt);
            entry["track"] = JsonNode.Parse(OpenMusicJson.Serialize(p.Track, OpenMusicJsonContext.Default.Track));
            history.Add((JsonNode)entry);
        }
        // Whether a play is on the hub belongs to the device, so it stays out.
        var plays = new JsonArray();
        foreach (var p in Plays)
        {
            plays.Add((JsonNode)new JsonObject
            {
                ["at"] = MixStore.Iso(p.At),
                ["seconds"] = p.Seconds,
                ["track"] = JsonNode.Parse(OpenMusicJson.Serialize(p.Track, OpenMusicJsonContext.Default.Track)),
            });
        }
        // Keys sorted, as the iPhone writes them (.sortedKeys).
        var root = new JsonObject
        {
            ["created"] = MixStore.Iso(Created),
            ["history"] = history,
            ["playlists"] = MixStore.ToNode(Playlists),
            ["plays"] = plays,
            ["settings"] = settings,
            ["version"] = Version,
        };
        if (Shared.Count > 0) root.Insert(root.IndexOf("version"), "shared", SharedRecordStore.BackupNode(Shared));
        if (PlayImports is not null) root["playImports"] = PlayImports;
        return root.ToJsonString(MixStore.Indented);
    }

    public static SonglessBackup Decode(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root || root["playlists"] is not JsonArray playlists)
            throw new JsonException("This file has no playlists.");
        // Entry by entry: a song this app can't read (a newer app's service, a damaged entry) costs only itself, and is
        // counted for the listener (audit 2026-12-20, BUG-27).
        var unreadable = 0;
        var history = new List<PlayedTrack>();
        if (root["history"] is JsonArray h)
        {
            foreach (var entry in h)
            {
                try
                {
                    if (entry is not JsonObject e || MixStore.TrackFrom(e["track"]) is not { } track) throw new JsonException("not a song");
                    var context = e["context"] is { } c ? OpenMusicJson.Deserialize(c.ToJsonString(), OpenMusicJsonContext.Default.PlaybackContext) : null;
                    history.Add(new PlayedTrack(track, MixStore.ParseIso(e["playedAt"]), context));
                }
                catch (Exception e) when (MixStore.Unreadable(e))
                {
                    unreadable++;
                }
            }
        }
        var plays = new List<PlayLog.Play>();
        if (root["plays"] is JsonArray p)
        {
            foreach (var entry in p)
            {
                try
                {
                    if (entry is not JsonObject e || e["at"] is null || MixStore.TrackFrom(e["track"]) is not { } track) throw new JsonException("not a play");
                    var seconds = e["seconds"] is JsonValue s && s.TryGetValue<double>(out var value) ? value : Math.Min(600, track.Duration ?? 180);
                    plays.Add(new PlayLog.Play { Track = track, At = MixStore.ParseIso(e["at"]), Seconds = seconds });
                }
                catch (Exception e) when (MixStore.Unreadable(e))
                {
                    unreadable++;
                }
            }
        }
        var mixes = MixStore.FromNodeLenient(playlists, out var badPlaylists, out var badSongs);
        unreadable += badSongs;
        var settings = new Dictionary<string, object>();
        if (root["settings"] is JsonObject o)
        {
            foreach (var (key, node) in o)
            {
                if (node is not JsonObject value) continue;
                if (value["bool"]?["_0"] is { } b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False) settings[key] = b.GetValue<bool>();
                else if (value["number"]?["_0"] is { } n && n.GetValueKind() == JsonValueKind.Number) settings[key] = n.GetValue<double>();
                else if (value["text"]?["_0"] is { } x && x.GetValueKind() == JsonValueKind.String) settings[key] = x.GetValue<string>();
            }
        }
        return new SonglessBackup
        {
            Version = root["version"] is JsonValue v && v.TryGetValue<int>(out var version) ? version : 1,
            Created = MixStore.ParseIso(root["created"]),
            Playlists = mixes,
            UnreadablePlaylists = badPlaylists,
            UnreadableSongs = unreadable,
            History = history,
            Plays = [.. plays.OrderBy(play => play.At)],
            PlayImports = root["playImports"] is JsonValue imports && imports.TryGetValue<string>(out var text) ? text : null,
            Settings = settings,
            Shared = SharedRecordStore.FromBackupNode(root["shared"]),
        };
    }
}

/// <summary>How a setting is kept on the iPhone, and so how it travels in a backup.</summary>
public enum BackupValueKind
{
    Bool,
    Number,
    Text,
    /// <summary>JSON the iPhone keeps as <c>Data</c> (Flow's transitions); in the backup, that JSON as text.</summary>
    Data,
    /// <summary>A list of texts; in the backup, a JSON array as text.</summary>
    Strings,
    /// <summary>A list of numbers; in the backup, a JSON array as text.</summary>
    Numbers,
    /// <summary>Unix seconds by UUID (deleted playlists); in the backup, a JSON object as text.</summary>
    SecondsById,
    /// <summary>The Keep Downloaded list; in the backup, a JSON array of <see cref="KeptCollection"/> as text.</summary>
    Kept,
}

/// <summary>Which app a key means something to. The other one leaves it alone: Windows keeps an iPhone-only value as it
/// came and writes it back in its next backup; the iPhone neither writes nor takes a Windows-only one (this PC's volume
/// and speakers).</summary>
public enum BackupPlatform
{
    Both,
    IPhone,
    Windows,
}

public sealed record BackupKey(string Name, BackupValueKind Kind, BackupPlatform Only = BackupPlatform.Both);

/// <summary>The settings a backup carries: the same list as the iPhone's (BackupService.swift), documented in
/// docs/backup.md.</summary>
public static class BackupKeys
{
    public static readonly IReadOnlyList<BackupKey> All =
    [
        // backup-keys:begin
        new("playback.autoplay", BackupValueKind.Bool),
        new("playback.normalizeVolume", BackupValueKind.Bool),
        new("playback.crossfadeSeconds", BackupValueKind.Number),
        new("playback.crossfadeCurve", BackupValueKind.Text),
        new("playback.gaplessAlbums", BackupValueKind.Bool),
        new("playback.fadeOnPause", BackupValueKind.Bool),
        new("playback.skipSilence", BackupValueKind.Bool),
        new("playback.softNext", BackupValueKind.Bool),
        new("playback.sleepTimerMinutes", BackupValueKind.Number),
        new("playback.volume", BackupValueKind.Number, BackupPlatform.Windows),
        new("playback.outputDeviceUID", BackupValueKind.Text, BackupPlatform.Windows),
        new("playback.youtubeStandIn", BackupValueKind.Bool),
        new("playback.soundCloudStandIn", BackupValueKind.Bool),
        new("playback.soundCloudFallback", BackupValueKind.Bool),
        new("playback.keepScreenOn", BackupValueKind.Number),
        new("playback.keepScreenOnWithLyrics", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("playback.shownOnly", BackupValueKind.Strings),
        new("playback.playedSongsLimit", BackupValueKind.Number),
        new("autoMode.opens", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("autoMode.resumes", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("autoMode.closes", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("autoMode.keepsScreenOn", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("autoMode.like", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("autoMode.button", BackupValueKind.Text, BackupPlatform.IPhone),
        new("autoMode.plainBackground", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("playback.canvas", BackupValueKind.Bool),
        new("canvas.choices.v1", BackupValueKind.Data),
        new("playback.flow", BackupValueKind.Bool),
        new("playback.flowMarker", BackupValueKind.Bool),
        new("playback.flowDefault", BackupValueKind.Data),
        new("playback.transitions", BackupValueKind.Data),
        new("playback.pairTransitions", BackupValueKind.Data),
        new("playback.flowPlaylists", BackupValueKind.Strings),
        new("playback.flowVersion", BackupValueKind.Text),
        new("playback.flowCharacter", BackupValueKind.Text),
        new("playback.flowLength", BackupValueKind.Text),
        new("playback.flowIntensity", BackupValueKind.Number),
        new("playback.flowBassHandover", BackupValueKind.Bool),
        new("playback.flowProtectVocals", BackupValueKind.Bool),
        new("playback.flowHarmony", BackupValueKind.Bool),
        new("playback.flowEvenLoudness", BackupValueKind.Bool),
        new("playback.flowNaturalOutros", BackupValueKind.Bool),
        new("nowPlaying.songColoredProgress", BackupValueKind.Bool),
        new("nowPlaying.cleanTitles", BackupValueKind.Bool),
        new("nowPlaying.lyricsStyle", BackupValueKind.Text),
        new("nowPlaying.soundPicture", BackupValueKind.Bool),
        new("nowPlaying.lockScreenLyrics", BackupValueKind.Bool),
        new("lyrics.keep", BackupValueKind.Bool),
        new("lyrics.translate", BackupValueKind.Bool),
        new("lyrics.translateTo", BackupValueKind.Text),
        new("lyrics.size", BackupValueKind.Text),
        new("lyrics.align", BackupValueKind.Text),
        new("app.accent", BackupValueKind.Text),
        new("eq.on", BackupValueKind.Bool),
        new("eq.preset", BackupValueKind.Text),
        new("eq.gains", BackupValueKind.Numbers),
        new("eq.allDevices", BackupValueKind.Bool),
        new("downloads.liked", BackupValueKind.Bool),
        new("downloads.fromDevices", BackupValueKind.Bool),
        new("downloads.kept", BackupValueKind.Kept),
        new("downloads.cellular", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("downloads.smart", BackupValueKind.Bool),
        new("downloads.smartLimit", BackupValueKind.Number),
        new("downloads.smartSources", BackupValueKind.Strings),
        new("downloads.smartPlaylists", BackupValueKind.Kept),
        new("home.stats", BackupValueKind.Bool),
        new("app.language", BackupValueKind.Text),
        new("suggest.continueListening", BackupValueKind.Bool),
        new("suggest.dailyMix", BackupValueKind.Bool),
        new("suggest.finds", BackupValueKind.Bool),
        new("suggest.releaseRadar", BackupValueKind.Bool),
        new("suggest.releaseNotices", BackupValueKind.Bool),
        new("services.main", BackupValueKind.Text),
        new("services.onlyMain", BackupValueKind.Bool),
        new("own.lookup", BackupValueKind.Bool),
        new("spotlight.on", BackupValueKind.Bool, BackupPlatform.IPhone),
        new("history.clearedAt", BackupValueKind.Number),
        new("history.forgotten", BackupValueKind.Strings),
        new("mixes.removed", BackupValueKind.SecondsById),
        // backup-keys:end
    ];

    /// <summary>Where Windows put its Flow choices in version 1 backups (FlowSettings' JSON as text); still read.</summary>
    public const string LegacyWindowsFlow = "windows.flowSettings";
}

/// <summary>Everything the backup's settings stand for on Windows, as one object the app fills from its stores before a
/// backup and copies back after a restore. <see cref="Flow"/>, <see cref="Equalizer"/> and <see cref="HistoryForgetting"/>
/// may be the app's own objects: a restore changes them in place.</summary>
public sealed class BackupState
{
    public bool Autoplay { get; set; } = true;
    public bool NormalizeVolume { get; set; } = true;
    public double CrossfadeSeconds { get; set; }
    public string CrossfadeCurve { get; set; } = "smooth";
    public bool GaplessAlbums { get; set; } = true;
    public bool FadeOnPause { get; set; }
    public bool SkipSilence { get; set; }
    public bool SoftNext { get; set; }
    public int SleepTimerMinutes { get; set; } = 30;
    /// <summary>0…1.</summary>
    public double Volume { get; set; } = 1;
    /// <summary>A Windows device id, or null for Windows' default.</summary>
    public string? OutputDevice { get; set; }
    public bool YouTubeStandIn { get; set; } = true;
    public bool SoundCloudStandIn { get; set; } = true;
    /// <summary>A SoundCloud song that can't play comes from YouTube Music. Whoever writes a backup sets what applies now;
    /// null: not told, and left out. A file without it leaves the device's as it is.</summary>
    public bool? SoundCloudFallback { get; set; }
    /// <summary>The iPhone's minutes: 0 off, -1 always.</summary>
    public int KeepScreenOnMinutes { get; set; }
    public bool Canvas { get; set; } = true;
    /// <summary>The chosen Canvases by song id, each as the iPhone's JSON (<c>{"off":{}}</c> or <c>{"video":{…}}</c>).
    /// A restore joins these; the backup's wins for the same song.</summary>
    public Dictionary<string, JsonObject> CanvasChoices { get; set; } = new(StringComparer.Ordinal);
    public bool FlowMarker { get; set; } = true;
    public FlowSettings Flow { get; set; } = new();
    public bool SongColoredProgress { get; set; } = true;
    public bool CleanTitles { get; set; } = true;
    public string LyricsStyle { get; set; } = "classic";
    public bool SoundPicture { get; set; }
    /// <summary>The sung line on the Lock Screen (iPhone, Android) or in Media Controls (Windows).</summary>
    public bool LockScreenLyrics { get; set; }
    /// <summary>The full lyrics: small, medium, large or huge, and left or center.</summary>
    public string LyricsSize { get; set; } = "medium";
    public string LyricsAlign { get; set; } = "left";
    /// <summary>Services whose songs always play from YouTube Music ("spotify", "soundcloud"), sorted.</summary>
    public List<string> ShownOnly { get; set; } = [];
    /// <summary>What songs heard may take on the disk, in MB (<see cref="Library.PlayedSongs"/>).</summary>
    public int PlayedSongsLimit { get; set; } = Library.PlayedSongs.DefaultLimit;
    public bool LyricsKeep { get; set; } = true;
    public bool LyricsTranslate { get; set; }
    public string LyricsTranslateTo { get; set; } = "";
    public string Accent { get; set; } = AccentShades.Automatic;
    public EqualizerSettings Equalizer { get; set; } = new();
    /// <summary>Settings › Suggestions: what Home shows of Songless's own, and Release Radar's notification.</summary>
    public bool ContinueListening { get; set; } = true;
    public bool DailyMix { get; set; } = true;
    public bool Finds { get; set; } = true;
    public bool ReleaseRadar { get; set; } = true;
    public bool ReleaseNotices { get; set; }

    /// <summary>The Main Service (<see cref="Library.MainService"/>): a service's raw value, "" for all of them.</summary>
    public string MainService { get; set; } = Library.MainService.AllServices;
    public bool OnlyMainService { get; set; }

    /// <summary>Your Files, Look Up Online: covers, lyrics and Canvas for the listener's own files.</summary>
    public bool OwnLookup { get; set; } = true;

    /// <summary>Stats and the Recap on Home.</summary>
    public bool HomeStats { get; set; } = true;

    public bool SameEqualizer { get; set; }
    public bool SongsFromDevices { get; set; } = true;
    public bool DownloadLiked { get; set; }
    /// <summary>Keep Downloaded (a restore joins these).</summary>
    public List<KeptCollection> Kept { get; set; } = [];
    public bool SmartDownloads { get; set; }
    /// <summary>What Smart Downloads may take, in GB.</summary>
    public int SmartLimit { get; set; } = Library.SmartDownloads.DefaultLimit;
    /// <summary>Where their songs come from.</summary>
    public List<string> SmartSources { get; set; } = [.. Library.SmartDownloads.AllSources];
    /// <summary>Their playlists (a restore joins these).</summary>
    public List<KeptCollection> SmartPlaylists { get; set; } = [];
    /// <summary>"" follows the system; else en, de or pl.</summary>
    public string Language { get; set; } = "";
    public HistoryForgetting HistoryForgetting { get; set; } = new();
    /// <summary>Deleted playlists and when (a restore merges into these).</summary>
    public Dictionary<Guid, DateTimeOffset> RemovedMixes { get; set; } = [];
    /// <summary>Values of iPhone-only keys, kept as they came so the next backup carries them back.</summary>
    public Dictionary<string, object> Carried { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>The backup's settings to and from <see cref="BackupState"/>.</summary>
public static class BackupSettings
{
    public static readonly string[] Languages = ["", "en", "de", "pl"];
    private static readonly string[] LyricsSizes = ["small", "medium", "large", "huge"];
    /// <summary>The services that can be set to only show songs (iOS <c>shownOnly</c>).</summary>
    private static readonly string[] ShownOnlyServices = ["spotify", "soundcloud"];

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The settings for a backup, by key.</summary>
    public static Dictionary<string, object> Write(BackupState state)
    {
        var flow = state.Flow;
        var eq = state.Equalizer.Normalize();
        var d = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["playback.autoplay"] = state.Autoplay,
            ["playback.normalizeVolume"] = state.NormalizeVolume,
            ["playback.crossfadeSeconds"] = state.CrossfadeSeconds,
            ["playback.crossfadeCurve"] = state.CrossfadeCurve,
            ["playback.gaplessAlbums"] = state.GaplessAlbums,
            ["playback.fadeOnPause"] = state.FadeOnPause,
            ["playback.skipSilence"] = state.SkipSilence,
            ["playback.softNext"] = state.SoftNext,
            ["playback.sleepTimerMinutes"] = (double)state.SleepTimerMinutes,
            ["playback.volume"] = state.Volume,
            ["playback.youtubeStandIn"] = state.YouTubeStandIn,
            ["playback.soundCloudStandIn"] = state.SoundCloudStandIn,
            ["playback.keepScreenOn"] = (double)state.KeepScreenOnMinutes,
            ["playback.canvas"] = state.Canvas,
            ["playback.flow"] = flow.Flow,
            ["playback.flowMarker"] = state.FlowMarker,
            ["playback.flowDefault"] = JsonSerializer.Serialize(flow.FlowDefault, FlowJsonContext.Relaxed.TransitionChoice),
            ["playback.transitions"] = JsonSerializer.Serialize(flow.Transitions, FlowJsonContext.Relaxed.DictionaryStringTransitionChoice),
            ["playback.pairTransitions"] = JsonSerializer.Serialize(flow.PairTransitions, FlowJsonContext.Relaxed.DictionaryStringTransitionChoice),
            ["playback.flowPlaylists"] = Strings(flow.FlowPlaylists),
            ["playback.flowVersion"] = LenientEnumConverter<FlowVersion>.Raw(flow.Version),
            ["playback.flowCharacter"] = LenientEnumConverter<FlowCharacter>.Raw(flow.Taste.Character),
            ["playback.flowLength"] = LenientEnumConverter<FlowLength>.Raw(flow.Taste.Length),
            ["playback.flowIntensity"] = (double)flow.Taste.Intensity,
            ["playback.flowBassHandover"] = flow.Taste.BassHandover,
            ["playback.flowProtectVocals"] = flow.Taste.ProtectVocals,
            ["playback.flowHarmony"] = flow.Taste.Harmony,
            ["playback.flowEvenLoudness"] = flow.Taste.EvenLoudness,
            ["playback.flowNaturalOutros"] = flow.Taste.NaturalOutros,
            ["nowPlaying.songColoredProgress"] = state.SongColoredProgress,
            ["nowPlaying.cleanTitles"] = state.CleanTitles,
            ["nowPlaying.lyricsStyle"] = state.LyricsStyle,
            ["nowPlaying.soundPicture"] = state.SoundPicture,
            ["nowPlaying.lockScreenLyrics"] = state.LockScreenLyrics,
            ["lyrics.size"] = state.LyricsSize,
            ["lyrics.align"] = state.LyricsAlign,
            ["playback.shownOnly"] = Strings(state.ShownOnly.Order(StringComparer.Ordinal)),
            ["playback.playedSongsLimit"] = (double)state.PlayedSongsLimit,
            ["lyrics.keep"] = state.LyricsKeep,
            ["lyrics.translate"] = state.LyricsTranslate,
            ["lyrics.translateTo"] = state.LyricsTranslateTo,
            ["app.accent"] = AccentShades.Valid(state.Accent),
            ["eq.on"] = eq.IsOn,
            ["eq.gains"] = Numbers(eq.Gains),
            ["suggest.continueListening"] = state.ContinueListening,
            ["suggest.dailyMix"] = state.DailyMix,
            ["suggest.finds"] = state.Finds,
            ["suggest.releaseRadar"] = state.ReleaseRadar,
            ["suggest.releaseNotices"] = state.ReleaseNotices,
            ["services.main"] = MainService.Valid(state.MainService),
            ["services.onlyMain"] = state.OnlyMainService,
            ["own.lookup"] = state.OwnLookup,
            ["downloads.smart"] = state.SmartDownloads,
            ["downloads.smartLimit"] = (double)state.SmartLimit,
            ["downloads.smartSources"] = Strings(state.SmartSources),
            ["home.stats"] = state.HomeStats,
            ["eq.allDevices"] = state.SameEqualizer,
            ["downloads.liked"] = state.DownloadLiked,
            ["downloads.fromDevices"] = state.SongsFromDevices,
            ["app.language"] = state.Language,
        };
        if (state.OutputDevice is { Length: > 0 } device) d["playback.outputDeviceUID"] = device;
        if (state.SoundCloudFallback is { } fallback) d["playback.soundCloudFallback"] = fallback;
        if (state.CanvasChoices.Count > 0)
        {
            var choices = new JsonObject();
            foreach (var (song, choice) in state.CanvasChoices.OrderBy(p => p.Key, StringComparer.Ordinal)) choices[song] = choice.DeepClone();
            d["canvas.choices.v1"] = choices.ToJsonString(Compact);
        }
        if (state.Kept.Count > 0) d["downloads.kept"] = KeptText(state.Kept);
        if (state.SmartPlaylists.Count > 0) d["downloads.smartPlaylists"] = KeptText(state.SmartPlaylists);
        // Left out when unset, as the iPhone has no value then.
        if (eq.Preset is { } preset) d["eq.preset"] = preset;
        if (state.HistoryForgetting.ClearedAt > 0) d["history.clearedAt"] = state.HistoryForgetting.ClearedAt;
        if (state.HistoryForgetting.Forgotten.Count > 0) d["history.forgotten"] = Strings(state.HistoryForgetting.Forgotten);
        if (state.RemovedMixes.Count > 0)
        {
            var removed = new JsonObject();
            foreach (var (id, at) in state.RemovedMixes.OrderBy(p => p.Value))
                removed[id.ToString().ToUpperInvariant()] = at.ToUnixTimeMilliseconds() / 1000.0;
            d["mixes.removed"] = removed.ToJsonString(Compact);
        }
        foreach (var key in BackupKeys.All.Where(k => k.Only == BackupPlatform.IPhone))
            if (state.Carried.TryGetValue(key.Name, out var value)) d[key.Name] = value;
        return d;
    }

    /// <summary>Takes a backup's settings into <paramref name="state"/>: keys that aren't in it keep their values;
    /// Flow's transitions (by song and by pair) and playlists, chosen Canvases, Keep Downloaded, removed playlists and
    /// forgotten history join the ones in
    /// <paramref name="state"/> (the backup's wins for the same song or pair). Returns the keys whose values couldn't be
    /// read (left as they were).</summary>
    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, object> settings, BackupState state)
    {
        var skipped = new List<string>();
        state.Flow.Normalize(); // the lists the backup's join
        // A version 1 Windows backup's Flow choices; the keys of the list, if there too, win.
        if (settings.TryGetValue(BackupKeys.LegacyWindowsFlow, out var legacy))
        {
            if (legacy is string json && TryParse(json, FlowJsonContext.Default.FlowSettings) is { } old)
            {
                old.Normalize();
                state.Flow.Flow = old.Flow;
                state.Flow.FlowDefault = old.FlowDefault;
                MergeTransitions(state.Flow.Transitions, old.Transitions);
                MergeTransitions(state.Flow.PairTransitions, old.PairTransitions);
                MergePlaylists(state.Flow.FlowPlaylists, old.FlowPlaylists);
            }
            else skipped.Add(BackupKeys.LegacyWindowsFlow);
        }

        void Taste(Func<FlowTaste, FlowTaste> change) => state.Flow.Taste = change(state.Flow.Taste);
        double[]? gains = null;
        string? preset = null;
        foreach (var key in BackupKeys.All)
        {
            if (!settings.TryGetValue(key.Name, out var value)) continue;
            if (key.Only == BackupPlatform.IPhone)
            {
                if (value is bool or double or string) state.Carried[key.Name] = value;
                continue;
            }
            var ok = true;
            switch (key.Name)
            {
                case "playback.autoplay": ok = Bool(value, v => state.Autoplay = v); break;
                case "playback.normalizeVolume": ok = Bool(value, v => state.NormalizeVolume = v); break;
                case "playback.crossfadeSeconds": ok = Number(value, v => state.CrossfadeSeconds = Math.Clamp(v, 0, PlayerController.MaxCrossfade)); break;
                case "playback.crossfadeCurve": ok = Text(value, v => state.CrossfadeCurve = CrossfadeCurves.Parse(v).RawValue()); break;
                case "playback.gaplessAlbums": ok = Bool(value, v => state.GaplessAlbums = v); break;
                case "playback.fadeOnPause": ok = Bool(value, v => state.FadeOnPause = v); break;
                case "playback.skipSilence": ok = Bool(value, v => state.SkipSilence = v); break;
                case "playback.softNext": ok = Bool(value, v => state.SoftNext = v); break;
                case "playback.sleepTimerMinutes": ok = Number(value, v => state.SleepTimerMinutes = (int)Math.Clamp(v, 1, 600)); break;
                case "playback.volume": ok = Number(value, v => state.Volume = Math.Clamp(v, 0, 1)); break;
                case "playback.outputDeviceUID":
                    // Another device's speakers mean nothing here: only a Windows device id is taken.
                    ok = Text(value, v =>
                    {
                        if (v.StartsWith(@"\\?\", StringComparison.Ordinal) || v.StartsWith("{0.0.", StringComparison.Ordinal)) state.OutputDevice = v;
                    });
                    break;
                case "playback.youtubeStandIn": ok = Bool(value, v => state.YouTubeStandIn = v); break;
                case "playback.soundCloudStandIn": ok = Bool(value, v => state.SoundCloudStandIn = v); break;
                case "playback.soundCloudFallback": ok = Bool(value, v => state.SoundCloudFallback = v); break;
                case "playback.keepScreenOn": ok = Number(value, v => state.KeepScreenOnMinutes = (int)Math.Clamp(v, -1, 600)); break;
                case "playback.canvas": ok = Bool(value, v => state.Canvas = v); break;
                case "canvas.choices.v1":
                    ok = ParseCanvasChoices(value) is { } choices && Apply(() =>
                    {
                        foreach (var (song, canvas) in choices) state.CanvasChoices[song] = canvas;
                    });
                    break;
                case "playback.flow": ok = Bool(value, v => state.Flow.Flow = v); break;
                case "playback.flowMarker": ok = Bool(value, v => state.FlowMarker = v); break;
                case "playback.flowDefault":
                    ok = value is string a && TryParse(a, FlowJsonContext.Default.TransitionChoice) is { } choice
                        && Apply(() => state.Flow.FlowDefault = choice.AsDefault());
                    break;
                case "playback.transitions":
                    ok = value is string t && TryParse(t, FlowJsonContext.Default.DictionaryStringTransitionChoice) is { } transitions
                        && Apply(() => MergeTransitions(state.Flow.Transitions, transitions));
                    break;
                case "playback.pairTransitions":
                    ok = value is string pt && TryParse(pt, FlowJsonContext.Default.DictionaryStringTransitionChoice) is { } pairs
                        && Apply(() => MergeTransitions(state.Flow.PairTransitions, pairs));
                    break;
                case "playback.flowPlaylists": ok = ParseStrings(value) is { } lists && Apply(() => MergePlaylists(state.Flow.FlowPlaylists, lists)); break;
                case "playback.flowVersion": ok = Text(value, v => state.Flow.Version = LenientEnumConverter<FlowVersion>.Parse(v) ?? default); break;
                case "playback.flowCharacter": ok = Text(value, v => Taste(t => t with { Character = LenientEnumConverter<FlowCharacter>.Parse(v) ?? default })); break;
                case "playback.flowLength": ok = Text(value, v => Taste(t => t with { Length = LenientEnumConverter<FlowLength>.Parse(v) ?? default })); break;
                case "playback.flowIntensity": ok = Number(value, v => Taste(t => t with { Intensity = (int)Math.Clamp(v, 0, 100) })); break;
                case "playback.flowBassHandover": ok = Bool(value, v => Taste(t => t with { BassHandover = v })); break;
                case "playback.flowProtectVocals": ok = Bool(value, v => Taste(t => t with { ProtectVocals = v })); break;
                case "playback.flowHarmony": ok = Bool(value, v => Taste(t => t with { Harmony = v })); break;
                case "playback.flowEvenLoudness": ok = Bool(value, v => Taste(t => t with { EvenLoudness = v })); break;
                case "playback.flowNaturalOutros": ok = Bool(value, v => Taste(t => t with { NaturalOutros = v })); break;
                case "nowPlaying.songColoredProgress": ok = Bool(value, v => state.SongColoredProgress = v); break;
                case "nowPlaying.cleanTitles": ok = Bool(value, v => state.CleanTitles = v); break;
                case "nowPlaying.soundPicture": ok = Bool(value, v => state.SoundPicture = v); break;
                case "nowPlaying.lockScreenLyrics": ok = Bool(value, v => state.LockScreenLyrics = v); break;
                case "lyrics.size": ok = Text(value, v => state.LyricsSize = LyricsSizes.Contains(v) ? v : "medium"); break;
                case "lyrics.align": ok = Text(value, v => state.LyricsAlign = v == "center" ? v : "left"); break;
                case "playback.shownOnly":
                    // The backup's list as it is: a service it leaves out plays from its own app again.
                    ok = ParseStrings(value) is { } shown && Apply(() => state.ShownOnly = [.. shown.Where(ShownOnlyServices.Contains).Distinct().Order(StringComparer.Ordinal)]);
                    break;
                case "playback.playedSongsLimit": ok = Number(value, v => state.PlayedSongsLimit = (int)Math.Clamp(v, 0, 100_000)); break;
                case "lyrics.keep": ok = Bool(value, v => state.LyricsKeep = v); break;
                case "lyrics.translate": ok = Bool(value, v => state.LyricsTranslate = v); break;
                case "lyrics.translateTo": ok = Text(value, v => state.LyricsTranslateTo = v); break;
                case "nowPlaying.lyricsStyle": ok = Text(value, v => state.LyricsStyle = v.Length > 0 ? v : "classic"); break;
                case "app.accent": ok = Text(value, v => state.Accent = AccentShades.Valid(v)); break;
                case "eq.on": ok = Bool(value, v => state.Equalizer.IsOn = v); break;
                case "eq.preset": ok = Text(value, v => preset = v); break;
                case "eq.allDevices": ok = Bool(value, v => state.SameEqualizer = v); break;
                case "eq.gains": ok = (gains = ParseNumbers(value)) is not null; break;
                case "suggest.continueListening": ok = Bool(value, v => state.ContinueListening = v); break;
                case "suggest.dailyMix": ok = Bool(value, v => state.DailyMix = v); break;
                case "suggest.finds": ok = Bool(value, v => state.Finds = v); break;
                case "suggest.releaseRadar": ok = Bool(value, v => state.ReleaseRadar = v); break;
                case "suggest.releaseNotices": ok = Bool(value, v => state.ReleaseNotices = v); break;
                case "services.main": ok = Text(value, v => state.MainService = MainService.Valid(v)); break;
                case "services.onlyMain": ok = Bool(value, v => state.OnlyMainService = v); break;
                case "own.lookup": ok = Bool(value, v => state.OwnLookup = v); break;
                case "downloads.liked": ok = Bool(value, v => state.DownloadLiked = v); break;
                case "home.stats": ok = Bool(value, v => state.HomeStats = v); break;
                case "downloads.fromDevices": ok = Bool(value, v => state.SongsFromDevices = v); break;
                case "downloads.kept":
                    ok = ParseKept(value) is { } kept && Apply(() =>
                    {
                        foreach (var k in kept)
                            if (state.Kept.All(here => here.Id != k.Id)) state.Kept.Add(k);
                    });
                    break;
                case "downloads.smart": ok = Bool(value, v => state.SmartDownloads = v); break;
                case "downloads.smartLimit": ok = Number(value, v => state.SmartLimit = SmartDownloads.Limit(v is > 0 and < 1000 ? (int)v : null)); break;
                case "downloads.smartSources":
                    ok = ParseStrings(value) is { } sources && Apply(() => state.SmartSources = [.. SmartDownloads.ReadSources(sources)]);
                    break;
                case "downloads.smartPlaylists":
                    ok = ParseKept(value) is { } chosen && Apply(() => state.SmartPlaylists.AddRange(chosen.Where(k => state.SmartPlaylists.All(here => here.Id != k.Id))));
                    break;
                case "app.language": ok = Text(value, v => state.Language = Languages.Contains(v) ? v : ""); break;
                case "history.clearedAt":
                    ok = Number(value, v => state.HistoryForgetting.ClearedAt = Math.Max(state.HistoryForgetting.ClearedAt, v));
                    break;
                case "history.forgotten":
                    ok = ParseStrings(value) is { } forgotten && Apply(() =>
                    {
                        var all = state.HistoryForgetting.Forgotten.Concat(forgotten).Distinct(StringComparer.Ordinal).ToList();
                        state.HistoryForgetting.Forgotten = [.. all.Skip(Math.Max(0, all.Count - HistoryForgetting.MaxForgotten))];
                    });
                    break;
                case "mixes.removed":
                    ok = ParseSecondsById(value) is { } removed && Apply(() =>
                    {
                        foreach (var (id, at) in removed)
                            if (!state.RemovedMixes.TryGetValue(id, out var known) || known < at) state.RemovedMixes[id] = at;
                    });
                    break;
            }
            if (!ok) skipped.Add(key.Name);
        }

        // The gains and the preset they came from go together: gains without a preset were set by hand.
        if (gains is { Length: Equalizer.BandCount })
        {
            state.Equalizer.Gains = gains;
            state.Equalizer.Preset = preset;
        }
        else if (gains is not null) skipped.Add("eq.gains");
        else if (preset is not null && EqualizerPresets.Parse(preset) is { } named) state.Equalizer.Apply(named);
        state.Equalizer.Normalize();
        state.Flow.Normalize();
        return skipped;
    }

    // MARK: Values

    /// <summary>The backup's transitions join the ones here; its own wins for the same song or pair.</summary>
    private static void MergeTransitions(Dictionary<string, TransitionChoice> here, Dictionary<string, TransitionChoice>? restored)
    {
        if (restored is null) return;
        foreach (var (key, choice) in restored)
            if (choice is not null) here[key] = choice;
    }

    private static void MergePlaylists(List<string> here, List<string>? restored)
    {
        if (restored is null) return;
        foreach (var key in restored)
            if (!here.Contains(key, StringComparer.Ordinal)) here.Add(key);
    }

    private static bool Apply(Action action)
    {
        action();
        return true;
    }

    /// <summary>A bool; a version 1 iPhone backup may have written 0 or 1 as one, or the other way round.</summary>
    private static bool Bool(object value, Action<bool> set)
    {
        switch (value)
        {
            case bool b: set(b); return true;
            case double d when double.IsFinite(d): set(d != 0); return true;
            default: return false;
        }
    }

    private static bool Number(object value, Action<double> set)
    {
        switch (value)
        {
            case double d when double.IsFinite(d): set(d); return true;
            case bool b: set(b ? 1 : 0); return true;
            default: return false;
        }
    }

    private static bool Text(object value, Action<string> set)
    {
        if (value is not string s) return false;
        set(s);
        return true;
    }

    private static T? TryParse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonNode? Node(object value)
    {
        if (value is not string json) return null;
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Strings(IEnumerable<string> list) => new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()).ToJsonString(Compact);

    private static string Numbers(IEnumerable<double> list) => new JsonArray(list.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()).ToJsonString(Compact);

    private static List<string>? ParseStrings(object value)
    {
        if (Node(value) is not JsonArray array) return null;
        var list = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonValue v || !v.TryGetValue<string>(out var s)) return null;
            list.Add(s);
        }
        return list;
    }

    private static double[]? ParseNumbers(object value)
    {
        if (Node(value) is not JsonArray array) return null;
        var list = new List<double>();
        foreach (var item in array)
        {
            if (item is not JsonValue v || !v.TryGetValue<double>(out var n)) return null;
            list.Add(n);
        }
        return [.. list];
    }

    /// <summary>Canvas choices by song; entries of a kind this version doesn't know are left out.</summary>
    private static Dictionary<string, JsonObject>? ParseCanvasChoices(object value)
    {
        if (Node(value) is not JsonObject all) return null;
        var choices = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (song, node) in all)
        {
            if (node is not JsonObject choice) continue;
            var video = choice["video"] as JsonObject;
            if (choice["off"] is JsonObject || video?["id"] is JsonValue id && id.TryGetValue<string>(out var name) && name.Length > 0
                && Seconds(video["start"]) && Seconds(video["length"])) choices[song] = (JsonObject)choice.DeepClone();
        }
        return choices;
        static bool Seconds(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var s) && double.IsFinite(s);
    }

    /// <summary>The Keep Downloaded list; entries that name nothing this version knows are left out.</summary>
    private static string KeptText(IEnumerable<KeptCollection> kept)
    {
        var list = new JsonArray();
        foreach (var k in kept)
        {
            var entry = new JsonObject { ["kind"] = k.Kind };
            if (k.Kind != "mix") entry["provider"] = k.Provider;
            entry["providerID"] = k.Kind == "mix" ? k.ProviderID.ToUpperInvariant() : k.ProviderID;
            entry["title"] = k.Title;
            list.Add((JsonNode)entry);
        }
        return list.ToJsonString(Compact);
    }

    private static List<KeptCollection>? ParseKept(object value)
    {
        if (Node(value) is not JsonArray array) return null;
        var list = new List<KeptCollection>();
        foreach (var node in array)
        {
            if (node is not JsonObject entry) continue;
            string Text(string name) => entry[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            var kept = new KeptCollection { Kind = Text("kind"), Provider = Text("provider") is { Length: > 0 } p ? p : null, ProviderID = Text("providerID"), Title = Text("title") };
            if (kept.Kind == "mix" ? Guid.TryParse(kept.ProviderID, out _) : kept.Kind is "album" or "playlist" && kept.Service is not null && kept.ProviderID.Length > 0) list.Add(kept);
        }
        return list;
    }

    private static Dictionary<Guid, DateTimeOffset>? ParseSecondsById(object value)
    {
        if (Node(value) is not JsonObject node) return null;
        var removed = new Dictionary<Guid, DateTimeOffset>();
        foreach (var (key, item) in node)
        {
            if (!Guid.TryParse(key, out var id) || item is not JsonValue v || !v.TryGetValue<double>(out var seconds) || !double.IsFinite(seconds)) continue;
            removed[id] = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
        }
        return removed;
    }
}
