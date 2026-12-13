#!/usr/bin/env python3
"""Makes the Windows app's string resources from the iPhone app's Localizable.strings and Localizable.stringsdict.

iOS/OpenMusic/{en,de,pl}.lproj/Localizable.strings{,dict} -> windows/src/OpenMusic.App/Strings/{en-US,de-DE,pl-PL}/Resources.resw

iOS keys are the English text. Windows resource names can't be arbitrary text, so each string is named
"T_" + the FNV-1a (32 bit, hex) of its English text, with printf placeholders (%@, %lld, %1$@ ...) written as
{0}, {1} ... first. Services/Strings.cs computes the same name from the English text the code passes (Strings.T),
so a string the iPhone app already translates is translated on Windows too, and anything else stays English.
Extra Windows-only translations can go in scripts/windows-strings-extra.json: {"de": {"English": "Deutsch"}, ...}.

A text with a count (%lld songs) has its forms in Localizable.stringsdict, also when only Windows says it. They become
one text, "{0, plural, one {{0} song} other {{0} songs}}", that Strings.F fills in (OpenMusic.Core/Support/Plurals.cs).

--check writes nothing and fails (exit 1) when a Resources.resw differs from what it would write (CI runs it). With and
without it, a text the Windows app looks up (stringsources.py finds them in the C# and XAML files) that has no German
or Polish is reported, and so is a count that is passed as text, and the script fails.
"""
import json, plistlib, re, sys
from pathlib import Path
from xml.sax.saxutils import escape

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))
import stringsources

sys.stdout.reconfigure(encoding="utf-8")

ROOT = Path(__file__).resolve().parent.parent
IOS = ROOT / "iOS" / "OpenMusic"
OUT = ROOT / "windows" / "src" / "OpenMusic.App" / "Strings"
LANGS = {"en": "en-US", "de": "de-DE", "pl": "pl-PL"}

ENTRY = re.compile(r'^\s*"((?:[^"\\]|\\.)*)"\s*=\s*"((?:[^"\\]|\\.)*)"\s*;', re.M)
PLACEHOLDER = re.compile(r'%(?:(\d+)\$)?(?:@|l{0,2}d|ld|lld|f|\.\d+f|i|u|lu|llu)')
VARIABLE = re.compile(r'%(?:(\d+)\$)?(?:#@(\w+)@|@|l{0,2}d|ld|lld|f|\.\d+f|i|u|lu|llu)')
# Shown as they are in every language.
NAMES = {"Songless", "Spotify", "SoundCloud", "YouTube", "YouTube Music"}


def unescape(s):
    return s.replace('\\"', '"').replace("\\n", "\n").replace("\\\\", "\\")


def dotnet(text, first=0):
    """printf placeholders to .NET's {0} {1} ... (positional ones keep their position), counted from `first`."""
    n = [first]
    def sub(m):
        if m.group(1):
            return "{%d}" % (int(m.group(1)) - 1)
        i = n[0]; n[0] += 1
        return "{%d}" % i
    text = text.replace("%%", "\x00")
    text = PLACEHOLDER.sub(sub, text)
    return text.replace("\x00", "%")


def fnv(text):
    h = 0x811C9DC5
    for b in text.encode("utf-8"):
        h ^= b
        h = (h * 0x01000193) & 0xFFFFFFFF
    return "T_%08X" % h


def plural(entry):
    """A stringsdict entry as one text with its forms, as ICU writes them."""
    n = [0]
    def sub(m):
        at = int(m.group(1)) - 1 if m.group(1) else n[0]
        n[0] += not m.group(1)
        if not m.group(2):
            return "{%d}" % at
        forms = entry[m.group(2)]
        return "{%d, plural, %s}" % (at, " ".join(
            "%s {%s}" % (form, dotnet(forms[form], at)) for form in ("zero", "one", "two", "few", "many", "other") if form in forms))
    return VARIABLE.sub(sub, entry["NSStringLocalizedFormatKey"])


def read(lang):
    path = IOS / f"{lang}.lproj" / "Localizable.strings"
    text = path.read_text(encoding="utf-8")
    table = {dotnet(unescape(k)): dotnet(unescape(v)) for k, v in ENTRY.findall(text)}
    with open(path.with_suffix(".stringsdict"), "rb") as fh:
        table.update({dotnet(key): plural(entry) for key, entry in plistlib.load(fh).items()})
    return table


def untranslated(tables):
    """The problems with what the Windows app looks up: a text without German or Polish, a count's text without its number."""
    texts, calls, problems = stringsources.windows_texts()
    for text, (where, method) in texts.items():
        for lang in ("de", "pl"):
            if text not in tables[lang] and text not in NAMES:
                problems.append(f"{lang}: no translation of {text!r} ({where})")
        if method in ("T", "Get", "XAML") and ", plural, " in tables["en"].get(text, ""):
            problems.append(f"{where}: {text!r} has forms for its count, so it needs Strings.F")
    for where, said, given in calls:
        for text in said:
            for n in re.findall(r"\{(\d+), plural, ", tables["en"].get(text, "")):
                code = given[int(n)] if int(n) < len(given) else ""
                # A count that comes as text has no form (Plurals.Fill): "1 songs".
                if not code or re.search(r'"|\.ToString\(', re.sub(r"\bnew (?:\w+\.)*Counted\(.*", "", code, flags=re.S)):
                    problems.append(f"{where}: {text!r} needs the number itself for {{{n}}}, or Strings.Count(n), not {code or 'nothing'!r}")
    return problems


def resw(entries):
    rows = []
    for name, (english, value) in sorted(entries.items()):
        rows.append(f'  <data name="{name}" xml:space="preserve">\n    <value>{escape(value)}</value>\n    <comment>{escape(english)}</comment>\n  </data>')
    return ('<?xml version="1.0" encoding="utf-8"?>\n<root>\n'
            '  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>\n'
            '  <resheader name="version"><value>2.0</value></resheader>\n'
            '  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>\n'
            '  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>\n'
            + "\n".join(rows) + "\n</root>\n")


def main():
    check = "--check" in sys.argv[1:]
    stale, tables = [], {}
    extra_path = ROOT / "scripts" / "windows-strings-extra.json"
    extra = json.loads(extra_path.read_text(encoding="utf-8")) if extra_path.exists() else {}
    english = read("en")
    for lang, folder in LANGS.items():
        table = read(lang)
        table.update(extra.get(lang, {}))
        tables[lang] = table
        entries = {}
        for key in sorted(set(english) | set(extra.get(lang, {})) | set(table)):
            value = table.get(key) or (key if lang == "en" else None)
            if value is None:
                continue
            entries[fnv(key)] = (key, value)
        out = OUT / folder / "Resources.resw"
        text = resw(entries)
        if check:
            # Line endings aside: a Windows checkout has CRLF.
            current = out.read_text(encoding="utf-8").replace("\r\n", "\n") if out.exists() else None
            if current != text:
                stale.append(str(out.relative_to(ROOT)))
            continue
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(text, encoding="utf-8")
        print(f"{folder}: {len(entries)} strings")
    problems = untranslated(tables)
    for p in problems:
        print(p)
    if check:
        if stale:
            print("out of date (run python -I scripts/windows-strings.py): " + ", ".join(stale))
            return 1
        print(f"{len(LANGS)} resource files up to date; {len(problems)} problems with the texts in the code")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
