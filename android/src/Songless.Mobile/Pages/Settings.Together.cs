using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Songless.Hub.Client;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Pages;

/// <summary>"Listening Together" in Devices &amp; Hub and in the Devices sheet (PartyViews.swift, SyncViews.swift): the
/// party with its code, wishes and guests, and playing in sync with the listener's other devices.</summary>
public sealed partial class SettingsSheet
{
    private static string TogetherShown()
    {
        var (party, sync) = (Model.Hub.Party, Model.Hub.Sync);
        return $"{party.IsAvailable}|{party.IsStarting}|{party.Problem}|{party.ChosenUrl}|{party.State?.Url}|{party.State?.EndsAt}"
            + $"|{string.Join(',', party.State?.Wishes.Select(w => $"{w.Id}{w.Status}{w.Votes}") ?? [])}|{string.Join(',', party.State?.Guests.Select(g => $"{g.Id}{g.Name}{g.Here}{g.Blocked}{g.Open}") ?? [])}"
            + $"|{sync.IsAvailable}|{sync.IsActive}|{sync.IsStarting}|{sync.IsPrivate}|{sync.Room?.Phase}|{sync.Room?.Track?.Id}|{string.Join(',', sync.Room?.Members.Select(m => $"{m.DeviceId}{m.Status}{m.Reason}") ?? [])}";
    }

    /// <summary>Only what the hub can do.</summary>
    private void Together(Stack into)
    {
        var (party, sync) = (Model.Hub.Party, Model.Hub.Sync);
        var syncs = sync.IsAvailable || sync.IsActive;
        if (!party.IsAvailable && !syncs) return;
        var waiting = party.State?.Wishes.Count(w => w.Status == H.PartyWishStatus.Waiting) ?? 0;
        var partyLine = party.State is not { } state ? L.T("Guests in your Wi-Fi scan a code, wish for songs and vote.")
            : waiting > 0 ? L.F("Waiting for your OK: %lld", waiting) : L.F("Guests: %lld", state.Guests.Count(g => g.Here && !g.Blocked));
        var syncLine = sync.Room is { } room ? L.F("Devices: %lld", room.Members.Count) : L.T("Your devices play the same song at the same time.");
        Section(into, L.T("Listening Together"), null,
            party.IsAvailable ? Leads("person.2.fill", "Party", partyLine, party.State is not null, () => Open(L.T("Party"), PartyPage)) : null,
            syncs ? Leads("hifispeaker.2.fill", "Play in Sync", syncLine, sync.IsActive, () => Open(L.T("Play in Sync"), SyncPage)) : null);
    }

    private static Control Leads(string symbol, string title, string line, bool on, Action tapped) => new RowPress
    {
        OnTap = tapped, MinHeight = 60,
        Child = Ui.Row(12, new Panel { Width = 34, Children = { Ui.Icon(symbol, 22, on ? Look.Accent : Look.Label).Center() } },
            Ui.Column(2, Ui.Text(L.T(title), color: on ? Look.Accent : null), Ui.Text(line, Style.Footnote, Look.Secondary, lines: 2)).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).Pad(16, 9, 16, 9),
    }.Named($"{L.T(title)}, {line}");

    private static Control Explained(string title, string detail) =>
        Ui.Column(2, Ui.Text(title, lines: 2), Ui.Text(detail, Style.Footnote, Look.Secondary, lines: 4)).Pad(0, 11, 0, 11).Grow();

    private static Control Switch(string title, string detail, bool on, Action<bool> set)
    {
        var toggle = new Toggle(on) { Changed = set };
        return new Press { Shrink = 1, Dim = 1, OnTap = toggle.Flip, Child = Ui.Row(12, Explained(title, detail), toggle).PadX(16) }.Named(title);
    }

