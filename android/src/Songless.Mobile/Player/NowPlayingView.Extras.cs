namespace Songless.Mobile.PlayerViews;

public sealed partial class NowPlayingView
{
    private SoundPictureLights? _lights;

    public bool IsSideways => _sideways;

    private SoundPictureLights Lights() => _lights = new SoundPictureLights(_model);

    /// <summary>Opened, closed, turned, or a setting changed: whether the screen stays on and the Sound Picture moves.</summary>
    public void Watch()
    {
        _model.Screen.Update();
        _lights?.Run();
        _canvas?.Follow();
    }
}
