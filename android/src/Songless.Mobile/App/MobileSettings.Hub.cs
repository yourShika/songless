using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>By the hub's id: whether the library is shared with it. A new pairing asks; without an answer it isn't.</summary>
    public Dictionary<string, bool> HubShareLibrary { get; set; } = [];

    /// <summary>Downloaded songs come from, and go to, the listener's other devices at home.</summary>
    public bool SongsFromDevices { get; set; } = true;

    /// <summary>What a party's guests may.</summary>
    public bool PartyApprove { get; set; }
    public int PartyLimit { get; set; } = 3;
    public bool PartyVotes { get; set; } = true;
    public int PartyHours { get; set; } = 6;

    /// <summary>What this phone's speaker is late by when several devices play in sync.</summary>
    public int SyncDelayMs { get; set; }

    /// <summary>Flow, its transitions and what the hub knows of them. They come from the other devices too, so they are kept
    /// here whether or not this phone plays them.</summary>
    public FlowSettings Flow { get; set; } = new();
    public TransitionSyncState? TransitionSync { get; set; } = new();
}
