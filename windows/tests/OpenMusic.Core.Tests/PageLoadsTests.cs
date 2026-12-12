using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class PageLoadsTests
{
    /// <summary>Pages "1" to <paramref name="last"/>, each with its own number; the last one ends the list.</summary>
    private static Func<string, Task<Page<int>>> Pages(int last, List<string> asked) => token =>
    {
        asked.Add(token);
        var n = int.Parse(token);
        return Task.FromResult(new Page<int>([n]) { Continuation = n < last ? (n + 1).ToString() : null });
    };

    [Fact]
    public async Task ReadsToTheEnd()
    {
        var asked = new List<string>();
        Assert.Equal([1, 2, 3], await PageLoads.MoreAsync("1", Pages(3, asked), maxPages: 5));
        Assert.Equal(["1", "2", "3"], asked);
    }

    [Fact]
    public async Task StopsAtTheLimit()
    {
        var asked = new List<string>();
        Assert.Equal([1, 2, 3, 4], await PageLoads.MoreAsync("1", Pages(50, asked), maxPages: 4));
        Assert.Equal(4, asked.Count);
    }

    [Fact]
    public async Task OnePageAsksNothing()
    {
        var asked = new List<string>();
        Assert.Empty(await PageLoads.MoreAsync(null, Pages(3, asked), maxPages: 4));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task ATokenTwiceEndsIt()
    {
        var asked = 0;
        var items = await PageLoads.MoreAsync("again", _ =>
        {
            asked++;
            return Task.FromResult(new Page<int>([asked]) { Continuation = "again" });
        }, maxPages: 10);
        Assert.Equal([1], items);
    }

    [Fact]
    public async Task AFailedPageKeepsTheOnesBefore()
    {
        var items = await PageLoads.MoreAsync("1", token => token == "3"
            ? Task.FromException<Page<int>>(new HttpRequestException("no connection"))
            : Task.FromResult(new Page<int>([int.Parse(token)]) { Continuation = (int.Parse(token) + 1).ToString() }), maxPages: 5);
        Assert.Equal([1, 2], items);
    }
}
