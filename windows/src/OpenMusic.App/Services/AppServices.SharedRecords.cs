using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>Everything small that is the same on every device (iOS: AppModel.sharedRecords).</summary>
public sealed partial class AppServices
{
    /// <summary>Every collection of small records (folders, where playlists stand…): <c>shared\&lt;collection&gt;.json</c>.</summary>
    public SharedRecordStore SharedRecords { get; }

    /// <summary>Folders in Library and pinned service playlists.</summary>
    public PlaylistFolders Folders { get; }

    /// <summary>What Songless suggests and what it shouldn't: Your Mix, Finds, Release Radar, Don't Suggest Again.</summary>
    public SuggestionCenter Suggestions { get; }

    /// <summary>Playlists that fill themselves.</summary>
    public SmartPlaylists Smart { get; }

    /// <summary>Playlists that follow one on a service.</summary>
    public PlaylistLinks Links { get; }

    private (SharedRecordStore, PlaylistFolders) OpenSharedRecords(bool demo)
    {
        var store = new SharedRecordStore(demo ? null : Path.Combine(DataDirectory, "shared")) { IsPrivate = () => IsPrivateNow };
        store.SaveError += Log.Info;
        store.ListenerFailed += (collection, e) => Log.Error($"hub: library: changes of {collection} couldn't be taken", e);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => store.Flush();
        // Later: the files are still being read in the background.
        Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            foreach (var problem in store.Problems) ReportFileProblem("Library", problem);
        });
        return (store, new PlaylistFolders(store));
    }
}
