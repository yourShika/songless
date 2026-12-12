#!/usr/bin/env python3
"""Checks the iPhone app's translations (iOS/OpenMusic/{en,de,pl}.lproj).

Reports, and exits 1 on any:
  - keys in en missing from de or pl, and keys in de or pl that en doesn't have,
  - format specifiers (%@, %lld, %lf, ...) that differ between en and a translation,
  - keys used in code with String(localized: "…") or LocalizedStringResource("…") that en lacks,
  - literal UI strings in SwiftUI calls (Text("…"), Button("…"), .navigationTitle("…"), ...) that en lacks
    (best effort, by regex). Brand names and strings without letters are left out.

Usage: scripts/check-strings.py [--also EXTRA.strings ...] [--scan FILE_OR_DIR ...] [--list]
  --also   more English .strings to count as present (work in progress, before it's merged)
  --scan   only scan these Swift files or folders for code keys (default: the app and the packages)
  --list   print every UI string found in code with its key, not only the missing ones
"""
import argparse
import pathlib
import plistlib
import re
import sys

sys.stdout.reconfigure(encoding="utf-8")

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "iOS" / "OpenMusic"
LANGS = ["en", "de", "pl"]
CODE_DIRS = [APP] + [ROOT / "Sources" / t for t in
                     ["OpenMusicCore", "SonglessLogic", "YouTubeMusicKit", "SpotifyKit", "SoundCloudKit"]]
# Debug-only drivers and self-tests: nothing in them reaches a listener.
SKIP_FILES = {"SnapshotDriver.swift", "PerfSelfTest.swift"}
# Shown as they are in every language.
NOT_TRANSLATED = {"Songless", "OpenMusic", "YouTube Music", "YouTube", "Spotify", "SoundCloud", "LRCLIB", "Google",
                  "Canvas", "OK"}

# SwiftUI calls whose first string literal argument is a LocalizedStringKey.
UI_CALL = re.compile(
    r'(?<![\w.])(?:Text|Button|Label|Toggle|Picker|Section|LabeledContent|ContentUnavailableView|Tab|Link|Menu|'
    r'TextField|SecureField|Slider|Stepper|DatePicker|ShareLink|ProgressView|Gauge|ControlGroup|'
    r'\.navigationTitle|\.accessibilityLabel|\.accessibilityHint|\.accessibilityValue|\.help|\.alert|'
    r'\.confirmationDialog)\s*\(\s*(?=")'
    # The app's own views that take a LocalizedStringKey.
    r'|(?<![\w.])(?:(?:SettingsTile|PrimaryButton|SecondaryButton|MixNameSheet|TileUnavailableView)\s*\(\s*title:|DoneLabel\s*\(\s*text:|'
    r'(?:WarningText|Notice|ProviderSettingsHeader)\s*\(\s*(?:text:)?|prompt:)\s*(?=")'
    # The songless:// links' descriptions and the help page's recipes.
    r'|(?<![\w.])(?:what:|steps:|symbol:\s*"[^"]*",\s*title:)\s*(?=")')
CODE_KEY = re.compile(r'(?:String\s*\(\s*localized:\s*|LocalizedStringResource\s*\(\s*|LocalizedStringKey\s*\(\s*)(?=")')
SPEC = re.compile(r'%(?:(\d+)\$)?(@|lld|llu|ld|lu|lf|d|u|f|i|ll?x|%)')


def unescape_strings(s):
    out, i = [], 0
    while i < len(s):
        c = s[i]
        if c == "\\" and i + 1 < len(s):
            n = s[i + 1]
            out.append({"n": "\n", "t": "\t", '"': '"', "\\": "\\", "r": "\r"}.get(n, n))
            i += 2
        else:
            out.append(c)
            i += 1
    return "".join(out)


def parse_strings(path):
    """Returns ({key: value}, [problems]) for a .strings file."""
    text = path.read_text(encoding="utf-8")
    entries, problems = {}, []
    token = re.compile(r'\s*(?:/\*.*?\*/|//[^\n]*)|\s*"((?:[^"\\]|\\.)*)"\s*=\s*"((?:[^"\\]|\\.)*)"\s*;', re.S)
    pos = 0
    while pos < len(text):
        if text[pos:].strip() == "":
            break
        m = token.match(text, pos)
        if not m:
            line = text.count("\n", 0, pos) + 1
            problems.append(f"{path.relative_to(ROOT)}:{line}: can't parse: {text[pos:pos + 60].strip()!r}")
            break
        if m.group(1) is not None:
            key, value = unescape_strings(m.group(1)), unescape_strings(m.group(2))
            if key in entries:
                problems.append(f"{path.relative_to(ROOT)}: duplicate key {key!r}")
            entries[key] = value
        pos = m.end()
    return entries, problems


def specs(s):
    found = []
    for i, m in enumerate(m for m in SPEC.finditer(s) if m.group(2) != "%"):
        kind = {"ld": "lld", "d": "lld", "i": "lld", "lu": "llu", "u": "llu", "f": "lf"}.get(m.group(2), m.group(2))
        found.append((int(m.group(1)) if m.group(1) else i + 1, kind))
    return sorted(found)


