using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Iperf3Gui.Core;

[JsonConverter(typeof(JsonStringEnumConverter<Protocol>))]
public enum Protocol { Tcp, Udp }

[JsonConverter(typeof(JsonStringEnumConverter<Direction>))]
public enum Direction { Upload, Download, Bidir }

[JsonConverter(typeof(JsonStringEnumConverter<IpVersion>))]
public enum IpVersion { Auto, V4, V6 }

/// <summary>Einstellungen für einen Client-Test (iperf3 -c).</summary>
public sealed partial class ClientOptions : ObservableObject
{
    /// <summary>Wartezeit für den Verbindungsaufbau, damit unerreichbare Server schnell auffallen.</summary>
    public const int ConnectTimeoutMs = 5000;

    string _host = "";
    int _port = 5201;
    Protocol _protocol;
    Direction _direction;
    int _duration = 10;
    int _parallel = 1;
    string _bitrate = "";
    string _window = "";
    int _omit;
    IpVersion _ipVersion;
    string _bindAddress = "";
    string _extraArgs = "";

    public string Host { get => _host; set => Set(ref _host, value ?? ""); }
    public int Port { get => _port; set => Set(ref _port, value); }
    public Protocol Protocol { get => _protocol; set => Set(ref _protocol, value); }
    public Direction Direction { get => _direction; set => Set(ref _direction, value); }
    public int Duration { get => _duration; set => Set(ref _duration, value); }
    public int Parallel { get => _parallel; set => Set(ref _parallel, value); }
    public string Bitrate { get => _bitrate; set => Set(ref _bitrate, value ?? ""); }
    public string Window { get => _window; set => Set(ref _window, value ?? ""); }
    public int Omit { get => _omit; set => Set(ref _omit, value); }
    public IpVersion IpVersion { get => _ipVersion; set => Set(ref _ipVersion, value); }
    public string BindAddress { get => _bindAddress; set => Set(ref _bindAddress, value ?? ""); }
    public string ExtraArgs { get => _extraArgs; set => Set(ref _extraArgs, value ?? ""); }

    public ClientOptions Copy()
    {
        var c = new ClientOptions();
        c.CopyFrom(this);
        return c;
    }

    public void CopyFrom(ClientOptions o)
    {
        Host = o.Host; Port = o.Port; Protocol = o.Protocol; Direction = o.Direction;
        Duration = o.Duration; Parallel = o.Parallel; Bitrate = o.Bitrate; Window = o.Window;
        Omit = o.Omit; IpVersion = o.IpVersion; BindAddress = o.BindAddress; ExtraArgs = o.ExtraArgs;
    }

    /// <returns>Fehlermeldung oder null, wenn alles passt.</returns>
    public string? Validate()
    {
        if (!ArgumentRules.IsHost(Host.Trim())) return "Bitte einen gültigen Hostnamen oder eine IP-Adresse angeben.";
        if (Port is < 1 or > 65535) return "Der Port muss zwischen 1 und 65535 liegen.";
        if (Duration is < 1 or > 86400) return "Die Dauer muss zwischen 1 und 86400 Sekunden liegen.";
        if (Parallel is < 1 or > 128) return "Es sind 1 bis 128 parallele Streams möglich.";
        if (Omit is < 0 or > 600) return "Omit muss zwischen 0 und 600 Sekunden liegen.";
        if (Bitrate.Trim().Length > 0 && !BitrateRegex().IsMatch(Bitrate.Trim()))
            return "Bandbreite bitte wie 100M, 1.5G oder 500K angeben.";
        if (Window.Trim().Length > 0 && !SizeRegex().IsMatch(Window.Trim()))
            return "TCP-Fenster bitte wie 256K oder 4M angeben.";
        if (BindAddress.Trim().Length > 0 && !ArgumentRules.IsHost(BindAddress.Trim()))
            return "Die Bind-Adresse ist ungültig.";
        return ArgumentRules.ValidateExtra(ExtraArgs);
    }

    /// <param name="forGui">true: Argumente für die GUI (maschinenlesbare Ausgabe); false: zum Kopieren ins Terminal.</param>
    public List<string> BuildArguments(bool forGui)
    {
        var a = new List<string> { "-c", Host.Trim(), "-p", Port.ToString(CultureInfo.InvariantCulture) };
        if (Protocol == Protocol.Udp) a.Add("-u");
        a.AddRange(["-t", Duration.ToString(CultureInfo.InvariantCulture)]);
        if (Parallel > 1) a.AddRange(["-P", Parallel.ToString(CultureInfo.InvariantCulture)]);
        if (Direction == Direction.Download) a.Add("-R");
        else if (Direction == Direction.Bidir) a.Add("--bidir");
        if (Bitrate.Trim().Length > 0) a.AddRange(["-b", Bitrate.Trim()]);
        if (Window.Trim().Length > 0) a.AddRange(["-w", Window.Trim()]);
        if (Omit > 0) a.AddRange(["-O", Omit.ToString(CultureInfo.InvariantCulture)]);
        ArgumentRules.AddIpVersion(a, IpVersion);
        if (BindAddress.Trim().Length > 0) a.AddRange(["-B", BindAddress.Trim()]);
        if (ArgumentRules.TrySplit(ExtraArgs, out var extra)) a.AddRange(extra);
        if (forGui)
            a.AddRange(["--json-stream", "--forceflush", "--connect-timeout", ConnectTimeoutMs.ToString(CultureInfo.InvariantCulture)]);
        return a;
    }

    public string CommandLine()
    {
        var args = BuildArguments(false);
        if (args[1].Length == 0) args[1] = "<server>";
        return ArgumentRules.Join(args);
    }

