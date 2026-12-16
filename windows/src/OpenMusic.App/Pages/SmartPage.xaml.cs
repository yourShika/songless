using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>The rules of a smart playlist (iOS: SmartEditor.swift): examples to start from, the rules, the order and how
/// many, and under it the songs they find right now. The parameter is the playlist's id, or nothing for a new one.</summary>
public sealed partial class SmartPage : Page
{
    private static SmartPlaylists Smart => App.Services.Smart;

    private Guid? _id;
    private Guid _seed = Guid.NewGuid();
    private SmartRules _rules = SmartText.Examples[0].Rules;
    /// <summary>The name an example gave, so that another example may change it.</summary>
    private string _named = "";
    private IReadOnlyList<string> _artists = [];
    private readonly DispatcherQueueTimer _later;
    private int _asked;

    private readonly TextBlock _title = Title("");
    private readonly TextBox _name = new() { Header = T("Name"), Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly WrapGrid _examples = new() { ItemWidth = 250, Spacing = 8, Stretch = true };
    private readonly TextBlock _examplesTitle = Section(T("Start From"));
    private readonly ComboBox _match = new() { Header = T("Songs Must Fit"), MinWidth = 200 };
    private readonly StackPanel _rows = new() { Spacing = 8, Margin = new Thickness(0, 12, 0, 12) };
    private readonly ComboBox _order = new() { Header = T("Order"), MinWidth = 220 };
    private readonly NumberBox _limit = Number(T("At Most"), 1, SmartPlaylist.MostSongs);
    private readonly ComboBox _unit = new() { Header = T("Counted In"), MinWidth = 130 };
    private readonly TextBlock _note = Secondary("");
    private readonly TextBlock _count = new() { Style = Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing _busy = new() { Width = 16, Height = 16, IsActive = false };
    private readonly Button _save = new() { Style = Style("AccentButtonStyle"), MinWidth = 140 };
    private readonly ListView _list;
    private bool _filling;

    private static readonly SmartKind[] Kinds =
    [
        SmartKind.Played, SmartKind.Unheard, SmartKind.YearAgo, SmartKind.Liked, SmartKind.Added, SmartKind.Artist, SmartKind.Title,
        SmartKind.Service, SmartKind.Length, SmartKind.Tempo, SmartKind.Key, SmartKind.Energy, SmartKind.Downloaded,
    ];
    private static readonly SmartOrder[] Orders = Enum.GetValues<SmartOrder>();

    public SmartPage()
    {
        InitializeComponent();
        _later = DispatcherQueue.CreateTimer();
        _later.IsRepeating = false;
        _later.Interval = TimeSpan.FromMilliseconds(300);
        _later.Tick += (_, _) => _ = PreviewAsync();

        var header = new StackPanel();
        header.Children.Add(_title);
        var intro = Secondary(T("The playlist fills itself with songs Songless knows: the ones you played, liked, downloaded or have in a Songless playlist."));
        intro.Margin = new Thickness(0, 4, 0, 16);
        header.Children.Add(intro);
        AutomationProperties.SetAutomationId(_name, "SmartName");
        header.Children.Add(_name);

        header.Children.Add(_examplesTitle);
        foreach (var example in SmartText.Examples) _examples.Children.Add(ExampleCard(example));
        header.Children.Add(_examples);

        header.Children.Add(Section(T("Rules")));
        _match.Items.Add(T("All Rules"));
        _match.Items.Add(T("Any Rule"));
        AutomationProperties.SetAutomationId(_match, "SmartMatch");
        _match.SelectionChanged += (_, _) => Change(r => r with { All = _match.SelectedIndex == 0 });
        header.Children.Add(_match);
        header.Children.Add(_rows);
        header.Children.Add(SongRows.Button("", T("Add Rule"), "SmartAddRule", () =>
        {
            _rules = _rules with { Rules = [.. _rules.Rules, Fresh(Kinds.Where(k => _rules.Rules.All(r => r.Known != k)).DefaultIfEmpty(SmartKind.Artist).First())] };
            DrawRules();
            Ask();
        }));

        header.Children.Add(Section(T("Songs")));
        foreach (var order in Orders) _order.Items.Add(SmartText.Name(order));
        _order.SelectionChanged += (_, _) => Change(r => r with { Order = Orders[Math.Max(0, _order.SelectedIndex)].Name() });
        _unit.Items.Add(T("Songs"));
        _unit.Items.Add(T("Minutes"));
        _unit.SelectionChanged += (_, _) => Change(r => r with { Unit = _unit.SelectedIndex == 1 ? "minutes" : null });
        _limit.ValueChanged += (_, _) => Change(r => r with { Limit = Whole(_limit) });
        _limit.PlaceholderText = T("No Limit");
        AutomationProperties.SetAutomationId(_order, "SmartOrder");
        AutomationProperties.SetAutomationId(_limit, "SmartLimit");
        AutomationProperties.SetAutomationId(_unit, "SmartUnit");
        header.Children.Add(new FlowPanel { Spacing = 12, LineSpacing = 8, Children = { _order, _limit, _unit } });
        _note.Margin = new Thickness(0, 12, 0, 0);
        header.Children.Add(_note);

        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_count, "SmartCount");
        header.Children.Add(Section(T("Songs found")));

        _list = SongRows.Make(T("Songs found"), "SmartSongs", Array.Empty<Track>(), header, item => item is Track track ? Row(track) : null);
        AutomationProperties.SetAutomationId(_save, "SmartSave");
        _save.Click += async (_, _) => await SaveAsync();
        var cancel = new Button { Content = T("Cancel") };
        cancel.Click += (_, _) => Leave();
        // In the bar: what the rules find shows while they are changed, wherever the page is scrolled to.
        Content = SongRows.WithBar(_list, _save, cancel, _count, _busy);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is string text && Guid.TryParse(text, out var known) && Smart.Get(known) is { } rules && App.Services.Mixes.Get(known) is { } mix)
        {
            _id = _seed = known;
            _rules = rules;
            _title.Text = F("Rules of “{0}”", mix.Title);
        }
        else
        {
            _title.Text = T("New Smart Playlist");
            _named = _name.Text = SmartText.Examples[0].Title;
        }
        _name.Visibility = _examples.Visibility = _examplesTitle.Visibility = _id is null ? Visibility.Visible : Visibility.Collapsed;
        _save.Content = T(_id is null ? "Create Playlist" : "Save");
        Draw();
        Smart.LikedRead += Look;
        await PreviewAsync();
        _artists = await Smart.ArtistsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _later.Stop();
        Smart.LikedRead -= Look;
    }

