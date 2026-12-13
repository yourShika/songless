using System.Text.Json;
using System.Text.Json.Serialization;

namespace Songless.Hub.Party;

// What the guests' page gets: titles, names and covers, and nothing that leads further (no ids of songs, accounts or devices).

public sealed record PartySong
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string? Art { get; init; }
    public long? Ms { get; init; }
    /// <summary>A search result: what a wish for it names.</summary>
    public string? Ref { get; init; }
    /// <summary>A search result that plays now or comes up soon.</summary>
    public bool? Coming { get; init; }
    /// <summary>The wish it came from, and who wished for it.</summary>
    public string? Wish { get; init; }
    public string? By { get; init; }
    public bool? Mine { get; init; }
    public int? Votes { get; init; }
    public bool? Voted { get; init; }
    /// <summary>One of the guest's own wishes: what became of it.</summary>
    public string? Status { get; init; }
}

public sealed record PartyView
{
    /// <summary>The page names it when it asks again: the answer then waits until there is a newer one.</summary>
    public long V { get; init; }
    public string Me { get; init; } = "";
    public bool Approve { get; init; }
    public bool Voting { get; init; }
    public int Limit { get; init; }
    /// <summary>How many wishes the guest may still make right now.</summary>
    public int Left { get; init; }
    public bool Playing { get; init; }
    public PartySong? Now { get; init; }
    public List<PartySong> Queue { get; init; } = [];
    public List<PartySong> Wishes { get; init; } = [];
}

internal sealed record PartyJoinRequest
{
    public string? Name { get; init; }
}

internal sealed record PartyJoined
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
}

internal sealed record PartySearchRequest
{
    public string? Query { get; init; }
}

internal sealed record PartyFound
{
    public List<PartySong> Songs { get; init; } = [];
}

internal sealed record PartyWishRequest
{
    public string? Ref { get; init; }
}

internal sealed record PartyWished
{
    public string Status { get; init; } = "";
}

internal sealed record PartyVoteRequest
{
    public string? Wish { get; init; }
    public bool On { get; init; }
}

internal sealed record PartyRefused
{
    public string Error { get; init; } = "";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PartyView))]
[JsonSerializable(typeof(PartyJoinRequest))]
[JsonSerializable(typeof(PartyJoined))]
[JsonSerializable(typeof(PartySearchRequest))]
[JsonSerializable(typeof(PartyFound))]
[JsonSerializable(typeof(PartyWishRequest))]
[JsonSerializable(typeof(PartyWished))]
[JsonSerializable(typeof(PartyVoteRequest))]
[JsonSerializable(typeof(PartyRefused))]
internal sealed partial class PartyJson : JsonSerializerContext;
