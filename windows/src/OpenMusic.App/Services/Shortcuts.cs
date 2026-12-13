using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace OpenMusic.App.Services;

/// <summary>
/// Every keyboard shortcut, in one list: the shell (and the mini player, for the playback ones) registers them as
/// KeyboardAccelerators, Help › Keyboard Shortcuts shows the same list, and tooltips name them from here, so none of
/// them can disagree. Playback goes through <see cref="Transport"/>, so the keys control what the bar shows, or this PC
/// while full screen shows its song.
/// </summary>
public static partial class Shortcuts
{
    public sealed record Shortcut(string Id, string Group, string Action, VirtualKey Key, VirtualKeyModifiers Modifiers, string Keys, Action Run, bool WhileTyping = false);

    public static IReadOnlyList<Shortcut> All { get; } = Build();

    private static IReadOnlyList<Shortcut> Build()
    {
        static ShellPage Shell() => ShellPage.Current;
        const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
        const VirtualKeyModifiers Shift = VirtualKeyModifiers.Shift;
        const VirtualKeyModifiers None = VirtualKeyModifiers.None;
        return
        [
            new("playpause", "Playback", "Play or Pause", VirtualKey.Space, None, "Space", PlayPause),
            new("next", "Playback", "Next Song", VirtualKey.Right, Ctrl, "Ctrl+Right", () => OnScreen(Transport.Next, App.Services.Player.Next)),
            new("previous", "Playback", "Previous Song", VirtualKey.Left, Ctrl, "Ctrl+Left", () => OnScreen(Transport.Previous, App.Services.Player.Previous)),
            new("forward", "Playback", "Forward 10 Seconds", VirtualKey.Right, Shift, "Shift+Right", () => OnScreen(() => Transport.SeekBy(10), () => Transport.SeekByHere(10))),
            new("back", "Playback", "Back 10 Seconds", VirtualKey.Left, Shift, "Shift+Left", () => OnScreen(() => Transport.SeekBy(-10), () => Transport.SeekByHere(-10))),
            new("volumeup", "Playback", "Volume Up", VirtualKey.Up, Ctrl, "Ctrl+Up", () => OnScreen(() => Transport.VolumeBy(0.05), () => Transport.VolumeHere += 0.05)),
            new("volumedown", "Playback", "Volume Down", VirtualKey.Down, Ctrl, "Ctrl+Down", () => OnScreen(() => Transport.VolumeBy(-0.05), () => Transport.VolumeHere -= 0.05)),
            new("mute", "Playback", "Mute or Unmute", VirtualKey.M, None, "M", () => OnScreen(Transport.ToggleMute, Transport.ToggleMuteHere)),
            new("like", "Playback", "Like or Unlike", VirtualKey.L, Ctrl | Shift, "Ctrl+Shift+L", () => OnScreen(Transport.ToggleLike, Transport.ToggleLikeHere)),
            new("shuffle", "Playback", "Shuffle On or Off", VirtualKey.S, Ctrl, "Ctrl+S", () => OnScreen(Transport.ToggleShuffle, Transport.ToggleShuffleHere)),
            new("repeat", "Playback", "Repeat: Off, All, One", VirtualKey.R, Ctrl, "Ctrl+R", () => OnScreen(Transport.CycleRepeat, Transport.CycleRepeatHere)),
            new("newplaylist", "Edit", "New Playlist", VirtualKey.N, Ctrl, "Ctrl+N", () => _ = Shell().NewMixAsync(), WhileTyping: true),
            new("undo", "Edit", "Undo", VirtualKey.Z, Ctrl, "Ctrl+Z", () => Shell().Undo()),
            new("palette", "View", "Command Palette", VirtualKey.K, Ctrl, "Ctrl+K", () => Shell().TogglePalette(), WhileTyping: true),
            new("search", "View", "Find in the List or Search", VirtualKey.F, Ctrl, "Ctrl+F", () => Shell().Find(), WhileTyping: true),
            new("refresh", "View", "Refresh", VirtualKey.F5, None, "F5", () => Shell().RefreshPage(), WhileTyping: true),
            new("nowplaying", "View", "Now Playing", VirtualKey.P, Ctrl, "Ctrl+P", () => Shell().ShowNowPlaying(!Shell().IsNowPlayingOpen), WhileTyping: true),
            new("lyrics", "View", "Lyrics", VirtualKey.L, Ctrl, "Ctrl+L", () => Shell().TogglePane(Controls.SidePaneTab.Lyrics), WhileTyping: true),
            new("queue", "View", "Playing Next", VirtualKey.U, Ctrl, "Ctrl+U", () => Shell().TogglePane(Controls.SidePaneTab.UpNext), WhileTyping: true),
            new("mini", "View", "Mini Player", VirtualKey.M, Ctrl, "Ctrl+M", () => App.MainWindow?.ShowMiniPlayer(), WhileTyping: true),
            new("devices", "View", "Devices", VirtualKey.D, Ctrl, "Ctrl+D", () => Shell().ShowDevices(), WhileTyping: true),
            new("streaminfo", "View", "Stream Info", VirtualKey.I, Ctrl, "Ctrl+I", () => _ = Controls.StreamInfoDialog.ShowAsync(), WhileTyping: true),
            new("fullscreenlyrics", "View", "Full-Screen Lyrics", VirtualKey.F11, None, "F11", () => Shell().ToggleFullscreenLyrics(), WhileTyping: true),
            new("close", "View", "Close Now Playing or the Pane", VirtualKey.Escape, None, "Esc", () => Shell().CloseTopmost()),
            new("goback", "Go", "Back", VirtualKey.Left, VirtualKeyModifiers.Menu, "Alt+Left", () => Shell().GoBack(), WhileTyping: true),
            new("goforward", "Go", "Forward", VirtualKey.Right, VirtualKeyModifiers.Menu, "Alt+Right", () => Shell().GoForward(), WhileTyping: true),
            new("home", "Go", "Home", VirtualKey.Number1, Ctrl, "Ctrl+1", () => Shell().Navigate("home"), WhileTyping: true),
            new("browse", "Go", "Search", VirtualKey.Number2, Ctrl, "Ctrl+2", () => Shell().Navigate("search"), WhileTyping: true),
            new("library", "Go", "Library", VirtualKey.Number3, Ctrl, "Ctrl+3", () => Shell().Navigate("library"), WhileTyping: true),
            new("history", "Go", "History", VirtualKey.Number4, Ctrl, "Ctrl+4", () => Shell().Navigate("history"), WhileTyping: true),
            new("settings", "Go", "Settings", (VirtualKey)188, Ctrl, "Ctrl+,", () => Shell().Navigate("settings"), WhileTyping: true),
            new("help", "Go", "Keyboard Shortcuts", (VirtualKey)191, Ctrl, "Ctrl+/", () => _ = ShowDialogAsync(), WhileTyping: true),
            new("help2", "Go", "Keyboard Shortcuts", VirtualKey.F1, None, "F1", () => _ = ShowDialogAsync(), WhileTyping: true),
        ];
    }

