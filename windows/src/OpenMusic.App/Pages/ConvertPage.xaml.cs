using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>
/// Convert Playlist's check before anything is created (the iPhone's review sheet): what each song was matched with, the
/// unsure ones first, with other matches, a search, Skip and a short preview; then Create. Opened by
/// <see cref="PlaylistTransfer.ConvertAsync"/> with its <see cref="ConvertSession"/> as the parameter.
/// </summary>
public sealed partial class ConvertPage : Page
{
    private ConvertSession? _session;
    private readonly PreviewPlayer _preview = new();
    private readonly ObservableCollection<object> _items = [];
    private readonly ListView _list;
    private readonly TextBlock _title = Title("");
    private readonly TextBox _name = new() { Header = T("Playlist Name"), Width = 400, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ToggleSwitch _mix = new() { Header = T("Make a Songless Playlist"), OnContent = T("On"), OffContent = T("Off") };
    private readonly TextBlock _mixNote = Secondary("");
    private readonly StackPanel _mixPanel = new() { Spacing = 4, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _create = new() { Style = Style("AccentButtonStyle"), MinWidth = 180 };
    private readonly Button _delete = new() { Content = T("Delete Playlist") };
    private readonly TextBlock _count = Secondary("");
    private readonly ProgressBar _progress = new() { Width = 160, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private bool _matchedOpen;
    private bool _filling;

    /// <summary>A heading between the rows. The matched songs' heading opens and closes them.</summary>
    private sealed record Heading(string Text, string Glyph, Windows.UI.Color Color, bool Expands = false, string? Note = null);

    public ConvertPage()
    {
        InitializeComponent();
        var header = new StackPanel();
        header.Children.Add(_title);
        var intro = Secondary(T("Check the songs Songless isn't sure about before the playlist is created."));
        intro.Margin = new Thickness(0, 4, 0, 16);
        header.Children.Add(intro);
        AutomationProperties.SetAutomationId(_name, "ConvertName");
        _name.TextChanged += (_, _) => { if (_session is { } s && !_filling) s.Name = _name.Text; };
        header.Children.Add(_name);
        AutomationProperties.SetAutomationId(_mix, "ConvertMakeMix");
        _mix.Toggled += (_, _) =>
        {
            if (_session is not { } s || _filling) return;
            s.SaveAsMix = _mix.IsOn;
            DrawBar();
        };
        _mixPanel.Children.Add(_mix);
        _mixPanel.Children.Add(_mixNote);
        header.Children.Add(_mixPanel);

        _list = new ListView
        {
            ItemsSource = _items,
            SelectionMode = ListViewSelectionMode.None,
            Header = header,
            Padding = new Thickness(36, 20, 36, 12),
            // Tab goes through each row's buttons, not from the whole list to what's after it.
            TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local,
            ItemContainerTransitions = [],
            ItemTemplate = (DataTemplate)XamlReader.Load("""<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Border /></DataTemplate>"""),
            ItemContainerStyle = (Style)XamlReader.Load("""
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListViewItem" BasedOn="{StaticResource DefaultListViewItemStyle}">
                  <Setter Property="HorizontalContentAlignment" Value="Stretch" />
                  <Setter Property="Padding" Value="0" />
                  <Setter Property="IsTabStop" Value="False" />
                </Style>
                """),
        };
        AutomationProperties.SetAutomationId(_list, "ConvertRows");
        AutomationProperties.SetName(_list, T("Convert Playlist"));
        _list.ContainerContentChanging += (_, e) =>
        {
            if (e.ItemContainer.ContentTemplateRoot is Border border) border.Child = e.InRecycleQueue ? null : Draw(e.Item);
            e.Handled = true;
        };

        AutomationProperties.SetAutomationId(_create, "ConvertCreate");
        AutomationProperties.SetAutomationId(_delete, "ConvertDelete");
        _create.Click += (_, _) =>
        {
            if (_session is not { } s) return;
            _preview.Stop();
            _ = PlaylistTransfer.CreateAsync(s);
        };
        _delete.Click += (_, _) => { if (_session is { } s) _ = PlaylistTransfer.DiscardAsync(s); };
        _count.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(36, 12, 36, 16) };
        bar.Children.Add(_create);
        bar.Children.Add(_delete);
        bar.Children.Add(_progress);
        bar.Children.Add(_count);
        var edge = ConvertParts.Themed<Border>("<Border BorderThickness='0,1,0,0' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}'/>");
        edge.Child = bar;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_list);
        Grid.SetRow(edge, 1);
        root.Children.Add(edge);
        Content = root;
        _preview.Changed += RedrawPreviews;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not ConvertSession session) return;
        _session = session;
        session.CheckJob();
        session.Changed += OnChanged;
        PlaylistTransfer.Jobs.Removed += session.CheckJob;
        // Nothing to check: the matched songs are shown right away.
        _matchedOpen = session.Rows.All(r => r.Confidence == SongMatching.Confidence.Confident);
        _filling = true;
        _title.Text = session.IsList ? session.Title : F("Convert “{0}”", session.Title);
        _name.Text = session.Name;
        _mix.IsOn = session.SaveAsMix;
        _filling = false;
        Fill();
        DrawBar();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _preview.Stop();
        if (_session is not { } session) return;
        session.Changed -= OnChanged;
        PlaylistTransfer.Jobs.Removed -= session.CheckJob;
    }