    /// <summary>A value chosen from a menu.</summary>
    private Control Picks<T>(string title, string? detail, T now, IEnumerable<T> from, Func<T, string> name, Action<T> set) where T : struct => new RowPress
    {
        MinHeight = 52,
        Child = Ui.Row(12, detail is null ? Ui.Text(title).Grow() : Explained(title, detail), Ui.Text(name(now), Style.Body, Look.Secondary), Ui.Icon("chevron.up.chevron.down", 13, Look.Tertiary)).PadX(16),
    }.Do(row => row.OnTap = () => Menus.Show(row, [.. from.Select(value => new MenuLine(name(value), null, () => { set(value); Write(); }, Checked: EqualityComparer<T>.Default.Equals(value, now)))])).Named($"{title}, {name(now)}");

    private static Control Round(string symbol, string name, IBrush color, Action tapped) =>
        new Press { Shrink = 0.84, Width = 44, Height = 44, OnTap = () => { Haptics.Selection(); tapped(); }, Child = Ui.Icon(symbol, 24, color).Center() }.Named(name);

    /// <summary>A small button beside a guest or a device.</summary>
    private static Control Small(string text, string name, Action tapped, bool enabled = true) => new Press
    {
        Shrink = 0.94, IsEnabled = enabled, OnTap = () => { Haptics.Selection(); tapped(); }, VerticalAlignment = VerticalAlignment.Center, Height = 44, Opacity = enabled ? 1 : 0.4,
        Child = new Border { Background = Look.FillStrong, CornerRadius = new CornerRadius(17), Height = 34, VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text(text, Style.Subheadline, Look.Accent, FontWeight.SemiBold).Center().PadX(13) },
    }.Named(name);

    private static Control Alert(string text) =>
        Ui.Row(12, Ui.Icon("exclamationmark.triangle.fill", 20, Look.Solid(Look.Tint("orange"))), Ui.Text(text, Style.Subheadline, Look.Solid(Look.Tint("orange")), lines: 5).Grow()).Pad(16, 14, 16, 14);

    private static Control Empty(string text) => Ui.Text(text, Style.Body, Look.Secondary, lines: 3).Pad(16, 14, 16, 14);

    // MARK: The party

    private void PartyPage(Stack into)
    {
        var (hub, party) = (Model.Hub, Model.Hub.Party);
        Follow(into, () => $"{hub.State}|{TogetherShown()}");
        if (party.State is { } state)
        {
            Invitation(into, party);
            Wishes(into, state, party);
            Section(into, L.T("Guests"), null, state.Guests.Count == 0 ? [Empty(L.T("Nobody is here yet."))] : [.. state.Guests.Select(guest => Ui.Row(12,
                Ui.Column(2, Ui.Text(guest.Name), Ui.Text(guest.Blocked ? L.T("Blocked") : guest.Here ? L.F("Open wishes: %lld", guest.Open) : L.T("Away"), Style.Footnote, Look.Secondary)).Grow(),
                Small(L.T(guest.Blocked ? "Unblock" : "Block"), L.F(guest.Blocked ? "Unblock %@" : "Block %@", guest.Name), () => party.Act(guest.Blocked ? H.PartyActions.Unblock : H.PartyActions.Block, guest.Id))).Pad(16, 8, 12, 8))]);
        }
        else
            Section(into, null, L.T("Guests in your Wi-Fi scan a code with their phone, wish for songs and vote. They need no app and no account."),
                Act(L.T("Start a Party"), "qrcode", () => _ = party.OpenAsync(), !party.IsStarting && hub.IsConnected, party.IsStarting), party.Problem is { } problem ? Alert(problem) : null);
        Rules(into, party);
    }

