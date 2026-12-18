#!/usr/bin/env python3
"""The index iOS needs to find the app's Siri and Shortcuts actions (Metadata.appintents), without a Mac.

iOS doesn't look for App Intents in the binary: it reads Metadata.appintents inside the app. Xcode makes it with a tool
that only runs on a Mac (appintentsmetadataprocessor), so the Linux release build has none. This script writes the same
file from iOS/OpenMusic/Intents/*.swift. The checked-in copy is iOS/AppIntents/Metadata.appintents; it can also be one
that a Mac built (`adopt`), which brings Apple's trained phrase models along.

  scripts/app-intents.py                write the checked-in copy from the Swift files
  scripts/app-intents.py --check        fail when the copy or the translations don't match the Swift files (CI)
  scripts/app-intents.py adopt PATH     take the index out of a Mac build: the unpacked "AppIntents" artifact of the
                                        "iOS build" workflow, an .app, or an .ipa
  scripts/app-intents.py install APP    put the index into a built .app (scripts/server-ios.sh). A copy that doesn't
                                        match the Swift files is left out and a new index written instead. The widget
                                        gets one of its own for the Control Center buttons' action (WIDGET_SOURCES).

Only what the Swift files use is understood; anything else stops with a message, so nothing is left out unseen. The
format follows indexes that Xcode 27 made (checked field by field), see docs/siri.md.
"""
import argparse
import json
import pathlib
import re
import shutil
import sys
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "iOS" / "OpenMusic"
SOURCES = APP / "Intents"
COPY = ROOT / "iOS" / "AppIntents"
MODULE = "OpenMusic"
# The widget extension builds these too (project.yml): its Control Center buttons run them, so its index names them.
WIDGET = "SonglessWidget"
WIDGET_SOURCES = ["ControlCenterIntent.swift"]
LANGS = ["en", "de", "pl"]
ANY_PLATFORM = {"LNPlatformNameWildcard": {"introducedVersion": "*"}}
VISIBLE = {"assistantOnly": False, "isDiscoverable": True}
AUDIO = "com.apple.link.systemProtocol.AudioStarting"


class Problem(Exception):
    pass


# MARK: Swift names

def mangled(module, name, suffix):
    """Swift's name for a top-level type, with its substitutions for words that came before ("0A9ShortcutsV")."""
    words = []

    def identifier(text):
        found, start = [], None
        for i in range(len(text) + 1):
            c = text[i] if i < len(text) else ""
            if start is not None and (c in ("", "_") or (c.isupper() and not text[i - 1].isupper())):
                word = text[start:i]
                if len(word) >= 2:
                    if word in words:
                        found.append((start, words.index(word), len(word)))
                    elif len(words) < 26:
                        words.append(word)
                start = None
            if start is None and c and c != "_" and not c.isdigit():
                start = i
        if not found:
            return f"{len(text)}{text}"
        out, at = "0", 0
        for n, (position, index, length) in enumerate(found):
            if at < position:
                out += f"{position - at}{text[at:position]}"
            at = position + length
            last = n == len(found) - 1
            out += chr(ord("A" if last else "a") + index)
            if last:
                out += f"{len(text) - at}{text[at:]}" if at < len(text) else "0"
        return out

    return identifier(module) + identifier(name) + suffix


def check_mangling():
    """Names as Apple's compiler wrote them."""
    for module, name, suffix, expected in [
            ("ShortcutsProbe", "MixedIntent", "V", "14ShortcutsProbe11MixedIntentV"),
            ("ShortcutsProbe", "Shortcuts", "V", "14ShortcutsProbe0A0V"),
            ("ShortcutsProbe", "DoubleE", "O", "14ShortcutsProbe7DoubleEO"),
            ("GoldenIntents", "GoldenShortcuts", "V", "13GoldenIntents0A9ShortcutsV"),
            ("GoldenIntents", "AskGoldenIntent", "V", "13GoldenIntents03AskA6IntentV"),
            ("SystemProtocolsProbe", "AudioPlaybackProbe", "V", "20SystemProtocolsProbe013AudioPlaybackC0V"),
            ("SystemProtocolsProbe", "CombinedProtocolsProbe", "V", "20SystemProtocolsProbe08CombinedbC0V")]:
        if mangled(module, name, suffix) != expected:
            raise Problem(f"mangling {module}.{name}: {mangled(module, name, suffix)} instead of {expected}")


