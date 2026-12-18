using OpenMusic.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>The offline banner (iOS OfflineBanner): above every page while this PC has no connection, saying what still
/// works and opening the downloads. It goes away by itself when the connection is back.</summary>
public sealed partial class ShellPage
{
    private InfoBar? _offlineBar;

    private void InitOfflineBar()
    {
        var show = new Button { Content = Strings.T("Show Downloads") };
        AutomationProperties.SetAutomationId(show, "OfflineShowDownloads");
        show.Click += (_, _) => Navigate("downloads");
        _offlineBar = new InfoBar
        {
            Title = Strings.T("Offline"),
            Message = Strings.T("Downloaded songs still play."),
            Severity = InfoBarSeverity.Warning,
            IsClosable = false,
            ActionButton = show,
            IconSource = new FontIconSource { Glyph = "\uEB5E" },
        };
        AutomationProperties.SetAutomationId(_offlineBar, "OfflineBar");
        InfoBars.Children.Insert(0, _offlineBar);
        _offlineBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => UpdateInfoBars());
        var center = DownloadCenter.Shared;
        center.OnlineChanged += UpdateOfflineBar;
        UpdateOfflineBar();
    }

    private void UpdateOfflineBar()
    {
        if (_offlineBar is null) return;
        var offline = !DownloadCenter.Shared.IsOnline;
        var savedOnly = DownloadCenter.Shared.SavedOnly;
        _offlineBar.Title = Strings.T(savedOnly ? "Saved Only" : "Offline");
        _offlineBar.Severity = savedOnly ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        _offlineBar.IsOpen = offline;
        if (_offlineBar.ActionButton is UIElement action)
            action.Visibility = DownloadCenter.Shared.Store.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
