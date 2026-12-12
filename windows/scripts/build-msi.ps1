# Builds Songless-<version>-x64.msi: publishes the app (Release, win-x64), writes THIRD-PARTY-NOTICES.txt for what the
# publish contains, puts it and LICENSE next to the exe, and packs the folder with WiX 6. Stops if anything fails, a
# published file whose license can't be traced included, so no MSI ships without its notices.
#   powershell -NoProfile -ExecutionPolicy Bypass -File windows\scripts\build-msi.ps1 [-Version 1.35.00] [-SkipPublish]
# -SkipPublish packs the last publish (windows\publish) again; its Songless.exe must carry the version being packed.
# Needs Python 3 (py or python on PATH) and, once, the WiX tool and its UI extension:
#   dotnet tool install --global wix --version 6.0.2
#   wix extension add -g WixToolset.UI.wixext/6.0.2
#
# Versions. Songless counts x.xx.xx = major . features . fixes (scripts/version.py); the MSI's file name carries that
# (Songless-1.35.00-x64.msi, which the updater reads, OpenMusic.Core/Support/AppUpdates.cs). Windows Installer's
# ProductVersion allows at most 255.255.65535 and the feature number has no such bound, so the MSI gets
#   major . (100 + floor(features / 100)) . ((features mod 100) * 100 + fixes)
# 1.35.00 -> 1.100.3500, 1.35.01 -> 1.100.3501, 1.135.07 -> 1.101.3507. It rises with every public version and lies above
# the MSIs built before this mapping (1.1.0, 1.2.0, 1.35.0), so each MSI still upgrades the one installed in place.
param(
    [string]$Version = "",
    [switch]$SkipPublish
)
$ErrorActionPreference = "Stop"
$windows = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $windows
$publish = Join-Path $windows "publish"
$installer = Join-Path $windows "installer"
$out = Join-Path $windows "dist"
$exeName = "Songless.exe"

if (-not $Version) {
    $props = [xml](Get-Content (Join-Path $windows "Directory.Build.props"))
    $Version = $props.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\s*(\d+)\.(\d+)\.(\d+)\s*$') { throw "The version must be x.xx.xx (major . features . fixes), not '$Version'." }
$major = [int]$Matches[1]; $features = [int]$Matches[2]; $fixes = [int]$Matches[3]
if ($fixes -gt 99) { throw "The fix number has two digits (00 to 99), not $fixes." }
$Version = "{0}.{1:00}.{2:00}" -f $major, $features, $fixes
$ProductVersion = "{0}.{1}.{2}" -f $major, (100 + [math]::Floor($features / 100)), (($features % 100) * 100 + $fixes)
if ($major -gt 255 -or (100 + [math]::Floor($features / 100)) -gt 255) { throw "$Version doesn't fit an MSI ProductVersion ($ProductVersion)." }
"Songless $Version, MSI ProductVersion $ProductVersion"

function Find-Python {
    # Each candidate has to run Python 3: without the py launcher, "python" is often the Microsoft Store's alias in
    # WindowsApps, which runs no Python at all (exit code 9009).
    foreach ($candidate in @(@("py", "-3"), @("python"), @("python3"))) {
        if (-not (Get-Command $candidate[0] -ErrorAction SilentlyContinue)) { continue }
        $probe = @($candidate | Select-Object -Skip 1) + @("-c", "import sys; sys.exit(0 if sys.version_info[0] == 3 else 1)")
        try { & $candidate[0] @probe *> $null } catch { continue }
        if ($LASTEXITCODE -eq 0) { return , $candidate }
    }
    throw "Python 3 is needed to write THIRD-PARTY-NOTICES.txt (py or python on PATH)."
}
$python = Find-Python

# Below normal priority for this script and what it starts (children inherit it): the build shouldn't take the PC from
# whatever else runs.
$self = Get-Process -Id $PID
$priority = $self.PriorityClass
try { $self.PriorityClass = "BelowNormal" } catch {}
try {
    if (-not $SkipPublish) {
        if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
        # Called directly, each argument passed as it is, so paths with spaces stay whole.
        & dotnet publish (Join-Path $windows "src\OpenMusic.App\OpenMusic.App.csproj") `
            -c Release -r win-x64 "-p:Platform=x64" "-p:Version=$Version" -o $publish --disable-build-servers -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    }

    $exe = Join-Path $publish $exeName
    if (-not (Test-Path $exe -PathType Leaf)) { throw "No $exeName in $publish; publish first (leave out -SkipPublish)." }
    $info = (Get-Item $exe).VersionInfo
    $built = "{0}.{1:00}.{2:00}" -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
    if ($built -ne $Version) { throw "$exeName in $publish is $built, not $Version; publish again (leave out -SkipPublish)." }

    # Only what the publish made: the last run's additions and debug symbols (not needed to run) go first, so the
    # notices are written from the published files alone.
    foreach ($added in @("LICENSE", "THIRD-PARTY-NOTICES.txt")) {
        $path = Join-Path $publish $added
        if (Test-Path $path) { Remove-Item -Force $path }
    }
    Get-ChildItem $publish -Recurse -Filter *.pdb | Remove-Item -Force

    # THIRD-PARTY-NOTICES.txt from the license files of every package the publish contains, as for the release zips
    # (collect-notices.ps1, then scripts/windows-notices.py, which stops on any published file it can't trace).
    & (Join-Path $PSScriptRoot "collect-notices.ps1") -Checkout $windows
    $notices = Join-Path $publish "THIRD-PARTY-NOTICES.txt"
    $pythonArgs = @($python | Select-Object -Skip 1) + @("-I", (Join-Path $repo "scripts\windows-notices.py"), (Join-Path $windows "notices-src"), $notices)
    & $python[0] @pythonArgs
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $notices -PathType Leaf)) { throw "THIRD-PARTY-NOTICES.txt couldn't be written ($LASTEXITCODE); no MSI without it." }
    Copy-Item (Join-Path $repo "LICENSE") (Join-Path $publish "LICENSE")

    New-Item -ItemType Directory -Force $out | Out-Null
    $msi = Join-Path $out "Songless-$Version-x64.msi"
    & wix build (Join-Path $installer "Songless.wxs") -arch x64 -ext WixToolset.UI.wixext `
        -d "Version=$ProductVersion" -d "DisplayVersion=$Version" -d "PublishDir=$publish" `
        -d "LicenseRtf=$(Join-Path $installer 'license.rtf')" `
        -d "DialogBmp=$(Join-Path $installer 'dialog.bmp')" -d "BannerBmp=$(Join-Path $installer 'banner.bmp')" `
        -o $msi
    if ($LASTEXITCODE -ne 0) { throw "wix build failed ($LASTEXITCODE)" }
    Get-Item $msi | Select-Object FullName, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
}
finally {
    try { $self.PriorityClass = $priority } catch {}
}