    private void Invitation(Stack into, PartyService party)
    {
        var column = new Stack { Margin = new Thickness(16, 20, 16, 18) };
        if (party.Url is { } url)
        {
            column.Children.Add(new QrView(url, 228).Center().Named(L.T("QR code of the party")));
            column.Children.Add(Ui.Text(url.Split('#')[0], Style.Footnote, Look.Secondary, lines: 2).Do(t => t.FontFamily = FontFamily.Parse("monospace")).Centered().Pad(0, 12, 0, 0));
        }
        column.Children.Add(Ui.Text(L.T("Scan to join"), Style.Headline).Centered().Pad(0, 12, 0, 6));
        column.Children.Add(Ui.Text(L.T("Guests point their phone's camera at the code. They have to be in the same Wi-Fi as your hub."), Style.Subheadline, Look.Secondary, lines: 4).Centered());
        if (party.EndsAt is { } ends) column.Children.Add(Ui.Text(L.F("Open until %@", ends.ToString("t", L.Culture)), Style.Footnote, Look.Secondary).Centered().Pad(0, 12, 0, 0));
        var several = party.Urls.Count > 1;
        Section(into, null, several ? L.T("Doesn't the page open? Try another address") : null, column,
            several ? Picks(L.T("Address"), null, party.ChosenUrl, Enumerable.Range(0, party.Urls.Count), i => Uri.TryCreate(party.Urls[i], UriKind.Absolute, out var at) ? at.Host : party.Urls[i], i => party.ChosenUrl = i) : null,
            party.Url is { } link ? Act(L.T("Share the Link"), "square.and.arrow.up", () => Platform.Current.Share(link, L.T("Party"))) : null,
            Act(L.T("End the Party"), "xmark.circle", () => Ask.Show(L.T("End the party?"), L.T("The page closes for everyone. Songs already in the queue stay."),
                (L.T("End the Party"), true, () => _ = party.EndAsync()), (L.T("Cancel"), false, null)), color: Look.Red));
    }

    private static void Wishes(Stack into, H.PartyState state, PartyService party)
    {
        var waiting = state.Wishes.Where(w => w.Status == H.PartyWishStatus.Waiting).ToList();
        var coming = state.Wishes.Where(w => w.Status is H.PartyWishStatus.Queued or H.PartyWishStatus.Playing)
            .OrderBy(w => w.Status == H.PartyWishStatus.Playing ? 0 : 1).ThenByDescending(w => w.Votes).ThenBy(w => w.At).ToList();
        if (waiting.Count > 0)
            Section(into, L.T("Waiting for Your OK"), null, [.. waiting.Select(wish => Wish(wish, false,
                Round("checkmark.circle.fill", L.F("Accept “%@”", HubTracks.DisplayTitle(wish.Track)), Look.Accent, () => party.Act(H.PartyActions.Accept, wish.Id)),
                Round("xmark.circle.fill", L.F("Decline “%@”", HubTracks.DisplayTitle(wish.Track)), Look.Secondary, () => party.Act(H.PartyActions.Decline, wish.Id))))]);
        Section(into, L.T("Wishes"), null, coming.Count == 0 ? [Empty(L.T("No wishes yet. They show up here and in the queue."))] : [.. coming.Select(wish => Wish(wish, state.Options.Votes,
            wish.Status == H.PartyWishStatus.Queued ? Round("xmark.circle.fill", L.F("Remove “%@”", HubTracks.DisplayTitle(wish.Track)), Look.Secondary, () => party.Act(H.PartyActions.Remove, wish.Id)) : null))]);
    }

    private static Control Wish(H.PartyWish wish, bool votes, params Control?[] buttons)
    {
        var from = L.F("Wish from %@", wish.Guest);
        var plays = wish.Status == H.PartyWishStatus.Playing;
        return Ui.Row(0, [new ArtworkView(HubTracks.ArtworkOf(wish.Track)) { CornerRadius = 6, Width = 44, Height = 44 },
            Ui.Column(1, Ui.Text(HubTracks.DisplayTitle(wish.Track)), Ui.Text(HubTracks.ArtistLine(wish.Track), Style.Footnote, Look.Secondary),
                Ui.Text(plays ? $"{from} · {L.T("Playing")}" : votes ? $"{from} · {L.F("Votes: %lld", wish.Votes)}" : from, Style.Caption, plays ? Look.Accent : Look.Secondary)).Pad(12, 0, 4, 0).Grow(), .. buttons]).Pad(16, 9, 8, 9);
    }

