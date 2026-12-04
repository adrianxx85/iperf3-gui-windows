# Baut iperf3 GUI und den Installer.
#   build.ps1                       -> publish\ (App + iperf3) und dist\Iperf3Gui-Setup-<Version>.exe
#   build.ps1 -IperfVersion 3.22.1  -> bestimmte iperf3-Version mitliefern (Standard: neueste)
#   build.ps1 -NoIperf              -> ohne iperf3; die App lädt es dann beim ersten Start
#   build.ps1 -NoSetup              -> ohne Installer
# Mitgeliefertes iperf3 liegt danach in {app}\iperf3; Updates lädt die App nach %LOCALAPPDATA%\Iperf3Gui\iperf3
# und verwendet automatisch die neuere der beiden Kopien.
param([switch]$NoSetup, [switch]$NoIperf, [string]$IperfVersion)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

Write-Host "==> Tests" -ForegroundColor Cyan
dotnet run --project "$root\Iperf3Gui.Tests\Iperf3Gui.Tests.csproj" -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests fehlgeschlagen" }

Write-Host "==> App bauen (publish)" -ForegroundColor Cyan
if (Test-Path "$root\publish") { Remove-Item "$root\publish" -Recurse -Force }
dotnet publish "$root\Iperf3Gui\Iperf3Gui.csproj" -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -o "$root\publish"
if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen" }

$isccArgs = @('/Q')
if ($NoIperf) {
    $isccArgs += '/DNoIperf'
} else {
    Write-Host "==> iperf3 holen" -ForegroundColor Cyan
    $tag = & "$root\installer\fetch-iperf3.ps1" -Version $IperfVersion | Select-Object -Last 1
    # publish\ entspricht dem installierten Ordner – so lässt sich die App auch direkt von dort testen
    Copy-Item "$root\installer\payload\iperf3" "$root\publish\iperf3" -Recurse
    $isccArgs += "/DIperfVersion=$tag"
}
if ($NoSetup) { Write-Host "==> Fertig: $root\publish\Iperf3Gui.exe" -ForegroundColor Green; return }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 nicht gefunden. Installieren mit: winget install JRSoftware.InnoSetup" }

Write-Host "==> Installer bauen" -ForegroundColor Cyan
& $iscc @isccArgs "$root\installer\Iperf3Gui.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup fehlgeschlagen" }

Get-ChildItem "$root\dist\*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1 |
    ForEach-Object { Write-Host "==> Fertig: $($_.FullName)" -ForegroundColor Green }
