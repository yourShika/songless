#!/usr/bin/env python3
"""Writes android/THIRD-PARTY-NOTICES.txt, which ships inside the Android app (Settings, About, Licenses).

    python3 -I scripts/android-notices.py <project.assets.json of Songless.Android> <dotnet folder> <OFL 1.1 text>

Run it after `dotnet build` whenever a package changes. The packages come from the restore's own list, so a new one
can't be forgotten; one whose license isn't known here stops the script. Each text is in the file once.
"""
import json
import pathlib
import re
import sys

OUT = pathlib.Path(__file__).resolve().parent.parent / "android" / "THIRD-PARTY-NOTICES.txt"
# Build tools, and what is only for other systems: not in the app.
NOT_SHIPPED = re.compile(r"^(Avalonia\.BuildServices|Microsoft\.NET\.ILLink\.Tasks|.*\.NativeAssets\.(Linux|WebAssembly|macOS|Win32)|Avalonia\.Remote\.Protocol)$")
MIT = """MIT License

{0}

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE."""


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace").replace("\r\n", "\n").strip()


def main(assets, dotnet, ofl):
    data = json.loads(pathlib.Path(assets).read_text(encoding="utf-8"))
    cache = [pathlib.Path(p) for p in data["packageFolders"]]
    groups = {"Avalonia": [], "MicroCom": [], "SkiaSharp and HarfBuzzSharp": [], "AndroidX, Media3, Guava and Kotlin": []}
    unknown = []
    folders = {}
    for key, value in sorted(data["libraries"].items(), key=lambda kv: kv[0].lower()):
        name = key.split("/")[0]
        if value["type"] != "package" or NOT_SHIPPED.match(name):
            continue
        folders[name] = next(c / value["path"] for c in cache if (c / value["path"]).is_dir())
        for prefix, group in (("Avalonia", "Avalonia"), ("MicroCom", "MicroCom"), ("SkiaSharp", "SkiaSharp and HarfBuzzSharp"),
                              ("HarfBuzzSharp", "SkiaSharp and HarfBuzzSharp"), ("Xamarin.", "AndroidX, Media3, Guava and Kotlin")):
            if name.startswith(prefix):
                groups[group].append(key.replace("/", " "))
                break
        else:
            unknown.append(key)
    if unknown:
        sys.exit("No notice known for: " + ", ".join(unknown))
    packs = pathlib.Path(dotnet) / "packs"
    runtime = sorted((packs / "Microsoft.NETCore.App.Runtime.Mono.android-arm64").iterdir())
    runtime = next(p for p in reversed(runtime) if p.name.startswith("10."))
    android = sorted((packs / "Microsoft.Android.Runtime.Mono.36.android-arm64").iterdir())[-1]
    skia = folders["SkiaSharp.NativeAssets.Android"]
    x = folders["Xamarin.AndroidX.Media3.ExoPlayer"]
    sections = [
        ("Avalonia", "\n".join(groups["Avalonia"]) + "\n\n" + MIT.format("Copyright (c) 2013-2026 The AvaloniaUI Project")),
        ("MicroCom", "\n".join(groups["MicroCom"]) + "\n\n" + MIT.format("Copyright (c) 2021 Nikita Tsukanov")),
        ("Phosphor Icons", MIT.format("Copyright (c) 2023 Phosphor Icons")),
        ("Inter", "Copyright 2020 The Inter Project Authors (https://github.com/rsms/inter)\n\nThis Font Software is licensed under the SIL Open Font License, Version 1.1.\n\n" + read(pathlib.Path(ofl))),
        ("AndroidX, Media3, Guava and Kotlin", "\n".join(groups["AndroidX, Media3, Guava and Kotlin"]) + "\n\n" + read(x / "LICENSE.md") + "\n\n" + read(x / "THIRD-PARTY-NOTICES.txt")),
        (".NET", read(runtime / "LICENSE.TXT") + "\n\n" + read(runtime / "THIRD-PARTY-NOTICES.TXT")),
        (".NET for Android", read(android / "LICENSE.TXT") + "\n\n" + read(android / "THIRD-PARTY-NOTICES.TXT")),
        ("SkiaSharp and HarfBuzzSharp", "\n".join(groups["SkiaSharp and HarfBuzzSharp"]) + "\n\n" + read(skia / "LICENSE.txt") + "\n\n" + read(skia / "THIRD-PARTY-NOTICES.txt")),
    ]
    # "@@ name" starts a part; the app shows each as a page of its own.
    OUT.write_text("".join(f"@@ {name}\n{re.sub(r'(?m)^@@ ', '', text)}\n\n" for name, text in sections), encoding="utf-8", newline="\n")
    print(f"{OUT.name}: {len(sections)} parts, {OUT.stat().st_size // 1024} KB")


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
