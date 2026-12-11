#!/usr/bin/env bash
# Council screenshots of OpenMusic for Windows: builds the Debug app in the medley-win VM, drives every main screen in the
# real window through the app's --self-test file, screenshots the VM's screen and crops each PNG to the window's frame
# (title bar, Mica fallback, flyouts and dialogs included).
#   scripts/windows-council-shots.sh <out-dir> [--no-build] [--only demo|sample|live|narrow|onboarding]
# demo: the demo catalog (--demo --demo-sync) in light and dark at 1440x900, plus the first-run setup's steps.
# sample: Home and an album with the invented sample catalog (--dataset sample: made-up artists, procedural covers),
#       light and dark at 1440x900. These are the README's Windows images (docs/images/windows-*.webp). Not in the
#       default run.
# live: YouTube Music as the VM's app data has it (Home, search, album, Devices, Settings, the YouTube sign-in window),
#       light and dark. Needs network; skips what isn't signed in.
# narrow: Home and an album at 1024x700 (demo), light.
# onboarding: the first-run setup from a fresh install (the VM's app data moved aside for the passes and put back
#       afterwards), driven through UI Automation (scripts/windows-uia.ps1, by AutomationId): every step in
#       docs/onboarding.md, light and dark at 1440x900, plus 1024x700. Each pass must open on Welcome by itself (the
#       new-install path, AppSettings.IsNew), then a relaunch must not show it again, and an install closed during the
#       setup must show it again (firstRunPending). Prints PASS/FAIL lines; any FAIL makes the run exit 1.
# OPENMUSIC_VM_SLOT picks the VM slot (default council-win). OPENMUSIC_LIVE_ALBUM is the album id for the live album page.
set -euo pipefail
. "$(dirname "$0")/env.sh"
W="${OPENMUSIC_VM:-${OPENMUSIC_WIN_VM:-$HOME/vms/medley-win/win.sh}}"
export OPENMUSIC_VM_SLOT="${OPENMUSIC_VM_SLOT:-council-win}"
SLOT="$OPENMUSIC_VM_SLOT"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:?out dir}"; shift
BUILD=1; ONLY=""
while (($#)); do
  case "$1" in
    --no-build) BUILD=0 ;;
    --only) ONLY="$2"; shift ;;
  esac
  shift
done
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
LIVE_ALBUM="${OPENMUSIC_LIVE_ALBUM:-MPREb_7ltM34kr0mH}"
TMP="$(mktemp -d)"
trap 'rm -rf "${TMP:?}"' EXIT

SELFTEST_TMP="$TMP"
source "$ROOT/scripts/windows-selftest.sh"
shoot() { snap "$OUT/$1.png" "${2:-1.5}" "${3:-main}"; }

reset_view() { st "pane off"; st "nowplaying off"; st "close-devices"; st "close-dialog"; }

if ((BUILD)); then
  echo "build"
  "$ROOT/scripts/windows-vm.sh" build Debug
fi

if [[ "$ONLY" == sample ]]; then
  for theme in light dark; do
    echo "sample $theme"
    launch "--demo --dataset sample --no-restore --play --position 72 --size 1440x900 --theme $theme"
    st "place 20 20"
    shoot "$theme-sample-home" 2.5
    st "screen album"; shoot "$theme-sample-album" 2
    st "pane lyrics"; shoot "$theme-sample-lyrics" 2; st "pane off"
    st quit
  done
fi

if [[ -z "$ONLY" || "$ONLY" == demo ]]; then
  for theme in light dark; do
    echo "demo $theme"
    launch "--demo --demo-sync --no-restore --play --position 83 --size 1440x900 --theme $theme"
    st "place 20 20"
    shoot "$theme-home" 2.5
    st "scroll 900"; shoot "$theme-home-scrolled"; st "scroll top"
    st "screen new"; shoot "$theme-new" 2
    st "screen radio"; shoot "$theme-radio" 2
    st "screen search"; shoot "$theme-search" 2
    st "suggest oliv"; shoot "$theme-search-suggestions" 2; st "close-suggestions"
    st "screen album"; shoot "$theme-album" 2
    st "menu track"; shoot "$theme-menu" 1.5; st "close-menu"
    st "pane lyrics"; shoot "$theme-lyrics-pane" 2
    st "pane queue"; shoot "$theme-up-next" 2; st "pane off"
    st "screen artist"; shoot "$theme-artist" 2
    st "screen playlist"; shoot "$theme-playlist" 2
    st "screen songs"; shoot "$theme-songs" 2
    st "screen albums"; shoot "$theme-library-albums" 2
    st "screen album"; st "devices"; shoot "$theme-devices" 2; st "close-devices"
    st "nowplaying"; shoot "$theme-nowplaying" 2.5; st "nowplaying off"
    st "screen settings"; shoot "$theme-settings" 2
    st "onboarding"; shoot "$theme-welcome" 2
    st "onboarding services"; shoot "$theme-welcome-services" 2
    st "onboarding devices"; shoot "$theme-welcome-devices" 2
    st "click OnboardingPrimary"; st "screen home"
    st "mini"; shoot "$theme-mini" 2 mini; st "mini off"
    st quit
  done
