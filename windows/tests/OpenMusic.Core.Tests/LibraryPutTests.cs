using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What still goes after a hub refused a message (<see cref="LibraryPut"/>). The Swift twin runs the same cases
/// (Tests/SonglessHubKitTests/HubLibraryPutTests.swift).</summary>
public sealed class LibraryPutTests
{
    private bool _full;
    private readonly List<string> _messages = [], _taken = [];

    /// <summary>Refuses as the hub does: a message as a whole.</summary>
    private Task<PutAnswer> PutAsync(IReadOnlyList<SharedRecord> records)
    {
        _messages.Add(string.Join(" ", records.Select(r => r.Id)));
        return Task.FromResult(records.Any(r => r.Id.StartsWith("bad", StringComparison.Ordinal)) ? PutAnswer.Refused
            : _full && !records.All(r => r.Deleted || r.Id == "cleared" || r.Id.StartsWith("smaller", StringComparison.Ordinal)) ? PutAnswer.Full
            : PutAnswer.Taken);
    }

    private static SharedRecord Record(string id) => id.StartsWith("gone", StringComparison.Ordinal)
        ? new("mix", id, 1, Deleted: true)
        : new(id == "cleared" ? "play" : "mix", id, 1, Data: new JsonObject());

    private Task<bool> SendAsync(params string[] ids) => LibraryPut.SendAsync([.. ids.Select(Record)], PutAsync, some => _taken.AddRange(some.Select(r => r.Id)));

    [Fact]
    public async Task What_the_hub_takes_goes_as_one_message()
    {
        Assert.False(await SendAsync("a", "gone1", "b"));
        Assert.Equal(["a gone1 b"], _messages);
        Assert.Equal(["a", "gone1", "b"], _taken);
    }

    [Fact]
    public async Task A_refused_record_is_left_out()
    {
        Assert.False(await SendAsync("a", "bad", "b"));
        Assert.Equal(["a", "b"], _taken);
        Assert.False(await SendAsync("bad"));
        Assert.Equal(5, _messages.Count);
    }

    /// <summary>Else a full library could never have room again.</summary>
    [Fact]
    public async Task A_full_library_still_takes_removals()
    {
        _full = true;
        Assert.True(await SendAsync("a", "gone1", "cleared", "b", "gone2"));
        Assert.Equal(["a gone1 cleared b gone2", "gone1 gone2", "cleared"], _messages);
        Assert.Equal(["gone1", "gone2", "cleared"], _taken);
        _messages.Clear();
        Assert.True(await SendAsync("a", "b"));
        Assert.Single(_messages);
        Assert.False(await SendAsync("gone3"));
    }

    [Fact]
    public async Task A_full_library_and_a_refused_record()
    {
        _full = true;
        Assert.True(await SendAsync("a", "bad", "smaller", "gone1"));
        Assert.Equal(["smaller", "gone1"], _taken);
    }

    [Fact]
    public async Task Nothing_more_goes_once_the_hub_is_gone()
    {
        var messages = 0;
        await Assert.ThrowsAsync<IOException>(() => LibraryPut.SendAsync([Record("a"), Record("gone1")],
            _ => ++messages == 1 ? Task.FromResult(PutAnswer.Full) : throw new IOException(), _ => Assert.Fail("the hub took nothing")));
        Assert.Equal(2, messages);
    }
}
