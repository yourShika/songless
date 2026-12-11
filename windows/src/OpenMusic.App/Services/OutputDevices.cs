using Microsoft.UI.Xaml.Controls;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace OpenMusic.App.Services;

/// <summary>Which speakers or headphones this PC plays on: Windows' default, or one picked here (kept in settings,
/// applied by the engine).</summary>
public static class OutputDevices
{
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
