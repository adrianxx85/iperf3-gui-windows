using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using Iperf3Gui.Core;

namespace Iperf3Gui.ViewModels;

/// <summary>Client-Test: startet iperf3 -c, wertet --json-stream live aus und legt das Ergebnis im Verlauf ab.</summary>
public sealed class ClientVm : ObservableObject
{
    readonly MainVm _main;
    readonly DispatcherTimer _timer;
    readonly List<double> _up = [], _down = [];

    IperfProcess? _process;
    JsonStreamParser? _parser;
    TestResult? _result;
    EndSummary? _end;
    string? _error, _lastStdErr;
    DateTime? _connectedAt;
    long _retransmits;
    long? _lastRetransmits;
    double? _jitter, _lost;

    bool _isRunning;
    bool? _lastRunIsUdp;
    double _progress, _durationHint = 10;
    string _statusText = "Bereit", _elapsedText = "–";
    string _upValue = "–", _upSub = "", _downValue = "–", _downSub = "", _metricValue = "–", _metricSub = "";

    public ClientVm(MainVm main)
    {
        _main = main;
        RecentHosts = new ObservableCollection<string>(main.Settings.RecentHosts);
        Options.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CommandPreview), nameof(IsUdp), nameof(MetricTitle));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => UpdateElapsed();
        ResetDisplay();
    }

    public event Action<string>? LogLine;
    public event Action? LogCleared;

    public ClientOptions Options => _main.Settings.Client;
    public ObservableCollection<string> RecentHosts { get; }
    public ObservableCollection<IntervalSample> Samples { get; } = [];

    public bool ShowAdvanced
    {
        get => _main.Settings.ShowAdvanced;
        set { _main.Settings.ShowAdvanced = value; OnPropertyChanged(); }
    }

    public string CommandPreview => Options.CommandLine();
    public bool IsUdp => Options.Protocol == Protocol.Udp;
    bool MetricIsUdp => _lastRunIsUdp ?? IsUdp;
    public string MetricTitle => MetricIsUdp ? "Jitter · Verlust" : "Retransmits";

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

    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public double DurationHint { get => _durationHint; private set => Set(ref _durationHint, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value); }
    public string UpValue { get => _upValue; private set => Set(ref _upValue, value); }
    public string UpSub { get => _upSub; private set => Set(ref _upSub, value); }
    public string DownValue { get => _downValue; private set => Set(ref _downValue, value); }
    public string DownSub { get => _downSub; private set => Set(ref _downSub, value); }
    public string MetricValue { get => _metricValue; private set => Set(ref _metricValue, value); }
    public string MetricSub { get => _metricSub; private set => Set(ref _metricSub, value); }

    /// <returns>Fehlermeldung oder null, wenn der Test gestartet wurde.</returns>
    public string? Start()
    {
        if (IsRunning) return null;
        if (_main.Iperf.IsInstalling) return "iperf3 wird gerade aktualisiert. Bitte kurz warten.";
        var install = _main.Iperf.Install;
        if (install is null) return "iperf3 ist nicht installiert. Bitte im Reiter „iperf3“ herunterladen.";
        if (!install.SupportsJsonStream) return _main.Iperf.VersionWarning;
        if (Options.Validate() is string invalid) return invalid;

        _main.Settings.RememberHost(Options.Host);
        RecentHosts.Clear();
        foreach (var h in _main.Settings.RecentHosts) RecentHosts.Add(h);
        _main.SaveSettings();

        var options = Options.Copy();
        options.Host = options.Host.Trim();
        _lastRunIsUdp = options.Protocol == Protocol.Udp;
        OnPropertyChanged(nameof(MetricTitle));
        ResetRun(options);
        _result = new TestResult
        {
            Timestamp = DateTimeOffset.Now,
            Options = options,
            Command = options.CommandLine(),
            IperfVersion = install.Version?.ToString(),
        };
        _parser = new JsonStreamParser(options.Direction == Direction.Download, options.Direction == Direction.Bidir);
        Log("> " + _result.Command);

        var dispatcher = Application.Current.Dispatcher;
        try
        {
            _process = IperfProcess.Start(install.ExePath, options.BuildArguments(forGui: true),
                line => dispatcher.BeginInvoke(() => OnStdOut(line)),
                line => dispatcher.BeginInvoke(() => OnStdErr(line)));
        }
        catch (Exception ex)
        {
            _result = null;
            StatusText = "Start fehlgeschlagen";
            return "iperf3 konnte nicht gestartet werden: " + ex.Message;
        }

        IsRunning = true;
        StatusText = $"Verbinde mit {Format.HostPort(options.Host, options.Port)} …";
        _timer.Start();
        _ = WatchAsync(_process, dispatcher);
        return null;
    }

    public void Stop()
    {
        if (_process is null) return;
        StatusText = "Wird abgebrochen …";
        _process.Stop();
    }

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
        // Noch eingereihte Ausgabezeilen zuerst verarbeiten
        try { await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); }
        catch (TaskCanceledException)
        {
            process.Dispose();
            return;
        }
        Finish(process, code);
    }

    void OnStdOut(string line)
    {
        if (_parser is null || _result is null) return;
        switch (_parser.Parse(line))
        {
            case null:
                if (line.Trim().Length > 0) Log(line);
                break;
            case StartEvent s:
                _connectedAt = DateTime.UtcNow;
                _result.ConnectedTo = s.ConnectedTo;
                if (s.Protocol is not null)
                {
                    _lastRunIsUdp = string.Equals(s.Protocol, "UDP", StringComparison.OrdinalIgnoreCase);
                    OnPropertyChanged(nameof(MetricTitle));
                }
                if (s.Version is not null) Log(s.Version);
                if (s.ConnectedTo is not null) Log("Verbunden: " + s.ConnectedTo);
                StatusText = "Test läuft";
                break;
            case IntervalEvent i:
                AddSample(i.Sample);
                break;
            case EndEvent e:
                _end = e.Summary;
                break;
            case ErrorEvent err:
                _error = err.Message;
                Log("Fehler: " + err.Message);
                break;
        }
    }

    void OnStdErr(string line)
    {
        if (line.Trim().Length == 0) return;
        _lastStdErr = line.Trim();
        Log(line);
    }

    void AddSample(IntervalSample s)
    {
        Samples.Add(s);
        if (!s.Omitted)
        {
            if (s.UpBps is double u) _up.Add(u);
            if (s.DownBps is double d) _down.Add(d);
            if (s.Retransmits is long r) _retransmits += r;
        }
        _lastRetransmits = s.Retransmits;
        if (s.JitterMs is not null) _jitter = s.JitterMs;
        if (s.LostPercent is not null) _lost = s.LostPercent;

        UpValue = Format.Bitrate(s.UpBps);
        DownValue = Format.Bitrate(s.DownBps);
        UpSub = Stats(_up);
        DownSub = Stats(_down);
        UpdateMetric(_retransmits, _jitter, _lost, live: true);
        Progress = DurationHint > 0 ? Math.Max(Progress, Math.Min(1, s.End / DurationHint)) : 0;

        var parts = new List<string> { $"[{s.Start,6:0.0} – {s.End,6:0.0} s]" };
        if (s.UpBps is not null) parts.Add("↑ " + Format.Bitrate(s.UpBps).PadLeft(14));
        if (s.DownBps is not null) parts.Add("↓ " + Format.Bitrate(s.DownBps).PadLeft(14));
        if (s.Retransmits is not null) parts.Add($"Retr {s.Retransmits}");
        if (s.JitterMs is not null) parts.Add("Jitter " + Format.Milliseconds(s.JitterMs));
        if (s.LostPercent is not null) parts.Add("Verlust " + Format.Percent(s.LostPercent));
        if (s.Omitted) parts.Add("(Omit)");
        Log(string.Join("   ", parts));
    }

    void Finish(IperfProcess process, int exitCode)
    {
        _timer.Stop();
        var result = _result;
        _process = null;
        _result = null;
        process.Dispose();
        IsRunning = false;
        if (result is null) return;

        result.Aborted = process.StopRequested;
        result.Intervals = Samples.ToList();
        if (_end is EndSummary end && !process.StopRequested)
        {
            result.UpBps = end.UpBps;
            result.DownBps = end.DownBps;
            result.Retransmits = end.Retransmits;
            result.JitterMs = end.JitterMs;
            result.LostPercent = end.LostPercent;
            result.CpuLocal = end.CpuLocal;
            result.CpuRemote = end.CpuRemote;
        }
        else
        {
            result.UpBps = _up.Count > 0 ? _up.Average() : null;
            result.DownBps = _down.Count > 0 ? _down.Average() : null;
            result.Retransmits = Samples.Any(x => !x.Omitted && x.Retransmits is not null) ? _retransmits : null;
            result.JitterMs = _jitter;
            result.LostPercent = _lost;
        }
        if (_error is null && exitCode != 0 && !process.StopRequested)
            _error = _lastStdErr ?? $"iperf3 wurde mit Code {exitCode} beendet.";
        result.Error = _error;

        if (result.UpBps is not null) { UpValue = Format.Bitrate(result.UpBps); UpSub = "Ergebnis" + MaxText(_up); }
        if (result.DownBps is not null) { DownValue = Format.Bitrate(result.DownBps); DownSub = "Ergebnis" + MaxText(_down); }
        UpdateMetric(result.Retransmits, result.JitterMs, result.LostPercent, live: false);
        if (!result.Aborted && result.Error is null) Progress = 1;

        if (result.Error is not null) StatusText = "Fehler: " + result.Error;
        else if (result.Aborted) StatusText = "Abgebrochen";
        else StatusText = "Abgeschlossen";

        Log("");
        if (result.Error is null)
        {
            Log(result.Aborted ? "Abgebrochen – Durchschnitt bis zum Abbruch:" : "Ergebnis (gemessen beim Empfänger):");
            if (result.UpBps is not null) Log("  Upload    " + Format.Bitrate(result.UpBps));
            if (result.DownBps is not null) Log("  Download  " + Format.Bitrate(result.DownBps));
            Log("  " + result.QualityText);
            if (result.CpuLocal is not null || result.CpuRemote is not null) Log("  CPU " + result.CpuText);
        }

        if (result.Intervals.Count > 0 || result.Error is not null)
            _main.History.Add(result);
    }

    void ResetRun(ClientOptions options)
    {
        LogCleared?.Invoke();
        Samples.Clear();
        _up.Clear();
        _down.Clear();
        _end = null;
        _error = null;
        _lastStdErr = null;
        _connectedAt = null;
        _retransmits = 0;
        _lastRetransmits = null;
        _jitter = _lost = null;
        Progress = 0;
        DurationHint = options.Duration + options.Omit;
        ResetDisplay();
    }

    void ResetDisplay()
    {
        UpValue = DownValue = "–";
        UpSub = DownSub = "";
        MetricValue = "–";
        MetricSub = "";
        ElapsedText = "–";
    }

    void UpdateMetric(long? retransmits, double? jitter, double? lost, bool live)
    {
        if (MetricIsUdp)
        {
            MetricValue = Format.Milliseconds(jitter);
            MetricSub = "Verlust " + Format.Percent(lost);
        }
        else
        {
            MetricValue = retransmits?.ToString() ?? "–";
            MetricSub = live && _lastRetransmits is not null ? $"letztes Intervall: {_lastRetransmits}" : live ? "" : "gesamt";
        }
    }

    void UpdateElapsed()
    {
        if (_connectedAt is not DateTime t) { ElapsedText = "…"; return; }
        var elapsed = (DateTime.UtcNow - t).TotalSeconds;
        ElapsedText = $"{Math.Min(elapsed, DurationHint):0} / {DurationHint:0} s";
        Progress = Math.Max(Progress, Math.Min(1, elapsed / Math.Max(1, DurationHint)));
    }

    static string Stats(List<double> values) =>
        values.Count == 0 ? "" : $"Ø {Format.Bitrate(values.Average())} · max {Format.Bitrate(values.Max())}";

    static string MaxText(List<double> values) => values.Count == 0 ? "" : $" · max {Format.Bitrate(values.Max())}";

    void Log(string line) => LogLine?.Invoke(line);
}
