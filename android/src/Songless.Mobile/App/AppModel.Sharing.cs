using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Hub.Client;
using Songless.Mobile.Devices;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>"Same Equalizer on All Devices".</summary>
    public bool SameEqualizer { get; set; }
}

/// <summary>What has a store of its own and is the same on every device all the same (each song's tempo, start and end, the
/// equalizer, what was measured in a song), and what one part of the app gives to another.</summary>
public sealed partial class AppModel
{
    private SongRecordSharing<SongTempo, SpeedRecord>? _sharedTempos;
    private SongRecordSharing<SongTrim, TrimRecord>? _sharedTrims;
    private CanvasSharing? _sharedCanvases;

    public EqualizerSharing? EqualizerSharing { get; private set; }

    /// <summary>After the parts are made, before the hub is.</summary>
    private void JoinParts()
    {
        Backups.WriteImports = PlayImports.BackupTextAsync;
        Backups.ReadImports = async text =>
        {
            if (await PlayImports.RestoreAsync(text) is null) Log.Info("backup: the imported listening histories can't be read");
        };
        Downloads.Smart.DailyMix = () => Suggestions.Mix?.Tracks ?? [];
        SoundPictureLights.Measured = Picture;
        Onboarding.FirstRunView.SetUpHub = () => ShowSheet(new Pages.SettingsSheet().ToHub());
        Onboarding.FirstRunView.IsPaired = () => Hub.IsPaired;
        HubService.DownloadedSong = IsDemo ? null : Downloaded;
    }

    /// <summary>The beats of a song as soon as they are measured, while it plays or long ago.</summary>
    private SoundPicture? Picture(Track track) =>
        Beats?.Cached(track) is { } info ? SoundPicture.Make(info.Intro, info.Tail, info.Length ?? track.Duration ?? 0) : null;

    /// <summary>The file of a downloaded song, for another device. The downloads belong to the UI thread; the hub asks on
    /// another one.</summary>
    private GivenSong? Downloaded(string id) => Dispatcher.UIThread.Invoke(() => Downloads.Giving(id) is not { } found ? null
        : new GivenSong(found.Path, Path.GetExtension(found.Path).TrimStart('.').ToLowerInvariant(), found.Audio is { } audio ? HubTracks.ToHub(audio) : null,
            found.Song.Duration is { } seconds ? (long)(seconds * 1000) : null, found.Song.LoudnessDb));

    /// <summary>Once, with the hub: what the files of the player say goes into the shared collections, and back.</summary>
    private void StartSharing()
    {
        Hub.Changed += Downloads.DevicesChanged;
        if (IsDemo) return;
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

        _sharedCanvases = new(SharedRecords.Get(SongSettings.Canvas), Canvases.Saved, Canvases.Take, CanvasCenter.IsReadable);
        (Canvases.ShareChoice, Canvases.ShareRestored) = (_sharedCanvases.Changed, _sharedCanvases.Restored);

        EqualizerSharing = new(SharedRecords.Get(SongSettings.Setting), () => Settings.SameEqualizer, () => EqualizerRecord.Of(Settings.Equalizer), record =>
        {
            if (!record.ApplyTo(Settings.Equalizer)) return;
            Log.Info("equalizer: taken from another device");
            Settings.Save();
            ApplySound();
        });
        Settings.Changed += EqualizerSharing.Changed;

        if (Beats is not { } beats || Mixer?.Silence is not { } silence) return;
        var sharing = new MeasurementSharing(SharedRecords, Measured.Android, run => Dispatcher.UIThread.Post(run), AudioId, beats.Own, givesBeats: false);
        beats.Others = sharing.BeatsOf;
        beats.OthersToShow = sharing.ShownBeatsOf;
        beats.OthersByAudio = sharing.ShownBeatsOf;
        beats.OnMeasured = (track, info) => sharing.Share(track, info, null);
        silence.Others = sharing.SilenceOf;
        silence.OnMeasured = (track, info) => sharing.Share(track, null, info);
        // What was measured before the others knew of it goes out when the song plays.
        Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.Current) && Player.Current is { } track)
                sharing.Share(track, beats.Own(FlowAnalyzer.Key(track)), silence.Own(track));
        };
    }

    /// <summary>The id of the audio that plays for a song: a download's may come from another service, and Spotify has none
    /// here. Any thread.</summary>
    private string? AudioId(Track track)
    {
        if (Downloads.Get(DownloadStore.SongId(track))?.Source is { } source) return source.Id;
        return track.Provider == ProviderId.Spotify ? null : track.Id;
    }
}
