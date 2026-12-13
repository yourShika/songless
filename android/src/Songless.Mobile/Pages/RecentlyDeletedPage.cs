using Avalonia.Controls;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>Library › Recently Deleted: Songless playlists deleted here or on another device in the last 30 days, with
/// their songs (RecentlyDeletedPage.swift).</summary>
public sealed class RecentlyDeletedPage : Page
{
    protected override string Title => L.T("Recently Deleted");
    protected override double TitleAfter => -100;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    protected override IEnumerable<Control> Actions()
    {
        if (Model.Mixes.RecentlyDeleted.Count == 0) yield break;
        yield return Glassy.Item("trash", _ => Ask.Show(L.T("Delete all of these playlists for good?"), L.T("They can't be restored after that. The songs stay on their services."),
            (L.T("Delete All"), true, () => Model.Mixes.DeleteForGood(Model.Mixes.RecentlyDeleted)), (L.T("Cancel"), false, null)), L.T("Delete All"));
    }

    public RecentlyDeletedPage()
    {
        void Changed() => Reload();
        this.While(() => Model.Mixes.Changed += Changed, () => Model.Mixes.Changed -= Changed);
    }

    protected override void Build()
    {
        var entries = Model.Mixes.RecentlyDeleted;
        if (entries.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Nothing Deleted"), "trash", L.T("Songless playlists you delete stay here for 30 days."), Look.Tint("indigo")).Pad(36, 90, 36, 28));
            return;
        }
        foreach (var entry in entries)
        {
            Body.Children.Add(new SwipeRow(new RowPress
            {
                OnHold = from => Menus.Show(from, [new(L.T("Restore"), "arrow.uturn.backward", () => Restore(entry)), new(L.T("Delete Now"), "trash", () => Delete(entry), Destructive: true)]),
                Child = Ui.Row(12, MixPage.Cover(entry.Mix, 8).Frame(52, 52),
                    Ui.Column(1, Ui.Text(entry.Mix.Title), Ui.Text(MixPage.SummaryOf(entry.Mix), Style.Subheadline, Look.Secondary),
                        Ui.Text(L.F("Kept until %@", entry.At.Add(KeptMix.KeepFor).LocalDateTime.ToString("m", L.Culture)), Style.Footnote, Look.Secondary)).Grow(),
                    new Press
                    {
                        Shrink = 0.94, OnTap = () => Restore(entry),
                        Child = Ui.Rounded(Ui.Text(L.T("Restore"), Style.Subheadline, Look.Accent, Avalonia.Media.FontWeight.SemiBold).Center(), Look.Fill, 18, new Avalonia.Thickness(14, 0)).Frame(height: 36),
                    }.Named(L.F("Restore “%@”", entry.Mix.Title))).PadX(Ui.Gutter).Frame(height: 76),
            }, () => Delete(entry), stays: true));
            Body.Children.Add(Ui.Divider(84));
        }
        Body.Children.Add(Ui.Text(L.T("Deleted playlists stay here for 30 days. Restoring one brings it back with its songs, on your other devices too."), Style.Footnote, Look.Secondary, lines: 5).Pad(Ui.Gutter, 14, Ui.Gutter, 14));
    }

    private static void Restore(KeptMix entry)
    {
        Model.Mixes.RestoreDeleted(entry);
        Model.Show(L.F("Restored “%@”", entry.Mix.Title), "arrow.uturn.backward");
    }

    private static void Delete(KeptMix entry) => Ask.Show(L.F("Delete “%@” for good?", entry.Mix.Title), L.T("It can't be restored after that. The songs stay on their services."),
        (L.T("Delete Now"), true, () => Model.Mixes.DeleteForGood([entry])), (L.T("Cancel"), false, null));
}