def swift_literal(src, start):
    """Reads the Swift string literal at src[start] == '"'. Returns (parts, end) where parts alternates text and
    interpolation source, or (None, end) for a multi-line or raw literal."""
    if src.startswith('"""', start):
        return None, start + 3
    i, text, parts = start + 1, [], []
    while i < len(src):
        c = src[i]
        if c == '"':
            parts.append("".join(text))
            return parts, i + 1
        if c == "\n":
            return None, i
        if c == "\\":
            n = src[i + 1]
            if n == "(":
                depth, j, in_str = 1, i + 2, False
                while j < len(src) and depth:
                    ch = src[j]
                    if in_str:
                        if ch == "\\":
                            j += 1
                        elif ch == '"':
                            in_str = False
                    elif ch == '"':
                        in_str = True
                    elif ch == "(":
                        depth += 1
                    elif ch == ")":
                        depth -= 1
                    j += 1
                parts.append("".join(text))
                parts.append(src[i + 2:j - 1])
                text = []
                i = j
                continue
            text.append({"n": "\n", "t": "\t", '"': '"', "\\": "\\", "0": "\0", "r": "\r"}.get(n, n))
            i += 2
            continue
        text.append(c)
        i += 1
    return None, i


def key_pattern(parts):
    """A regex matching the .strings key for a literal: each interpolation becomes any format specifier."""
    rx = []
    for n, part in enumerate(parts):
        rx.append(re.escape(part) if n % 2 == 0 else r'%(?:\d+\$)?(?:@|lld|llu|ld|lu|lf|d|u|f|i)')
    return re.compile("^" + "".join(rx) + "$")


def shown(parts):
    return "".join(p if n % 2 == 0 else "\\(" + p + ")" for n, p in enumerate(parts))


def swift_files(paths):
    for p in paths:
        p = pathlib.Path(p).resolve()
        if p.is_dir():
            yield from sorted(f for f in p.rglob("*.swift") if f.name not in SKIP_FILES and "Mock" not in f.parts)
        elif p.suffix == ".swift":
            yield p


def ios_only(src):
    """Blanks out what the iPhone app never shows: macOS-only and Debug-only branches (#if os(macOS), #if DEBUG,
    the #else of #if os(iOS)). Line numbers stay."""
    out, stack = [], []  # stack of (active_if, active_else, in_else)
    for line in src.split("\n"):
        d = line.strip()
        if d.startswith("#if "):
            cond = d[4:]
            hide = "os(macOS)" in cond or cond == "DEBUG"
            show_only = "os(iOS)" in cond or "canImport(UIKit)" in cond
            stack.append([not hide, not show_only, False])
            out.append("")
            continue
        if d.startswith("#else") or d.startswith("#elseif"):
            if stack:
                stack[-1][2] = True
            out.append("")
            continue
        if d.startswith("#endif"):
            if stack:
                stack.pop()
            out.append("")
            continue
        active = all((a_else if in_else else a_if) for a_if, a_else, in_else in stack)
        out.append(line if active else "")
    return "\n".join(out)


def code_strings(path):
    src = ios_only(path.read_text(encoding="utf-8"))
    # Drop comments roughly (whole-line // comments and doc comments), keeping line numbers.
    src = re.sub(r'(?m)^(\s*)//.*$', lambda m: m.group(1), src)
    for regex, kind in ((UI_CALL, "ui"), (CODE_KEY, "code")):
        for m in regex.finditer(src):
            parts, _ = swift_literal(src, m.end())
            if parts is None:
                continue
            line = src.count("\n", 0, m.start()) + 1
            yield kind, line, parts


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--also", action="append", default=[])
    ap.add_argument("--scan", action="append", default=[])
    ap.add_argument("--list", action="store_true")
    args = ap.parse_args()

    problems, tables = [], {}
    for lang in LANGS:
        path = APP / f"{lang}.lproj" / "Localizable.strings"
        if not path.exists():
            problems.append(f"missing {path.relative_to(ROOT)}")
            tables[lang] = {}
            continue
        tables[lang], p = parse_strings(path)
        problems += p
        sd = path.with_suffix(".stringsdict")
        if sd.exists():
            with open(sd, "rb") as fh:
                for key in plistlib.load(fh):
                    tables[lang].setdefault(key, key)
    en = tables["en"]
    for lang in LANGS[1:]:
        for key in en:
            if key not in tables[lang]:
                problems.append(f"{lang}: missing {key!r}")
            elif specs(tables[lang][key]) != specs(key) and specs(tables[lang][key]) != specs(en[key]):
                problems.append(f"{lang}: format specifiers differ in {key!r}: {tables[lang][key]!r}")
        for key in tables[lang]:
            if key not in en:
                problems.append(f"{lang}: key not in en {key!r}")
    for key, value in en.items():
        if specs(value) != specs(key):
            problems.append(f"en: format specifiers differ in {key!r}: {value!r}")

    known = dict(en)
    for extra in args.also:
        known.update(parse_strings(pathlib.Path(extra))[0])
    exact = set(known)
    with_specs = [k for k in known if "%" in k]

    found = missing = 0
    for f in swift_files(args.scan or CODE_DIRS):
        for kind, line, parts in code_strings(f):
            text = "".join(parts[0::2])
            if kind == "ui" and (not re.search(r"[A-Za-z]", text) or text in NOT_TRANSLATED):
                continue
            found += 1
            plain = len(parts) == 1
            ok = parts[0] in exact if plain else any(key_pattern(parts).match(k) for k in with_specs)
            where = f"{f.relative_to(ROOT).as_posix()}:{line}"
            if args.list:
                print(f"{'  ' if ok else '! '}{where}: {shown(parts)}")
            if not ok:
                missing += 1
                problems.append(f"no key in en: {where}: {shown(parts)!r}")

    for p in problems:
        print(p)
    counts = ", ".join(f"{lang} {len(tables[lang])}" for lang in LANGS)
    print(f"\n{counts} keys; {found} strings in code, {missing} without a key; {len(problems)} problems")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
