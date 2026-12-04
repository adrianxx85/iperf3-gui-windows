using System.ComponentModel;
using System.Diagnostics;
using Iperf3Gui.Core;

namespace Iperf3Gui.ViewModels;

/// <summary>Installierte iperf3-Version, Update-Prüfung und Installation.</summary>
public sealed class IperfVm(MainVm main) : ObservableObject
{
    IperfInstall? _install;
    IperfRelease? _latest;
    bool _isChecking, _isInstalling, _isLocating = true;
    double _progress;
    string _statusText = "";
    CancellationTokenSource? _cts;

    public IperfInstall? Install
    {
        get => _install;
        private set
        {
            Set(ref _install, value);
            OnPropertyChanged(nameof(IsInstalled), nameof(IsMissing), nameof(VersionText), nameof(PathText), nameof(SourceText),
                nameof(HeaderText), nameof(UpdateAvailable), nameof(ShowUpdateBanner), nameof(ShowMissingBanner), nameof(BannerText),
                nameof(InstallButtonText), nameof(VersionWarning), nameof(HasVersionWarning), nameof(CustomPathWarning), nameof(HasCustomPathWarning));
        }
    }

    public IperfRelease? Latest
    {
        get => _latest;
        private set
        {
            Set(ref _latest, value);
            OnPropertyChanged(nameof(LatestText), nameof(UpdateAvailable), nameof(ShowUpdateBanner), nameof(BannerText), nameof(InstallButtonText));
        }
    }

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (!Set(ref _isChecking, value)) return;
            OnBusyChanged();
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (!Set(ref _isInstalling, value)) return;
            OnBusyChanged();
        }
    }

    public bool IsBusy => _isChecking || _isInstalling;
    public bool ProgressIndeterminate => _isChecking || (_isInstalling && _progress <= 0);

    public double Progress
    {
        get => _progress;
        private set
        {
            if (!Set(ref _progress, value)) return;
            OnPropertyChanged(nameof(ProgressIndeterminate));
        }
    }

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public bool IsInstalled => Install is not null;
    public bool IsMissing => Install is null;
    public bool ShowMissingBanner => Install is null && !_isLocating;
    public bool UpdateAvailable => Latest is not null && IperfUpdater.IsNewer(Latest.Version, Install?.Version);
    // Bei einem eigenen Pfad entscheidet der Benutzer selbst; dann nur im Reiter „iperf3“ hinweisen.
    public bool ShowUpdateBanner => UpdateAvailable && Install is not null && Install.Source != IperfSource.Custom;
    public bool CanInstall => !IsBusy && !main.AnyRunning;
    public bool CanCheck => !IsBusy;
    public bool HasCustomPath => !string.IsNullOrWhiteSpace(main.Settings.CustomIperfPath);
    public bool HasCustomPathWarning => HasCustomPath && !_isLocating && Install?.Source != IperfSource.Custom;
    public string CustomPathWarning => HasCustomPathWarning
        ? $"Benutzerdefinierter Pfad wurde nicht gefunden ({main.Settings.CustomIperfPath}). Es wird stattdessen die automatische Suche verwendet."
        : "";

    public string VersionText => Install is null ? "nicht installiert" : Install.Version?.ToString() ?? Install.VersionText;
    public string PathText => Install?.ExePath ?? "–";
    public string SourceText => Install?.SourceText ?? "–";
    public string HeaderText => _isLocating ? "iperf3 wird gesucht …" : Install is null ? "iperf3 fehlt" : $"iperf3 {VersionText}";

    public string LatestText => Latest is null ? "noch nicht geprüft"
        : $"{Latest.Version}" + (Latest.Published is DateTimeOffset p ? $" (veröffentlicht am {p.ToLocalTime():dd.MM.yyyy})" : "");

    public string BannerText => Install is null
        ? "iperf3 wurde nicht gefunden. Die GUI kann die aktuelle Windows-Version automatisch herunterladen."
        : $"iperf3 {Latest?.Version} ist verfügbar (installiert: {VersionText}).";

    public string InstallButtonText => Install is null ? "iperf3 herunterladen" : UpdateAvailable ? $"Auf {Latest!.Version} aktualisieren" : "Neu installieren";

    public string VersionWarning => Install is { SupportsJsonStream: false }
        ? $"Diese iperf3-Version ist zu alt für Live-Messwerte (mindestens {IperfInstall.MinimumForGui.ToString(2)} nötig). Bitte aktualisieren."
        : "";
    public bool HasVersionWarning => VersionWarning.Length > 0;

    public bool CheckOnStart
    {
        get => main.Settings.CheckUpdatesOnStart;
        set { main.Settings.CheckUpdatesOnStart = value; main.SaveSettings(); OnPropertyChanged(); }
    }

    internal void OnRunningChanged() => OnPropertyChanged(nameof(CanInstall));

    void OnBusyChanged() =>
        OnPropertyChanged(nameof(IsBusy), nameof(ProgressIndeterminate), nameof(CanInstall), nameof(CanCheck), nameof(ShowMissingBanner));

    public async Task RefreshAsync()
    {
        _isLocating = true;
        OnPropertyChanged(nameof(HeaderText), nameof(ShowMissingBanner), nameof(HasCustomPathWarning), nameof(CustomPathWarning));
        try
        {
            Install = await Task.Run(() => IperfLocator.LocateAsync(main.Settings.CustomIperfPath, CancellationToken.None));
        }
        finally
        {
            _isLocating = false;
            OnPropertyChanged(nameof(HeaderText), nameof(ShowMissingBanner), nameof(HasCustomPath), nameof(HasCustomPathWarning), nameof(CustomPathWarning));
        }
    }

    /// <param name="silent">Beim Programmstart: Fehler nur leise im Statustext melden.</param>
    public async Task CheckAsync(bool silent)
    {
        if (IsBusy) return;
        IsChecking = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        StatusText = "Suche nach neuer iperf3-Version …";
        try
        {
            Latest = await IperfUpdater.GetLatestAsync(token);
            StatusText = UpdateAvailable
                ? (Install is null ? $"iperf3 {Latest.Version} kann installiert werden." : $"Update auf {Latest.Version} verfügbar.")
                : "iperf3 ist aktuell.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StatusText = "Update-Prüfung abgebrochen.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            StatusText = (silent ? "Update-Prüfung nicht möglich: " : "Fehler: ") + Describe(ex);
        }
        finally
        {
            IsChecking = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <returns>Fehlermeldung oder null.</returns>
    public async Task<string?> InstallLatestAsync()
    {
        if (main.AnyRunning) return "Bitte zuerst laufende Tests und den Server beenden.";
        if (IsBusy) return null;
        if (Latest is null)
        {
            await CheckAsync(silent: false);
            if (Latest is null) return StatusText;
            if (main.AnyRunning) return "Bitte zuerst laufende Tests und den Server beenden.";
        }
        var release = Latest;
        IsInstalling = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        StatusText = $"Lade iperf3 {release.Version} herunter …";
        try
        {
            var progress = new Progress<double>(p => Progress = p);
            await Task.Run(() => IperfUpdater.InstallAsync(release, progress, token));
            StatusText = $"iperf3 {release.Version} wurde installiert (SHA-256 geprüft).";
            await RefreshAsync();
            if (Install?.Source == IperfSource.Custom)
                StatusText += " Aktiv bleibt dein benutzerdefinierter Pfad – zum Verwenden „Zurücksetzen“ wählen.";
            return null;
        }
        catch (OperationCanceledException)
        {
            StatusText = "Installation abgebrochen.";
            return null;
        }
        catch (Exception ex)
        {
            StatusText = "Installation fehlgeschlagen: " + Describe(ex);
            return StatusText;
        }
        finally
        {
            IsInstalling = false;
            Progress = 0;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelInstall()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public async Task<string?> SetCustomPathAsync(string? path)
    {
        if (main.AnyRunning) return "Bitte zuerst laufende Tests und den Server beenden.";
        if (IsBusy) return "Bitte warten, bis die aktuelle Aktion abgeschlossen ist.";
        main.Settings.CustomIperfPath = string.IsNullOrWhiteSpace(path) ? null : path;
        main.SaveSettings();
        await RefreshAsync();
        StatusText = Install is null ? "" : $"Verwende {Install.ExePath}";
        return null;
    }

    public string? OpenFolder()
    {
        var dir = Install is not null ? Path.GetDirectoryName(Install.ExePath) : IperfLocator.DataDir;
        if (string.IsNullOrEmpty(dir)) return null;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return "Ordner konnte nicht geöffnet werden: " + ex.Message;
        }
    }

    static string Describe(Exception ex) => ex switch
    {
        HttpRequestException => "Keine Verbindung zu GitHub (" + ex.Message + ")",
        TaskCanceledException => "Zeitüberschreitung bei der Verbindung zu GitHub.",
        _ => ex.Message,
    };
}
