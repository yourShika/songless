using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

// Private Session in the shell (iOS PrivateSession.swift's menu and AccountButton): the account menu starts or ends it,
// and while it's on a badge in the title bar says so (and ends it), and the account picture carries the crossed-out eye.

public sealed partial class ShellPage
{
    /// <summary>The Hide glyph (an eye crossed out), and View for ending it.</summary>
    public const string PrivateGlyph = "", EndPrivateGlyph = "";

    private void InitPrivateSession()
    {
        App.Services.Private.Changed += () => DispatcherQueue.TryEnqueue(UpdatePrivateSession);
        UpdatePrivateSession();
    }

    private void UpdatePrivateSession()
    {
        var session = App.Services.Private;
        var on = session.IsOn;
        PrivateBadge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        AccountPrivateMark.Visibility = PrivateBadge.Visibility;
        var until = PrivateUntilText(session);
        PrivateBadgeText.Text = until is null ? Strings.T("Private Session") : $"{Strings.T("Private Session")} · {until}";
        var tip = Strings.T("While it's on, songs you play don't go to History, Stats or your Discord status.");
        ToolTipService.SetToolTip(PrivateBadge, $"{PrivateBadgeText.Text}\n{tip}");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PrivateBadge, $"{PrivateBadgeText.Text}. {tip}");
    }

    /// <summary>"Until 21:30" (or a day and time when it ends on another day); null until turned off.</summary>
    public static string? PrivateUntilText(PrivateSession session)
    {
        if (!session.IsOn || session.IsUntilOff || session.Until is not { } until) return null;
        var local = until.ToLocalTime();
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        return Strings.F("Until {0}", local.Date == DateTime.Today ? time : $"{local.ToString("ddd", CultureInfo.CurrentCulture)} {time}");
    }

    /// <summary>The account menu's Private Session: its lengths, or End Private Session while it's on.</summary>
    private void AddPrivateSessionItems(MenuFlyout menu)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in PrivateSessionItems()) menu.Items.Add(item);
    }

    /// <summary>End Private Session while it's on; else a Private Session submenu with the four lengths.</summary>
    public static IEnumerable<MenuFlyoutItemBase> PrivateSessionItems()
    {
        var session = App.Services.Private;
        if (session.IsOn)
        {
            yield return Item(Strings.T("End Private Session"), EndPrivateGlyph, session.Stop, "MenuEndPrivateSession");
            yield break;
        }
        var sub = new MenuFlyoutSubItem { Text = Strings.T("Private Session"), Icon = new FontIcon { Glyph = PrivateGlyph } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(sub, "MenuPrivateSession");
        foreach (var (length, title) in PrivateLengths())
            sub.Items.Add(Item(title, "", () => session.Start(length), "MenuPrivate-" + length));
        yield return sub;
    }

    public static IEnumerable<(PrivateSession.Length Length, string Title)> PrivateLengths() =>
    [
        (PrivateSession.Length.Hour, Strings.T("For 1 Hour")),
        (PrivateSession.Length.ThreeHours, Strings.T("For 3 Hours")),
        (PrivateSession.Length.UntilTomorrow, Strings.T("Until Tomorrow")),
        (PrivateSession.Length.UntilOff, Strings.T("Until I Turn It Off")),
    ];

    private void PrivateBadge_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(new MenuFlyoutItem
        {
            Text = Strings.T("While it's on, songs you play don't go to History, Stats or your Discord status."),
            IsEnabled = false,
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in PrivateSessionItems()) menu.Items.Add(item);
        menu.ShowAt(PrivateBadge);
    }
}
