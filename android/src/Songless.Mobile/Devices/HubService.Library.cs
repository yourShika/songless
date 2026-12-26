using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using OpenMusic.Core.Library;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>
/// The Songless playlists, the plays, Flow's transitions and every collection of <see cref="SharedRecordStore"/>, the same
/// on every device (HubLibrarySync.swift). On every welcome from a hub that keeps a library: take what changed elsewhere,
/// then send what changed here; while connected, changes go both ways as they happen.
/// <para>Only while the listener shares the library with this hub (<see cref="SharesLibrary"/>): nothing goes either way
/// otherwise, so a hub paired by mistake never gets the playlists and can't delete them.</para>
/// The same code as on Windows (HubService.cs, HubService.Shared.cs); what is kept per hub is <see cref="LibrarySync"/>'s.
/// </summary>
public sealed partial class HubService
{
    private readonly DispatcherTimer _libraryTimer, _bulkTimer;
    private LibrarySync? _library;
    private TransitionLedger? _transitions;
    private bool _libraryStartedOver, _catchingUp, _catchUpAgain, _pushing, _pushAgain, _sharedWaits, _readingShared;
    /// <summary>Over with the connection: a request nobody answers any more would keep the next one's library waiting for the
    /// rest of its 30 seconds.</summary>
    private CancellationTokenSource _letGo = new();
    /// <summary>Everything the hub had when this connection began is here.</summary>
    private bool _caughtUp;
    /// <summary>Something changed here, and the hub hasn't taken all of it yet.</summary>
    private bool _unsent;
    private IReadOnlyList<string> _tooLargeToShare = [];

    /// <summary>The listener's answer for the paired hub; a new pairing begins with no.</summary>
    public bool SharesLibrary
    {
        get => _pretended is not null || _credentials is { } c && _model.Settings.HubShareLibrary.GetValueOrDefault(c.HubId);
        set
        {
            if (_credentials is not { } credentials) return;
            _model.Settings.HubShareLibrary[credentials.HubId] = value;
            _model.Settings.Save();
            Log.Info($"hub: library sharing {(value ? "on" : "off")}");
            if (value && _client is { State: HubConnectionState.Connected } client) _ = CatchUpAsync(client, _library);
            RaiseChanged();
        }
    }

    /// <summary>Names of Songless playlists that are too large for the hub and so stay on this phone.</summary>
    public IReadOnlyList<string> TooLargeToShare => SharesLibrary ? _tooLargeToShare : [];

    /// <summary>What changes here goes to the hub a moment later.</summary>
    private void FollowLibrary()
    {
        var settings = _model.Settings;
        _transitions = new TransitionLedger(settings.TransitionSync ??= new());
        _transitions.Observe(settings.Flow);
        var told = settings.Flow.Changed;
        settings.Flow.Changed = () =>
        {
            told?.Invoke();
            _transitions.Observe(settings.Flow);
            settings.Save();
        };
        _transitions.LocalChanged += ScheduleLibraryPush;
        _model.Mixes.LocalChanged += ScheduleLibraryPush;
        _model.PlayLog.LocalChanged += ScheduleLibraryPush;
        _model.SharedRecords.LocalChanged += ScheduleLibraryPush;
    }

    private LibrarySync? OpenLibrary(HubCredentials credentials)
    {
        _tooLargeToShare = [];
        // mixes.json that couldn't be opened at all is left alone this run, and so are the playlists on the hub. One that
        // was damaged (set aside, the .bak or nothing read instead) fetches everything from the hub again, once, so the
        // hub fills in what this phone lost.
        if (_model.Mixes.Problem is { SavesBlocked: true })
        {
            Log.Info("hub: playlists aren't shared: mixes.json couldn't be read");
            return null;
        }
        var startOver = !_libraryStartedOver && (_model.Mixes.Problem is not null || _model.PlayLog.Problem is not null);
        _libraryStartedOver |= startOver;
        return new LibrarySync(_model.Mixes, _model.PlayLog, Path.Combine(_data, "hub-library", LibrarySync.StateFileName(credentials.HubId)), startOver,
            _transitions, _model.Settings.Flow, credentials.DeviceId, _model.SharedRecords, credentials.HubId);
    }

