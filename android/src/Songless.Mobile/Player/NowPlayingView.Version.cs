using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.PlayerViews;

/// <summary>Now Playing's version mark: which recording a stand-in from YouTube Music plays ("Live", "Original"), after
/// the artist; a tap lists the others to choose from (iOS StandInVersion.swift).</summary>
public sealed partial class NowPlayingView
{
    private Control VersionMark()
    {
        var text = Ui.Text("", Style.Footnote, Look.White(0.85), FontWeight.SemiBold);
        Press? press = null;
        press = new Press
        {
            Shrink = 0.94, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Child = Ui.Rounded(Ui.Row(3, text, Ui.Icon("chevron.down", 9, Look.White(0.85))), Look.White(0.16), 10, new Thickness(8, 3)).Center(),
            OnTap = () => { if (_player.Current is { } t) _ = VersionMenuAsync(press!, t); },
        };
        press.OnPlayer(() =>
        {
            var track = _player.Current;
            press.IsVisible = StandIns.HasVersions(track);
            if (!press.IsVisible) return;
            var label = StandIns.VersionLabel(track!) ?? L.T("Original");
            text.Text = label;
            press.Named(L.F("Version: %@", label));
        }, nameof(PlayerController.Current));
        return press;
    }

    private async Task VersionMenuAsync(Control from, Track playing)
    {
        var lines = new List<MenuLine> { new(L.T("Version on YouTube Music"), IsHeader: true) };
        try
        {
            var copies = await _model.StandInVersionsAsync(playing);
            if (_player.Current?.Id != playing.Id) return;
            if (_model.HasStandInChoice(playing)) lines.Add(new(L.T("Automatic"), "wand.and.stars", () => _ = _model.ChooseStandInAsync(null, playing)));
            if (copies.Count == 0) lines.Add(new(L.T("No other versions found."), IsHeader: true));
            foreach (var copy in copies)
            {
                var length = copy.Duration is { } d ? " · " + TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
                lines.Add(new($"{copy.Title} · {copy.ArtistLine}{length}", null, () => _ = _model.ChooseStandInAsync(copy, playing), Checked: copy.ProviderID == playing.ProviderID));
            }
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or TaskCanceledException)
        {
            lines.Add(new(e.Message, IsHeader: true));
        }
        Menus.Show(from, lines, dark: true);
    }
}
