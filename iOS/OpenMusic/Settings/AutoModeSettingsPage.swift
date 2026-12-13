import OpenMusicCore
import SwiftUI

/// Settings › Auto Mode: opening it, what it shows, and whether it comes by itself for a car or speaker.
struct AutoModeSettingsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var auto = model.autoMode
        Form {
            Section {
                Button("Open Auto Mode", systemImage: "car.fill") { model.openAutoMode() }
            } footer: {
                Text("A large cover and very large buttons, to see and reach at a glance. Also in the menu of the playing song, with “Open Auto Mode” in the Shortcuts app and with songless://auto.")
            }
            Section {
                Toggle("Open When a Car or Speaker Connects", isOn: $auto.opens.animation())
                if auto.opens || auto.resumes {
                    Toggle("Close Again When It's Gone", isOn: $auto.closes)
                }
                Toggle("Continue Playing Then", isOn: $auto.resumes.animation())
            } footer: {
                Text("iOS doesn't let an app open itself. With Songless closed or in the background, Auto Mode is there the next time you open Songless, as long as the car is connected. To have Songless open on its own, use the car recipe under Shortcuts & Action Button.")
            }
            if auto.opens || auto.resumes {
                Section {
                    ForEach(auto.choices) { output in
                        Toggle(isOn: Binding(get: { auto.isChosen(output) }, set: { auto.choose(output, $0) })) {
                            Label {
                                VStack(alignment: .leading, spacing: 1) {
                                    Text(verbatim: output.name)
                                    if auto.current?.id == output.id { Text("Connected").font(.caption).foregroundStyle(.secondaryText) }
                                }
                            } icon: {
                                Image(systemName: output == AutoMode.carPlay ? "car.fill" : "hifispeaker.fill")
                            }
                        }
                    }
                } header: {
                    Text("For These")
                } footer: {
                    Text("Connect your car or speaker over Bluetooth once while Songless is open, and it appears here.")
                }
            }
            Section("On Screen") {
                Toggle("Like Button", isOn: $auto.showsLike)
                Picker("Wide Button", selection: $auto.button) {
                    ForEach(AutoModeButton.allCases, id: \.self) { button in
                        Text(button.title ?? "No Button").tag(button)
                    }
                }
                Toggle("Black Background", isOn: $auto.plainBackground)
                Toggle("Keep Screen On While Playing", isOn: $auto.keepsScreenOn)
            }
        }
        .navigationTitle("Auto Mode")
    }
}
