using System.Net.NetworkInformation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core.Library;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>A Songless Server: a hub on a computer that is always on, which this PC signs in to with its account instead of
/// pairing (Settings › Devices &amp; Hub › Songless Server; hub/PROTOCOL.md 4a). Away from home it is reached through the
/// internet and then usually only syncs.</summary>
public sealed partial class HubService
{
    /// <summary>The name this PC signed in with; null: paired, or neither.</summary>
    public string? Account => _credentials?.Account;
    public bool IsSignedIn => Account is not null;

    /// <summary>The way to the hub that is open now only syncs: no other device can be seen or used.</summary>
    public bool IsLibraryOnly => _client is { State: HubConnectionState.Connected, IsLibraryOnly: true };

    /// <summary>Codes for new devices and taking others off the hub: only at home, whatever else the hub allows from outside.</summary>
    public bool CanManageDevices => _host is not null
        || _client is { State: HubConnectionState.Connected, IsLibraryOnly: false } client && !_cameThroughInternet && _credentials?.IsInternet(client.Address) != true;

    /// <summary>The hub's last welcome said this PC came in through the internet.</summary>
    private bool _cameThroughInternet;

    /// <summary>The address people know the server by: the one on the internet, else the one at home.</summary>
    public string ServerHost => (_credentials?.InternetUrl ?? Address)?.Host ?? "";

    /// <summary>How it stands with the server, and the theme's color of the dot beside it.</summary>
    public (string Text, string Dot) ServerStatus => State switch
    {
        HubConnectionState.Connected => (IsLibraryOnly ? Strings.T("Syncing only") : Strings.T("Connected"), "SystemFillColorSuccessBrush"),
        HubConnectionState.Connecting => (Strings.T("Connecting…"), "SystemFillColorCautionBrush"),
        HubConnectionState.Stopped when _client?.StopCode == H.CloseCodes.Replaced => (Strings.T("Connected somewhere else"), "SystemFillColorNeutralBrush"),
        _ => (Strings.T("Not connected"), "SystemFillColorNeutralBrush"),
    };

    // ---------------------------------------------------------------------------------------------------------
    // Signing in and out

    /// <summary>A sign-in or sign-out is under way: the hub's word that this device is off its list isn't news then.</summary>
    private int _changingHub;
    private HubClient? _revokedMeanwhile;

    /// <summary>The password is on its way: also for a page opened meanwhile.</summary>
    public bool IsSigningIn { get; private set; }
    private string? _signInProblem;

    /// <summary>Why the last sign-in didn't work, once: for whichever page is open when it ends, or the next one.</summary>
    public string? TakeSignInProblem()
    {
        var problem = _signInProblem;
        _signInProblem = null;
        return problem;
    }

    /// <summary>Signs in at a place <see cref="HubSignIn.FindAsync"/> found (one with a pin only once the listener compared it).
    /// Until the server has answered, the pairing and the hub on this PC stay as they are; then both end. It goes on when
    /// the page is left; <see cref="TakeSignInProblem"/> has what went wrong.</summary>
    public async Task SignInAsync(HubSignIn.Place place, string name, string password)
    {
        if (IsSigningIn) return;
        IsSigningIn = true;
        _signInProblem = null;
        _changingHub++;
        try
        {
            var credentials = await HubSignIn.SignInAsync(place, name, password, ThisDevice(_settings));
            // Not kept, this PC would be signed out at the next start, with its own hub gone too.
            if (!Keep(credentials)) throw new IOException(new System.ComponentModel.Win32Exception(ErrorWriteFault).Message);
            Log.Info($"hub: signed in to {credentials.HubName} as {credentials.DeviceId}");
            _settings.Values.HubShareLibrary[credentials.HubId] = true;
            _settings.Values.HubHost = false;
            _settings.Save();
            _hostRetryTimer.Stop();
            _ownHubTimer.Stop();
            _hostFailures = 0;
            HostError = null;
            await DisconnectAsync();
            await StopHostAsync();
            await UseAsync(credentials);
            ShellPage.Current?.DropNotice(SignedOutText);
        }
        catch (Exception e)
        {
            NoteSignIn(e);
        }
        finally
        {
            IsSigningIn = false;
            RaiseChanged();
            _changingHub--;
            // The old hub took this PC off its list while the new one didn't answer: that counts now.
            if (_revokedMeanwhile is { } client)
            {
                _revokedMeanwhile = null;
                await RevokedAsync(client);
            }
        }
    }

    private const int ErrorWriteFault = 29;

    /// <summary>Signs out: off the server's list when it can be reached, and forgotten here. Everything in the library stays.</summary>
    public Task SignOutAsync() => ForgetAsync(removeFromHub: true);

    private static string SignedOutText => Strings.T("Your server signed this device out. Sign in again to keep syncing.");

    /// <summary>The hub took this PC off its list, or signed it out (a new password, a restored backup).</summary>
    private async Task RevokedAsync(HubClient client)
    {
        // A late word from a connection given up already isn't about the hub of now.
        if (!ReferenceEquals(_client, client)) return;
        if (_changingHub > 0)
        {
            _revokedMeanwhile = client;
            return;
        }
        var said = IsSignedIn ? SignedOutText : Strings.F("Removed from {0}", HubName);
        await ForgetAsync();
        ShellPage.Current?.ShowNotice(said, InfoBarSeverity.Warning);
    }

    /// <summary>For the log, and for the page.</summary>
    public void NoteSignIn(Exception e)
    {
        Log.Info($"hub: signing in: {(e is HubException { Code: var code } ? code : e.GetType().Name)}");
        _signInProblem = ExplainSignIn(e);
    }

