namespace OpenMusic.Core.Library;

/// <summary>The listener's Main Service (Settings › Playback; Swift: <c>MainService</c>, both run Fixtures/main-service.json):
/// of a song several services have, its copy is the one shown. With <paramref name="Only"/> the pages that suggest music
/// (Home, New, search, Your Mix, Release Radar) show nothing else, and other services' songs play its copy when it has one.
/// Nothing of the listener's own (playlists, library, downloads, queue, history) is ever hidden by it.</summary>
/// <param name="Main">Null: All Services, everything as each service has it.</param>
/// <param name="Only">Only This Service. Means nothing without a main one.</param>
public readonly record struct MainService(ProviderId? Main, bool Only)
{
    /// <summary>What is saved for All Services; a service is saved as its raw value.</summary>
    public const string AllServices = "";

    /// <summary>What is saved, as something this version knows.</summary>
    public static string Valid(string? saved) => ProviderIdExtensions.ParseService(saved)?.RawValue() ?? AllServices;

    /// <summary>The choice in effect: a service that can't be used now (signed out) leaves all of them, without forgetting
    /// the choice.</summary>
    public static MainService Of(string? saved, bool only, Func<ProviderId, bool> usable) =>
        ProviderIdExtensions.ParseService(saved) is { } main && usable(main) ? new(main, only) : default;

    /// <summary>Whether suggestions from <paramref name="service"/> are shown.</summary>
    public bool Shows(ProviderId service) => !Only || Main is null || Main == service;

    /// <summary>The services to ask for a page that suggests music, the main one first; with Only it alone. All of them when
    /// the main one isn't among them (it can't do what the page is for).</summary>
    public List<T> Shown<T>(IEnumerable<T> services, Func<T, ProviderId> id)
    {
        var (main, only) = (Main, Only);
        var all = services.ToList();
        if (main is null || !all.Any(s => id(s) == main)) return all;
        return [.. all.Where(s => id(s) == main), .. only ? [] : all.Where(s => id(s) != main)];
    }

    /// <summary>Which copy of a song is the row for all of them (<see cref="SameSongs.OneRow"/>): one that plays, then the
    /// main service's, then one its own service plays.</summary>
    public int Worth(Track track, bool playsElsewhere) =>
        (track.IsPlayable ? 4 : 0) + (track.Provider == Main ? 2 : 0) + (playsElsewhere ? 0 : 1);

    /// <summary>The same for the rows as shown and played: without a connection a copy that is on this device goes before all,
    /// since no other one plays. Online the main service's stays, as the listener asked for. The listener's own file goes before
    /// all of them, always.</summary>
    /// <param name="isDownloaded">For one of the listener's files: it is here.</param>
    public int RowWorth(Track track, bool playsElsewhere, bool isDownloaded, bool isOffline) =>
        track.IsOwn && isDownloaded ? 24 + Worth(track, playsElsewhere) : Worth(track, playsElsewhere, isDownloaded && isOffline);

    /// <summary>The same for what is saved by itself (<see cref="SameSongs.LeftOut"/>): before all a copy that is on this
    /// device, then one the listener took off it, so that no other one is saved for it.</summary>
    public int Worth(Track track, bool playsElsewhere, bool isDownloaded, bool isDeclined = false) =>
        (isDownloaded ? 16 : isDeclined ? 8 : 0) + Worth(track, playsElsewhere);

    /// <summary>The service a song's copy is looked for on at once, without asking its own: null, it plays from its own.
    /// Songs are matched into YouTube Music and SoundCloud only, so Spotify as the main service changes nothing here.
    /// The listener's own files never play from a service because of it.</summary>
    /// <param name="listed">Its service only shows songs here (Always YouTube Music), whatever the main one is.</param>
    public ProviderId? PlaysFrom(ProviderId song, bool listed)
    {
        if (song == ProviderId.Local) return null;
        if (Only && Main is ProviderId.YouTubeMusic or ProviderId.SoundCloud) return song == Main ? null : Main;
        return listed && song != ProviderId.YouTubeMusic ? ProviderId.YouTubeMusic : null;
    }

    /// <summary>Whether a song without such a copy plays from its own service after all: always, unless that one only shows
    /// songs here.</summary>
    public bool PlaysItself(ProviderId song, bool listed) => !listed || PlaysFrom(song, listed) is null;
}