# MARK: Reading the Swift files

STRING = r'"((?:[^"\\]|\\.)*)"'


def unescape(text):
    return text.replace('\\"', '"').replace("\\\\", "\\")


def words(key):
    return {"alternatives": [], "key": key}


def without_comments(text):
    return re.sub(r"(?m)^\s*//.*$", "", text)


def blocks(text):
    """The top-level types: (kind, name, what it conforms to, body)."""
    for m in re.finditer(r"(?m)^(?:nonisolated )?(struct|enum) (\w+)(?:: ([\w, ]+))? \{\n(.*?)^\}", text, re.S):
        yield m.group(1), m.group(2), [p.strip() for p in (m.group(3) or "").split(",") if p.strip()], m.group(4)


def one(pattern, body, what, flags=0):
    found = re.findall(pattern, body, flags)
    if len(found) != 1:
        raise Problem(f"{what}: expected one, found {len(found)}")
    return found[0]


def optional(pattern, body, flags=0):
    m = re.search(pattern, body, flags)
    return m.group(1) if m else None


def primitive(kind):
    return {"primitive": {"wrapper": {"typeIdentifier": kind}}}


def resolvable(*types):
    return [{"kindValue": 0, "valueType": t} for t in types]


NUMBERS = {"array": {"wrapper": {"capabilities": 3, "memberValueType": primitive(2)}}}
SIMPLE = {
    "String": (primitive(0), resolvable(primitive(0), NUMBERS, primitive(2))),
    "Bool": (primitive(1), resolvable(primitive(1))),
    "Int": (primitive(2), resolvable(primitive(7), primitive(0), primitive(2))),
}


def interpolated(text, where):
    """A phrase or a summary: \\(.applicationName) and \\(\\.$name) as the index writes them."""
    names = []

    def put(m):
        if m.group(1) == ".applicationName":
            return "${applicationName}"
        names.append(m.group(1)[3:])
        return "${" + m.group(1)[3:] + "}"

    out = re.sub(r"\\\((\.applicationName|\\\.\$\w+)\)", put, text)
    if "\\(" in out:
        raise Problem(f"{where}: an interpolation this script doesn't know in “{text}”")
    return out, names


