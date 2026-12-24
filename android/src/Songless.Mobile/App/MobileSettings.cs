using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;

namespace Songless.Mobile.App;

/// <summary>What the listener set, in settings.json. Changes are written a moment later, together.</summary>
public sealed partial class MobileSettings
{
    public string Language { get; set; } = "system";
    /// <summary>"system", "light" or "dark".</summary>
    public string Theme { get; set; } = "system";
    /// <summary>The iPhone's accent names: "songless", "song", a color name.</summary>
    public string Accent { get; set; } = "songless";
    /// <summary>Plain bars instead of glass.</summary>
    public bool ReduceTransparency { get; set; }
    public bool Autoplay { get; set; } = true;
    public bool Normalize { get; set; } = true;
    public double Crossfade { get; set; }
    public bool CleanTitles { get; set; } = true;
    public bool SongColoredProgress { get; set; } = true;
    public string LyricsStyle { get; set; } = "classic";
    /// <summary>"small", "medium", "large" or "huge", and "left" or "center": the full lyrics as on Windows and the iPhone.</summary>
    public string LyricsSize { get; set; } = "medium";
    public string LyricsAlign { get; set; } = "left";
    public bool KeepLyrics { get; set; } = true;
    public bool KeepScreenOnWithLyrics { get; set; } = true;
    /// <summary>Spotify songs the Spotify app can't play come from YouTube Music (<see cref="SoundCloudFallback"/>).</summary>
    public bool YouTubeStandIn { get; set; } = true;
    /// <summary>SoundCloud only shows songs here: each plays its YouTube Music match at once (as SpotifyPlayback "youtube").</summary>
    public bool SoundCloudAlwaysYouTube { get; set; }
    /// <summary>The Main Service (<see cref="OpenMusic.Core.Library.MainService"/>): a service's raw value, or "" for All
    /// Services; and Only This Service.</summary>
    public string MainService { get; set; } = OpenMusic.Core.Library.MainService.AllServices;
    public bool OnlyMainService { get; set; }
    /// <summary>"youtube" plays Spotify songs from YouTube Music; "connect" asks the Spotify app.</summary>
    public string SpotifyPlayback { get; set; } = "youtube";
    /// <summary>The Connect device Spotify songs play on, and its name; null: whichever is active, else this phone.</summary>
    public string? SpotifyDevice { get; set; }
    public string? SpotifyDeviceName { get; set; }
    public string? SpotifyClientId { get; set; }
    public bool HighQuality { get; set; } = true;
    public string SearchService { get; set; } = "youtubeMusic";
    public List<string> RecentSearches { get; set; } = [];
    public Dictionary<string, int> LyricsOffsets { get; set; } = [];
    public bool WelcomeDone { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Test versions published before a release are offered too (Windows: Include Prereleases).</summary>
    public bool UpdatePrereleases { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>The version put off with Later, and until when it isn't offered by itself.</summary>
    public string? UpdateLater { get; set; }
    public DateTimeOffset UpdateLaterUntil { get; set; }

    private string? _path;
    private DispatcherTimer? _save;

    [JsonIgnore] public Action? Changed { get; set; }

    public static MobileSettings Load(string? path)
    {
        MobileSettings? found = null;
        try
        {
            if (path is not null && File.Exists(path)) found = JsonSerializer.Deserialize(File.ReadAllText(path), MobileJson.Default.MobileSettings);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("settings", e);
            // The next change would write the defaults over it.
            if (e is JsonException) OpenMusic.Core.Support.JsonFileStore<MobileSettings>.SetAside(path!, keepOriginal: false, DateTimeOffset.Now);
        }
        found ??= new MobileSettings();
        found._path = path;
        return found;
    }

    public void Save()
    {
        Changed?.Invoke();
        if (_path is null) return;
        _save ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => Flush());
        _save.Stop();
        _save.Start();
    }

    public void Flush()
    {
        _save?.Stop();
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(this, MobileJson.Default.MobileSettings));
            File.Move(_path + ".tmp", _path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("settings", e);
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MobileSettings))]
internal sealed partial class MobileJson : JsonSerializerContext;

/// <summary>Notes for finding faults, never with anything from an account.</summary>
public static class Log
{
    public static Action<string> Sink { get; set; } = _ => { };
    public static void Info(string text) => Sink(Diagnostics.Note(text));
    public static void Error(string where, Exception e) => Info($"{where}: {e.GetType().Name}: {e.Message}");
}
