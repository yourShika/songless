using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Backup: the weekly backup into a folder (iOS AutoBackupSection). A one-time offer first, then the
/// switch with its folder, the last backup and what went wrong.</summary>
public sealed partial class SettingsPage
{
    private FrameworkElement AutoBackupPanel()
    {
        var panel = new StackPanel { Spacing = 4 };
        AutomationProperties.SetAutomationId(panel, "AutoBackupPanel");
        void Fill()
        {
            // The button or switch that was pressed is made anew: the keyboard stays on its successor.
            var focused = XamlRoot is null ? null : (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as DependencyObject) is { } element
                && IsInside(element, panel) ? AutomationProperties.GetAutomationId(element) : null;
            panel.Children.Clear();
            var values = S.Settings.Values;
            panel.Children.Add(Header(T("Automatic Backup")));
            if (!values.AutoBackupOffered && !values.AutoBackup)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                buttons.Children.Add(Accent(T("Choose Folder…"), "AutoBackupOfferFolder", ChooseAutoBackupFolderAsync));
                buttons.Children.Add(Plain(T("Not Now"), "AutoBackupNotNow", () => { AutoBackup.AnswerOffer(); return Task.CompletedTask; }));
                panel.Children.Add(Card("\uE823", T("Back up every week by itself?"),
                    T("Pick a folder, for example on another drive or in OneDrive. Songless saves a backup there once a week."), buttons, "AutoBackupOffer"));
            }
            var toggle = new ToggleSwitch { IsOn = values.AutoBackup, OnContent = "", OffContent = "", MinWidth = 0 };
            AutomationProperties.SetAutomationId(toggle, "AutoBackupSwitch");
            AutomationProperties.SetName(toggle, T("Back Up Every Week"));
            toggle.Toggled += async (_, _) =>
            {
                if (toggle.IsOn == S.Settings.Values.AutoBackup) return;
                if (!toggle.IsOn) AutoBackup.TurnOff();
                else if (S.Settings.Values.AutoBackupFolder is { Length: > 0 } folder) await AutoBackup.TurnOnAsync(folder);
                else
                {
                    await ChooseAutoBackupFolderAsync();
                    // Closing the picker leaves it off.
                    toggle.IsOn = S.Settings.Values.AutoBackup;
                }
            };
            panel.Children.Add(Card("\uE823", T("Back Up Every Week"),
                F("Once a week, while Songless is open. The folder keeps the last {0} backups of this PC, older ones are deleted.", AutoBackupPlan.Keep), toggle, "AutoBackupCard"));
            if (values.AutoBackup)
            {
                if (AutoBackup.Problem is { } problem)
                {
                    var bar = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = problem };
                    AutomationProperties.SetAutomationId(bar, "AutoBackupProblem");
                    panel.Children.Add(bar);
                }
                var folderButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                folderButtons.Children.Add(Plain(T("Open Folder"), "AutoBackupOpen", async () =>
                {
                    if (Directory.Exists(values.AutoBackupFolder)) await Windows.System.Launcher.LaunchFolderPathAsync(values.AutoBackupFolder);
                    else await AutoBackup.RunAsync();
                }));
                folderButtons.Children.Add(Plain(T("Change…"), "AutoBackupFolder", ChooseAutoBackupFolderAsync));
                panel.Children.Add(Card("\uE8B7", T("Folder"), values.AutoBackupFolder, folderButtons, "AutoBackupFolderCard"));
                var now = Plain(T("Back Up Now"), "AutoBackupNow", AutoBackup.RunAsync);
                now.IsEnabled = !AutoBackup.IsRunning;
                panel.Children.Add(Card("\uE81C", T("Last Backup"),
                    AutoBackup.IsRunning ? T("Saving…") : AutoBackup.Last is { } last ? last.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) : T("None yet"), now, "AutoBackupLastCard"));
            }
            if (focused is { Length: > 0 })
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    ((FindById(panel, focused) ?? FindById(panel, "AutoBackupSwitch")) as Control)?.Focus(FocusState.Programmatic));
        }
        Fill();
        panel.Loaded += (_, _) => AutoBackup.Changed += Fill;
        panel.Unloaded += (_, _) => AutoBackup.Changed -= Fill;
        return panel;
    }

    private static bool IsInside(DependencyObject? element, DependencyObject root)
    {
        for (; element is not null; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, root)) return true;
        return false;
    }

    private static DependencyObject? FindById(DependencyObject root, string id)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (AutomationProperties.GetAutomationId(child) == id) return child;
            if (FindById(child, id) is { } deeper) return deeper;
        }
        return null;
    }

    private static async Task ChooseAutoBackupFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSingleFolderAsync() is { Path.Length: > 0 } folder) await AutoBackup.TurnOnAsync(folder.Path);
    }
}
