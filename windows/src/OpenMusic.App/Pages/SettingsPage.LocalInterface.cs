using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Stream Deck &amp; OBS: the local interface's switch, port and keys, ready links for Stream Deck
/// buttons, the overlay put together, and the text and cover files for OBS.</summary>
public sealed partial class SettingsPage
{
    private const string LocalInterfaceHelp = "https://github.com/yourShika/songless/blob/main/docs/local-api.md";
    private Action? _localInterfaceChanged;

    private static string LocalInterfaceSummary() => S.LocalInterface switch
    {
        { PortTaken: true } => T("Not running"),
        { IsRunning: true } when S.Settings.Values.ObsFiles => $"{T("Local Interface")}: {T("On")} · {T("Files for OBS")}: {T("On")}",
        { IsRunning: true } => $"{T("Local Interface")}: {T("On")}",
        _ when S.Settings.Values.ObsFiles => $"{T("Files for OBS")}: {T("On")}",
        _ => T("Buttons for Songless, and what plays in your stream"),
    };

    private void DetachLocalInterface()
    {
        if (_localInterfaceChanged is null) return;
        S.LocalInterface.StatusChanged -= _localInterfaceChanged;
        _localInterfaceChanged = null;
    }

    private void BuildLocalInterfacePage()
    {
        DetachLocalInterface();
        var values = S.Settings.Values;
        var local = S.LocalInterface;

        var state = Caption("");
        var more = new StackPanel { Spacing = 4 };
        var toggle = Toggle(values.LocalInterface, on =>
        {
            values.LocalInterface = on;
            S.Settings.Save();
            more.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }, "LocalInterfaceSwitch");
        AutomationProperties.SetName(toggle, T("Local Interface"));
        var about = new StackPanel { Spacing = 2 };
        about.Children.Add(Caption(T("A Stream Deck, OBS and your own programs on this PC can see what plays and control Songless. Nothing outside this PC can reach it, and every program needs a key.")));
        about.Children.Add(state);
        Body.Children.Add(Card("\uE968", T("Local Interface"), about, toggle, "LocalInterfaceCard"));
        more.Visibility = values.LocalInterface ? Visibility.Visible : Visibility.Collapsed;
        Body.Children.Add(more);

        var port = new NumberBox
        {
            Value = values.LocalInterfacePort, Minimum = 1024, Maximum = 65535, MinWidth = 120, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            // A port isn't an amount: no thousands separator.
            NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter { FractionDigits = 0, IsGrouped = false },
        };
        AutomationProperties.SetAutomationId(port, "LocalInterfacePort");
        AutomationProperties.SetName(port, T("Port"));
        port.ValueChanged += (_, e) =>
        {
            if (double.IsNaN(e.NewValue) || (int)e.NewValue == values.LocalInterfacePort) return;
            values.LocalInterfacePort = (int)e.NewValue;
            S.Settings.Save();
        };
        more.Children.Add(Card("\uE839", T("Port"), T("Links you copied before contain the port: copy them again after changing it."), port));

        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keys.Children.Add(Plain(T("Copy Control Key"), "CopyControlToken", () => CopySecret(local.Tokens.Control)));
        keys.Children.Add(Plain(T("Copy View Key"), "CopyViewToken", () => CopySecret(local.Tokens.View)));
        more.Children.Add(Card("\uE8D7", T("Keys"), T("With the control key a program can control Songless. With the view key it only sees what plays."), keys));
        more.Children.Add(Card("\uE72C", T("New Keys"), T("If a key got into the wrong hands, for example in your stream."), Plain(T("New Keys…"), "NewTokens", NewKeysAsync)));

        // Stream Deck
        more.Children.Add(Header("Stream Deck"));
        var command = "toggle";
        var commands = Combo(
        [
            ("toggle", T("Play or Pause")), ("next", T("Next")), ("previous", T("Previous")), ("like?on=toggle", T("Like")),
            ("volume?by=5", T("Volume Up")), ("volume?by=-5", T("Volume Down")), ("mute", T("Mute")),
            ("seek?by=10", T("Forward 10 Seconds")), ("seek?by=-10", T("Back 10 Seconds")),
            ("shuffle", T("Shuffle")), ("repeat", T("Repeat")), ("liked?shuffle=1", T("Shuffle Liked Songs")), ("radio", T("Radio from This Song")),
        ], command, tag => command = tag, "StreamDeckCommand");
        AutomationProperties.SetName(commands, T("Button"));
        var button = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        button.Children.Add(commands);
        button.Children.Add(Accent(T("Copy Link"), "CopyStreamDeckLink", () => CopySecret(local.Link(command))));
        more.Children.Add(Card("\uE765", T("Link for a Button"),
            T("In the Stream Deck app, put “Website” on a button, paste the link and switch on “GET request in background”."), button));
        more.Children.Add(Caption(T("These links contain the control key. Don't show them in your stream.")));

        BuildOverlaySection(more, values, local);

        BuildObsFilesSection(values, local, out var showFiles);

        var help = new HyperlinkButton { Content = T("All Commands and Examples"), NavigateUri = new Uri(LocalInterfaceHelp), Margin = new Thickness(-12, 12, 0, 0) };
        AutomationProperties.SetAutomationId(help, "LocalInterfaceHelp");
        Body.Children.Add(help);

        _localInterfaceChanged = ShowState;
        local.StatusChanged += _localInterfaceChanged;
        ShowState();

        void ShowState()
        {
            state.Text = local.PortTaken ? F("Port {0} is used by another program. Choose another one.", local.Port)
                : local.IsRunning ? F("Running at {0}", $"http://127.0.0.1:{local.Port}") : "";
            state.Visibility = state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            showFiles();
        }
    }

