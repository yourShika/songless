using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Devices;
using Songless.Mobile.Pages;
using H = Songless.Hub.Protocol;

/// <summary>The hub's screens with a made-up hub: three devices, a party and playing in sync.</summary>
static class HubShots
{
    public static void Run(AppModel model, Shell shell, IReadOnlyList<Track> songs, Action<string, double, Action> take, Action<double> wait)
    {
        void Close() { shell.CloseOverlays(); wait(0.5); }
        void Page(string name, Func<SettingsSheet> sheet) { take(name, 1.2, () => model.ShowSheet(sheet())); Close(); }

        Page("hub-none", () => new SettingsSheet().ToHub());
        Page("hub-pair", () => SettingsSheet.Pairing(null));
        Page("hub-pair-link", () => SettingsSheet.Pairing(H.PairingUri.TryParse("songless://pair?hub=https%3A%2F%2F192.168.1.20%3A7843&code=12345678&fp=" + Uri.EscapeDataString(Convert.ToBase64String(new byte[32])) + "&name=Living%20Room", out var link) ? link : null));

        SettingsSheet SignIn(Action<SettingsSheet.SignInForm>? change = null)
        {
            var form = new SettingsSheet.SignInForm();
            if (change is not null) (form.Address, form.Name, form.Password) = ("songless.example.org", "someone", "made up");
            change?.Invoke(form);
            return new SettingsSheet().ToServer(form);
        }
        Page("server-none", () => SignIn());
        Page("server-busy", () => SignIn(f => f.Busy = true));
        Page("server-wrong", () => SignIn(f => (f.Password, f.Failure) = ("", HubService.ExplainSignIn(new Songless.Hub.Client.HubException(H.ErrorCodes.InvalidCredentials, "made up")))));
        Page("server-fingerprint", () => SignIn(f => (f.Address, f.Place) = ("192.168.1.20", new(new Uri("https://192.168.1.20:7843"), Convert.ToBase64String(new byte[32]), "Songless Server"))));

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        H.DeviceView Device(string id, string name, string kind, bool online = true) => new() { Id = id, Name = name, Kind = kind, Online = online, Commands = [.. H.CommandKinds.Announced] };
        var tracks = songs.Select(HubTracks.ToHub).ToList();
        var playing = new H.PlaybackState { Track = tracks[1], PositionMs = 61_000, PositionAt = now, IsPlaying = true, Rate = 1, Volume = 0.6, Shuffle = true, Repeat = "all", Liked = true, Queue = new H.QueueSnapshot { Tracks = [.. tracks.Skip(1).Take(8)], Index = 0, Start = 1, Total = 24 } };
        var paused = new H.PlaybackState { Track = tracks[3], PositionMs = 20_000, PositionAt = now, Repeat = "off" };
        H.DeviceView[] devices = [Device("me", "My Phone", H.DeviceKinds.Android), Device("pc", "Study PC", H.DeviceKinds.Pc), Device("mac", "Laptop", H.DeviceKinds.Mac), Device("old", "Old Phone", H.DeviceKinds.IPhone, online: false)];
        KeyValuePair<string, H.PlaybackState>[] states = [new("pc", playing), new("mac", paused)];
        model.Player.Pause();
        model.Hub.Pretend("me", devices, states, "pc");
        wait(0.4);
        Page("hub", () => new SettingsSheet().ToHub());
        Page("hub-devices", SettingsSheet.Devices);
        Page("server-replaces", () => SignIn(_ => { }));
        void Signed(bool syncsOnly, double hoursAgo = 0.1) => model.Hub.Pretend("me", [.. devices.SkipLast(1), devices[^1] with { Syncing = true }], syncsOnly ? [] : states, syncsOnly ? null : "pc",
            account: "someone", host: "songless.example.org", synced: DateTimeOffset.UtcNow.AddHours(-hoursAgo), syncsOnly: syncsOnly);
        Signed(syncsOnly: false);
        wait(0.4);
        Page("server-hub", () => new SettingsSheet().ToHub());
        Page("server-signed-in", () => SignIn());
        Page("server-devices", SettingsSheet.Devices);
        Signed(syncsOnly: true, hoursAgo: 30);
        wait(0.4);
        Page("server-away-hub", () => new SettingsSheet().ToHub());
        Page("server-away", () => SignIn());
        Page("server-away-devices", SettingsSheet.Devices);
        model.Hub.Pretend("me", devices, states, "pc");
        wait(0.4);
        Page("hub-invite", () => SettingsSheet.Inviting(("12345678", "songless://pair?hub=https%3A%2F%2F192.168.1.20%3A7843&code=12345678&name=Living%20Room", DateTime.UtcNow.AddMinutes(9))));

        // The music on the PC, seen from here.
        take("hub-banner", 1.2, () => { model.Tab = AppTab.Home; });
        foreach (var mode in Enum.GetValues<Songless.Mobile.PlayerViews.PlayerMode>())
            take("hub-remote-" + mode.ToString().ToLowerInvariant(), 1.4, () => shell.NowPlaying.ShowAtOnce(mode));
        shell.NowPlaying.Show(false); wait(1.2);

        // A list started here plays there, and this phone stays as it is. Paused from here, it says so.
        model.Player.Pause();
        var before = model.Player.Current?.Id;
        model.Play([.. songs.Skip(2).Take(4)], new PlaybackContext(PlaybackContextKind.Library, "Shots"), 1);
        wait(0.5);
        if (model.Hub.Remote is not { Device.Id: "pc", Plays: true } there || there.Track.Id != tracks[3].Id || model.Player.IsPlaying || model.Player.Current?.Id != before)
            throw new InvalidOperationException("hub: the list didn't start on the device that plays");
        model.Hub.Send(H.CommandKinds.Pause);
        take("hub-banner-paused", 1.2, () => { });
        take("hub-remote-paused", 1.4, () => shell.NowPlaying.ShowAtOnce(Songless.Mobile.PlayerViews.PlayerMode.Artwork));
        shell.NowPlaying.Show(false); wait(1.2);
        // Paused there, the phone plays by itself.
        if (model.Hub.PlaysThere) throw new InvalidOperationException("hub: a paused device took a start");
        model.Hub.Pretend("me", devices, [new("mac", paused with { Offered = true })], null);
        take("hub-offer", 1.2, () => { });

        H.PartyWish Wish(int i, string guest, string status, int votes = 1) => new() { Id = "w" + i, Guest = guest, GuestId = guest, Track = tracks[i], Status = status, Votes = votes, At = i };
        var party = new H.PartyState
        {
            Url = "http://192.168.1.20:7850/p#made-up", OtherUrls = ["http://10.0.0.5:7850/p#made-up"], EndsAt = now + 6 * 3_600_000,
            Guests = [new() { Id = "a", Name = "Anna", Here = true, Open = 2 }, new() { Id = "b", Name = "Ben", Here = true, Open = 1 }, new() { Id = "c", Name = "Cleo", Blocked = true }],
            Wishes = [Wish(4, "Anna", H.PartyWishStatus.Waiting), Wish(5, "Ben", H.PartyWishStatus.Queued, 3), Wish(6, "Anna", H.PartyWishStatus.Queued)],
        };
        var group = new H.SyncState
        {
            Id = "s", Phase = H.SyncPhases.Playing, Track = tracks[1], Lead = "me",
            Members = [new() { DeviceId = "me", Status = H.SyncMemberStatus.Ready }, new() { DeviceId = "pc", Status = H.SyncMemberStatus.Cannot, Reason = H.SyncReasons.Service }],
        };
        model.Hub.Pretend("me", devices, states, "pc", party, group);
        wait(0.6);
        Page("hub-party", () => new SettingsSheet().ToParty());
        Page("hub-sync", () => new SettingsSheet().ToSync());
        take("hub-queue", 1.2, () => shell.NowPlaying.ShowAtOnce(Songless.Mobile.PlayerViews.PlayerMode.Queue));
        shell.NowPlaying.Show(false); wait(0.8);
    }
}
