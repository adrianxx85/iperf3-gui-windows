using System.Text.Json;

namespace Iperf3Gui.Core;

/// <summary>Ein Messintervall (meist 1 s). Up = vom Client zum Server, Down = vom Server zum Client.</summary>
public sealed record IntervalSample(
    double Start, double End,
    double? UpBps, double? DownBps,
    long? Retransmits, double? JitterMs, double? LostPercent,
    bool Omitted);

/// <summary>Endergebnis von iperf3 (aus Sicht des jeweiligen Empfängers).</summary>
public sealed record EndSummary(
    double? UpBps, double? DownBps,
    long? Retransmits, double? JitterMs, double? LostPercent,
    double? CpuLocal, double? CpuRemote);

public abstract record StreamEvent;
public sealed record StartEvent(string? Protocol, bool Reverse, bool Bidir, int? Streams, string? ConnectedTo, string? Version) : StreamEvent;
public sealed record IntervalEvent(IntervalSample Sample) : StreamEvent;
public sealed record EndEvent(EndSummary Summary) : StreamEvent;
public sealed record ErrorEvent(string Message) : StreamEvent;

/// <summary>
/// Liest die Ausgabe von <c>iperf3 --json-stream</c> (ab iperf 3.17): eine JSON-Zeile je Ereignis,
/// z. B. {"event":"interval","data":{"streams":[…],"sum":{…}}}.
/// </summary>
public sealed class JsonStreamParser(bool reverse, bool bidir)
{
    public bool Reverse { get; private set; } = reverse;
    public bool Bidir { get; private set; } = bidir;

    /// <returns>Das Ereignis, oder null, wenn die Zeile kein iperf3-JSON-Ereignis ist.</returns>
    public StreamEvent? Parse(string line)
    {
        line = line.Trim();
        if (!line.StartsWith('{')) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("event", out var ev) || ev.ValueKind != JsonValueKind.String)
                return null;
            root.TryGetProperty("data", out var data);
            return ev.GetString() switch
            {
                "start" => ParseStart(Unwrap(data, "start")),
                "interval" => new IntervalEvent(ParseInterval(data)),
                "end" => new EndEvent(ParseEnd(Unwrap(data, "end"))),
                "error" => new ErrorEvent(data.ValueKind == JsonValueKind.String ? data.GetString() ?? "Unbekannter Fehler" : data.ToString()),
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    static JsonElement Unwrap(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : data;

    StartEvent ParseStart(JsonElement start)
    {
        string? protocol = null, connected = null, version = null;
        int? streams = null;
        if (start.ValueKind == JsonValueKind.Object)
        {
            if (start.TryGetProperty("test_start", out var ts) && ts.ValueKind == JsonValueKind.Object)
            {
                protocol = Str(ts, "protocol");
                streams = (int?)Num(ts, "num_streams");
                if (Num(ts, "reverse") is double r) Reverse = r != 0;
                if (Num(ts, "bidir") is double b) Bidir = b != 0;
            }
            if (start.TryGetProperty("connecting_to", out var ct) && ct.ValueKind == JsonValueKind.Object)
                connected = Format.HostPort(Str(ct, "host"), (int?)Num(ct, "port"));
            if (start.TryGetProperty("connected", out var conns) && conns.ValueKind == JsonValueKind.Array && conns.GetArrayLength() > 0)
            {
                var c = conns[0];
                connected = $"{Format.HostPort(Str(c, "local_host"), (int?)Num(c, "local_port"))} → {Format.HostPort(Str(c, "remote_host"), (int?)Num(c, "remote_port"))}";
            }
            version = Str(start, "version");
        }
        return new StartEvent(protocol, Reverse, Bidir, streams, connected, version);
    }

    internal IntervalSample ParseInterval(JsonElement data)
    {
        double start = 0, end = 0;
        double? up = null, down = null, jitter = null, lost = null;
        long? retr = null;
        var omitted = false;

        // Ohne "sender"-Feld: Richtung aus dem Testmodus ableiten (-R = Download, --bidir: sum = Upload)
        var mainIsUp = !Reverse || Bidir;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("sum", out var sum) && sum.ValueKind == JsonValueKind.Object)
        {
            var isUp = Bool(sum, "sender") ?? mainIsUp;
            Apply(sum, isUp);
            start = Num(sum, "start") ?? 0;
            end = Num(sum, "end") ?? 0;
            omitted = Bool(sum, "omitted") ?? false;

            if (data.TryGetProperty("sum_bidir_reverse", out var rev) && rev.ValueKind == JsonValueKind.Object)
                Apply(rev, Bool(rev, "sender") ?? !isUp);
        }
        return new IntervalSample(start, end, up, down, retr, jitter, lost, omitted);

        void Apply(JsonElement s, bool isUp)
        {
            var bps = Num(s, "bits_per_second");
            if (isUp) up = bps; else down = bps;
            if (Num(s, "retransmits") is double r && r >= 0) retr = (retr ?? 0) + (long)r;
            if (Num(s, "jitter_ms") is double j) jitter = jitter is null ? j : Math.Max(jitter.Value, j);
            if (Num(s, "lost_percent") is double l) lost = lost is null ? l : Math.Max(lost.Value, l);
        }
    }

    internal EndSummary ParseEnd(JsonElement end)
    {
        double? up = null, down = null, jitter = null, lost = null, cpuLocal = null, cpuRemote = null;
        long? retr = null;
        if (end.ValueKind != JsonValueKind.Object) return new EndSummary(null, null, null, null, null, null, null);

        var mainIsUp = !Reverse || Bidir;
        ApplyDirection(Obj(end, "sum_received"), Obj(end, "sum_sent"), Obj(end, "sum"), mainIsUp);
        if (Bidir)
            ApplyDirection(Obj(end, "sum_received_bidir_reverse"), Obj(end, "sum_sent_bidir_reverse"), Obj(end, "sum_bidir_reverse"), !mainIsUp);

        if (Obj(end, "cpu_utilization_percent") is JsonElement cpu)
        {
            cpuLocal = Num(cpu, "host_total");
            cpuRemote = Num(cpu, "remote_total");
        }
        return new EndSummary(up, down, retr, jitter, lost, cpuLocal, cpuRemote);

        void ApplyDirection(JsonElement? received, JsonElement? sent, JsonElement? udpSum, bool isUp)
        {
            // Durchsatz zählt beim Empfänger; UDP liefert in älteren Versionen nur "sum"
            var bps = (received is JsonElement r ? Num(r, "bits_per_second") : null) ?? (udpSum is JsonElement u ? Num(u, "bits_per_second") : null);
            if (isUp) up = bps; else down = bps;
            if (sent is JsonElement s && Num(s, "retransmits") is double rt && rt >= 0) retr = (retr ?? 0) + (long)rt;
            foreach (var candidate in new[] { received, udpSum })
            {
                if (candidate is not JsonElement c) continue;
                var found = false;
                if (Num(c, "jitter_ms") is double j) { jitter = jitter is null ? j : Math.Max(jitter.Value, j); found = true; }
                if (Num(c, "lost_percent") is double l) { lost = lost is null ? l : Math.Max(lost.Value, l); found = true; }
                if (found) break;
            }
        }
    }

    static JsonElement? Obj(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool? Bool(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.GetDouble() != 0,
            _ => null,
        };
    }
}
