using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    private SharedRecordStore? _shared;

    /// <summary>Everything small that is the same on every device (folders, what isn't suggested, Your Mix, a song's own
    /// settings): shared/&lt;collection&gt;.json. Read when something first asks for it.</summary>
    public SharedRecordStore SharedRecords => _shared ??= OpenShared();

    private SharedRecordStore OpenShared()
    {
        var store = new SharedRecordStore(IsDemo ? null : Path.Combine(Platform.Current.DataDirectory, "shared")) { IsPrivate = () => IsPrivateNow };
        store.SaveError += Log.Info;
        store.ListenerFailed += (collection, e) => Log.Error("changes of " + collection, e);
        return store;
    }
}