    private void Fill()
    {
        if (_session is not { } session) return;
        _items.Clear();
        var unsure = session.Group(SongMatching.Confidence.Unsure);
        var missing = session.Group(SongMatching.Confidence.NotFound);
        var matched = session.Group(SongMatching.Confidence.Confident);
        if (unsure.Count > 0)
        {
            _items.Add(new Heading(F("Check These ({0})", unsure.Count), "", Windows.UI.Color.FromArgb(255, 0xE0, 0x8A, 0x1E)));
            foreach (var row in unsure) _items.Add(row);
        }
        if (missing.Count > 0)
        {
            _items.Add(new Heading(F("Not Found ({0})", missing.Count), "", Windows.UI.Color.FromArgb(255, 0xD9, 0x4A, 0x4A)));
            foreach (var row in missing) _items.Add(row);
        }
        if (matched.Count == 0) return;
        _items.Add(new Heading(matched.Count == 1 ? T("1 song matched") : F("{0} songs matched", matched.Count), "", Windows.UI.Color.FromArgb(255, 0x3F, 0xA6, 0x5A), Expands: true,
            Note: matched.Any(r => r.Remembered) ? T("Some choices come from an earlier conversion.") : null));
        if (_matchedOpen) foreach (var row in matched) _items.Add(row);
    }

    private void OnChanged()
    {
        foreach (var (item, root) in Shown().ToList())
            if (item is ConvertRow) root.Child = Draw(item);
        DrawBar();
    }

    /// <summary>The bar under the list: what Create does, and how far it is.</summary>
    private void DrawBar()
    {
        if (_session is not { } session) return;
        var service = session.Target.Id.DisplayName();
        var foreign = session.ForeignCount;
        var job = session.Job;
        // A list's songs can go either way, where the service takes playlists at all.
        _mixPanel.Visibility = (session.IsList ? PlaylistTransfer.CanWrite(session.Target) : foreign > 0 || session.SaveAsMix) && job is null ? Visibility.Visible : Visibility.Collapsed;
        _mixNote.Text = session.SaveAsMix || foreign == 0 ? T("A Songless Playlist can hold songs from every service; each plays through its own.")
            : foreign == 1 ? F("1 song you picked is from another service. A {0} playlist can't hold it, so it's left out; a Songless Playlist can mix services.", service)
            : F("{0} songs you picked are from other services. A {1} playlist can't hold them, so they're left out; a Songless Playlist can mix services.", foreign, service);
        var count = session.Included.Count;
        _create.Content = job is not null ? T("Continue") : session.SaveAsMix ? T("Create Songless Playlist") : F("Create on {0}", service);
        _create.IsEnabled = !session.IsCreating && count > 0;
        _delete.Visibility = job is not null && !session.IsCreating ? Visibility.Visible : Visibility.Collapsed;
        _name.IsEnabled = job is null && !session.IsCreating;
        _mix.IsEnabled = !session.IsCreating;
        _progress.Visibility = session.IsCreating ? Visibility.Visible : Visibility.Collapsed;
        _progress.IsIndeterminate = job is null;
        _progress.Maximum = Math.Max(1, job?.Total ?? 1);
        _progress.Value = job?.Done ?? 0;
        _count.Text = job is not null ? F("{0} of {1} songs added to “{2}” on {3}.", job.Done, job.Total, job.Title, service) : Songs(count);
    }

    // MARK: Rows

    private FrameworkElement Draw(object item) => item is Heading h ? DrawHeading(h) : DrawRow((ConvertRow)item);

