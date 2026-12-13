namespace OpenMusic.Core.Support;

/// <summary>Reading on in a list a service hands out in pages.</summary>
public static class PageLoads
{
    /// <summary>The items of the pages after <paramref name="token"/>, <paramref name="maxPages"/> at most. A token handed
    /// out twice ends the list; a page that fails ends it too, with what came before.</summary>
    public static async Task<List<T>> MoreAsync<T>(string? token, Func<string, Task<Page<T>>> load, int maxPages)
    {
        var items = new List<T>();
        var used = new HashSet<string>();
        for (var pages = 0; token is not null && pages < maxPages && used.Add(token); pages++)
        {
            Page<T> page;
            try
            {
                page = await load(token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                break;
            }
            items.AddRange(page.Items);
            token = page.Continuation;
        }
        return items;
    }
}
