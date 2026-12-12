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

    /// <summary>After the catch-up, once after an update that knows new collections: what the hub had in them before this PC
    /// took part. That is the whole library, page by page; playlists, plays and transitions come and go meanwhile. Broken off,
    /// the next connection goes on where this one stopped.</summary>
    private async Task ReadSharedAsync(HubClient client, LibrarySync library)
    {
        try
        {
            await library.ReadSharedAsync(since => SharedPageAsync(client, library, since));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: reading the other collections: {e.Message}");
        }
        // A new connection meanwhile: its own catch-up goes on from here.
        if (_catchingUp || !IsCurrent(client, library)) return;
        _sharedWaits = false;
        await PushLibraryAsync(afterCatchUp: false);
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
            return await library.SendSharedAsync(() => client.ServerNow, records => PutTogetherAsync(client, library, records));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending records: {e.Message}");
            return 0;
        }
    }

    /// <summary>Returns the ones the hub took.</summary>
    private async Task<IReadOnlyList<SharedRecord>> PutTogetherAsync(HubClient client, LibrarySync library, IReadOnlyList<SharedRecord> records)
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
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _bulkTimer;

    /// <summary>Measurements (beats, silence) follow everything else a few at a time, and only over the local network; away
    /// from home they wait on this PC.</summary>
    private void SendBulkLater(LibrarySync library)
    {
        if (!library.HasBulk || _sharedWaits || !LocalNetwork.IsLocal(Address) || _bulkTimer is { IsRunning: true }) return;
        if (_bulkTimer is null)
        {
            _bulkTimer = _ui.CreateTimer();
            _bulkTimer.Interval = SharedRecordStore.BulkPause;
            _bulkTimer.IsRepeating = false;
            _bulkTimer.Tick += (_, _) => _ = SendBulkAsync();
        }
        _bulkTimer.Start();
    }

    private async Task SendBulkAsync()
    {
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true } client || _library is not { } library || !SharesLibrary) return;
        // Whatever runs now comes first; its end asks again.
        if (_catchingUp || _pushing || GameMode.HoldsBack(() => SendBulkLater(library))) return;
        try
        {
            if (await library.SendBulkAsync(() => client.ServerNow, records => PutTogetherAsync(client, library, records))) SendBulkLater(library);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending measurements: {e.Message}");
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