class Index:
    """What the Swift files define, in the index's own form."""

    def __init__(self, folder, module=MODULE, only=None):
        self.module = module
        self.actions, self.entities, self.enums, self.queries, self.shortcuts = {}, {}, {}, {}, []
        self.provider = None
        self.texts = set()
        files = [folder / name for name in only] if only else sorted(folder.glob("*.swift"))
        text = "\n".join(without_comments(p.read_text(encoding="utf-8").replace("\r\n", "\n")) for p in files)
        types = list(blocks(text))
        for kind, name, conforms, body in types:
            if "AppEnum" in conforms:
                self.add_enum(name, body)
        entities = [t for t in types if "AppEntity" in t[2]]
        for kind, name, conforms, body in entities:
            self.add_entity(name, body)
        for kind, name, conforms, body in types:
            if any(p.endswith("Query") for p in conforms):
                self.add_query(name, conforms, entities)
        for kind, name, conforms, body in types:
            if any(p.endswith("Intent") for p in conforms):
                self.add_action(name, conforms, body)
        for kind, name, conforms, body in types:
            if "AppShortcutsProvider" in conforms:
                self.provider = name
                self.add_shortcuts(body)
        # Types that no code mentions are missing in the release build (SiriActions in SonglessShortcuts.swift).
        listed = re.search(r"enum SiriActions \{.*?\[\n(.*?)\n    \]", text, re.S)
        self.listed = set(re.findall(r"(\w+)\.self", listed.group(1))) if listed else set()
        # Nothing may go unread: every conformance to one of these protocols is one of the types above.
        for protocol in re.findall(r": (?:\w+, )*(AppEnum|AppEntity|AppShortcutsProvider|\w*Intent|\w*Query)\b(?:, \w+)* \{", text):
            known = [p for t in types for p in t[2]]
            if protocol not in known:
                raise Problem(f"a type that conforms to {protocol} couldn't be read (keep “nonisolated struct Name: {protocol} {{” on one line)")

    def key(self, text):
        self.texts.add(text)
        return words(text)

    def names(self, name, suffix="V"):
        return {"fullyQualifiedTypeName": f"{self.module}.{name}", "mangledTypeName": mangled(self.module, name, suffix)}

    def add_enum(self, name, body):
        cases = [c.strip() for line in re.findall(r"(?m)^    case ([\w, ]+)$", body) for c in line.split(",")]
        titles = dict(re.findall(r"\.(\w+): " + STRING, body))
        if not cases or set(cases) != set(titles):
            raise Problem(f"{name}: its cases and their names differ")
        self.enums[name] = {
            "assistantDefinedSchemas": [], "availabilityAnnotations": ANY_PLATFORM,
            "cases": [{"displayRepresentation": {"title": self.key(unescape(titles[c]))}, "identifier": c} for c in cases],
            "displayTypeName": self.key(self.type_name(name, body)), "effectiveBundleIdentifiers": [], "identifier": name, "isSystem": False,
            "mangledTypeNameByBundleIdentifier": {}, "systemProtocolMetadata": [], "visibilityMetadata": VISIBLE, **self.names(name, "O"),
        }

    @staticmethod
    def type_name(name, body):
        return unescape(one(r"static (?:let|var) typeDisplayRepresentation(?:: TypeDisplayRepresentation)? = (?:TypeDisplayRepresentation\(name: )?" + STRING,
                            body, f"{name}: typeDisplayRepresentation"))

    def add_entity(self, name, body):
        if "@Property" in body or "@ComputedProperty" in body:
            raise Problem(f"{name}: entity properties aren't written yet")
        query = one(r"static (?:let|var) defaultQuery = (\w+)\(\)", body, f"{name}: defaultQuery")
        self.entities[name] = {
            "assistantDefinedSchemas": [], "availabilityAnnotations": ANY_PLATFORM, "defaultQueryIdentifier": f"{self.module}.{query}",
            "displayTypeName": self.key(self.type_name(name, body)), "effectiveBundleIdentifiers": [], "entitySyncMetadata": {"entitySyncType": 0},
            "mangledTypeNameByBundleIdentifier": {}, "properties": [], "requiredCapabilities": [], "systemProtocolMetadata": [],
            "systemProtocolMetadataV2": [], "transient": False, "typeName": name, "typeSpecificMetadata": [], "visibilityMetadata": VISIBLE,
            **self.names(name),
        }

    def add_query(self, name, conforms, entities):
        capabilities = {"EntityQuery": 66, "EntityStringQuery": 70}.get(conforms[0] if len(conforms) == 1 else "")
        if capabilities is None:
            raise Problem(f"{name}: the query {', '.join(conforms)} isn't known")
        of = [e for _, e, _, body in entities if f"defaultQuery = {name}()" in body]
        if len(of) != 1:
            raise Problem(f"{name}: it has to be one entity's default query")
        self.queries[name] = {
            "availabilityAnnotations": ANY_PLATFORM, "capabilities": capabilities, "defaultQueryForEntity": True, "effectiveBundleIdentifiers": [],
            "entityType": of[0], "fullyQualifiedIdentifier": f"{self.module}.{name}", "identifier": name,
            "mangledTypeName": mangled(self.module, name, "V"), "mangledTypeNameByBundleIdentifier": {}, "parameters": [], "queryType": name,
            "resultValueType": {"entity": {"wrapper": {"typeName": of[0]}}}, "sortingOptions": [], "visibilityMetadata": VISIBLE,
        }

    def add_action(self, name, conforms, body):
        systems = {"AppIntent": [], "AudioPlaybackIntent": [AUDIO]}.get(conforms[0] if len(conforms) == 1 else "")
        if systems is None:
            raise Problem(f"{name}: {', '.join(conforms)} isn't known")
        opens = optional(r"static (?:let|var) openAppWhenRun(?:: Bool)? = (true|false)", body) == "true"
        known = {"title", "description", "parameterSummary", "openAppWhenRun"}
        for member in re.findall(r"(?m)^    static (?:let|var) (\w+)", body):
            if member not in known:
                raise Problem(f"{name}: static {member} isn't known")
        mangling = mangled(self.module, name, "V")
        metadata = [x for s in systems for x in (s, {"empty": {}})]
        action = {
            "assistantDefinedSchemaTraits": [], "assistantDefinedSchemas": [], "authenticationPolicy": 0, "availabilityAnnotations": ANY_PLATFORM,
            "effectiveBundleIdentifiers": [], "identifier": name, "isAuthPolExplicit": False, "isDiscoverable": True,
            "mangledTypeNameByBundleIdentifier": {}, "mangledTypeNameByBundleIdentifierV2": {}, "mangledTypeNameV2": mangling,
            "openAppWhenRun": opens, "outputFlags": 0, "parameters": self.parameters(name, body), "presentationStyle": 0, "requiredCapabilities": [],
            "supportedModes": 2 if opens else 1, "systemProtocolMetadata": metadata, "systemProtocolMetadataV2": metadata, "systemProtocols": systems,
            "title": self.key(unescape(one(r"static (?:let|var) title: LocalizedStringResource = " + STRING, body, f"{name}: title"))),
            "typeSpecificMetadata": [], "visibilityMetadata": VISIBLE, **self.names(name),
        }
        description = optional(r"static (?:let|var) description = IntentDescription\(" + STRING + r"\)", body)
        if description:
            action["descriptionMetadata"] = {"descriptionText": self.key(unescape(description)), "searchKeywords": []}
        elif "IntentDescription" in body:
            raise Problem(f"{name}: a description with more than its text isn't known")
        self.add_result(name, body, action)
        self.add_summary(name, body, action)
        self.actions[name] = action

    @staticmethod
    def add_result(name, body, action):
        for part in one(r"func perform\(\) async throws -> some ([\w<>& ]+) \{", body, f"{name}: perform()").split(" & "):
            if part == "ProvidesDialog":
                action["outputFlags"] |= 4
            elif m := re.fullmatch(r"ReturnsValue<(\w+)>", part):
                if m.group(1) not in SIMPLE:
                    raise Problem(f"{name}: a result of type {m.group(1)} isn't known")
                action["outputType"] = SIMPLE[m.group(1)][0]
            elif part != "IntentResult":
                raise Problem(f"{name}: the result {part} isn't known")

    def add_summary(self, name, body, action):
        if "parameterSummary" not in body:
            return
        text, _, others = one(r"parameterSummary: some ParameterSummary \{\s*Summary\(" + STRING + r"\)( \{([^}]*)\})?\s*\}", body, f"{name}: parameterSummary")
        sentence, names = interpolated(text, name)
        others = re.findall(r"\\\.\$(\w+)", others)
        for parameter in names + others:
            if parameter not in [p["name"] for p in action["parameters"]]:
                raise Problem(f"{name}: its summary names {parameter}, which it doesn't have")
        self.texts.add(sentence)
        action["actionConfiguration"] = {"actionSummary": {"wrapper": {
            "otherParameterIdentifiers": others, "summaryString": {"formatString": sentence, "parameterIdentifiers": names}}}}

    def parameters(self, action, body):
        out = []
        for m in re.finditer(r"@Parameter(\([^\n]*\)) var ([^\n]*)", body):
            where = f"{action}: “{m.group(0)}”"
            p = re.fullmatch(r"\(title: " + STRING + r"(?:, description: " + STRING + r")?(?:, default: ([\w.\"-]+))?\)", m.group(1))
            v = re.fullmatch(r"(\w+): (\w+)(\?)?", m.group(2))
            if not p or not v:
                raise Problem(f"{where} isn't known")
            title, description, default = p.groups()
            name, kind, maybe = v.groups()
            parameter = {"capabilities": 0, "dynamicOptionsSupport": 0, "inputConnectionBehavior": 0, "isInput": False, "isOptional": bool(maybe),
                         "name": name, "resolvableInputTypes": [], "title": self.key(unescape(title)), "typeSpecificMetadata": []}
            if description:
                parameter["parameterDescription"] = self.key(unescape(description))
            if kind in SIMPLE:
                parameter["valueType"], parameter["resolvableInputTypes"] = SIMPLE[kind]
            elif kind in self.enums:
                parameter["valueType"] = {"linkEnumeration": {"wrapper": {"identifier": kind}}}
            elif kind in self.entities:
                parameter["valueType"] = {"entity": {"wrapper": {"typeName": kind}}}
                query = self.queries[self.entities[kind]["defaultQueryIdentifier"].split(".")[-1]]
                parameter["dynamicOptionsSupport"] = 2 if query["capabilities"] == 70 else 1
            else:
                raise Problem(f"{where}: the type {kind} isn't known")
            if default is not None:
                parameter["capabilities"] = 1
                if kind == "Bool":
                    value = {"int": {"wrapper": {"true": 1, "false": 0}[default]}}
                elif kind == "Int":
                    value = {"int": {"wrapper": int(default)}}
                elif kind == "String":
                    value = {"string": {"wrapper": unescape(default.strip('"'))}}
                elif kind in self.enums:
                    value = {"string": {"wrapper": default.lstrip(".")}}
                else:
                    raise Problem(f"{where}: its default isn't known")
                parameter["typeSpecificMetadata"] = ["LNValueTypeSpecificMetadataKeyDefaultValue", value]
            out.append(parameter)
        if len(out) != body.count("@Parameter"):
            raise Problem(f"{action}: a @Parameter isn't on one line")
        return out

    def add_shortcuts(self, body):
        pattern = (r"AppShortcut\(\s*intent: (\w+)\(\),\s*phrases: \[(.*?)\],\s*shortTitle: " + STRING + r",\s*systemImageName: " + STRING + r"\s*\)")
        for intent, phrases, title, symbol in re.findall(pattern, body, re.S):
            if intent not in self.actions:
                raise Problem(f"a shortcut runs {intent}, which isn't an action")
            parameters = {p["name"]: p for p in self.actions[intent]["parameters"]}
            templates = []
            for phrase in re.findall(STRING, phrases):
                text, names = interpolated(phrase, intent)
                if text.count("${applicationName}") != 1:
                    raise Problem(f"{intent}: “{phrase}” has to name the app once")
                for name in names:
                    if len(names) > 1 or not ({"entity", "linkEnumeration"} & set(parameters.get(name, {}).get("valueType", {}))):
                        raise Problem(f"{intent}: “{phrase}”: only one parameter that is a list of names fits in a phrase")
                templates.append(words(text))
            self.shortcuts.append({"actionIdentifier": intent, "availabilityAnnotations": ANY_PLATFORM, "phraseTemplates": templates,
                                   "shortTitle": self.key(unescape(title)), "systemImageName": symbol})
        if len(self.shortcuts) != body.count("AppShortcut("):
            raise Problem("a shortcut couldn't be read")
        if len(self.shortcuts) > 10:
            raise Problem("iOS takes ten shortcuts at most")

    @property
    def phrases(self):
        return [t["key"] for s in self.shortcuts for t in s["phraseTemplates"]]

    @property
    def type_names(self):
        return [*self.actions, *self.entities, *self.enums, *self.queries, *([self.provider] if self.provider else [])]

    def document(self):
        document = {
            "actions": self.actions, "assistantEntities": [], "assistantIntentNegativePhrases": [], "assistantIntents": [],
            "autoShortcuts": self.shortcuts, "entities": self.entities,
            "enums": [self.enums[n] for n in sorted(self.enums)], "generator": {"name": "xcode-tools", "version": "27B52"}, "negativePhrases": [],
            "queries": self.queries, "shortcutTileColor": 14, "version": 1,
        }
        # An extension without App Shortcuts (the widget) has no provider to name.
        if self.provider:
            document["autoShortcutProviderMangledName"] = mangled(self.module, self.provider, "V")
        return document

    def write(self, folder):
        folder.mkdir(parents=True, exist_ok=True)
        # Newlines as written: Windows would put \r\n.
        (folder / "extract.actionsdata").write_bytes((json.dumps(self.document(), ensure_ascii=False, indent=1, sort_keys=True) + "\n").encode())
        (folder / "version.json").write_bytes(b'{\n  "toolsVersion" : "27B52",\n  "version" : "3.0"\n}\n')


