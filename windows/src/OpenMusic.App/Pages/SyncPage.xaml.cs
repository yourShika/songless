using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Pages;

/// <summary>Devices › Play in Sync.</summary>
public sealed partial class SyncPage : Page
{
    private static SyncService Sync => App.Services.Sync;
    private static HubService Hub => App.Services.Hub;
    private static string T(string english) => Strings.T(english);

    /// <summary>What changes while devices come and go: built anew on its own, so the slider stays under the hand.</summary>
    private readonly StackPanel _live = new() { Spacing = 4 };
    private string _shown = "";

    public SyncPage()
    {
        InitializeComponent();
        AutomationProperties.SetName(Body, T("Play in Sync"));
        AutomationProperties.SetLiveSetting(_live, AutomationLiveSetting.Polite);
        Body.Children.Add(PageParts.Title(T("Play in Sync")));
        Body.Children.Add(Note(T("Your devices play the same song at the same time, in one room or several. Each one loads it itself, with its own account. Pause, skip and the queue count for all of them."), 0, 12));
        Body.Children.Add(_live);
        Body.Children.Add(PageParts.Section(T("This PC's Sound")));
        Body.Children.Add(Delay());
        Body.Children.Add(Note(T("Meanwhile every song plays whole and as it is: transitions, Flow, Skip Silence, a song's own tempo and its own start and end rest on every device. Songs that only Spotify's app can play don't play along."), 8, 0));
        Loaded += (_, _) =>
        {
            Sync.Changed += Refresh;
            _shown = "";
            Refresh();
        };
        Unloaded += (_, _) => Sync.Changed -= Refresh;
    }

    private static TextBlock Note(string text, double above, double below)
    {
        var note = PageParts.Secondary(text);
        note.Margin = new Thickness(0, above, 0, below);
        note.MaxWidth = 700;
        note.HorizontalAlignment = HorizontalAlignment.Left;
        return note;
    }

