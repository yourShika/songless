using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Hub.Client;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Devices;
using Songless.Mobile.Pages;
using Songless.Mobile.Views;
using System.Net;
using H = Songless.Hub.Protocol;

/// <summary>Signing in to the listener's own server, what the phone keeps of it and how it leaves, against
/// <see cref="FakeServer"/> on loopback.</summary>
internal static class ServerChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell) =>
    [
        ("server-sign-in", () => Guarded(model, shell, () => SignIn(model, shell, Pump))),
        ("server-wrong-password", () => Guarded(model, shell, () => WrongPassword(model, shell, Pump))),
        ("server-fingerprint", () => Guarded(model, shell, () => OwnCertificate(model, shell, Pump))),
        ("server-page-left", () => Guarded(model, shell, () => PageLeft(model, shell, Pump))),
        ("server-page-left-late", () => Guarded(model, shell, () => PageLeftLate(model, shell, Pump))),
        ("server-disconnect-waits", () => Guarded(model, shell, () => DisconnectWaits(model, shell, Pump))),
        ("server-again", () => Guarded(model, shell, () => Again(model, Pump))),
        ("server-again-fails", () => Guarded(model, shell, () => AgainFails(model, Pump))),
        ("server-moves-mid-sync", () => Guarded(model, shell, () => MovesMidSync(model, Pump))),
        ("server-moves-mid-catch-up", () => Guarded(model, shell, () => MovesMidCatchUp(model, Pump))),
        ("server-sign-out", () => Guarded(model, shell, () => SignOut(model, Pump))),
        ("server-signed-out-there", () => Guarded(model, shell, () => SignedOutThere(model, shell, Pump))),
        ("server-last-synced", () => Guarded(model, shell, () => LastSynced(model, Pump))),
        ("server-leaves-after-sync", () => Guarded(model, shell, () => LeavesAfterSync(model, Pump))),
        ("server-leaves-in-time", () => Guarded(model, shell, () => LeavesInTime(model, Pump))),
        ("server-full", () => Guarded(model, shell, () => FullLibrary(model, Pump))),
        ("server-away", () => Guarded(model, shell, () => Away(model, shell, Pump))),
        ("server-texts", Texts),
    ];

    /// <summary>The dispatcher's own loop: the service's timers run there, and hardly otherwise.</summary>
    private static void Pump(double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            using var over = new CancellationTokenSource(TimeSpan.FromMilliseconds(15));
            Dispatcher.UIThread.MainLoop(over.Token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static string? Guarded(AppModel model, Shell shell, Func<string?> check)
    {
        var hub = model.Hub;
        var (rest, finish) = (hub.RestAfter, hub.FinishWithin);
        var mixes = model.Mixes.All.Select(m => m.Id).ToHashSet();
        var language = L.Current;
        // The checks find things by what they say.
        L.Apply("en");
        try
        {
            model.Player.Pause();
            // The check before may have left something to pretend.
            hub.StopPretending();
            return check();
        }
        finally
        {
            shell.CloseOverlays();
            hub.SetVisible(true);
            (hub.RestAfter, hub.FinishWithin) = (rest, finish);
            var gone = hub.ForgetAsync(removeFromHub: false);
            Until(Pump, () => gone.IsCompleted);
            foreach (var mix in model.Mixes.All.Where(m => !mixes.Contains(m.Id)).ToList()) model.Mixes.Delete(mix.Id);
            Pump(0.5);
            L.Apply(language);
        }
    }

    private static bool Until(Action<double> pump, Func<bool> done, double seconds = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            if (DateTime.UtcNow > end) return false;
            pump(0.05);
        }
        return true;
    }

    private static T? Find<T>(Shell shell, string name) where T : Control =>
        shell.GetVisualDescendants().OfType<T>().LastOrDefault(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);

    private static bool Shows(Shell shell, string text) => shell.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == text);

    private static bool Tap(Shell shell, string name)
    {
        if (Find<RowPress>(shell, name) is not { IsEnabled: true, OnTap: { } tap }) return false;
        tap();
        return true;
    }

    private static void Fill(Shell shell, Action<double> pump, string address, string password)
    {
        Find<Field>(shell, "Address")!.Text = address;
        Find<Field>(shell, "Username")!.Text = " Someone ";
        Find<Field>(shell, "Password")!.Text = password;
        // A field tells of a change a moment later.
        pump(0.1);
    }

    private static SettingsSheet.SignInForm Open(AppModel model, Action<double> pump)
    {
        var form = new SettingsSheet.SignInForm();
        model.ShowSheet(new SettingsSheet().ToServer(form));
        pump(1);
        return form;
    }

    /// <summary>Signs in without the page.</summary>
    private static string? Enter(AppModel model, FakeServer server, Action<double> pump)
    {
        var signing = model.Hub.SignInAsync(new HubSignIn.Place(server.Url, null, null), FakeServer.Name, FakeServer.Password);
        if (!Until(pump, () => signing.IsCompleted)) return "the sign-in doesn't end";
        if (signing.Exception is { } e) return e.InnerException!.Message;
        return Until(pump, () => model.Hub.IsConnected && model.Hub.LastSynced is not null) ? null : $"it isn't synced: {model.Hub.State}";
    }

    private static string? SignIn(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-in");
        var mix = model.Mixes.Create("Check Mix", []);
        var form = Open(model, pump);
        if (Find<RowPress>(shell, "Sign In") is not { IsEnabled: false }) return "nothing is typed, and it can sign in";
        if (Find<Field>(shell, "Password") is not { PasswordChar: not default(char) }) return "the password can be read";
        Fill(shell, pump, server.Url.ToString(), FakeServer.Password);
        if (!Tap(shell, "Sign In")) return "there is no way to sign in";
        if (!Until(pump, () => model.Hub.IsConnected && model.Hub.LastSynced is not null)) return $"it isn't signed in: {form.Failure ?? model.Hub.State.ToString()}";
        pump(0.6);
        var hub = model.Hub;
        if (server.Logins is not [{ Name: FakeServer.Name, Device.InstallId: { Length: >= 16 } id }]) return "the server didn't get one sign-in of this installation";
        if (server.Hellos is not [{ } device] || device.InstallId != id || model.Settings.HubInstallId != id) return "the connection is another installation's";
        if (!hub.IsSignedIn || hub.Account != FakeServer.Name || hub.IsLibraryOnly) return "it doesn't know that it is signed in";
        if (!hub.SharesLibrary || !model.Settings.HubShareLibrary.GetValueOrDefault(server.HubId)) return "the library isn't shared";
        if (!server.Records.Any(r => r.Id == SharedRecords.MixId(mix.Id))) return "the playlist isn't on the server";
        if (form.Password.Length > 0) return "the password is still there";
        if (!Shows(shell, "Last Synced") || !Shows(shell, FakeServer.Name) || !Shows(shell, "Sign Out") || Find<Field>(shell, "Password") is not null) return "the page doesn't show how it stands";
        shell.CloseOverlays(); pump(0.6);
        model.ShowSheet(new SettingsSheet().ToHub());
        pump(1);
        if (Find<RowPress>(shell, "Songless Server") is null) return "the server isn't on top of the hub's page";
        return Shows(shell, "Disconnect from Hub") ? "signed in, and it still offers to disconnect" : null;
    }

    private static string? WrongPassword(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-wrong");
        using var before = new FakeServer("check-before");
        if (Enter(model, before, pump) is { } problem) return problem;
        var device = model.Hub.HubName;
        // Signed in the page has no form: this is the same step from the other hub's side.
        var signing = model.Hub.SignInAsync(new HubSignIn.Place(server.Url, null, null), FakeServer.Name, "not it");
        Until(pump, () => signing.IsCompleted);
        if (signing.Exception?.InnerException is not HubException { Code: H.ErrorCodes.InvalidCredentials }) return "a wrong password went through";
        if (!model.Hub.IsConnected || model.Hub.HubName != device || !before.IsConnected) return "the hub before is gone";
        var gone = model.Hub.ForgetAsync(removeFromHub: true);
        Until(pump, () => gone.IsCompleted);

        var form = Open(model, pump);
        Fill(shell, pump, server.Url.ToString(), "not it");
        if (!Tap(shell, "Sign In")) return "there is no way to sign in";
        if (!Until(pump, () => !form.Busy)) return "it doesn't end";
        pump(0.3);
        if (!Shows(shell, "Wrong username or password.")) return $"it doesn't say what is wrong: {form.Failure}";
        if (Find<Field>(shell, "Password") is not { Text: null or "" }) return "the wrong password is still there";
        if (Find<Field>(shell, "Address")?.Text != server.Url.ToString()) return "the address is gone";
        server.Refuses = (HttpStatusCode.TooManyRequests, new H.ErrorData { Code = H.ErrorCodes.RateLimited, RetryAfterMs = 60_000 });
        Fill(shell, pump, server.Url.ToString(), "nor this");
        if (!Tap(shell, "Sign In") || !Until(pump, () => !form.Busy)) return "it can't be tried again";
        pump(0.3);
        return Shows(shell, "Too many wrong tries. Try again in a few minutes.") ? null : $"it doesn't say to wait: {form.Failure}";
    }

    private static string? OwnCertificate(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-pin", tls: true);
        var form = Open(model, pump);
        Fill(shell, pump, server.Url.ToString(), FakeServer.Password);
        if (!Tap(shell, "Sign In")) return "there is no way to sign in";
        if (!Until(pump, () => !form.Busy)) return "it doesn't end";
        pump(0.4);
        if (server.Logins.Count > 0) return "the password went out before the fingerprint was compared";
        if (form.Place?.Pin is not { } pin || Find<RowPress>(shell, "Sign In") is not null || Find<RowPress>(shell, "Fingerprint Matches, Sign In") is null) return $"it doesn't show the fingerprint: {form.Failure}";
        Find<Field>(shell, "Password")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        pump(1);
        if (server.Logins.Count > 0) return "Enter in the field confirms the fingerprint";
        // Another address, another certificate.
        Find<Field>(shell, "Address")!.Text = "https://127.0.0.1:1";
        pump(0.2);
        if (form.Place is not null || Find<RowPress>(shell, "Sign In") is null) return "the fingerprint stays for another address";
        Find<Field>(shell, "Address")!.Text = server.Url.ToString();
        pump(0.2);
        if (!Tap(shell, "Sign In") || !Until(pump, () => !form.Busy)) return "it can't be asked again";
        pump(0.4);
        if (!Tap(shell, "Fingerprint Matches, Sign In")) return "it can't be confirmed";
        if (!Until(pump, () => model.Hub.IsConnected)) return $"it isn't signed in: {form.Failure}";
        return model.Hub.Fingerprint == pin ? null : "it keeps another fingerprint";
    }

    private static string? PageLeft(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-left");
        var form = Open(model, pump);
        Fill(shell, pump, server.Url.ToString(), FakeServer.Password);
        if (!Tap(shell, "Sign In")) return "there is no way to sign in";
        // At once: the server is still being looked for.
        form.Stop.Cancel();
        if (!Until(pump, () => !form.Busy)) return "it doesn't end";
        pump(1);
        return server.Logins.Count > 0 || model.Hub.IsPaired ? "the password went out after the page was left" : null;
    }

    /// <summary>Left when the password is on its way: the page shows that when it is opened again, and how it ended is said
    /// wherever the listener is.</summary>
    private static string? PageLeftLate(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-late") { RefusalTakes = TimeSpan.FromSeconds(4) };
        string? said = null;
        void Hear(Toast toast) => said = toast.Text;
        model.ToastShown += Hear;
        try
        {
            var form = Open(model, pump);
            Fill(shell, pump, server.Url.ToString(), "not it");
            if (!Tap(shell, "Sign In") || !Until(pump, () => server.Logins.Count > 0)) return "the password isn't sent";
            shell.CloseOverlays();
            pump(0.8);
            Open(model, pump);
            if (Find<Field>(shell, "Address") is not { IsEnabled: false }) return "it can be signed in twice at the same time";
            if (!Until(pump, () => !form.Busy)) return "it doesn't end";
            pump(0.4);
            if (said != "Wrong username or password.") return $"it says {said ?? "nothing"}";
            return Find<Field>(shell, "Address") is { IsEnabled: true } ? null : "it can't be tried again";
        }
        finally { model.ToastShown -= Hear; }
    }

    /// <summary>Paired with a hub, while a sign-in elsewhere is on its way: disconnecting waits for that, and shows it.</summary>
    private static string? DisconnectWaits(AppModel model, Shell shell, Action<double> pump)
    {
        const string disconnect = "Disconnect from Hub";
        using var before = new FakeServer("check-paired");
        using var server = new FakeServer("check-waits") { RefusalTakes = TimeSpan.FromSeconds(4) };
        var pairing = model.Hub.PairAsync(before.Url, "12345678", null, "My Phone", shareLibrary: false);
        if (!Until(pump, () => pairing.IsCompleted && model.Hub.IsConnected)) return $"it isn't paired: {pairing.Exception?.InnerException?.Message}";
        var form = Open(model, pump);
        Fill(shell, pump, server.Url.ToString(), "not it");
        if (!Tap(shell, "Sign In") || !Until(pump, () => server.Logins.Count > 0)) return "the password isn't sent";
        shell.CloseOverlays();
        pump(0.8);
        model.ShowSheet(new SettingsSheet().ToHub());
        pump(0.6);
        if (!form.Busy) return "the sign-in ended too early for this check";
        if (Find<RowPress>(shell, disconnect) is not { IsEnabled: false } waits || !waits.GetVisualDescendants().OfType<Songless.Mobile.Views.Spinner>().Any()) return "it offers to disconnect, which does nothing now";
        if (!Until(pump, () => !form.Busy)) return "it doesn't end";
        pump(0.6);
        if (!model.Hub.IsPaired) return "the hub before is gone";
        return Tap(shell, disconnect) ? null : "it can't be disconnected afterwards";
    }

    /// <summary>A phone that is connected signs in once more: the server ends the old connection before it answers.</summary>
    private static string? Again(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-again");
        if (Enter(model, server, pump) is { } first) return first;
        if (Enter(model, server, pump) is { } second) return second;
        pump(1);
        if (!model.Hub.IsSignedIn || !model.Hub.IsConnected || model.Hub.EndedReason is not null) return $"signed in again, it is out: {model.Hub.EndedReason}";
        return server.Logins is [var one, var two] && one.Device?.InstallId == two.Device?.InstallId ? null : "it came as another installation";
    }

    /// <summary>Signed out by the server while a sign-in elsewhere goes on and fails: then it says so.</summary>
    private static string? AgainFails(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-lost");
        if (Enter(model, server, pump) is { } problem) return problem;
        var signing = model.Hub.SignInAsync(new HubSignIn.Place(new Uri("http://127.0.0.1:1"), null, null), FakeServer.Name, FakeServer.Password);
        var revoked = server.RevokeAsync();
        if (!Until(pump, () => signing.IsCompleted && revoked.IsCompleted)) return "it doesn't end";
        Until(pump, () => !model.Hub.IsPaired);
        return signing.IsFaulted && !model.Hub.IsPaired && model.Hub.WasSignedIn ? null : "it still thinks it is signed in";
    }

    /// <summary>Signed in elsewhere while the hub before still takes something: the new one gets the library all the same.</summary>
    private static string? MovesMidSync(AppModel model, Action<double> pump)
    {
        using var before = new FakeServer("check-from");
        using var after = new FakeServer("check-to");
        if (Enter(model, before, pump) is { } problem) return problem;
        before.PutTakes = TimeSpan.FromSeconds(60);
        var puts = before.Puts;
        var mix = model.Mixes.Create("Check Mix", []);
        if (!Until(pump, () => before.Puts > puts)) return "the change isn't sent";
        if (Enter(model, after, pump) is { } second) return second;
        return after.Records.Any(r => r.Id == SharedRecords.MixId(mix.Id)) ? null : "synced, without the change";
    }

    /// <summary>The same while the hub before was still asked what it has.</summary>
    private static string? MovesMidCatchUp(AppModel model, Action<double> pump)
    {
        using var before = new FakeServer("check-asked") { HoldsSync = true };
        using var after = new FakeServer("check-told");
        var signing = model.Hub.SignInAsync(new HubSignIn.Place(before.Url, null, null), FakeServer.Name, FakeServer.Password);
        if (!Until(pump, () => signing.IsCompletedSuccessfully && before.Syncs > 0)) return "the hub isn't asked";
        if (Enter(model, after, pump) is { } problem) return problem;
        return model.Settings.HubSyncedAt.ContainsKey(before.HubId) ? "the hub that never answered counts as synced" : null;
    }

    private static string? SignOut(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-out");
        if (Enter(model, server, pump) is { } problem) return problem;
        var mix = model.Mixes.Create("Check Mix", []);
        var going = model.Hub.ForgetAsync(removeFromHub: true);
        if (!Until(pump, () => going.IsCompleted)) return "it doesn't end";
        pump(0.6);
        if (model.Hub.IsPaired || model.Hub.IsSignedIn || server.IsConnected) return "it is still signed in";
        if (model.Hub.EndedReason is not null || model.Hub.WasSignedIn) return "it says the server signed it out";
        return model.Mixes.Get(mix.Id) is null ? "the playlist is gone from the phone" : null;
    }

    private static string? SignedOutThere(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-there");
        if (Enter(model, server, pump) is { } problem) return problem;
        _ = server.RevokeAsync();
        if (!Until(pump, () => !model.Hub.IsPaired)) return "it doesn't notice";
        const string text = "Your server signed this device out. Sign in again to keep syncing.";
        if (model.Hub.EndedReason != L.T(text)) return $"it says {model.Hub.EndedReason}";
        model.ShowSheet(new SettingsSheet().ToHub());
        pump(1);
        return Shows(shell, L.T(text)) ? null : "the page doesn't say so";
    }

    private static string? LastSynced(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-time");
        if (Enter(model, server, pump) is { } problem) return problem;
        var before = model.Hub.LastSynced;
        pump(0.2);
        (server.BreaksPuts, var puts) = (true, server.Puts);
        var mix = model.Mixes.Create("Check Mix", []);
        if (!Until(pump, () => server.Puts > puts)) return "the change isn't sent";
        pump(1);
        if (model.Hub.LastSynced != before) return "the connection broke, and it counts as synced";
        server.BreaksPuts = false;
        if (!Until(pump, () => model.Hub.LastSynced > before, 30)) return "it isn't sent again";
        return server.Records.Any(r => r.Id == SharedRecords.MixId(mix.Id)) ? null : "synced, without the change";
    }

    private static string? LeavesAfterSync(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-leave");
        if (Enter(model, server, pump) is { } problem) return problem;
        var hub = model.Hub;
        (hub.RestAfter, hub.FinishWithin, server.PutTakes) = (TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2));
        var puts = server.Puts;
        var mix = model.Mixes.Create("Check Mix", []);
        // Still in the moment before it is sent.
        hub.SetVisible(false);
        if (!Until(pump, () => server.Puts > puts)) return "it left before the change went out";
        if (!server.IsConnected) return "it left in the middle";
        var began = DateTime.UtcNow;
        if (!Until(pump, () => !server.IsConnected, 12)) return "it stays after the sync";
        if (!server.Records.Any(r => r.Id == SharedRecords.MixId(mix.Id))) return "it left without the change";
        if (DateTime.UtcNow - began > TimeSpan.FromSeconds(10)) return "it left late";
        // With nothing to do it lets go as before.
        hub.SetVisible(true);
        if (!Until(pump, () => server.IsConnected)) return "it doesn't come back";
        server.PutTakes = TimeSpan.Zero;
        pump(2.5);
        hub.SetVisible(false);
        return Until(pump, () => !server.IsConnected, 2) ? null : "with nothing to sync it stays";
    }

    private static string? LeavesInTime(AppModel model, Action<double> pump)
    {
        if (model.Hub.RestAfter + model.Hub.FinishWithin != TimeSpan.FromSeconds(25)) return "it isn't 25 seconds";
        using var server = new FakeServer("check-slow");
        if (Enter(model, server, pump) is { } problem) return problem;
        var hub = model.Hub;
        (hub.RestAfter, hub.FinishWithin, server.PutTakes) = (TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(60));
        var before = hub.LastSynced;
        model.Mixes.Create("Check Mix", []);
        hub.SetVisible(false);
        pump(2.4);
        if (!server.IsConnected) return "it left too early";
        if (!Until(pump, () => !server.IsConnected, 5)) return "it waits for ever";
        return hub.LastSynced == before ? null : "it counts as synced";
    }

    /// <summary>What was removed here gets through together with something new that doesn't: else a full library never had room again.</summary>
    private static string? FullLibrary(AppModel model, Action<double> pump)
    {
        using var server = new FakeServer("check-full");
        var (mix, folder) = (model.Mixes.Create("Check Mix", []), model.Folders.Create("Check Folder")!);
        var kept = new List<string>();
        try
        {
            if (Enter(model, server, pump) is { } problem) return problem;
            H.LibraryRecord? There(string id) => server.Records.ToArray().LastOrDefault(r => r.Id == id);
            string old = SharedRecords.MixId(mix.Id);
            if (There(old) is null || There(folder.Id) is null) return "the server didn't get everything";
            var before = model.Hub.LastSynced;
            server.IsFull = true;
            model.Mixes.Delete(mix.Id);
            model.Folders.Delete(folder.Id);
            var added = SharedRecords.MixId(model.Mixes.Create("Check Mix", []).Id);
            // More than one message of them.
            var more = Enumerable.Range(0, 45).Select(_ => model.Mixes.Create("Check Mix", []).Id).ToList();
            kept.Add(model.Folders.Create("Check Folder")!.Id);
            if (!Until(pump, () => There(old)!.Deleted && There(folder.Id)!.Deleted)) return "the full library keeps what was removed here";
            pump(1);
            if (There(added) is not null || There(kept[0]) is not null) return "the full library took something new";
            if (model.Hub.LastSynced != before) return "not everything is there, and it counts as synced";
            if (more.All(id => server.NoRoomFor.ContainsKey(SharedRecords.MixId(id)))) return "everything that waits is uploaded to a full library";
            foreach (var id in more) model.Mixes.Delete(id);
            server.IsFull = false;
            kept.Add(model.Folders.Create("Check Folder 2")!.Id);
            return Until(pump, () => There(added) is not null && kept.All(id => There(id) is not null) && model.Hub.LastSynced > before) ? null : "with room again, the rest doesn't follow";
        }
        finally
        {
            model.Folders.Delete(folder.Id);
            foreach (var id in kept) model.Folders.Delete(id);
        }
    }

    private const string SyncedHere = "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub.";
    private const string KeptHere = "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this phone.";

    private static string? Away(AppModel model, Shell shell, Action<double> pump)
    {
        using var server = new FakeServer("check-away") { IsOutside = true };
        if (Enter(model, server, pump) is { } problem) return problem;
        var hub = model.Hub;
        if (!hub.IsLibraryOnly || !hub.IsOutside) return "it doesn't know that it only syncs";
        if (hub.Remote is not null || hub.PlaysThere) return "it plays somewhere else";
        const string only = "Away from home, your server only syncs. At home you can play on your other devices again.";
        model.ShowSheet(new SettingsSheet().ToHub());
        pump(1);
        if (!Shows(shell, "Syncing only") || !Shows(shell, only)) return "the hub's page doesn't say so";
        if (Shows(shell, "Pair a New Device")) return "it offers to pair, which only works at home";
        // Nothing of what it plays goes out: no page says that the others see it.
        bool Seen() => shell.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.StartsWith("Other devices see this phone", StringComparison.Ordinal) == true);
        if (Seen() || !Shows(shell, SyncedHere)) return "the hub's page says that the other devices see this phone";
        shell.CloseOverlays(); pump(0.6);
        model.ShowSheet(SettingsSheet.Devices());
        pump(1);
        if (Seen()) return "the devices' page says that the other devices see this phone";
        return Shows(shell, only) ? null : "the devices' page doesn't say so";
    }

    /// <summary>Every code of a sign-in has its own words, in every language.</summary>
    private static string? Texts()
    {
        var before = L.Current;
        (string Code, long? Wait, string Text)[] texts =
        [
            (H.ErrorCodes.InvalidCredentials, null, "Wrong username or password."),
            (H.ErrorCodes.RateLimited, 60_000, "Too many wrong tries. Try again in a few minutes."),
            (H.ErrorCodes.RateLimited, 2_000, "Too many tries. Wait a moment and try again."),
            (H.ErrorCodes.RateLimited, null, "Too many tries. Wait a moment and try again."),
            (HubSignIn.Unreachable, null, "No Songless Server answers at this address."),
            (HubSignIn.BadAddress, null, "No Songless Server answers at this address."),
            (HubSignIn.UntrustedCertificate, null, "This address has no valid certificate. Your password wasn't sent."),
            (H.ErrorCodes.InsecureAddress, null, "Outside your local network the hub needs https."),
            (HubSignIn.NoAccount, null, "This server has no account yet. Create one on the server first."),
            (HubSignIn.Unsupported, null, "This hub can't do it yet. Update it to the latest version."),
            (H.ErrorCodes.TooManyDevices, null, "The hub has as many devices as it takes. Remove one first."),
            (H.ErrorCodes.LibraryOnly, null, "Away from home, your server only syncs. At home you can play on your other devices again."),
            (H.ErrorCodes.HomeOnly, null, "Away from home, your server only syncs. At home you can play on your other devices again."),
        ];
        try
        {
            foreach (var language in new[] { "en", "de", "pl" })
            {
                L.Apply(language);
                foreach (var (code, wait, text) in texts)
                {
                    var said = HubService.ExplainSignIn(new HubException(code, "for the log", retryAfterMs: wait));
                    if (said != L.T(text)) return $"{code}: {said}";
                    if (language != "en" && said == text) return $"{code} isn't translated to {language}";
                }
                foreach (var text in new[] { SyncedHere, KeptHere, "Songless Server", "Keeps your playlists the same on all devices, even with your PC off.", "Username", "Password", "Last Synced", "Not yet", "Fingerprint Matches, Sign In", "Syncing only",
                    "Playlists, folders, listening, transitions and song settings are synced. Song files and your other sign-ins stay on this device.", "Everything on this device stays here. It syncs again once you sign in.",
                    "Your server signed this device out. Sign in again to keep syncing.", "Away from Home", "Sign In", "Sign Out", "Address", "Status" })
                    if (language != "en" && text is not ("Songless Server" or "Status") && L.T(text) == text) return $"\"{text}\" isn't translated to {language}";
            }
            // A pairing says what it said before.
            L.Apply("en");
            return HubService.Explain(new HubException(H.ErrorCodes.RateLimited, "for the log", retryAfterMs: 60_000)) == "Too many tries. Wait a moment and try again." ? null : "pairing got other words";
        }
        finally { L.Apply(before); }
    }
}
