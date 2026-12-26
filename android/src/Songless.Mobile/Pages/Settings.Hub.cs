using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using Songless.Hub.Client;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Pages;

/// <summary>Settings › Devices &amp; Hub (HubSettingsViews.swift): the listener's own Songless Server (Settings.Server.cs),
/// pairing with their Songless Hub, this phone's name on it, the other devices, and pairing more. The same little stack of pages is also the Devices sheet, the pairing
/// sheet and the code for another device.</summary>
public sealed partial class SettingsSheet
{
    private string _root = "Settings";
    private bool _cancels;

    /// <summary>A sheet of its own with the settings' look.</summary>
    /// <param name="cancels">Closes with a cross on the left instead of the check: nothing is done yet.</param>
    private SettingsSheet(string root, bool cancels) : this() => (_root, _cancels) = (root, cancels);

    private SettingsSheet Show(Action<Stack> fill)
    {
        _pages[0] = (L.T(_root), fill);
        Write();
        return this;
    }

    public SettingsSheet ToHub() => Opened(L.T("Devices & Hub"), HubPage);

    /// <summary>Straight to a page of "Listening Together".</summary>
    public SettingsSheet ToParty() => Opened(L.T("Party"), PartyPage);
    public SettingsSheet ToSync() => Opened(L.T("Play in Sync"), SyncPage);

    private SettingsSheet Opened(string title, Action<Stack> fill)
    {
        Open(title, fill);
        return this;
    }

    private void DressBar()
    {
        if (!_cancels || _pages.Count > 1) return;
        _bar.Children.RemoveAt(_bar.Children.Count - 1);
        _bar.Children.Add(Glassy.Circle("xmark", () => Sheet.CloseFrom(this), L.T("Cancel")).At(HorizontalAlignment.Left));
    }

