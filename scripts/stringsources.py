"""The text in both apps' source code, for check-strings.py and windows-strings.py.

literals()    every string literal of the iPhone app and its packages (Swift) and of the Windows app (C#, XAML), with
              placeholders as ANY. A key that equals one is in use, also when it reaches the lookup through a variable.
windows_texts()  the English texts the Windows app hands to its lookup: T("…"), F("…") and what Strings.Localize
              translates in XAML.
"""
import html
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parent.parent
SWIFT_DIRS = [ROOT / "iOS" / "OpenMusic"] + [ROOT / "Sources" / t for t in (
    "OpenMusicCore", "SonglessLogic", "SonglessHubKit", "YouTubeMusicKit", "SpotifyKit", "SoundCloudKit")]
WINDOWS_DIR = ROOT / "windows" / "src"
WINDOWS_APP = WINDOWS_DIR / "OpenMusic.App"
# The Windows app shows what its hub client and the shared protocol code say.
CSHARP_DIRS = [WINDOWS_DIR, ROOT / "hub" / "src"]
# Stands for a placeholder or an interpolation. Not a character any text has.
ANY = "\uffff"

PRINTF = re.compile(r"%(?:\d+\$)?(?:@|l{0,2}[dux]|lf|f|\.\d+f|i)")
DOTNET = re.compile(r"\{\d+(?::[^{}]*)?\}")
# App Intents write a parameter as ${name} in the key; in Swift it is an interpolation.
PARAMETER = re.compile(r"\$\{\w+\}")


def shape(text):
    """The text with its placeholders (%lld, %1$@, {0}) as ANY, so the iPhone's and Windows' spelling compare equal."""
    return DOTNET.sub(ANY, PARAMETER.sub(ANY, PRINTF.sub(ANY, text).replace("%%", "%")))


# One token of Swift or C#: a comment, a character or a string. Comments and strings are found together, so a "//" in an
# address is no comment and a quote in a comment no string.
COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/", re.S)


def skip_interpolation(src, at, close):
    """The index after the `close` that ends an interpolation whose body starts at `at`."""
    pair = {")": "(", "}": "{"}[close]
    depth = 1
    while at < len(src):
        c = src[at]
        if c == '"':
            _, _, at = read_string(src, at, swift=close == ")")
            continue
        if c == pair:
            depth += 1
        elif c == close:
            depth -= 1
            if not depth:
                return at + 1
        at += 1
    return at


ESCAPES = {"n": "\n", "t": "\t", "r": "\r", "0": "\0"}


def dedent(text):
    """The text of a multi-line literal: without the first line break, the last line and its indentation."""
    lines = text.split("\n")
    if len(lines) < 2:
        return text
    indent = len(lines[-1])
    return "\n".join(line[indent:] for line in lines[1:-1])


