using OpenMusic.Core.Library;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>The collections of <see cref="SharedRecordStore"/> (folders, where playlists stand…) on the hub
/// (HubLibrarySync+Shared.swift on the iPhone).</summary>
public sealed partial class HubService
{
    private void StillShared(HubClient client, LibrarySync library)
    {
        if (!IsCurrent(client, library) || !SharesLibrary) throw new OperationCanceledException("no longer shared with this hub");
    }

    private async Task<SharedPage> SharedPageAsync(HubClient client, LibrarySync library, long since)
    {
        var page = await client.LibrarySyncAsync(since);
        StillShared(client, library);
        return new SharedPage(page.Revision, page.More, [.. page.Records.Select(FromHub)]);
    }

    /// <summary>Sends what the hub doesn't have. One it refuses is left out and the rest go on. Returns how many it took.</summary>
    private async Task<int> PutSharedAsync(HubClient client, LibrarySync library)
    {
        if (!IsCurrent(client, library)) return 0;
        try
        {
            return await library.SendSharedAsync(() => client.ServerNow, async records =>
            {
                StillShared(client, library);
                if (await PutOrRefusedAsync(client, library, records)) return records;
                // It refuses a message as a whole: the others go on their own.
                var taken = new List<SharedRecord>();
                if (records.Count > 1)
                    foreach (var record in records)
                        if (await PutOrRefusedAsync(client, library, [record])) taken.Add(record);
                Log.Info($"hub: library: the hub refused {records.Count - taken.Count} record(s)");
                return taken;
            });
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending records: {e.Message}");
            return 0;
        }
    }

    private async Task<bool> PutOrRefusedAsync(HubClient client, LibrarySync library, IReadOnlyList<SharedRecord> records)
    {
        try
        {
            await client.LibraryPutAsync([.. records.Select(ToHub)]);
        }
        catch (HubException e) when (e.Code == H.ErrorCodes.BadRequest)
        {
            return false;
        }
        StillShared(client, library);
        return true;
    }
}
