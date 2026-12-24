#!/usr/bin/env python3
"""Checks the iPhone app's translations (iOS/OpenMusic/{en,de,pl}.lproj).

Reports, and exits 1 on any:
  - keys in en missing from de or pl, and keys in de or pl that en doesn't have,
  - format specifiers (%@, %lld, %lf, ...) that differ between en and a translation,
  - keys used in code with String(localized: "…") or LocalizedStringResource("…") that en lacks,
  - literal UI strings in SwiftUI calls (Text("…"), Button("…"), .navigationTitle("…"), ...) that en lacks
    (best effort, by regex). Brand names and strings without letters are left out,
  - texts with a count (Localizable.stringsdict, which both apps read) whose forms are missing, cut short or differ from
    their key, and counts in front of a word that aren't in there,
  - texts that no app's source code has (stringsources.py), here and in scripts/windows-strings-extra.json, and
    Windows-only translations that repeat the iPhone's,
  - words the word list (scripts/words.json) has another word for, in both apps' texts.

Usage: scripts/check-strings.py [--also EXTRA.strings ...] [--scan FILE_OR_DIR ...] [--list]
  --also   more English .strings to count as present (work in progress, before it's merged)
  --scan   only scan these Swift files or folders for code keys (default: the app and the packages)
  --list   print every UI string found in code with its key, not only the missing ones
"""
import argparse
import json
import pathlib
import plistlib
import re
import sys

sys.dont_write_bytecode = True
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import stringsources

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

# The plural forms each language has for whole numbers (CLDR); "other" is also what a fraction takes.
FORMS = {"en": {"one", "other"}, "de": {"one", "other"}, "pl": {"one", "few", "many", "other"}}
VARIABLE = re.compile(r'%(?:(\d+)\$)?#@(\w+)@')
# What the texts count. A word with a number in front of it ({0} or %lld) needs forms, also when no text has any yet.
COUNTED = set("""songs plays playlists albums artists minutes hours days weeks months years seconds beats times devices guests
people results wishes votes tracks files folders copies lines entries backups transitions services versions stations
accounts matches downloads""".split())
# Keys no source has that stay all the same: key -> why.
UNUSED_BUT_KEPT = {}
# Texts that came before their pages: every key under this heading of Localizable.strings and every count under it in
# Localizable.stringsdict, and these Windows-only ones. The apps start to use them one after the other, so used or not,
# nothing is said about them. Empty both when Your Files is in all three apps, and what no source has shows up again.
NOT_USED_YET = "Your Files"
WINDOWS_NOT_USED_YET = {"Drop music files or folders here"}
# A number in front of a word that is the same for every number it can have, or that has a text of its own for 1 (and
# no word after the number in Polish). Keys as in Localizable.strings: key -> why it needs no forms.
COUNT_WITHOUT_FORMS = {
    "%lld songs matched": "1 has its own text",
    "%lld songs you picked are from other services. A %@ playlist can't hold them, so they're left out; a Songless Playlist can mix services.": "1 has its own text",
    "%lld songs couldn't be downloaded": "1 has its own text",
    "%lld songs in the file can't be used and are left out.": "1 has its own text",
    "%lld playlists in the file can't be read and are left out.": "1 has its own text",
    "Added %lld of %lld songs to %@. %@": "only when some, not all, went in: always 2 or more",
    "Removed %lld copies from %@": "only for 2 or more",
    "%lld transitions of its own": "1 has its own text",
    "%lld songs you heard to the end. Keep them?": "1 has its own text",
    "%lld songs are smart downloads and may be removed again": "1 has its own text",
    "played at least %@ times": "1 has its own text",
    "played at least %@ times in the last %@": "1 has its own text",
    "played fewer than %@ times": "1 has its own text",
    "played fewer than %@ times in the last %@": "1 has its own text",
    "[span] %@ days": "1 day is 24 hours",
    "%lld hours": "never 1",
    "Up to %lld lines.": "never 1",
    "Once a week, when you open or leave Songless. The folder keeps the last %lld backups of this iPhone, older ones are deleted.": "always the same number",
    "Once a week, while Songless is open. The folder keeps the last %@ backups of this PC, older ones are deleted.": "always the same number",
    "That's %@ days of music.": "a fraction, 1.5 days",
    "%lld minutes more than the week before": "only said from 2 minutes, and the translations say min",
    "%lld minutes less than the week before": "only said from 2 minutes, and the translations say min",
    "%lld minutes more than the month before": "only said from 2 minutes, and the translations say min",
    "%lld minutes less than the month before": "only said from 2 minutes, and the translations say min",
    "Only %lld of %lld songs could be loaded.": "of a whole, never 1 of it",
    "Only %@ of %@ songs loaded": "of a whole, never 1 of it",
    "Only %@ songs can go in a %@ playlist.": "a service's name",
    "%@ plays Spotify through Spotify Connect: it needs Premium and Spotify open on a device, such as this iPhone or a speaker.": "the app's name",
    "%1$@ wishes for “%2$@”": "a guest's name",
    "%@ followers": "a shortened number (1.2K)",
    "%@ subscribers": "a shortened number (1.2K)",
    "%@ monthly listeners": "a shortened number (1.2K)",
}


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