fi

if [[ -z "$ONLY" || "$ONLY" == narrow ]]; then
  echo "narrow"
  launch "--demo --no-restore --play --position 83 --size 1024x700 --theme light"
  st "place 20 20"
  shoot "light-narrow-home" 2
  st "screen album"; st "pane lyrics"; shoot "light-narrow-album-lyrics" 2
  st quit
fi

if [[ "$ONLY" == onboarding ]]; then
  export OPENMUSIC_UIA_PUSHED=0
  ui() { "$ROOT/scripts/windows-vm.sh" uia "$@" >/dev/null || { echo "  uia failed: $*" >&2; SELFTEST_FAILURES=$((SELFTEST_FAILURES + 1)); }; export OPENMUSIC_UIA_PUSHED=1; }
  # A fresh install for every pass: the VM's own app data waits in Songless.keep and comes back at the end.
  "$W" kill Songless >/dev/null
  "$W" ps '$d="$env:LOCALAPPDATA\Songless"; if ((Test-Path $d) -and -not (Test-Path "$d.keep")) { Rename-Item $d "Songless.keep" }; exit 0' >/dev/null
  fresh_install() {
    "$W" kill Songless >/dev/null
    "$W" ps '$d="$env:LOCALAPPDATA\Songless"; Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue; exit 0' >/dev/null
  }
  # expect <text> <check>: the run's last "selftest: onboarding" line (onboarding-state) must contain <text>.
  expect() {
    local line
    st "onboarding-state"
    line="$(runlog "selftest: onboarding" | tail -1)"
    if [[ "$line" == *"$1"* ]]; then echo "  PASS $2"; else
      echo "  FAIL $2 (wanted \"$1\", got \"${line##*selftest: }\")" >&2
      SELFTEST_FAILURES=$((SELFTEST_FAILURES + 1))
    fi
  }
  # One pass: <theme> <WxH> <prefix>
  onboarding_pass() {
    local theme="$1" size="$2" p="$3"
    fresh_install
    SETTLE_LAUNCH=5 launch "--size $size --theme $theme"
    expect "onboarding showing, welcomeDone False, step Welcome, pending True" "$p: a fresh install opens on Welcome"
    st "place 20 20"
    shoot "$p-1-welcome" 1.5
    ui click OnboardingPrimary; shoot "$p-2-music" 1.5
    # The footer's "Use without an account" goes straight on to Your iPhone.
    ui click OnboardingPrimary; shoot "$p-3-devices" 1.5
    ui click OnboardingPrimary; shoot "$p-4-home" 3
    expect "onboarding hidden, welcomeDone True, step -, pending False" "$p: Not Now finishes the setup"
    st quit
  }
  # OPENMUSIC_ONBOARDING_PASSES picks passes (default all three: light dark narrow).
  for pass in ${OPENMUSIC_ONBOARDING_PASSES:-light dark narrow}; do
    echo "onboarding $pass"
    case "$pass" in
      light) onboarding_pass light 1440x900 light ;;
      dark) onboarding_pass dark 1440x900 dark ;;
      narrow) onboarding_pass light 1024x700 narrow ;;
    esac
  done
  # Relaunch: the first run doesn't come back (the pass above finished it).
  launch "--size 1440x900 --theme light"
  expect "onboarding hidden, welcomeDone True" "a relaunch after finishing doesn't show the setup"
  st quit
  # Closed during the setup: the next launch isn't a new install any more, but the setup comes back.
  echo "onboarding closed midway"
  fresh_install
  SETTLE_LAUNCH=5 launch "--size 1440x900 --theme light"
  ui click OnboardingPrimary
  expect "step Services, pending True" "the setup is on Your music before closing"
  st quit
  SETTLE_LAUNCH=5 launch "--size 1440x900 --theme light"
  expect "onboarding showing, welcomeDone False, step Welcome, pending True" "a relaunch after closing midway shows the setup again"
  st quit
  fresh_install
  "$W" ps '$d="$env:LOCALAPPDATA\Songless"; if (Test-Path "$d.keep") { Rename-Item "$d.keep" "Songless" }; exit 0' >/dev/null
fi

if [[ -z "$ONLY" || "$ONLY" == live ]]; then
  for theme in light dark; do
    echo "live $theme"
    SETTLE_LAUNCH=10 launch "--size 1440x900 --theme $theme"
    st "place 20 20"
    shoot "$theme-live-home" 2
    st "suggest daft p"; shoot "$theme-live-search-suggestions" 3; st "close-suggestions"
    st "screen search:daft punk"; shoot "$theme-live-search" 4
    st "screen album:$LIVE_ALBUM"; shoot "$theme-live-album" 4
    st "devices"; shoot "$theme-live-devices" 3
    st "close-devices"
    st "screen settings"; shoot "$theme-live-settings" 3
    st "youtube-signin"; shoot "$theme-live-youtube-signin" 6 youtube; st "close-youtube-signin"
    st quit
  done
fi
"$W" kill Songless >/dev/null
echo "$OUT"
if ((SELFTEST_FAILURES > 0)); then echo "$SELFTEST_FAILURES self-test step(s) failed or timed out: check the shots" >&2; exit 1; fi
