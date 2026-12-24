using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>The iPhone's collection menu items: Keep Downloaded / Stop Keeping Downloaded, Remove Downloads, and Share…
/// for a Songless playlist.</summary>
public static partial class MediaMenus
{
    public const string KeepGlyph = "\uEBD3", ShareGlyph = "\uE72D";

    private static IEnumerable<MenuFlyoutItemBase> CollectionItems(KeptCollection collection, Func<Task<IReadOnlyList<Track>?>> load, IReadOnlyList<Track>? known = null)
    {
        var center = DownloadCenter.Shared;
        if (center.IsKept(collection))
            yield return Item(T("Stop Keeping Downloaded"), KeepGlyph, "MenuStopKeeping", () => center.StopKeeping(collection));
        else if (center.CanStayDownloaded(collection))
            yield return Item(T("Keep Downloaded"), KeepGlyph, "MenuKeepDownloaded", async () =>
            {
                if (await load() is { } tracks) center.Keep(collection, tracks);
            });
        // Remove Downloads only when something of it is saved (known songs), or it's kept (songs unknown until loaded).
        if (known is null ? center.IsKept(collection) || center.Store.Count > 0 : known.Any(center.IsDownloaded))
            yield return Item(T("Remove Downloads"), RemoveDownloadGlyph, "MenuRemoveDownloads", async () =>
            {
                if (await load() is not { } tracks) return;
                if (!tracks.Any(center.IsDownloaded) && !center.IsKept(collection))
                {
                    Shell.ShowNotice(T("None of these songs are downloaded."), InfoBarSeverity.Informational);
                    return;
                }
                await center.RemoveCollectionAsync(collection.Title, tracks, center.IsKept(collection) ? collection : null);
            });
    }

    /// <summary>Share… (iOS): the playlist as text, its title and one "Title — Artists link" line per song; copied, and
    /// offered to Windows' share sheet.</summary>
    private static MenuFlyoutItemBase ShareMixItem(Mix mix) => Item(T("Share…"), ShareGlyph, "MenuShareMix", () =>
    {
        var text = MixSharing.ShareText(S.Mixes.Get(mix.Id) ?? mix, S.Own.MatchOf);
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        Shell.ShowNotice(T("Copied"), InfoBarSeverity.Success);
        ShareSheet.Show(mix.Title, text);
    });
}