    private static void PlayPause() => OnScreen(Transport.TogglePlayPause, App.Services.Player.TogglePlayPause);

    /// <summary>A playback key controls what is on screen: what the bar controls or, in full screen, this PC, as the
    /// buttons there do.</summary>
    private static void OnScreen(Action bar, Action fullscreen) => (ShellPage.Current.IsFullscreenLyricsOpen ? fullscreen : bar)();

    /// <summary>The keys of shortcut <paramref name="id"/> as people read them in this language ("Strg+L").</summary>
    public static string KeysFor(string id) => All.FirstOrDefault(s => s.Id == id) is { } s ? KeysText(s.Keys) : "";

    /// <summary>A tooltip naming the shortcut: "Lyrics (Ctrl+L)", with the label already translated.</summary>
    public static string Tip(string label, string id) => KeysFor(id) is { Length: > 0 } keys ? $"{label} ({keys})" : label;

    /// <summary>Key names in the language in use (German keyboards say Strg and Umschalt). Words that mean something else
    /// elsewhere in the app ("Left" is an alignment, "Home" a page) have names of their own here.</summary>
    public static string KeysText(string keys) => string.Join("+", keys.Split('+').Select(k => k switch
    {
        "Ctrl" => Strings.T("Ctrl"),
        "Shift" => Strings.T("Shift"),
        "Space" => Strings.T("Space"),
        "Left" => Strings.T("Left Arrow"),
        "Right" => Strings.T("Right Arrow"),
        "Up" => Strings.T("Up Arrow"),
        "Down" => Strings.T("Down Arrow"),
        "PageUp" => Strings.T("Page Up"),
        "PageDown" => Strings.T("Page Down"),
        "Home" => Strings.T("Home Key"),
        "End" => Strings.T("End Key"),
        "Insert" => Strings.T("Insert Key"),
        "Delete" => Strings.T("Delete Key"),
        _ => k,
    }));

