using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Songless.Hub.Client;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Pages;

/// <summary>
/// Pairing this phone (HubPairingSheet): a hub found on the network, a typed address or a link from a QR code, then the
/// 8-digit code. A hub with its own certificate shows its fingerprint to compare, unless the pin came with a link.
/// <para>A pairing link never pairs by itself: it opens a page with the hub's address (and fingerprint), what the pairing
/// replaces, and whether to share the library, and pairs only when the listener taps Pair. Sharing is off until the
/// listener turns it on.</para>
/// </summary>
public sealed partial class SettingsSheet
{
    /// <summary>What was typed and found so far, the same on every page of the sheet.</summary>
    private sealed class Pair
    {
        public IReadOnlyList<DiscoveredHub> Hubs = [];
        public string Address = "", Code = "", Name = HubService.DefaultName;
        public bool Share, Busy;
        public string? Failure;
        public readonly CancellationTokenSource Stop = new();
    }

    /// <param name="link">A <c>songless://pair</c> link that opened the sheet: shown for confirmation, not paired at once.</param>
    public static SettingsSheet Pairing(H.PairingUri? link)
    {
        var sheet = new SettingsSheet("Pair with a Hub", cancels: true);
        var pair = new Pair();
        sheet.Show(into => sheet.Choose(into, pair));
        sheet.DetachedFromVisualTree += (_, _) => pair.Stop.Cancel();
        if (link is not null) sheet.Confirm(pair, link);
        return sheet;
    }

    private static Control? Problem(Pair pair) => pair.Failure is not { } text ? null
        : Ui.Row(12, Ui.Icon("exclamationmark.triangle.fill", 20, Look.Solid(Look.Tint("orange"))), Ui.Text(text, Style.Body, Look.Solid(Look.Tint("orange")), lines: 6).Grow()).Pad(16, 14, 16, 14);

    private static void Fault(Stack into, Pair pair)
    {
        if (Problem(pair) is { } problem) Section(into, null, null, problem);
    }

    // MARK: Which hub

