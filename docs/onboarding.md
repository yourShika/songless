# First run

The first-run flow the iPhone and Windows apps show once, on a fresh install: Welcome, Your music, Your other devices
(the Songless Hub, optional), then Home. There is no account with Songless and no sync step: sign-ins go to the services
themselves, and devices meet only through the listener's own Songless Hub. A hub that runs all the time can have an account
of its own; signing in to it is in Settings › Devices & Hub › Songless Server, not here. The steps and words are the same on both;
the look is each platform's own. The macOS app's older flow, with the hosted sync's account and approval steps, is in
[upstream/mac-app.md](upstream/mac-app.md#first-run-on-the-mac).

## Steps (iPhone and Windows)

1. **Welcome.** The icon, the app's name, one line about it and **Get Started**.
2. **Your music.** YouTube Music: **Sign in with Google** (the existing YouTube sign-in) or **Use without an account**
   (signed-out YouTube Music browses and plays). Spotify: **Connect** (iPhone, the existing flow) or **Set Up in Settings**
   (Windows, which needs the listener's own Spotify app first), Premium noted in small text, optional. SoundCloud: "Search and play without an account. Sign in
   for your likes, playlists and the artists you follow." and **Sign In**, optional. Each service is
   marked done with its account name once it succeeded. **Continue** works once at least one service is ready:
   a YouTube Music, Spotify or SoundCloud sign-in, or signed-out YouTube Music once chosen (iPhone: until then the hint
   says so; Windows: the footer reads **Use without an account** and chooses it).
3. **Your other devices** (Windows: "Connect to your iPhone"), optional. What a Songless Hub does (each device sees
   what the other plays, controls it, moves playback), that it is a small relay the listener runs at home with nothing
   going through a cloud, and **Set Up the Hub**, which finishes the flow and opens Settings › Devices & Hub.
   A `songless://pair` link opened during the flow goes to this step on the iPhone and
   shows its pairing sheet there; it pairs only by tapping Pair. Already paired, the card says so and the step's button is **Done**; otherwise
   **Not Now** goes to Home.
4. **Done.** Home, already loading underneath.

Later, everything is in Settings: the services (YouTube Music, Spotify, SoundCloud) and Devices & Hub.

## When it shows

- **iPhone:** `FirstRun.showAtLaunch` (`iOS/OpenMusic/Onboarding/FirstRunFlow.swift`), decided at launch from local
  state only: shown on a fresh install; not shown once `firstRunFinished` is set (finishing or skipping sets it, and a
  version bump doesn't clear it), not for an install that answered the older welcome sheets (`didShowAccountWelcome`,
  `didOnboard`), and not when a service sign-in was restored (an iPhone reinstall keeps its Keychain; such an install
  is marked finished). These are the keys earlier builds used, so nobody who saw the old flow sees the new one.
- **Windows:** `ShellPage.FirstRunAtLaunch` (`windows/src/OpenMusic.App/ShellPage.xaml.cs`, the decision in
  `OpenMusic.Core.Support.FirstRunGate`): shown while `WelcomeDone` isn't set, with no service signed in and no saved
  secrets, on a new install (`AppSettings.IsNew`: no `settings.json` and nothing else in the data folder besides
  `logs`) or one where it was shown before and not finished (`firstRunPending`, written to `settings.json` as soon as
  it shows, so closing the app during the setup brings it back next time, as on the iPhone). Finishing or skipping
  sets `WelcomeDone` and clears the marker. An existing install without either, or one with a sign-in, is marked done
  at that launch without seeing it. **Set Up in Settings** (Spotify) leaves the setup without finishing it: a "The
  setup isn't finished" bar with **Continue Setup** stays over the pages, and `setupPaused` brings that bar (not the
  whole setup) back at the next launch, also with a sign-in, until the setup is finished or the bar is closed.
  `--onboarding` shows the setup anyway; demo and snapshot runs never show it unasked.

## iPhone and Windows

- iPhone (`iOS/OpenMusic/Onboarding/`): a full-screen cover with a navigation stack (swipe back works). Liquid Glass
  buttons (`.glassProminent` for the step's action). At accessibility text sizes the buttons scroll with the page
  instead of sitting in the bottom bar.
- Windows (`windows/src/OpenMusic.App/Controls/OnboardingView`): a card over the shell, art on the left and the step on
  the right (the art hides below 860 px), Back in the title bar, dots and the step's button at the bottom. The service
  sign-ins are the existing windows (YouTube, SoundCloud); Spotify's setup and the hub open their Settings section.

## Checking it

- iPhone: `scripts/ios-sim.sh` snapshots `welcome`, `welcome-music` and `welcome-devices` (`SnapshotDriver`).
  `COUNCIL_TESTS=Onboarding scripts/ios-council-shots.sh <dir>` (also part of its default run) walks the flow on a
  fresh install with XCUITest, at the default and the largest accessibility text size: every control has a VoiceOver
  label and stays on screen, Continue works after Use without an account, and Not Now on Your Other Devices closes it
  (`iOS/ScreenshotUITests/OnboardingAccessibility.swift`, `onboarding-ax-light.txt`).
- Windows: `Songless.exe --demo --onboarding --self-test <file>` with `onboarding [welcome|services|devices]`,
  `click OnboardingPrimary` and `onboarding-state` (`Services/SelfTest.cs`); `FirstRunGateTests` cover when it shows.
  `scripts/windows-council-shots.sh --only onboarding` runs every step from a fresh install in the VM, light, dark and
  1024 × 700, and checks with PASS/FAIL lines that each fresh install opens on Welcome by itself, that a relaunch after
  finishing doesn't show it and that one after closing midway does.