    /// <summary>Adds the accelerators to <paramref name="element"/> (the playback ones only, for the mini player). Space
    /// is handled by <see cref="HandleSpace"/> in a key preview (it must not take a key a focused control needs), so it
    /// isn't an accelerator.</summary>
    public static void Register(UIElement element, Func<bool> isTyping, bool playbackOnly = false)
    {
        element.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        foreach (var s in All.Where(s => s.Key != VirtualKey.Space && (!playbackOnly || s.Group == "Playback")))
        {
            var accelerator = new KeyboardAccelerator { Key = s.Key, Modifiers = s.Modifiers };
            accelerator.Invoked += (_, e) =>
            {
                if (ShellPage.Current.IsOnboarding || Dialogs.Current is not null) return;
                // The palette is open: the keys are its own, until it closes.
                if (!playbackOnly && s.Id != "palette" && ShellPage.Current.IsPaletteOpen) return;
                if (!s.WhileTyping && isTyping()) return;
                // Esc first goes to whatever is open (a flyout, a menu); it closes Now Playing or the pane otherwise.
                if (s.Key == VirtualKey.Escape && !ShellPage.Current.CanCloseTopmost) return;
                s.Run();
                e.Handled = true;
            };
            element.KeyboardAccelerators.Add(accelerator);
        }
    }

    /// <summary>
    /// Space plays and pauses, except where the focused control needs it: a text field, and a button, switch, check box,
    /// list row or combo box the listener reached with the keyboard (Tab or arrows), which Space presses as usual. A
    /// control that only has focus because it was clicked doesn't keep Space from the player.
    /// </summary>
    public static void HandleSpace(XamlRoot? root, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || Dialogs.Current is not null) return;
        var focused = FocusManager.GetFocusedElement(root);
        if (IsTyping(focused)) return;
        if (focused is Control { FocusState: FocusState.Keyboard } control && TakesSpace(control)) return;
        PlayPause();
        e.Handled = true;
    }

    public static bool IsTyping(object? focused) => focused is TextBox or AutoSuggestBox or RichEditBox or PasswordBox or NumberBox;

    private static bool TakesSpace(Control control) =>
        control is ButtonBase or ToggleSwitch or ComboBox or SelectorItem or MenuFlyoutItemBase or NavigationViewItem or RatingControl or TreeViewItem;

    /// <summary>Help › Keyboard Shortcuts.</summary>
    public static async Task ShowDialogAsync()
    {
        // In a narrow window the dialog is narrower than its usual width: the texts wrap then instead of being cut off.
        var list = new StackPanel { Spacing = 4, MinWidth = ShellPage.Current.ActualWidth < 600 ? 0 : 420 };
        foreach (var group in All.GroupBy(s => s.Group))
        {
            list.Children.Add(new TextBlock
            {
                Text = Strings.T(group.Key),
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 14, 0, 4),
            });
            foreach (var byAction in group.GroupBy(s => s.Action))
            {
                var row = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = Strings.T(byAction.Key), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                foreach (var s in byAction) keys.Children.Add(KeyCap(KeysText(s.Keys)));
                Grid.SetColumn(keys, 1);
                row.Children.Add(keys);
                list.Children.Add(row);
            }
        }
        // The mouse's side buttons, which aren't keys.
        var mouse = new Grid { ColumnSpacing = 24, Padding = new Thickness(0, 3, 0, 3) };
        mouse.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mouse.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mouse.Children.Add(new TextBlock { Text = Strings.T("Back and Forward"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var buttons = KeyCap(Strings.T("Mouse Side Buttons"));
        Grid.SetColumn(buttons, 1);
        mouse.Children.Add(buttons);
        list.Children.Add(mouse);
        AddListKeys(list);
        var dialog = new ContentDialog
        {
            Title = Strings.T("Keyboard Shortcuts"),
            Content = new ScrollViewer { Content = list, MaxHeight = 520, Padding = new Thickness(0, 0, 16, 0) },
            CloseButtonText = Strings.T("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "ShortcutsDialog");
        await Dialogs.ShowAsync(dialog);
    }

    private static Border KeyCap(string keys) => new()
    {
        Style = Ui.Style("OpenMusicKeyCapStyle"),
        Child = new TextBlock { Text = keys, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Variable Text Semibold") },
    };
}

/// <summary>ContentDialogs one at a time (WinUI throws when a second opens), themed like the window.</summary>
public static class Dialogs
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static ContentDialog? Current { get; private set; }

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        await Gate.WaitAsync();
        try
        {
            if (App.MainWindow?.Shell is not { } shell) return ContentDialogResult.None;
            dialog.XamlRoot = shell.XamlRoot;
            dialog.RequestedTheme = shell.ActualTheme;
            dialog.Style ??= (Style)Application.Current.Resources["DefaultContentDialogStyle"];
            Current = dialog;
            return await dialog.ShowAsync();
        }
        finally
        {
            Current = null;
            Gate.Release();
        }
    }
}
