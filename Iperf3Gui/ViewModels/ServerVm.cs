using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Iperf3Gui.Core;

namespace Iperf3Gui.ViewModels;

/// <summary>Server-Modus: iperf3 -s mit Textausgabe im Protokoll.</summary>
public sealed partial class ServerVm : ObservableObject
{
    readonly MainVm _main;
    IperfProcess? _process;
    string? _lastError;
    int _firewallCheckSeq;
    bool _isRunning, _firewallBusy, _firewallRuleExists;
    string _statusText = "Gestoppt", _lastClient = "–", _lastResult = "–", _firewallText = "Wird geprüft …";
    IReadOnlyList<string> _addresses = [];

    public ServerVm(MainVm main)
    {
        _main = main;
        Options.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CommandPreview));
        RefreshAddresses();
    }

    public event Action<string>? LogLine;
    public event Action? LogCleared;

    public ServerOptions Options => _main.Settings.Server;
    public string CommandPreview => Options.CommandLine();

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!Set(ref _isRunning, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            _main.OnRunningChanged();
        }
    }
    public bool IsIdle => !IsRunning;

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string LastClient { get => _lastClient; private set => Set(ref _lastClient, value); }
    public string LastResult { get => _lastResult; private set => Set(ref _lastResult, value); }
    public IReadOnlyList<string> Addresses { get => _addresses; private set => Set(ref _addresses, value); }
    public string FirewallText { get => _firewallText; private set => Set(ref _firewallText, value); }
    public bool FirewallRuleExists { get => _firewallRuleExists; private set => Set(ref _firewallRuleExists, value); }
    public bool FirewallBusy
    {
        get => _firewallBusy;
        private set { Set(ref _firewallBusy, value); OnPropertyChanged(nameof(CanEditFirewall)); }
    }
    public bool CanEditFirewall => !FirewallBusy;

    public string? Start()
    {
        if (IsRunning) return null;
        if (_main.Iperf.IsInstalling) return "iperf3 wird gerade aktualisiert. Bitte kurz warten.";
        var install = _main.Iperf.Install;
        if (install is null) return "iperf3 ist nicht installiert. Bitte im Reiter „iperf3“ herunterladen.";
        if (Options.Validate() is string invalid) return invalid;
        _main.SaveSettings();

        LogCleared?.Invoke();
        _lastError = null;
        LastClient = "–";
        LastResult = "–";
        var args = Options.BuildArguments(forGui: true);
        Log("> " + Options.CommandLine());
        var dispatcher = Application.Current.Dispatcher;
        try
        {
            _process = IperfProcess.Start(install.ExePath, args,
                line => dispatcher.BeginInvoke(() => OnLine(line, isError: false)),
                line => dispatcher.BeginInvoke(() => OnLine(line, isError: true)));
        }
        catch (Exception ex)
        {
            return "iperf3 konnte nicht gestartet werden: " + ex.Message;
        }
        IsRunning = true;
        StatusText = $"Startet auf Port {Options.Port} …";
        _ = WatchAsync(_process, dispatcher);
        return null;
    }

    public void Stop() => _process?.Stop();

    public void ClearLog() => LogCleared?.Invoke();

    async Task WatchAsync(IperfProcess process, Dispatcher dispatcher)
    {
        int code;
        try { code = await process.Completion; }
        catch (Exception) { code = -1; }
        if (dispatcher.HasShutdownStarted)
        {
            process.Dispose();
            return;
        }
        try { await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); }
        catch (TaskCanceledException)
        {
            process.Dispose();
            return;
        }
        _process = null;
        process.Dispose();
        IsRunning = false;
        if (process.StopRequested) StatusText = "Gestoppt";
        else if (code != 0) StatusText = "Fehler: " + (_lastError ?? $"iperf3 wurde mit Code {code} beendet.");
        else StatusText = "Beendet";
        Log(process.StopRequested ? "Server gestoppt." : $"iperf3 beendet (Code {code}).");
    }

    void OnLine(string line, bool isError)
    {
        if (line.Trim().Length == 0) return;
        Log(line);
        if (isError || line.TrimStart().StartsWith("iperf3: error", StringComparison.OrdinalIgnoreCase))
        {
            _lastError = line.Replace("iperf3: ", "").Trim();
            if (isError) StatusText = "Fehler: " + _lastError;
            return;
        }
        if (ListeningRegex().Match(line) is { Success: true } listen)
            StatusText = $"Wartet auf Verbindungen (Port {listen.Groups[1].Value})";
        else if (AcceptedRegex().Match(line) is { Success: true } accepted)
        {
            LastClient = $"{accepted.Groups[1].Value} um {DateTime.Now:HH:mm:ss}";
            StatusText = $"Test läuft mit {accepted.Groups[1].Value}";
        }
        else if (SummaryRegex().Match(line) is { Success: true } summary)
            LastResult = $"{summary.Groups[1].Value.Replace("bits/sec", "bit/s")} ({(summary.Groups[2].Value == "receiver" ? "empfangen" : "gesendet")})";
    }

    public void RefreshAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                {
                    var ip = a.Address;
                    if (ip.AddressFamily == AddressFamily.InterNetwork ||
                        (ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal))
                        list.Add($"{ip}  ({nic.Name})");
                }
            }
        }
        catch (NetworkInformationException) { }
        Addresses = list.Count > 0 ? list : ["Keine aktive Netzwerkverbindung gefunden"];
    }

    public async Task CheckFirewallAsync()
    {
        var seq = ++_firewallCheckSeq;
        var exe = _main.Iperf.Install?.ExePath;
        if (exe is null)
        {
            FirewallRuleExists = false;
            FirewallText = "iperf3 ist noch nicht installiert.";
            return;
        }
        var exists = await Task.Run(() => Firewall.RuleCovers(exe));
        if (seq != _firewallCheckSeq) return;
        FirewallRuleExists = exists;
        FirewallText = exists
            ? $"Regel „{Firewall.RuleName}“ gibt die verwendete iperf3.exe frei."
            : "Keine Firewall-Regel für die verwendete iperf3.exe. Ohne Regel fragt Windows beim ersten Serverstart nach.";
    }

    /// <returns>Fehlermeldung oder null.</returns>
    public async Task<string?> AllowFirewallAsync()
    {
        var install = _main.Iperf.Install;
        if (install is null) return "iperf3 ist nicht installiert.";
        FirewallBusy = true;
        try
        {
            // Mitgelieferte und aktualisierte Kopie gleich mit freigeben, damit ein Update die Regel nicht aushebelt
            var ok = await Firewall.RequestAllowAsync(IperfLocator.OwnExecutables().Prepend(install.ExePath));
            await CheckFirewallAsync();
            return ok ? null : "Die Firewall-Regel wurde nicht angelegt (Abfrage abgelehnt oder netsh fehlgeschlagen).";
        }
        catch (Exception ex)
        {
            return "Firewall-Regel konnte nicht angelegt werden: " + ex.Message;
        }
        finally { FirewallBusy = false; }
    }

    void Log(string line) => LogLine?.Invoke(line);

    [GeneratedRegex(@"Server listening on (\d+)")]
    internal static partial Regex ListeningRegex();

    [GeneratedRegex(@"Accepted connection from ([^,]+), port (\d+)")]
    internal static partial Regex AcceptedRegex();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?\s+[KMGT]?bits/sec).*\b(sender|receiver)\s*$")]
    internal static partial Regex SummaryRegex();
}
