using Android.Provider;
using Avalonia.Platform.Storage;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    protected override string NameOf(IStorageFolder folder)
    {
        try
        {
            // The address of a picked folder isn't the one its name is asked for at.
            var tree = Android.Net.Uri.Parse(folder.Path.OriginalString)!;
            var itself = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
            using var cursor = _context.ContentResolver!.Query(itself, [DocumentsContract.Document.ColumnDisplayName], null, null, null);
            if (cursor?.MoveToFirst() == true && cursor.GetString(0) is { Length: > 0 } name) return name;
        }
        catch (Exception e) { Log.Error("folder name", e); }
        // "primary:Music" otherwise.
        return folder.Name.Split(':')[^1] is { Length: > 0 } last ? last : folder.Name;
    }
}
