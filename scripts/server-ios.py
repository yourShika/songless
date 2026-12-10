#!/usr/bin/env python3
"""Writes iOS/project-server.yml: project.yml for a build without Xcode's actool (Linux with xtool).

The asset catalog (app icon, accent color) is taken already compiled from iOS/Prebuilt, copied out of an IPA that a
Mac built. Refresh those files whenever iOS/OpenMusic/Assets.xcassets changes.
"""
import pathlib

ios = pathlib.Path(__file__).resolve().parent.parent / "iOS"
text = (ios / "project.yml").read_text()

def swap(old, new):
    global text
    assert text.count(old) == 1, old
    text = text.replace(old, new)

swap("""    sources:
      - path: OpenMusic
    dependencies:""", """    sources:
      - path: OpenMusic
        excludes: ["Assets.xcassets"]
      - path: Prebuilt
        buildPhase: resources
    dependencies:""")
swap("""        CFBundleDisplayName: OpenMusic
""", """        CFBundleDisplayName: OpenMusic
        NSAccentColorName: AccentColor
        CFBundleIcons:
          CFBundlePrimaryIcon:
            CFBundleIconFiles: [AppIcon60x60]
            CFBundleIconName: AppIcon
        CFBundleIcons~ipad:
          CFBundlePrimaryIcon:
            CFBundleIconFiles: [AppIcon60x60, AppIcon76x76]
""")
swap("        ASSETCATALOG_COMPILER_APPICON_NAME: AppIcon\n", "")
swap("        ASSETCATALOG_COMPILER_GLOBAL_ACCENT_COLOR_NAME: AccentColor\n", "")
(ios / "project-server.yml").write_text(text)
print("wrote", ios / "project-server.yml")
