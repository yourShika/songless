#!/usr/bin/env python3
"""Songless versions: x.xx.xx = major . features . fixes, one line for each app (iPhone, Windows, Android).

Every change to an app counts: a new feature or function raises the middle number and sets the fixes back to 00, a
fix raises the last number. docs/versions.json keeps every version (backfilled from the git history on 2026-12-11);
CHANGELOG.md is written from it. The apps carry the current version: iOS/project.yml (MARKETING_VERSION, and
CURRENT_PROJECT_VERSION counts up with it), windows/Directory.Build.props and android/Directory.Build.props (Version).

The Windows MSI can't carry x.xx.xx as it is: Windows Installer's ProductVersion allows at most 255.255.65535, and the
feature number keeps rising. windows/scripts/build-msi.ps1 maps it, in the same order and above the MSIs made before
(1.1.0, 1.2.0, 1.35.0): major . (100 + features // 100) . ((features % 100) * 100 + fixes), so 1.35.00 -> 1.100.3500,
1.35.01 -> 1.100.3501, 1.135.07 -> 1.101.3507. The MSI's file name keeps x.xx.xx (Songless-1.35.00-x64.msi); the
updater reads that. Release tags: ios-v<version>, windows-v<version> and android-v<version> (docs/maintainers.md#releasing).

  python -I scripts/version.py show
  python -I scripts/version.py bump ios|windows|android|both feature|fix "What changed, in one line"
  python -I scripts/version.py major ios|windows|android "What makes it a new major version"
  python -I scripts/version.py render
"""
import datetime
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
DATA = ROOT / "docs" / "versions.json"
CHANGELOG = ROOT / "CHANGELOG.md"
PROJECT = ROOT / "iOS" / "project.yml"
PROPS = {"windows": ROOT / "windows" / "Directory.Build.props", "android": ROOT / "android" / "Directory.Build.props"}
NAMES = {"ios": "Songless for iPhone", "windows": "Songless for Windows", "android": "Songless for Android"}


def load():
    return json.loads(DATA.read_text(encoding="utf-8"))


def save(entries):
    DATA.write_text(json.dumps(entries, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")


def current(entries, app):
    found = [e for e in entries if e["app"] == app]
    return found[-1]["version"] if found else "0.00.00"


def parts(version):
    return [int(x) for x in version.split(".")]


def text(major, minor, fix):
    return f"{major}.{minor:02}.{fix:02}"


def apply(entries):
    """Writes the current versions into the apps' projects."""
    ios = current(entries, "ios")
    project = PROJECT.read_text(encoding="utf-8")
    old = re.search(r'MARKETING_VERSION: "([^"]*)"', project).group(1)
    if old != ios:
        project = re.sub(r'MARKETING_VERSION: "[^"]*"', f'MARKETING_VERSION: "{ios}"', project, count=1)
        project = re.sub(r'CURRENT_PROJECT_VERSION: "(\d+)"', lambda m: f'CURRENT_PROJECT_VERSION: "{int(m.group(1)) + 1}"', project, count=1)
        PROJECT.write_text(project, encoding="utf-8", newline="\n")
    for app, path in PROPS.items():
        props = path.read_text(encoding="utf-8")
        props = re.sub(r"<Version>[^<]*</Version>", f"<Version>{current(entries, app)}</Version>", props, count=1)
        path.write_bytes(props.encode("utf-8"))


def render(entries):
    lines = ["# Changelog", "",
             "Versions are `x.xx.xx`: major . features . fixes. A new feature or function raises the middle number and",
             "sets the fixes back to 00; a fix raises the last one. Each app counts on its own.",
             "Versions before 2026-12-11 were filled in from the git history; \"released as\" gives the number a release",
             "had under the old numbering. Written by `scripts/version.py` from `docs/versions.json`.", ""]
    for app in NAMES:
        lines += [f"## {NAMES[app]}", ""]
        for e in reversed([e for e in entries if e["app"] == app]):
            kind = {"feature": "New", "fix": "Fix", "release": "Release", "major": "Major"}[e["kind"]]
            released = f" — released as {e['released']}" if e.get("released") else ""
            commit = f" ({e['commit']})" if e.get("commit") else ""
            lines.append(f"- **{e['version']}** · {e['date']} · {kind}{released}: {e['text']}{commit}")
        lines.append("")
    CHANGELOG.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def main(args):
    entries = load()
    if not args or args[0] == "show":
        for app in NAMES:
            print(f"{NAMES[app]}: {current(entries, app)}")
        return
    command = args[0]
    today = datetime.date.today().isoformat()
    if command == "bump":
        apps = ["ios", "windows"] if args[1] == "both" else [args[1]]
        kind, what = args[2], args[3]
        assert kind in ("feature", "fix"), kind
        for app in apps:
            assert app in NAMES, app
            major, minor, fix = parts(current(entries, app))
            version = text(major, minor + 1, 0) if kind == "feature" else text(major, minor, fix + 1)
            entries.append(dict(app=app, version=version, date=today, kind=kind, commit="", text=what))
            print(f"{NAMES[app]}: {version}")
    elif command == "major":
        app, what = args[1], args[2]
        major, _, _ = parts(current(entries, app))
        version = text(major + 1, 0, 0)
        entries.append(dict(app=app, version=version, date=today, kind="major", commit="", text=what))
        print(f"{NAMES[app]}: {version}")
    elif command != "render":
        sys.exit(__doc__)
    save(entries)
    apply(entries)
    render(entries)


if __name__ == "__main__":
    main(sys.argv[1:])
