using System.IO.Compression;
using System.Text.Json;
using Iperf3Gui.Controls;
using Iperf3Gui.Core;

// Kleine Testsuite ohne NuGet-Abhängigkeiten: dotnet run --project Iperf3Gui.Tests
var failures = 0;
var count = 0;

void Test(string name, Action body)
{
    count++;
    try { body(); Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"  FEHLER {name}: {ex.Message}"); }
}

void Eq<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{what} erwartet <{expected}>, erhalten <{actual}>");
}

void Near(double expected, double? actual, string what = "")
{
    if (actual is not double a || Math.Abs(a - expected) > 1e-6 * Math.Max(1, Math.Abs(expected)))
        throw new Exception($"{what} erwartet <{expected}>, erhalten <{actual?.ToString() ?? "null"}>");
}

void Throws<TEx>(Action body) where TEx : Exception
{
    try { body(); }
    catch (TEx) { return; }
    throw new Exception($"{typeof(TEx).Name} erwartet");
}

Console.WriteLine("JSON-Stream");

Test("start-Ereignis liest Modus und Verbindung", () =>
{
    var p = new JsonStreamParser(false, false);
    var ev = p.Parse("""{"event":"start","data":{"connected":[{"socket":5,"local_host":"10.0.0.2","local_port":50000,"remote_host":"10.0.0.1","remote_port":5201}],"version":"iperf 3.22.1","test_start":{"protocol":"TCP","num_streams":2,"reverse":1,"bidir":0}}}""");
    var s = (StartEvent)ev!;
    Eq("TCP", s.Protocol);
    Eq(true, s.Reverse);
    Eq(2, s.Streams);
    Eq("10.0.0.2:50000 → 10.0.0.1:5201", s.ConnectedTo);
    Eq(true, p.Reverse, "Parser übernimmt -R");
});

Test("interval TCP Upload", () =>
{
    var p = new JsonStreamParser(false, false);
    var ev = (IntervalEvent)p.Parse("""{"event":"interval","data":{"streams":[{"socket":5}],"sum":{"start":0,"end":1.000123,"seconds":1.000123,"bytes":117440512,"bits_per_second":939431234.5,"retransmits":3,"omitted":false,"sender":true}}}""")!;
    Near(939431234.5, ev.Sample.UpBps, "Up");
    Eq(null, ev.Sample.DownBps);
    Eq(3L, ev.Sample.Retransmits);
    Near(1.000123, ev.Sample.End);
});

Test("interval -R ohne sender-Feld zählt als Download", () =>
{
    var p = new JsonStreamParser(true, false);
    var ev = (IntervalEvent)p.Parse("""{"event":"interval","data":{"sum":{"start":1,"end":2,"bits_per_second":5e8,"omitted":false}}}""")!;
    Near(5e8, ev.Sample.DownBps, "Down");
    Eq(null, ev.Sample.UpBps);
});

Test("interval --bidir mit sum_bidir_reverse", () =>
{
    var p = new JsonStreamParser(false, true);
    var ev = (IntervalEvent)p.Parse("""{"event":"interval","data":{"sum":{"start":0,"end":1,"bits_per_second":4e8,"retransmits":1,"sender":true},"sum_bidir_reverse":{"start":0,"end":1,"bits_per_second":3e8,"sender":false}}}""")!;
    Near(4e8, ev.Sample.UpBps, "Up");
    Near(3e8, ev.Sample.DownBps, "Down");
    Eq(1L, ev.Sample.Retransmits);
});

Test("interval UDP Download mit Jitter und Verlust", () =>
{
    var p = new JsonStreamParser(true, false);
    var ev = (IntervalEvent)p.Parse("""{"event":"interval","data":{"sum":{"start":0,"end":1,"bits_per_second":1.05e6,"jitter_ms":0.123,"lost_packets":2,"packets":90,"lost_percent":2.2222,"omitted":true,"sender":false}}}""")!;
    Near(1.05e6, ev.Sample.DownBps);
    Near(0.123, ev.Sample.JitterMs);
    Near(2.2222, ev.Sample.LostPercent);
    Eq(true, ev.Sample.Omitted);
});

