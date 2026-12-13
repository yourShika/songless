using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

/// <summary>Settings › Auto Mode: opening it, what it shows, and whether it comes by itself for a car or speaker
/// (AutoModeSettingsPage.swift).</summary>
public sealed partial class SettingsSheet
{
    private Avalonia.Controls.Control AutoModeRow() => Tile(L.T("Auto Mode"), "car.fill", Look.Tint("blue"), null, () => Open(L.T("Auto Mode"), AutoModePage));

    private static string ButtonName(string button) => L.T(button switch
    {
        AutoModeButton.Liked => "Shuffle Liked Songs", AutoModeButton.Radio => "Start Radio", AutoModeButton.None => "No Button", _ => "Shuffle Downloads",
    });

    private void AutoModePage(Stack into)
    {
        var s = Model.Settings;
        var auto = Model.Auto;
        // One connected while the page is open. Not at the page's own switches, which would lose their animation.
        string Now() => string.Join('\n', auto.Choices.Select(o => o.Id + AutoMode.IsConnected(o)));
        var shown = Now();
        void Outputs() { if (shown != Now()) Write(); }
        into.While(() => auto.Changed += Outputs, () => auto.Changed -= Outputs);
        Section(into, null, L.T("A large cover and very large buttons, to see and reach at a glance. Also in the menu of the playing song and with songless://auto."),
            Link(L.T("Open Auto Mode"), auto.Open));
        Section(into, null, L.T("Android doesn't let an app open itself from the background. With Songless closed or in the background, Auto Mode is there the next time you open Songless, as long as the car is connected. An automation app can open it with songless://auto."),
            Switch(L.T("Open When a Car or Speaker Connects"), s.AutoModeOpens, on => { s.AutoModeOpens = on; Keep(); Write(); }),
            s.AutoModeOpens || s.AutoModeResumes ? Switch(L.T("Close Again When It's Gone"), s.AutoModeCloses, on => { s.AutoModeCloses = on; Keep(); }) : null,
            Switch(L.T("Continue Playing Then"), s.AutoModeResumes, on => { s.AutoModeResumes = on; Keep(); Write(); }));
        if (s.AutoModeOpens || s.AutoModeResumes)
            Section(into, L.T("For These"), L.T("Connect your car or speaker over Bluetooth once while Songless is open, and it appears here."), [.. auto.Choices.Select(output =>
                Forms.Switch(output.Name, auto.IsChosen(output), on => auto.Choose(output, on), AutoMode.IsConnected(output) ? L.T("Connected") : null))]);
        Section(into, L.T("On Screen"), null,
            Switch(L.T("Like Button"), s.AutoModeLike, on => { s.AutoModeLike = on; Keep(); }),
            Value(L.T("Wide Button"), () => ButtonName(s.AutoModeButton), () => [.. AutoModeButton.All.Select(b => new MenuLine(ButtonName(b), null, () => { s.AutoModeButton = b; Keep(); }, Checked: s.AutoModeButton == b))]),
            Switch(L.T("Black Background"), s.AutoModePlainBackground, on => { s.AutoModePlainBackground = on; Keep(); }),
            Switch(L.T("Keep Screen On While Playing"), s.AutoModeKeepsScreenOn, on => { s.AutoModeKeepsScreenOn = on; Keep(); }));
    }
}
