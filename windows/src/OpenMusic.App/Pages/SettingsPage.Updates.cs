using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › About › Updates: Check for Updates, its result, and whether to check by itself
/// (Services/AppUpdater.cs).</summary>
public sealed partial class SettingsPage
{
    /// <summary>The last check by hand this session ("Couldn't check for updates" stays until the next one).</summary>
    private static AppUpdater.CheckResult? _manualCheck;
    private Action? _updaterChanged;

    private void BuildUpdatesSection()
    {
        var updater = S.Updater;
        var values = S.Settings.Values;
        Body.Children.Add(Header(T("Updates")));

        var caption = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        Action refresh = () => { };
        var check = Plain(T("Check for Updates"), "CheckForUpdates", async () =>
        {
            _manualCheck = null;
            _manualCheck = await updater.CheckAsync(manual: true);
            refresh(); // the result arrives after the updater's last Changed
        });
        var install = Accent(T("Update"), "SettingsUpdateInstall", () => ShellPage.Current.StartUpdateAsync());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(install);
        buttons.Children.Add(check);
        var card = Card("", T("Updates"), caption, buttons, "UpdatesCard");
        var title = (TextBlock)((StackPanel)card.Children[1]).Children[0];
        Body.Children.Add(card);

        void Refresh()
        {
            if (!updater.IsEnabled)
            {
                title.Text = T("Check for Updates");
                caption.Text = T("Off in demo runs.");
                check.IsEnabled = false;
                install.Visibility = Visibility.Collapsed;
                return;
            }
            var busy = updater.State != AppUpdater.Phase.Idle;
            title.Text = updater.State switch
            {
                AppUpdater.Phase.Checking => T("Checking for updates…"),
                AppUpdater.Phase.Downloading => F("Downloading… {0}%", (int)Math.Floor(updater.Progress * 100)),
                AppUpdater.Phase.Installing => F("Installing… {0} closes and opens again when it's done.", ProductInfo.Name),
                _ when updater.Available is { } failed && updater.FailedInstall == failed.Version => F("The update to {0} didn't work", failed.Version),
                _ when updater.Available is { } r => F("{0} {1} is available", ProductInfo.Name, r.Version),
                _ when _manualCheck == AppUpdater.CheckResult.Failed => T("Couldn't check for updates"),
                _ when _manualCheck == AppUpdater.CheckResult.UpToDate => F("{0} is up to date", ProductInfo.Name),
                _ => T("Updates"),
            };
            caption.Text = values.LastUpdateCheck is { } last
                ? F("Last checked {0}", last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
                : "";
            caption.Visibility = caption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            check.IsEnabled = !busy;
            install.Visibility = updater.Available is not null && !busy ? Visibility.Visible : Visibility.Collapsed;
        }
        refresh = Refresh;
        Refresh();
        DetachUpdater();
        _updaterChanged = Refresh;
        updater.Changed += Refresh;

        Body.Children.Add(Card("\uE895", T("Check for updates automatically"),
            F("When {0} starts or comes to the front, at most every six hours. It asks GitHub for the list of releases, nothing else.", ProductInfo.Name),
            Toggle(values.AutoUpdateCheck, on => { values.AutoUpdateCheck = on; S.Settings.Save(); }, "AutoUpdateCheckSwitch")));
        Body.Children.Add(Card("\uE7C1", T("Include Prereleases"), T("Also offer test versions published before a release."),
            Toggle(values.UpdatePrereleases, on => { values.UpdatePrereleases = on; S.Settings.Save(); }, "UpdatePrereleasesSwitch")));
    }

    private void DetachUpdater()
    {
        if (_updaterChanged is null) return;
        S.Updater.Changed -= _updaterChanged;
        _updaterChanged = null;
    }
}
