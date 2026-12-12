using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>Stats with imported listening histories: the numbers count the play log and the imports together, worked out
/// off the UI thread, and a card at the end imports another one or takes one out.</summary>
public sealed partial class StatsPage
{
    private readonly StackPanel _imports = new();
    private int _drawing;

    private static PlayImports Imports => App.Services.PlayImports;

    /// <summary>Recaps and numbers with the imports; the ones on show stay until the new ones are there.</summary>
    private async Task DrawCountedAsync()
    {
        var drawing = ++_drawing;
        var period = _period;
        if (_body.Children.Count == 0) _body.Children.Add(new ProgressRing { Width = 36, Height = 36, Margin = new Thickness(0, 48, 0, 0) });
        var plays = (await Imports.JoinedAsync()).Plays;
        if (drawing != _drawing) return;
        var (years, stats) = await Task.Run(() => (ListeningStats.RecapYears(plays), ListeningStats.For(period, plays, DateTimeOffset.Now)));
        if (drawing != _drawing) return;
        DrawRecaps(years);
        DrawBody(stats);
    }

    private async Task DrawImportsAsync()
    {
        var all = Imports.IsEmpty ? [] : await Imports.AllAsync();
        var added = all.Count == 0 ? null : (await Imports.JoinedAsync()).Added;
        _imports.Children.Clear();
        var card = new StackPanel { Spacing = 12 };
        card.Children.Add(Secondary(T("Count what you played on Spotify and YouTube Music before Songless too.")));
        foreach (var history in all)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = $"{HistoryImport.Services(history)} · {HistoryImport.Span(history)}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var count = added?.GetValueOrDefault(history.Id) ?? history.Plays.Count;
            text.Children.Add(Secondary(Strings.F("{0} plays", count.ToString("N0", CultureInfo.CurrentCulture)) + " · " + history.Name));
            row.Children.Add(text);
            var remove = new Button { Content = T("Remove"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(remove, "HistoryImportRemove");
            AutomationProperties.SetName(remove, $"{T("Remove Import")}: {HistoryImport.Services(history)}, {HistoryImport.Span(history)}");
            remove.Click += async (_, _) =>
            {
                remove.IsEnabled = false;
                await Imports.RemoveAsync(history.Id);
                App.Services.Undo.Register(T("Remove Import"), () => _ = Imports.PutBackAsync([history]));
                ShellPage.Current.ShowNotice(T("Its plays leave Stats and Recap. What Songless counted itself stays."), InfoBarSeverity.Informational, T("Undo"), () => ShellPage.Current.Undo());
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            card.Children.Add(row);
        }
        var import = new Button { Content = T("Import Listening History…") };
        AutomationProperties.SetAutomationId(import, "HistoryImport");
        import.Click += (_, _) => _ = HistoryImport.ShowAsync();
        card.Children.Add(import);
        if (all.Count > 0)
            card.Children.Add(Secondary(T("Imported plays stay on this PC and in its backup; they aren't sent to your Songless Hub. To count them on another device too, import the same files there.")));
        _imports.Children.Add(Box(T("Before Songless"), card));
    }

    private void ImportsChanged()
    {
        Draw();
        _ = DrawImportsAsync();
    }

    private static string T(string text) => Strings.T(text);
}
