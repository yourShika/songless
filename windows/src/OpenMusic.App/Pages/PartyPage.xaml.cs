using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Pages;

public sealed partial class PartyPage : Page
{
    private static PartyService Party => App.Services.Party;
    private static AppSettings.Data Values => App.Services.Settings.Values;
    private static string T(string english) => Strings.T(english);

    /// <summary>What changes while the party runs: rebuilt on its own, so the code, the rules and the focus stay.</summary>
    private readonly StackPanel _live = new() { Spacing = 4 };
    private string _shape = "";

    public PartyPage()
    {
        InitializeComponent();
        AutomationProperties.SetName(Body, T("Party"));
        Loaded += (_, _) =>
        {
            Party.Changed += Refresh;
            _shape = "";
            Refresh();
        };
        Unloaded += (_, _) => Party.Changed -= Refresh;
    }

    private void Refresh()
    {
        var shape = $"{Party.IsOpen}|{Party.IsStarting}|{Party.Url}|{Party.Problem}|{Party.State?.EndsAt}";
        if (shape != _shape)
        {
            _shape = shape;
            Build();
        }
        if (Party.State is { } state) BuildLive(state);
    }

    private void Build()
    {
        Body.Children.Clear();
        Body.Children.Add(PageParts.Title(T("Party")));
        var about = PageParts.Secondary(T("Guests in your Wi-Fi scan a code with their phone, wish for songs and vote. They need no app and no account."));
        about.Margin = new Thickness(0, 0, 0, 12);
        about.MaxWidth = 700;
        about.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(about);
        if (Party.Problem is { } problem)
            Body.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = T("The party didn't start"), Message = problem, Margin = new Thickness(0, 0, 0, 8) });
        if (Party.State is { } state) Body.Children.Add(Invitation(state));
        else
        {
            var start = new Button { Content = Party.IsStarting ? T("Starting…") : T("Start a Party"), IsEnabled = !Party.IsStarting, Style = PageParts.Style("AccentButtonStyle"), Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetAutomationId(start, "PartyStart");
            start.Click += (_, _) => _ = Party.OpenAsync();
            Body.Children.Add(start);
        }
        _live.Children.Clear();
        if (Party.IsOpen) Body.Children.Add(_live);
        BuildRules();
        Body.Children.Add(new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            IsOpen = true,
            Margin = new Thickness(0, 8, 0, 0),
            Title = T("Windows Firewall"),
            Message = T("The first time, Windows asks whether Songless may accept connections. Allow it on private networks (your home Wi-Fi), or the page doesn't open on your guests' phones. If you said no, allow Songless in Windows Security › Firewall."),
        });
        Body.Children.Add(Note(T("Guests see what plays and the next songs, nothing else on this PC. Names, wishes and votes are only kept while the party runs. Ending it closes the page for everyone.")));
    }

    private static TextBlock Note(string text)
    {
        var note = PageParts.Secondary(text);
        note.Margin = new Thickness(0, 8, 0, 0);
        note.MaxWidth = 700;
        note.HorizontalAlignment = HorizontalAlignment.Left;
        return note;
    }

    // MARK: The code

    private FrameworkElement Invitation(H.PartyState state)
    {
        var qr = new Image { Width = 220, Height = 220 };
        AutomationProperties.SetName(qr, T("QR code of the party"));
        _ = ShowCode(qr, Party.Url ?? state.Url);
        // White around it in dark mode too: cameras need the quiet edge.
        var code = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Child = qr, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };

        var text = new StackPanel { Spacing = 8, MaxWidth = 480 };
        text.Children.Add(new TextBlock { Text = T("Scan to join"), Style = PageParts.Style("SubtitleTextBlockStyle") });
        text.Children.Add(PageParts.Secondary(T("Point the phone's camera at the code. The phone has to be in the same Wi-Fi as this PC.")));
        var address = new TextBlock { Text = (Party.Url ?? state.Url).Split('#')[0], Style = PageParts.Style("BodyTextBlockStyle"), IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(address, "PartyAddress");
        text.Children.Add(address);
        if (Party.Urls.Count > 1)
        {
            // Several networks (a cable and the Wi-Fi, a virtual one): the guests' phones reach only one of them.
            var pick = new ComboBox { Header = T("Doesn't the page open? Try another address"), MinWidth = 260 };
            AutomationProperties.SetAutomationId(pick, "PartyAddresses");
            foreach (var url in Party.Urls) pick.Items.Add(new Uri(url).Authority);
            pick.SelectedIndex = Math.Max(0, Party.Urls.ToList().IndexOf(Party.Url ?? ""));
            pick.SelectionChanged += (_, _) => DispatcherQueue.TryEnqueue(() => Party.ChooseUrl(pick.SelectedIndex));
            text.Children.Add(pick);
        }
        text.Children.Add(PageParts.Secondary(Strings.F("Open until {0}", DateTimeOffset.FromUnixTimeMilliseconds(state.EndsAt).ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))));
        var buttons = new FlowPanel { Spacing = 8, LineSpacing = 8 };
        var copy = new Button { Content = T("Copy Link") };
        AutomationProperties.SetAutomationId(copy, "PartyCopy");
        copy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(Party.Url ?? state.Url);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            ShellPage.Current.ShowNotice(T("Link copied"), InfoBarSeverity.Success);
        };
        buttons.Children.Add(copy);
        var end = new Button { Content = T("End the Party") };
        AutomationProperties.SetAutomationId(end, "PartyEnd");
        end.Click += async (_, _) =>
        {
            var sure = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = T("End the party?"),
                Content = new TextBlock { Text = T("The page closes for everyone. Songs already in the queue stay."), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = T("End the Party"),
                CloseButtonText = T("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await Dialogs.ShowAsync(sure) == ContentDialogResult.Primary) Party.End();
        };
        buttons.Children.Add(end);
        text.Children.Add(buttons);

        var panel = new FlowPanel { Spacing = 24, LineSpacing = 16 };
        panel.Children.Add(code);
        panel.Children.Add(text);
        return new Border { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(16), Child = panel, Margin = new Thickness(0, 0, 0, 4) };
    }

    private static async Task ShowCode(Image image, string url) => image.Source = await SettingsPage.QrImageAsync(url);

    // MARK: Wishes and guests

    private void BuildLive(H.PartyState state)
    {
        var focus = XamlRoot is null ? null : (FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement) is { } element ? AutomationProperties.GetAutomationId(element) : null;
        _live.Children.Clear();
        var waiting = state.Wishes.Where(w => w.Status == H.PartyWishStatus.Waiting).ToList();
        if (waiting.Count > 0)
        {
            _live.Children.Add(PageParts.Section($"{T("Waiting for Your OK")} · {waiting.Count}"));
            foreach (var wish in waiting)
                _live.Children.Add(WishRow(wish,
                    Act("", T("Accept"), H.PartyActions.Accept, wish.Id, wish.Track.Title),
                    Act("", T("Decline"), H.PartyActions.Decline, wish.Id, wish.Track.Title)));
        }
        _live.Children.Add(PageParts.Section(T("Wishes")));
        var coming = state.Wishes.Where(w => w.Status is H.PartyWishStatus.Queued or H.PartyWishStatus.Playing)
            .OrderByDescending(w => w.Status == H.PartyWishStatus.Playing).ThenByDescending(w => w.Votes).ThenBy(w => w.At).ToList();
        if (coming.Count == 0) _live.Children.Add(PageParts.Secondary(T("No wishes yet. They show up here and in the queue.")));
        foreach (var wish in coming)
            _live.Children.Add(wish.Status == H.PartyWishStatus.Playing ? WishRow(wish) : WishRow(wish, Act("", T("Remove"), H.PartyActions.Remove, wish.Id, wish.Track.Title)));

        _live.Children.Add(PageParts.Section($"{T("Guests")} · {state.Guests.Count(g => g.Here && !g.Blocked)}"));
        if (state.Guests.Count == 0) _live.Children.Add(PageParts.Secondary(T("Nobody is here yet.")));
        foreach (var guest in state.Guests.OrderBy(g => g.Blocked).ThenByDescending(g => g.Here))
            _live.Children.Add(Row(new FontIcon { Glyph = guest.Blocked ? "" : "", FontSize = 18, Width = 40 }, guest.Name,
                guest.Blocked ? T("Blocked") : guest.Here ? Strings.F("Open wishes: {0}", guest.Open) : T("Away"),
                guest.Blocked ? Act("", T("Unblock"), H.PartyActions.Unblock, guest.Id, guest.Name, withText: true)
                    : Act("", T("Block"), H.PartyActions.Block, guest.Id, guest.Name, withText: true)));
        // The list was made anew under somebody's hands: the same button has the focus again.
        if (!string.IsNullOrEmpty(focus) && focus.StartsWith("Party-", StringComparison.Ordinal))
            foreach (var button in _live.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<StackPanel>()).SelectMany(p => p.Children.OfType<Button>()))
                if (AutomationProperties.GetAutomationId(button) == focus) button.Focus(FocusState.Programmatic);
    }

    private static Grid WishRow(H.PartyWish wish, params Button[] actions)
    {
        var art = new ArtworkView { Width = 40, Height = 40, Pixels = 64, Source = Uri.TryCreate(wish.Track.ArtworkUrl, UriKind.Absolute, out var url) ? url : null };
        var detail = $"{string.Join(", ", wish.Track.Artists.Select(a => a.Name))} · {Strings.F("Wish from {0}", wish.Guest)}";
        if (wish.Status == H.PartyWishStatus.Playing) detail = $"{T("Playing")} · {detail}";
        else if (Party.State?.Options.Votes == true && wish.Status == H.PartyWishStatus.Queued) detail += $" · {Strings.F("Votes: {0}", wish.Votes)}";
        return Row(art, TitleNoise.Display(wish.Track.Title), detail, actions);
    }

    private static Button Act(string glyph, string label, string action, string id, string on, bool withText = false)
    {
        var button = new Button { Content = withText ? label : new FontIcon { Glyph = glyph, FontSize = 14 } };
        if (!withText) ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, $"{label} · {on}");
        AutomationProperties.SetAutomationId(button, $"Party-{action}-{id}");
        button.Click += (_, _) => Party.Act(action, id);
        return button;
    }

    private static Grid Row(FrameworkElement icon, string title, string detail, params Button[] actions)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 56, Padding = new Thickness(12, 6, 12, 6), Style = Ui.Style("OpenMusicCardGridStyle") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        text.Children.Add(new TextBlock { Text = detail, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) buttons.Children.Add(action);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        return grid;
    }

    // MARK: What guests may

    private void BuildRules()
    {
        Body.Children.Add(PageParts.Section(T("Rules for Guests")));
        Body.Children.Add(SettingsPage.Card("", T("Approve Wishes First"), T("Off: every wish goes straight into the queue. On: you say yes or no to each one."),
            SettingsPage.Toggle(Values.PartyApprove, on => { Values.PartyApprove = on; Party.OptionsChanged(); }, "PartyApprove")));
        Body.Children.Add(SettingsPage.Card("", T("Wishes per Guest"), T("So many at once. When one has played, there's room for another."),
            SettingsPage.Combo([.. new[] { 1, 2, 3, 5, 10 }.Select(n => (n.ToString(System.Globalization.CultureInfo.InvariantCulture), n.ToString(System.Globalization.CultureInfo.CurrentCulture))), ("0", T("No Limit"))],
                Values.PartyLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                tag => { Values.PartyLimit = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture); Party.OptionsChanged(); }, "PartyLimit")));
        Body.Children.Add(SettingsPage.Card("", T("Voting"), T("Wishes with more votes play sooner."),
            SettingsPage.Toggle(Values.PartyVotes, on => { Values.PartyVotes = on; Party.OptionsChanged(); }, "PartyVotes")));
        Body.Children.Add(SettingsPage.Card("", T("Ends by Itself"), T("The page closes after this time, also when you forget it."),
            SettingsPage.Combo([.. new[] { 2, 4, 6, 12, 24 }.Select(n => (n.ToString(System.Globalization.CultureInfo.InvariantCulture), Strings.F("{0} hours", n)))],
                Values.PartyHours.ToString(System.Globalization.CultureInfo.InvariantCulture),
                tag => { Values.PartyHours = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture); Party.OptionsChanged(); }, "PartyHours")));
    }
}
