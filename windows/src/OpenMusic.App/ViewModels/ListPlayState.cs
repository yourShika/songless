using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.Core;

namespace OpenMusic.App.ViewModels;

/// <summary>
/// The Play button of an album or playlist page, kept in step with the player: "Pause" while the list plays, "Play"
/// otherwise, also when one of its songs plays from elsewhere (as the rows are marked, <see cref="PlaybackContext.Marks"/>).
/// Pressing it pauses or resumes the list rather than starting it over. The page attaches it while it's on screen (the
/// player outlives every page).
/// </summary>
public sealed partial class ListPlayState(Func<PlaybackContext?> page, Action playFromStart) : ObservableObject
{
    private const string PlayGlyphText = "";
    private const string PauseGlyphText = "";

    [ObservableProperty] public partial string Label { get; set; } = "Play";
    [ObservableProperty] public partial string Glyph { get; set; } = PlayGlyphText;

    private PlayerController Player => App.Services.Player;

    /// <summary>The current song (playing or paused) was started from this list.</summary>
    public bool IsCurrent => page() is { } from && from.IsSameSource(Player.CurrentContext);

    public void Attach()
    {
        Player.PropertyChanged += Changed;
        Update();
    }

    public void Detach() => Player.PropertyChanged -= Changed;

    public void Press()
    {
        // While another device plays, the list starts there.
        if (IsCurrent && !Transport.PlaysThere) Player.TogglePlayPause();
        else playFromStart();
    }

    /// <summary>The page shows another list now (loaded, another service's copy).</summary>
    public void Update()
    {
        var playing = IsCurrent && Player.IsPlaying;
        Label = playing ? Strings.T("Pause") : Strings.T("Play");
        Glyph = playing ? PauseGlyphText : PlayGlyphText;
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerController.Current) or nameof(PlayerController.IsPlaying)) Update();
    }
}