def read_string(src, at, swift):
    """Reads the literal whose first quote is at src[at]. Returns (text, inner texts, the index after it)."""
    before = at
    while before > 0 and src[before - 1] in ("#" if swift else "$@"):
        before -= 1
    prefix = src[before:at]
    hashes = len(prefix) if swift else 0
    quotes = len(re.match(r'"+', src[at:]).group())
    if quotes == 2 or (quotes > 3 and swift):
        return "", [], at + 2
    quotes = quotes if quotes >= 3 else 1
    raw = hashes > 0 if swift else quotes >= 3
    verbatim = "@" in prefix and not swift
    holes = prefix.count("$")
    end = '"' * quotes + "#" * hashes
    out, inner, i = [], [], at + quotes
    while i < len(src):
        c = src[i]
        if src.startswith(end, i):
            if verbatim and src.startswith('""', i):
                out.append('"')
                i += 2
                continue
            text = "".join(out)
            return dedent(text) if quotes >= 3 and "\n" in text else text, inner, i + len(end)
        if c == "\n" and quotes == 1 and not verbatim:
            return "", [], i  # not a string after all (a quote in a regex or character)
        if swift and c == "\\" and src.startswith("\\" + "#" * hashes, i):
            n = i + 1 + hashes
            if src[n:n + 1] == "(":
                stop = skip_interpolation(src, n + 1, ")")
                inner += strings(src[n + 1:stop - 1], True)
                out.append(ANY)
                i = stop
            elif src.startswith("u{", n):
                stop = src.index("}", n)
                out.append(chr(int(src[n + 2:stop], 16)))
                i = stop + 1
            elif src[n:n + 1] == "\n":
                i = n + 1 + len(re.match(r"[ \t]*", src[n + 1:]).group())
            else:
                out.append(ESCAPES.get(src[n], src[n]))
                i = n + 1
            continue
        if not swift and holes and c == "{":
            if not raw and src.startswith("{{", i):
                out.append("{")
                i += 2
                continue
            if not raw or src.startswith("{" * holes, i):
                stop = skip_interpolation(src, i + (holes if raw else 1), "}")
                inner += strings(src[i + 1:stop - 1], False)
                out.append(ANY)
                i = stop + (holes - 1 if raw else 0)
                continue
        if not swift and holes and not raw and src.startswith("}}", i):
            out.append("}")
            i += 2
            continue
        if not swift and c == "\\" and not raw and not verbatim:
            n = src[i + 1]
            if n in "ux":
                digits = re.match(r"[0-9A-Fa-f]{1,4}", src[i + 2:]).group()
                out.append(chr(int(digits, 16)))
                i += 2 + len(digits)
            else:
                out.append(ESCAPES.get(n, n))
                i += 2
            continue
        out.append(c)
        i += 1
    return "", [], i


def tokens(src, swift):
    """(start, text, texts inside its interpolations, end) of every literal outside comments."""
    i = 0
    while i < len(src):
        c = src[i]
        if c == "/" and (m := COMMENT.match(src, i)):
            i = m.end()
        elif c == "'" and not swift:
            i += 4 if src.startswith("'\\''", i) else len((re.compile(r"'(?:[^'\\\n]|\\[^\n]{1,5}?)'").match(src, i) or re.match(".", "x")).group())
        elif c == '"':
            text, inner, end = read_string(src, i, swift)
            yield i, text, inner, end
            i = max(end, i + 1)
        else:
            i += 1


def strings(src, swift):
    """Every literal of a source; one that is put together with + counts as its parts and as the whole."""
    found, whole, last = [], "", -1
    for start, text, inner, end in tokens(src, swift):
        found.append(text)
        found += inner
        if last >= 0 and re.fullmatch(r"\s*\+\s*[$@]*", src[last:start]):
            whole += text
            found.append(whole)
        else:
            whole = text
        last = end
    return found


def files(folder, suffix):
    return sorted(f for f in folder.rglob("*" + suffix) if not {"bin", "obj", "Mock"} & set(f.parts))


XAML_TEXT = re.compile(r'(?:\b(?:Text|Content|Header|PlaceholderText|Title|Message|ToolTipService\.ToolTip|AutomationProperties\.Name))\s*=\s*"([^"{][^"]*)"')


def xaml_texts(path):
    """(line, text) of the texts Strings.Localize finds in a XAML file."""
    src = re.sub(r"<!--.*?-->", lambda m: re.sub(r"[^\n]", " ", m.group()), path.read_text(encoding="utf-8"), flags=re.S)
    for m in XAML_TEXT.finditer(src):
        text = html.unescape(m.group(1))
        # An icon's glyph, a number or a symbol is no text.
        if re.search(r"[A-Za-z]{2}", text):
            yield src.count("\n", 0, m.start()) + 1, text


def literals():
    """({shape: an example place} for the iPhone app, the same for the Windows app)."""
    iphone, windows = {}, {}
    for folder in SWIFT_DIRS:
        for f in files(folder, ".swift"):
            for text in strings(f.read_text(encoding="utf-8").replace("\r\n", "\n"), True):
                iphone.setdefault(shape(text), f.relative_to(ROOT).as_posix())
    for folder in CSHARP_DIRS:
        for f in files(folder, ".cs"):
            for text in strings(f.read_text(encoding="utf-8-sig").replace("\r\n", "\n"), False):
                windows.setdefault(shape(text), f.relative_to(ROOT).as_posix())
    for f in files(WINDOWS_DIR, ".xaml"):
        for _, text in xaml_texts(f):
            windows.setdefault(shape(text), f.relative_to(ROOT).as_posix())
    return iphone, windows


