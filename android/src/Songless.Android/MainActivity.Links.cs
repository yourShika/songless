using Android.App;
using Android.Content;
using OpenMusic.Core.Support;
using Songless.Mobile.App;

namespace Songless.Droid;

[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["songless", "openmusic"], Label = "Songless")]
public sealed partial class MainActivity
{
    /// <summary>A songless:// link that plays or sets something, from an automation app, a widget or a shared text. False
    /// for any other (a pairing link).</summary>
    private static bool TakeCommand(Intent? intent)
    {
        if (intent is not { Action: Intent.ActionView, DataString: { } text } || !Uri.TryCreate(text, UriKind.Absolute, out var link) || SonglessCommand.Parse(link) is not { } command) return false;
        intent.SetAction(null);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppModel.Current?.Run(command), Avalonia.Threading.DispatcherPriority.Background);
        return true;
    }
}
