using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Iperf3Gui.Core;

/// <summary>
/// Eingehende Firewall-Regeln für iperf3 im Server-Modus. Das Anlegen braucht Adminrechte: Die GUI startet sich dazu
/// selbst erhöht mit <see cref="Switch"/> und ruft netsh auf. Alle Regeln tragen denselben Namen – eine je iperf3.exe
/// (mitgelieferte und aktualisierte Kopie), damit ein Update die Freigabe nicht verliert.
/// </summary>
internal static class Firewall
{
    public const string RuleName = "iperf3 (iperf3 GUI)";
    public const string Switch = "/firewall-allow";

    static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");

    /// <summary>true, wenn eine Regel mit unserem Namen genau diese iperf3.exe freigibt.</summary>
    public static bool RuleCovers(string exe)
    {
        try
        {
            var (code, output) = RunNetsh(["advfirewall", "firewall", "show", "rule", "name=" + RuleName, "verbose"]);
            // Die Beschriftungen sind lokalisiert, der Programmpfad nicht.
            return code == 0 && output.Contains(Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }

    /// <returns>true bei Erfolg; false, wenn die UAC-Abfrage abgelehnt wurde oder netsh fehlschlug.</returns>
    public static async Task<bool> RequestAllowAsync(IEnumerable<string> iperfExes)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Programmpfad unbekannt.");
        var start = new ProcessStartInfo(self)
        {
            UseShellExecute = true,
            Verb = "runas",
            // Windows-Pfade können keine Anführungszeichen enthalten
            Arguments = Switch + string.Concat(iperfExes.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => $" \"{p}\"")),
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // vom Benutzer abgebrochen
        {
            return false;
        }
    }

    /// <summary>Läuft im erhöhten Prozess: ersetzt die Regeln durch je eine für jede angegebene iperf3.exe.</summary>
    public static int RunElevated(string[] args)
    {
        var exes = args.Skip(1).ToList();
        if (exes.Count is 0 or > 4) return 2;
        foreach (var exe in exes)
        {
            if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe) ||
                !string.Equals(Path.GetFileName(exe), "iperf3.exe", StringComparison.OrdinalIgnoreCase))
                return 3;
        }
        RunNetsh(["advfirewall", "firewall", "delete", "rule", "name=" + RuleName]);
        var result = 0;
        foreach (var exe in exes)
        {
            var (code, _) = RunNetsh(["advfirewall", "firewall", "add", "rule", "name=" + RuleName, "dir=in", "action=allow",
                "program=" + Path.GetFullPath(exe), "enable=yes", "profile=any"]);
            if (code != 0) result = code;
        }
        return result;
    }

    static (int Code, string Output) RunNetsh(IEnumerable<string> args)
    {
        // netsh schreibt in der OEM-Codepage (z. B. 850) – sonst stimmen Umlaute in Pfaden nicht
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var start = new ProcessStartInfo(Netsh)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oem,
            StandardErrorEncoding = oem,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("netsh konnte nicht gestartet werden.");
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + stderr.GetAwaiter().GetResult());
    }
}
