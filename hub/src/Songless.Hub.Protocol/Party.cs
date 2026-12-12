namespace Songless.Hub.Protocol;

// A party: guests in the same network wish for songs on a small web page (PROTOCOL.md section 11). These shapes go
// between the hub and the device that plays (the host). Guests never see them: the page has its own, smaller ones.

/// <summary>What the host decided about the party.</summary>
public sealed record PartyOptions
{
    /// <summary>Every wish waits for the host's OK. False: it goes straight into the queue.</summary>
    public bool Approve { get; init; }
    /// <summary>How many wishes of one guest may wait or be queued at once; 0 for no limit of the host's.</summary>
    public int Limit { get; init; } = 3;
    /// <summary>Guests vote on the wishes in the queue; the ones with more votes come first.</summary>
    public bool Votes { get; init; } = true;
    /// <summary>After so many hours the party ends by itself.</summary>
    public int Hours { get; init; } = 6;
}

/// <summary>Values of <see cref="PartyWish.Status"/>.</summary>
public static class PartyWishStatus
{
    /// <summary>The host has to say yes first.</summary>
    public const string Waiting = "waiting";
    /// <summary>In the host's queue, or on its way there.</summary>
    public const string Queued = "queued";
    public const string Playing = "playing";
    public const string Played = "played";
    /// <summary>The host said no.</summary>
    public const string Declined = "declined";
    /// <summary>The host took it out again, or the guest was blocked.</summary>
    public const string Removed = "removed";
    /// <summary>The guest took it back.</summary>
    public const string Withdrawn = "withdrawn";

    /// <summary>It still waits for its turn.</summary>
    public static bool IsOpen(string status) => status is Waiting or Queued;
}

/// <summary>Values of <see cref="PartyActData.Action"/>.</summary>
public static class PartyActions
{
    // These name a wish
    public const string Accept = "accept";
    public const string Decline = "decline";
    public const string Remove = "remove";
    // These name a guest
    public const string Block = "block";
    public const string Unblock = "unblock";
}

/// <summary>Why a party ended (<see cref="PartyEndedData.Reason"/>).</summary>
public static class PartyEndReasons
{
    public const string Host = "host";
    /// <summary>The time the host gave it is over.</summary>
    public const string Time = "time";
    /// <summary>The device that plays was away too long.</summary>
    public const string HostAway = "hostAway";
    /// <summary>The hub stopped.</summary>
    public const string Stopped = "stopped";
}

public sealed record PartyGuest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The page is open.</summary>
    public bool Here { get; init; }
    public bool Blocked { get; init; }
    /// <summary>Wishes that still wait for their turn.</summary>
    public int Open { get; init; }
}

public sealed record PartyWish
{
    public string Id { get; init; } = "";
    public string GuestId { get; init; } = "";
    /// <summary>The guest's name.</summary>
    public string Guest { get; init; } = "";
    public Track Track { get; init; } = new();
    /// <summary>See <see cref="PartyWishStatus"/>.</summary>
    public string Status { get; init; } = PartyWishStatus.Waiting;
    /// <summary>Who wished for it counts as the first.</summary>
    public int Votes { get; init; } = 1;
    /// <summary>When it was wished for (Unix ms).</summary>
    public long At { get; init; }
}

/// <summary>The party as the host sees it.</summary>
public sealed record PartyState
{
    /// <summary>What the QR code leads to, with the party's key after the <c>#</c>.</summary>
    public string Url { get; init; } = "";
    /// <summary>The same for the machine's other addresses, when it is in several networks.</summary>
    public List<string>? OtherUrls { get; init; }
    public PartyOptions Options { get; init; } = new();
    /// <summary>When it ends by itself (Unix ms).</summary>
    public long EndsAt { get; init; }
    public List<PartyGuest> Guests { get; init; } = [];
    public List<PartyWish> Wishes { get; init; } = [];
}

/// <summary>An entry of the host's queue, as guests see it.</summary>
public sealed record PartyQueueEntry
{
    public Track Track { get; init; } = new();
    /// <summary>The wish it came from.</summary>
    public string? WishId { get; init; }
}

/// <summary>What the host plays and what comes next.</summary>
public sealed record PartyNow
{
    public PartyQueueEntry? Current { get; init; }
    public bool IsPlaying { get; init; }
    /// <summary>The next songs (at most 150). Every wish in the queue is among them.</summary>
    public List<PartyQueueEntry> Queue { get; init; } = [];
}

// ---------------------------------------------------------------------------------------------------------------
// Messages

/// <summary><c>party.open</c>; the reply is a <see cref="PartyChangedData"/>.</summary>
public sealed record PartyOpenData
{
    public PartyOptions Options { get; init; } = new();
    public PartyNow? Now { get; init; }
}

/// <summary><c>party.update</c>: what plays, other options, or both.</summary>
public sealed record PartyUpdateData
{
    public PartyNow? Now { get; init; }
    public PartyOptions? Options { get; init; }
}

/// <summary><c>party.act</c>: a decision about a wish or a guest.</summary>
public sealed record PartyActData
{
    public string Action { get; init; } = "";
    public string Id { get; init; } = "";
}

/// <summary><c>party.result</c>: the answer to a <c>party.search</c>. Without <see cref="Tracks"/> the search failed.</summary>
public sealed record PartyResultData
{
    public string SearchId { get; init; } = "";
    public List<Track>? Tracks { get; init; }
}

/// <summary><c>party.changed</c>, to the host only.</summary>
public sealed record PartyChangedData
{
    public PartyState Party { get; init; } = new();
}

/// <summary><c>party.search</c>, to the host only: a guest looks for a song.</summary>
public sealed record PartySearchData
{
    public string SearchId { get; init; } = "";
    public string Query { get; init; } = "";
}

/// <summary><c>party.ended</c>, to the host only.</summary>
public sealed record PartyEndedData
{
    public string Reason { get; init; } = "";
}
