using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Sync;
using OpenMusic.Sync;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Your other devices: what each plays and where it is (live), Play Here (pull this device's playback to this PC), Play
/// on (push this PC's playback there), and remote controls for a device that's playing. Used in the now-playing bar's
/// Devices flyout and on the Devices page. A one-second tick runs only while it's on screen.
/// </summary>
public sealed partial class DevicesView : UserControl
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly DispatcherQueueTimer _tick;
    private readonly Dictionary<DeviceId, TextBlock> _positions = [];
    private string _shape = "";
    private bool _compact;

    public DevicesView()
    {
        Content = _list;
        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            if (App.Services.Sync is { } sync) sync.PropertyChanged += Sync_PropertyChanged;
            App.Services.Hub.Changed += Hub_Changed;
            Rebuild(force: true);
            _tick.Start();
        };
        Unloaded += (_, _) =>
        {
            _tick.Stop();
            if (App.Services.Sync is { } sync) sync.PropertyChanged -= Sync_PropertyChanged;
            App.Services.Hub.Changed -= Hub_Changed;
        };
    }

    private void Hub_Changed() => Rebuild();

    /// <summary>Flyout size: narrower rows.</summary>
    public bool Compact
    {
        get => _compact;
        set { _compact = value; Width = value ? 420 : double.NaN; }
    }

    private void Sync_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Rebuild();

    private void Tick()
    {
        foreach (var (id, label) in _hubPositions)
            if (App.Services.Hub.StateOf(id) is { } state) label.Text = HubPositionText(state);
        if (App.Services.Sync is not { } sync) return;
        foreach (var (id, label) in _positions) label.Text = PositionText(sync, id);
        Rebuild();
    }

    private static string PositionText(SyncHub sync, DeviceId id)
    {
        if (!sync.Service.Playback.TryGetValue(id, out var row)) return "";
        var position = sync.Coordinator.LivePosition(id) ?? 0;
        var duration = row.Anchor.DurationMs is { } ms ? ms / 1000 : row.Track?.Duration;
        var state = sync.Coordinator.EffectiveAnchor(row).IsPlaying ? Strings.T("Playing") : Strings.T("Paused");
        return duration is { } d ? $"{state} · {Format.Time(position)} / {Format.Time(d)}" : $"{state} · {Format.Time(position)}";
    }

    private void Rebuild(bool force = false)
    {
        var sync = App.Services.Sync;
        if (sync is null)
        {
            BuildHub(force);
            return;
        }
        // Rebuild only when what's listed changed (devices, tracks, online state), not every tick.
        var shape = sync is null ? "none" : string.Join(";", new[] { $"{sync.Account.IsSignedIn}{sync.Service.IsRegistered}{sync.Coordinator.Phase}|{App.Services.Player.Current?.Id}{App.Services.Player.IsPlaying}" }
            .Concat(sync.Service.OtherDevices.Select(d => $"{d.Id.Value}|{d.Name}|{sync.Service.IsOnline(d)}|{(sync.Service.Playback.TryGetValue(d.Id, out var r) ? (r.Track?.Id ?? "sealed") + r.Anchor.IsPlaying : "-")}")));
        if (!force && shape == _shape) return;
        _shape = shape;
        _list.Children.Clear();
        _positions.Clear();
        if (_compact) _list.Children.Add(new TextBlock { Text = Strings.T("Devices"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 4) });
        if (sync is null)
        {
            if (App.Services.Options.DemoSync) BuildPreview();
            else _list.Children.Add(Secondary(Strings.F("{0} Sync isn't on in demo runs.", ProductInfo.Name)));
            return;
        }
        if (!sync.Account.IsSignedIn)
        {
            _list.Children.Add(Secondary(Strings.F("Sign in to {0} to play on your Mac and iPhone, and to pick up what they play.", ProductInfo.Name)));
            var signIn = new Button { Content = Strings.T("Sign In"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], Margin = new Thickness(0, 4, 0, 0) };
            AutomationProperties.SetAutomationId(signIn, "DevicesSignIn");
            signIn.Click += async (_, _) => await ShellPage.Current.SignInToOpenMusicAsync();
            _list.Children.Add(signIn);
            return;
        }
        if (!sync.Service.IsRegistered)
        {
            _list.Children.Add(Secondary(sync.ConnectFailure is { } why ? Strings.F("Not connected: {0}", why) : Strings.T("Connecting…")));
            return;
        }
        var player = App.Services.Player;
        var cards = CardPanel();
        cards.Children.Add(DeviceCard(Glyph(DevicePlatform.Windows), Strings.F("{0} (this PC)", sync.Service.DeviceInfo.Name),
            player.Current is { } t ? $"{(player.IsPlaying ? Strings.T("Playing") : Strings.T("Paused"))} · {t.DisplayTitle}" : Strings.T("Not playing"), null, []));
        var others = sync.Service.OtherDevices.OrderByDescending(d => sync.Service.IsOnline(d)).ThenByDescending(d => d.LastSeenAt).ToList();
        if (others.Count == 0)
        {
            _list.Children.Add(Secondary(Strings.F("Your other devices show up here once {0} on them is signed in to the same account.", ProductInfo.Name)));
            return;
        }
        foreach (var device in others) cards.Children.Add(Device(sync, device));
    }

    private readonly Dictionary<string, TextBlock> _hubPositions = [];

    /// <summary>Where the device cards go: the flyout's list, or two columns on the (wider) Devices page.</summary>
    private Panel CardPanel()
    {
        if (_compact) return _list;
        var grid = new Pages.WrapGrid { ItemWidth = 420, Spacing = 8, Stretch = true };
        _list.Children.Add(grid);
        return grid;
    }

    private string HubPositionText(Songless.Hub.Protocol.PlaybackState state)
    {
        var position = App.Services.Hub.LivePosition(state);
        var label = state.IsPlaying ? Strings.T("Playing") : Strings.T("Paused");
        return state.Track?.DurationMs is { } ms ? $"{label} · {Format.Time(position)} / {Format.Time(ms / 1000.0)}" : $"{label} · {Format.Time(position)}";
    }

    /// <summary>Your devices on the Songless Hub: this PC, then the others with what each plays, Continue on This PC,
    /// Play on …, and a remote for one that plays.</summary>
    private void BuildHub(bool force)
    {
        var hub = App.Services.Hub;
        var player = App.Services.Player;
        var shape = $"{hub.IsAllowed}{hub.IsPaired}{hub.State}|{hub.ActiveDeviceId}|{player.Current?.Id}{player.IsPlaying}|{hub.LastError}|"
            + string.Join(";", hub.OtherDevices.Select(d => $"{d.Id}|{d.Name}|{d.Online}|{(hub.StateOf(d.Id) is { } s ? s.Track?.Id + s.IsPlaying : "-")}"));
        if (!force && shape == _shape) return;
        _shape = shape;
        _list.Children.Clear();
        _hubPositions.Clear();
        if (_compact) _list.Children.Add(new TextBlock { Text = Strings.T("Devices"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 4) });
        if (!hub.IsPaired && App.Services.Options.DemoSync)
        {
            BuildPreview();
            return;
        }
        if (!hub.IsAllowed || !hub.IsPaired)
        {
            _list.Children.Add(Secondary(hub.IsAllowed
                ? Strings.T("Pair this PC with a Songless Hub to play on your iPhone and pick up what it plays. The hub can run on this PC.")
                : hub.StatusText));
            if (hub.IsAllowed)
            {
                var setUp = new Button { Content = Strings.T("Set Up Devices…"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], Margin = new Thickness(0, 4, 0, 0) };
                AutomationProperties.SetAutomationId(setUp, "DevicesSetUp");
                setUp.Click += (_, _) =>
                {
                    ShellPage.Current.CloseDevices();
                    ShellPage.Current.Navigate("settings", "devices");
                };
                _list.Children.Add(setUp);
            }
            return;
        }
        if (!hub.IsConnected)
        {
            _list.Children.Add(Secondary(hub.StatusText));
            return;
        }
        var me = HubService.ThisDevice(App.Services.Settings).Name;
        var mine = DeviceCard("\uE770", Strings.F("{0} (this PC)", me),
            player.Current is { } t ? $"{(player.IsPlaying ? Strings.T("Playing") : Strings.T("Paused"))} · {t.DisplayTitle}" : Strings.T("Not playing"), null, []);
        var cards = CardPanel();
        cards.Children.Add(mine);
        var others = hub.OtherDevices.OrderByDescending(d => d.Online).ThenByDescending(d => d.LastSeenAt).ToList();
        if (others.Count == 0)
        {
            _list.Children.Add(Secondary(Strings.T("Your other devices show up here once they're paired with the same hub.")));
            return;
        }
        foreach (var device in others) cards.Children.Add(HubDevice(hub, device));
        if (hub.LastError is { } why) _list.Children.Add(Secondary(why));
    }

    private FrameworkElement HubDevice(HubService hub, Songless.Hub.Protocol.DeviceView device)
    {
        var state = hub.StateOf(device.Id);
        var player = App.Services.Player;
        var detail = state?.Track is { } t ? $"{OpenMusic.Core.Support.TitleNoise.Display(t.Title)} · {string.Join(", ", t.Artists.Select(a => a.Name))}" : device.Online ? Strings.T("Not playing") : Strings.T("Offline");
        var buttons = new List<FrameworkElement>();
        var idPart = Id(device.Name);
        if (state?.Track is not null && device.Online)
        {
            var here = new Button { Content = ContinueHereLabel, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            AutomationProperties.SetAutomationId(here, $"PlayHere-{idPart}");
            here.Click += async (_, _) =>
            {
                here.IsEnabled = false;
                if (await hub.TransferAsync(device.Id, hub.DeviceId!)) ShellPage.Current.CloseDevices();
                else here.IsEnabled = true;
            };
            buttons.Add(here);
        }
        if (device.Online && player.Current is not null)
        {
            var send = new Button { Content = HubPlayOnLabel(device) };
            AutomationProperties.SetName(send, Strings.F("Play on {0}", device.Name));
            AutomationProperties.SetAutomationId(send, $"SendTo-{idPart}");
            send.Click += async (_, _) =>
            {
                send.IsEnabled = false;
                if (await hub.TransferAsync(hub.DeviceId!, device.Id)) ShellPage.Current.CloseDevices();
                else send.IsEnabled = true;
            };
            buttons.Add(send);
        }
        FrameworkElement? remote = null;
        if (state?.Track is not null && device.Online)
        {
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            controls.Children.Add(HubRemoteButton(hub, device, "\uE892", Strings.T("Previous"), Songless.Hub.Protocol.CommandKinds.Previous));
            controls.Children.Add(state.IsPlaying
                ? HubRemoteButton(hub, device, "\uE769", Strings.T("Pause"), Songless.Hub.Protocol.CommandKinds.Pause)
                : HubRemoteButton(hub, device, "\uE768", Strings.T("Play"), Songless.Hub.Protocol.CommandKinds.Play));
            controls.Children.Add(HubRemoteButton(hub, device, "\uE893", Strings.T("Next"), Songless.Hub.Protocol.CommandKinds.Next));
            remote = controls;
        }
        var glyph = device.Kind switch
        {
            Songless.Hub.Protocol.DeviceKinds.IPhone or Songless.Hub.Protocol.DeviceKinds.Android => "\uE8EA",
            Songless.Hub.Protocol.DeviceKinds.IPad => "\uE70A",
            Songless.Hub.Protocol.DeviceKinds.Mac => "\uE7F8",
            _ => "\uE770",
        };
        // A phone paused in the background is put to sleep by iOS and drops off the hub: nothing can wake it from here.
        if (!device.Online && state?.Track is not null)
            buttons.Add(new TextBlock
            {
                Text = Strings.F("Not reachable right now. Open {0} on it to play there again.", OpenMusic.Core.ProductInfo.Name),
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 300,
            });
        var card = DeviceCard(glyph, device.Name + (device.Id == hub.ActiveDeviceId ? $" · {Strings.T("Active")}" : ""), detail, remote, buttons);
        if (state?.Track is not null)
        {
            var position = new TextBlock { Text = HubPositionText(state), Style = Ui.Style("OpenMusicSecondaryCaptionStyle") };
            AutomationProperties.SetAutomationId(position, $"Position-{idPart}");
            _hubPositions[device.Id] = position;
            ((StackPanel)((Grid)card.Child).Children[1]).Children.Insert(2, position);
        }
        AutomationProperties.SetName(card, device.Name);
        return card;
    }

    private static string HubPlayOnLabel(Songless.Hub.Protocol.DeviceView device) => device.Kind switch
    {
        Songless.Hub.Protocol.DeviceKinds.IPhone => Strings.T("Play on iPhone"),
        Songless.Hub.Protocol.DeviceKinds.Mac => Strings.T("Play on Mac"),
        Songless.Hub.Protocol.DeviceKinds.Pc => Strings.T("Play on PC"),
        _ => Strings.F("Play on {0}", Short(device.Name)),
    };

    private static Button HubRemoteButton(HubService hub, Songless.Hub.Protocol.DeviceView device, string glyph, string label, string kind)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] };
        AutomationProperties.SetName(button, $"{label} · {device.Name}");
        AutomationProperties.SetAutomationId(button, $"Remote{kind}-{Id(device.Name)}");
        ToolTipService.SetToolTip(button, $"{label} · {device.Name}");
        button.Click += async (_, _) => await hub.RemoteAsync(device.Id, kind);
        return button;
    }

    /// <summary><c>--demo --demo-sync</c> (screenshots): made-up devices, as the Mac's SyncHub.preview. Buttons do nothing.</summary>
    private void BuildPreview()
    {
        var player = App.Services.Player;
        var cards = CardPanel();
        cards.Children.Add(DeviceCard(Glyph(DevicePlatform.Windows), Strings.F("{0} (this PC)", "Riley's PC"),
            player.Current is { } t ? $"{(player.IsPlaying ? Strings.T("Playing") : Strings.T("Paused"))} · {t.DisplayTitle}" : Strings.T("Not playing"), null, []));
        foreach (var (name, platform, title, artist, playing, at, length) in new[]
        {
            ("Riley's iPhone", DevicePlatform.Ios, "One More Time", "Daft Punk", true, 83.0, 320.0),
            ("Riley's MacBook Pro", DevicePlatform.Mac, "Digital Love", "Daft Punk", false, 41.0, 301.0),
        })
        {
            var here = new Button { Content = ContinueHereLabel, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var send = new Button { Content = PlayOnLabel(platform) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var glyph in new[] { "\uE892", playing ? "\uE769" : "\uE768", "\uE893" })
                controls.Children.Add(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] });
            var card = DeviceCard(Glyph(platform), name, $"{title} · {artist}", controls, [here, send]);
            ((StackPanel)((Grid)card.Child).Children[1]).Children.Insert(2, new TextBlock
            {
                Text = $"{(playing ? Strings.T("Playing") : Strings.T("Paused"))} · {Format.Time(at)} / {Format.Time(length)}",
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
            });
            cards.Children.Add(card);
        }
    }

    /// <summary>The two handoff buttons name where the music goes: "Continue on This PC" pulls the other device's song
    /// here, "Play on iPhone" sends this PC's there.</summary>
    public static string ContinueHereLabel => Strings.T("Continue on This PC");

    public static string PlayOnLabel(DevicePlatform platform) => platform switch
    {
        DevicePlatform.Ios => Strings.T("Play on iPhone"),
        DevicePlatform.Mac => Strings.T("Play on Mac"),
        _ => Strings.T("Play on PC"),
    };

    private FrameworkElement Device(SyncHub sync, SyncDevice device)
    {
        var online = sync.Service.IsOnline(device);
        var busy = sync.Coordinator.Phase is HandoffPhase.Pulling p && p.From == device.Id || sync.Coordinator.Phase is HandoffPhase.Pushing q && q.To == device.Id;
        sync.Service.Playback.TryGetValue(device.Id, out var row);
        // Without the vault key this PC sees that another device plays, not what (sealed content).
        var detail = row switch
        {
            { Track: { } t } => $"{t.DisplayTitle} · {t.ArtistLine}",
            not null => sync.Coordinator.EffectiveAnchor(row).IsPlaying ? Strings.F("Playing on {0}", device.Name) : Strings.F("Paused on {0}", device.Name),
            null => online ? Strings.T("Not playing") : Strings.T("Offline"),
        };
        var buttons = new List<FrameworkElement>();
        // A finished handoff: this PC plays the song the device has paused, so there's nothing to continue.
        var player = App.Services.Player;
        var movedHere = row is { Track: { } moved } && player.IsPlaying && player.Current?.Id == moved.Id && !sync.Coordinator.EffectiveAnchor(row).IsPlaying;
        if (movedHere)
        {
            buttons.Add(new TextBlock { Text = Strings.T("Playback moved to this PC"), Style = Ui.Style("OpenMusicSecondaryTextStyle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        }
        else if (row is not null)
        {
            var here = new Button { Content = ContinueHereLabel, Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = !busy };
            ToolTipService.SetToolTip(here, Strings.F("Continue what {0} is playing, here", device.Name));
            AutomationProperties.SetAutomationId(here, $"PlayHere-{Id(device.Name)}");
            here.Click += async (_, _) =>
            {
                if (!sync.HasKey)
                {
                    ShellPage.Current.CloseDevices();
                    ShellPage.Current.ShowNeedsApproval(device.Name);
                    return;
                }
                here.IsEnabled = false;
                await sync.PlayHereAsync(device.Id);
                ShellPage.Current.CloseDevices();
            };
            buttons.Add(here);
        }
        if (online && App.Services.Player.Current is not null)
        {
            var send = new Button { Content = PlayOnLabel(device.Platform), IsEnabled = !busy };
            ToolTipService.SetToolTip(send, Strings.F("Play what's playing here on {0}", device.Name));
            AutomationProperties.SetName(send, Strings.F("Play on {0}", device.Name));
            AutomationProperties.SetAutomationId(send, $"SendTo-{Id(device.Name)}");
            send.Click += async (_, _) =>
            {
                send.IsEnabled = false;
                await sync.SendToAsync(device.Id);
                ShellPage.Current.CloseDevices();
            };
            buttons.Add(send);
        }
        FrameworkElement? remote = null;
        if (row is not null && online)
        {
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            controls.Children.Add(RemoteButton(sync, device, "\uE892", "Previous", r => r.Previous(), "previous"));
            var playing = sync.Coordinator.EffectiveAnchor(row).IsPlaying;
            controls.Children.Add(RemoteButton(sync, device, playing ? "\uE769" : "\uE768", playing ? Strings.T("Pause") : Strings.T("Play"), r => playing ? r.Pause() : r.Play(), playing ? "pause" : "play"));
            controls.Children.Add(RemoteButton(sync, device, "\uE893", "Next", r => r.Next(), "next"));
            remote = controls;
        }
        var card = DeviceCard(Glyph(device.Platform), device.Name, detail, remote, buttons);
        if (row is not null)
        {
            var position = new TextBlock { Text = PositionText(sync, device.Id), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), };
            AutomationProperties.SetAutomationId(position, $"Position-{Id(device.Name)}");
            _positions[device.Id] = position;
            ((StackPanel)((Grid)card.Child).Children[1]).Children.Insert(2, position);
        }
        AutomationProperties.SetName(card, device.Name);
        return card;
    }

    /// <summary>A device name usable in an AutomationId ("Riley's iPhone" → "RileysiPhone").</summary>
    internal static string Id(string name) => new(name.Where(char.IsAsciiLetterOrDigit).ToArray());

    private static string Short(string name) => name.Length > 14 ? name[..13] + "…" : name;

    private static Button RemoteButton(SyncHub sync, SyncDevice device, string glyph, string label, Func<RemoteControl, Task<CommandId>> action, string what)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] };
        AutomationProperties.SetName(button, $"{label} on {device.Name}");
        AutomationProperties.SetAutomationId(button, $"Remote{label}-{Id(device.Name)}");
        ToolTipService.SetToolTip(button, $"{label} on {device.Name}");
        button.Click += async (_, _) => await sync.RemoteAsync(device.Id, action, what);
        return button;
    }

    private static Border DeviceCard(string glyph, string name, string detail, FrameworkElement? remote, IReadOnlyList<FrameworkElement> buttons)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock { Text = name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Style = Ui.Style("OpenMusicSecondaryTextStyle"), Text = detail, TextTrimming = TextTrimming.CharacterEllipsis, });
        // Children[1] is the text (callers insert a position line into it). The remote's transport sits at the card's
        // top right, beside the name; the handoff buttons get a row of their own under both, so their labels (which
        // name the destination) never get cut.
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (remote is not null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            remote.HorizontalAlignment = HorizontalAlignment.Right;
            remote.VerticalAlignment = VerticalAlignment.Top;
            remote.Margin = new Thickness(0, -4, -6, 0);
            Grid.SetColumn(remote, 2);
            grid.Children.Add(remote);
        }
        if (buttons.Count > 0)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var b in buttons) actions.Children.Add(b);
            Grid.SetRow(actions, 1);
            Grid.SetColumn(actions, 1);
            Grid.SetColumnSpan(actions, 2);
            grid.Children.Add(actions);
        }
        return new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            Style = Ui.Style("OpenMusicCardStyle"),
            Child = grid,
        };
    }

    private static TextBlock Secondary(string text) => new()
    {
        Text = text,
        Style = Ui.Style("OpenMusicSecondaryTextStyle"),
    };

    private static string Glyph(DevicePlatform platform) => platform switch
    {
        DevicePlatform.Ios => "\uE8EA",
        DevicePlatform.Mac => "\uE7F8",
        _ => "\uE770",
    };
}
