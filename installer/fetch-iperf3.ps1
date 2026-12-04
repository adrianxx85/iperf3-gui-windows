# Holt iperf3 für den Installer nach installer\payload\iperf3 (genutzt von build.ps1).
#   fetch-iperf3.ps1                 -> neueste Version
#   fetch-iperf3.ps1 -Version 3.22.1 -> bestimmte Version
# Quelle und Prüfung wie in der App (IperfUpdater.cs): github.com/ar51an/iperf3-win-builds, Paket iperf-<tag>-win64.zip,
# SHA-256 gegen den Digest, den GitHub für das Paket meldet. Gibt den Tag zurück.
param([string]$Version)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repo = 'ar51an/iperf3-win-builds'
$cache = Join-Path $PSScriptRoot '.cache'
$payload = Join-Path $PSScriptRoot 'payload\iperf3'
$headers = @{ 'User-Agent' = 'Iperf3Gui-Build'; 'Accept' = 'application/vnd.github+json' }
New-Item -ItemType Directory -Force $cache | Out-Null

$api = if ($Version) { "https://api.github.com/repos/$repo/releases/tags/$Version" } else { "https://api.github.com/repos/$repo/releases/latest" }
$release = Invoke-RestMethod $api -Headers $headers
if ($release.draft -or $release.prerelease) { throw "Release $($release.tag_name) ist kein reguläres Release." }
$tag = $release.tag_name
if ($tag -notmatch '^v?\d+\.\d+(\.\d+)?$') { throw "Unerwartetes Versionsformat: $tag" }

$assetName = "iperf-$tag-win64.zip"
$asset = $release.assets | Where-Object { $_.name -eq $assetName } | Select-Object -First 1
if (-not $asset) { throw "Release $tag enthält kein $assetName." }
if ($asset.digest -notmatch '^sha256:([0-9a-fA-F]{64})$') { throw "GitHub liefert für $assetName keine SHA-256-Prüfsumme." }
$sha = $Matches[1].ToLowerInvariant()
if (-not $asset.browser_download_url.StartsWith("https://github.com/$repo/releases/download/", [StringComparison]::Ordinal)) { throw "Unerwartete Download-Adresse." }

$zip = Join-Path $cache $assetName
if (-not (Test-Path $zip) -or (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha) {
    Write-Host "    lade $assetName"
    Invoke-WebRequest $asset.browser_download_url -OutFile "$zip.tmp" -Headers @{ 'User-Agent' = 'Iperf3Gui-Build' }
    $hash = (Get-FileHash "$zip.tmp" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $sha) { Remove-Item "$zip.tmp"; throw "Prüfsumme falsch (erwartet $sha, erhalten $hash)." }
    Move-Item "$zip.tmp" $zip -Force
}

# Nur .exe/.dll aus der Wurzel (oder einem einzelnen Unterordner) des Archivs übernehmen – konsistent zu IperfUpdater.cs
if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force $payload | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
$seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
try {
    foreach ($entry in $archive.Entries) {
        $norm = $entry.FullName -replace '\\', '/'
        if ($norm.EndsWith('/') -or ($norm -notmatch '^(?:[^./][^/]*/)?[^./][^/]*\.(exe|dll)$')) { continue }
        $fileName = [IO.Path]::GetFileName($norm)
        if (-not $seen.Add($fileName)) { throw "$assetName enthält $fileName mehrfach." }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $payload $fileName), $false)
    }
} finally { $archive.Dispose() }
if (-not (Test-Path (Join-Path $payload 'iperf3.exe'))) { throw "$assetName enthält keine iperf3.exe." }

# version.json im selben Format wie der Updater der App (IperfLocator.ReadInstalledVersion liest "Tag")
[ordered]@{ Tag = $tag; AssetName = $assetName; Sha256 = $sha; Source = $release.html_url; Bundled = $true } |
    ConvertTo-Json | Set-Content (Join-Path $payload 'version.json') -Encoding utf8

# Lizenzen: iperf3 (BSD-3-Clause, ESnet) und cygwin1.dll (LGPLv3, ergänzt die GPLv3)
# Lädt die erste erreichbare Quelle in den Cache (über .tmp, damit Abbrüche keine halben Dateien hinterlassen)
function Get-Cached([string]$name, [string[]]$urls) {
    $file = Join-Path $cache $name
    if (Test-Path $file) { return $file }
    foreach ($url in $urls) {
        try {
            Invoke-WebRequest $url -OutFile "$file.tmp" -TimeoutSec 30 -Headers @{ 'User-Agent' = 'Iperf3Gui-Build' }
            Move-Item "$file.tmp" $file -Force
            return $file
        } catch {
            Remove-Item "$file.tmp" -ErrorAction SilentlyContinue
            Write-Host "    $url nicht erreichbar: $($_.Exception.Message)" -ForegroundColor DarkYellow
        }
    }
    throw "Lizenztext $name konnte nicht geladen werden."
}
$esnetTag = $tag.TrimStart('v')
$iperfLicense = Get-Cached "LICENSE-iperf3-$esnetTag.txt" @(
    "https://raw.githubusercontent.com/esnet/iperf/$esnetTag/LICENSE",
    "https://raw.githubusercontent.com/esnet/iperf/master/LICENSE")
$lgpl = Get-Cached 'lgpl-3.0.txt' @(
    'https://raw.githubusercontent.com/spdx/license-list-data/main/text/LGPL-3.0-only.txt',
    'https://www.gnu.org/licenses/lgpl-3.0.txt')
$gpl = Get-Cached 'gpl-3.0.txt' @(
    'https://raw.githubusercontent.com/spdx/license-list-data/main/text/GPL-3.0-only.txt',
    'https://www.gnu.org/licenses/gpl-3.0.txt')
$licenses = Join-Path $payload 'Lizenzen'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item $iperfLicense (Join-Path $licenses 'LICENSE-iperf3.txt')
Copy-Item $lgpl (Join-Path $licenses 'LGPL-3.0-cygwin.txt')
Copy-Item $gpl (Join-Path $licenses 'GPL-3.0.txt')

$cygwin = Join-Path $payload 'cygwin1.dll'
$cygwinVersion = if (Test-Path $cygwin) { (Get-Item $cygwin).VersionInfo.ProductVersion } else { 'nicht enthalten' }
@"
Drittanbieter-Komponenten im Ordner iperf3
==========================================

iperf3.exe – iperf $tag
  Copyright (c) The Regents of the University of California (ESnet). BSD-3-Clause, siehe LICENSE-iperf3.txt.
  Quellcode: https://github.com/esnet/iperf
  Windows-Build: $($release.html_url)

cygwin1.dll – Cygwin $cygwinVersion
  Lizenz: GNU Lesser General Public License v3 (LGPL-3.0-cygwin.txt, ergänzt GPL-3.0.txt).
  Die Datei wird unverändert weitergegeben. Den vollständigen Quellcode gibt es bei https://cygwin.com
  (Git: https://cygwin.com/git/newlib-cygwin.git, Tag cygwin-$cygwinVersion).
  Du darfst cygwin1.dll durch eine andere (auch selbst gebaute) kompatible Version ersetzen.

Paket: $assetName
SHA-256: $sha
"@ | Set-Content (Join-Path $licenses 'HINWEISE.txt') -Encoding utf8

Write-Host "    iperf3 $tag bereit (SHA-256 geprüft, Cygwin $cygwinVersion)"
return $tag