# MARK: Comparing

def essence(document):
    """What has to be the same in an index of ours and one of Xcode's: names, texts, types and phrases. Xcode orders
    some lists differently and adds fields that depend on its version."""
    def title(x):
        return (x or {}).get("key")

    def parameter(p):
        return (p["name"], title(p["title"]), title(p.get("parameterDescription")), p["isOptional"], json.dumps(p["valueType"], sort_keys=True),
                json.dumps(p.get("typeSpecificMetadata", []), sort_keys=True), p["dynamicOptionsSupport"])

    return {
        "actions": {k: {"type": a["fullyQualifiedTypeName"], "name": a["mangledTypeName"], "title": title(a["title"]),
                        "description": title(a.get("descriptionMetadata", {}).get("descriptionText")), "opens": a["openAppWhenRun"],
                        "modes": a.get("supportedModes"), "flags": a["outputFlags"], "result": a.get("outputType"),
                        "protocols": a["systemProtocols"], "summary": a.get("actionConfiguration"),
                        "parameters": [parameter(p) for p in a["parameters"]]} for k, a in document["actions"].items()},
        "entities": {k: (e["mangledTypeName"], e["defaultQueryIdentifier"], title(e["displayTypeName"])) for k, e in document["entities"].items()},
        "enums": {e["identifier"]: (e["mangledTypeName"], title(e["displayTypeName"]),
                                    sorted((c["identifier"], title(c["displayRepresentation"]["title"])) for c in e["cases"])) for e in document["enums"]},
        "queries": {k: (q["mangledTypeName"], q["entityType"], q["capabilities"]) for k, q in document["queries"].items()},
        "provider": document["autoShortcutProviderMangledName"],
        "shortcuts": [(s["actionIdentifier"], title(s["shortTitle"]), s["systemImageName"], [title(t) for t in s["phraseTemplates"]])
                      for s in document["autoShortcuts"]],
    }


