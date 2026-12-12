using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace OpenMusic.App.Controls;

/// <summary>
/// The command palette (Ctrl+K), over the window: type a few letters, Enter does the marked line. Everything works from
/// the keyboard while the cursor stays in the box: Up and Down (around the ends), Page Up and Page Down, Esc closes; a
/// song also takes Ctrl+Enter (play next) and Alt+Enter (add to the queue).
/// </summary>
internal sealed partial class CommandPalette : Grid
{
    private readonly TextBox _box;
    private readonly ListView _list;
    private readonly TextBlock _hint;
    private readonly Border _panel;
    private IReadOnlyList<PaletteItem> _all = [];
    private IReadOnlyList<PaletteItem> _shown = [];
    private Control? _before;

    public CommandPalette()
    {
        Visibility = Visibility.Collapsed;
        // A dark veil in both themes, as behind a dialog.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x59, 0, 0, 0));
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        AutomationProperties.SetAutomationId(this, "CommandPalette");
        _box = new TextBox { PlaceholderText = Strings.T("Commands, pages, playlists, songs…"), FontSize = 16, MinHeight = 44, Padding = new Thickness(12, 10, 12, 8), IsSpellCheckEnabled = false };
        AutomationProperties.SetName(_box, Strings.T("Command Palette"));
        AutomationProperties.SetAutomationId(_box, "PaletteBox");
        _list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, IsTabStop = false, MaxHeight = 440, Margin = new Thickness(-4, 0, -4, 0) };
        // Lines are there at once: the standard transitions leave an empty space while the list grows.
        _list.ItemContainerTransitions = [];
        AutomationProperties.SetName(_list, Strings.T("Command Palette"));
        AutomationProperties.SetAutomationId(_list, "PaletteList");
        _hint = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 0) };
        var content = new Grid { RowSpacing = 8 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(_box);
        SetRow(_list, 1);
        content.Children.Add(_list);
        SetRow(_hint, 2);
        content.Children.Add(_hint);
        _panel = new Border
        {
            Style = Ui.Style("OpenMusicPaletteStyle"), Child = content, MaxWidth = 640, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 64, 16, 24), Translation = new System.Numerics.Vector3(0, 0, 48), Shadow = new ThemeShadow(),
        };
        Children.Add(_panel);

        _box.TextChanged += (_, _) => Fill();
        _list.ItemClick += (_, e) =>
        {
            if (_list.Items.IndexOf(e.ClickedItem) is >= 0 and var at && at < _shown.Count) Run(_shown[at]);
        };
        _list.SelectionChanged += (_, _) => UpdateHint();
        // Before the box and the shell's shortcuts see the keys.
        PreviewKeyDown += OnPreviewKeyDown;
        PointerPressed += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject at || !ListHelpers.IsInside(at, _panel)) Close();
            e.Handled = true;
        };
        SizeChanged += (_, e) => _list.MaxHeight = Math.Clamp(e.NewSize.Height - 250, 120, 440);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>For the self-test: what is listed, and the marked line.</summary>
    internal string State => $"{_shown.Count} lines, marked {_list.SelectedIndex}: " + string.Join(" | ", _shown.Take(6).Select(i => $"{i.Title} [{i.Kind}{(i.Keys.Length > 0 ? ", " + i.Keys : "")}]"));

    public void Open()
    {
        if (IsOpen) return;
        _before = FocusManager.GetFocusedElement(XamlRoot) as Control;
        _all = PaletteItems.Gather();
        _box.Text = "";
        Visibility = Visibility.Visible;
        Fill();
        _box.Focus(FocusState.Programmatic);
        if (_box.FocusState == FocusState.Unfocused) DispatcherQueue.TryEnqueue(() => _box.Focus(FocusState.Programmatic));
    }

    public void Close(bool restoreFocus = true)
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        (_all, _shown) = ([], []);
        if (restoreFocus) _before?.Focus(FocusState.Programmatic);
        _before = null;
    }

    internal void Type(string text)
    {
        _box.Text = text;
        Fill();
    }

    private void Fill()
    {
        if (!IsOpen) return;
        _shown = PaletteItems.Find(_all, _box.Text);
        // The lines are made once and show something else with every letter.
        while (_list.Items.Count > _shown.Count) _list.Items.RemoveAt(_list.Items.Count - 1);
        while (_list.Items.Count < _shown.Count) _list.Items.Add(new Line());
        for (var i = 0; i < _shown.Count; i++) ((Line)_list.Items[i]).Show(_shown[i]);
        _list.SelectedIndex = _shown.Count > 0 ? 0 : -1;
        if (_shown.Count > 0) _list.ScrollIntoView(_list.Items[0]);
        UpdateHint();
        Announce();
    }

    private PaletteItem? Marked => _list.SelectedIndex >= 0 && _list.SelectedIndex < _shown.Count ? _shown[_list.SelectedIndex] : null;

    private void UpdateHint() => _hint.Text = Marked is { Song: not null }
        ? string.Join("   ", $"{Strings.T("Play")}: Enter", $"{Strings.T("Play Next")}: {Shortcuts.KeysText("Ctrl+Enter")}", $"{Strings.T("Add to Queue")}: {Shortcuts.KeysText("Alt+Enter")}")
        : Strings.T("Arrow keys choose, Enter runs, Esc closes.");

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = Press(e.Key, IsDown(VirtualKey.Control), IsDown(VirtualKey.Menu));
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    internal bool Press(VirtualKey key, bool ctrl, bool alt)
    {
        switch (key)
        {
            case VirtualKey.Escape: Close(); return true;
            case VirtualKey.Down: Mark(_list.SelectedIndex + 1, around: true); return true;
            case VirtualKey.Up: Mark(_list.SelectedIndex - 1, around: true); return true;
            case VirtualKey.PageDown: Mark(_list.SelectedIndex + 8, around: false); return true;
            case VirtualKey.PageUp: Mark(_list.SelectedIndex - 8, around: false); return true;
            case VirtualKey.Enter:
                if (Marked is not { } item) return true;
                if (item.Song is { } song && (ctrl || alt))
                {
                    Close();
                    if (ctrl) MediaMenus.PlayNext([song], song.DisplayTitle);
                    else MediaMenus.AddToQueue([song], song.DisplayTitle);
                }
                else Run(item);
                return true;
            default: return false;
        }
    }

    private void Mark(int index, bool around)
    {
        if (_shown.Count == 0) return;
        index = around ? (index + _shown.Count) % _shown.Count : Math.Clamp(index, 0, _shown.Count - 1);
        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.Items[index]);
        Announce();
    }

    /// <summary>Screen readers hear the marked line while the focus stays in the box.</summary>
    private void Announce()
    {
        if (Marked is not { } item || !AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged)) return;
        FrameworkElementAutomationPeer.FromElement(_box)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, Line.Say(item), "palette");
    }

    private void Run(PaletteItem item)
    {
        // First back to where the listener was: a command may act on the focused control, or move the focus itself.
        Close();
        Log.Info($"palette: {item.Kind}");
        item.Run();
    }

    /// <summary>One line: cover or icon, name, what else there is to say, what it is or its shortcut.</summary>
    private sealed partial class Line : Grid
    {
        private readonly FontIcon _icon = new() { FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly ArtworkView _art = new() { Width = 32, Height = 32, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        private readonly TextBlock _detail = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        private readonly TextBlock _kind = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _keys = new() { Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
        private readonly Border _cap;

        public Line()
        {
            ColumnSpacing = 12;
            Height = 44;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Children.Add(_icon);
            Children.Add(_art);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _detail } };
            SetColumn(texts, 1);
            Children.Add(texts);
            _cap = new Border { Style = Ui.Style("OpenMusicKeyCapStyle"), Child = _keys, VerticalAlignment = VerticalAlignment.Center };
            var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _kind, _cap } };
            SetColumn(end, 2);
            Children.Add(end);
        }

        public void Show(PaletteItem item)
        {
            _title.Text = item.Title;
            _detail.Text = item.Detail;
            _detail.Visibility = item.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _kind.Text = item.Kind;
            _keys.Text = item.Keys;
            _cap.Visibility = item.Keys.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _icon.Glyph = item.Glyph;
            _icon.Visibility = item.Artwork is null ? Visibility.Visible : Visibility.Collapsed;
            _art.Visibility = item.Artwork is null ? Visibility.Collapsed : Visibility.Visible;
            _art.Source = item.Artwork;
            AutomationProperties.SetName(this, Say(item));
        }

        public static string Say(PaletteItem item) => string.Join(", ", new[] { item.Title, item.Detail, item.Kind, item.Keys }.Where(s => s.Length > 0));
    }
}
