using System.Text.Json;
using System.Text.Json.Serialization;

namespace Iperf3Gui.Core;

public sealed class AppSettings
{
    public ClientOptions Client { get; set; } = new();
    public ServerOptions Server { get; set; } = new();
    public List<string> RecentHosts { get; set; } = [];
    public string? CustomIperfPath { get; set; }
    public bool CheckUpdatesOnStart { get; set; } = true;
    public bool ShowAdvanced { get; set; }

    static string FilePath => Path.Combine(IperfLocator.DataDir, "settings.json");

    public static AppSettings Load()
    {
        var s = JsonStore.Load<AppSettings>(FilePath) ?? new AppSettings();
        s.Normalize();
        return s;
    }

    internal void Normalize()
    {
        Client ??= new ClientOptions();
        Server ??= new ServerOptions();
        RecentHosts = (RecentHosts ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).Take(8).ToList();
    }

    public void Save() => JsonStore.Save(FilePath, this);

    public void RememberHost(string host)
    {
        host = host.Trim();
        if (host.Length == 0) return;
        RecentHosts.RemoveAll(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
        RecentHosts.Insert(0, host);
        if (RecentHosts.Count > 8) RecentHosts.RemoveRange(8, RecentHosts.Count - 8);
    }
}

/// <summary>Ein abgeschlossener (oder abgebrochener) Client-Test.</summary>
public sealed class TestResult
{
    public DateTimeOffset Timestamp { get; set; }
    public ClientOptions Options { get; set; } = new();
    public string Command { get; set; } = "";
    public string? IperfVersion { get; set; }
    public string? ConnectedTo { get; set; }
    public double? UpBps { get; set; }
    public double? DownBps { get; set; }
    public long? Retransmits { get; set; }
    public double? JitterMs { get; set; }
    public double? LostPercent { get; set; }
    public double? CpuLocal { get; set; }
    public double? CpuRemote { get; set; }
    public bool Aborted { get; set; }
    public string? Error { get; set; }
    public List<IntervalSample> Intervals { get; set; } = [];

    [JsonIgnore] public string WhenText => Timestamp.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    [JsonIgnore] public string Title => Format.HostPort(Options.Host, Options.Port);
    [JsonIgnore] public string ModeText
    {
        get
        {
            var dir = Options.Direction switch { Direction.Download => "Download", Direction.Bidir => "Bidirektional", _ => "Upload" };
            var streams = Options.Parallel > 1 ? $" · {Options.Parallel} Streams" : "";
            return $"{(Options.Protocol == Protocol.Udp ? "UDP" : "TCP")} · {dir} · {Options.Duration} s{streams}";
        }
    }
    [JsonIgnore] public bool HasUp => UpBps is not null;
    [JsonIgnore] public bool HasDown => DownBps is not null;
    [JsonIgnore] public string UpText => "↑ " + Format.Bitrate(UpBps);
    [JsonIgnore] public string DownText => "↓ " + Format.Bitrate(DownBps);
    [JsonIgnore] public bool IsUdp => Options.Protocol == Protocol.Udp;
    [JsonIgnore] public string StatusText => Error is not null ? "Fehler" : Aborted ? "Abgebrochen" : "Abgeschlossen";
    [JsonIgnore] public bool Failed => Error is not null;
    [JsonIgnore] public string QualityText => IsUdp
        ? $"Jitter {Format.Milliseconds(JitterMs)} · Verlust {Format.Percent(LostPercent)}"
        : $"Retransmits {(Retransmits?.ToString() ?? "–")}";
    [JsonIgnore] public string CpuText => CpuLocal is null && CpuRemote is null ? "–"
        : $"lokal {Cpu(CpuLocal)} · entfernt {Cpu(CpuRemote)}";

    static string Cpu(double? v) => v is double d ? d.ToString("0") + " %" : "–";
}

public static class HistoryStore
{
    public const int MaxEntries = 200;

    static string FilePath => Path.Combine(IperfLocator.DataDir, "history.json");

    public static List<TestResult> Load()
    {
        var items = JsonStore.Load<List<TestResult>>(FilePath) ?? [];
        var clean = new List<TestResult>(items.Count);
        foreach (var item in items)
        {
            if (item is null) continue;
            item.Options ??= new ClientOptions();
            item.Command ??= "";
            item.Intervals ??= [];
            clean.Add(item);
        }
        return clean;
    }

    public static void Save(IEnumerable<TestResult> items) => JsonStore.Save(FilePath, items.Take(MaxEntries).ToList());
}

internal static class JsonStore
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Save<T>(string path, T value)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
            tmp = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