    [GeneratedRegex(@"^\d+(\.\d+)?[KMGTkmgt]?(/\d+)?$")]
    private static partial Regex BitrateRegex();

    [GeneratedRegex(@"^\d+(\.\d+)?[KMGkmg]?$")]
    private static partial Regex SizeRegex();
}

/// <summary>Einstellungen für den Server-Modus (iperf3 -s).</summary>
public sealed class ServerOptions : ObservableObject
{
    int _port = 5201;
    string _bindAddress = "";
    IpVersion _ipVersion;
    bool _oneOff;
    string _extraArgs = "";

    public int Port { get => _port; set => Set(ref _port, value); }
    public string BindAddress { get => _bindAddress; set => Set(ref _bindAddress, value ?? ""); }
    public IpVersion IpVersion { get => _ipVersion; set => Set(ref _ipVersion, value); }
    public bool OneOff { get => _oneOff; set => Set(ref _oneOff, value); }
    public string ExtraArgs { get => _extraArgs; set => Set(ref _extraArgs, value ?? ""); }

    public string? Validate()
    {
        if (Port is < 1 or > 65535) return "Der Port muss zwischen 1 und 65535 liegen.";
        if (BindAddress.Trim().Length > 0 && !ArgumentRules.IsHost(BindAddress.Trim()))
            return "Die Bind-Adresse ist ungültig.";
        return ArgumentRules.ValidateExtra(ExtraArgs);
    }

    public List<string> BuildArguments(bool forGui)
    {
        var a = new List<string> { "-s", "-p", Port.ToString(CultureInfo.InvariantCulture) };
        if (OneOff) a.Add("-1");
        ArgumentRules.AddIpVersion(a, IpVersion);
        if (BindAddress.Trim().Length > 0) a.AddRange(["-B", BindAddress.Trim()]);
        if (ArgumentRules.TrySplit(ExtraArgs, out var extra)) a.AddRange(extra);
        if (forGui) a.Add("--forceflush");
        return a;
    }

    public string CommandLine() => ArgumentRules.Join(BuildArguments(false));
}

internal static class ArgumentRules
{
    // Optionen, die die Ausgabe umleiten oder den Modus wechseln – damit kann die GUI nichts mehr anzeigen.
    static readonly HashSet<string> Forbidden = new(StringComparer.Ordinal)
    {
        "-J", "--json", "--json-stream", "--logfile", "-D", "--daemon", "-s", "--server", "-c", "--client", "-h", "--help", "-v", "--version",
    };

    static readonly HashSet<char> ForbiddenShortFlags = ['J', 'D', 's', 'c', 'h', 'v'];
    // Kurzoptionen ohne eigenen Wert, die mit nachfolgenden Kurzoptionen gebündelt werden können (z. B. -4J)
    static readonly HashSet<char> BooleanShortFlags = ['4', '6', 'u', 'R', '1', 'd', 'V', 'Z', 'N'];
    static readonly char[] ForbiddenHostChars = ['"', '/', '\\', '?', '*', '<', '>', '|'];

    public static bool IsHost(string value) =>
        value.Length is > 0 and <= 253 &&
        !value.StartsWith('-') &&
        !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) &&
        value.IndexOfAny(ForbiddenHostChars) < 0;

    public static void AddIpVersion(List<string> a, IpVersion v)
    {
        if (v == IpVersion.V4) a.Add("-4");
        else if (v == IpVersion.V6) a.Add("-6");
    }

    public static string? ValidateExtra(string extra)
    {
        if (!TrySplit(extra, out var tokens)) return "Zusätzliche Argumente: Anführungszeichen sind nicht geschlossen.";
        foreach (var t in tokens)
        {
            var name = t.Split('=')[0];
            if (Forbidden.Contains(name)) return $"Zusätzliche Argumente: \"{name}\" wird von der GUI selbst gesteuert.";
            if (name.Length > 1 && name[0] == '-' && name[1] != '-')
            {
                for (var i = 1; i < name.Length; i++)
                {
                    if (ForbiddenShortFlags.Contains(name[i]))
                        return $"Zusätzliche Argumente: \"-{name[i]}\" wird von der GUI selbst gesteuert.";
                    if (!BooleanShortFlags.Contains(name[i])) break;
                }
            }
        }
        return null;
    }

    /// <summary>Teilt eine Befehlszeile an Leerzeichen; "…" fasst Teile zusammen, \" wird innerhalb von Anführungszeichen als " gelesen.</summary>
    public static bool TrySplit(string text, out List<string> tokens)
    {
        tokens = [];
        var current = new StringBuilder();
        bool inQuotes = false, hasToken = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length && text[i + 1] == '"')
            {
                current.Append('"');
                hasToken = true;
                i++;
                continue;
            }
            if (ch == '"') { inQuotes = !inQuotes; hasToken = true; continue; }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (hasToken) { tokens.Add(current.ToString()); current.Clear(); hasToken = false; }
                continue;
            }
            current.Append(ch);
            hasToken = true;
        }
        if (hasToken) tokens.Add(current.ToString());
        if (inQuotes) { tokens.Clear(); return false; }
        return true;
    }

    public static string Join(IEnumerable<string> args) =>
        "iperf3 " + string.Join(' ', args.Select(QuoteArg));

    static string QuoteArg(string a)
    {
        if (a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c == '"')) return a;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var ch in a)
        {
            if (ch == '\\') { backslashes++; continue; }
            if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
                continue;
            }
            if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
            sb.Append(ch);
        }
        if (backslashes > 0) sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
