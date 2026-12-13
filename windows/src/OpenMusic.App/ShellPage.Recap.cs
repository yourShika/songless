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

    /// <summary>Opens the Recap of a week, a month or a year, worked out off the UI thread first.</summary>
    public async Task<RecapView?> ShowRecapAsync(RecapSpan span)
    {
        var imports = App.Services.PlayImports;
        IReadOnlyList<PlayLog.Play> plays = imports.IsEmpty ? [.. App.Services.PlayLog.Plays] : (await imports.JoinedAsync()).Plays;
        return Open(await Task.Run(() => new RecapNumbers(span, plays)));
    }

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
        return y == 0 ? null : Open(new RecapNumbers(RecapSpan.Year(y), plays));
    }

    private RecapView Open(RecapNumbers numbers)
    {
        CloseRecap();
        var recap = new RecapView(numbers);
        Grid.SetRow(recap, 1);
        Grid.SetRowSpan(recap, 2);
        recap.Closed += () =>
        {
            if (_recap == recap) CloseRecap();
            else Root.Children.Remove(recap);
        };
        _recap = recap;
        Root.Children.Add(recap);
        // What a button in it did ("Saved as …", with Show) is said over it, not behind it.
        Canvas.SetZIndex(Toast, 1);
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
        Canvas.SetZIndex(Toast, 0);
        // A problem said over the Recap has its InfoBar now.
        if (NoticeBar.IsOpen && ToastText.Text == NoticeBar.Message) HideToast();
    }
}