def differences(mine, theirs, path=""):
    """Where two plain structures differ, as short lines."""
    if isinstance(mine, dict) and isinstance(theirs, dict):
        for key in sorted(set(mine) | set(theirs), key=str):
            if key not in theirs:
                yield f"{path}{key}: missing in the copy"
            elif key not in mine:
                yield f"{path}{key}: only in the copy"
            else:
                yield from differences(mine[key], theirs[key], f"{path}{key}: ")
    elif json.dumps(mine, sort_keys=True) != json.dumps(theirs, sort_keys=True):
        yield f"{path}{json.dumps(mine, ensure_ascii=False)[:160]} in the Swift files, {json.dumps(theirs, ensure_ascii=False)[:160]} in the copy"


def read_copy(folder):
    return json.loads((folder / "Metadata.appintents" / "extract.actionsdata").read_text(encoding="utf-8"))


def copy_problems(index, folder=COPY):
    if not (folder / "Metadata.appintents" / "extract.actionsdata").is_file():
        return ["there is no copy"]
    mine, theirs = essence(index.document()), essence(read_copy(folder))
    # Xcode 26 leaves out the sentence an action has in the Shortcuts app; iOS then lists its settings instead.
    for name, action in theirs["actions"].items():
        if action["summary"] is None and name in mine["actions"]:
            mine["actions"][name]["summary"] = None
    return list(differences(mine, theirs))


