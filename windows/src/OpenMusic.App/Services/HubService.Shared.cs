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
        var sync = _sync;
        try
        {
            await library.ReadSharedAsync(since => SharedPageAsync(client, library, since));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: reading the other collections: {e.Message}");
            // Not all of the library is here.
            sync.CaughtUp = false;
        }
        // A new connection meanwhile: its own catch-up goes on from here.
        if (sync.CatchingUp || !IsCurrent(client, library)) return;
        sync.SharedWaits = false;
        await PushLibraryAsync(afterCatchUp: false);
    }

    private async Task<SharedPage> SharedPageAsync(HubClient client, LibrarySync library, long since)
    {
        var page = await client.LibrarySyncAsync(since);
        StillShared(client, library);
        return new SharedPage(page.Revision, page.More, [.. page.Records.Select(FromHub)]);
    }

    /// <summary>Sends what the hub doesn't have. One it refuses is left out and the rest go on.</summary>
    private async Task<Outcome> PutSharedAsync(HubClient client, LibrarySync library)
    {
        if (!IsCurrent(client, library)) return new(0, true);
        var full = false;
        try
        {
            var sent = await library.SendSharedAsync(() => client.ServerNow, async records =>
            {
                (var taken, full) = await PutTogetherAsync(client, library, records, full);
                return taken;
            }, () => client.PutBytes);
            return new(sent, full);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending records: {e.Message}");
            return new(0, true);
        }
    }

    /// <summary>Returns the ones the hub took, and whether its library is full.</summary>
    private async Task<(IReadOnlyList<SharedRecord> Taken, bool Full)> PutTogetherAsync(HubClient client, LibrarySync library, IReadOnlyList<SharedRecord> records, bool full = false)
    {
        StillShared(client, library);
        var taken = new List<SharedRecord>();
        full = await LibraryPut.SendAsync([records], async some =>
        {
            var answer = await PutOnceAsync(client, some);
            StillShared(client, library);
            return answer;
        }, taken.AddRange, full);
        return (taken, full);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _bulkTimer;

    /// <summary>Measurements (beats, silence) follow everything else a few at a time, and only over the local network; away
    /// from home they wait on this PC.</summary>
    private void SendBulkLater(LibrarySync library)
    {
        if (!library.HasBulk || _sync.SharedWaits || _client?.IsOwnNetwork != true || _bulkTimer is { IsRunning: true }) return;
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
        if (_sync.CatchingUp || _sync.Pushing || GameMode.HoldsBack(() => SendBulkLater(library))) return;
        try
        {
            if (await library.SendBulkAsync(() => client.ServerNow, async records => (await PutTogetherAsync(client, library, records)).Taken, () => client.PutBytes)) SendBulkLater(library);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending measurements: {e.Message}");
        }
    }
}
