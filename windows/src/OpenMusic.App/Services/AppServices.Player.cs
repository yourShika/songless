using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>What the player keeps beside its queue: the earlier queues (iOS AppModel+Player.swift).</summary>
public sealed partial class AppServices
{
    private EarlierQueueStore? _earlierQueues;

    private void StartPlayerExtras()
    {
        if (!Options.NoRestore)
        {
            _earlierQueues = new EarlierQueueStore(Path.Combine(DataDirectory, Options.IsDemo ? "earlier-queues-demo.json" : "earlier-queues.json"));
            Player.SetEarlierQueues(_earlierQueues.Load());
            ReportFileProblem("Earlier Queues", _earlierQueues.Problem);
            Player.OnEarlierQueuesChanged = _earlierQueues.Save;
        }
        Player.OnQueueReplaced = kept => Notice(Strings.T("Queue replaced"), InfoBarSeverity.Informational, Strings.T("Previous Queue"),
            () => Player.RestoreEarlierQueue(kept.Id));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _earlierQueues?.Flush();
    }
}