Test("end TCP nutzt Empfängerwert und Retransmits des Senders", () =>
{
    var p = new JsonStreamParser(false, false);
    var ev = (EndEvent)p.Parse("""{"event":"end","data":{"streams":[],"sum_sent":{"bits_per_second":9.5e8,"retransmits":12,"sender":true},"sum_received":{"bits_per_second":9.4e8,"sender":true},"cpu_utilization_percent":{"host_total":12.5,"remote_total":3.25}}}""")!;
    Near(9.4e8, ev.Summary.UpBps, "Up");
    Eq(null, ev.Summary.DownBps);
    Eq(12L, ev.Summary.Retransmits);
    Near(12.5, ev.Summary.CpuLocal);
    Near(3.25, ev.Summary.CpuRemote);
});

Test("end bidir liefert beide Richtungen", () =>
{
    var p = new JsonStreamParser(false, true);
    var ev = (EndEvent)p.Parse("""{"event":"end","data":{"sum_sent":{"bits_per_second":5e8,"retransmits":2},"sum_received":{"bits_per_second":4.9e8},"sum_sent_bidir_reverse":{"bits_per_second":3e8,"retransmits":5},"sum_received_bidir_reverse":{"bits_per_second":2.9e8}}}""")!;
    Near(4.9e8, ev.Summary.UpBps, "Up");
    Near(2.9e8, ev.Summary.DownBps, "Down");
    Eq(7L, ev.Summary.Retransmits);
});

Test("end UDP (ältere Form nur mit sum)", () =>
{
    var p = new JsonStreamParser(false, false);
    var ev = (EndEvent)p.Parse("""{"event":"end","data":{"sum":{"bits_per_second":1e6,"jitter_ms":0.05,"lost_percent":0.5}}}""")!;
    Near(1e6, ev.Summary.UpBps);
    Near(0.05, ev.Summary.JitterMs);
    Near(0.5, ev.Summary.LostPercent);
});

Test("end -R TCP zählt als Download", () =>
{
    var p = new JsonStreamParser(true, false);
    var ev = (EndEvent)p.Parse("""{"event":"end","data":{"sum_sent":{"bits_per_second":8e8},"sum_received":{"bits_per_second":7.9e8}}}""")!;
    Near(7.9e8, ev.Summary.DownBps);
    Eq(null, ev.Summary.UpBps);
});

Test("error-Ereignis", () =>
{
    var ev = (ErrorEvent)new JsonStreamParser(false, false).Parse("""{"event":"error","data":"unable to connect to server - server may have stopped running or use a different port, firewall issue, etc.: Connection refused"}""")!;
    Eq(true, ev.Message.StartsWith("unable to connect"));
});

Test("keine JSON-Zeile → null", () =>
{
    var p = new JsonStreamParser(false, false);
    Eq(null, p.Parse("warning: something"));
    Eq(null, p.Parse("{kaputt"));
    Eq(null, p.Parse("""{"foo":1}"""));
});

Console.WriteLine("Argumente");

Test("Client-Argumente Standard", () =>
{
    var o = new ClientOptions { Host = " server.local ", Port = 5201, Duration = 10 };
    Eq(null, o.Validate());
    Eq("iperf3 -c server.local -p 5201 -t 10", o.CommandLine());
    var gui = o.BuildArguments(true);
    Eq(true, gui.Contains("--json-stream") && gui.Contains("--forceflush") && gui.Contains("--connect-timeout"));
});

Test("Client-Argumente UDP, -R, Streams, Optionen", () =>
{
    var o = new ClientOptions
    {
        Host = "10.0.0.1", Port = 5202, Protocol = Protocol.Udp, Direction = Direction.Download, Duration = 30, Parallel = 4,
        Bitrate = "100M", Window = "4M", Omit = 2, IpVersion = IpVersion.V4, BindAddress = "10.0.0.2", ExtraArgs = "-l 1400 --title \"Mein Test\"",
    };
    Eq(null, o.Validate());
    Eq("iperf3 -c 10.0.0.1 -p 5202 -u -t 30 -P 4 -R -b 100M -w 4M -O 2 -4 -B 10.0.0.2 -l 1400 --title \"Mein Test\"", o.CommandLine());
});