    private void Rules(Stack into, PartyService party)
    {
        var settings = Model.Settings;
        Section(into, L.T("Rules for Guests"), L.T("Guests see what plays and the next songs, nothing else of yours. Names, wishes and votes are only kept while the party runs. Ending it closes the page for everyone. While this phone is asleep with the music paused, guests can't search."),
            Switch(L.T("Approve Wishes First"), L.T("Off: every wish goes straight into the queue. On: you say yes or no to each one."), settings.PartyApprove, on => { settings.PartyApprove = on; party.OptionsChanged(); }),
            Picks(L.T("Wishes per Guest"), L.T("So many at once. When one has played, there's room for another."), settings.PartyLimit, [1, 2, 3, 5, 10, 0], n => n == 0 ? L.T("No Limit") : n.ToString(L.Culture), n => { settings.PartyLimit = n; party.OptionsChanged(); }),
            Switch(L.T("Voting"), L.T("Wishes with more votes play sooner."), settings.PartyVotes, on => { settings.PartyVotes = on; party.OptionsChanged(); }),
            Picks(L.T("Ends by Itself"), L.T("The page closes after this time, also when you forget it."), settings.PartyHours, [2, 4, 6, 12, 24], n => L.F("%lld hours", n), n => { settings.PartyHours = n; party.OptionsChanged(); }));
    }

    // MARK: Playing in sync

    private void SyncPage(Stack into)
    {
        var (hub, sync) = (Model.Hub, Model.Hub.Sync);
        Follow(into, () => $"{hub.State}|{DevicesShown()}|{TogetherShown()}");
        if (sync.IsAvailable || sync.IsActive)
        {
            Group(into, sync);
            Along(into, hub, sync);
        }
        else
            Section(into, null, null, Ui.Row(12, Ui.Icon("hifispeaker.2", 22), Ui.Column(2, Ui.Text(L.T("Your hub connects the devices"), lines: 2),
                Ui.Text(L.T(hub.IsConnected ? "This hub can't do it yet. Update it to the latest version." : "Not connected to your hub."), Style.Footnote, Look.Secondary, lines: 3)).Grow()).Pad(16, 12, 16, 12));
        Sound(into, sync);
    }

    private static void Group(Stack into, SyncService sync) => Section(into, null,
        L.T("Your devices play the same song at the same time, in one room or several. Each one loads it itself, with its own account. Pause, skip and the queue count for all of them."),
        sync.IsActive ? Act(L.T("Stop Playing Along"), "stop.circle", sync.Leave, color: Look.Red)
            : sync.Room is null ? Act(L.T("Start Playing in Sync"), "hifispeaker.2.fill", () => _ = sync.StartAsync(), !sync.IsStarting, sync.IsStarting)
            : Act(L.T("Play Along"), "play.circle", () => _ = sync.JoinAsync(), !sync.IsStarting, sync.IsStarting),
        sync.Room is { Track: { } song } room ? Ui.Row(12, new ArtworkView(HubTracks.ArtworkOf(song)) { CornerRadius = 6, Width = 44, Height = 44 },
            Ui.Column(2, Ui.Text(HubTracks.DisplayTitle(song)), Ui.Text(L.T(room.Phase == H.SyncPhases.Paused ? "Paused" : "Playing"), Style.Footnote, Look.Secondary)).Grow()).Pad(16, 9, 16, 9) : null,
        sync.IsPrivate ? Ui.Row(12, Ui.Icon("eye.slash", 18, Look.Secondary), Ui.Text(L.T("One of the devices is in a Private Session. Meanwhile none of them remembers the songs."), Style.Footnote, Look.Secondary, lines: 4).Grow()).Pad(16, 12, 16, 12) : null);