    /// <summary>The rules are asked again in a moment.</summary>
    private void Look()
    {
        _later.Stop();
        _later.Start();
    }

    // MARK: The rules

    private void Change(Func<SmartRules, SmartRules> change)
    {
        if (_filling) return;
        _rules = change(_rules);
        Ask();
    }

    private void Change(int at, Func<SmartRule, SmartRule> change)
    {
        if (_filling || at >= _rules.Rules.Count) return;
        _rules = _rules with { Rules = [.. _rules.Rules.Select((r, i) => i == at ? change(r) : r)] };
        Ask();
    }

    private void Ask()
    {
        DrawNote();
        Look();
    }

    /// <summary>A rule as it starts: it already says something, where that is possible.</summary>
    private static SmartRule Fresh(SmartKind kind) => SmartRule.Of(kind) with
    {
        Days = kind switch { SmartKind.Played or SmartKind.Unheard or SmartKind.Added => 30, SmartKind.YearAgo => 3, _ => null },
        Text = kind switch { SmartKind.Service => App.Services.Provider.Id.RawValue(), SmartKind.Key => "8A", _ => null },
        From = kind switch { SmartKind.Tempo => 100, SmartKind.Length => 120, SmartKind.Energy => 60, _ => null },
        To = kind switch { SmartKind.Tempo => 130, SmartKind.Length => 300, SmartKind.Energy => 100, _ => null },
    };

    private void Draw()
    {
        _filling = true;
        _match.SelectedIndex = _rules.All ? 0 : 1;
        _order.SelectedIndex = Math.Max(0, Array.IndexOf(Orders, _rules.KnownOrder ?? SmartOrder.MostPlayed));
        _limit.Value = _rules.Limit is > 0 and var limit ? limit : double.NaN;
        _unit.SelectedIndex = _rules.IsInMinutes ? 1 : 0;
        _filling = false;
        DrawRules();
        DrawNote();
    }

