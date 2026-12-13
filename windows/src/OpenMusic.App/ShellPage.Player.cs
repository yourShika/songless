using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;

namespace OpenMusic.App;

/// <summary>What the player's menus open on the bar.</summary>
public sealed partial class ShellPage
{
    public void ShowTempo() => Bar.ShowTempo();

    /// <summary>The bar shows this PC's song, not another device's.</summary>
    internal bool ShowsOwnSong => Bar.RemoteDevice is null;

#if DEBUG
    internal void ShowSongMenu() => Bar.ShowSongMenu();
#endif

    /// <summary>Start and End › Set on the Progress Bar: both handles, until another song plays or they are put away.</summary>
    internal void EditTrim(bool on)
    {
        on &= ShowsOwnSong && App.Services.Player.CanSetTrim;
        TrimHandles.Edit(on);
        if (!on) return;
        ShowNotice(Strings.T("Drag the two handles on the progress bar to where the song should start and end."), InfoBarSeverity.Informational);
        Bar.FocusTrim();
    }
}