    /// <summary>Why signing in didn't work, for the listener.</summary>
    private static string ExplainSignIn(Exception e) => e switch
    {
        HubException error => error.Code switch
        {
            H.ErrorCodes.InvalidCredentials => Strings.T("Wrong username or password."),
            H.ErrorCodes.RateLimited when error.RetryAfterMs >= 10_000 => Strings.T("Too many wrong tries. Try again in a few minutes."),
            H.ErrorCodes.RateLimited => Strings.T("Too many tries. Wait a moment and try again."),
            HubSignIn.UntrustedCertificate => Strings.T("This address has no valid certificate. Your password wasn't sent."),
            H.ErrorCodes.InsecureAddress => Strings.T("Outside your local network the hub needs https."),
            HubSignIn.NoAccount => Strings.T("This server has no account yet. Create one on the server first."),
            HubSignIn.Unsupported => Strings.T("This hub can't do it yet. Update it to the latest version."),
            H.ErrorCodes.TooManyDevices => Strings.T("The hub has as many devices as it takes. Remove one first."),
            _ => Strings.T("No Songless Server answers at this address."),
        },
        IOException => e.Message,
        _ => Strings.T("No Songless Server answers at this address."),
    };

    // ---------------------------------------------------------------------------------------------------------
    // Home again

    private DispatcherQueueTimer? _homeTimer;
    private DateTime _lookedForHome;

    private void WatchNetwork()
    {
        // Windows tells of every address that comes and goes, one by one.
        _homeTimer = _ui.CreateTimer();
        _homeTimer.Interval = TimeSpan.FromSeconds(1);
        _homeTimer.IsRepeating = false;
        _homeTimer.Tick += (_, _) => _client?.LookForHome();
        NetworkChange.NetworkAddressChanged += (_, _) => _ui.TryEnqueue(_homeTimer.Start);
    }

    /// <summary>The PC woke up.</summary>
    public void Woke() => _homeTimer?.Start();

    /// <summary>The window came to the front: is the server at home in reach again? Not at every glance.</summary>
    public void WindowActivated()
    {
        if (_client is not { } client || DateTime.UtcNow - _lookedForHome < TimeSpan.FromSeconds(30)) return;
        _lookedForHome = DateTime.UtcNow;
        client.LookForHome();
    }

    // ---------------------------------------------------------------------------------------------------------
    // Last synced

    /// <summary>When this PC and its hub last had the same: the last catch-up with everything sent after it, or a later change
    /// that was sent whole. Null: not yet.</summary>
    public DateTimeOffset? LastSynced => _credentials is { } c && _settings.Values.HubSyncedAt.TryGetValue(c.HubId, out var at) ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;

    /// <summary>What runs with the library over one <see cref="HubClient"/>. The next one starts with its own: a request to the hub
    /// before, which may wait half a minute for an answer that never comes, doesn't hold it up.</summary>
    private sealed class SyncRun
    {
        public bool CatchingUp, CatchUpAgain, Pushing, PushAgain;
        /// <summary>What the hub had in new collections is still to be read (<see cref="ReadSharedAsync"/>); these are sent
        /// after that.</summary>
        public bool SharedWaits;
        /// <summary>All of the hub's library is here, over this connection.</summary>
        public bool CaughtUp;
        /// <summary>Nothing was sent whole since the catch-up.</summary>
        public bool Due;
    }

    /// <summary>What a send came to. <paramref name="Failed"/>: something the hub should have didn't get there. One record the hub
    /// refuses for good isn't that.</summary>
    private readonly record struct Outcome(int Sent, bool Failed);

    private void NoteSync(params ReadOnlySpan<Outcome> sends)
    {
        if (!_sync.CaughtUp || _sync.SharedWaits || _credentials is not { } credentials) return;
        var sent = 0;
        foreach (var send in sends)
        {
            if (send.Failed)
            {
                _sync.Due = true;
                return;
            }
            sent += send.Sent;
        }
        if (!_sync.Due && sent == 0) return;
        _sync.Due = false;
        _settings.Values.HubSyncedAt[credentials.HubId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _settings.SaveQuietly();
        RaiseChanged();
    }

    private enum PutResult { Taken, Refused, Full }

    /// <summary>One <c>library.put</c>. Throws when it didn't get there.</summary>
    private static async Task<PutResult> PutOnceAsync(HubClient client, IReadOnlyList<SharedRecord> records)
    {
        try
        {
            await client.LibraryPutAsync([.. records.Select(ToHub)]);
            return PutResult.Taken;
        }
        catch (HubException e) when (e.Code is H.ErrorCodes.BadRequest or H.ErrorCodes.LibraryFull)
        {
            Log.Info($"hub: library: the hub refused {records.Count} record(s): {e.Message}");
            return e.Code == H.ErrorCodes.LibraryFull ? PutResult.Full : PutResult.Refused;
        }
    }

    /// <summary>What a full library still takes: removals, and a clear of the statistics. The hub refuses a message as a whole,
    /// so they go on their own; else it could never have room again. Returns the ones it took.</summary>
    private static async Task<List<SharedRecord>> PutRemovalsAsync(HubClient client, IReadOnlyList<SharedRecord> records)
    {
        var taken = new List<SharedRecord>();
        List<SharedRecord>[] parts = [[.. records.Where(r => r.Deleted)], [.. records.Where(r => r is { Collection: SharedRecords.PlayCollection, Id: SharedRecords.PlaysClearedId })]];
        foreach (var part in parts)
            if (part.Count > 0 && part.Count < records.Count && await PutOnceAsync(client, part) == PutResult.Taken) taken.AddRange(part);
        return taken;
    }
}
