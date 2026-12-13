# Runs on the Windows build machine after a Release publish (windows/scripts/build-msi.ps1 and scripts/package-windows.sh
# call it). Collects what THIRD-PARTY-NOTICES.txt is written from: for every package the app restored
# (obj\project.assets.json) and every runtime or targeting pack the publish drew on, its license and notice files, its
# .nuspec and the list of its files; and the list of files in the publish folder. Output goes to
# <checkout>\notices-src, replaced each run.
#   powershell -NoProfile -File C:\medley\<slot>\scripts\collect-notices.ps1 -Checkout C:\medley\<slot>
param([Parameter(Mandatory = $true)][string]$Checkout)
$ErrorActionPreference = 'Stop'
$assetsPath = Join-Path $Checkout 'src\OpenMusic.App\obj\project.assets.json'
$publish = Join-Path $Checkout 'publish'
$out = Join-Path $Checkout 'notices-src'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

$assets = Get-Content $assetsPath -Raw | ConvertFrom-Json
$cache = @($assets.packageFolders.PSObject.Properties.Name)[0]
$packs = Join-Path $env:ProgramFiles 'dotnet\packs'

function Collect([string]$id, [string]$version, [string]$dir) {
    $dest = Join-Path $out "$id@$version"
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $root = (Resolve-Path $dir).Path.TrimEnd('\') + '\'
    $nuspecs = @(Get-ChildItem $dir -File -Filter *.nuspec)
    $nuspecs | Copy-Item -Destination $dest
    # License and notice files anywhere in the package (some keep them under legal\ or similar), plus the file a
    # .nuspec <license type="file"> names whatever it is called. Copied to <dest>\notices\ under their own relative
    # paths, so two files with the same name in different folders both arrive.
    $wanted = @(Get-ChildItem $dir -Recurse -File | Where-Object { $_.Name -match '(?i)(licen[cs]e|notice|copying)' -and $_.Extension -notin '.dll', '.exe', '.msix', '.nupkg', '.p7s' })
    foreach ($nuspec in $nuspecs) {
        $license = ([xml](Get-Content $nuspec.FullName -Raw)).package.metadata.license
        if ($license -and $license.type -eq 'file') {
            $declared = Join-Path $dir ($license.'#text'.Trim())
            # Only a file inside the package; the writer rejects a declared path that leaves it.
            if ((Test-Path $declared -PathType Leaf) -and (Get-Item $declared).FullName.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
                $wanted += Get-Item $declared
            }
        }
    }
    foreach ($file in $wanted | Sort-Object FullName -Unique) {
        $target = Join-Path (Join-Path $dest 'notices') $file.FullName.Substring($root.Length)
        New-Item -ItemType Directory -Path (Split-Path $target) -Force | Out-Null
        Copy-Item $file.FullName -Destination $target
    }
    $files = Get-ChildItem $dir -Recurse -File
    $names = @($files | ForEach-Object { $_.FullName.Substring($root.Length) })
    # A self-contained publish also unpacks files from the runtime MSIX packages a package carries.
    foreach ($msix in $files | Where-Object { $_.Extension -eq '.msix' }) {
        $zip = [System.IO.Compression.ZipFile]::OpenRead($msix.FullName)
        try { $names += $zip.Entries | ForEach-Object { $msix.FullName.Substring($root.Length) + '!' + $_.FullName } }
        finally { $zip.Dispose() }
    }
    $names | Set-Content -Encoding UTF8 (Join-Path $dest 'files.txt')
}
Add-Type -AssemblyName System.IO.Compression.FileSystem

foreach ($lib in $assets.libraries.PSObject.Properties) {
    if ($lib.Value.type -ne 'package') { continue }
    $id, $version = $lib.Name -split '/', 2
    Collect $id $version (Join-Path $cache $lib.Value.path)
}
# Runtime, apphost and targeting packs: in the NuGet cache when downloaded for a self-contained publish, otherwise
# in the SDK's packs folder.
foreach ($framework in $assets.project.frameworks.PSObject.Properties) {
    foreach ($dep in $framework.Value.downloadDependencies) {
        $id = $dep.name
        $version = ($dep.version -replace '[\[\]\(\) ]', '' -split ',')[0]
        foreach ($dir in @((Join-Path $cache "$($id.ToLowerInvariant())\$version"), (Join-Path $packs "$id\$version"))) {
            if (Test-Path $dir) { Collect $id $version $dir; break }
        }
    }
}

# Discord's Social SDK (Settings > Discord Status), which comes from outside the repository and NuGet
# (OpenMusic.App.csproj): its notices lie next to the dll's folder, and it counts as a package of its own.
$discord = Join-Path $publish 'discord_partner_sdk.dll'
if (Test-Path $discord) {
    $sdk = if ($env:DISCORD_SDK_DIR) { $env:DISCORD_SDK_DIR } else { Join-Path $Checkout '..\..\Songless-Discord' }
    $text = Join-Path $sdk 'win\License-Notices.txt'
    if (-not (Test-Path $text)) { throw "discord_partner_sdk.dll is in the publish, but $text isn't there." }
    $dest = Join-Path $out 'Discord.SocialSdk@1.11'
    New-Item -ItemType Directory -Path (Join-Path $dest 'notices') -Force | Out-Null
    Copy-Item $text (Join-Path $dest 'notices')
    'discord_partner_sdk.dll' | Set-Content -Encoding UTF8 (Join-Path $dest 'files.txt')
    '<package><metadata><id>Discord.SocialSdk</id><title>Discord Social SDK</title><copyright>(c) Discord Inc.</copyright><licenseUrl>Discord Social SDK Terms (Discord Inc.)</licenseUrl></metadata></package>' |
        Set-Content -Encoding UTF8 (Join-Path $dest 'Discord.SocialSdk.nuspec')
}

$root = (Resolve-Path $publish).Path.TrimEnd('\') + '\'
Get-ChildItem $publish -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length) } |
    Set-Content -Encoding UTF8 (Join-Path $out 'publish-files.txt')
'collected ' + (Get-ChildItem $out -Directory).Count + ' packages'
