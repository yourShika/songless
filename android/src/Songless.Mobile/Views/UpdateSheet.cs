using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Views;

/// <summary>A newer version: what changed, and one button that loads it and opens Android's installer.</summary>
public sealed class UpdateSheet : Panel, IShortSheet
{
    public UpdateSheet(AppModel model, UpdateRelease update)
    {
        var bar = new Border { Background = Look.OnAccent, Opacity = 0.25, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var word = Ui.Text(L.T("Update"), Style.Headline, Look.OnAccent).Center();
        var go = new Press { Shrink = 0.97, Height = 52, Child = Ui.Rounded(Ui.Layers(bar, word), Look.Accent, 26) }.Named(L.T("Update"));
        go.OnTap = async () =>
        {
            try { await model.Updates.InstallAsync(update); }
            catch (Exception e)
            {
                Log.Error("update", e);
                model.Show(L.T("Couldn't download the update. Try again later."), "exclamationmark.triangle");
            }
        };
        var later = new Press
        {
            Height = 44, Child = Ui.Text(L.T("Later"), Style.Body, Look.Accent).Center(),
            OnTap = () =>
            {
                (model.Settings.UpdateLater, model.Settings.UpdateLaterUntil) = (update.Version.ToString(), DateTimeOffset.Now.AddDays(3));
                model.Settings.Save();
                Sheet.CloseFrom(this);
            },
        }.Named(L.T("Later"));
        void Now()
        {
            var p = model.Updates.Progress;
            go.IsHitTestVisible = p is null;
            word.Text = p is { } v ? L.F("Loading… %lld%%", (int)(v * 100)) : L.T("Update");
            bar.Width = Math.Max(0, go.Bounds.Width) * (p ?? 0);
        }
        this.While(() => model.Updates.Changed += Now, () => model.Updates.Changed -= Now);
        var notes = new ScrollViewer
        {
            MaxHeight = 260, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = Ui.Text(AppUpdates.PlainNotes(update.Notes), Style.Subheadline, Look.Secondary, lines: 200),
        };
        var column = Ui.Column(14, Ui.Text(L.F("Songless %@ is here", update.Version.ToString()), Style.Title2, weight: FontWeight.Bold), notes, go.Pad(0, 6, 0, 0), later);
        column.Margin = new Thickness(Ui.Gutter, 34, Ui.Gutter, Math.Max(Shell.Current.Safe.Bottom, 12) + 6);
        Children.Add(column);
    }
}
