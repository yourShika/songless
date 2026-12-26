using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Songless.Hub.Accounts;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub.Engine;

/// <summary>Result of an HTTP sign-in.</summary>
internal sealed record LoginOutcome(int Status, LoginResponse? Response, ErrorData? Error);

/// <summary>The hub's account (PROTOCOL.md section 4a): a device that knows its name and password gets a token as if it had been
/// paired. Tokens never need the password again.</summary>
internal sealed partial class HubEngine
{
    /// <summary>Passwords that may wait while one is hashed, per door: a burst from the internet leaves home its own places.</summary>
    internal const int WaitingAtHome = 4, WaitingFromInternet = 8;
    private const long NoPlaceWaitMs = 1_000;
    /// <summary>The internet door writes what it refuses at most this often (ms), or a stranger pushes everything else out of
    /// the log.</summary>
    private const long QuietMs = 60_000;

    /// <summary>One password hashed at a time per door. Taken (guarded by the engine's lock) counts the waiting ones too.</summary>
    private sealed class HashPlaces(int waiting)
    {
        public SemaphoreSlim Turn { get; } = new(1, 1);
        public int Free { get; set; } = 1 + waiting;
    }

    /// <summary>What the internet door refused and hasn't written yet.</summary>
    private sealed class Held(string message)
    {
        public string Message { get; } = message;
        public int Count { get; set; }
        public long WrittenAt { get; set; }
    }

    private readonly SignInLimiter _limiter = new();
    private readonly HashPlaces _homePlaces = new(WaitingAtHome), _internetPlaces = new(WaitingFromInternet);
    private readonly Held _refusedSignIns = new("Sign-in refused through {Door}, {Count} since the last line"),
        _refusedTokens = new("Refused connections from {Door}: unknown token, {Count} since the last line");
    private int _refusedHome, _refusedInternet;
    private long? _lastRefusedAt, _lastSignInAt;
    private string? _lastSignInDevice;

    public bool HasAccount
    {
        get
        {
            lock (_gate) return AccountLocked is not null;
        }
    }

    /// <summary>The hub takes one; the file has room for more.</summary>
    private AccountRecord? AccountLocked => _store.Data.Accounts is { Count: > 0 } accounts ? accounts[0] : null;

    /// <summary>Tests: runs after the password was hashed, before the answer is decided.</summary>
    internal Action? AfterHash { get; set; }

