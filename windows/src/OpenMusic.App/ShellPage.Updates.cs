using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

// The update notice above the page (Services/AppUpdater.cs): "Songless 1.2.0 is available" with Update and What's New,
// the download's progress with Cancel, then "Installing…" before the app quits for the installer. Closing it hides it
// until the next launch (or a newer version); Settings › About has Check for Updates.

public sealed partial class ShellPage
{
    private StackPanel? _updateActions;
    private Button? _updateInstall;
    private Grid? _updateProgressRow;
    private ProgressBar? _updateProgress;
    private string? _updateShownFor;
    private bool _updateDismissed;
    private bool _updatesStarted;

    private void InitUpdates()
    {
        if (_updatesStarted) return; // Loaded can come again
        _updatesStarted = true;
        var updater = App.Services.Updater;
        updater.Changed += ShowUpdate;
        ShowUpdate();
        updater.Start();
    }

    private void ShowUpdate()
    {
        var updater = App.Services.Updater;
        if (updater.Available is not { } release)
        {
            UpdateBar.IsOpen = false;
            return;
        }
        var key = release.Version.ToString();
        if (key != _updateShownFor)
        {
            _updateShownFor = key;
            _updateDismissed = false;
        }
        var busy = updater.State is AppUpdater.Phase.Downloading or AppUpdater.Phase.Installing;
        if (_updateDismissed && !busy)
        {
            UpdateBar.IsOpen = false;
            return;
        }
        BuildUpdateBar();
        // The installer ran before this launch and this is still the old version.
        var failed = !busy && updater.FailedInstall == release.Version;
        UpdateBar.Title = failed ? Strings.F("The update to {0} didn't work", release.Version) : Strings.F("{0} {1} is available", ProductInfo.Name, release.Version);
        UpdateBar.Severity = failed ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        _updateInstall!.Content = failed ? Strings.T("Try Again") : Strings.T("Update");
        UpdateBar.Message = updater.State switch
        {
            AppUpdater.Phase.Downloading => Strings.F("Downloading… {0}%", (int)Math.Floor(updater.Progress * 100)),
            AppUpdater.Phase.Installing => Strings.F("Installing… {0} closes and opens again when it's done.", ProductInfo.Name),
            _ => "",
        };
        UpdateBar.IsClosable = !busy;
        _updateActions!.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        _updateProgressRow!.Visibility = updater.State == AppUpdater.Phase.Downloading ? Visibility.Visible : Visibility.Collapsed;
        _updateProgress!.Value = updater.Progress * 100;
        UpdateBar.IsOpen = true;
    }

    private void BuildUpdateBar()
    {
        if (_updateActions is not null) return;
        var update = _updateInstall = new Button { Content = Strings.T("Update"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetAutomationId(update, "UpdateInstall");
        update.Click += (_, _) => _ = StartUpdateAsync();
        var notes = new Button { Content = Strings.T("What's New") };
        AutomationProperties.SetAutomationId(notes, "UpdateWhatsNew");
        notes.Click += (_, _) => _ = ShowWhatsNewAsync();
        _updateActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        _updateActions.Children.Add(update);
        _updateActions.Children.Add(notes);

        _updateProgress = new ProgressBar { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        var cancel = new Button { Content = Strings.T("Cancel") };
        AutomationProperties.SetAutomationId(cancel, "UpdateCancel");
        cancel.Click += (_, _) => App.Services.Updater.CancelDownload();
        _updateProgressRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 12), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        _updateProgressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _updateProgressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _updateProgressRow.Children.Add(_updateProgress);
        Grid.SetColumn(cancel, 1);
        _updateProgressRow.Children.Add(cancel);

        var content = new StackPanel();
        content.Children.Add(_updateActions);
        content.Children.Add(_updateProgressRow);
        UpdateBar.Content = content;
    }

    private void UpdateBar_CloseButtonClick(InfoBar sender, object args) => _updateDismissed = true;

    /// <summary>The release's notes, with Update.</summary>
    public async Task ShowWhatsNewAsync()
    {
        if (App.Services.Updater.Available is not { } release) return;
        var notes = AppUpdates.PlainNotes(release.Notes);
        var text = new TextBlock
        {
            Text = notes.Length > 0 ? notes : Strings.T("This release has no notes."),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        var dialog = new ContentDialog
        {
            Title = Strings.F("What's New in {0} {1}", ProductInfo.Name, release.Version),
            Content = new ScrollViewer { Content = text, MaxHeight = 420, Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = Strings.T("Update"),
            CloseButtonText = Strings.T("Not Now"),
            DefaultButton = ContentDialogButton.Primary,
        };
        AutomationProperties.SetAutomationId(dialog, "UpdateNotesDialog");
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await StartUpdateAsync();
    }

    /// <summary>Update: download, check, install and quit (the installer opens Songless again).</summary>
    public async Task StartUpdateAsync()
    {
        _updateDismissed = false;
        var result = await App.Services.Updater.InstallAsync();
        switch (result)
        {
            case AppUpdater.InstallResult.Started:
                App.Services.Settings.SaveNow();
                // A moment to read "Installing…", then out of the installer's way.
                await Task.Delay(800);
                App.MainWindow?.Quit();
                DispatcherQueue.TryEnqueue(Application.Current.Exit);
                break;
            case AppUpdater.InstallResult.Failed:
                ShowNotice(Strings.T("Couldn't download the update. Try again later."), InfoBarSeverity.Warning);
                break;
            case AppUpdater.InstallResult.UpToDate:
                ShowNotice(Strings.F("{0} is up to date", ProductInfo.Name), InfoBarSeverity.Informational);
                break;
            case AppUpdater.InstallResult.NotInDemo:
                ShowNotice(Strings.T("Downloaded and checked. Demo runs don't install updates."), InfoBarSeverity.Informational);
                break;
        }
    }
}