Test("Bidir-Flag", () =>
{
    var o = new ClientOptions { Host = "h", Direction = Direction.Bidir };
    Eq(true, o.BuildArguments(false).Contains("--bidir"));
});

Test("Validierung lehnt Unsinn ab", () =>
{
    Eq(false, new ClientOptions { Host = "" }.Validate() is null, "leerer Host");
    Eq(false, new ClientOptions { Host = "-s" }.Validate() is null, "Host als Option");
    Eq(false, new ClientOptions { Host = "a b" }.Validate() is null, "Host mit Leerzeichen");
    Eq(false, new ClientOptions { Host = "h", Port = 0 }.Validate() is null, "Port 0");
    Eq(false, new ClientOptions { Host = "h", Bitrate = "schnell" }.Validate() is null, "Bitrate");
    Eq(false, new ClientOptions { Host = "h", ExtraArgs = "--logfile x.txt" }.Validate() is null, "--logfile");
    Eq(false, new ClientOptions { Host = "h", ExtraArgs = "-J" }.Validate() is null, "-J");
    Eq(false, new ClientOptions { Host = "h", ExtraArgs = "\"offen" }.Validate() is null, "Anführungszeichen");
    Eq(null, new ClientOptions { Host = "fe80::1%12", Bitrate = "1.5G/100" }.Validate(), "IPv6 + Burst");
});

Test("Server-Argumente", () =>
{
    var o = new ServerOptions { Port = 5201, OneOff = true, IpVersion = IpVersion.V6, BindAddress = "::1" };
    Eq(null, o.Validate());
    Eq("iperf3 -s -p 5201 -1 -6 -B ::1", o.CommandLine());
    Eq(true, o.BuildArguments(true).Contains("--forceflush"));
    Eq(false, new ServerOptions { ExtraArgs = "-c host" }.Validate() is null, "-c im Servermodus");
});

Console.WriteLine("Versionen und Updates");

Test("iperf3 --version auswerten", () =>
{
    Eq(new Version(3, 22, 1), IperfLocator.ParseVersion("iperf 3.22.1 (cJSON 1.7.15)\nCYGWIN_NT-10.0 ..."));
    Eq(new Version(3, 1, 3), IperfLocator.ParseVersion("iperf 3.1.3"));
    Eq(new Version(3, 18, 0), IperfLocator.ParseVersion("iperf 3.18"));
    Eq(null, IperfLocator.ParseVersion("Usage: ..."));
});

Test("Tags und Vergleich", () =>
{
    Eq(new Version(3, 22, 0), IperfUpdater.ParseTag("3.22"));
    Eq(new Version(3, 22, 1), IperfUpdater.ParseTag("v3.22.1"));
    Eq(null, IperfUpdater.ParseTag("latest"));
    Eq(true, IperfUpdater.IsNewer(new Version(3, 22, 1), new Version(3, 22)));
    Eq(false, IperfUpdater.IsNewer(new Version(3, 22, 0), new Version(3, 22)));
    Eq(true, IperfUpdater.IsNewer(new Version(3, 17, 0), null));
    Eq(false, new IperfInstall("x", IperfSource.Managed, new Version(3, 16, 0), "").SupportsJsonStream);
    Eq(true, new IperfInstall("x", IperfSource.Managed, new Version(3, 17, 1), "").SupportsJsonStream);
});