def strings(path):
    text = path.read_text(encoding="utf-8")
    return {unescape(k): unescape(v) for k, v in re.findall(r'(?m)^\s*' + STRING + r"\s*=\s*" + STRING + r"\s*;", text)}


def translation_problems(index):
    holes = re.compile(r"\$\{\w+\}")
    for lang in LANGS:
        folder = APP / f"{lang}.lproj"
        said = strings(folder / "AppShortcuts.strings")
        for phrase in index.phrases:
            if phrase not in said:
                yield f"{lang}/AppShortcuts.strings: “{phrase}” is missing"
            elif sorted(holes.findall(phrase)) != sorted(holes.findall(said[phrase])):
                yield f"{lang}/AppShortcuts.strings: “{said[phrase]}” has other placeholders than “{phrase}”"
        yield from (f"{lang}/AppShortcuts.strings: “{k}” isn't in the Swift files" for k in said if k not in index.phrases)
        doubled = [v for v in said.values() if list(said.values()).count(v) > 1]
        yield from (f"{lang}/AppShortcuts.strings: “{v}” is there twice" for v in sorted(set(doubled)))
        shown = strings(folder / "Localizable.strings")
        yield from (f"{lang}/Localizable.strings: “{t}” is missing" for t in sorted(index.texts) if t not in shown)


# MARK: Commands

def find_index(folder):
    """The app (or artifact folder) that holds Metadata.appintents."""
    found = [p.parent for p in folder.rglob("Metadata.appintents") if (p / "extract.actionsdata").is_file()]
    # An app's own index, not one of a framework inside it.
    found.sort(key=lambda p: len(p.parts))
    if not found:
        raise Problem(f"no Metadata.appintents in {folder}")
    return found[0]