def android():
    """The shapes of the Android app's literals: it reads the iPhone's Localizable.strings."""
    return {shape(text) for f in files(ROOT / "android" / "src" / "Songless.Mobile", ".cs")
            for text in strings(f.read_text(encoding="utf-8-sig").replace("\r\n", "\n"), False)}


# The Windows lookups (Services/Strings.cs): the name of the method and which argument is the English text.
LOOKUP = re.compile(r"(?<![\w.<])(?:(?:Services\.)?Strings\.)?(T|F)\(|\bStrings\.(Get|Format)\(")
TEXT_AT = {"T": 0, "F": 0, "Get": 1, "Format": 1}
# Lookups of a text that comes from elsewhere: file -> {the argument: a regex whose groups hold the texts' literals}. A
# lookup of a variable that isn't here is reported, so a new table of texts can't be forgotten. "" stands for texts that
# are collected anyway (a lookup's own code, XAML).
ELSEWHERE = {
    "Controls/RecapView.cs": {"keys[Variant % keys.Length]": r'\bPick\(([^)]*)\)'},
    "Pages/LibraryPage.Folders.cs": {"name": ("Pages/LibraryPage.xaml.cs", r'\bIconButton\([\w.]+, ("[^"]*")')},
    "Pages/LibraryPage.xaml.cs": {"english": r'\bTile\("[^"]*", "[^"]*", ("[^"]*")'},
    "Pages/PartyPage.xaml.cs": {"english": ""},
    "Pages/SettingsPage.Appearance.cs": {"preset.Name": ("Services/Appearance.cs", r'new\("\w+", ("[^"]*"), \["#'),
                                         "name": ("Services/AccentColor.cs", r'\(("\w+"), "#')},
    "Pages/SettingsPage.xaml.cs": {"p": r"\bAlso = \[([^\]]*)\]", "found": ("Pages/SettingsPage.Sources.cs", r"\bCantPlayParts =\s*\[([^\]]*)\]")},
    "Pages/SettingsPage.Parity.cs": {"what": ("../OpenMusic.Core/Support/SonglessCommand.cs", r'\("songless://[^"]*", ("[^"]*")\)')},
    "Pages/StatsPage.Imports.cs": {"text": ""},
    "Pages/StatsPage.xaml.cs": {"title": r'\(StatsPeriod\.\w+, ("[^"]*")\)'},
    "Pages/SyncPage.xaml.cs": {"english": ""},
    "Services/AppServices.Playback.cs": {"detail": r"KnownReasons =\s*\[(.*?)\];",
                                         "elsewhere.Message": ("../OpenMusic.Core/Playback/PlayerAhead.cs", r': ("No [^"]* copy of this song was found\.")'),
                                         "searched ? unavailable.NoCopyMessage : unavailable.Message": ("../OpenMusic.Providers.SoundCloud/SoundCloudUnavailable.cs", r'=> ("[^"]*\."),')},
    "Services/MediaMenus.cs": {"english": ""},
    "Services/PaletteItems.cs": {"english": r'\b(?:Page|Act)\(("[^"]*")',
                                 "p": ("Pages/SettingsPage.xaml.cs", r"\bAlso = \[([^\]]*)\]"),
                                 "best.Part": ("Pages/SettingsPage.Sources.cs", r"\bCantPlayParts =\s*\[([^\]]*)\]")},
    "Services/PlaylistTransfer.cs": {"missingTitle": r'missingTitle\s*[:=]\s*("[^"]*")|SummaryAsync\((?:[^;]*), ("[^"]*\{0\}[^"]*")\);'},
    "Services/Shortcuts.Lists.cs": {"action": r'\(("[^"]*"), "[^"]*"\),'},
    "Services/Shortcuts.cs": {"group.Key": r'new\("\w+", ("[^"]*"), "', "byAction.Key": r'new\("\w+", "[^"]*", ("[^"]*")'},
    "ShellPage.Files.cs": {"problem.Label": ("", r'ReportFileProblem\(("[^"]*")')},
    "ShellPage.xaml.cs": {"SearchBox.PlaceholderText": ""},
}