    private void DrawRules()
    {
        _filling = true;
        _rows.Children.Clear();
        for (var i = 0; i < _rules.Rules.Count; i++) _rows.Children.Add(RuleRow(i, _rules.Rules[i]));
        _filling = false;
    }

    private void DrawNote()
    {
        var notes = new List<string>();
        if (_rules.Rules.Any(r => r.Known is SmartKind.Tempo or SmartKind.Key or SmartKind.Energy) || _rules.KnownOrder == SmartOrder.Tempo)
            notes.Add(T("Songless knows a song's tempo once Flow measured it, when it played or was downloaded. Nothing is loaded to measure it."));
        if (_rules.Rules.Any(r => r.Known == SmartKind.Energy))
            notes.Add(T("Energy is a rough guess from tempo, loudness and brightness, 0 calm to 100 driving."));
        if (_rules.Rules.Any(r => r.Known == SmartKind.Added) || _rules.KnownOrder == SmartOrder.Newest)
            notes.Add(T("The services don't say when you added a song. It counts from the day Songless first saw it."));
        _note.Text = string.Join(" ", notes);
        _note.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border RuleRow(int at, SmartRule rule)
    {
        var kind = new ComboBox { Header = T("Rule"), MinWidth = 180 };
        foreach (var k in Kinds) kind.Items.Add(SmartText.Name(k));
        kind.SelectedIndex = Array.IndexOf(Kinds, rule.Known ?? SmartKind.Artist);
        kind.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            Change(at, _ => Fresh(Kinds[kind.SelectedIndex]));
            // Later: the box still closes, and the row is made anew.
            DispatcherQueue.TryEnqueue(() =>
            {
                DrawRules();
                if (_rows.Children.ElementAtOrDefault(at) is Border card) ListHelpers.Descendant<ComboBox>(card)?.Focus(FocusState.Programmatic);
            });
        };
        var parts = new FlowPanel { Spacing = 12, LineSpacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { kind } };
        switch (rule.Known)
        {
            case SmartKind.Played:
                parts.Children.Add(Choice(T("How Often"), T("At Least"), T("Fewer Than")));
                parts.Children.Add(Field(T("Times"), rule.Count ?? 1, 1, 10_000, v => Change(at, r => r with { Count = v })));
                parts.Children.Add(Field(T("In the Last Days"), rule.Days, 1, 3650, v => Change(at, r => r with { Days = v }), T("Ever")));
                break;
            case SmartKind.Unheard:
                parts.Children.Add(Field(T("Days"), rule.Days, 1, 3650, v => Change(at, r => r with { Days = v })));
                break;
            case SmartKind.YearAgo:
                parts.Children.Add(Choice(T("Condition"), T("Yes"), T("No")));
                parts.Children.Add(Field(T("Days Before and After"), rule.Days, 1, 3650, v => Change(at, r => r with { Days = v })));
                break;
            case SmartKind.Added:
                parts.Children.Add(Choice(T("When"), T("In the Last"), T("Longer Ago Than")));
                parts.Children.Add(Field(T("Days"), rule.Days, 1, 3650, v => Change(at, r => r with { Days = v })));
                break;
            case SmartKind.Liked:
            case SmartKind.Downloaded:
                parts.Children.Add(Choice(T("Condition"), T("Yes"), T("No")));
                break;
            case SmartKind.Artist:
            case SmartKind.Title:
                parts.Children.Add(Choice(T("Condition"), T("Contains"), T("Doesn't Contain")));
                parts.Children.Add(rule.Known == SmartKind.Artist ? Artists(at, rule) : Words(at, rule));
                break;
            case SmartKind.Service:
                parts.Children.Add(Choice(T("Condition"), T("Is"), T("Is Not")));
                parts.Children.Add(ServiceBox(at, rule));
                break;
            case SmartKind.Length:
                parts.Children.Add(Between(T("From (Minutes)"), Minutes(rule.From), 0.5, (r, v) => r with { From = v * 60 }));
                parts.Children.Add(Between(T("To (Minutes)"), Minutes(rule.To), 0.5, (r, v) => r with { To = v * 60 }));
                break;
            case SmartKind.Tempo:
                parts.Children.Add(Between(T("From (BPM)"), rule.From, 5, (r, v) => r with { From = v }));
                parts.Children.Add(Between(T("To (BPM)"), rule.To, 5, (r, v) => r with { To = v }));
                break;
            case SmartKind.Key:
                parts.Children.Add(Choice(T("Condition"), T("Is"), T("Is Not")));
                parts.Children.Add(KeyBox(at, rule));
                if (rule.Not != true)
                {
                    var near = new CheckBox { Content = T("Also Keys That Go With It"), IsChecked = rule.Count == 1, VerticalAlignment = VerticalAlignment.Bottom };
                    near.Click += (_, _) => Change(at, r => r with { Count = near.IsChecked == true ? 1 : null });
                    parts.Children.Add(near);
                }
                break;
            case SmartKind.Energy:
                parts.Children.Add(Between(T("From (0–100)"), rule.From, 5, (r, v) => r with { From = v }));
                parts.Children.Add(Between(T("To (0–100)"), rule.To, 5, (r, v) => r with { To = v }));
                break;
        }
        var remove = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 12 }, Width = 40, Height = 40, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(remove, F("Remove the rule “{0}”", SmartText.Name(rule.Known ?? SmartKind.Artist)));
        ToolTipService.SetToolTip(remove, T("Remove"));
        remove.Click += (_, _) =>
        {
            _rules = _rules with { Rules = [.. _rules.Rules.Where((_, i) => i != at)] };
            DrawRules();
            Ask();
        };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(parts);
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);
        var card = ConvertParts.Themed<Border>("<Border CornerRadius='8' Padding='16,12,8,12' Background='{ThemeResource CardBackgroundFillColorDefaultBrush}' BorderThickness='1' BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'/>");
        card.Child = row;
        return card;

        ComboBox Choice(string header, string yes, string no)
        {
            var box = new ComboBox { Header = header, MinWidth = 130 };
            box.Items.Add(yes);
            box.Items.Add(no);
            box.SelectedIndex = rule.Not == true ? 1 : 0;
            box.SelectionChanged += (_, _) => Change(at, r => r with { Not = box.SelectedIndex == 1 ? true : null });
            return box;
        }

        NumberBox Between(string header, double? value, double step, Func<SmartRule, double?, SmartRule> set)
        {
            var box = Number(header, 0, 1000);
            box.SmallChange = step;
            box.Value = value ?? double.NaN;
            box.PlaceholderText = T("Any");
            box.ValueChanged += (_, _) => Change(at, r => set(r, double.IsNaN(box.Value) ? null : box.Value));
            return box;
        }
    }

    private static NumberBox Number(string header, double least, double most) => new()
    {
        Header = header, Minimum = least, Maximum = most, SmallChange = 1, MinWidth = 124, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
    };

    private static double? Minutes(double? seconds) => seconds is { } s ? Math.Round(s / 60, 2) : null;

    private static int? Whole(NumberBox box) => double.IsNaN(box.Value) ? null : (int)Math.Round(box.Value);

    private static NumberBox Field(string header, int? value, int least, int most, Action<int?> changed, string? empty = null)
    {
        var box = Number(header, least, most);
        box.Value = value ?? double.NaN;
        box.PlaceholderText = empty ?? "";
        box.ValueChanged += (_, _) => changed(Whole(box));
        return box;
    }

    private TextBox Words(int at, SmartRule rule)
    {
        var box = new TextBox { Header = T("Words"), Text = rule.Text ?? "", MinWidth = 220 };
        box.TextChanged += (_, _) => Change(at, r => r with { Text = box.Text });
        return box;
    }

    private AutoSuggestBox Artists(int at, SmartRule rule)
    {
        var box = new AutoSuggestBox { Header = T("Artist"), Text = rule.Text ?? "", MinWidth = 220 };
        box.TextChanged += (_, e) =>
        {
            Change(at, r => r with { Text = box.Text });
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var typed = box.Text.Trim();
            box.ItemsSource = typed.Length == 0 ? null
                : _artists.Where(a => CultureInfo.CurrentUICulture.CompareInfo.IndexOf(a, typed, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0).Take(8).ToList();
        };
        return box;
    }

    private ComboBox KeyBox(int at, SmartRule rule)
    {
        var box = new ComboBox { Header = T("Key"), MinWidth = 160 };
        for (var key = 0; key < 24; key++) box.Items.Add(SmartText.KeyName(key));
        box.SelectedIndex = SongTraits.KeyOfCamelot(rule.Text) ?? 7;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) Change(at, r => r with { Text = SongTraits.Camelot(box.SelectedIndex) });
        };
        return box;
    }

    private ComboBox ServiceBox(int at, SmartRule rule)
    {
        var box = new ComboBox { Header = T("Service"), MinWidth = 160 };
        var services = App.Services.Providers.Select(p => p.Id).ToList();
        foreach (var service in services) box.Items.Add(service.DisplayName());
        box.SelectedIndex = services.FindIndex(s => s.RawValue() == rule.Text);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) Change(at, r => r with { Text = services[box.SelectedIndex].RawValue() });
        };
        return box;
    }

    private Button ExampleCard(SmartText.Example example)
    {
        var texts = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = example.Title, Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = example.Detail, Style = Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap },
            },
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new FontIcon { Glyph = example.Glyph, FontSize = 18 });
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);
        var card = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(14, 10, 14, 10), MinHeight = 76,
        };
        AutomationProperties.SetName(card, $"{example.Title}, {example.Detail}");
        AutomationProperties.SetAutomationId(card, "SmartExample-" + example.Id);
        card.Click += (_, _) => Take(example);
        return card;
    }

    /// <summary>Starts over from an example; the name follows, unless the listener wrote one.</summary>
    internal void Take(SmartText.Example example)
    {
        _rules = example.Rules;
        if (_name.Text == _named || _name.Text.Trim().Length == 0) _named = _name.Text = example.Title;
        Draw();
        Ask();
    }

    /// <summary>Other rules, for the self-test.</summary>
    internal void Take(SmartRules rules)
    {
        _rules = rules;
        Draw();
        Ask();
    }

    // MARK: The songs found

    private async Task PreviewAsync()
    {
        _later.Stop();
        var asked = ++_asked;
        var rules = _rules;
        _busy.IsActive = true;
        var songs = await Smart.PreviewAsync(rules, _seed);
        if (asked != _asked) return;
        _busy.IsActive = false;
        _list.ItemsSource = songs;
        var empty = rules.Rules.All(r => !r.IsComplete);
        _count.Text = empty ? T("Add a rule to see songs here.") : songs.Count == 0 ? T("No song fits right now.")
            : F("Finds now: {0}", ViewModels.Format.Songs(songs.Count, songs.Sum(t => t.Duration ?? 0)));
        _save.IsEnabled = !empty;
    }

    private static Grid Row(Track track) =>
        ConvertParts.Row(ConvertParts.Cover(track, 40), ConvertParts.SongLine(track, null, null), new StackPanel());

    // MARK: Done

    internal async Task SaveAsync()
    {
        _later.Stop();
        _save.IsEnabled = false;
        var rules = _rules with { Rules = [.. _rules.Rules.Where(r => r.IsComplete)] };
        if (_id is { } id)
        {
            // Filled behind the page the listener goes back to.
            _ = Smart.SetAsync(id, rules);
            Leave();
            return;
        }
        var frame = Frame;
        var made = await Smart.CreateAsync(_name.Text, rules, _seed);
        // Gone on to another page meanwhile: the playlist is in the library.
        if (made is not null && !ReferenceEquals(frame.Content, this)) return;
        if (made is not { } mix)
        {
            ShellPage.Current.ShowNotice(T("There is no room for more smart playlists."), InfoBarSeverity.Warning);
            _save.IsEnabled = true;
            return;
        }
        ShellPage.Current.Navigate("mix", mix.Id.ToString());
        if (frame.BackStack.LastOrDefault()?.SourcePageType == typeof(SmartPage)) frame.BackStack.RemoveAt(frame.BackStack.Count - 1);
    }

    private void Leave()
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else ShellPage.Current.Navigate("library");
    }
}
