using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Pages;

/// <summary>Your Files in Search: up to three of the listener's songs above the services' results, there before a service has
/// answered and without the internet, whichever service is asked.</summary>
public sealed partial class SearchPage
{
    private readonly StackPanel _own = new() { Spacing = 6, Margin = new Thickness(0, 12, 0, 4), Visibility = Visibility.Collapsed };
    private readonly TrackList _ownRows = new() { Embedded = true, MarksAnywhere = true };
    private readonly HyperlinkButton _ownAll = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _ownShown = "";

    private void AddOwn()
    {
        var head = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        head.Children.Add(new TextBlock { Text = Strings.T("Your Files"), Style = Ui.Style("ShelfTitleTextStyle") });
        _ownAll.Content = Strings.T("See All");
        AutomationProperties.SetName(_ownAll, $"{Strings.T("See All")}: {Strings.T("Your Files")}");
        AutomationProperties.SetAutomationId(_ownAll, "SearchOwnAll");
        _ownAll.Click += (_, _) => ShellPage.Current.Navigate("own", _query);
        Grid.SetColumn(_ownAll, 1);
        head.Children.Add(_ownAll);
        AutomationProperties.SetAutomationId(_own, "SearchOwn");
        _own.Children.Add(head);
        _own.Children.Add(_ownRows);
        PageBody.Children.Insert(PageBody.Children.IndexOf(TopRow), _own);
    }

    /// <summary>The songs found for the words now; drawn at once.</summary>
    private IReadOnlyList<OwnHit> ShowOwn(SearchScope scope)
    {
        var own = App.Services.Own;
        var hits = IsShelf || scope is not (SearchScope.All or SearchScope.Songs) ? [] : own.Library.Search(_query).Select(s => new OwnHit(s, own.IsHere(s))).ToList();
        Draw(OwnSearch.Join(hits, []));
        return hits;
    }

    /// <summary>The service answered: the rows say where else a song is.</summary>
    private void JoinOwn(IReadOnlyList<OwnHit> hits)
    {
        if (hits.Count > 0) Draw(OwnSearch.Join(hits, ViewModel.Found));
    }

    private void Draw(OwnSearch found)
    {
        _own.Visibility = found.Own.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ownAll.Visibility = found.HasMore ? Visibility.Visible : Visibility.Collapsed;
        var shown = string.Join('\n', found.Own.Select(t => $"{t.Id}|{t.Title}|{t.Extra.GetValueOrDefault("alsoOn")}"));
        if (shown == _ownShown) return;
        _ownShown = shown;
        _ownRows.Context = new PlaybackContext(PlaybackContextKind.Search, _query);
        _ownRows.Rows = [.. found.Own.Select((t, i) => new TrackRow(t, i) { Service = ProviderId.Local })];
    }

    private void HideOwn() => Draw(new OwnSearch([], [], false));
}
