using Android.Content;
using Android.Media;
using Android.OS;
using Avalonia.Threading;
using OpenMusic.Core.Support;
using Songless.Mobile.App;

namespace Songless.Droid;

/// <summary>The cars and speakers connected over Bluetooth, and Android Auto, for Auto Mode.</summary>
public sealed partial class AndroidPlatform
{
    // AudioDeviceInfo's types: hands-free, music, hearing aids and Bluetooth LE.
    private static readonly int[] Wireless = [7, 8, 23, 26, 27, 30];

    private OutputWatch? _outputs;
    private CarWatch? _car;
    private bool _onCarScreen;

    public override IReadOnlyList<AutoOutput> ConnectedOutputs
    {
        get
        {
            if (_outputs is null) return [];
            var all = (Audio.GetDevices(GetDevicesTargets.Outputs) ?? []).Where(d => Wireless.Contains((int)d.Type)).Select(d =>
            {
                // Without the Bluetooth permission Android hides parts of the address; what is left still tells devices apart.
                var name = d.ProductNameFormatted?.ToString() is { Length: > 0 } n ? n : "Bluetooth";
                return new AutoOutput(AutoModeTrigger.Key(d.Address is { Length: > 0 } address ? address : name, false), name);
            }).DistinctBy(o => o.Id).ToList();
            if (_onCarScreen) all.Insert(0, AutoOutput.Car);
            return all;
        }
    }

    public override void WatchOutputs()
    {
        if (_outputs is not null) return;
        _outputs = new OutputWatch(TellOutputs);
        Audio.RegisterAudioDeviceCallback(_outputs, new Handler(Looper.MainLooper!));
        _car = new CarWatch(AskCar);
        var changed = new IntentFilter("androidx.car.app.connection.action.CAR_CONNECTION_UPDATED");
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33)) _context.RegisterReceiver(_car, changed, ReceiverFlags.Exported);
            else _context.RegisterReceiver(_car, changed);
        }
        catch (Java.Lang.SecurityException e) { Log.Error("android auto", e); }
        AskCar();
    }

    // Headphones before the speaker on Androids that can't say what plays: Bluetooth (music, hearing aids, LE), then cables
    // and USB.
    private static readonly int[] Preferred = [8, 23, 26, 27, 30, 3, 4, 22, 11, 2];

    public override string? CurrentOutput
    {
        get
        {
            try
            {
                AudioDeviceInfo? playing = null;
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    using var media = new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media)!.Build()!;
                    playing = Audio.GetAudioDevicesForAttributes(media)?.FirstOrDefault();
                }
                playing ??= (Audio.GetDevices(GetDevicesTargets.Outputs) ?? []).Where(d => Preferred.Contains((int)d.Type))
                    .OrderBy(d => Array.IndexOf(Preferred, (int)d.Type)).FirstOrDefault();
                if (playing is null) return null;
                var type = (int)playing.Type;
                // The phone's own speaker, earpiece or a cable are one each; others are told apart by their address or name.
                var which = type is 1 or 2 or 3 or 4 ? "" : playing.Address is { Length: > 0 } address ? address : playing.ProductNameFormatted?.ToString() ?? "";
                return $"{type}:{which}";
            }
            catch (Java.Lang.Exception e)
            {
                Log.Error("output", e);
                return null;
            }
        }
    }

    /// <summary>Android Auto says through its provider whether it shows on a car's screen (2); a phone without it has none.</summary>
    private async void AskCar()
    {
        var on = await Task.Run(() =>
        {
            try
            {
                using var answer = _context.ContentResolver?.Query(Android.Net.Uri.Parse("content://androidx.car.app.connection")!, ["CarConnectionState"], null, null, null);
                return answer is not null && answer.MoveToNext() && answer.GetColumnIndex("CarConnectionState") is >= 0 and var at && answer.GetInt(at) == 2;
            }
            catch (Java.Lang.Exception) { return false; }
        });
        Dispatcher.UIThread.Post(() =>
        {
            if (on == _onCarScreen) return;
            _onCarScreen = on;
            TellOutputs();
        });
    }

    private sealed class OutputWatch(Action changed) : AudioDeviceCallback
    {
        private void Tell() => Dispatcher.UIThread.Post(changed);
        public override void OnAudioDevicesAdded(AudioDeviceInfo[]? addedDevices) => Tell();
        public override void OnAudioDevicesRemoved(AudioDeviceInfo[]? removedDevices) => Tell();
    }

    private sealed class CarWatch(Action changed) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => changed();
    }
}