Test("Mitgelieferte vs. aktualisierte Kopie", () =>
{
    Eq(true, IperfLocator.PreferManaged(new Version(3, 23, 0), new Version(3, 22, 1)), "Update neuer");
    Eq(true, IperfLocator.PreferManaged(new Version(3, 22, 1), new Version(3, 22, 1)), "gleich → aktualisierte");
    Eq(false, IperfLocator.PreferManaged(new Version(3, 22, 1), new Version(3, 24, 0)), "GUI-Update bringt neueres iperf3");
    Eq(true, IperfLocator.PreferManaged(new Version(3, 22, 0), null), "Bundle ohne Version");
    Eq(false, IperfLocator.PreferManaged(null, new Version(3, 22, 0)), "aktualisierte ohne Version");
});

Test("version.json lesen", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "iperf3gui-ver-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        Eq(null, IperfLocator.ReadInstalledVersion(dir), "fehlt");
        File.WriteAllText(Path.Combine(dir, "version.json"), """{ "Tag": "3.22.1", "Bundled": true }""");
        Eq(new Version(3, 22, 1), IperfLocator.ReadInstalledVersion(dir));
        File.WriteAllText(Path.Combine(dir, "version.json"), "kaputt");
        Eq(null, IperfLocator.ReadInstalledVersion(dir), "kaputt");
    }
    finally { Directory.Delete(dir, true); }
});

const string Digest ="e6e4121d5bff91d13a07dc84c7cadf222cca93a5adcec3df21a03ca384604962";
string ReleaseJson(string tag = "3.22.1", string? digest = "sha256:" + Digest, bool prerelease = false, string? url = null) => JsonSerializer.Serialize(new
{
    tag_name = tag,
    draft = false,
    prerelease,
    published_at = "2026-11-21T05:50:39Z",
    assets = new object[]
    {
        new { name = $"iperf-{tag}-win64-dynamic-auth.zip", state = "uploaded", size = 1, digest = "sha256:" + new string('a', 64),
              browser_download_url = $"https://github.com/ar51an/iperf3-win-builds/releases/download/{tag}/iperf-{tag}-win64-dynamic-auth.zip" },
        new { name = $"iperf-{tag}-win64.zip", state = "uploaded", size = 1214299, digest,
              browser_download_url = url ?? $"https://github.com/ar51an/iperf3-win-builds/releases/download/{tag}/iperf-{tag}-win64.zip" },
    },
});

Test("Release-JSON: richtiges Paket und Prüfsumme", () =>
{
    var r = IperfUpdater.ParseRelease(ReleaseJson());
    Eq(new Version(3, 22, 1), r.Version);
    Eq("iperf-3.22.1-win64.zip", r.AssetName);
    Eq(Digest, r.Sha256);
    Eq(1214299L, r.Size);
    Eq("https://github.com/ar51an/iperf3-win-builds/releases/download/3.22.1/iperf-3.22.1-win64.zip", r.Download.AbsoluteUri);
});

Test("Release-JSON: ohne Digest, Vorabversion oder fremde URL abgelehnt", () =>
{
    Throws<InvalidDataException>(() => IperfUpdater.ParseRelease(ReleaseJson(digest: null)));
    Throws<InvalidDataException>(() => IperfUpdater.ParseRelease(ReleaseJson(digest: "md5:abc")));
    Throws<InvalidDataException>(() => IperfUpdater.ParseRelease(ReleaseJson(prerelease: true)));
    Throws<InvalidDataException>(() => IperfUpdater.ParseRelease(ReleaseJson(url: "https://evil.example/iperf.zip")));
});

Test("ZIP entpacken: nur exe/dll, keine Pfade", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "iperf3gui-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var zipPath = Path.Combine(dir, "t.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(content);
            }
            Add("iperf3.exe", "exe");
            Add("cygwin1.dll", "dll");
            Add("readme.txt", "txt");
            Add("../evil.dll", "x");
            Add("a/b/deep.dll", "x");
        }
        var target = Path.Combine(dir, "out");
        IperfUpdater.Extract(zipPath, target);
        var files = Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(f => f).ToArray();
        Eq("cygwin1.dll,iperf3.exe", string.Join(',', files));
        Eq(false, File.Exists(Path.Combine(dir, "evil.dll")), "Path traversal");

        var noExe = Path.Combine(dir, "n.zip");
        using (var zip = ZipFile.Open(noExe, ZipArchiveMode.Create)) zip.CreateEntry("cygwin1.dll");
        Throws<InvalidDataException>(() => IperfUpdater.Extract(noExe, Path.Combine(dir, "out2")));
    }
    finally { Directory.Delete(dir, true); }
});

