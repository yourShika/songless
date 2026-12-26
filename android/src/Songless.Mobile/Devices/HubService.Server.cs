using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>Signed in to the listener's own Songless Server, a hub with an account (hub/PROTOCOL.md 4a; HubServerPage.swift):
/// the second way to become one of its devices. Everything after that is the same as with a pairing.</summary>
public sealed partial class HubService
{
    /// <summary>The name this phone signed in with; null: it is paired with a code, or with nothing.</summary>
    public string? Account => _pretended is { } p ? p.Account : _credentials?.Account;
    public bool IsSignedIn => Account is not null;

    /// <summary>The last welcome came with a connection that only syncs: no other device can be seen or controlled.</summary>
    public bool IsLibraryOnly { get => _pretended?.IsLibraryOnly ?? field; private set; }
    /// <summary>The last welcome came through the internet: pairing, and removing other devices, wait for home.</summary>
    public bool IsOutside { get => _pretended?.IsLibraryOnly ?? field; private set; }

    /// <summary>The hub's address on the internet, when it has one.</summary>
    public Uri? InternetAddress => _credentials?.InternetUrl;
    /// <summary>The server by the name it has on the internet, else at home.</summary>
    public string? ServerHost => _pretended?.Host ?? (_credentials?.InternetUrl ?? _credentials?.HubUrl)?.Host;

    /// <summary>When everything was the same here and on the hub last.</summary>
    public DateTimeOffset? LastSynced => _pretended is { } p ? p.Synced
        : _credentials is { } c && _model.Settings.HubSyncedAt.TryGetValue(c.HubId, out var at) ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;

    /// <summary>A sign-in or a sign-out is under way: what the old connection says about its token doesn't count.</summary>
    public bool IsSwitching { get; private set; }

    /// <summary><see cref="EndedReason"/> is about a server this phone was signed in to.</summary>
    public bool WasSignedIn { get; private set; }

    private string InstallId
    {
        get
        {
            var settings = _model.Settings;
            if (settings.HubInstallId is { Length: > 0 } known) return known;
            settings.HubInstallId = HubSignIn.NewInstallId();
            settings.Save();
            // At once: with another one after a sudden end the hub would show this phone twice.
            settings.Flush();
            return settings.HubInstallId;
        }
    }

    /// <summary>Signs in at a place <see cref="HubSignIn.FindAsync(string, CancellationToken)"/> found (its fingerprint, if any,
    /// confirmed) and shares the library with it. Until the server gave its answer, the hub before stays as it is. It can't be
    /// stopped: a server that took the password may have made the old token void already.</summary>
    /// <returns>False: another sign-in or sign-out is under way.</returns>
    public async Task<bool> SignInAsync(HubSignIn.Place place, string name, string password)
    {
        if (IsSwitching) return false;
        IsSwitching = true;
        try
        {
            var device = ThisDevice();
            var credentials = await Task.Run(() => HubSignIn.SignInAsync(place, name, password, device));
            Log.Info($"hub: signed in{(credentials.InternetUrl is null ? "" : ", reachable from the internet")}");
            Use(credentials, shareLibrary: true);
            return true;
        }
        finally
        {
            IsSwitching = false;
            // It didn't work, and the hub before let this phone go meanwhile.
            if (_client is { StopCode: H.CloseCodes.Revoked or H.CloseCodes.Unauthorized }) Revoked();
            RaiseChanged();
        }
    }

    /// <summary>What went wrong while signing in, for the listener.</summary>
    public static string ExplainSignIn(Exception e) =>
        e is HubException { Code: H.ErrorCodes.RateLimited, RetryAfterMs: >= 10_000 } ? L.T("Too many wrong tries. Try again in a few minutes.") : Explain(e);

    private void Synced()
    {
        if (_credentials is not { } credentials) return;
        _model.Settings.HubSyncedAt[credentials.HubId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _model.Settings.Save();
        RaiseChanged();
    }
}