    private void Choose(Stack into, Pair pair)
    {
        // Only while this page is up: on the next one nothing has to be looked for.
        CancellationTokenSource? look = null;
        var hubs = new Stack();
        void List()
        {
            hubs.Children.Clear();
            foreach (var hub in pair.Hubs)
            {
                if (hubs.Children.Count > 0) hubs.Children.Add(Ui.Divider(16, 16));
                hubs.Children.Add(new RowPress
                {
                    OnTap = () => Connect(pair, stop => HubService.ProbeAsync(hub.Url, stop), hub.Fingerprint), Height = 60,
                    Child = Ui.Row(12, HubTile(30), Ui.Column(1, Ui.Text(hub.InstanceName), Ui.Text(hub.Url.Host, Style.Footnote, Look.Secondary)).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
                }.Named(hub.InstanceName));
            }
            if (pair.Hubs.Count == 0)
                hubs.Children.Add(Ui.Row(12, new Spinner { Width = 20, Height = 20 }.Center(), Ui.Text(L.T("Looking for hubs on this network…"), color: Look.Secondary, lines: 2).Grow()).Pad(16, 15, 16, 15));
        }
        List();
        into.While(() =>
        {
            // The demo and its screenshots look at no real network: they would show the computers found there.
            if (AppModel.Current.IsDemo) return;
            look = CancellationTokenSource.CreateLinkedTokenSource(pair.Stop.Token);
            _ = HubService.BrowseAsync(found => { pair.Hubs = found; List(); }, look.Token);
        }, () => look?.Cancel());

        Section(into, L.T("On This Network"), null, hubs);
        var address = Line(L.T("192.168.1.20 or hub.example.org"), pair.Address);
        TextInputOptions.SetContentType(address, TextInputContentType.Url);
        TextInputOptions.SetReturnKeyType(address, TextInputReturnKeyType.Go);
        var connect = Act(L.T("Connect"), null, () => Typed(pair), pair.Address.Trim().Length > 0 && !pair.Busy, pair.Busy);
        address.TextChanged += (_, _) =>
        {
            pair.Address = address.Text ?? "";
            connect.IsEnabled = pair.Address.Trim().Length > 0 && !pair.Busy;
        };
        Section(into, L.T("Address"), L.T("The hub shows its address when it starts. Outside your local network it needs https."), Submits(address, () => Typed(pair)), connect);
        Fault(into, pair);
        Section(into, null, L.T("Opens the camera. Point it at the QR code from the hub or from a paired device and tap the link it shows. If it shows only text, copy it and paste it above."),
            Act(L.T("Scan QR Code"), "qrcode.viewfinder", () =>
            {
                if (Platform.Current.OpenCamera()) return;
                pair.Failure = L.T("Open your camera app and point it at the QR code.");
                Write();
            }));
    }

    private void Typed(Pair pair)
    {
        if (pair.Busy || pair.Address.Trim() is not { Length: > 0 } text) return;
        Unfocus();
        if (HubService.ParseLink(text) is { } link)
        {
            pair.Failure = null;
            Confirm(pair, link);
        }
        else Connect(pair, stop => HubService.ProbeAsync(text, stop), null);
    }

    private async void Connect(Pair pair, Func<CancellationToken, Task<HubService.Found>> probe, string? hint)
    {
        if (pair.Busy) return;
        HubService.Found? found = null;
        await Work(pair, async () => found = await probe(pair.Stop.Token));
        if (found is null) return;
        // What it announces on the network is only a hint, so it isn't trusted, but told apart.
        if (hint is not null && found.Pin is { } pin && pin != hint) pair.Failure = L.T("The hub's fingerprint isn't the one it announced. Compare it carefully.");
        Open(L.T("Pair with a Hub"), into => Code(into, pair, found));
    }

    private async Task<bool> Work(Pair pair, Func<Task> work)
    {
        (pair.Busy, pair.Failure) = (true, null);
        Write();
        var done = false;
        try
        {
            await work();
            done = true;
        }
        catch (Exception e) when (!pair.Stop.IsCancellationRequested) { pair.Failure = HubService.Explain(e); }
        catch (Exception) { }
        pair.Busy = false;
        if (!pair.Stop.IsCancellationRequested) Write();
        return done;
    }

    // MARK: Before pairing

    /// <summary>A pairing link: where it leads, what it replaces, whether to share the library, then Pair.</summary>
    private void Confirm(Pair pair, H.PairingUri link) => Open(L.T("Pair with a Hub"), into =>
    {
        Section(into, null, L.T("Pair only with a hub you run yourself. A paired hub sees what this phone plays and can control it."), HubHead(link.HubName ?? "Songless Hub", link.HubUrl));
        if (link.Fingerprint is { } pin) Print(into, pin);
        Answers(into, pair);
        Section(into, null, null, Act(L.T("Pair"), null, () => Finish(pair, link.HubUrl, link.Code, link.Fingerprint), !pair.Busy, pair.Busy));
        Fault(into, pair);
    });

    private void Code(Stack into, Pair pair, HubService.Found found)
    {
        Section(into, null, null, HubHead(found.Name, found.Url));
        if (found.Pin is { } pin) Print(into, pin);
        var field = Line("1234 5678", H.PairingCodes.Format(pair.Code));
        (field.FontSize, field.Height) = (22, 56);
        TextInputOptions.SetContentType(field, TextInputContentType.Digits);
        var go = Act(L.T(found.Pin is null ? "Pair" : "Fingerprint Matches, Pair"), null, () => Finish(pair, found.Url, pair.Code, found.Pin), H.PairingCodes.IsWellFormed(pair.Code) && !pair.Busy, pair.Busy);
        field.TextChanged += (_, _) =>
        {
            var digits = new string([.. (field.Text ?? "").Where(char.IsAsciiDigit).Take(H.PairingCodes.Length)]);
            pair.Code = digits;
            go.IsEnabled = H.PairingCodes.IsWellFormed(digits) && !pair.Busy;
            var shown = digits.Length > 4 ? $"{digits[..4]} {digits[4..]}" : digits;
            if (shown == field.Text) return;
            field.Text = shown;
            field.CaretIndex = shown.Length;
        };
        Section(into, L.T("Pairing Code"), L.T("Make a code on the hub, or on a paired device with Pair a New Device. Each code works once."), field);
        Answers(into, pair);
        Section(into, null, null, go);
        Fault(into, pair);
    }

    private static Control HubHead(string name, Uri url) =>
        Ui.Row(12, HubTile(36), Ui.Column(1, Ui.Text(name, Style.Headline), Ui.Text(url.AbsoluteUri.TrimEnd('/'), Style.Footnote, Look.Secondary)).Grow()).Pad(16, 12, 16, 12);

    private static void Print(Stack into, string pin) => Section(into, L.T("Fingerprint"),
        L.T("Check that the hub shows the same fingerprint. If it doesn't, don't pair: something else answered at this address."),
        Ui.Text(H.Fingerprints.Short(pin), Style.Title3, weight: FontWeight.SemiBold, lines: 2).Do(t => t.FontFamily = FontFamily.Parse("monospace")).Centered().Pad(16, 16, 16, 16));

    private static void Answers(Stack into, Pair pair)
    {
        if (Model.Hub.IsPaired)
            Section(into, null, null, Ui.Row(12, Ui.Icon("exclamationmark.triangle.fill", 20, Look.Solid(Look.Tint("orange"))),
                Ui.Text(L.F("This replaces the pairing with %@.", Model.Hub.HubName), Style.Body, Look.Solid(Look.Tint("orange")), lines: 3).Grow()).Pad(16, 14, 16, 14));
        var name = Line(L.T("Name"), pair.Name);
        name.TextChanged += (_, _) => pair.Name = name.Text ?? "";
        Section(into, L.T("This phone's Name"), null, name);
        Section(into, null, L.T("Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music go to this hub and stay the same on its other devices. You can change this later in Devices & Hub."),
            Switch(L.T("Share Playlists, Plays and More"), pair.Share, on => pair.Share = on));
    }

    private async void Finish(Pair pair, Uri url, string code, string? pin)
    {
        if (pair.Busy) return;
        Unfocus();
        if (!await Work(pair, () => Model.Hub.PairAsync(url, code, pin, pair.Name, pair.Share, pair.Stop.Token))) return;
        Model.Show(L.F("Paired with %@", Model.Hub.HubName), "hifispeaker.2.fill");
        Haptics.Success();
        Sheet.CloseFrom(this);
    }
}
