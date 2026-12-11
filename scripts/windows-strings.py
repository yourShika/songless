#!/usr/bin/env python3
"""Makes the Windows app's string resources from the iPhone app's Localizable.strings.

iOS/OpenMusic/{en,de,pl}.lproj/Localizable.strings -> windows/src/OpenMusic.App/Strings/{en-US,de-DE,pl-PL}/Resources.resw

iOS keys are the English text. Windows resource names can't be arbitrary text, so each string is named
"T_" + the FNV-1a (32 bit, hex) of its English text, with printf placeholders (%@, %lld, %1$@ ...) written as
{0}, {1} ... first. Services/Strings.cs computes the same name from the English text the code passes (Strings.T),
so a string the iPhone app already translates is translated on Windows too, and anything else stays English.
Extra Windows-only translations can go in scripts/windows-strings-extra.json: {"de": {"English": "Deutsch"}, ...}.

--check writes nothing and fails (exit 1) when a Resources.resw differs from what it would write (CI runs it).
"""
import json, re, sys
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent
IOS = ROOT / "iOS" / "OpenMusic"
OUT = ROOT / "windows" / "src" / "OpenMusic.App" / "Strings"
LANGS = {"en": "en-US", "de": "de-DE", "pl": "pl-PL"}

ENTRY = re.compile(r'^\s*"((?:[^"\\]|\\.)*)"\s*=\s*"((?:[^"\\]|\\.)*)"\s*;', re.M)
PLACEHOLDER = re.compile(r'%(?:(\d+)\$)?(?:@|l{0,2}d|ld|lld|f|\.\d+f|i|u|lu|llu)')


def unescape(s):
    return s.replace('\\"', '"').replace("\\n", "\n").replace("\\\\", "\\")


def dotnet(text):
    """printf placeholders to .NET's {0} {1} ... (positional ones keep their position)."""
    n = [0]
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


def read(lang):
    path = IOS / f"{lang}.lproj" / "Localizable.strings"
    text = path.read_text(encoding="utf-8")
    return {dotnet(unescape(k)): dotnet(unescape(v)) for k, v in ENTRY.findall(text)}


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
    stale = []
    extra_path = ROOT / "scripts" / "windows-strings-extra.json"
    extra = json.loads(extra_path.read_text(encoding="utf-8")) if extra_path.exists() else {}
    english = read("en")
    for lang, folder in LANGS.items():
        table = read(lang)
        table.update(extra.get(lang, {}))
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
    if check:
        if stale:
            print("out of date (run python -I scripts/windows-strings.py): " + ", ".join(stale))
            return 1
        print(f"{len(LANGS)} resource files up to date")
    return 0


if __name__ == "__main__":
    sys.exit(main())
