using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Devices;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>
/// This phone on the listener's own Songless Hub (HubSession.swift): the pairing, the connection, its other devices and
/// what they play, and moving playback between them.
/// <para>The connection is up while Songless is on screen or plays. In the background without music it lets go after a few
/// seconds, so an idle phone sends nothing; coming back, or a new network, connects at once. The device token is sealed
/// with the other sign-ins; nothing talks to a hub until the listener paired one or signed in to it
/// (HubService.Server.cs).</para>
/// Everything on the UI thread; <see cref="Changed"/> is raised there.
/// </summary>
public sealed partial class HubService
{
    private const string SecretName = "hub";
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(8), LongRest = TimeSpan.FromMinutes(10);
    /// <summary>What the library still sends or fetches after <see cref="Rest"/> may take so much longer: 25 s after leaving in
    /// all. The checks don't wait that long.</summary>
    internal TimeSpan RestAfter { get; set; } = Rest;
    internal TimeSpan FinishWithin { get; set; } = TimeSpan.FromSeconds(17);

    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly SecretStore? _secrets;
    private readonly string _data;
    private readonly DispatcherTimer _publishTimer, _restTimer;
    private HubClient? _client;
    private HubCredentials? _credentials;
    private bool _visible = true, _wasPlaying, _changeQueued, _started, _finishing;
    /// <summary>What the hub said last, while no connection is up.</summary>
    private IReadOnlyList<H.DeviceView> _knownDevices = [];
    private IReadOnlyDictionary<string, H.PlaybackState> _knownStates = new Dictionary<string, H.PlaybackState>();

    public HubService(AppModel model, string data)
    {
        (_model, _player, _data) = (model, model.Player, data);
        var platform = Platform.Current;
        if (!model.IsDemo && platform.Seal is { } seal && platform.Unseal is { } unseal) _secrets = new SecretStore(Path.Combine(data, "secrets"), seal, unseal);
        _publishTimer = Once(TimeSpan.FromMilliseconds(300), () => _ = PublishAsync());
        _restTimer = Once(Rest, Rested);
        _libraryTimer = Once(TimeSpan.FromSeconds(1.5), () => _ = PushLibraryAsync(afterCatchUp: false));
        _bulkTimer = Once(OpenMusic.Core.Library.SharedRecordStore.BulkPause, () => _ = SendBulkAsync());
        _session = new SessionKeeper(_player, Path.Combine(data, "session.txt"), t => HubTracks.Key(t), song => HubTracks.FromHub(song) is { } track && Unavailable(track) is null ? track : null);
        _holdTimer = Once(TimeSpan.FromMinutes(1), RaiseChanged);
        Changed += FollowSession;
        RouteStarts();
        Party = new PartyService(model, this);
        Sync = new SyncService(model, this);
    }

    /// <summary>Guests wish for songs.</summary>
    public PartyService Party { get; }
    /// <summary>Several devices play the same song at the same time.</summary>
    public SyncService Sync { get; }

    private static DispatcherTimer Once(TimeSpan after, Action act)
    {
        var timer = new DispatcherTimer { Interval = after };
        timer.Tick += (_, _) => { timer.Stop(); act(); };
        return timer;
    }

    private static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    /// <summary>Something about the hub, its devices or what they play.</summary>
    public event Action? Changed;

    /// <summary>The party or the group changed: the same pages show them.</summary>
    internal void Tell() => RaiseChanged();

