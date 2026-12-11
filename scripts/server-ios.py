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
swap("""        CFBundleDisplayName: Songless
""", """        CFBundleDisplayName: Songless
        CFBundleIcons:
          CFBundlePrimaryIcon:
            CFBundleIconFiles: [AppIcon60x60]
        CFBundleIcons~ipad:
          CFBundlePrimaryIcon:
            CFBundleIconFiles: [AppIcon60x60, AppIcon76x76]
""")
swap("        ASSETCATALOG_COMPILER_APPICON_NAME: AppIcon\n", "")
swap("        ASSETCATALOG_COMPILER_GLOBAL_ACCENT_COLOR_NAME: AccentColor\n", "")
# Discord status (Settings › Discord): only when Discord's Social SDK is on this machine. Its license lets it ship
# inside the app but not in this repository, so it lives outside: DISCORD_SDK_DIR (default ~/discord-sdk) holds
# discord_partner_sdk.xcframework from the Social SDK download (lib/release). Without it the app builds without Discord.
import os
sdk = pathlib.Path(os.environ.get("DISCORD_SDK_DIR", pathlib.Path.home() / "discord-sdk"))
framework = sdk / "discord_partner_sdk.xcframework"
if (framework / "Info.plist").exists():
    # Swift reads the SDK's C header (cdiscord.h) through its own module: the framework's module also pulls in the
    # C++ header, which Swift can't import without C++ interop.
    header = framework / "ios-arm64" / "discord_partner_sdk.framework" / "Headers" / "cdiscord.h"
    module = sdk / "CDiscord"
    module.mkdir(exist_ok=True)
    (module / "module.modulemap").write_text(f'module CDiscord [system] {{\n  header "{header}"\n  link framework "discord_partner_sdk"\n  export *\n}}\n')
    swap("""      - package: OpenMusic
        product: SonglessHubKit
""", f"""      - package: OpenMusic
        product: SonglessHubKit
      - framework: {framework}
        embed: true
""")
    swap("""        STRINGS_FILE_INPUT_ENCODING: utf-8
""", f"""        STRINGS_FILE_INPUT_ENCODING: utf-8
        SWIFT_INCLUDE_PATHS: {module}
        SWIFT_ACTIVE_COMPILATION_CONDITIONS: $(inherited) DISCORD_SDK
""")
    print("with Discord's Social SDK from", framework)
else:
    print("without Discord's Social SDK (none at", framework, ")")
(ios / "project-server.yml").write_text(text)
print("wrote", ios / "project-server.yml")
