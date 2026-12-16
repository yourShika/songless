using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Simple;

namespace Songless.Mobile.App;

public sealed class SonglessApp : Application
{
    /// <summary>Made-up music and no network: the Android head's demo switch, tests and screenshots.</summary>
    public static bool Demo { get; set; }

    /// <summary>The head's chance to connect its own things to the model.</summary>
    public static Action<AppModel>? Created { get; set; }

    /// <summary>The same views in the new window, so the page you were on is still there.</summary>
    private static Control Again()
    {
        if (Shell.Current is not { } shell) return new Shell(Model());
        switch (shell.Parent)
        {
            case ContentControl holder: holder.Content = null; break;
            case Avalonia.Controls.Presenters.ContentPresenter holder: holder.Content = null; break;
        }
        return shell;
    }

    /// <summary>The model, made now when no screen made it yet: Android Auto can start the app without one.</summary>
    public static AppModel EnsureModel() => Model();

    private static AppModel Model()
    {
        if (AppModel.Current is { } there) return there;
        var model = new AppModel(Demo);
        Created?.Invoke(model);
        return model;
    }

    public override void Initialize()
    {
        Styles.Add(new SimpleTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Android: the views belong to the activity, which can go and come again; the model and the music stay.
        if (ApplicationLifetime is IActivityApplicationLifetime activity) activity.MainViewFactory = Again;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single) single.MainView = new Shell(Model());
        base.OnFrameworkInitializationCompleted();
    }

    public static AppBuilder Configure(AppBuilder builder) => builder
        .WithInterFont()
        .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
        // Avalonia keeps 28 MB of pictures on the graphics chip, less than two of a phone's screens: covers and layers
        // were sent there again in every frame.
        .With(new SkiaOptions { MaxGpuResourceSizeBytes = 256L << 20 });
}
