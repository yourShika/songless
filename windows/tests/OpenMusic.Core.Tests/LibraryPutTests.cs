using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What still goes after a hub refused a message (<see cref="LibraryPut"/>). The Swift twin runs the same cases
/// (Tests/SonglessHubKitTests/HubLibraryPutTests.swift).</summary>
public sealed class LibraryPutTests
{
    private bool _full;
    private readonly List<string> _messages = [], _taken = [];

    /// <summary>"-a" is a removal, "a/0" a part of the playlist "a".</summary>
    private static SharedRecord Record(string name)
    {
        var id = name.TrimStart('-');
        var collection = id == "cleared" ? "play" : id.Contains('/') ? "mix.part" : "mix";
        return name != id ? new(collection, id, 1, Deleted: true) : new(collection, id, 1, Data: new JsonObject());
    }

    private static string Name(SharedRecord record) => (record.Deleted ? "-" : "") + record.Id;

    /// <summary>Refuses as the hub does: a message as a whole.</summary>
    private Task<PutAnswer> PutAsync(IReadOnlyList<SharedRecord> records)
    {
        _messages.Add(string.Join(" ", records.Select(Name)));
        return Task.FromResult(records.Any(r => r.Id.StartsWith("bad", StringComparison.Ordinal)) ? PutAnswer.Refused
            : _full && !records.All(r => r.Deleted || r.Id == "cleared") ? PutAnswer.Full
            : PutAnswer.Taken);
    }

    private Task<bool> SendAsync(params string[] messages) => LibraryPut.SendAsync([.. messages.Select(m => m.Split(' ').Select(Record).ToList())],
        PutAsync, some => _taken.AddRange(some.Select(Name)));

    [Fact]
    public async Task What_the_hub_takes_goes_as_one_message()
    {
        Assert.False(await SendAsync("a -b c", "d"));
        Assert.Equal(["a -b c", "d"], _messages);
        Assert.Equal(["a", "-b", "c", "d"], _taken);
    }

    [Fact]
    public async Task A_refused_record_is_left_out()
    {
        Assert.False(await SendAsync("a bad b", "c"));
        Assert.Equal(["a", "b", "c"], _taken);
        _messages.Clear();
        Assert.False(await SendAsync("bad"));
        Assert.Single(_messages);
    }

    /// <summary>Else a full library could never have room again. The rest isn't uploaded for nothing.</summary>
    [Fact]
    public async Task A_full_library_still_takes_removals()
    {
        _full = true;
        Assert.True(await SendAsync("a -b cleared c -d", "e", "f -g", "-h"));
        Assert.Equal(["a -b cleared c -d", "-b -d", "cleared", "-g", "-h"], _messages);
        Assert.Equal(["-b", "-d", "cleared", "-g", "-h"], _taken);
        _messages.Clear();
        Assert.True(await SendAsync("a", "b", "c"));
        Assert.Equal(["a"], _messages);
        Assert.False(await SendAsync("-a"));
    }

    /// <summary>What the line carries is asked before each part; both rules hold together.</summary>
    [Fact]
    public async Task Over_a_slow_line_a_message_goes_in_parts()
    {
        var asked = 0;
        Task<bool> Send(string message) => LibraryPut.SendAsync([[.. message.Split(' ').Select(Record)]], PutAsync, some => _taken.AddRange(some.Select(Name)),
            bytes: () => asked++ < 2 ? 1 : int.MaxValue);
        Assert.False(await Send("a -b c d"));
        Assert.Equal(["a", "-b", "c d"], _messages);
        Assert.Equal(["a", "-b", "c", "d"], _taken);
        (_full, asked) = (true, 0);
        _messages.Clear();
        _taken.Clear();
        Assert.True(await Send("a -b c -d"));
        Assert.Equal(["a", "-b", "-d"], _messages);
        Assert.Equal(["-b", "-d"], _taken);
    }

    [Fact]
    public async Task What_was_full_before_only_gets_removals()
    {
        Assert.True(await LibraryPut.SendAsync([[Record("a"), Record("-b")]], PutAsync, some => _taken.AddRange(some.Select(Name)), full: true));
        Assert.Equal(["-b"], _messages);
        Assert.Equal(["-b"], _taken);
    }

    [Fact]
    public async Task A_full_library_and_a_refused_record()
    {
        _full = true;
        Assert.True(await SendAsync("a bad b -c", "-bad -d"));
        Assert.Equal(["a bad b -c", "a", "-c", "-bad -d", "-bad", "-d"], _messages);
        Assert.Equal(["-c", "-d"], _taken);
    }

    /// <summary>The hub's version of a playlist needs its parts until the new one is there. A deleted one's go, also when its own
    /// removal is in a later message.</summary>
    [Fact]
    public async Task A_full_library_keeps_the_parts_of_a_playlist_that_stays()
    {
        _full = true;
        Assert.True(await SendAsync("new kept/0 -kept/1 -kept/cover kept -gone/0", "-gone/1 -gone"));
        Assert.Equal(["-gone/0", "-gone/1", "-gone"], _taken);
        _full = false;
        _taken.Clear();
        Assert.False(await SendAsync("kept/0 -kept/1 kept"));
        Assert.Equal(["kept/0", "-kept/1", "kept"], _taken);
    }

    [Fact]
    public async Task A_playlist_that_shrinks_stays_readable_on_a_full_hub()
    {
        var id = Guid.NewGuid();
        Mix MixOf(int songs, long version) => new()
        {
            Id = id, Title = "Road Trip", Created = DateTimeOffset.FromUnixTimeSeconds(1), Updated = DateTimeOffset.FromUnixTimeSeconds(version),
            Tracks = [.. Enumerable.Range(0, songs).Select(i => new Track { ProviderID = $"song{i}", Provider = ProviderId.Spotify, Title = $"Song {i}", Artists = [] })],
        };
        var there = MixRecords.Pack(MixOf(20_000, 1000))!;
        var hub = there.ToDictionary(r => r.Id);
        var had = there.Select(r => MixRecords.PartOf(r)).OfType<(string Mix, string Key)>().Aggregate(new MixParts(), (parts, part) => parts.Take(part.Key, deleted: false));
        var smaller = MixRecords.Pack(MixOf(9000, 2000), 1000, had)!;
        Assert.Contains(smaller, r => r.Deleted);

        _full = true;
        Assert.True(await LibraryPut.SendAsync([[Record("new"), .. smaller]], PutAsync, some =>
        {
            foreach (var record in some) hub[record.Id] = record;
        }));
        var inbox = new MixInbox();
        // As it comes over the wire.
        var read = hub.Values.Select(r => r with { Data = r.Data is { } data ? JsonNode.Parse(SharedRecords.Text(data)) : null }).ToList();
        foreach (var part in read.Where(r => r.Collection == MixRecords.PartCollection)) inbox.TakePart(part);
        Assert.Equal(20_000, inbox.Take(id, read.Single(r => r.Collection == SharedRecords.MixCollection)).Mix?.Tracks.Count);
    }

    [Fact]
    public async Task Nothing_more_goes_once_the_hub_is_gone()
    {
        var messages = 0;
        await Assert.ThrowsAsync<IOException>(() => LibraryPut.SendAsync([[Record("a"), Record("-b")], [Record("-c")]],
            _ => ++messages == 1 ? Task.FromResult(PutAnswer.Full) : throw new IOException(), _ => Assert.Fail("the hub took nothing")));
        Assert.Equal(2, messages);
    }
}
