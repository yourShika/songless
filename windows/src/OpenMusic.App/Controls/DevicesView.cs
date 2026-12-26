using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Your other devices on the Songless Hub: what each plays and where it is (live), Continue on This PC (pull that device's
/// playback here), Play on (push this PC's playback there), and remote controls for a device that's playing. Used in the
/// now-playing bar's Devices flyout and on the Devices page. A one-second tick runs only while it's on screen.
/// </summary>
public sealed partial class DevicesView : UserControl
{
    private readonly StackPanel _top = new() { Spacing = 8 };
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly DispatcherQueueTimer _tick;
    private string _shape = "";
    private bool _compact;

    public DevicesView()
    {
        // The output card stays put: the list under it is built anew while music plays, which would close its drop-down.
        var all = new StackPanel { Spacing = 8 };
        all.Children.Add(_top);
        all.Children.Add(_list);
        Content = all;
        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            App.Services.Hub.Changed += Hub_Changed;
            BuildTop();
            Rebuild(force: true);
            _tick.Start();
        };
        Unloaded += (_, _) =>
        {
            _tick.Stop();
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

    private void Tick()
    {
        foreach (var (id, label) in _hubPositions)
            if (App.Services.Hub.StateOf(id) is { } state) label.Text = HubPositionText(id, state);
    }

    private void Rebuild(bool force = false) => BuildHub(force);

    private readonly Dictionary<string, TextBlock> _hubPositions = [];

    /// <summary>The flyout's title, and which speakers or headphones this PC plays on (also without a hub).</summary>
    private void BuildTop()
    {
        _top.Children.Clear();
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(box, "DevicesOutput");
        AutomationProperties.SetName(box, Strings.T("Output Device"));
        _ = OutputDevices.FillAsync(box);
        if (!_compact)
        {
            box.MinWidth = 200;
            box.MaxWidth = 320;
            _top.Children.Add(Pages.SettingsPage.Card("\uE7F5", Strings.T("Output Device"), Strings.T("The speakers or headphones Songless plays on. Windows Default follows the sound settings."), box));
            return;
        }
        _top.Children.Add(new TextBlock { Text = Strings.T("Devices"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 4) });
        var card = DeviceCard("\uE7F5", Strings.T("Output Device"), Strings.T("This PC"), null, []);
        var text = (StackPanel)((Grid)card.Child).Children[1];
        box.Margin = new Thickness(0, 8, 0, 0);
        text.Children.Add(box);
        _top.Children.Add(card);
    }

    /// <summary>Where the device cards go: the flyout's list, or two columns on the (wider) Devices page.</summary>
    private Panel CardPanel()
    {
        if (_compact) return _list;
        var grid = new Pages.WrapGrid { ItemWidth = 420, Spacing = 8, Stretch = true };
        _list.Children.Add(grid);
        return grid;
    }

    private string HubPositionText(string deviceId, Songless.Hub.Protocol.PlaybackState state)
    {
        var position = App.Services.Hub.LivePosition(state);
        // Loading its next song it plays.
        var label = App.Services.Hub.Plays(deviceId, state) ? Strings.T("Playing") : Strings.T("Paused");
        return state.Track?.DurationMs is { } ms ? $"{label} · {Format.Time(position)} / {Format.Time(ms / 1000.0)}" : $"{label} · {Format.Time(position)}";
    }

    /// <summary>Your devices on the Songless Hub: this PC, then the others with what each plays, Continue on This PC,
    /// Play on …, and a remote for one that plays.</summary>
    private void BuildHub(bool force)
    {
        var hub = App.Services.Hub;
        var player = App.Services.Player;
        var shape = $"{hub.IsAllowed}{hub.IsPaired}{hub.State}{hub.IsLibraryOnly}|{hub.ActiveDeviceId}|{player.Current?.Id}{player.IsPlaying}|{hub.LastError}|"
            + string.Join(";", hub.OtherDevices.Select(d => $"{d.Id}|{d.Name}|{d.Online}{d.Syncing}|{(hub.StateOf(d.Id) is { } s ? $"{s.Track?.Id}{s.IsPlaying}{hub.Plays(d.Id, s)}" : "-")}"));
        if (!force && shape == _shape) return;
        _shape = shape;
        _list.Children.Clear();
        _hubPositions.Clear();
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
        if (hub.IsLibraryOnly)
        {
            _list.Children.Add(Secondary(Strings.T("Away from home, your server only syncs. At home you can play on your other devices again.")));
            return;
        }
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
        // It reaches the server from outside, where that only syncs.
        var away = device is { Online: false, Syncing: true };
        if (away) detail = Strings.T("Away from Home");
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
            var send = new Button { Content = PlayOnLabel(device.Kind, device.Name) };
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
            controls.Children.Add(hub.Plays(device.Id, state)
                ? HubRemoteButton(hub, device, "\uE769", Strings.T("Pause"), Songless.Hub.Protocol.CommandKinds.Pause)
                : HubRemoteButton(hub, device, "\uE768", Strings.T("Play"), Songless.Hub.Protocol.CommandKinds.Play));
            controls.Children.Add(HubRemoteButton(hub, device, "\uE893", Strings.T("Next"), Songless.Hub.Protocol.CommandKinds.Next));
            remote = controls;
        }
        var glyph = Glyph(device.Kind);
        // A phone paused in the background is put to sleep by iOS and drops off the hub: nothing can wake it from here.
        if (!device.Online && !away && state?.Track is not null)
            buttons.Add(new TextBlock
            {
                Text = Strings.F("Not reachable right now. Open {0} on it to play there again.", OpenMusic.Core.ProductInfo.Name),
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 300,
            });
        var card = DeviceCard(glyph, device.Name + (device.Id == hub.ActiveDeviceId ? $" · {Strings.T("Active")}" : ""), detail, remote, buttons);
        if (state?.Track is not null && !away)
        {
            var position = new TextBlock { Text = HubPositionText(device.Id, state), Style = Ui.Style("OpenMusicSecondaryCaptionStyle") };
            AutomationProperties.SetAutomationId(position, $"Position-{idPart}");
            _hubPositions[device.Id] = position;
            ((StackPanel)((Grid)card.Child).Children[1]).Children.Insert(2, position);
        }
        AutomationProperties.SetName(card, device.Name);
        return card;
    }

    private static Button HubRemoteButton(HubService hub, Songless.Hub.Protocol.DeviceView device, string glyph, string label, string kind)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] };
        AutomationProperties.SetName(button, $"{label} · {device.Name}");
        AutomationProperties.SetAutomationId(button, $"Remote{kind}-{Id(device.Name)}");
        ToolTipService.SetToolTip(button, $"{label} · {device.Name}");
        button.Click += async (_, _) => await hub.RemoteAsync(device.Id, kind);
        return button;
    }

    /// <summary><c>--demo --demo-sync</c> (screenshots): made-up devices. Buttons do nothing.</summary>
    private void BuildPreview()
    {
        var player = App.Services.Player;
        var cards = CardPanel();
        cards.Children.Add(DeviceCard(Glyph(Songless.Hub.Protocol.DeviceKinds.Pc), Strings.F("{0} (this PC)", AppServices.DemoDeviceName),
            player.Current is { } t ? $"{(player.IsPlaying ? Strings.T("Playing") : Strings.T("Paused"))} · {t.Title}" : Strings.T("Not playing"), null, []));
        foreach (var (name, kind, title, artist, playing, at, length) in new[]
        {
            ("Riley's iPhone", Songless.Hub.Protocol.DeviceKinds.IPhone, "One More Time", "Daft Punk", true, 83.0, 320.0),
            ("Riley's MacBook Pro", Songless.Hub.Protocol.DeviceKinds.Mac, "Digital Love", "Daft Punk", false, 41.0, 301.0),
        })
        {
            var here = new Button { Content = ContinueHereLabel, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var send = new Button { Content = PlayOnLabel(kind, name) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            foreach (var glyph in new[] { "\uE892", playing ? "\uE769" : "\uE768", "\uE893" })
                controls.Children.Add(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] });
            var card = DeviceCard(Glyph(kind), name, $"{title} · {artist}", controls, [here, send]);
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

    /// <summary>"Play on iPhone", "Play on Mac", "Play on PC", or the device's (short) name for other kinds.</summary>
    public static string PlayOnLabel(string kind, string name) => kind switch
    {
        Songless.Hub.Protocol.DeviceKinds.IPhone => Strings.T("Play on iPhone"),
        Songless.Hub.Protocol.DeviceKinds.Mac => Strings.T("Play on Mac"),
        Songless.Hub.Protocol.DeviceKinds.Pc => Strings.T("Play on PC"),
        _ => Strings.F("Play on {0}", Short(name)),
    };

    /// <summary>A device name usable in an AutomationId ("Riley's iPhone" → "RileysiPhone").</summary>
    internal static string Id(string name) => new(name.Where(char.IsAsciiLetterOrDigit).ToArray());

    private static string Short(string name) => name.Length > 14 ? name[..13] + "…" : name;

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
            var actions = new FlowPanel { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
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

    /// <summary>The device's icon: a phone, a tablet, a laptop (Mac) or a PC.</summary>
    internal static string Glyph(string kind) => kind switch
    {
        Songless.Hub.Protocol.DeviceKinds.IPhone or Songless.Hub.Protocol.DeviceKinds.Android => "\uE8EA",
        Songless.Hub.Protocol.DeviceKinds.IPad => "\uE70A",
        Songless.Hub.Protocol.DeviceKinds.Mac => "\uE7F8",
        _ => "\uE770",
    };
}
