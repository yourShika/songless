# Builds Songless-<version>-x64.msi: publishes the app (Release, win-x64) and packs it with WiX 6.
#   powershell -File windows\scripts\build-msi.ps1 [-Version 1.0.0] [-SkipPublish]
# Needs the WiX tool and its UI extension once:
#   dotnet tool install --global wix --version 6.0.2
#   wix extension add -g WixToolset.UI.wixext/6.0.2
param(
    [string]$Version = "",
    [switch]$SkipPublish
)
$ErrorActionPreference = "Stop"
$windows = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $windows "publish"
$installer = Join-Path $windows "installer"
$out = Join-Path $windows "dist"

if (-not $Version) {
    $props = [xml](Get-Content (Join-Path $windows "Directory.Build.props"))
    $Version = $props.Project.PropertyGroup.Version
}
# x.xx.xx in names; the installer wants the plain numbers (1.32.0).
$ProductVersion = ([version]$Version).ToString(3)

if (-not $SkipPublish) {
    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    # Below normal priority: the build shouldn't take the PC from whatever else runs.
    $p = Start-Process dotnet -NoNewWindow -PassThru -ArgumentList @(
        "publish", (Join-Path $windows "src\OpenMusic.App\OpenMusic.App.csproj"),
        "-c", "Release", "-r", "win-x64", "-p:Platform=x64", "-p:Version=$Version", "-o", $publish, "-nologo", "-v", "q")
    $null = $p.Handle  # without it ExitCode stays empty for a -NoNewWindow process
    try { $p.PriorityClass = "BelowNormal" } catch {}
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "dotnet publish failed ($($p.ExitCode))" }
    # Notices and license go next to the exe, as in the release zips.
    Copy-Item (Join-Path (Split-Path -Parent $windows) "LICENSE") $publish
    $notices = Join-Path $windows "THIRD-PARTY-NOTICES.txt"
    if (Test-Path $notices) { Copy-Item $notices $publish }
}
# Debug symbols aren't needed to run.
Get-ChildItem $publish -Recurse -Filter *.pdb | Remove-Item -Force

New-Item -ItemType Directory -Force $out | Out-Null
$msi = Join-Path $out "Songless-$Version-x64.msi"
& wix build (Join-Path $installer "Songless.wxs") -arch x64 -ext WixToolset.UI.wixext `
    -d "Version=$ProductVersion" -d "PublishDir=$publish" `
    -d "LicenseRtf=$(Join-Path $installer 'license.rtf')" `
    -d "DialogBmp=$(Join-Path $installer 'dialog.bmp')" -d "BannerBmp=$(Join-Path $installer 'banner.bmp')" `
    -o $msi
if ($LASTEXITCODE -ne 0) { throw "wix build failed ($LASTEXITCODE)" }
Get-Item $msi | Select-Object FullName, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