Console.WriteLine("Sonstiges");

Test("Formatierung Bitrate", () =>
{
    Eq("–", Format.Bitrate(null));
    Eq(941.ToString() + " Mbit/s", Format.Bitrate(941_234_567));
    Eq((1.5).ToString("0.00") + " Gbit/s", Format.Bitrate(1.5e9));
    Eq("0,00 bit/s".Replace(",", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator), Format.Bitrate(0));
});

Test("Diagramm-Achse", () =>
{
    Eq((1000.0, 200.0), ThroughputChart.NiceScale(941, 5));
    Eq((10.0, 1.0), ThroughputChart.NiceScale(10, 10));
    Eq((1.25e9, 2.5e8), ThroughputChart.NiceScale(1.08e9, 5));
    var sep = System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
    var label = Format.AxisBitrate(1.25e9, 2.5e8);
    Eq("0", label(0));
    Eq($"0{sep}25 Gbit/s", label(2.5e8));
    Eq($"0{sep}75 Gbit/s", label(7.5e8));
    Eq($"1{sep}00 Gbit/s", label(1e9));
    Eq("200 Mbit/s", Format.AxisBitrate(1e9 - 1, 2e8)(2e8));
    Eq($"0{sep}5 Mbit/s", Format.AxisBitrate(2.5e6, 5e5)(5e5));
});

Test("Befehlszeile zerlegen", () =>
{
    Eq(true, ArgumentRules.TrySplit("  -l 1400  --title \"a b\" \"\" ", out var t));
    Eq("-l|1400|--title|a b|", string.Join('|', t));
});

// Echter Download von GitHub – nur auf Wunsch: dotnet run --project Iperf3Gui.Tests -- --online
if (args.Contains("--online"))
{
    Console.WriteLine("Online (GitHub)");
    Test("Neueste Version laden, prüfen, installieren und ersetzen", () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "iperf3gui-online-" + Guid.NewGuid().ToString("N"));
        try
        {
            var release = IperfUpdater.GetLatestAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"        neueste Version {release.Version}: {release.AssetName}, sha256 {release.Sha256[..16]}…");
            var target = Path.Combine(dir, "iperf3");
            var reports = 0;
            IperfUpdater.InstallToAsync(release, target, new SyncProgress(_ => reports++), CancellationToken.None).GetAwaiter().GetResult();
            Eq(true, File.Exists(Path.Combine(target, "iperf3.exe")), "iperf3.exe");
            Eq(true, File.Exists(Path.Combine(target, "version.json")), "version.json");
            Eq(true, reports > 0, "Fortschritt");
            // Zweite Installation ersetzt die vorhandene (Update-Pfad)
            IperfUpdater.InstallToAsync(release, target, null, CancellationToken.None).GetAwaiter().GetResult();
            Eq(false, Directory.Exists(target + ".old") || Directory.Exists(target + ".new"), "Aufräumen");
            Console.WriteLine("        Dateien: " + string.Join(", ", Directory.GetFiles(target).Select(Path.GetFileName)));

            var bad = release with { Sha256 = new string('0', 64) };
            Throws<InvalidDataException>(() => IperfUpdater.InstallToAsync(bad, Path.Combine(dir, "bad"), null, CancellationToken.None).GetAwaiter().GetResult());
            Eq(false, Directory.Exists(Path.Combine(dir, "bad")), "falsche Prüfsumme installiert nichts");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    });
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"Alle {count} Tests bestanden." : $"{failures} von {count} Tests fehlgeschlagen.");
return failures == 0 ? 0 : 1;

sealed class SyncProgress(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}
