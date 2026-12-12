using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

/// <summary>
/// The row under a library list's title (Liked Songs, Songs, Albums, Artists): the marks of the services it shows, a
/// find box, and Sort and Filter (Sort By, and one service when the list mixes several), as the iPhone's library lists.
/// </summary>
internal sealed class LibraryTools : Grid
{
    private readonly LibraryViewModel _vm;
    private readonly StackPanel _marks = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _find = new() { Width = 240 };
    private readonly DropDownButton _menuButton = new();
    private readonly FontIcon _menuIcon = new() { Glyph = "\uE71C", FontSize = 14 };

    /// <summary>The find box (Ctrl+F goes there).</summary>
    public TextBox FindBox => _find;

    /// <summary>Loads the list again (F5 too).</summary>
    public RefreshButton Refresh { get; }

    /// <summary>An order was picked in the menu.</summary>
    public event Action? SortPicked;

    public LibraryTools(LibraryViewModel vm)
    {
        _vm = vm;
        ColumnSpacing = 8;
        Margin = new Thickness(0, 4, 0, 8);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Children.Add(_marks);

        AutomationProperties.SetAutomationId(_find, "LibraryFind");
        _find.TextChanged += (_, _) => _vm.SetFilter(_find.Text);
        SetColumn(_find, 1);
        Children.Add(_find);

        _menuButton.Content = _menuIcon;
        AutomationProperties.SetAutomationId(_menuButton, "LibrarySortFilter");
        AutomationProperties.SetName(_menuButton, Strings.T("Sort and Filter"));
        ToolTipService.SetToolTip(_menuButton, Strings.T("Sort and Filter"));
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => Fill(menu);
        _menuButton.Flyout = menu;
        SetColumn(_menuButton, 2);
        Children.Add(_menuButton);

        Refresh = new RefreshButton(_vm.RefreshAsync);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(Refresh.View, 3);
        Children.Add(Refresh.View);

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryViewModel.ShownServices) or nameof(LibraryViewModel.IsNarrowed)) Update();
        };
    }

    /// <summary>A new list (another kind, or loaded again): its find prompt, the box cleared.</summary>
    public void Reset(string title)
    {
        _find.PlaceholderText = Strings.F("Find in {0}", title);
        AutomationProperties.SetName(_find, _find.PlaceholderText);
        if (_find.Text.Length > 0) _find.Text = "";
        Update();
    }

    private void Update()
    {
        _marks.Children.Clear();
        foreach (var service in _vm.ShownServices)
        {
            var mark = Controls.BrandMarks.For(service, 16);
            ToolTipService.SetToolTip(mark, service.DisplayName());
            AutomationProperties.SetName(mark, service.DisplayName());
            _marks.Children.Add(mark);
        }
        // In the accent color while something other than the default is chosen (the iPhone fills its button).
        if (_vm.IsNarrowed) _menuIcon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        else _menuIcon.ClearValue(IconElement.ForegroundProperty);
    }

    private void Fill(MenuFlyout menu)
    {
        menu.Items.Clear();
        menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("Sort By"), IsEnabled = false });
        var artists = _vm.Kind == LibraryKind.Artists;
        Sort(menu, Strings.T("Recently Added"), LibrarySort.Recent, "recent");
        Sort(menu, artists ? Strings.T("Name") : Strings.T("Title"), LibrarySort.Title, "title");
        if (!artists) Sort(menu, Strings.T("Artist"), LibrarySort.Artist, "artist");
        var services = _vm.AllServices;
        if (services.Count < 2) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("Service"), IsEnabled = false });
        Service(menu, Strings.T("All Services"), null, "all");
        foreach (var id in services) Service(menu, id.DisplayName(), id, id.RawValue());
    }

    private void Sort(MenuFlyout menu, string text, LibrarySort sort, string id)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = "LibrarySort", IsChecked = _vm.Sort == sort };
        AutomationProperties.SetAutomationId(item, "LibrarySort-" + id);
        // Picked (a click checks it): the radio's check, not Click, so keyboard and automation pick it too.
        item.RegisterPropertyChangedCallback(ToggleMenuFlyoutItem.IsCheckedProperty, (_, _) =>
        {
            if (!item.IsChecked || _vm.Sort == sort) return;
            _vm.SetSort(sort);
            SortPicked?.Invoke();
        });
        menu.Items.Add(item);
    }

    private void Service(MenuFlyout menu, string text, ProviderId? service, string id)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = "LibraryService", IsChecked = _vm.OnlyService == service };
        AutomationProperties.SetAutomationId(item, "LibraryService-" + id);
        item.RegisterPropertyChangedCallback(ToggleMenuFlyoutItem.IsCheckedProperty, (_, _) =>
        {
            if (item.IsChecked && _vm.OnlyService != service) _vm.SetService(service);
        });
        menu.Items.Add(item);
    }
}
