using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Canvases = OpenMusic.App.Services.CanvasVideos;

namespace OpenMusic.App.Services;

/// <summary>What has a store of its own and is the same on every device all the same, tied to its collection of small records:
/// each song's tempo, start and end, the Canvases chosen by hand, the equalizer (iOS AppModel+Sharing.swift).</summary>
public sealed partial class AppServices
{
    private SongRecordSharing<SongTempo, SpeedRecord>? _sharedTempos;
    private SongRecordSharing<SongTrim, TrimRecord>? _sharedTrims;
    private CanvasSharing? _sharedCanvases;

    /// <summary>"Same Equalizer on All Devices".</summary>
    public EqualizerSharing? EqualizerSharing { get; private set; }

    /// <summary>After <see cref="StartPlayerExtras"/>: what the files say is there.</summary>
    private void StartSharing()
    {
        _sharedTempos = new(SharedRecords.Get(SongSettings.Speed), () => Player.Tempos, all =>
        {
            Player.SetSongRecords(all, null);
            _tempos?.Save(all);
        }, SpeedRecord.Of, r => r.Tempo);
        _sharedTrims = new(SharedRecords.Get(SongSettings.Trim), () => Player.Trims, all =>
        {
            Player.SetSongRecords(null, all);
            _trims?.Save(all);
        }, TrimRecord.Of, r => r.Trim);
        Player.OnTemposChanged += _sharedTempos.Push;
        Player.OnTrimsChanged += _sharedTrims.Push;

        // A demo has no choices of its own to share.
        if (!IsDemo)
        {
            _sharedCanvases = new(SharedRecords.Get(SongSettings.Canvas), Canvases.BackupChoices, Canvases.TakeSharedChoices, Canvases.IsReadable);
            (Canvases.ShareChoice, Canvases.ShareRestored) = (_sharedCanvases.Changed, _sharedCanvases.Restored);
        }

        var eq = Settings.Values.Equalizer;
        EqualizerSharing = new(SharedRecords.Get(SongSettings.Setting), () => Settings.Values.SameEqualizer, () => EqualizerRecord.Of(eq), record =>
        {
            if (!record.ApplyTo(eq)) return;
            Log.Info("equalizer: taken from another device");
            Settings.Save();
        });
        Settings.Changed += EqualizerSharing.Changed;
        StartMeasurementSharing();
    }

    /// <summary>Beats and silence that another device measured aren't fetched and measured again here, and the other way
    /// round.</summary>
    private void StartMeasurementSharing()
    {
        if (IsDemo || Engine.Silence is not { } silence) return;
        var sharing = new MeasurementSharing(SharedRecords, Measured.Windows, run => Dispatcher.TryEnqueue(() => run()), FlowAnalyzer.Own);
        FlowAnalyzer.Others = sharing.BeatsOf;
        FlowAnalyzer.OthersToShow = sharing.ShownBeatsOf;
        FlowAnalyzer.OnMeasured = (id, info) => sharing.Share(id, info, null);
        silence.Others = sharing.SilenceOf;
        silence.OnMeasured = (id, info) => sharing.Share(id, null, info);
        // What was measured before the others knew of it goes out when the song plays.
        Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.Current) && Player.Current is { } track && Engine.AudioOf(track) is var id)
                sharing.Share(id, FlowAnalyzer.Own(id), silence.Own(id));
        };
    }
}