    /// <summary>The library is on its way, or waits for a connection that is being made: the phone holds on for it
    /// (<see cref="Rested"/>).</summary>
    private bool IsUnfinished
    {
        get
        {
            if (!SharesLibrary || _library is not { } library || _client is not { State: not HubConnectionState.Stopped } client) return false;
            if (_catchingUp || _pushing || _readingShared || _libraryTimer.IsEnabled) return true;
            return client.State != HubConnectionState.Connected
                && (_unsent || library.PendingPlays().Count > 0 || library.PendingTransitions().Count > 0 || library.PendingMixes(out _).Count > 0);
        }
    }

    /// <summary>A catch-up or a send is over. Afterwards, since one often begins where another ends.</summary>
    private void SyncEnded()
    {
        if (_finishing) Dispatcher.UIThread.Post(() => { if (_finishing && !Needed && !IsUnfinished) LetGo(); });
    }

    private bool IsCurrent(HubClient client, LibrarySync? library) =>
        library is not null && ReferenceEquals(_client, client) && ReferenceEquals(_library, library);

    private async Task CatchUpAsync(HubClient client, LibrarySync? library)
    {
        if (!IsCurrent(client, library) || !client.HasLibrary || !SharesLibrary) return;
        if (_catchingUp)
        {
            // A new welcome while the last catch-up still runs (a quick reconnect): once more after it.
            _catchUpAgain = true;
            return;
        }
        (_catchingUp, _caughtUp) = (true, false);
        try
        {
            _sharedWaits = library!.AdoptShared();
            var since = library.Revision;
            var received = 0;
            var everything = false;
            while (true)
            {
                var page = await client.LibrarySyncAsync(since, ct: _letGo.Token);
                if (!IsCurrent(client, library)) return;
                if (library.Answered(since, page.Revision, page.Library))
                {
                    Log.Info("hub: library: the hub started over");
                    since = 0;
                    continue;
                }
                library.Apply(page.Records.Select(FromHub));
                received += page.Records.Count;
                since = page.Revision;
                // While everything is fetched once more, what was seen before stays seen.
                if (!everything || !page.More) library.SetRevision(since);
                if (page.More) continue;
                if (!library.NeedsEverything || everything) break;
                everything = true;
                since = 0;
            }
            library.CaughtUp();
            _caughtUp = true;
            if (library.GiveUpOnParts() is > 0 and var missing) Log.Info($"hub: library: {missing} playlist(s) without all of their parts");
            if (received > 0) Log.Info($"hub: library: took {received} change(s) from the other devices");
            await PushLibraryAsync(afterCatchUp: true);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library sync: {e.Message}");
        }
        finally
        {
            _catchingUp = false;
            if (_catchUpAgain)
            {
                _catchUpAgain = false;
                // Maybe another hub's by now: signed in while the one before was still being asked.
                if (_client is { State: HubConnectionState.Connected } now) _ = CatchUpAsync(now, _library);
            }
        }
        if (_sharedWaits && !_catchingUp && IsCurrent(client, library)) await ReadSharedAsync(client, library!);
        SyncEnded();
    }

    /// <summary>Another device changed something.</summary>
    private void LibraryChanged(HubClient client, LibrarySync? library, H.LibraryChangedData change)
    {
        // Not shared: the revision stays, so turning sharing on later catches up from here.
        if (!IsCurrent(client, library) || !SharesLibrary) return;
        library!.Apply(change.Records.Select(FromHub));
        // While catching up the pages before it may still be missing: the catch-up moves the revision on.
        if (_catchingUp) return;
        if (change.Revision > library.Revision) library.SetRevision(change.Revision);
        if (library.NeedsEverything) _ = CatchUpAsync(client, library);
    }