def plural_problems(dicts, strings):
    """What is wrong with the stringsdict files ({language: {key: entry}})."""
    for lang in LANGS:
        for key in dicts["en"].keys() - dicts[lang].keys():
            yield f"{lang}: missing in Localizable.stringsdict {key!r}"
        for key in dicts[lang].keys() - dicts["en"].keys():
            yield f"{lang}: in Localizable.stringsdict, but not in en {key!r}"
        for key in dicts[lang].keys() & strings[lang].keys():
            yield f"{lang}: both in Localizable.strings and Localizable.stringsdict {key!r}"
        for key, entry in dicts[lang].items():
            where, whole = f"{lang}: {key!r}", entry.get("NSStringLocalizedFormatKey", "")
            variables = list(VARIABLE.finditer(whole))
            if not variables:
                yield f"{where}: no count in NSStringLocalizedFormatKey"
            expected = dict(specs(key))
            at, said = 0, set()
            for m in variables:
                at = int(m.group(1)) if m.group(1) else at + 1
                forms = {k: v for k, v in entry.get(m.group(2), {}).items() if not k.startswith("NSString")}
                if set(forms) != FORMS[lang]:
                    yield f"{where}: {m.group(2)} has the forms {sorted(forms)}, not {sorted(FORMS[lang])}"
                    continue
                if entry[m.group(2)].get("NSStringFormatValueTypeKey") != "lld" or entry[m.group(2)].get("NSStringFormatSpecTypeKey") != "NSStringPluralRuleType":
                    yield f"{where}: {m.group(2)} is no plural of an lld"
                if lang == "pl" and forms["one"] == forms["many"] and re.search(r"lld [^\W\d_]{2,}", forms["one"]):
                    yield f"{where}: {m.group(2)} has the same word for 1 and for 5: {forms['one']!r}"
                for form, text in forms.items():
                    # What the whole text asks for with this form: the key's placeholders, in their places.
                    inner = [(int(n) if n else None, kind) for n, kind in SPEC.findall(text) if kind != "%"]
                    said |= {(n or at + i, kind) for i, (n, kind) in enumerate(inner) if form == "other"}
                    # "one" is exactly 1 in all three languages, so it may say "once".
                    if form != "one" and not any(n in (None, at) and kind == "lld" for n, kind in inner) and not key.startswith("[label] "):
                        yield f"{where}: {m.group(2)} says no number for {form}"
                    for i, (n, kind) in enumerate(inner):
                        if expected.get(n or at + i) != kind:
                            yield f"{where}: {form} of {m.group(2)} has a placeholder the key doesn't: {text!r}"
            said |= set(specs(VARIABLE.sub(lambda m: f"%{m.group(1)}$lld" if m.group(1) else "%lld", whole)))
            if said != set(specs(key)):
                yield f"{where}: the placeholders differ from the key's: {whole!r}"
            if lang == "en":
                text = VARIABLE.sub(lambda m: entry.get(m.group(2), {}).get("other", ""), whole)
                said = key.replace("[label] %lld ", "") if key.startswith("[label] ") else key
                if re.sub(r"%\d\$", "%", text) != re.sub(r"%\d\$", "%", said):
                    yield f"{where}: the other form says something else: {text!r}"


def printf(text):
    """A Windows text's {0} as %@, as the lists in this file write it."""
    return re.sub(r"\{\d\}", "%@", text)


def count_problems(keys, plurals):
    """Keys with a number in front of a word that have no forms."""
    words = COUNTED | {m.group(1) for key in plurals for m in re.finditer(r"%lld (?:[a-z]+ )??([a-z]+s)\b", key)}
    for key in keys:
        text = printf(key)
        if key in plurals or text in COUNT_WITHOUT_FORMS:
            continue
        counts = re.findall(r"%(?:\d\$)?(lld|@) (?!is |of |on )(?:[a-z]+ )??([a-z]+s|people)\b", text)
        if any(kind == "lld" and word not in ("ms", "kbps", "this") or word in words for kind, word in counts):
            yield f"a count without its forms: {key!r} (Localizable.stringsdict, or COUNT_WITHOUT_FORMS in check-strings.py)"
    for key in COUNT_WITHOUT_FORMS:
        if key not in {printf(k) for k in keys} and key not in keys:
            yield f"check-strings.py: COUNT_WITHOUT_FORMS has a key that is gone: {key!r}"