    private void Refresh()
    {
        var room = Sync.Room;
        var shape = $"{Sync.IsAvailable}|{Sync.IsActive}|{Sync.IsStarting}|{Sync.IsPrivate}|{room?.Phase}|{string.Join(",", room?.Members.Select(m => m.DeviceId + m.Status + m.Reason) ?? [])}|"
            + $"{string.Join(",", Hub.Devices.Select(d => d.Id + d.Name + d.Online))}|{Hub.IsLibraryOnly}|{Hub.StatusText}|{App.Services.Player.Current is null}";
        if (shape == _shown) return;
        _shown = shape;
        var focus = XamlRoot is null ? null : (FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement) is { } element ? AutomationProperties.GetAutomationId(element) : null;
        _live.Children.Clear();
        if (!Sync.IsAvailable)
        {
            _live.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational,
                Title = T("Your hub connects the devices"),
                Message = Hub.IsLibraryOnly ? T("Away from home, your server only syncs. At home you can play on your other devices again.") : Hub.IsConnected ? T("This hub can't do it yet. Update it to the latest version.") : Hub.StatusText,
                ActionButton = Hub.IsConnected ? null : Button(T("Devices"), "SyncDevices", () => ShellPage.Current.Navigate("devices")),
            });
            return;
        }
        var buttons = new FlowPanel { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 4) };
        if (Sync.IsActive) buttons.Children.Add(Button(T("Stop Playing Along"), "SyncLeave", Sync.Leave));
        else if (room is not null) buttons.Children.Add(Accent(Button(Sync.IsStarting ? T("Starting…") : T("Play Along"), "SyncJoin", () => _ = Sync.JoinAsync(), !Sync.IsStarting)));
        else buttons.Children.Add(Accent(Button(Sync.IsStarting ? T("Starting…") : T("Start Playing in Sync"), "SyncStart", () => _ = Sync.StartAsync(), !Sync.IsStarting)));
        _live.Children.Add(buttons);
        if (room?.Track is { } song)
            _live.Children.Add(PageParts.Secondary($"{(room.Phase == H.SyncPhases.Paused ? T("Paused") : T("Playing"))}: {song.Title}"));
        if (Sync.IsPrivate) _live.Children.Add(PageParts.Secondary(T("One of the devices is in a Private Session. Meanwhile none of them remembers the songs.")));

        _live.Children.Add(PageParts.Section(T("Devices")));
        var devices = Hub.Devices.OrderByDescending(d => d.Id == Hub.DeviceId).ThenByDescending(d => Sync.Member(d.Id) is not null).ThenByDescending(d => d.Online).ToList();
        var removable = devices.Any(d => d.Id != Hub.DeviceId && Sync.Member(d.Id) is not null && Hub.Runs(d, H.CommandKinds.SyncLeave));
        foreach (var device in devices) _live.Children.Add(Row(device, removable));
        if (devices.Count < 2) _live.Children.Add(PageParts.Secondary(T("No other device is paired with your hub yet.")));
        if (!string.IsNullOrEmpty(focus))
            foreach (var button in Buttons(_live))
                if (AutomationProperties.GetAutomationId(button) == focus) button.Focus(FocusState.Programmatic);
    }

    private static IEnumerable<Button> Buttons(Panel panel) =>
        panel.Children.OfType<Button>().Concat(panel.Children.OfType<Panel>().SelectMany(Buttons));

    /// <param name="removable">One of the rows has Remove: the others leave its room, so the marks stand under each other.</param>
    private static Grid Row(H.DeviceView device, bool removable)
    {
        var own = device.Id == Hub.DeviceId;
        var member = Sync.Member(device.Id);
        var (glyph, status) = Status(device, member);
        Button? action = null;
        if (!own && member is not null && Hub.Runs(device, H.CommandKinds.SyncLeave)) action = Button(T("Remove"), "SyncRemove-" + device.Id, () => _ = Sync.RemoveAsync(device));
        else if (!own && member is null && Hub.Runs(device, H.CommandKinds.SyncJoin)) action = Button(T("Let It Play Along"), "SyncAdd-" + device.Id, () => _ = Sync.AddAsync(device));
        if (action is not null) AutomationProperties.SetName(action, $"{action.Content} · {device.Name}");
        var name = own ? Strings.F("{0} (this PC)", device.Name) : device.Name;
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (glyph is not null)
        {
            // Who plays along is seen at a glance, not only read.
            var mark = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center }.Colored(MarkBrush(member!.Status));
            AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
            right.Children.Add(mark);
            if (action is null && removable)
            {
                var room = new Button { Content = T("Remove"), Opacity = 0, IsEnabled = false, IsTabStop = false, IsHitTestVisible = false };
                AutomationProperties.SetAccessibilityView(room, AccessibilityView.Raw);
                right.Children.Add(room);
            }
        }
        if (action is not null) right.Children.Add(action);
        var grid = SettingsPage.Card(DevicesView.Glyph(device.Kind), name, status, right);
        AutomationProperties.SetName(grid, $"{name}, {status}");
        return grid;
    }

    private static string MarkBrush(string status) =>
        status == H.SyncMemberStatus.Ready ? "SystemFillColorSuccessBrush" : status == H.SyncMemberStatus.Cannot ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush";

    /// <summary>What a device does in the group, in words.</summary>
    private static (string? Glyph, string Text) Status(H.DeviceView device, H.SyncMember? member) => member switch
    {
        null when !device.Online => (null, T("Offline")),
        null when device.Id != Hub.DeviceId && !Hub.Runs(device, H.CommandKinds.SyncJoin) => (null, T("Needs the latest Songless")),
        null => (null, T("Doesn't play along")),
        { Status: H.SyncMemberStatus.Ready } => ("\uE73E", T("Plays along")),
        { Status: H.SyncMemberStatus.Away } => ("\uE709", T("Out of reach. It comes back in by itself.")),
        { Status: H.SyncMemberStatus.Cannot } => ("\uE7BA", $"{T("Waits for the next song")}: " + member.Reason switch
        {
            H.SyncReasons.Service => T("it can't play songs of this service"),
            H.SyncReasons.NotTimed => T("Spotify's app plays this one"),
            H.SyncReasons.OtherVersion => T("it only has another recording"),
            _ => T("the song can't be played there"),
        }),
        _ => ("\uE895", T("Gets the song ready")),
    };

    private static Button Button(string text, string id, Action click, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Accent(Button button)
    {
        button.Style = PageParts.Style("AccentButtonStyle");
        return button;
    }

    private static FrameworkElement Delay()
    {
        static string Text(int ms) => ms == 0 ? T("No delay") : ms > 0 ? Strings.F("{0} ms earlier", ms) : Strings.F("{0} ms later", -ms);
        var shown = new TextBlock { Text = Text(Sync.DelayMs), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 96, TextAlignment = TextAlignment.Right };
        var slider = new Slider
        {
            Minimum = -SyncService.MaxDelayMs, Maximum = SyncService.MaxDelayMs, StepFrequency = 10, SmallChange = 10, LargeChange = 50,
            SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues, Value = Sync.DelayMs, IsThumbToolTipEnabled = false,
        };
        AutomationProperties.SetName(slider, T("Delay of This PC"));
        AutomationProperties.SetAutomationId(slider, "SyncDelay");
        var reset = Button(T("Reset"), "SyncDelayReset", () => slider.Value = 0, Sync.DelayMs != 0);
        slider.ValueChanged += (_, e) =>
        {
            Sync.DelayMs = (int)Math.Round(e.NewValue);
            shown.Text = Text(Sync.DelayMs);
            AutomationProperties.SetHelpText(slider, shown.Text);
            // The focus would be lost with the button.
            if (Sync.DelayMs == 0 && reset.FocusState != FocusState.Unfocused) slider.Focus(FocusState.Programmatic);
            reset.IsEnabled = Sync.DelayMs != 0;
        };
        var line = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(shown, 1);
        Grid.SetColumn(reset, 2);
        line.Children.Add(slider);
        line.Children.Add(shown);
        line.Children.Add(reset);
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = T("Delay of This PC"), TextWrapping = TextWrapping.Wrap },
                new TextBlock
                {
                    Text = T("Bluetooth speakers sound a little late. When this PC is heard after the others, move to the right until they sound as one; when before them, to the left."),
                    Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
                },
                line,
            },
        };
        return new Border { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(16, 12, 16, 8), Child = text };
    }
}