def arguments(src, at):
    """The (start, end) of each argument of the call whose "(" is before `at`."""
    spans, start, depth, i = [], at, 0, at
    while i < len(src):
        c = src[i]
        if c == '"':
            i = max(read_string(src, i, False)[2], i + 1)
            continue
        if c == "'":
            i += len(re.match(r"'(?:[^'\\]|\\.[^']{0,4})'|'", src[i:]).group())
            continue
        if c in "([{":
            depth += 1
        elif c in ")]}":
            if not depth:
                return spans + [(start, i)]
            depth -= 1
        elif c == "," and not depth:
            spans.append((start, i))
            start = i + 1
        i += 1
    return spans


def windows_texts():
    """({English text: ("file:line", the lookup's name)}, calls, problems): what the Windows app looks up. `calls` has every
    F and Format with its text in place: ("file:line", the texts, the arguments' code)."""
    found, calls, problems, sources = {}, [], [], {}
    for f in files(WINDOWS_APP, ".cs"):
        if not f.name.startswith("SelfTest"):
            src = f.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
            # Comments go, line numbers stay.
            at, out = 0, []
            while m := re.compile(r'//|/\*|"').search(src, at):
                end = read_string(src, m.start(), False)[2] if m.group() == '"' else COMMENT.match(src, m.start()).end()
                end = max(end, m.start() + 1)
                text = src[m.start():end]
                out += [src[at:m.start()], text if m.group() == '"' else re.sub(r"[^\n]", " ", text)]
                at = end
            sources[f.relative_to(WINDOWS_APP).as_posix()] = "".join(out) + src[at:]

    def add(text, where, method="T"):
        if ANY in text:
            problems.append(f"{where}: a lookup of text with a value put in: {text.replace(ANY, '{…}')!r}")
        elif re.search(r"[^\W\d_]", DOTNET.sub("", text)):
            found.setdefault(text, (where, method))

    for name, src in sources.items():
        place = lambda at: f"{name}:{src.count(chr(10), 0, at) + 1}"
        for m in LOOKUP.finditer(src):
            if name == "Services/Strings.cs" or re.search(r"\bstring $", src[:m.start()]):
                continue
            method = m.group(1) or m.group(2)
            spans = arguments(src, m.end())
            start, end = spans[TEXT_AT[method]]
            texts = []
            for at, text, _, stop in tokens(src[start:end], False):
                before, after = src[start:start + at].rstrip(), src[start + stop:end].lstrip()
                # A switch's pattern and what a value is compared with are no texts.
                if not after.startswith("=>") and not re.search(r"(?:[=!]=|\bis|\bor|\bwhen)$", before):
                    texts.append(text)
            for text in texts:
                add(text, place(m.start()), method)
            if method in ("F", "Format"):
                calls.append((place(m.start()), texts, [src[a:b].strip() for a, b in spans[TEXT_AT[method] + 1:]]))
            argument = src[start:end].strip()
            if not texts and argument not in ELSEWHERE.get(name, {}):
                problems.append(f"{place(m.start())}: say in scripts/stringsources.py (ELSEWHERE) where the texts of {argument!r} come from")
    for name, entries in ELSEWHERE.items():
        for argument, rule in entries.items():
            if not rule:
                continue
            file, regex = rule if isinstance(rule, tuple) else (name, rule)
            if file.startswith("../"):
                texts = {file: (WINDOWS_APP / file).read_text(encoding="utf-8-sig")}
            else:
                texts = {file: sources[file]} if file else sources
            count = 0
            for where, src in texts.items():
                for m in re.finditer(regex, src, re.S):
                    for group in filter(None, m.groups()):
                        for text in strings(group, False):
                            count += 1
                            add(text, f"{where}:{src.count(chr(10), 0, m.start()) + 1}")
            if not count:
                problems.append(f"scripts/stringsources.py: no texts found for {argument!r} of {name}")
    for f in files(WINDOWS_APP, ".xaml"):
        for line, text in xaml_texts(f):
            found.setdefault(text, (f"{f.relative_to(WINDOWS_APP).as_posix()}:{line}", "XAML"))
    return found, calls, problems