def not_used_yet():
    if not NOT_USED_YET:
        return set()
    text = (APP / "en.lproj" / "Localizable.strings").read_text(encoding="utf-8")
    part = re.search(r"/\* " + re.escape(NOT_USED_YET) + r"\b[^*]*\*/(.*?)(?=/\*|\Z)", text, re.S)
    counts = (APP / "en.lproj" / "Localizable.stringsdict").read_text(encoding="utf-8").partition(f"<!-- {NOT_USED_YET} -->")[2].partition("<!--")[0]
    keys = re.findall(r'^"((?:[^"\\]|\\.)*)" = ', part.group(1), re.M) if part else []
    return {unescape_strings(k) for k in keys} | set(re.findall(r"^\t<key>(.*)</key>", counts, re.M))


def unused_problems(tables, extras):
    """Keys no source has, and Windows-only translations that aren't needed."""
    waiting = not_used_yet()
    iphone, windows = stringsources.literals()
    # (the Android app shows the iPhone's texts; one that only it has is in use too)
    used = iphone.keys() | windows.keys() | stringsources.android()
    for key in tables["en"]:
        if stringsources.shape(key) not in used:
            if key not in UNUSED_BUT_KEPT and key not in waiting:
                yield f"in no source: {key!r}"
        elif key in UNUSED_BUT_KEPT:
            yield f"check-strings.py: UNUSED_BUT_KEPT has a key that is used: {key!r}"
    for lang, table in extras.items():
        shapes = {stringsources.shape(k): v for k, v in tables[lang].items()}
        for key, value in table.items():
            if stringsources.shape(key) not in windows and key not in WINDOWS_NOT_USED_YET:
                yield f"windows-strings-extra.json, {lang}: in no Windows source: {key!r}"
            elif stringsources.shape(shapes.get(stringsources.shape(key), "")) == stringsources.shape(value):
                yield f"windows-strings-extra.json, {lang}: the iPhone already says this: {key!r}"


def word_problems(tables, dicts, extras):
    """Words that scripts/words.json has another word for."""
    rules = json.loads((ROOT / "scripts" / "words.json").read_text(encoding="utf-8"))
    for lang in LANGS:
        texts = [(key, value, "iPhone") for key, value in tables[lang].items() if key not in dicts[lang]]
        texts += [(key, form, "iPhone") for key, entry in dicts[lang].items() for part in entry.values() if isinstance(part, dict)
                  for name, form in part.items() if not name.startswith("NSString")]
        texts += [(printf(key), value, "Windows") for key, value in extras.get(lang, {}).items()]
        allowed = rules["allowed"][lang]
        hit = set()
        for key, value, app in texts:
            for rule in rules["words"][lang]:
                for pattern in rule["not"]:
                    if m := re.search(pattern, value, re.I):
                        hit.add(key)
                        if key not in allowed:
                            yield f"{lang} ({app}): {m.group()!r} in {value!r}, the word list says {rule['use']} ({key!r})"
            name = rules["pages"].get(key, {}).get(lang)
            if name and value != name:
                yield f"{lang} ({app}): {key!r} is called {name!r}, not {value!r}"
        for key in allowed.keys() - hit:
            yield f"words.json: {lang} allows a key that has no such word: {key!r}"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--also", action="append", default=[])
    ap.add_argument("--scan", action="append", default=[])
    ap.add_argument("--list", action="store_true")
    args = ap.parse_args()

    problems, tables, dicts = [], {}, {}
    for lang in LANGS:
        dicts[lang] = {}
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
                dicts[lang] = plistlib.load(fh)
    problems += plural_problems(dicts, tables)
    for lang in LANGS:
        for key in dicts["en"]:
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

    extras = json.loads((ROOT / "scripts" / "windows-strings-extra.json").read_text(encoding="utf-8"))
    problems += count_problems(list(dict.fromkeys([*en, *(k for table in extras.values() for k in table)])), dicts["en"])
    problems += unused_problems(tables, extras)
    problems += word_problems(tables, dicts, extras)

    for p in problems:
        print(p)
    counts = ", ".join(f"{lang} {len(tables[lang])}" for lang in LANGS)
    print(f"\n{counts} keys; {found} strings in code, {missing} without a key; {len(problems)} problems")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