    private void RaiseChanged()
    {
        if (_changeQueued) return;
        _changeQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _changeQueued = false;
            SeeStates();
            Changed?.Invoke();
        });
    }

    // MARK: Start and connection

    /// <summary>At launch: follows the player, and connects if this phone is paired.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _wasPlaying = _player.IsPlaying;
        if (_wasPlaying) _startedUnconnected = DateTime.UtcNow;
        _player.PropertyChanged += (_, e) => PlayerChanged(e.PropertyName);
        FollowFailures();
        _model.LikeChanged += id => { if (_player.Current?.Id == id) SchedulePublish(); };
        FollowLibrary();
        Platform.Current.NetworkCame += () => Dispatcher.UIThread.Post(() =>
        {
            if (_visible) _ = WakeAsync();
            else _client?.LookForHome();
        });
        if (_model.IsDemo) return;
        _credentials = Load();
        if (_credentials is not null) Connect(_credentials);
    }

    private bool Needed => _visible || _player.IsPlaying;

    /// <summary>The app came to the screen or left it.</summary>
    public void SetVisible(bool on)
    {
        _visible = on;
        if (on && _client is { State: HubConnectionState.Stopped, StopCode: H.CloseCodes.Replaced })
        {
            // Another connection with this phone's token took over (a restored backup). Brought to the front, this one
            // takes it back.
            LetGo();
        }
        KeepUp();
        if (on) _ = WakeAsync();
    }

    /// <summary>Up while on screen or playing; otherwise let go after a moment.</summary>
    private void KeepUp()
    {
        if (_credentials is not { } credentials || !_started) return;
        if (Needed)
        {
            _restTimer.Stop();
            _finishing = false;
            if (_client is null) Connect(credentials);
        }
        else if (_client is not null && !_restTimer.IsEnabled)
        {
            // A party or a group of devices waits a while for the music to go on.
            _restTimer.Interval = Party.State is not null || Sync.IsActive ? LongRest : RestAfter;
            _restTimer.Start();
        }
    }

    /// <summary>Lets go, but not in the middle of a sync: then once that is done (<see cref="SyncEnded"/>), at the latest after
    /// <see cref="FinishWithin"/>.</summary>
    private void Rested()
    {
        if (Needed) return;
        if (!_finishing && IsUnfinished)
        {
            _finishing = true;
            _restTimer.Interval = FinishWithin;
            _restTimer.Start();
        }
        else LetGo();
    }

    /// <summary>A phone that slept can have a dead connection nobody noticed: asks, and connects anew at once.</summary>
    private async Task WakeAsync()
    {
        if (_client is not { State: not HubConnectionState.Stopped } client) return;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await client.EnsureConnectedAsync(TimeSpan.FromSeconds(3), limit.Token);
            // Through the internet it only syncs: at home again, it connects there.
            client.LookForHome();
        }
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException)
        {
            // It goes on trying by itself.
        }
    }

    /// <summary>Ends the connection for now. The devices stay known; the pairing too.</summary>
    private void LetGo()
    {
        if (_client is not { } client) return;
        if (client.Devices.Count > 0) (_knownDevices, _knownStates) = (client.Devices, new Dictionary<string, H.PlaybackState>());
        _client = null;
        _restTimer.Stop();
        _finishing = false;
        Starts.Forget();
        _library?.Close();
        _library = null;
        _libraryTimer.Stop();
        _publishTimer.Stop();
        Party.Detach();
        Sync.Detach();
        // Last: what waited goes on at once, and finds no connection.
        var ended = _letGo;
        _letGo = new CancellationTokenSource();
        ended.Cancel();
        End(client);
        RaiseChanged();
    }

    private static async void End(HubClient client)
    {
        try { await client.DisposeAsync(); } catch (Exception e) { Log.Error("hub: disconnect", e); }
    }

    private H.DeviceInfo ThisDevice(string? name = null) => new()
    {
        InstallId = InstallId,
        Name = Shortened(name is { Length: > 0 } ? name : Platform.Current.DeviceName),
        Kind = H.DeviceKinds.Android,
        Model = Platform.Current.DeviceName,
        AppVersion = Platform.Current.Version,
        Commands = [.. H.CommandKinds.Announced, .. DownloadedSong is null ? Array.Empty<string>() : [H.SongFiles.Gives, H.SongPack.Gives]],
    };

    /// <summary>What a pairing offers as this phone's name.</summary>
    public static string DefaultName => Shortened(Platform.Current.DeviceName);

    private static string Shortened(string name) => name.Length > 64 ? name[..64] : name;

    private void Connect(HubCredentials credentials)
    {
        // The hub keeps the name; hello only tells it what this device is.
        var client = new HubClient(credentials, new HubClientOptions
        {
            Device = ThisDevice(),
            CommandHandler = HandleCommandAsync,
            SongHandler = DownloadedSong is null ? null : GiveSongAsync,
            // The hub's address changed: it is looked for by its id.
            Locate = credentials.HubUrl.IsLoopback ? null : (wanted, stop) => HubDiscovery.FindAsync(wanted, TimeSpan.FromSeconds(3), stop),
        });
        // Only while this is the connection: an old one says nothing any more. In the order the hub sent it all.
        void On(Action act) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_client, client)) act(); });
        client.AddressChanged += changed => On(() =>
        {
            _credentials = changed;
            Save(changed);
            RaiseChanged();
        });
        client.ConnectionStateChanged += state =>
        {
            Log.Info($"hub: {state.ToString().ToLowerInvariant()}");
            On(() =>
            {
                if (state != HubConnectionState.Connected) _caughtUp = false;
                RaiseChanged();
            });
        };
        var library = _library = OpenLibrary(credentials);
        client.Welcomed += welcome => On(() =>
        {
            _published = null;
            (IsLibraryOnly, IsOutside) = (welcome.Access == H.HubAccess.Library, welcome.Internet == true);
            _ = PublishAsync();
            TakeOver();
            _ = CatchUpAsync(client, library);
            // From the internet there is no party, and mostly no playing in sync either: this phone goes on alone.
            if (IsOutside && !client.HasParty) Party.Away();
            else Party.Connected();
            if (IsOutside && !client.HasSync) Sync.Away();
            else Sync.Connected();
            RaiseChanged();
        });
        client.LibraryChanged += change => On(() => LibraryChanged(client, library, change));
        client.DeviceUpdated += _ => On(RaiseChanged);
        client.DeviceRemoved += _ => On(RaiseChanged);
        client.PlaybackChanged += (_, _) => On(RaiseChanged);
        client.ActiveDeviceChanged += _ => On(RaiseChanged);
        client.Revoked += _ => On(Revoked);
        client.Diagnostic += message => Log.Info($"hub: {message}");
        _client = client;
        Party.Attach(client);
        Sync.Attach(client);
        client.Start();
        RaiseChanged();
    }

    // MARK: Pairing

    public bool IsPaired => _credentials is not null || IsPretending;
    public HubConnectionState State => IsPretending ? HubConnectionState.Connected : _client?.State ?? HubConnectionState.Disconnected;
    public bool IsConnected => State == HubConnectionState.Connected;
    /// <summary>Another device uses this phone's pairing.</summary>
    public bool IsReplaced => _client is { State: HubConnectionState.Stopped, StopCode: H.CloseCodes.Replaced };
    public string? DeviceId => IsPretending ? PretendedId : _credentials?.DeviceId;
    public string? Fingerprint => _credentials?.Fingerprint;
    public Uri? Address => _client?.Address ?? _credentials?.FoundUrl ?? _credentials?.HubUrl;
    /// <summary>Where the hub answers away from home over Tailscale, when it said so.</summary>
    public Uri? AwayAddress => _credentials?.AwayUrl;
    /// <summary>Why the hub let this phone go, for Settings.</summary>
    public string? EndedReason { get; private set; }

    public string HubName => _client?.Hub?.Name is { Length: > 0 } now ? now : _credentials?.HubName is { Length: > 0 } then ? then : "Songless Hub";

    /// <summary>What a pairing begins with: what answers at an address, and the pin of its certificate when that is the
    /// hub's own, to compare by eye.</summary>
    public sealed record Found(Uri Url, string Name, string? Pin);

    /// <summary>A typed address: with or without https, with or without the port.</summary>
    public static async Task<Found> ProbeAsync(string typed, CancellationToken stop = default)
    {
        Exception? first = null;
        foreach (var url in Addresses(typed))
        {
            try { return await ProbeAsync(url, stop); }
            catch (Exception e) when (e is HttpRequestException or System.Net.Sockets.SocketException or IOException or HubException or JsonException
                || e is OperationCanceledException && !stop.IsCancellationRequested) { first ??= e; }
        }
        throw first ?? new FormatException(L.T("This isn't an address."));
    }

    /// <summary>The hubs of this network, again and again until <paramref name="stop"/>: every look lasts three seconds.</summary>
    public static async Task BrowseAsync(Action<IReadOnlyList<DiscoveredHub>> found, CancellationToken stop)
    {
        var known = new List<DiscoveredHub>();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                foreach (var hub in await Task.Run(() => HubDiscovery.BrowseAsync(TimeSpan.FromSeconds(3), stop), stop))
                {
                    known.RemoveAll(k => (k.HubId ?? k.InstanceName) == (hub.HubId ?? hub.InstanceName));
                    known.Add(hub);
                }
                found([.. known.OrderBy(h => h.InstanceName, StringComparer.CurrentCultureIgnoreCase)]);
                await Task.Delay(TimeSpan.FromSeconds(2), stop);
            }
            catch (Exception e) when (e is OperationCanceledException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException)
            {
                // Without a network there is nothing to find; a typed address still works.
                if (stop.IsCancellationRequested) return;
                found([.. known]);
                try { await Task.Delay(TimeSpan.FromSeconds(3), stop); } catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>What to try for "192.168.1.5", "hub.local:7843" or "https://hub.example.org", in order (HubAddress.candidates):
    /// without a scheme an address at home is asked over https, then http, on the hub's port; any other only over https.</summary>
    internal static IReadOnlyList<Uri> Addresses(string typed)
    {
        typed = typed.Trim().TrimEnd('/');
        var told = typed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || typed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(told ? typed : "https://" + typed, UriKind.Absolute, out var url) || url.Host.Length == 0) return [];
        var local = LocalNetwork.IsLocal(url);
        var hasPort = Regex.IsMatch(url.OriginalString, @"^https?://[^/]*:\d+(/|$)", RegexOptions.IgnoreCase);
        Uri With(string scheme) => new UriBuilder(url) { Scheme = scheme, Port = hasPort ? url.Port : local ? H.HubProtocol.DefaultPort : -1 }.Uri;
        if (told)
        {
            Refuse(url);
            return [With(url.Scheme)];
        }
        return local ? [With("https"), With("http")] : [With("https")];
    }

    public static async Task<Found> ProbeAsync(Uri url, CancellationToken stop = default)
    {
        Refuse(url);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        string? pin = null;
        H.HubInfoResponse info;
        if (url.Scheme == Uri.UriSchemeHttps)
        {
            // A certificate the phone trusts needs no comparing; the hub's own is pinned.
            try { info = await Task.Run(() => HubPairing.GetInfoAsync(url, null, limit.Token), limit.Token); }
            catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException || e.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                pin = await Task.Run(() => HubPairing.FetchPinAsync(url, limit.Token), limit.Token);
                info = await Task.Run(() => HubPairing.GetInfoAsync(url, pin, limit.Token), limit.Token);
            }
        }
        else info = await Task.Run(() => HubPairing.GetInfoAsync(url, null, limit.Token), limit.Token);
        return new Found(url, info.Name is { Length: > 0 } name ? name : "Songless Hub", pin);
    }

    private const string InsecureAddress = "insecureAddress";

    private static void Refuse(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps && !LocalNetwork.IsLocal(url)) throw new HubException(InsecureAddress, "");
    }

    /// <summary>Pairs, once the listener confirmed it, and connects. Nothing of the library is shared without
    /// <paramref name="shareLibrary"/>, the listener's answer.</summary>
    public async Task PairAsync(Uri url, string code, string? pin, string name, bool shareLibrary, CancellationToken stop = default)
    {
        Refuse(url);
        var device = ThisDevice(name.Trim());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var credentials = await Task.Run(() => HubPairing.PairAsync(url, code, device, pin, limit.Token), limit.Token);
        Log.Info($"hub: paired, library {(shareLibrary ? "shared" : "not shared")}");
        Use(credentials, shareLibrary);
    }

    /// <summary>From now on this hub, in place of the one before.</summary>
    private void Use(HubCredentials credentials, bool shareLibrary)
    {
        _model.Settings.HubShareLibrary[credentials.HubId] = shareLibrary;
        _model.Settings.Save();
        LetGo();
        (_knownDevices, _knownStates) = ([], new Dictionary<string, H.PlaybackState>());
        (_credentials, EndedReason, WasSignedIn, SelectedRemote, IsLibraryOnly, IsOutside) = (credentials, null, false, null, false, false);
        // Without a key store the pairing lasts as long as the app runs, like the sign-ins.
        Save(credentials);
        Connect(credentials);
        // The listener may have left the app meanwhile.
        KeepUp();
    }

    private void Save(HubCredentials? credentials)
    {
        if (_secrets is null) return;
        if (!_secrets.Write(SecretName, credentials is null ? null : JsonSerializer.SerializeToUtf8Bytes(credentials, DevicesJson.Default.HubCredentials)) && credentials is not null)
            _model.Show(L.T("The pairing couldn't be saved on this phone."), "exclamationmark.triangle");
    }

    private HubCredentials? Load()
    {
        try { return _secrets?.Read(SecretName) is { Length: > 0 } bytes ? JsonSerializer.Deserialize(bytes, DevicesJson.Default.HubCredentials) : null; }
        catch (JsonException e)
        {
            Log.Error("hub: the saved pairing", e);
            return null;
        }
    }

    /// <summary>Forgets the hub here; with <paramref name="removeFromHub"/> asks it to forget this phone first.</summary>
    public async Task ForgetAsync(bool removeFromHub)
    {
        if (IsSwitching) return;
        IsSwitching = true;
        try
        {
            if (removeFromHub && _client is { State: HubConnectionState.Connected } client)
            {
                try { await client.RemoveDeviceAsync(client.DeviceId).WaitAsync(TimeSpan.FromSeconds(8)); }
                catch (Exception e) when (e is HubException or TimeoutException or OperationCanceledException) { Log.Error("hub: leave", e); }
            }
            Unpair();
        }
        finally { IsSwitching = false; }
    }

    private void Unpair()
    {
        LetGo();
        (_credentials, SelectedRemote, _knownDevices, _knownStates) = (null, null, [], new Dictionary<string, H.PlaybackState>());
        (IsLibraryOnly, IsOutside) = (false, false);
        Save(null);
        RaiseChanged();
    }

    private void Revoked()
    {
        // Its own "remove me" comes back this way too, and so does the token a new sign-in replaced.
        if (_credentials is null || IsSwitching) return;
        var name = HubName;
        WasSignedIn = IsSignedIn;
        Unpair();
        if (WasSignedIn)
        {
            EndedReason = L.T("Your server signed this device out. Sign in again to keep syncing.");
            _model.Show(EndedReason, "exclamationmark.triangle");
            return;
        }
        EndedReason = L.F("%@ removed this phone. Pair again to use it.", name);
        _model.Show(L.F("Removed from %@", name), "hifispeaker.2");
    }

    /// <summary>A <c>songless://pair</c> link was opened. It can come from anywhere, so it never pairs by itself: Settings
    /// shows where it leads, and the listener decides.</summary>
    public bool Open(string link)
    {
        if (ParseLink(link) is not { } pairing) return false;
        _model.AskToPair(pairing);
        return true;
    }

    public static H.PairingUri? ParseLink(string text)
    {
        text = text.Trim();
        if (text.StartsWith("openmusic://pair", StringComparison.OrdinalIgnoreCase)) text = "songless" + text["openmusic".Length..];
        return H.PairingUri.TryParse(text, out var link) ? link : null;
    }

    // MARK: Devices

    public IReadOnlyList<H.DeviceView> Devices => _pretended?.Devices ?? (_client is { } c && c.Devices is { Count: > 0 } now ? now : _knownDevices);

    /// <summary>The other devices, online ones first.</summary>
    public IReadOnlyList<H.DeviceView> OtherDevices => [.. Devices.Where(d => d.Id != DeviceId).OrderBy(d => IsOnline(d) ? 0 : 1).ThenBy(d => d.PairedAt)];
    public H.DeviceView? Me => Devices.FirstOrDefault(d => d.Id == DeviceId);
    public bool IsOnline(H.DeviceView device) => device.Online && IsConnected;
    public string? ActiveDeviceId => _pretended is { } p ? p.Active : _client?.ActiveDeviceId;

    public H.PlaybackState? StateOf(string id) => _pretended is { } p ? p.States.GetValueOrDefault(id)
        : _client is { } c && c.States.TryGetValue(id, out var state) ? state : _knownStates.GetValueOrDefault(id);

    public string NameOf(string id) => Devices.FirstOrDefault(d => d.Id == id)?.Name ?? L.T("The other device");

    public double LivePosition(H.PlaybackState state) =>
        (_client?.LivePositionMs(state) ?? state.LivePositionMs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) / 1000.0;

    public async void Rename(string id, string name)
    {
        if (name.Trim() is not { Length: > 0 } wanted || _client is not { } client) return;
        try { await client.RenameDeviceAsync(id, Shortened(wanted)); } catch (Exception e) { Report(e, id); }
    }

    public async void Remove(string id)
    {
        if (_client is not { } client) return;
        try { await client.RemoveDeviceAsync(id); } catch (Exception e) { Report(e, id); }
    }

    /// <summary>A one-time code, its link, and when it runs out on this phone's clock.</summary>
    public async Task<(string Code, string Link, DateTime Ends)> InviteAsync()
    {
        if (_client is not { } client) throw new HubException(HubException.Disconnected, "");
        var made = await client.CreatePairingCodeAsync();
        var ends = DateTime.UtcNow.AddMilliseconds(made.ExpiresAt - client.ServerNow);
        if (made.Uri is { Length: > 0 } link) return (made.Code, link, ends);
        var url = Uri.TryCreate(made.HubUrl, UriKind.Absolute, out var told) ? told : client.Address;
        return (made.Code, new H.PairingUri(url, made.Code, made.Fingerprint ?? Fingerprint, HubName).ToString(), ends);
    }

    // MARK: Telling

    public void Report(Exception error, string? device = null)
    {
        if (error is OperationCanceledException) return;
        Log.Info($"hub: {error.GetType().Name}{(error is HubException h ? $" {h.Code} {h.Reason}" : "")}");
        _model.Show(Explain(error, device is null ? null : NameOf(device)), "exclamationmark.triangle.fill");
    }

    /// <summary>What went wrong, for the listener (HubSession.message).</summary>
    public static string Explain(Exception e, string? device = null)
    {
        var name = string.IsNullOrEmpty(device) ? L.T("The other device") : device;
        if (e is OperationCanceledException or TimeoutException or HttpRequestException or System.Net.Sockets.SocketException or IOException)
            return e is HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException } or HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                ? L.T("This hub isn't the one this phone was paired with. If you set the hub up again, pair again.")
                : L.T("No hub answers at this address.");
        if (e is JsonException) return L.T("No hub answers at this address.");
        if (e is not HubException error) return L.T(e.Message);
        return error.Code switch
        {
            H.ErrorCodes.TargetOffline => L.F("%@ is offline.", name),
            H.ErrorCodes.Timeout => L.F("%@ didn't answer.", name),
            H.ErrorCodes.CommandFailed => error.Reason switch
            {
                H.CommandFailureReasons.NothingToPlay => L.F("%@ has nothing to play.", name),
                H.CommandFailureReasons.Unsupported => L.F("%@ can't do that.", name),
                H.CommandFailureReasons.NotInQueue => L.F("That song isn't in the queue on %@ any more.", name),
                H.CommandFailureReasons.ProviderUnavailable => L.F("%@ can't play songs of that service.", name),
                _ => L.F("%@ couldn't play it.", name),
            },
            HubException.Disconnected => L.T("Not connected to your hub."),
            InsecureAddress => L.T("Outside your local network the hub needs https."),
            H.ErrorCodes.InvalidCredentials => L.T("Wrong username or password."),
            HubSignIn.Unreachable or HubSignIn.BadAddress => L.T("No Songless Server answers at this address."),
            HubSignIn.UntrustedCertificate => L.T("This address has no valid certificate. Your password wasn't sent."),
            HubSignIn.NoAccount => L.T("This server has no account yet. Create one on the server first."),
            HubSignIn.Unsupported => L.T("This hub can't do it yet. Update it to the latest version."),
            H.ErrorCodes.LibraryOnly or H.ErrorCodes.HomeOnly => L.T("Away from home, your server only syncs. At home you can play on your other devices again."),
            H.ErrorCodes.InvalidCode => L.T("That code is wrong or has expired."),
            H.ErrorCodes.RateLimited => L.T("Too many tries. Wait a moment and try again."),
            H.ErrorCodes.TooManyDevices => L.T("The hub has as many devices as it takes. Remove one first."),
            H.ErrorCodes.NothingPlaying => L.T("Nothing is playing there."),
            H.ErrorCodes.NotFound => L.T("The hub doesn't know that device any more."),
            _ => L.T("The hub couldn't do that."),
        };
    }
}

[JsonSerializable(typeof(HubCredentials))]
internal sealed partial class DevicesJson : JsonSerializerContext;
