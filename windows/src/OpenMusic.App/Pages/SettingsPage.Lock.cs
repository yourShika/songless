using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Devices: what happens to the music when this PC is locked and unlocked.</summary>
public sealed partial class SettingsPage
{
    private void AddLockSection()
    {
        var hub = S.Hub;
        Body.Children.Add(Header(T("Locking This PC")));
        var locks = new StackPanel { Spacing = 4 };
        Body.Children.Add(locks);
        string DeviceNames() => $"{hub.IsPaired}|{string.Join("|", hub.OtherDevices.Select(d => d.Id + d.Name))}";
        var names = DeviceNames();
        BuildLockCards(locks);
        void RefreshLocks()
        {
            if (DeviceNames() == names) return;
            names = DeviceNames();
            BuildLockCards(locks);
        }
        hub.Changed += RefreshLocks;
        Unloaded += (_, _) => hub.Changed -= RefreshLocks;
    }

    private static void BuildLockCards(StackPanel host)
    {
        var values = S.Settings.Values;
        var hub = S.Hub;
        host.Children.Clear();

        var locking = new List<(string Tag, string Text)> { ("keep", T("Keep playing")), ("pause", T("Pause")) };
        // Without a hub there is nobody to offer the music to.
        if (hub.IsPaired || values.WhenLocked is "offer" or "move") locking.Add(("offer", T("Pause and offer it to your other devices")));
        var others = hub.OtherDevices.OrderBy(d => d.Name).Select(d => (d.Id, d.Name)).ToList();
        if (values is { WhenLocked: "move", WhenLockedDevice: { } chosen } && others.All(d => d.Id != chosen)) others.Add((chosen, values.WhenLockedDeviceName ?? T("The other device")));
        locking.AddRange(others.Select(d => ($"move {d.Id}", F("Continue on {0}", d.Name))));
        var lockBox = Combo(locking, values.WhenLocked == "move" ? $"move {values.WhenLockedDevice}" : values.WhenLocked ?? "keep", tag =>
        {
            var device = tag.StartsWith("move ", StringComparison.Ordinal) ? tag[5..] : null;
            values.WhenLocked = device is null ? tag : "move";
            values.WhenLockedDevice = device;
            values.WhenLockedDeviceName = device is null ? null : others.First(d => d.Id == device).Name;
            S.Settings.Save();
        }, "WhenLocked");
        // Device names can be long.
        lockBox.MaxWidth = 320;
        host.Children.Add(Card("\uE72E", T("When This PC Is Locked"),
            hub.IsPaired
                ? T("An iPhone can take over only while Songless is open on it. Otherwise the music pauses here, and the iPhone offers to continue it when you open Songless there.")
                : T("Pair this PC with a hub to continue on another device."),
            lockBox, "WhenLockedCard"));

        host.Children.Add(Card("\uE785", T("When This PC Is Unlocked"),
            T("Music you paused yourself stays paused."),
            Combo([("nothing", T("Do nothing")), ("ask", T("Ask to continue here")), ("continue", T("Continue here"))], values.WhenUnlocked ?? "nothing", tag =>
            {
                values.WhenUnlocked = tag;
                S.Settings.Save();
            }, "WhenUnlocked"), "WhenUnlockedCard"));
    }
}
