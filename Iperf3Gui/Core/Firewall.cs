using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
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

    static readonly string ManagedSuffix = Path.Combine("Iperf3Gui", "iperf3", "iperf3.exe");
    static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");

    /// <summary>true, wenn eine aktive eingehende Allow-Regel mit unserem Namen genau diese iperf3.exe freigibt.</summary>
    public static bool RuleCovers(string exe)
    {
        string fullExe;
        try { fullExe = Path.GetFullPath(exe); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }

        // Bevorzugt über Windows-Firewall-COM-API: sprachunabhängig und prüft Aktiviert + Eingehend + Zulassen
        if (RuleCoversViaCom(fullExe) is bool covered) return covered;

        // Fallback: netsh
        try
        {
            var (code, output) = RunNetsh(["advfirewall", "firewall", "show", "rule", "name=" + RuleName, "verbose"]);
            return code == 0 && output.Contains(fullExe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }

    static bool? RuleCoversViaCom(string fullExe)
    {
        object? policyObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null) return null;
            policyObj = Activator.CreateInstance(type);
            if (policyObj is null) return null;
            dynamic policy = policyObj;
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    if (!string.Equals((string?)rule.Name, RuleName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!(bool)rule.Enabled) continue;
                    if ((int)rule.Direction != 1 /* NET_FW_RULE_DIR_IN */) continue;
                    if ((int)rule.Action != 1 /* NET_FW_ACTION_ALLOW */) continue;
                    var app = (string?)rule.ApplicationName;
                    if (string.IsNullOrWhiteSpace(app)) continue;
                    var expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(app));
                    if (string.Equals(expanded, fullExe, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception ex) when (ex is COMException or ArgumentException or NotSupportedException) { }
            }
            return false;
        }
        catch (Exception) { return null; }
        finally
        {
            if (policyObj is not null && Marshal.IsComObject(policyObj)) Marshal.FinalReleaseComObject(policyObj);
        }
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

    /// <summary>
    /// Prüft, ob ein Pfad im erhöhten Prozess für die Firewall-Regel akzeptiert wird:
    /// existierende iperf3.exe ODER der bekannte Zielpfad für zukünftige Updates (%LOCALAPPDATA%\Iperf3Gui\iperf3\iperf3.exe).
    /// </summary>
    internal static bool IsValidElevatedPath(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe)) return false;
        string full;
        try { full = Path.GetFullPath(exe); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (!string.Equals(Path.GetFileName(full), "iperf3.exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (File.Exists(full)) return true;
        // Auch wenn noch kein Update geladen wurde, darf der zukünftige Update-Pfad bereits freigegeben werden
        return full.EndsWith(Path.DirectorySeparatorChar + ManagedSuffix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(full, Path.GetFullPath(IperfLocator.ManagedExe), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Läuft im erhöhten Prozess: ersetzt die Regeln durch je eine für jede angegebene iperf3.exe.</summary>
    public static int RunElevated(string[] args)
    {
        var exes = args.Skip(1).ToList();
        if (exes.Count is 0 or > 4) return 2;
        foreach (var exe in exes)
        {
            if (!IsValidElevatedPath(exe)) return 3;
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
