using OpenMusic.App.Controls;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

// win-n-data: the yearly Recap (Controls/RecapView) over everything below the title bar, as the first-run screens are.
public sealed partial class ShellPage
{
    private RecapView? _recap;

    public bool IsRecapOpen => _recap is not null;

    public RecapView? CurrentRecap => _recap;

    /// <summary>Opens the Recap of <paramref name="year"/> (the newest year with enough plays when null).</summary>
    public RecapView? ShowRecap(int? year = null)
    {
        var imports = App.Services.PlayImports;
        if (!imports.IsEmpty && imports.Counted is null)
        {
            // With imported years: worked out first, then it opens.
            _ = ShowRecapLaterAsync(year);
            return null;
        }
        var plays = imports.Counted ?? App.Services.PlayLog.Plays;
        var y = year ?? ListeningStats.RecapYears(plays).FirstOrDefault();
        if (y == 0) return null;
        CloseRecap();
        var recap = new RecapView(y, ListeningStats.Year(y, plays));
        Grid.SetRow(recap, 1);
        Grid.SetRowSpan(recap, 2);
        recap.Closed += () =>
        {
            Root.Children.Remove(recap);
            if (_recap == recap) _recap = null;
        };
        _recap = recap;
        Root.Children.Add(recap);
        return recap;
    }

    private async Task ShowRecapLaterAsync(int? year)
    {
        await App.Services.PlayImports.JoinedAsync();
        if (App.Services.PlayImports is { IsEmpty: true } or { Counted: not null }) ShowRecap(year);
    }

    public void CloseRecap()
    {
        if (_recap is null) return;
        Root.Children.Remove(_recap);
        _recap = null;
    }
}