    // MARK: Overlay

    private static void BuildOverlaySection(StackPanel more, AppSettings.Data values, LocalInterface local)
    {
        more.Children.Add(Header(T("Overlay for OBS")));
        var size = Caption("");
        string Get(string key, string usual) => values.Overlay.GetValueOrDefault(key) ?? usual;
        void Set(string key, string value, string usual)
        {
            if (value == usual) values.Overlay.Remove(key);
            else values.Overlay[key] = value;
            S.Settings.Save();
            Size();
        }
        void Size()
        {
            var scale = double.TryParse(Get("scale", "1"), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1;
            var (w, h) = Get("look", "card") switch { "bar" => (1920.0, 64 * scale), "minimal" => (620 * scale, 150 * scale), "cover" => (324 * scale, 470 * scale), _ => (500 * scale, 150 * scale) };
            size.Text = F("In OBS, add a browser source, paste the link and enter a width of {0} and a height of {1}. The background is see-through.", (int)w, (int)h);
        }
        ComboBox Choice(string key, string usual, string name, params (string, string)[] options)
        {
            var combo = Combo(options, Get(key, usual), tag => Set(key, tag, usual), "Overlay-" + key);
            combo.MinWidth = 160;
            AutomationProperties.SetName(combo, name);
            return combo;
        }
        ToggleSwitch Part(string key, bool usual, string name)
        {
            var part = Toggle(Get(key, usual ? "1" : "0") == "1", on => Set(key, on ? "1" : "0", usual ? "1" : "0"), "Overlay-" + key);
            AutomationProperties.SetName(part, name);
            return part;
        }

        var copy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        copy.Children.Add(Plain(T("Open in Browser"), "OpenOverlay", async () => await Windows.System.Launcher.LaunchUriAsync(new Uri(local.OverlayLink()))));
        copy.Children.Add(Accent(T("Copy Link"), "CopyOverlayLink", () => CopySecret(local.OverlayLink())));
        more.Children.Add(Card("\uE71B", T("Link for OBS"), size, copy));
        more.Children.Add(Card("\uE790", T("Look"), "", Choice("look", "card", T("Look"),
            ("card", T("Card")), ("bar", T("Bar")), ("minimal", T("Text Only")), ("cover", T("Big Cover")))));
        more.Children.Add(Card("\uE706", T("Colors"), "", Choice("theme", "dark", T("Colors"), ("dark", T("Dark")), ("light", T("Light")))));
        var place = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        place.Children.Add(Choice("align", "left", T("Across"), ("left", T("Left")), ("center", T("Center")), ("right", T("Right"))));
        // (its key isn't "Middle": that is the middle of a song's sound.)
        place.Children.Add(Choice("position", "bottom", T("Up and Down"), ("top", T("Top")), ("middle", T("In the Middle")), ("bottom", T("Bottom"))));
        foreach (var box in place.Children.OfType<ComboBox>()) box.MinWidth = 110;
        more.Children.Add(Card("\uE8E3", T("Place"), T("Where it sits in the browser source."), place));
        more.Children.Add(Card("\uE8A3", T("Size"), "", Choice("scale", "1", T("Size"),
            ("0.75", F("{0}%", 75)), ("1", F("{0}%", 100)), ("1.25", F("{0}%", 125)), ("1.5", F("{0}%", 150)), ("2", F("{0}%", 200)))));
        more.Children.Add(Card("\uE9D9", T("Progress Bar"), "", Part("progress", true, T("Progress Bar"))));
        more.Children.Add(Card("\uE916", T("Elapsed and Remaining Time"), "", Part("times", true, T("Elapsed and Remaining Time"))));
        more.Children.Add(Card("\uE893", T("Next Song"), "", Part("next", false, T("Next Song"))));
        more.Children.Add(Card("\uE769", T("Hide While Paused"), "", Part("hidepaused", false, T("Hide While Paused"))));
        more.Children.Add(Caption(T("The overlay takes the cover's color. During a Private Session it stays empty.")));
        Size();
    }

    // MARK: Files

    private void BuildObsFilesSection(AppSettings.Data values, LocalInterface local, out Action show)
    {
        Body.Children.Add(Header(T("Files for OBS")));
        var more = new StackPanel { Spacing = 4, Visibility = values.ObsFiles ? Visibility.Visible : Visibility.Collapsed };
        var toggle = Toggle(values.ObsFiles, on =>
        {
            values.ObsFiles = on;
            S.Settings.Save();
            more.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }, "ObsFilesSwitch");
        AutomationProperties.SetName(toggle, T("Files for OBS"));
        Body.Children.Add(Card("\uE8A5", T("Text and Cover Files"),
            T("Writes the song to song.txt, title.txt, artist.txt and album.txt and its cover to cover.png, for text and image sources. They are empty when nothing plays or during a Private Session. This works without the local interface."), toggle, "ObsFilesCard"));
        Body.Children.Add(more);

        var folder = Caption("");
        folder.IsTextSelectionEnabled = true;
        var failed = Caption(T("Songless can't write to this folder. Choose another one."));
        failed.Painted((line, brush) => line.Foreground = brush("SystemFillColorCriticalBrush"));
        var place = new StackPanel { Spacing = 2, Children = { folder, failed } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Plain(T("Open Folder"), "ObsOpenFolder", async () =>
        {
            try { Directory.CreateDirectory(local.FilesFolder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            await Windows.System.Launcher.LaunchFolderPathAsync(local.FilesFolder);
        }));
        buttons.Children.Add(Plain(T("Change…"), "ObsChooseFolder", async () =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
            // The folder in use, chosen again: not another one inside it.
            if (await picker.PickSingleFolderAsync() is not { } chosen || string.Equals(chosen.Path, local.FilesFolder, StringComparison.OrdinalIgnoreCase)) return;
            values.ObsFolder = chosen.Path;
            S.Settings.Save();
            Show();
        }));
        more.Children.Add(Card("\uE8B7", T("Folder"), place, buttons));
        var empty = Toggle(values.ObsFilesEmptyPaused, on =>
        {
            values.ObsFilesEmptyPaused = on;
            S.Settings.Save();
        }, "ObsFilesEmptyPaused");
        AutomationProperties.SetName(empty, T("Empty While Paused"));
        more.Children.Add(Card("\uE769", T("Empty While Paused"), "", empty));
        show = Show;

        void Show()
        {
            folder.Text = local.FilesFolder;
            failed.Visibility = local.FilesFailed ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // MARK: Keys

    /// <summary>Copies a link or key without leaving it in the clipboard history or sending it to other devices.</summary>
    private static Task CopySecret(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data,
            new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        ShellPage.Current.ShowNotice(T("Copied"), InfoBarSeverity.Success);
        return Task.CompletedTask;
    }

    private async Task NewKeysAsync()
    {
        var dialog = new ContentDialog
        {
            Title = T("Make New Keys?"),
            Content = new TextBlock { Text = T("Links and programs with the old keys stop working: copy the links for your Stream Deck and OBS again."), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = T("New Keys"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        S.LocalInterface.NewTokens();
        ShellPage.Current.ShowNotice(T("New keys made"), InfoBarSeverity.Success);
    }
}