    /// <summary>Writes the page again when something it shows changed, but never under a finger or a keyboard.</summary>
    private void Follow(Stack page, Func<string> shown, bool player = false)
    {
        var last = shown();
        void Again()
        {
            if (shown() == last) return;
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox field && this.IsVisualAncestorOf(field))
            {
                field.LostFocus -= Later;
                field.LostFocus += Later;
                return;
            }
            Write();
        }
        void Later(object? sender, FocusChangedEventArgs e)
        {
            ((TextBox)sender!).LostFocus -= Later;
            Dispatcher.UIThread.Post(() => { if (page.IsAttachedToVisualTree()) Again(); });
        }
        void Played(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlayerController.Current) or nameof(PlayerController.IsPlaying)) Again();
        }
        page.While(() => { Model.Hub.Changed += Again; if (player) Model.Player.PropertyChanged += Played; },
            () => { Model.Hub.Changed -= Again; if (player) Model.Player.PropertyChanged -= Played; });
    }

    /// <summary>The keyboard goes.</summary>
    private void Unfocus() => TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);

    private static Control HubTile(double size) => Parts.ColorTile("hifispeaker.2.fill", Look.Tint("teal"), size);

    /// <summary>A name on the left and its value on the right (LabeledContent).</summary>
    private static Control Value(string title, string value, bool mono = false) =>
        Ui.Row(16, Ui.Text(title), Ui.Text(value, Style.Body, Look.Secondary).Do(t =>
        {
            t.TextAlignment = TextAlignment.Right;
            if (mono) t.FontFamily = FontFamily.Parse("monospace");
        }).Grow()).Frame(height: 52).PadX(16);

    /// <summary>A button in a form: its symbol and words in the accent, a spinner while it works.</summary>
    private static Control Act(string text, string? symbol, Action tapped, bool enabled = true, bool busy = false, IBrush? color = null) => new RowPress
    {
        OnTap = tapped, Height = 52, IsEnabled = enabled,
        Child = Ui.Row(12, symbol is null ? null : Ui.Icon(symbol, 20, color ?? Look.Accent), Ui.Text(text, Style.Body, color ?? Look.Accent).Grow(), busy ? new Spinner { Width = 20, Height = 20 }.Center() : null).PadX(16),
    }.Named(text);

    private static Field Line(string placeholder, string text) => new(placeholder) { Text = text, Background = Brushes.Transparent };

    /// <summary>Done on the keyboard, or the field left.</summary>
    private static Field Submits(Field field, Action done)
    {
        field.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            done();
        };
        return field;
    }

    private static Control ConnectionLine()
    {
        var hub = Model.Hub;
        var (color, text) = hub.State switch
        {
            HubConnectionState.Connected => ("green", hub.IsLibraryOnly ? "Syncing only" : "Connected"),
            HubConnectionState.Connecting => ("orange", "Connecting…"),
            _ => ("gray", hub.IsReplaced ? "Connected somewhere else" : "Not connected"),
        };
        return Ui.Row(6, new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Look.Solid(Look.Tint(color)), VerticalAlignment = VerticalAlignment.Center },
            Ui.Text(L.T(text), Style.Subheadline, Look.Secondary));
    }

    // MARK: Devices & Hub

    /// <summary>The row in Settings.</summary>
    private Control HubRow() => Tile(L.T("Devices & Hub"), "hifispeaker.2.fill", Look.Tint("teal"), L.T(Model.Hub.IsPaired ? "On" : "Off"), () => ToHub());

    private static string DevicesShown() => string.Join('|', Model.Hub.OtherDevices.Select(d =>
    {
        var state = Model.Hub.StateOf(d.Id);
        return $"{d.Id},{d.Name},{Model.Hub.IsOnline(d)},{d.Syncing},{state?.Track?.Id},{state is not null && Model.Hub.Plays(d.Id, state)}";
    }));

    private string HubShown()
    {
        var hub = Model.Hub;
        return $"{hub.IsPaired}|{hub.Account}|{hub.IsLibraryOnly}|{hub.IsOutside}|{hub.InternetAddress}|{hub.State}|{hub.IsReplaced}|{hub.HubName}|{hub.Address}|{hub.AwayAddress}|{hub.Me?.Name}|{hub.SharesLibrary}|{hub.EndedReason}|{hub.IsSwitching}|{string.Join(',', hub.TooLargeToShare)}|{DevicesShown()}|{TogetherShown()}";
    }

    private void HubPage(Stack into)
    {
        Follow(into, HubShown);
        var hub = Model.Hub;
        ServerRow(into);
        if (!hub.IsPaired)
        {
            Section(into, null, !hub.WasSignedIn && hub.EndedReason is { } reason ? reason : L.T("Nothing leaves this phone for a hub until you pair one."),
                Ui.Column(10, HubTile(48).Leading(), Ui.Text("Songless Hub", Style.Title3, weight: FontWeight.SemiBold),
                    Ui.Text(L.T("Run Songless Hub on a computer at home to see your devices and what they play, control them from here and move playback between them."), Style.Subheadline, Look.Secondary, lines: 8)).Pad(16, 18, 16, 16),
                Act(L.T("Pair with a Hub"), "link", () => Model.ShowSheet(Pairing(null))));
            return;
        }
        // I10: the hub from anywhere, through the owner's own Tailscale network. A server signed in to has it all on its page.
        if (!hub.IsSignedIn) Section(into, null, hub.AwayAddress is null && hub.InternetAddress is null ? L.T("Away from home Songless reaches the hub through Tailscale: install it on this device and on the hub's computer and sign in to the same account.") : null,
            Ui.Row(14, HubTile(48), Ui.Column(3, Ui.Text(hub.HubName, Style.Headline), ConnectionLine()).Grow()).Pad(16, 14, 16, 14),
            hub.Address is { } address ? Value(L.T("Address"), address.AbsoluteUri.TrimEnd('/')) : null,
            Value(L.T("Away from Home"), hub.AwayAddress is { } away ? "Tailscale · " + away.Host : hub.InternetAddress?.Host ?? L.T("Not set up")),
            hub.Fingerprint is { } pin ? Value(L.T("Fingerprint"), H.Fingerprints.Short(pin), mono: true) : null);

        var name = Line(L.T("Name"), hub.Me?.Name ?? Platform.Current.DeviceName);
        void Named()
        {
            if (hub.Me is { } me && name.Text?.Trim() is { Length: > 0 } wanted && wanted != me.Name) hub.Rename(me.Id, wanted);
        }
        name.IsEnabled = hub.IsConnected;
        name.LostFocus += (_, _) => Named();
        Submits(name, Unfocus);
        // Only syncing, it isn't seen by the others.
        var shared = L.T((hub.IsLibraryOnly, hub.SharesLibrary) switch
        {
            (false, true) => "Other devices see this phone while Songless is open or playing. Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub.",
            (false, false) => "Other devices see this phone while Songless is open or playing. Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this phone.",
            (true, true) => "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub.",
            (true, false) => "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this phone.",
        });
        if (hub.TooLargeToShare is { Count: > 0 } large) shared += "\n\n" + L.F("Too large for the hub, only on this phone: %@", string.Join(", ", large));
        Section(into, L.T("This phone"), shared, name, Switch(L.T("Share Playlists, Plays and More"), hub.SharesLibrary, on => hub.SharesLibrary = on));

        Section(into, null, L.T("What you heard last on another device is ready here when nothing plays: the same song, place and queue. Play goes on from there."),
            Switch(L.T("Continue on Every Device"), hub.FollowsSession, on => hub.FollowsSession = on));

        if (HubService.DownloadedSong is not null)
            Section(into, null, L.T("At home, what is already saved on another device comes from there instead of from the internet: downloads and played songs, lyrics, Canvas clips, playlists and albums. Your other devices get what this phone has. Nothing from a Private Session."),
                Switch(L.T("Get What’s Saved From Your Devices"), Model.Settings.SongsFromDevices, on => { Model.Settings.SongsFromDevices = on; Keep(); }));

        var others = hub.OtherDevices;
        if (hub.IsLibraryOnly) Section(into, L.T("Devices"), null, Empty(L.T(OnlySyncs)));
        // Through the internet nobody is let in or thrown out.
        else if (hub.IsOutside)
        {
            if (others.Count > 0) Section(into, L.T("Devices"), null, [.. others.Select(device => DeviceRow(device, null))]);
        }
        else Section(into, L.T("Devices"), others.Count == 0 ? L.T("No other devices yet. Pair one with a code from this phone or from the hub.") : null,
        [
            .. others.Select(device => DeviceRow(device, null, held: from => Menus.Show(from, [new MenuLine(L.T("Remove from Hub"), "trash", () => Removes(device), Destructive: true)]))),
            Act(L.T("Pair a New Device"), "plus.circle.fill", () => Model.ShowSheet(Inviting()), hub.IsConnected),
        ]);
        Together(into);
        // While a sign-in is on its way nothing else changes the pairing: it waits for that.
        if (!hub.IsSignedIn) Section(into, null, null, Act(L.T("Disconnect from Hub"), null, () => Ask.Show(L.T("Disconnect from Hub"), L.T("Your other devices stay paired. To use the hub here again, pair with a new code."),
            (L.T("Remove This Phone from the Hub"), true, () => _ = hub.ForgetAsync(removeFromHub: true)),
            (L.T("Only Forget the Hub Here"), false, () => _ = hub.ForgetAsync(removeFromHub: false)),
            (L.T("Cancel"), false, null)), !hub.IsSwitching, hub.IsSwitching, Look.Red));
    }

    private static void Removes(H.DeviceView device) => Ask.Show(device.Name, L.T("It can't use the hub any more until it pairs again with a new code."),
        (L.T("Remove from Hub"), true, () => Model.Hub.Remove(device.Id)), (L.T("Cancel"), false, null));

    // MARK: Devices

    internal static string DeviceSymbol(string kind) => kind switch
    {
        H.DeviceKinds.Mac => "laptopcomputer", H.DeviceKinds.Pc => "desktopcomputer", H.DeviceKinds.IPhone or H.DeviceKinds.IPad or H.DeviceKinds.Android => "iphone", _ => "hifispeaker",
    };

    /// <summary>A device on the hub: its kind, name, whether it's online and what it plays.</summary>
    private static Control DeviceRow(H.DeviceView device, Action? tapped, Action<Control>? held = null, bool active = false, bool busy = false)
    {
        var online = Model.Hub.IsOnline(device);
        var state = online ? Model.Hub.StateOf(device.Id) : null;
        // Loading its next song it plays.
        var plays = state is not null && Model.Hub.Plays(device.Id, state);
        var line = state?.Track is not { } track ? L.T(online ? "Online" : device.Syncing == true && Model.Hub.IsConnected ? "Away from Home" : "Offline") : Playing(HubTracks.DisplayTitle(track), HubTracks.ArtistLine(track), plays);
        return Row(DeviceSymbol(device.Kind), device.Name, line, active, busy, plays, tapped, held, online);
    }

    private static string Playing(string title, string artists, bool isPlaying)
    {
        var line = artists.Length == 0 ? title : $"{title} · {artists}";
        return isPlaying ? line : L.F("Paused: %@", line);
    }

    private static Control Row(string symbol, string name, string line, bool active, bool busy, bool playing, Action? tapped, Action<Control>? held, bool online = true) => new RowPress
    {
        OnTap = tapped, OnHold = held, Height = 60, Background = Brushes.Transparent,
        Child = Ui.Row(12, new Panel { Width = 34, Children = { Ui.Icon(symbol, 23, active ? Look.Accent : Look.Label).Center() }, Opacity = online ? 1 : 0.45 },
            Ui.Column(2, Ui.Text(name, color: active ? Look.Accent : null), Ui.Text(line, Style.Footnote, Look.Secondary)).Grow(),
            busy ? new Spinner { Width = 20, Height = 20 }.Center() : playing ? new PlayingBars { Width = 20, Height = 18, IsPlaying = true, Foreground = Look.Accent }.Center() : null).PadX(16),
    }.Named($"{name}, {line}");

    /// <summary>"This phone" and the other devices on the hub with what they play. Tapping one moves playback there.</summary>
    public static SettingsSheet Devices()
    {
        var sheet = new SettingsSheet("Devices", cancels: false);
        return sheet.Show(sheet.DevicesPage);
    }

    private void DevicesPage(Stack into)
    {
        var hub = Model.Hub;
        Follow(into, () => $"{HubShown()}|{hub.BusyDevice}|{hub.Remote?.Device.Id}|{Model.Player.Current?.Id}|{Model.Player.IsPlaying}", player: true);
        if (!hub.IsPaired)
        {
            into.Children.Add(Parts.Unavailable(L.T("No Hub"), "hifispeaker.2", L.T("Pair this phone with your Songless Hub to see your other devices and play on them."), Look.Tint("teal"),
                Parts.Button(L.T("Set Up Devices & Hub"), () => { Sheet.CloseFrom(this); Model.ShowSheet(new SettingsSheet().ToHub()); })));
            return;
        }
        var (player, remote, me) = (Model.Player, hub.Remote, hub.DeviceId ?? "");
        void Choose(string id) => Dispatcher.UIThread.Post(async () =>
        {
            await hub.PlayOnAsync(id);
            Sheet.CloseFrom(this);
        });
        var here = player.Current is { } now ? Playing(now.DisplayTitle, now.ArtistLine, player.IsPlaying) : L.T("Not playing");
        Section(into, null, hub.IsLibraryOnly ? null : L.T("Other devices see this phone while Songless is open or playing."),
        [
            hub.IsConnected ? null : new Panel { Height = 46, Children = { ConnectionLine().PadX(16) } },
            Row("iphone", L.T("This phone"), here, remote is null, hub.BusyDevice == me, remote is null && player.IsPlaying, () => Choose(me), null),
            .. hub.IsLibraryOnly ? [Empty(L.T(OnlySyncs))]
                : hub.OtherDevices.Select(device => DeviceRow(device, hub.IsOnline(device) ? () => Choose(device.Id) : null, active: remote?.Device.Id == device.Id, busy: hub.BusyDevice == device.Id)),
        ]);
        Together(into);
    }

    // MARK: Pair a new device

    /// <summary>A one-time code (and its QR code) from the hub, for pairing another device.</summary>
    public static SettingsSheet Inviting((string Code, string Link, DateTime Ends)? ready = null)
    {
        var sheet = new SettingsSheet("Pair a New Device", cancels: false);
        var invite = ready;
        string? failure = null;
        var loading = false;
        async void Load()
        {
            if (loading) return;
            loading = true;
            sheet.Write();
            try { (invite, failure) = (await Model.Hub.InviteAsync(), null); }
            catch (Exception e) { failure = HubService.Explain(e); }
            loading = false;
            sheet.Write();
        }
        sheet.Show(into =>
        {
            if (invite is { } made)
            {
                into.Children.Add(new QrView(made.Link, 248).Center().Named(L.T("QR code for pairing")));
                into.Children.Add(Ui.Text(H.PairingCodes.Format(made.Code), Style.LargeTitle, weight: FontWeight.Bold).Do(t => { t.FontSize = 40; t.LineHeight = 48; }).Centered().Pad(0, 22, 0, 12));
                var left = Ui.Text("", Style.Subheadline, Look.Secondary).Centered();
                void Count()
                {
                    var s = (int)Math.Ceiling((made.Ends - DateTime.UtcNow).TotalSeconds);
                    left.Text = s > 0 ? L.F("Valid for %@", $"{s / 60}:{s % 60:00}") : L.T("This code has expired.");
                    left.Foreground = s > 0 ? Look.Secondary : Look.Solid(Look.Tint("orange"));
                }
                var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                clock.Tick += (_, _) => Count();
                Count();
                into.Children.Add(left.While(clock.Start, clock.Stop));
                into.Children.Add(Ui.Text(L.T("On the other device, choose Pair with a Hub and scan the QR code or type the code. It works once."), Style.Subheadline, Look.Secondary, lines: 5).Centered().Pad(16, 22, 16, 22));
            }
            else if (failure is not null) into.Children.Add(Parts.Unavailable(L.T("No Code"), "exclamationmark.triangle", failure, Look.Tint("orange")).Pad(0, -70, 0, 0));
            else into.Children.Add(new Spinner { Width = 30, Height = 30 }.Center().Pad(0, 80, 0, 80));
            into.Children.Add(Parts.Button(L.T("New Code"), Load, prominent: false, icon: "arrow.clockwise").Do(b => b.IsEnabled = !loading));
        });
        if (ready is null) Load();
        return sheet;
    }
}
