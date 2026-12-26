using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>By the hub's id: whether the library is shared with it. A new pairing asks; without an answer it isn't.</summary>
    public Dictionary<string, bool> HubShareLibrary { get; set; } = [];

    /// <summary>This installation, for a hub it signs in to (<see cref="Songless.Hub.Protocol.DeviceInfo.InstallId"/>). Never in a
    /// backup: a second phone with the same one would throw the first out.</summary>
    public string? HubInstallId { get; set; }

    /// <summary>By the hub's id: when everything was the same here and there last (Unix ms).</summary>
    public Dictionary<string, long> HubSyncedAt { get; set; } = [];

    /// <summary>Downloaded songs come from, and go to, the listener's other devices at home.</summary>
    public bool SongsFromDevices { get; set; } = true;

    /// <summary>What was heard last on another device is ready here, paused, when nothing plays.</summary>
    public bool SessionFollows { get; set; } = true;

    /// <summary>What a party's guests may.</summary>
    public bool PartyApprove { get; set; }
    public int PartyLimit { get; set; } = 3;
    public bool PartyVotes { get; set; } = true;
    public int PartyHours { get; set; } = 6;

    /// <summary>What this phone's speaker is late by when several devices play in sync.</summary>
    public int SyncDelayMs { get; set; }

    /// <summary>What the hub knows of the transitions.</summary>
    public TransitionSyncState? TransitionSync { get; set; } = new();
}