    private FrameworkElement DrawHeading(Heading heading)
    {
        var text = new TextBlock { Text = heading.Text, Style = Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(new FontIcon { Glyph = heading.Glyph, FontSize = 16, Foreground = new SolidColorBrush(heading.Color) });
        line.Children.Add(text);
        if (!heading.Expands)
        {
            line.Margin = new Thickness(0, 24, 0, 8);
            return line;
        }
        line.Children.Add(new FontIcon { Glyph = _matchedOpen ? "" : "", FontSize = 12 });
        var button = new Button { Content = line, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Margin = new Thickness(-12, 0, 0, 0) };
        AutomationProperties.SetAutomationId(button, "ConvertMatched");
        AutomationProperties.SetName(button, heading.Text);
        button.Click += (_, _) =>
        {
            _matchedOpen = !_matchedOpen;
            var at = _items.IndexOf(heading);
            if (_matchedOpen)
                foreach (var row in _session!.Group(SongMatching.Confidence.Confident)) _items.Add(row);
            else
                while (_items.Count > at + 1) _items.RemoveAt(_items.Count - 1);
            if (_list.ContainerFromItem(heading) is ListViewItem { ContentTemplateRoot: Border border }) border.Child = Draw(heading);
            FocusRow(heading, "ConvertMatched");
        };
        var panel = new StackPanel { Margin = new Thickness(0, 20, 0, 8), Spacing = 4 };
        panel.Children.Add(button);
        if (heading.Note is { } note) panel.Children.Add(Secondary(note));
        return panel;
    }

    private FrameworkElement DrawRow(ConvertRow row)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Opacity = row.Skipped ? 0.55 : 1 };
        if (row.Choice is { } choice)
        {
            texts.Children.Add(ConvertParts.SongLine(choice, row.Source, _session!.Target.Id));
            texts.Children.Add(ConvertParts.SourceLine(row.Source));
        }
        else
        {
            texts.Children.Add(ConvertParts.SongLine(row.Source, null, null));
            if (row.Failed) texts.Children.Add(Secondary(T("The search didn't go through. Try searching again.")));
        }
        var art = ConvertParts.Cover(row.Choice ?? row.Source, 48);
        art.Opacity = row.IsIncluded ? 1 : 0.5;
        return ConvertParts.Row(art, texts, Actions(row));
    }

    private StackPanel Actions(ConvertRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (row.Choice is { } choice) panel.Children.Add(ConvertParts.PreviewButton(choice, _preview));
        if (row.Added)
        {
            // In the new playlist already (a conversion that broke off): nothing to change here.
            var added = new FontIcon { Glyph = "", FontSize = 14, Margin = new Thickness(8, 0, 8, 0) };
            AutomationProperties.SetName(added, T("In the playlist"));
            ToolTipService.SetToolTip(added, T("In the playlist"));
            panel.Children.Add(added);
            return panel;
        }
        void Add(Control button, string id, string name)
        {
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, $"{name}, {row.Source.DisplayTitle}");
            button.IsEnabled = _session?.IsCreating != true;
            panel.Children.Add(button);
        }
        if (row.Candidates.Count > 1 || row.Candidates.Any(c => c.Track.Id != row.Choice?.Id))
        {
            var menu = new MenuFlyout();
            foreach (var (track, score) in row.Candidates)
            {
                var item = new RadioMenuFlyoutItem
                {
                    Text = string.Join(" · ", new[] { track.DisplayTitle, ConvertParts.ArtistAndLength(track), string.Join(", ", ConvertParts.Hints(score).Select(h => h.Text)) }.Where(s => s.Length > 0)),
                    IsChecked = !row.Skipped && row.Choice?.Id == track.Id,
                };
                item.Click += (_, _) => { _session!.Choose(row, track); FocusRow(row, "ConvertOther"); };
                menu.Items.Add(item);
            }
            Add(new DropDownButton { Content = T("Other Match"), Flyout = menu }, "ConvertOther", T("Other Match"));
        }
        var search = new Button { Content = T("Search…") };
        search.Click += async (_, _) =>
        {
            _preview.Stop();
            if (await ConvertParts.SearchAsync(_session!, row, _preview) is { } picked)
            {
                _session!.Choose(row, picked);
                if (picked.Provider != _session.Target.Id && !_session.SaveAsMix)
                    ShellPage.Current.ShowNotice(T("Only a Songless Playlist can hold this song"), InfoBarSeverity.Informational);
            }
            FocusRow(row, "ConvertSearch");
        };
        Add(search, "ConvertSearch", T("Search…"));
        var skipText = row.Skipped ? T("Skipped") : T("Skip");
        var skip = new Button { Content = skipText, MinWidth = 96 };
        skip.Click += (_, _) => { _session!.SetSkipped(row, !row.Skipped); FocusRow(row, "ConvertSkip"); };
        Add(skip, "ConvertSkip", skipText);
        return panel;
    }

    private void RedrawPreviews()
    {
        foreach (var (_, root) in Shown())
            if (Find(root, "ConvertPreview") is Button button) ConvertParts.ShowPreviewState(button, _preview);
    }

    /// <summary>The rows that exist right now (the list makes only those near the view).</summary>
    private IEnumerable<(object Item, Border Root)> Shown()
    {
        for (var i = 0; i < _items.Count; i++)
            if (_list.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: Border border }) yield return (_items[i], border);
    }

    /// <summary>A redrawn row has new buttons: the keyboard stays on the one that was pressed.</summary>
    private void FocusRow(object item, string id) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_list.ContainerFromItem(item) is ListViewItem { ContentTemplateRoot: Border border })
            (Find(border, id) ?? Find(border, "ConvertSearch"))?.Focus(FocusState.Programmatic);
    });

    private static Control? Find(DependencyObject root, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Control control && AutomationProperties.GetAutomationId(control) == id) return control;
            if (Find(child, id) is { } deeper) return deeper;
        }
        return null;
    }
}