    private static void Along(Stack into, HubService hub, SyncService sync)
    {
        // Who plays along first.
        var others = hub.OtherDevices.OrderBy(d => sync.Member(d.Id) is null ? 1 : 0).ToList();
        Section(into, L.T("Devices"), null,
        [
            Member("iphone", L.T("This phone"), sync.Member(hub.DeviceId), L.T("Doesn't play along"), null),
            .. others.Select(device =>
            {
                var (member, can, online) = (sync.Member(device.Id), hub.Runs(device, H.CommandKinds.SyncJoin), hub.IsOnline(device));
                var button = online && member is not null && hub.Runs(device, H.CommandKinds.SyncLeave) ? Small(L.T("Remove"), L.F("Remove “%@”", device.Name), () => _ = sync.RemoveAsync(device))
                    : online && member is null && can ? Small(L.T("Let It Play Along"), L.F("Let %@ Play Along", device.Name), () => _ = sync.AddAsync(device), !sync.IsStarting) : null;
                return Member(DeviceSymbol(device.Kind), device.Name, member, L.T(!online ? "Offline" : can ? "Doesn't play along" : "Needs the latest Songless"), button);
            }),
            others.Count == 0 ? Empty(L.T("No other device is paired with your hub yet.")) : null,
        ]);
    }

    /// <summary>A device and what it does in the group, in words and with a mark.</summary>
    private static Control Member(string symbol, string name, H.SyncMember? member, string idle, Control? button)
    {
        var status = member?.Status switch
        {
            null => idle,
            H.SyncMemberStatus.Ready => L.T("Plays along"),
            H.SyncMemberStatus.Away => L.T("Out of reach. It comes back in by itself."),
            H.SyncMemberStatus.Cannot => L.F("%@: %@", L.T("Waits for the next song"), L.T(member!.Reason switch
            {
                H.SyncReasons.Service => "it can't play songs of this service", H.SyncReasons.NotTimed => "Spotify's app plays this one",
                H.SyncReasons.OtherVersion => "it only has another recording", _ => "the song can't be played there",
            })),
            _ => L.T("Gets the song ready"),
        };
        (string Symbol, IBrush Color)? mark = member?.Status switch
        {
            null => null, H.SyncMemberStatus.Ready => ("checkmark.circle.fill", Look.Solid(Look.Tint("green"))), H.SyncMemberStatus.Cannot => ("exclamationmark.triangle.fill", Look.Solid(Look.Tint("orange"))),
            H.SyncMemberStatus.Away => ("wifi.slash", Look.Secondary), _ => ("arrow.down.circle", Look.Secondary),
        };
        return Ui.Row(12, new Panel { Width = 34, Children = { Ui.Icon(symbol, 23, member is null ? Look.Label : Look.Accent).Center() } },
            Ui.Column(2, Ui.Text(name), Ui.Text(status, Style.Footnote, Look.Secondary, lines: 3)).Grow(), mark is { } m ? Ui.Icon(m.Symbol, 20, m.Color) : null, button).Pad(16, 9, 12, 9);
    }

    private static void Sound(Stack into, SyncService sync)
    {
        static string Said(int ms) => ms == 0 ? L.T("No delay") : ms > 0 ? L.F("%lld ms earlier", ms) : L.F("%lld ms later", -ms);
        var said = Ui.Text(Said(sync.DelayMs), Style.Body, Look.Secondary);
        Control? reset = null;
        void Shown(double value)
        {
            said.Text = Said((int)value);
            reset!.IsEnabled = value != 0;
        }
        var slider = new SpanSlider(-SyncService.MaxDelayMs, SyncService.MaxDelayMs, 10, sync.DelayMs) { Origin = 0, Changed = Shown }.Named(L.T("Delay of This Device"));
        // The other devices hear of it once the finger lets go, not for every step on the way.
        ((SpanSlider)slider).Chosen = () => sync.DelayMs = (int)((SpanSlider)slider).Value;
        reset = Act(L.T("Reset"), null, () => { sync.DelayMs = 0; ((SpanSlider)slider).Value = 0; Shown(0); }, sync.DelayMs != 0);
        Section(into, L.T("This Device's Sound"),
            L.T("Bluetooth speakers sound a little late. When this device is heard after the others, move to the right until they sound as one; when before them, to the left.") + "\n\n"
            + L.T("Meanwhile every song plays whole and as it is: transitions, Flow, Skip Silence, a song's own tempo and its own start and end rest on every device. Songs that only Spotify's app can play don't play along."),
            Ui.Column(4, Ui.Row(12, Ui.Text(L.T("Delay of This Device"), lines: 2).Grow(), said), slider).Pad(16, 14, 16, 8), reset);
    }
}