    /// <param name="stop">The caller hung up. A password whose turn has come is checked all the same, so hanging up is no way
    /// around the limits.</param>
    public async Task<LoginOutcome> LoginAsync(LoginRequest? request, HubDoor door, string source, CancellationToken stop)
    {
        DeviceInfo info;
        try
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrEmpty(request.Password))
                throw Validation.Bad("name, password and device are required");
            if (request.Password.Length > PasswordHash.MaxLength) throw Validation.Bad($"the password must have at most {PasswordHash.MaxLength} characters");
            info = Validation.Device(request.Device);
        }
        catch (HubRequestException e)
        {
            return Failed(400, e.Code, e.Message);
        }
        var name = PasswordHash.Name(request.Name);
        var places = door == HubDoor.Internet ? _internetPlaces : _homePlaces;
        SignInLimiter.Try started;
        string? hash = null;
        string checkedHash, salt;
        int iterations;
        lock (_gate)
        {
            if (_limiter.Begin(door, source, name, Now, out var begun) is { } wait)
            {
                RefusedLocked(door);
                return TooMany(wait);
            }
            started = begun!;
            if (places.Free == 0)
            {
                _limiter.TakeBack(started);
                RefusedLocked(door);
                return TooMany(NoPlaceWaitMs);
            }
            places.Free--;
            var account = AccountLocked;
            iterations = account?.Iterations ?? _options.PasswordIterations;
            if (account?.Name == name) (salt, checkedHash, hash) = (account.Salt, account.Hash, account.Hash);
            // Somebody who isn't there takes as long as a wrong password.
            else (salt, checkedHash) = PasswordHash.Nobody;
        }

        bool right;
        (string Salt, string Hash)? better = null;
        try
        {
            try
            {
                await places.Turn.WaitAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_gate) _limiter.TakeBack(started);
                throw;
            }
            try
            {
                (right, better) = await Task.Run(() =>
                {
                    var matches = PasswordHash.Verify(request.Password, salt, iterations, checkedHash) && hash is not null;
                    return (matches, matches && iterations < _options.PasswordIterations ? PasswordHash.Create(request.Password, _options.PasswordIterations) : ((string, string)?)null);
                }, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                places.Turn.Release();
            }
        }
        finally
        {
            lock (_gate) places.Free++;
        }
        AfterHash?.Invoke();

        lock (_gate)
        {
            // Changed or deleted meanwhile: what was checked doesn't count any more.
            if (!right || AccountLocked is not { } account || account.Hash != hash)
            {
                RefusedLocked(door);
                return Failed(403, ErrorCodes.InvalidCredentials, "wrong name or password");
            }
            _limiter.Succeeded(started);
            if (better is { } stronger) (account.Salt, account.Hash, account.Iterations) = (stronger.Salt, stronger.Hash, _options.PasswordIterations);
            return SignedInLocked(account, info, door);
        }

        static LoginOutcome Failed(int status, string code, string message) => new(status, null, new ErrorData { Code = code, Message = message });
        static LoginOutcome TooMany(long wait) => new(429, null, new ErrorData { Code = ErrorCodes.RateLimited, Message = "too many attempts", RetryAfterMs = wait });
    }

    private LoginOutcome SignedInLocked(AccountRecord account, DeviceInfo info, HubDoor door)
    {
        var now = Now;
        var device = info.InstallId is null ? null : _devices.Values.Where(d => d.InstallId == info.InstallId).MaxBy(d => d.LastSeenAt);
        var token = HubProtocol.TokenPrefix + HubStore.Base64Url(RandomNumberGenerator.GetBytes(32));
        if (device is null)
        {
            if (_devices.Count >= _options.MaxDevices)
                return new LoginOutcome(409, null, new ErrorData { Code = ErrorCodes.TooManyDevices, Message = $"the hub has {_options.MaxDevices} devices; remove one first" });
            device = new DeviceRecord { Id = NewId(16), Name = info.Name, PairedAt = now, InstallId = info.InstallId };
            _devices[device.Id] = device;
        }
        // Its open connection stays: its next hello replaces it (4409). Closed here, the app would come back with the old token
        // before it has the new one, hear 4401 and throw its credentials away.
        else _byTokenHash.Remove(device.TokenHash);
        device.Kind = info.Kind;
        device.Model = info.Model;
        device.AppVersion = info.AppVersion;
        device.AccountId = account.Id;
        device.TokenHash = _store.HashToken(token);
        device.LastSeenAt = now;
        _byTokenHash[device.TokenHash] = device;
        (_lastSignInAt, _lastSignInDevice) = (now, device.Name);
        SaveLocked();
        _log.LogInformation("Signed in {Name} ({DeviceId}) through {Door}", device.Name, device.Id, DoorName(door));
        BroadcastLocked(Envelope.Create(MessageTypes.DeviceUpdated, new DeviceUpdatedData { Device = ViewLocked(device) }), except: device.Id);
        return new LoginOutcome(200, new LoginResponse
        {
            DeviceId = device.Id,
            Token = token,
            Hub = Info,
            Internet = door == HubDoor.Internet ? true : null,
            Access = AccessOf(IsLibraryOnly(door)),
            Home = HomeFor(door),
            AwayUrls = AwayUrlTexts,
            InternetUrl = InternetUrlText,
        }, null);
    }

    // -----------------------------------------------------------------------------------------------------------
    // What a door may do, and what it is told

    private bool IsLibraryOnly(HubDoor door) => door == HubDoor.Internet && !_options.InternetControl;
    private static string? AccessOf(bool libraryOnly) => libraryOnly ? HubAccess.Library : null;
    private static string DoorName(HubDoor door) => door == HubDoor.Internet ? "the internet" : "home";
    private List<string>? AwayUrlTexts => AwayUrls is { Count: > 0 } away ? [.. away.Select(u => u.ToString().TrimEnd('/'))] : null;
    private string? InternetUrlText => _options.InternetUrl?.ToString().TrimEnd('/');

    /// <summary>The hub's address at home, for devices that come from outside: only with TLS and the pin, or they'd hand their
    /// token to whatever has that address in another network. In a container the address found by itself is the container's.</summary>
    private HomeAddress? HomeFor(HubDoor door) =>
        door == HubDoor.Internet && Fingerprint is { } pin && PublicUrl is { } url && url.Scheme == Uri.UriSchemeHttps
        && (_options.PublicUrl is not null || !_options.InContainer)
            ? new HomeAddress { Url = url.ToString().TrimEnd('/'), Fingerprint = pin } : null;

    // -----------------------------------------------------------------------------------------------------------
    // What was refused. Never the name that was typed: it may be a password in the wrong field.

    private void RefusedLocked(HubDoor door)
    {
        _lastRefusedAt = Now;
        if (door == HubDoor.Home)
        {
            _refusedHome++;
            _log.LogWarning("Sign-in refused through {Door}", DoorName(door));
            return;
        }
        _refusedInternet++;
        HoldLocked(_refusedSignIns);
    }

    private void HoldLocked(Held held)
    {
        held.Count++;
        WriteHeldLocked(held);
    }

    /// <summary>Writes what was held back, once the last line is old enough (or <paramref name="now"/>, at the end).</summary>
    private void WriteHeldLocked(Held held, bool now = false)
    {
        if (held.Count == 0 || !now && held.WrittenAt > 0 && Now - held.WrittenAt < QuietMs) return;
        _log.LogWarning(held.Message, DoorName(HubDoor.Internet), held.Count);
        (held.Count, held.WrittenAt) = (0, Now);
    }

    private void WriteHeldLocked(bool now = false)
    {
        WriteHeldLocked(_refusedSignIns, now);
        WriteHeldLocked(_refusedTokens, now);
    }

    // -----------------------------------------------------------------------------------------------------------
    // The owner's side: the admin endpoints

    /// <exception cref="HubRequestException">There is one already, or the name or password won't do.</exception>
    public void AddAccount(string? typed, string password)
    {
        var name = PasswordHash.Name(typed);
        if (PasswordHash.Problem(name, password) is { } problem) throw Validation.Bad(problem);
        if (HasAccount) throw Exists();
        var (salt, hash) = PasswordHash.Create(password, _options.PasswordIterations);
        lock (_gate)
        {
            if (AccountLocked is not null) throw Exists();
            _store.Data.Accounts = [new AccountRecord { Id = NewId(8), Name = name, Salt = salt, Hash = hash, Iterations = _options.PasswordIterations, CreatedAt = Now, PasswordChangedAt = Now }];
            SaveOrSayLocked();
            _log.LogInformation("The hub has an account now");
        }

        static HubRequestException Exists() => new(ErrorCodes.AccountExists, "the hub has an account already; it takes one");
    }

    /// <summary>The devices signed in with it stay so: their tokens are their own.</summary>
    public void SetPassword(string typed, string password)
    {
        var name = PasswordHash.Name(typed);
        lock (_gate) FindLocked(name);
        if (PasswordHash.Problem(name, password) is { } problem) throw Validation.Bad(problem);
        var (salt, hash) = PasswordHash.Create(password, _options.PasswordIterations);
        lock (_gate)
        {
            var account = FindLocked(name);
            (account.Salt, account.Hash, account.Iterations, account.PasswordChangedAt) = (salt, hash, _options.PasswordIterations, Now);
            SaveOrSayLocked();
            _log.LogInformation("The account has a new password");
        }
    }

    /// <summary>Removes every device, also those paired by code: with one account they are all its own.</summary>
    public void LogoutAll(string typed)
    {
        lock (_gate)
        {
            FindLocked(PasswordHash.Name(typed));
            foreach (var id in _devices.Keys.ToList()) RemoveDeviceLocked(id, "signed out on the hub");
            SaveOrSayLocked();
        }
    }

    public void Unlock(string typed)
    {
        lock (_gate)
        {
            var account = FindLocked(PasswordHash.Name(typed));
            _limiter.Unlock(account.Name);
        }
    }

    /// <summary>Also removes the devices signed in with it. The library stays.</summary>
    public void RemoveAccount(string typed)
    {
        lock (_gate)
        {
            var account = FindLocked(PasswordHash.Name(typed));
            _store.Data.Accounts!.Remove(account);
            if (_store.Data.Accounts.Count == 0) _store.Data.Accounts = null;
            foreach (var id in _devices.Values.Where(d => d.AccountId == account.Id).Select(d => d.Id).ToList()) RemoveDeviceLocked(id, "the account was deleted on the hub");
            SaveOrSayLocked();
            _log.LogInformation("The account is deleted");
        }
    }

    public IReadOnlyList<AccountView> Accounts
    {
        get
        {
            lock (_gate)
                return [.. (_store.Data.Accounts ?? []).Select(a => new AccountView { Name = a.Name, CreatedAt = a.CreatedAt, Devices = _devices.Values.Count(d => d.AccountId == a.Id) })];
        }
    }

    public AdminStatus Status(long? lastBackupAt)
    {
        lock (_gate)
            return new AdminStatus
            {
                Account = AccountLocked?.Name,
                InternetUrl = InternetUrlText,
                LastBackupAt = lastBackupAt,
                LibraryBytes = _library.Bytes,
                RefusedHome = _refusedHome,
                RefusedInternet = _refusedInternet,
                LastRefusedAt = _lastRefusedAt,
                LastSignInDevice = _lastSignInDevice,
                LastSignInAt = _lastSignInAt,
            };
    }

    /// <summary>Writes everything to disk now (before a backup).</summary>
    public void SaveNow()
    {
        lock (_gate)
        {
            SaveLocked();
            SaveLibraryLocked();
        }
    }

    private AccountRecord FindLocked(string name) =>
        AccountLocked is { } account && account.Name == name ? account : throw new HubRequestException(ErrorCodes.NotFound, "no such account");

    /// <summary>The owner hears it when a change isn't on disk: it would be gone after the next start.</summary>
    private void SaveOrSayLocked()
    {
        if (!SaveLocked()) throw new HubRequestException(ErrorCodes.Internal, $"{HubStore.StateFile} couldn't be saved, so this holds only until the hub restarts. The log says why.");
    }
}
