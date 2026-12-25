using System.Text.Json.Serialization;

namespace OpenMusic.Core;

/// <summary>
/// Flow's settings, the iPhone's (Sources/OpenMusicCore/System/PlaybackSettings.swift: playback.flow,
/// playback.flowDefault, playback.transitions, playback.pairTransitions, playback.flowPlaylists), each value in the
/// iPhone's JSON shape so they can be synced: Flow on or off, the transition it uses unless a song has its own,
/// transitions picked for single songs (by song id), transitions made in the editor for one pair of songs (by "a&gt;b"),
/// and the playlists played in Flow (by "&lt;service&gt;|&lt;id&gt;"). The app keeps them in settings.json and calls
/// <see cref="Changed"/>'s save.
/// </summary>
public sealed class FlowSettings
{
    /// <summary>Flow: songs blend into each other like a mix (beats matched, filters, echo) instead of a plain crossfade.</summary>
    [JsonPropertyName("flow")] public bool Flow { get; set; }

    /// <summary>The transition Flow uses unless a song has its own.</summary>
    [JsonPropertyName("flowDefault")] public TransitionChoice FlowDefault { get; set; } = new();

    /// <summary>Flow Classic or Flow Experimental. Each keeps its own settings: <see cref="FlowDefault"/> is Classic's.</summary>
    [JsonPropertyName("flowVersion")] public FlowVersion Version { get; set; }

    /// <summary>What Flow Experimental is to do.</summary>
    [JsonPropertyName("flowTaste")] public FlowTaste Taste { get; set; } = new();

    /// <summary>What the planner is given for a transition (<see cref="FlowPlanner.Plan"/>): null for Flow Classic. One
    /// moved or given a length without a word on which Flow is from before there were two: it was tuned by hand on Flow
    /// Classic's plan, and the other one's begins elsewhere.</summary>
    public FlowTaste? TasteFor(TransitionChoice choice)
    {
        var before = choice is { Blend: null } and not { OutShift: 0, InShift: 0, IsAutomaticLength: true, HasPlace: false, HasTempo: false };
        return (choice.Version ?? (before ? FlowVersion.Classic : Version)) == FlowVersion.Experimental ? Taste : null;
    }

    [JsonPropertyName("transitions")] public Dictionary<string, TransitionChoice> Transitions { get; set; } = [];

    [JsonPropertyName("pairTransitions")] public Dictionary<string, TransitionChoice> PairTransitions { get; set; } = [];

    [JsonPropertyName("flowPlaylists")] public List<string> FlowPlaylists { get; set; } = [];

    /// <summary>Called after every change (the app saves).</summary>
    [JsonIgnore] public Action? Changed { get; set; }

    /// <summary>The transition picked for one song (how it goes into whatever comes next).</summary>
    public TransitionChoice? TransitionAfter(string trackId) => Transitions.GetValueOrDefault(trackId);

    public void SetTransition(TransitionChoice? choice, string after)
    {
        if (choice is null) Transitions.Remove(after);
        else Transitions[after] = choice;
        // Past the cap one set pushes out the oldest other one; a reset pushes out nothing (the hub's TransitionLedger
        // tells the two apart that way, also over the cap, where a restored backup can leave the list).
        if (choice is not null && Transitions.Count > 2000) Transitions.Remove(Transitions.Keys.First(k => k != after));
        Changed?.Invoke();
    }

    public static string PairKey(string a, string b) => a + ">" + b;

    /// <summary>The transition made in the editor from <paramref name="a"/> into <paramref name="b"/>.</summary>
    public TransitionChoice? TransitionBetween(string a, string b) => PairTransitions.GetValueOrDefault(PairKey(a, b));

    /// <summary>Whether what plays from <paramref name="a"/> into <paramref name="b"/> was made for exactly these two: it is
    /// shown as the listener's own (<see cref="FlowMark.IsOwn"/>).</summary>
    public bool IsPairTransition(string a, string? b) => b is not null && TransitionBetween(a, b) is not null;

    public void SetTransition(TransitionChoice? choice, string from, string to)
    {
        var key = PairKey(from, to);
        if (choice is null) PairTransitions.Remove(key);
        else PairTransitions[key] = choice;
        if (choice is not null && PairTransitions.Count > 5000) PairTransitions.Remove(PairTransitions.Keys.First(k => k != key));
        Changed?.Invoke();
    }

    /// <summary>Whether a song has an edited transition into any other.</summary>
    public bool HasPairTransition(string from)
    {
        var prefix = from + ">";
        return PairTransitions.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>The key a playlist is kept under: its service and id ("youtubeMusic|PL…", "|mix:UUID").</summary>
    public static string? PlaylistKey(PlaybackContext? context) =>
        context?.Id is { } id ? (context.Provider?.RawValue() ?? "") + "|" + id : null;

    public bool IsFlowOn(PlaybackContext? context) => PlaylistKey(context) is { } key && FlowPlaylists.Contains(key);

    public void SetFlow(bool on, PlaybackContext context)
    {
        if (PlaylistKey(context) is not { } key) return;
        FlowPlaylists.Remove(key);
        if (on) FlowPlaylists.Add(key);
        Changed?.Invoke();
    }

    /// <summary>The transition from <paramref name="a"/> into <paramref name="b"/>: the one edited for the pair, the one
    /// picked for <paramref name="a"/>, else the default when Flow is on (everywhere, or for the playlist that plays).
    /// Flow Experimental has no default of its own to pick: what isn't kept for a song or a pair is left to it. Only a pair
    /// has places, and a tempo for the next song.</summary>
    public TransitionChoice? ResolvedTransition(string a, string? b, PlaybackContext? context)
    {
        if (b is not null && TransitionBetween(a, b) is { } pair) return pair;
        if (TransitionAfter(a) is { } own) return own.WithoutPlaces();
        return !Flow && !IsFlowOn(context) ? null : Version == FlowVersion.Experimental ? new TransitionChoice() : FlowDefault.WithoutPlaces();
    }

    /// <summary>Whether any song may get a Flow transition now (songs are then measured): Flow on, a song with its own
    /// transition, the playlist that plays in Flow, or an edited pair from the song that plays (PlaybackSystem's
    /// flowWantedCheck).</summary>
    public bool FlowWanted(string? currentTrackId, PlaybackContext? context)
    {
        if (Flow || Transitions.Count > 0 || IsFlowOn(context)) return true;
        return PairTransitions.Count > 0 && currentTrackId is not null && HasPairTransition(currentTrackId);
    }

    /// <summary>Whether the song has a transition of its own (one picked for it plays even within an album).</summary>
    public bool HasOwnTransition(string a, string? b) => TransitionAfter(a) is not null || (b is not null && TransitionBetween(a, b) is not null);

    /// <summary>Makes what was read from disk usable: a default with a length Settings offers and no places
    /// (<see cref="TransitionChoice.AsDefault()"/>), no nulls.</summary>
    public FlowSettings Normalize()
    {
        FlowDefault ??= new TransitionChoice();
        Taste = (Taste ?? new FlowTaste()).Normalized;
        Transitions ??= [];
        PairTransitions ??= [];
        FlowPlaylists ??= [];
        FlowDefault = FlowDefault.AsDefault();
        return this;
    }
}
