using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// This PC's preferences, in %LOCALAPPDATA%\OpenMusic\settings.json: theme, whether the first-run setup was finished, the
/// stream preference, the name this PC shows on the Songless Hub, recent searches and recent radio stations. Nothing secret
/// lives here. UI thread only; saves are debounced.
/// </summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        [JsonPropertyName("theme")] public string Theme { get; set; } = "system";
        /// <summary>The dark theme's base: songless (deep blue-black), graphite or black.</summary>
        [JsonPropertyName("darkBase")] public string DarkBase { get; set; } = "songless";
        /// <summary>The color scheme over the window: "" none, "custom", or a preset's id (Services/Appearance).</summary>
        [JsonPropertyName("scheme")] public string Scheme { get; set; } = "";
        [JsonPropertyName("schemeColors")] public List<string> SchemeColors { get; set; } = ["#FF52127A", "#FFC2185B"];
        /// <summary>The gradient's direction in degrees (0 = upwards, 90 = to the right).</summary>
        [JsonPropertyName("schemeAngle")] public int SchemeAngle { get; set; } = 135;
        /// <summary>How strongly the scheme colors the window, 10...100.</summary>
        [JsonPropertyName("schemeIntensity")] public int SchemeIntensity { get; set; } = 60;
        /// <summary>The accent color: "auto" (from the scheme or the song), "songless" or "#RRGGBB" (iOS "app.accent").</summary>
        [JsonPropertyName("accent")] public string Accent { get; set; } = "auto";
        /// <summary>Lyrics type: small, medium, large or huge.</summary>
        [JsonPropertyName("lyricsSize")] public string LyricsSize { get; set; } = "medium";
        /// <summary>Lyrics lines: left or center.</summary>
        [JsonPropertyName("lyricsAlign")] public string LyricsAlign { get; set; } = "left";
        /// <summary>How the lyrics move from line to line: classic, glow, focus, bounce or wave (iOS "nowPlaying.lyricsStyle").</summary>
        [JsonPropertyName("lyricsStyle")] public string LyricsStyle { get; set; } = "classic";
        /// <summary>The lyrics of songs heard here stay on this PC (iOS "lyrics.keep").</summary>
        [JsonPropertyName("lyricsKeep")] public bool LyricsKeep { get; set; } = true;
        /// <summary>A translation shows below each line, when there is one (iOS "lyrics.translate").</summary>
        [JsonPropertyName("lyricsTranslate")] public bool LyricsTranslate { get; set; }
        /// <summary>Into this language; "" is the app's own (iOS "lyrics.translateTo").</summary>
        [JsonPropertyName("lyricsTranslateTo")] public string LyricsTranslateTo { get; set; } = "";
        /// <summary>Songs without a Canvas get a picture that moves with the beat (iOS "nowPlaying.soundPicture").</summary>
        [JsonPropertyName("soundPicture")] public bool SoundPicture { get; set; }
        /// <summary>Full-screen lyrics show the cover, the song and its controls on the left.</summary>
        [JsonPropertyName("fullscreenCover")] public bool FullscreenCover { get; set; } = true;
        /// <summary>What plays next at the right edge of full screen.</summary>
        [JsonPropertyName("fullscreenQueue")] public bool FullscreenQueue { get; set; } = true;
        /// <summary>The first-run setup was finished or skipped, or this install was in use before it existed; it never
        /// shows again by itself (an update doesn't reset it).</summary>
        [JsonPropertyName("welcomeDone")] public bool WelcomeDone { get; set; }
        /// <summary>The first-run setup was shown on a new install and isn't finished yet (the app was closed during
        /// it): it shows again at the next launch, as on the iPhone, instead of that launch taking the install for an
        /// existing one.</summary>
        [JsonPropertyName("firstRunPending")] public bool FirstRunPending { get; set; }
        /// <summary>The setup was left for Spotify's steps in Settings and isn't finished: the next launch offers to go on.</summary>
        [JsonPropertyName("setupPaused")] public bool SetupPaused { get; set; }
        [JsonPropertyName("streamPreference")] public string StreamPreference { get; set; } = "direct";
        [JsonPropertyName("autoplay")] public bool Autoplay { get; set; } = true;
        [JsonPropertyName("normalize")] public bool Normalize { get; set; } = true;
        [JsonPropertyName("volume")] public double Volume { get; set; } = 1;
        [JsonPropertyName("deviceName")] public string? DeviceName { get; set; }
        [JsonPropertyName("recentSearches")] public List<string> RecentSearches { get; set; } = [];
        [JsonPropertyName("stations")] public List<RecentStation> Stations { get; set; } = [];

        // Songless (the iPhone app's settings, same meaning; Backup maps them to its keys).
        /// <summary>Seconds of overlap between songs, 0 (off) to 12.</summary>
        [JsonPropertyName("crossfadeSeconds")] public double CrossfadeSeconds { get; set; }
        /// <summary>The crossfade's length before it was turned off, for when it is chosen again (iOS "playback.crossfadeLast").</summary>
        [JsonPropertyName("crossfadeLast")] public double CrossfadeLast { get; set; }
        /// <summary>smooth, linear, gentle or dip (CrossfadeCurve's raw values).</summary>
        [JsonPropertyName("crossfadeCurve")] public string CrossfadeCurve { get; set; } = "smooth";
        [JsonPropertyName("gaplessAlbums")] public bool GaplessAlbums { get; set; } = true;
        [JsonPropertyName("fadeOnPause")] public bool FadeOnPause { get; set; }
        /// <summary>Songs start where their sound starts and end where a long quiet ending starts. Off at first, as on the
        /// iPhone and Android (audit 2026-12-20, FRAGE-04): the listener turns it on. Installs from before keep what their
        /// settings file says (it holds every value, so an untouched "on" stays on).</summary>
        [JsonPropertyName("skipSilence")] public bool SkipSilence { get; set; }
        /// <summary>The progress bar marks where Flow's transition into the next song starts and how long it lasts.</summary>
        [JsonPropertyName("flowMarker")] public bool FlowMarker { get; set; } = true;
        [JsonPropertyName("sleepTimerMinutes")] public int SleepTimerMinutes { get; set; } = 30;
        /// <summary>A song a service can't play (Spotify without a device, a SoundCloud Go+ preview) plays its YouTube
        /// Music match instead (iOS "playback.youtubeStandIn").</summary>
        [JsonPropertyName("spotifyFallback")] public bool SpotifyFallback { get; set; } = true;
        /// <summary>The looping music-video clip behind Now Playing.</summary>
        [JsonPropertyName("canvas")] public bool Canvas { get; set; } = true;
        /// <summary>The Canvas plays the whole music video in time with the song instead of the loop (the Canvas menu's
        /// Loop / Whole Music Video), where the sound isn't Spotify's (<see cref="OpenMusic.Core.Support.CanvasVideo"/>).</summary>
        [JsonPropertyName("canvasVideo")] public bool CanvasVideo { get; set; }
        /// <summary>The listener's fine-tuning of a song's whole video (seconds; plus: the picture earlier), by song and
        /// video (<c>song|videoId</c>), the newest 200.</summary>
        [JsonPropertyName("canvasVideoNudges")] public Dictionary<string, double> CanvasVideoNudges { get; set; } = [];
        [JsonPropertyName("songColoredProgress")] public bool SongColoredProgress { get; set; } = true;
        /// <summary>Shown song titles drop upload noise such as "(Official Video)" (<c>TitleNoise</c>, iOS
        /// "nowPlaying.cleanTitles"). Display only; AppServices keeps <c>TitleNoise.Enabled</c> in step.</summary>
        [JsonPropertyName("cleanTitles")] public bool CleanTitles { get; set; } = true;
        /// <summary>"" follows Windows; else en, de or pl.</summary>
        [JsonPropertyName("language")] public string Language { get; set; } = "";
        /// <summary>Discord status straight through the Discord app on this PC. While it's on, Overtone gets nothing.</summary>
        [JsonPropertyName("discord")] public bool Discord { get; set; }
        /// <summary>The line being sung shows under the title of the Discord status (<see cref="OpenMusic.Core.Discord.DiscordLyrics"/>);
        /// null: on.</summary>
        [JsonPropertyName("discordLyrics")] public bool? DiscordLyrics { get; set; }
        /// <summary>Discord status through Overtone: null until the user chooses (on whenever the agent answers).</summary>
        [JsonPropertyName("overtone")] public bool? Overtone { get; set; }
        [JsonPropertyName("overtonePort")] public int OvertonePort { get; set; } = 8787;
        /// <summary>Run the Songless Hub inside this app (Settings › Devices).</summary>
        [JsonPropertyName("hubHost")] public bool HubHost { get; set; }
        [JsonPropertyName("hubPort")] public int HubPort { get; set; } = 7843;
        /// <summary>Per paired hub (its id): whether this PC shares its Songless playlists and plays with it. Missing:
        /// a pairing from before the question, which shares (HubService.SharesLibrary).</summary>
        [JsonPropertyName("hubShareLibrary")] public Dictionary<string, bool> HubShareLibrary { get; set; } = [];
        /// <summary>Per hub (its id): when it and this PC last had the same library, Unix ms (HubService.LastSynced).</summary>
        [JsonPropertyName("hubSyncedAt")] public Dictionary<string, long> HubSyncedAt { get; set; } = [];
        /// <summary>This installation, for a server it signs in to again: it stays one device there. Never in a backup.</summary>
        [JsonPropertyName("hubInstallId")] public string? HubInstallId { get; set; }
        /// <summary>The user's own Spotify app (developer dashboard), for PKCE sign-in.</summary>
        [JsonPropertyName("spotifyClientId")] public string? SpotifyClientId { get; set; }
        /// <summary>How Spotify songs play: "connect" (Spotify Connect, Premium) or "youtube" (always their YouTube Music
        /// match).</summary>
        [JsonPropertyName("spotifyPlayback")] public string SpotifyPlayback { get; set; } = "connect";
        [JsonPropertyName("outputDevice")] public string? OutputDevice { get; set; }
        /// <summary>A SoundCloud song that can't play there (a preview, protected, blocked) plays its YouTube Music match. Null
        /// follows <see cref="SpotifyFallback"/> (one switch for both before Settings › Playback › When a Song Can't Play
        /// split them).</summary>
        [JsonPropertyName("soundCloudPreviewFallback")] public bool? SoundCloudPreviewFallback { get; set; }
        /// <summary>SoundCloud only shows songs here: each plays its YouTube Music match at once, without asking SoundCloud
        /// (as "youtube" in <see cref="SpotifyPlayback"/> for Spotify; iOS shownOnly).</summary>
        [JsonPropertyName("soundCloudAlwaysYouTube")] public bool SoundCloudAlwaysYouTube { get; set; }
        /// <summary>Where the main window was (physical pixels, its restored size) and whether it was maximized.</summary>
        [JsonPropertyName("window")] public WindowPlacement? Window { get; set; }
    }

    public sealed class WindowPlacement
    {
        [JsonPropertyName("x")] public int X { get; set; }
        [JsonPropertyName("y")] public int Y { get; set; }
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("maximized")] public bool Maximized { get; set; }
    }

    public sealed class RecentStation
    {
        [JsonPropertyName("seed")] public string Seed { get; set; } = "";
        [JsonPropertyName("kind")] public string Kind { get; set; } = "track";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("detail")] public string? Detail { get; set; }
        [JsonPropertyName("artwork")] public string? Artwork { get; set; }
        /// <summary>Its service (raw id); null in what older versions saved: the first one.</summary>
        [JsonPropertyName("provider")] public string? Provider { get; set; }
    }

    public const int MaxRecentSearches = 20;
    private bool _savePending;

    public Data Values { get; }

    /// <summary>A new install: when this run started there was no settings file and nothing else of the app's in its
    /// folder but logs (a listener who used the app before has at least a window position or a queue saved).</summary>
    public bool IsNew { get; }

    public event Action? RecentSearchesChanged;

    /// <summary>Any value changed (raised by <see cref="Save"/>, on the UI thread).</summary>
    public event Action? Changed;

    public AppSettings(string path)
    {

        IsNew = !File.Exists(path) && !HasOtherData(Path.GetDirectoryName(path));
        // A damaged settings.json is set aside (settings.broken-<time>.json) and the last good version
        // (settings.json.bak) read instead, else the defaults; it is never written over unseen (JsonFileStore).
        _file = new JsonFileStore<Data>(path, bytes => JsonSerializer.Deserialize(bytes, AppSettingsJson.Default.Data) ?? new Data());
        Values = _file.Load() ?? new Data();
    }

    private readonly JsonFileStore<Data> _file;

    /// <summary>What went wrong reading settings.json at launch, for a notice. Null when it read fine or there was none.</summary>
    public JsonFileProblem? Problem => _file.Problem;

    private static bool HasOtherData(string? directory)
    {
        try
        {
            return directory is not null && Directory.Exists(directory)
                && Directory.EnumerateFileSystemEntries(directory).Any(e => !string.Equals(Path.GetFileName(e), "logs", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Saves on the next idle turn, once per burst of changes.</summary>
    public void Save()
    {
        Changed?.Invoke();
        if (_savePending) return;
        _savePending = true;
        App.Services.Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SaveNow);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _quietSave;

    /// <summary>A value nothing else follows (the volume, step by step): saved a second after the last change, without
    /// telling the app the settings changed (that sets up the sound and Flow's plans again each time).</summary>
    public void SaveQuietly()
    {
        if (_quietSave is null)
        {
            _quietSave = App.Services.Dispatcher.CreateTimer();
            _quietSave.Interval = TimeSpan.FromSeconds(1);
            _quietSave.IsRepeating = false;
            _quietSave.Tick += (_, _) => SaveNow();
        }
        _quietSave.Stop();
        _quietSave.Start();
    }

    /// <summary>The app ends: a quiet save still waiting is made now.</summary>
    public void FlushQuiet()
    {
        if (_quietSave is { IsRunning: true }) SaveNow();
    }

    public void SaveNow()
    {
        _savePending = false;
        _quietSave?.Stop();
        try
        {
            _file.Save(JsonSerializer.SerializeToUtf8Bytes(Values, AppSettingsJson.Default.Data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"settings: couldn't save ({e.GetType().Name})");
        }
    }

    public void AddRecentSearch(string query)
    {
        var q = query.Trim();
        if (q.Length == 0 || q.StartsWith("shelf:", StringComparison.Ordinal)) return;
        var list = Values.RecentSearches;
        list.RemoveAll(s => string.Equals(s, q, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, q);
        if (list.Count > MaxRecentSearches) list.RemoveRange(MaxRecentSearches, list.Count - MaxRecentSearches);
        Save();
        RecentSearchesChanged?.Invoke();
    }

    public void RemoveRecentSearch(string query)
    {
        if (Values.RecentSearches.RemoveAll(s => string.Equals(s, query, StringComparison.OrdinalIgnoreCase)) == 0) return;
        Save();
        RecentSearchesChanged?.Invoke();
    }

    public void ClearRecentSearches()
    {
        Values.RecentSearches.Clear();
        Save();
        RecentSearchesChanged?.Invoke();
    }

    public void AddStation(RecentStation station)
    {
        Values.Stations.RemoveAll(s => s.Seed == station.Seed);
        Values.Stations.Insert(0, station);
        if (Values.Stations.Count > 24) Values.Stations.RemoveRange(24, Values.Stations.Count - 24);
        Save();
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings.Data))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