def take(source, target):
    """Copies the index and the phrase models beside it (<language>.lproj/nlu.appintents)."""
    shutil.rmtree(target / "Metadata.appintents", ignore_errors=True)
    for model in target.glob("*.lproj/nlu.appintents"):
        shutil.rmtree(model) if model.is_dir() else model.unlink()
    shutil.copytree(source / "Metadata.appintents", target / "Metadata.appintents")
    models = 0
    for model in source.glob("*.lproj/nlu.appintents"):
        to = target / model.parent.name / model.name
        to.parent.mkdir(parents=True, exist_ok=True)
        shutil.copytree(model, to) if model.is_dir() else shutil.copyfile(model, to)
        models += 1
    return models


def adopt(index, path):
    with tempfile.TemporaryDirectory() as unpacked:
        if path.is_file():
            with zipfile.ZipFile(path) as z:
                z.extractall(unpacked)
            path = pathlib.Path(unpacked)
        source = find_index(path)
        wrong = copy_problems(index, source)
        if wrong:
            raise Problem("this index belongs to other Swift files:\n  " + "\n  ".join(wrong[:20]))
        COPY.mkdir(parents=True, exist_ok=True)
        models = take(source, COPY)
    print(f"took over the Mac's index ({len(index.actions)} actions, {models} phrase models): commit iOS/AppIntents")


def install(index, app):
    wrong = copy_problems(index)
    if not wrong:
        models = take(COPY, app)
        print(f"app intents: the checked-in index is in the app ({len(index.actions)} actions, {models} phrase models)")
    else:
        shutil.rmtree(app / "Metadata.appintents", ignore_errors=True)
        index.write(app / "Metadata.appintents")
        print(f"error: app intents: the checked-in index is out of date, a new one is in the app ({wrong[0]})")
    for lang in LANGS:
        if not (app / f"{lang}.lproj" / "AppShortcuts.strings").is_file():
            print(f"error: app intents: {lang}.lproj/AppShortcuts.strings isn't in the app")
    # iOS finds the code through these names. Only the end is marked with a zero: any data can be in front of a name.
    binary = (app / MODULE).read_bytes()
    lost = [n for n in [MODULE, *index.type_names] if n.encode() + b"\0" not in binary]
    if lost:
        print(f"error: app intents: not in the binary: {', '.join(lost)}")
    install_widget(app / "PlugIns" / f"{WIDGET}.appex")


def install_widget(appex):
    """The widget's own index: iOS looks up the action of a Control Center button in the extension that shows it."""
    if not appex.is_dir():
        print(f"error: app intents: {appex.name} isn't in the app")
        return
    widget = Index(SOURCES, WIDGET, WIDGET_SOURCES)
    shutil.rmtree(appex / "Metadata.appintents", ignore_errors=True)
    widget.write(appex / "Metadata.appintents")
    print(f"app intents: the widget's index is in {appex.name} ({len(widget.actions)} actions)")
    binary = (appex / WIDGET).read_bytes()
    lost = [n for n in [WIDGET, *widget.type_names] if n.encode() + b"\0" not in binary]
    if lost:
        print(f"error: app intents: not in the widget's binary: {', '.join(lost)}")


def main():
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", nargs="?", choices=["write", "adopt", "install"], default="write")
    parser.add_argument("path", nargs="?", type=pathlib.Path)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    try:
        check_mangling()
        index = Index(SOURCES)
        if args.command in ("adopt", "install"):
            if not args.path or not args.path.exists():
                raise Problem(f"{args.command} needs a path that exists")
            return adopt(index, args.path) if args.command == "adopt" else install(index, args.path)
        if not args.check:
            if not copy_problems(index):
                print("the checked-in index already matches the Swift files")
            else:
                shutil.rmtree(COPY, ignore_errors=True)
                index.write(COPY / "Metadata.appintents")
                print(f"wrote {(COPY / 'Metadata.appintents').relative_to(ROOT).as_posix()}")
        wrong = [f"iOS/AppIntents: {p}" for p in copy_problems(index)] + list(translation_problems(index))
        wrong += [f"SiriActions.all: {n} is missing or unknown" for n in sorted(index.listed ^ set(index.actions))]
        if wrong:
            raise Problem("\n  ".join([f"{len(wrong)} problems (after changing Intents/*.swift run scripts/app-intents.py)", *wrong]))
        print(f"app intents: {len(index.actions)} actions, {len(index.shortcuts)} shortcuts with {len(index.phrases)} phrases; 0 problems")
    except Problem as problem:
        sys.exit(f"error: app intents: {problem}")


if __name__ == "__main__":
    main()
