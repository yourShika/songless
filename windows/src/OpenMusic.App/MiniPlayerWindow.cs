using OpenMusic.App.Controls;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace OpenMusic.App;

/// <summary>The mini player: an always-on-top compact overlay window (AppWindow's CompactOverlay presenter) with the
/// cover, the song and the transport.</summary>
public sealed class MiniPlayerWindow : Window
{
    public MiniPlayerView View { get; }

    public MiniPlayerWindow()
    {
        Title = Services.Strings.F("{0} Mini Player", OpenMusic.Core.ProductInfo.Name);
        View = new MiniPlayerView();
        Content = View;
        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(View.DragElement);
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Songless.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        var presenter = CompactOverlayPresenter.Create();
        presenter.InitialSize = CompactOverlaySize.Medium;
        AppWindow.SetPresenter(presenter);
        var scale = Interop.Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        // 320 wide; 352 high leaves room for the time under the scrubber and the row of buttons.
        AppWindow.Resize(new SizeInt32((int)(320 * scale), (int)(352 * scale)));
        // Its caption buttons follow the theme (white ones vanished on the light one).
        void Captions() => MainWindow.CaptionColors(AppWindow.TitleBar, View.ActualTheme == Microsoft.UI.Xaml.ElementTheme.Dark);
        Captions();
        View.ActualThemeChanged += (_, _) => Captions();
    }
}
