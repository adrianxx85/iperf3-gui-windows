using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Iperf3Gui.Core;

public enum IperfSource { Custom, Managed, Bundled, SystemPath }

public sealed record IperfInstall(string ExePath, IperfSource Source, Version? Version, string VersionText)
{
    /// <summary>--json-stream gibt es ab iperf 3.17.</summary>
    public static readonly Version MinimumForGui = new(3, 17, 0);

    public bool SupportsJsonStream => Version is null || Version >= MinimumForGui;

    public string SourceText => Source switch
    {
        IperfSource.Custom => "Benutzerdefinierter Pfad",
        IperfSource.Managed => "Von iperf3 GUI aktualisiert",
        IperfSource.Bundled => "Mit iperf3 GUI installiert",
        _ => "Gefunden im Systempfad (PATH)",
    };
}

internal static partial class IperfLocator
{
    /// <summary>%LOCALAPPDATA%\Iperf3Gui – für Entwicklung/Tests per Umgebungsvariable IPERF3GUI_DATA umlenkbar.</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("IPERF3GUI_DATA") is { Length: > 0 } custom && Path.IsPathFullyQualified(custom)
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Iperf3Gui");

    /// <summary>Fester Ort der verwalteten Kopie – so bleibt auch eine pfadbasierte Firewall-Regel über Updates gültig.</summary>
    public static string ManagedDir => Path.Combine(DataDir, "iperf3");
    public static string ManagedExe => Path.Combine(ManagedDir, "iperf3.exe");

    /// <summary>Vom Installer mitgelieferte Kopie (Programme\iperf3 GUI\iperf3) – schreibgeschützt, Updates landen in <see cref="ManagedDir"/>.</summary>
    public static string BundledDir => Path.Combine(AppContext.BaseDirectory, "iperf3");
    public static string BundledExe => Path.Combine(BundledDir, "iperf3.exe");

    /// <summary>Alle iperf3.exe-Pfade, die zur GUI gehören (für die Firewall-Regel – inkl. zukünftiger Update-Kopie).</summary>
    public static IEnumerable<string> OwnExecutables()
    {
        yield return ManagedExe;
        if (File.Exists(BundledExe)) yield return BundledExe;
    }

    /// <summary>
    /// Reihenfolge: benutzerdefinierter Pfad, dann die neuere von aktualisierter und mitgelieferter Kopie, zuletzt PATH.
    /// </summary>
    public static async Task<IperfInstall?> LocateAsync(string? customPath, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return await ProbeAsync(customPath, IperfSource.Custom, token).ConfigureAwait(false);

        bool managed = File.Exists(ManagedExe), bundled = File.Exists(BundledExe);
        if (managed && bundled)
        {
            var managedTag = ReadInstalledVersion(ManagedDir);
            var bundledTag = ReadInstalledVersion(BundledDir);
            if (managedTag is not null && bundledTag is not null)
                return PreferManaged(managedTag, bundledTag)
                    ? await ProbeAsync(ManagedExe, IperfSource.Managed, token).ConfigureAwait(false)
                    : await ProbeAsync(BundledExe, IperfSource.Bundled, token).ConfigureAwait(false);
            // Ohne version.json entscheidet iperf3 --version
            var m = await ProbeAsync(ManagedExe, IperfSource.Managed, token).ConfigureAwait(false);
            var b = await ProbeAsync(BundledExe, IperfSource.Bundled, token).ConfigureAwait(false);
            return PreferManaged(m.Version, b.Version) ? m : b;
        }
        if (managed) return await ProbeAsync(ManagedExe, IperfSource.Managed, token).ConfigureAwait(false);
        if (bundled) return await ProbeAsync(BundledExe, IperfSource.Bundled, token).ConfigureAwait(false);
        if (FindOnPath() is string onPath)
            return await ProbeAsync(onPath, IperfSource.SystemPath, token).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Bei gleicher Version gewinnt die aktualisierte Kopie (stabiler Pfad für die Firewall). Eine neuere mitgelieferte
    /// Version – etwa nach einem GUI-Update – löst eine ältere aktualisierte Kopie ab.
    /// </summary>
    internal static bool PreferManaged(Version? managed, Version? bundled) =>
        bundled is null || (managed is not null && !IperfUpdater.IsNewer(bundled, managed));

    /// <summary>Liest die Version aus version.json (geschrieben vom Updater bzw. von build.ps1).</summary>
    internal static Version? ReadInstalledVersion(string dir)
    {
        try
        {
            var path = Path.Combine(dir, "version.json");
            if (!File.Exists(path)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("Tag", out var tag) && tag.ValueKind == System.Text.Json.JsonValueKind.String
                ? IperfUpdater.ParseTag(tag.GetString() ?? "")
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    static string? FindOnPath()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (!Path.IsPathFullyQualified(dir)) continue;
                var candidate = Path.Combine(dir, "iperf3.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    static async Task<IperfInstall> ProbeAsync(string exe, IperfSource source, CancellationToken token)
    {
        var (version, text) = await QueryVersionAsync(exe, token).ConfigureAwait(false);
        return new IperfInstall(exe, source, version, text);
    }

    public static async Task<(Version? Version, string Text)> QueryVersionAsync(string exe, CancellationToken token)
    {
        try
        {
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe) is { Length: > 0 } dir ? dir : Environment.CurrentDirectory,
            };
            start.ArgumentList.Add("--version");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Start fehlgeschlagen.");
            ChildProcessJob.Add(process);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                token.ThrowIfCancellationRequested();
                return (null, "Keine Antwort von iperf3 --version");
            }
            string text;
            try { text = (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)); }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return (null, "Keine Antwort von iperf3 --version");
            }
            var firstLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            return (ParseVersion(text), firstLine);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (null, "Nicht ausführbar: " + ex.Message);
        }
    }

    /// <summary>"iperf 3.22.1 (cJSON 1.7.15)" → 3.22.1</summary>
    internal static Version? ParseVersion(string text)
    {
        var m = VersionRegex().Match(text);
        if (!m.Success) return null;
        if (!int.TryParse(m.Groups[1].Value, out var major) || !int.TryParse(m.Groups[2].Value, out var minor))
            return null;
        var build = 0;
        if (m.Groups[3].Success && !int.TryParse(m.Groups[3].Value, out build)) return null;
        return new Version(major, minor, build);
    }

    [GeneratedRegex(@"iperf\s+(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionRegex();
}
