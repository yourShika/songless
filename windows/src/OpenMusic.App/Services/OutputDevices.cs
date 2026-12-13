using Microsoft.UI.Xaml.Controls;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace OpenMusic.App.Services;

/// <summary>Which speakers or headphones this PC plays on: Windows' default, or one picked here (kept in settings,
/// applied by the engine). While the picked one isn't there (unplugged, switched off), Windows' default plays.</summary>
public static class OutputDevices
{
    private static DeviceWatcher? _watcher;

    /// <summary>Speakers or headphones came or went. On the UI thread, and only after <see cref="Watch"/>.</summary>
    public static event Action? Changed;

    /// <summary>Follows devices coming and going from now on. Call on the UI thread; Windows tells, nothing polls.</summary>
    public static void Watch()
    {
        if (_watcher is not null || Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread() is not { } ui) return;
        var started = false;
        void Tell()
        {
            // The list at the start arrives as one Added each.
            if (started) ui.TryEnqueue(() => Changed?.Invoke());
        }
        try
        {
            _watcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
            _watcher.Added += (_, _) => Tell();
            _watcher.Removed += (_, _) => Tell();
            _watcher.Updated += (_, _) => Tell();
            _watcher.EnumerationCompleted += (_, _) => started = true;
            _watcher.Start();
        }
        catch (Exception e)
        {
            Log.Error($"output devices: can't follow them ({e.GetType().Name})");
        }
    }

    /// <summary>The device with this id, null for Windows' default and for one that isn't there now.</summary>
    public static async Task<DeviceInformation?> FindAsync(string? id)
    {
        if (id is null) return null;
        try
        {
            return await DeviceInformation.CreateFromIdAsync(id) is { IsEnabled: true } device ? device : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<IReadOnlyList<(string? Id, string Name)>> ListAsync()
    {
        var list = new List<(string? Id, string Name)> { (null, Strings.T("Windows Default")) };
        try
        {
            var found = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector());
            list.AddRange(found.Where(d => d.IsEnabled).OrderBy(d => d.Name).Select(d => ((string?)d.Id, d.Name)));
        }
        catch (Exception e)
        {
            Log.Error($"output devices: {e.GetType().Name}");
        }
        return list;
    }

    public static void Use(string? id)
    {
        var settings = App.Services.Settings;
        if (settings.Values.OutputDevice == id) return;
        settings.Values.OutputDevice = id;
        settings.Save();
    }

    /// <summary>Fills <paramref name="box"/> with the devices, the one in use selected; picking one uses it.</summary>
    public static async Task FillAsync(ComboBox box)
    {
        var devices = await ListAsync();
        var current = App.Services.Settings.Values.OutputDevice;
        box.Tag = "filling";
        box.Items.Clear();
        foreach (var (id, name) in devices) box.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        // A device that's gone (unplugged): show the default, but keep the setting for when it's back.
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == current) ?? box.Items[0];
        if (!_hooked.TryGetValue(box, out _))
        {
            _hooked.Add(box, new object());
            Watch();
            // A list on screen follows what's plugged in, but never changes under the pointer.
            var late = false;
            void Refill()
            {
                if (box.IsDropDownOpen) late = true;
                else _ = FillAsync(box);
            }
            box.Loaded += (_, _) =>
            {
                Changed -= Refill;
                Changed += Refill;
            };
            box.Unloaded += (_, _) => Changed -= Refill;
            if (box.IsLoaded) Changed += Refill;
            box.DropDownClosed += (_, _) =>
            {
                if (!late) return;
                late = false;
                Refill();
            };
            box.SelectionChanged += (_, _) =>
            {
                if (box.Tag is "filling") return;
                if (box.SelectedItem is ComboBoxItem item) Use(item.Tag as string);
            };
        }
        box.Tag = null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, object> _hooked = [];
}
