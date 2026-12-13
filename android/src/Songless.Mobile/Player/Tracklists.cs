using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

/// <summary>Above the progress bar of a long set whose uploader listed its songs: the song inside it that plays, the one
/// before and after it, and a tap for all of them. Nothing for anything else (TracklistViews.swift).</summary>
public sealed class TracklistRow : Border
{
    private readonly PlayerController _player;
    private readonly TextBlock _name = Ui.Text("", Style.Subheadline, Brushes.White, FontWeight.SemiBold).Centered(), _place = Ui.Text("", Style.Caption2, Look.White(0.65)).Centered();
    private readonly Press _next;
    private Tracklist? _list;
    private int _shown = -2;

    public TracklistRow(PlayerController player)
    {
        _player = player;
        Background = Look.White(0.1);
        CornerRadius = new CornerRadius(14);
        IsVisible = false;
        _next = Skip("chevron.right", L.T("Next Song in the Set"), () => { if (_list?.Next(player.ExactTime) is { } next) player.Seek(next); });
        var open = new Press { Shrink = 0.97, Height = 46, OnTap = () => AppModel.Current.ShowSheet(Pages.SettingsSheet.ForTracklist()), Child = Ui.Column(1, _name, _place).Center() }.Named(L.T("Tracklist"));
        Child = Ui.Row(0, Skip("chevron.left", L.T("Previous Song in the Set"), () => { if (_list is { } list) player.Seek(list.Previous(player.ExactTime)); }), open.Grow(), _next);
        void Found(string id) { if (id == player.Current?.Id) Avalonia.Threading.Dispatcher.UIThread.Post(Read); }
        this.While(() => TracklistStore.Shared.Changed += Found, () => TracklistStore.Shared.Changed -= Found);
        this.OnPlayer(Read, nameof(PlayerController.Current));
        this.OnPlayer(Show, nameof(PlayerController.CurrentTime));
    }

    private static Press Skip(string symbol, string name, Action tapped) =>
        new Press { Shrink = 0.86, Width = 46, Height = 46, Child = Ui.Icon(symbol, 17, Brushes.White).Center(), OnTap = () => { Haptics.Selection(); tapped(); } }.Named(name);

    private void Read()
    {
        _list = _player.Current is { } now ? TracklistStore.Shared.For(now.Id) : null;
        IsVisible = _list is not null;
        _shown = -2;
        Show();
    }

    private void Show()
    {
        if (_list is not { } list) return;
        var at = list.Index(_player.ExactTime) ?? -1;
        if (at == _shown) return;
        _shown = at;
        _name.Text = list.Entries[Math.Max(0, at)].Text;
        _place.Text = L.F("%lld of %lld in the Set", Math.Max(0, at) + 1, list.Entries.Count);
        _next.IsEnabled = at + 1 < list.Entries.Count;
    }
}

/// <summary>On the progress bar of a set: where each of its songs starts.</summary>
internal static class TracklistMarks
{
    /// <summary>Looked up when the song changes, not for every picture.</summary>
    private static (string? Id, Tracklist? List) _known;

    static TracklistMarks() => TracklistStore.Shared.Changed += _ => _known = default;

    public static void Draw(DrawingContext context, PlayerController player, double width, double length, double y)
    {
        if (player.Current is not { } now || length <= 0) return;
        if (_known.Id != now.Id) _known = (now.Id, TracklistStore.Shared.For(now.Id));
        if (_known.List is not { } list) return;
        var ink = Look.White(0.75);
        var last = -10.0;
        foreach (var entry in list.Entries)
        {
            // Too close together they would make a solid bar: those less than 3 points after the last one are left out.
            var x = width * entry.Start / length;
            if (x <= 2 || x >= width - 2 || x - last < 3) continue;
            context.FillRectangle(ink, new Rect(x - 0.75, y - 5, 1.5, 10));
            last = x;
        }
    }
}
