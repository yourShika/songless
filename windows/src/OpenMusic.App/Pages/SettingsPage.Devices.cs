using OpenMusic.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Devices: pairing with a Songless Hub, and running one in this app.</summary>
public sealed partial class SettingsPage
{
    /// <summary>A <c>songless://pair</c> link the app was opened with; the Devices page fills it in. It never pairs by
    /// itself: Check Hub shows where it leads and what it replaces, and only Pair pairs.</summary>
    internal static string? PendingPairLink { get; set; }

    private StackPanel? _devicesStatus;
    private string _devicesShape = "";

    private static string DevicesSummary() => S.Hub.Host is not null ? T("This PC runs the hub.") : S.Hub.IsSignedIn ? $"{ServerName} · {S.Hub.ServerStatus.Text}" : S.Hub.StatusText;

    private void BuildDevicesPage()
    {
        var hub = S.Hub;
        var server = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        Body.Children.Add(server);
        var intro = new TextBlock
        {
            Text = T("Pair your devices with a Songless Hub to see what each one plays, control it from here, and move playback between them. The hub runs on a computer of yours."),
            Style = Ui.Style("OpenMusicSecondaryTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 8),
        };
        Body.Children.Add(intro);
        if (!hub.IsAllowed)
        {
            Body.Children.Add(Card("", T("Devices"), hub.StatusText, null));
            AddLockSection();
            return;
        }
        _devicesStatus = new StackPanel { Spacing = 4 };
        Body.Children.Add(_devicesStatus);
        // Signed in to a server there is nothing to pair with, so a link that was opened waits for nothing.
        if (hub.IsSignedIn) PendingPairLink = null;
        var pairHeader = Header("");
        var pair = new StackPanel();
        pair.Children.Add(pairHeader);
        pair.Children.Add(PairCard());
        var serverCaption = "";
        void Refresh()
        {
            var caption = hub.IsSignedIn ? $"{hub.ServerStatus.Text} · {F("This PC is {0}", HubService.ThisDevice(S.Settings).Name)}"
                : T("Keeps your playlists the same on all devices, even with your PC off.");
            if (caption != serverCaption)
            {
                serverCaption = caption;
                server.Children.Clear();
                var row = NavCard("\uE753", ServerName, caption, () => ShellPage.Current.Navigate("settings", "server"));
                AutomationProperties.SetAutomationId(row, "SettingsServer");
                server.Children.Add(row);
            }
            intro.Visibility = pair.Visibility = hub.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
            pairHeader.Text = hub.IsPaired ? T("Pair With Another Hub") : T("Pair With a Hub");
            var shape = $"{hub.IsSignedIn}|{hub.IsLibraryOnly}|{hub.CanManageDevices}|{hub.IsPaired}|{hub.SharesLibrary}|{hub.FollowsSession}|{hub.State}|{hub.StatusText}|{hub.Host is not null}|{hub.IsStartingHost}|{hub.HostError}|{string.Join(",", hub.Devices.Select(d => d.Id + d.Online + d.Syncing + d.Name))}|{hub.Address}|{hub.AwayAddress}|{string.Join("\n", hub.TooLargeToShare)}";
            if (shape == _devicesShape) return;
            _devicesShape = shape;
            BuildDevicesStatus();
        }
        _devicesShape = "";
        Refresh();
        hub.Changed += Refresh;
        Unloaded += (_, _) => hub.Changed -= Refresh;

        Body.Children.Add(pair);

        Body.Children.Add(Header(T("This PC")));
        Body.Children.Add(HostCard());

        AddLockSection();
    }

    private void BuildDevicesStatus()
    {
        var hub = S.Hub;
        var panel = _devicesStatus!;
        panel.Children.Clear();
        if (hub.Credentials is not { } credentials)
        {
            panel.Children.Add(Card("", T("Not Paired"), T("Enter the address and code your hub shows, or paste its pairing link."), null, "HubStatus"));
            return;
        }
        if (!hub.IsSignedIn) panel.Children.Add(PairedCard(credentials));
        var share = Toggle(hub.SharesLibrary, on => hub.SetSharesLibrary(on), "HubShareLibrary");
        var shareText = hub.SharesLibrary
            ? T("Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub.")
            : T("Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this PC.");
        if (hub.TooLargeToShare is { Count: > 0 } tooLarge) shareText += "\n" + F("Too large for the hub, only on this PC: {0}", string.Join(", ", tooLarge));
        panel.Children.Add(Card("\uE8F1", T("Share Playlists, Plays and More"), shareText, share, "HubShareCard"));
        panel.Children.Add(Card("\uE72C", T("Continue on Every Device"),
            T("What you heard last on another device is ready here when nothing plays: the same song, place and queue. Play goes on from there."),
            Toggle(hub.FollowsSession, on => hub.FollowsSession = on, "HubFollowSwitch"), "HubFollowCard"));
        panel.Children.Add(Card("\uE896", T("Get What’s Saved From Your Devices"),
            T("At home, what is already saved on another device comes from there instead of from the internet: downloads and played songs, lyrics, Canvas clips, playlists and albums. Your other devices get what this PC has. Nothing from a Private Session."),
            Toggle(S.Settings.Values.SongsFromDevices, on =>
            {
                S.Settings.Values.SongsFromDevices = on;
                S.Settings.Save();
            }, "HubSongsSwitch"), "HubSongsCard"));
        var others = hub.OtherDevices;
        if (hub.IsLibraryOnly)
        {
            panel.Children.Add(Card("\uE772", T("Your Devices"), T("Away from home, your server only syncs. At home you can play on your other devices again."), null, "HubDevices"));
        }
        else if (hub.IsSignedIn && hub.CanManageDevices)
        {
            panel.Children.Add(Card("\uE772", T("Pair a New Device"), "", Accent(T("Pair a New Device"), "HubNewDevice", ShowPairingCodeAsync), "HubNewDeviceCard"));
            foreach (var device in others.OrderBy(d => d.Name)) panel.Children.Add(DeviceRow(device));
        }
        else if (others.Count > 0)
        {
            var list = new StackPanel { Spacing = 2 };
            foreach (var d in others.OrderByDescending(d => d.Online).ThenBy(d => d.Name))
                list.Children.Add(Caption($"{d.Name} · {SeenText(d)}"));
            panel.Children.Add(Card("", T("Your Devices"), list, null, "HubDevices"));
        }
    }

    /// <summary>The hub this PC is paired with.</summary>
    private static Grid PairedCard(HubCredentials credentials)
    {
        var hub = S.Hub;
        var forget = Plain(T("Forget"), "HubForget", async () =>
        {
            // As on the iPhone and Android: off the hub too, or only here (then it stays in the hub's list, and pairing again
            // adds it a second time).
            var dialog = new ContentDialog
            {
                Title = F("Forget {0}?", hub.HubName),
                Content = T("Your other devices stay paired. To use the hub here again, pair with a new code."),
                PrimaryButtonText = T("Remove This PC from the Hub"),
                SecondaryButtonText = T("Only Forget the Hub Here"),
                CloseButtonText = T("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            switch (await Dialogs.ShowAsync(dialog))
            {
                case ContentDialogResult.Primary: await hub.ForgetAsync(removeFromHub: true); break;
                case ContentDialogResult.Secondary: await hub.ForgetAsync(removeFromHub: false); break;
            }
        });
        var details = new StackPanel { Spacing = 2 };
        details.Children.Add(Caption(hub.StatusText));
        details.Children.Add(Caption($"{(hub.Address ?? credentials.HubUrl).ToString().TrimEnd('/')} · {F("This PC is {0}", HubService.ThisDevice(S.Settings).Name)}"));
        // I10: the hub from anywhere, through the owner's own Tailscale network (WelcomeData.AwayUrls).
        details.Children.Add(Caption(hub.AwayAddress is { } away ? $"{T("Away from Home")}: Tailscale · {away.Host}"
            : credentials.InternetUrl is { } internet ? $"{T("Away from Home")}: {internet.Host}"
            : T("Away from home Songless reaches the hub through Tailscale: install it on this device and on the hub's computer and sign in to the same account.")));
        if (credentials.Fingerprint is { } fp) details.Children.Add(CertificateLink(fp));
        return Card("", hub.HubName.Length > 0 ? hub.HubName : T("Songless Hub"), details, forget, "HubStatus");
    }

    private static string SeenText(H.DeviceView device) => device.Online ? T("Online")
        : device.Syncing == true ? T("Away from Home")
        : F("Last seen {0}", DateTimeOffset.FromUnixTimeMilliseconds(device.LastSeenAt).LocalDateTime.ToString("g"));

    /// <summary>Another device, with Remove.</summary>
    private static Grid DeviceRow(H.DeviceView device)
    {
        var remove = Plain(T("Remove"), $"HubRemove-{Controls.DevicesView.Id(device.Name)}", () =>
        {
            S.Hub.RemoveDevice(device.Id);
            return Task.CompletedTask;
        });
        return Card(Controls.DevicesView.Glyph(device.Kind), device.Name, SeenText(device), remove);
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    /// <summary>The pin as people compare it, the way the hub shows it (<c>AB12 CD34 EF56 7890</c>).</summary>
    internal static string FormatFingerprint(string fingerprint) => H.Fingerprints.Short(fingerprint);

    /// <summary>The hub's certificate, one click away: only needed to compare when pairing by hand.</summary>
    private static HyperlinkButton CertificateLink(string fingerprint)
    {
        var text = new TextBlock
        {
            Text = F("Certificate {0}", FormatFingerprint(fingerprint)),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
        };
        var note = new TextBlock
        {
            Text = T("Your hub shows the same certificate. Pairing checks it for you."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
        };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(text);
        panel.Children.Add(note);
        var link = new HyperlinkButton { Content = T("Certificate"), Padding = new Thickness(0, 2, 0, 2) };
        Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.SetAttachedFlyout(link, new Flyout { Content = panel });
        link.Click += (_, _) => Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(link);
        AutomationProperties.SetAutomationId(link, "HubCertificate");
        return link;
    }

    /// <summary>Address and code (or a pasted or opened link), then Check Hub: the hub's certificate to compare, the
    /// pairing it replaces and whether to share the library (off by default); then Pair. Nothing pairs before Pair is
    /// clicked, a link included.</summary>
    private FrameworkElement PairCard()
    {
        var address = new TextBox { Header = T("Hub address or pairing link"), PlaceholderText = "https://192.168.1.20:7843", MinWidth = 320 };
        var code = new TextBox { Header = T("Pairing Code"), PlaceholderText = "1234 5678", Width = 160 };
        AutomationProperties.SetAutomationId(address, "HubAddress");
        AutomationProperties.SetAutomationId(code, "HubCode");
        var fingerprint = new TextBlock { Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(fingerprint, "HubFingerprint");
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };
        // Shown after Check Hub: what pairing means, and the pairing it replaces.
        var confirm = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = false };
        AutomationProperties.SetAutomationId(confirm, "HubPairConfirm");
        var share = new CheckBox { Content = T("Share Playlists, Plays and More"), IsChecked = false };
        AutomationProperties.SetAutomationId(share, "HubPairShare");
        var shareNote = Caption(T("Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music go to this hub and stay the same on its other devices."));
        Uri? confirmedUrl = null;
        var found = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        string? checkedPin = null;
        Uri? checkedUrl = null;
        H.PairingUri? link = null;

        Button? pair = null;
        void Reset()
        {
            checkedPin = null;
            checkedUrl = null;
            confirmedUrl = null;
            confirm.IsOpen = false;
            fingerprint.Visibility = Visibility.Collapsed;
            if (pair is not null) pair.Content = T("Check Hub");
            error.IsOpen = false;
        }
        void ReadAddress()
        {
            link = H.PairingUri.TryParse(address.Text, out var parsed) ? parsed : null;
            code.IsEnabled = link is null;
            if (link is not null) code.Text = H.PairingCodes.Format(link.Code);
        }
        address.TextChanged += (_, _) =>
        {
            Reset();
            ReadAddress();
        };
        // A link the app was opened with: filled in and read here (before, the box only showed it and Check Hub said
        // "Enter the hub's address"), then Check Hub and Pair as for a pasted one.
        if (PendingPairLink is { } pending)
        {
            address.Text = pending;
            PendingPairLink = null;
            ReadAddress();
        }

        pair = Accent(T("Check Hub"), "HubPair", async () =>
        {
            error.IsOpen = false;
            var url = link?.HubUrl ?? ParseHubUrl(address.Text);
            if (url is null)
            {
                Fail(T("Enter the hub's address, like https://192.168.1.20:7843, or paste its songless://pair link."));
                return;
            }
            var normalized = H.PairingCodes.Normalize(link?.Code ?? code.Text);
            if (!H.PairingCodes.IsWellFormed(normalized))
            {
                Fail(T("The pairing code has 8 digits."));
                return;
            }
            try
            {
                // Step 1: read the certificate the hub presents, for the user to compare with what the hub shows. A
                // certificate Windows trusts (a hub behind Tailscale Serve or Caddy) needs no comparing and isn't pinned:
                // it's renewed with a new key now and then, and a pin would refuse the hub from then on (PROTOCOL.md:
                // "Normal system trust … No pin."). The iPhone and Android ask the system first too.
                if (url.Scheme == "https" && checkedUrl != url && link?.Fingerprint is null && await SystemTrustsAsync(url))
                {
                    fingerprint.Text = T("Windows trusts this hub's certificate, so there's nothing to compare.");
                    fingerprint.Visibility = Visibility.Visible;
                    checkedPin = null;
                    checkedUrl = url;
                }
                if (url.Scheme == "https" && checkedUrl != url)
                {
                    var pin = await HubPairing.FetchPinAsync(url);
                    var matches = link?.Fingerprint is not { } expected ? (bool?)null : expected == pin;
                    fingerprint.Text = matches switch
                    {
                        true => F("Certificate {0}. It matches the pairing link.", FormatFingerprint(pin)),
                        false => F("Certificate {0}. It does NOT match the pairing link: someone may be in between. Don't pair.", FormatFingerprint(pin)),
                        null => F("Certificate {0}. Compare it with the one your hub shows, then pair.", FormatFingerprint(pin)),
                    };
                    fingerprint.Visibility = Visibility.Visible;
                    // A certificate that doesn't match the link is never kept: every click checks again and stops here,
                    // so it can't go on to the confirmation and Pair.
                    if (matches == false)
                    {
                        confirmedUrl = null;
                        confirm.IsOpen = false;
                        pair!.Content = T("Check Hub");
                        return;
                    }
                    checkedPin = pin;
                    checkedUrl = url;
                }
                // Step 2: say where this leads and what it replaces; only the next click (Pair) pairs.
                if (confirmedUrl != url)
                {
                    confirmedUrl = url;
                    var name = link?.HubName is { Length: > 0 } n ? n : T("Songless Hub");
                    confirm.Title = F("Pair with {0} at {1}?", name, url.GetLeftPart(UriPartial.Authority));
                    var current = S.Hub.HubName.Length > 0 ? S.Hub.HubName : T("Songless Hub");
                    var replaces = S.Hub.IsPaired ? F("This replaces the pairing with {0}.", current) + " " : "";
                    confirm.Message = replaces + T("Pair only with a hub you run yourself. A paired hub sees what this PC plays and can control it.");
                    confirm.IsOpen = true;
                    pair!.Content = T("Pair");
                    return;
                }
                // Step 3: pair, pinning what the link says when it carries a fingerprint (as the iPhone does), else
                // the certificate just compared (none over plain http or for a certificate Windows trusts).
                var pinned = url.Scheme == "https" ? link?.Fingerprint ?? checkedPin : null;
                await S.Hub.PairAsync(url, normalized, pinned, share.IsChecked == true);
                address.Text = "";
                code.Text = "";
                share.IsChecked = false;
                Reset();
            }
            catch (HubException e)
            {
                Fail(e.Code == H.ErrorCodes.InvalidCode ? T("That code didn't work. Codes work once and for 5 minutes; make a new one on the hub.") : e.Message);
            }
            catch (Exception e)
            {
                Fail(F("Couldn't reach the hub. {0}", e.Message));
            }
        });

        // Whether the hub answers with a certificate Windows accepts. Any other failure is left to the pin's check.
        static async Task<bool> SystemTrustsAsync(Uri url)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await Task.Run(() => HubPairing.GetInfoAsync(url, null, limit.Token), limit.Token);
                return true;
            }
            catch (Exception e) when (e is HttpRequestException or HubException or OperationCanceledException or System.Text.Json.JsonException)
            {
                return false;
            }
        }

        void Fail(string message)
        {
            error.Message = message;
            error.IsOpen = true;
            error.Visibility = Visibility.Visible;
        }

        var browse = Plain(T("Find on This Network"), "HubBrowse", async () =>
        {
            found.Children.Clear();
            try
            {
                var hubs = await HubDiscovery.BrowseAsync(TimeSpan.FromSeconds(3));
                if (hubs.Count == 0) found.Children.Add(Caption(T("No hub answered on this network.")));
                foreach (var h in hubs)
                {
                    var b = new HyperlinkButton { Content = h.InstanceName };
                    b.Click += (_, _) =>
                    {
                        address.Text = h.Url.ToString().TrimEnd('/');
                        code.Focus(FocusState.Programmatic);
                    };
                    found.Children.Add(b);
                }
            }
            catch (Exception e)
            {
                found.Children.Add(Caption(e.Message));
            }
            found.Visibility = found.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        });

        var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        fields.Children.Add(address);
        fields.Children.Add(code);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(pair);
        buttons.Children.Add(browse);
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(fields);
        stack.Children.Add(fingerprint);
        stack.Children.Add(confirm);
        var shareRow = new StackPanel();
        shareRow.Children.Add(share);
        shareRow.Children.Add(shareNote);
        stack.Children.Add(shareRow);
        stack.Children.Add(buttons);
        // Only as high as what they say: empty they would leave a gap.
        found.Visibility = error.Visibility = Visibility.Collapsed;
        error.Closed += (_, _) => error.Visibility = Visibility.Collapsed;
        stack.Children.Add(found);
        stack.Children.Add(error);
        return new Border { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(16), Child = stack };
    }

    private static Uri? ParseHubUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return null;
        // The hub's own port at home; behind a name on the internet it is the usual one.
        if (url.IsDefaultPort && !text.Contains($":{url.Port}", StringComparison.Ordinal) && LocalNetwork.IsLocal(url)) url = new UriBuilder(url) { Port = H.HubProtocol.DefaultPort }.Uri;
        return url;
    }

    private FrameworkElement HostCard()
    {
        var hub = S.Hub;
        var panel = new StackPanel { Spacing = 4 };
        void Build()
        {
            panel.Children.Clear();
            var toggle = Toggle(S.Settings.Values.HubHost && !hub.IsSignedIn, async on =>
            {
                await hub.SetHostingAsync(on);
            }, "HubHostSwitch");
            toggle.IsEnabled = !hub.IsStartingHost && !hub.IsSignedIn;
            panel.Children.Add(Card("", T("Run the hub on this PC"),
                hub.IsSignedIn ? T("Sign out of Songless Server to run the hub on this PC.")
                    : T("Your other devices pair with this PC and find it on your network. It runs while Songless is open."), toggle));
            if (hub.IsSignedIn) return;
            var firewall = new InfoBar
            {
                Severity = InfoBarSeverity.Informational,
                IsClosable = false,
                IsOpen = true,
                Title = T("Windows Firewall"),
                Message = T("The first time the hub starts, Windows asks whether Songless may accept connections. Allow it on private networks (your home Wi-Fi) so your iPhone can reach this PC. Songless doesn't change firewall settings itself; if you said no, allow Songless in Windows Security › Firewall."),
            };
            panel.Children.Add(firewall);
            if (hub.HostError is { } why)
            {
                var again = Plain(T("Try Again"), "HubHostRetry", hub.RetryHostAsync);
                again.IsEnabled = !hub.IsStartingHost;
                panel.Children.Add(new InfoBar
                {
                    Severity = InfoBarSeverity.Error,
                    IsClosable = false,
                    IsOpen = true,
                    Title = T("The hub didn't start"),
                    Message = hub.WillRetryHost ? $"{why} {T("Songless tries again shortly.")}" : why,
                    ActionButton = again,
                });
            }
            if (hub.Host is { } host)
            {
                var details = new StackPanel { Spacing = 2 };
                details.Children.Add(Caption($"{(host.PublicUrl ?? host.LocalUrl).ToString().TrimEnd('/')} · {host.Info.Name}"));
                if (host.Fingerprint is { } fp) details.Children.Add(CertificateLink(fp));
                var newDevice = Accent(T("Pair a New Device"), "HubNewDevice", ShowPairingCodeAsync);
                panel.Children.Add(Card("", T("Pair a New Device"), details, newDevice, "HubHostCard"));
                foreach (var device in host.Devices.Where(d => d.Id != hub.DeviceId).OrderBy(d => d.Name)) panel.Children.Add(DeviceRow(device));
            }
        }
        var shape = "";
        void Refresh()
        {
            var now = $"{hub.IsSignedIn}|{hub.Host?.PublicUrl}|{hub.Host is not null}|{hub.IsStartingHost}|{hub.HostError}|{hub.WillRetryHost}|{string.Join(",", hub.Host?.Devices.Select(d => d.Id + d.Online) ?? [])}";
            if (now == shape) return;
            shape = now;
            Build();
        }
        Refresh();
        hub.Changed += Refresh;
        Unloaded += (_, _) => hub.Changed -= Refresh;
        return panel;
    }

    /// <summary>The 8-digit code, big, and the pairing link as a QR code for the iPhone's camera.</summary>
    private async Task ShowPairingCodeAsync()
    {
        H.PairingCodeData? code;
        try
        {
            code = await S.Hub.CreatePairingCodeAsync();
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            ShellPage.Current.ShowNotice(HubService.Explain(e, null), InfoBarSeverity.Warning);
            return;
        }
        if (code is null) return;
        var content = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = H.PairingCodes.Format(code.Code),
            FontSize = 40,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 120,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsTextSelectionEnabled = true,
        });
        if (code.Uri is { } uri)
        {
            var qr = new Image { Width = 220, Height = 220, Source = await QrImageAsync(uri) };
            AutomationProperties.SetName(qr, T("Pairing QR code"));
            content.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(10), CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center, Child = qr });
        }
        content.Children.Add(new TextBlock
        {
            Text = T("On the iPhone: Settings › Devices & Hub › Pair with a Hub, then scan this code or type the numbers. The code works once, for 5 minutes."),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            Style = Ui.Style("OpenMusicSecondaryTextStyle"),
        });
        if (code.Fingerprint is { } fp) content.Children.Add(CertificateLink(fp));
        var dialog = new ContentDialog
        {
            Title = T("Pair a New Device"),
            Content = content,
            CloseButtonText = T("Done"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (code.Uri is { } link)
        {
            dialog.SecondaryButtonText = T("Copy Link");
            dialog.SecondaryButtonClick += (_, args) =>
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(link);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                args.Cancel = true;
            };
        }
        await Dialogs.ShowAsync(dialog);
    }

    internal static async Task<BitmapImage> QrImageAsync(string text)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        await image.SetSourceAsync(stream);
        return image;
    }
}
