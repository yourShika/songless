using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>What the player keeps beside its queue: the earlier queues, each song's own tempo, start and end (iOS
/// AppModel+Player.swift).</summary>
public sealed partial class AppServices
{
    private EarlierQueueStore? _earlierQueues;
    private SongRecordStore<SongTempo>? _tempos;
    private SongRecordStore<SongTrim>? _trims;

    private void StartPlayerExtras()
    {
        if (!Options.NoRestore)
        {
            _earlierQueues = new EarlierQueueStore(Path.Combine(DataDirectory, Options.IsDemo ? "earlier-queues-demo.json" : "earlier-queues.json"));
            Player.SetEarlierQueues(_earlierQueues.Load());
            ReportFileProblem("Earlier Queues", _earlierQueues.Problem);
            Player.OnEarlierQueuesChanged = _earlierQueues.Save;

            _tempos = SongRecordStore.Tempos(Path.Combine(DataDirectory, Options.IsDemo ? "speed-demo.json" : "speed.json"));
            _trims = SongRecordStore.Trims(Path.Combine(DataDirectory, Options.IsDemo ? "trim-demo.json" : "trim.json"));
            Player.SetSongRecords(_tempos.Load(), _trims.Load());
            ReportFileProblem("Tempo & Pitch", _tempos.Problem);
            ReportFileProblem("Start and End", _trims.Problem);
            Player.OnTemposChanged = _tempos.Save;
            Player.OnTrimsChanged = _trims.Save;
        }
        Player.OnQueueReplaced = kept => Notice(Strings.T("Queue replaced"), InfoBarSeverity.Informational, Strings.T("Previous Queue"),
            () => Player.RestoreEarlierQueue(kept.Id));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            _earlierQueues?.Flush();
            _tempos?.Flush();
            _trims?.Flush();
        };
    }
}
