# iperf3 GUI

Grafische Oberfläche für [iperf3](https://github.com/esnet/iperf) unter Windows. Damit misst du den Netzwerkdurchsatz zwischen zwei Rechnern, ohne Kommandozeile.

## Funktionen

- **Client-Test**: Server, Port, Dauer, TCP/UDP, Richtung (Upload, Download `-R`, beide `--bidir`), parallele Streams, Bandbreite.
  Unter „Erweiterte Optionen“: Fenstergröße (`-w`), Anlaufzeit ignorieren (`-O`), IPv4/IPv6, Bind-Adresse und eigene Argumente.
- **Live-Diagramm** für Upload und Download je Sekunde, dazu Kennzahlen: aktueller Wert, Durchschnitt, Maximum, Retransmits (TCP) sowie Jitter und Paketverlust (UDP).
- **Server-Modus** (`iperf3 -s`) mit Protokoll, letztem Client und den IP-Adressen, unter denen dieser PC erreichbar ist.
  Eine Windows-Firewall-Regel lässt sich per Klick anlegen (fragt nach Administratorrechten).
- **Verlauf**: Die letzten 200 Tests werden gespeichert. Du kannst sie als CSV exportieren (für Excel), als Text kopieren oder erneut ausführen.
- **iperf3 ist dabei**: Der Installer bringt die beim Bauen aktuelle iperf3-Version mit. Die App aktualisiert sie selbstständig (siehe unten).
- Der Befehl wird immer angezeigt und lässt sich kopieren, um ihn in der Kommandozeile zu nutzen.

## iperf3-Update

iperf.fr bietet für Windows nur das veraltete iperf 3.1.3 an. Die App nutzt daher die aktuellen Windows-Builds von
[ar51an/iperf3-win-builds](https://github.com/ar51an/iperf3-win-builds), die den offiziellen ESnet-Releases folgen. Dabei geht sie so vor:

1. Sie fragt die GitHub-API nach dem neuesten regulären Release (kein Entwurf, keine Vorabversion).
2. Sie lädt das Paket `iperf-<Version>-win64.zip` herunter, nur von `github.com/ar51an/iperf3-win-builds/releases/download/…`.
3. Sie prüft den Download gegen den **SHA-256-Digest**, den GitHub für das Paket angibt. Stimmt er nicht, wird nichts installiert.
4. Sie entpackt nur `.exe` und `.dll` (ohne Pfadangaben) nach `%LOCALAPPDATA%\Iperf3Gui\iperf3`. Die alte Version wird erst danach ersetzt.
   Dafür sind keine Administratorrechte nötig.

`build.ps1` holt iperf3 auf demselben Weg (`installer\fetch-iperf3.ps1`, ebenfalls mit SHA-256-Prüfung). Der Installer legt es nach
`Programme\iperf3 GUI\iperf3`, zusammen mit Lizenztexten und Quellhinweisen in `iperf3\Lizenzen`. Diese Kopie bleibt unverändert.
Updates landen nur in `%LOCALAPPDATA%`. Die App nimmt automatisch die **neuere** der beiden Kopien. Bei gleicher Version bevorzugt sie die aktualisierte.
Bringt ein späteres GUI-Update ein neueres iperf3 mit, löst dieses eine ältere aktualisierte Kopie ab.

Die Firewall-Freigabe im Server-Modus gilt für beide Kopien, damit ein Update sie nicht aushebelt.

Beim Programmstart sucht die App nach neuen Versionen (lässt sich abschalten). Ist eine verfügbar, erscheint oben ein Hinweis mit „Aktualisieren“.
Während ein Test oder der Server läuft, ist kein Update möglich.

Welche iperf3.exe verwendet wird:
1. ein selbst gewählter Pfad (Reiter „iperf3“, „Eigene iperf3.exe wählen …“),
2. sonst die neuere von aktualisierter (`%LOCALAPPDATA%`) und mitgelieferter Kopie (`Programme\iperf3 GUI\iperf3`),
3. sonst eine `iperf3.exe` im `PATH`.

Für Live-Messwerte braucht die App iperf3 ab Version 3.17, weil sie `--json-stream` nutzt.

## Daten

Alles liegt unter `%LOCALAPPDATA%\Iperf3Gui`:

| Datei/Ordner      | Inhalt                                         |
|-------------------|------------------------------------------------|
| `iperf3\`         | verwaltete iperf3-Version (+ `version.json`)   |
| `settings.json`   | zuletzt benutzte Einstellungen, letzte Server  |
| `history.json`    | Testverlauf (max. 200 Einträge)                |

## Bauen

Voraussetzungen: .NET 10 SDK, für den Installer zusätzlich Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1                       # Tests, publish\ (App + iperf3), dist\Iperf3Gui-Setup-<Version>.exe
.\build.ps1 -IperfVersion 3.22.1  # bestimmte iperf3-Version mitliefern (Standard: neueste)
.\build.ps1 -NoIperf              # ohne iperf3 – die App lädt es beim ersten Start
.\build.ps1 -NoSetup              # ohne Installer
dotnet run --project Iperf3Gui.Tests               # Tests
dotnet run --project Iperf3Gui.Tests -- --online   # zusätzlich echter Download von GitHub (in einen Temp-Ordner)
```

Das Projekt hat keine NuGet-Abhängigkeiten. Auch das Diagramm ist selbst gezeichnet.

## Lizenzen

iperf3 GUI steht unter der [MIT-Lizenz](LICENSE).

iperf3 stammt von ESnet und steht unter der BSD-3-Clause-Lizenz. Die Windows-Builds enthalten `cygwin1.dll` (LGPLv3).
Beides wird unverändert mitgeliefert. Lizenztexte und Hinweise zum Quellcode liegen im Installationsordner unter `iperf3\Lizenzen`.
`build.ps1` holt diese Texte beim Bauen (esnet/iperf, SPDX).