    private void ScheduleLibraryPush()
    {
        _unsent = true;
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true } || _library is null || !SharesLibrary) return;
        Restart(_libraryTimer);
    }

    /// <summary>Sends the playlists changed or deleted here since the hub last had them, the plays it hasn't got and the
    /// transitions changed or reset here.</summary>
    private async Task PushLibraryAsync(bool afterCatchUp)
    {
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true } client || _library is not { } library || !SharesLibrary) return;
        if (_catchingUp && !afterCatchUp)
        {
            // The catch-up sends what changed here when it's done; try again later in case this came after that.
            _libraryTimer.Start();
            return;
        }
        if (_pushing)
        {
            _pushAgain = true;
            return;
        }
        _pushing = true;
        try
        {
            do
            {
                _pushAgain = false;
                await PushOnceAsync(client, library);
            }
            while (_pushAgain && IsCurrent(client, library));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library send: {e.Message}");
        }
        finally
        {
            _pushing = false;
            // Asked for by the next connection, maybe another hub's.
            if (_pushAgain)
            {
                _pushAgain = false;
                _ = PushLibraryAsync(afterCatchUp: false);
            }
            SyncEnded();
        }
    }

    private async Task PushOnceAsync(HubClient client, LibrarySync library)
    {
        _unsent = false;
        // Whatever goes wrong with the playlists, the plays and transitions still go.
        var (mixes, mixesFailed) = await PutAsync(client, library, "playlists", () =>
        {
            var pending = library.PendingMixes(out var tooLarge, client.ServerNow / 1000);
            if (tooLarge.Count > 0) Log.Info($"hub: library: {tooLarge.Count} playlist(s) too large to share");
            if (!tooLarge.SequenceEqual(_tooLargeToShare))
            {
                _tooLargeToShare = tooLarge;
                RaiseChanged();
            }
            return pending;
        });
        var (plays, playsFailed) = await PutAsync(client, library, "plays", library.PendingPlays);
        var (transitions, transitionsFailed) = await PutAsync(client, library, "transitions", library.PendingTransitions);
        // While those wait, they aren't sent either.
        var (shared, sharedFailed) = _sharedWaits ? (0, true) : await PutSharedAsync(client, library);
        if (mixes > 0 || plays > 0 || transitions > 0 || shared > 0)
            Log.Info($"hub: library: sent {mixes} playlist change(s), {plays} play(s), {transitions} transition change(s) and {shared} other change(s)");
        if (mixesFailed || playsFailed || transitionsFailed || sharedFailed) _unsent = true;
        else if (_caughtUp && IsCurrent(client, library)) Synced();
        SendBulkLater(library);
    }

    /// <summary>Sends records in order. One the hub refuses is left out and the rest go on. Returns how many it took, and whether
    /// something else kept the rest from it.</summary>
    private async Task<(int Sent, bool Failed)> PutAsync(HubClient client, LibrarySync library, string what, Func<IReadOnlyList<IReadOnlyList<SharedRecord>>> pending)
    {
        var sent = 0;
        if (!IsCurrent(client, library)) return (sent, true);
        try
        {
            foreach (var batch in pending())
            {
                try
                {
                    await client.LibraryPutAsync([.. batch.Select(ToHub)], _letGo.Token);
                    if (!IsCurrent(client, library)) return (sent, true);
                    library.Sent(batch);
                    sent += batch.Count;
                }
                catch (HubException e) when (e.Code == H.ErrorCodes.BadRequest)
                {
                    Log.Info($"hub: library: the hub refused {batch.Count} record(s): {e.Message}");
                    if (batch.Count == 1) continue;
                    // It refuses a message as a whole: the others go on their own.
                    foreach (var record in batch)
                    {
                        try
                        {
                            await client.LibraryPutAsync([ToHub(record)], _letGo.Token);
                            if (!IsCurrent(client, library)) return (sent, true);
                            library.Sent([record]);
                            sent++;
                        }
                        catch (HubException refused) when (refused.Code == H.ErrorCodes.BadRequest)
                        {
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending {what}: {e.Message}");
            return (sent, true);
        }
        return (sent, false);
    }

    private static H.LibraryRecord ToHub(SharedRecord record) => new()
    {
        Collection = record.Collection,
        Id = record.Id,
        UpdatedAt = record.UpdatedAt,
        Deleted = record.Deleted,
        Data = record.Data is { } data ? JsonDocument.Parse(SharedRecords.Text(data)).RootElement.Clone() : null,
    };

    private static SharedRecord FromHub(H.LibraryRecord record) => new(record.Collection, record.Id, record.UpdatedAt, record.Deleted,
        record.Data is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } data ? JsonNode.Parse(data.GetRawText()) : null, record.DeviceId);

    // MARK: Every other collection

    private void StillShared(HubClient client, LibrarySync library)
    {
        if (!IsCurrent(client, library) || !SharesLibrary) throw new OperationCanceledException("no longer shared with this hub");
    }

    /// <summary>After the catch-up, once after an update that knows new collections: what the hub had in them before this phone
    /// took part. That is the whole library, page by page; playlists, plays and transitions come and go meanwhile. Broken off,
    /// the next connection goes on where this one stopped.</summary>
    private async Task ReadSharedAsync(HubClient client, LibrarySync library)
    {
        _readingShared = true;
        try
        {
            await library.ReadSharedAsync(since => SharedPageAsync(client, library, since));
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: reading the other collections: {e.Message}");
            if (IsCurrent(client, library)) _caughtUp = false;
        }
        finally { _readingShared = false; }
        // A new connection meanwhile: its own catch-up goes on from here.
        if (_catchingUp || !IsCurrent(client, library)) return;
        _sharedWaits = false;
        await PushLibraryAsync(afterCatchUp: false);
    }

    private async Task<SharedPage> SharedPageAsync(HubClient client, LibrarySync library, long since)
    {
        var page = await client.LibrarySyncAsync(since, ct: _letGo.Token);
        StillShared(client, library);
        return new SharedPage(page.Revision, page.More, [.. page.Records.Select(FromHub)]);
    }

    /// <summary>Sends what the hub doesn't have, as <see cref="PutAsync"/> does.</summary>
    private async Task<(int Sent, bool Failed)> PutSharedAsync(HubClient client, LibrarySync library)
    {
        if (!IsCurrent(client, library)) return (0, true);
        try
        {
            return (await library.SendSharedAsync(() => client.ServerNow, records => PutTogetherAsync(client, library, records)), false);
        }
        catch (Exception e)
        {
            Log.Info($"hub: library: sending records: {e.Message}");
            return (0, true);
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

    /// <summary>Measurements (beats, silence) follow everything else a few at a time, and only over the local network; away
    /// from home they wait on this phone.</summary>
    private void SendBulkLater(LibrarySync library)
    {
        if (library.HasBulk && !_sharedWaits && _client is { IsOwnNetwork: true } && !_bulkTimer.IsEnabled) _bulkTimer.Start();
    }

    private async Task SendBulkAsync()
    {
        // The timer may have begun at home.
        if (_client is not { State: HubConnectionState.Connected, HasLibrary: true, IsOwnNetwork: true } client || _library is not { } library || !SharesLibrary) return;
        // Whatever runs now comes first; its end asks again.
        if (_catchingUp || _pushing) return;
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
            await client.LibraryPutAsync([.. records.Select(ToHub)], _letGo.Token);
        }
        catch (HubException e) when (e.Code == H.ErrorCodes.BadRequest)
        {
            return false;
        }
        StillShared(client, library);
        return true;
    }
}
