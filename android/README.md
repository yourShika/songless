# Songless for Android

The iPhone app's screens on Android 9 and newer. The interface is C# on [Avalonia](https://avaloniaui.net) and follows the SwiftUI views in `iOS/`; search, sign-in, lyrics, queue and the services come from the Windows app's core (`windows/src/OpenMusic.Core`), the texts from the iPhone app's string files.

| Folder | What it is |
|---|---|
| `src/Songless.Android` | The app itself: ExoPlayer, notification and lock screen controls, audio focus, key store, sign-in pages, installer |
| `src/Songless.Mobile` | All screens, without anything of Android in them |
| `src/Songless.Shots` | Draws the screens on a PC without a phone or a window, to compare them with the iPhone's |

## Build

Needs the .NET 10 SDK with its Android workload (`dotnet workload install android`), JDK 21 and the Android SDK (platform 36).

```sh
cd android/src/Songless.Android
dotnet build -c Release                                    # for phones (arm64)
dotnet build -c Release -p:Abi=android-x64 -p:Demo=true    # for the emulator, with made-up music
```

The signed APK is in `bin/Release/net10.0-android/<rid>/`. `-p:Demo=true` makes its own app, `io.github.yourshika.songless.demo`: it needs no internet and no account, and can be installed beside the real one. How a release is signed is in [docs/maintainers.md](../docs/maintainers.md#releasing).

## Discord status

It goes through Discord's Social SDK and the Discord app on the same phone, without a sign-in. The SDK isn't in this repository, so a plain build has no Discord row in Settings. To build it in, unpack the SDK's `discord_partner_sdk.aar` into a folder, put `License-Notices.txt` from the download beside it, and add `-p:DiscordSdk=<folder>`. Demo builds only write to the log what they would send.

## What Android does differently

- **Auto Mode** can't open from the background, because Android doesn't let an app do that. It comes when you open Songless while the car is connected, or through `songless://auto` from an automation app.
- **Beats** measured on this phone stay on it: older iPhone and Windows versions would read them with the wrong offset. It does use what the other devices measured, and shares where songs are silent.

## Licenses

Songless is under the [MIT license](../LICENSE). What ships inside the app, with every license text, is in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt); the app shows it in Settings, About, Licenses.
