# Siri and Shortcuts

Songless brings its own actions for Siri and the Shortcuts app (`iOS/OpenMusic/Intents`). They run in the background,
without opening the app (only Open Auto Mode opens it), and use the same code as the `songless://` links
(`AppModel+Commands.swift`).

## What Siri can and can't do here

| | |
|---|---|
| "Play music in Songless" ("Spiele Musik in Songless") | Two steps: Siri asks what you want to hear, you name it, and the best match plays |
| "Play Road Trip in Songless" ("Spiele Road Trip in Songless") | Songless playlists, "Your Mix", "Continue Listening", and the artists and songs played most (Siri learns up to 100 names) |
| "Play my liked songs in Songless" ("Spiele meine Lieblingssongs in Songless") | also downloads, go on playing, like, sleep timer, what's playing, turn a switch on or off |
| "Play Bohemian Rhapsody by Queen in Songless", in one sentence | only when Siri has learned that name |

The last one, any song in one sentence, needs `INPlayMediaIntent` and with it the entitlement
`com.apple.developer.siri`. Apple gives it only to paid developer accounts
([Supported capabilities](https://developer.apple.com/help/account/reference/supported-capabilities-ios)), so an app
signed with a free Apple ID through SideStore or Sideloadly can't have it. App Intents need no entitlement, but a spoken
sentence can only contain names the app told Siri before, never free text.

A sentence always has to contain "Songless". All of them are in `SonglessShortcuts.swift` (English) and
`AppShortcuts.strings` (English, German, Polish). The first time, open Songless once so that iOS learns the names.

## The index (Metadata.appintents)

iOS finds the actions through an index inside the app, `Metadata.appintents`. Xcode makes it with
`appintentsmetadataprocessor`, which only runs on a Mac, so the Linux release build (`scripts/server-ios.sh`) has none
of its own. Instead:

- `scripts/app-intents.py` reads `iOS/OpenMusic/Intents/*.swift` and writes the same file. The checked-in copy is in
  `iOS/AppIntents`.
- `scripts/server-ios.sh` puts that copy into the app before it is packed, and checks that every type it names is in the
  binary. If the copy is out of date, a new one is written into the app and the build says so. The build never fails
  because of it; an app without the index just has no actions.
- `scripts/app-intents.py --check` (CI) compares actions, names, settings, sentences, types and all three translations
  with the Swift files.

The widget extension has an index of its own (`WIDGET_SOURCES` in the script), written by `install` into
`SonglessWidget.appex`: iOS looks up the action of a widget's or a Control Center button in the extension that shows it.
Its one action, `ControlCenterIntent` (a `songless://` command), is built into the app and the widget. It is an audio
action (`AudioPlaybackIntent`), so iOS runs it in the app, in the background, also with the iPhone locked: Play/Pause,
Next and Like don't open Songless. The build log says `the widget's index is in SonglessWidget.appex (1 actions)`.

**After a change in `iOS/OpenMusic/Intents`:** run `python3 scripts/app-intents.py` and commit `iOS/AppIntents`. The script
only knows what those files use today and stops with a message at anything else.

An action that starts music goes through `Siri.play`, which waits until a song sounds: iOS puts the app to sleep soon
after an action ends, and a song still loading then never starts. The same goes for anything a service has to be told
(Like): wait for its answer before returning.

### Taking the index from a Mac

An index from Xcode also holds trained phrase models (`<language>.lproj/nlu.appintents`), with which Siri understands
sentences that are worded a little differently. To get it:

1. Start the workflow "iOS build" (Actions › iOS build › Run workflow) on the branch.
2. Download the artifact `AppIntents` and unpack it.
3. `python3 scripts/app-intents.py adopt <the unpacked folder>`, then commit `iOS/AppIntents`.

`adopt` refuses an index that belongs to other Swift files. The step "Compare with the checked-in index" of the workflow
shows any difference between Xcode's index and the written one.
