using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Iperf3Gui.Core;

public sealed record IperfRelease(Version Version, string Tag, string AssetName, Uri Download, string Sha256, long Size, DateTimeOffset? Published, Uri Page);

/// <summary>
/// Lädt aktuelle iperf3-Windows-Builds von GitHub (ar51an/iperf3-win-builds) und installiert sie in
/// %LOCALAPPDATA%\Iperf3Gui\iperf3. Jeder Download wird gegen den SHA-256-Digest geprüft, den GitHub für das Asset meldet.
/// </summary>
internal static partial class IperfUpdater
{
    public const string Repository = "ar51an/iperf3-win-builds";
    public const string RepositoryUrl = "https://github.com/" + Repository;
    const string LatestApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    const string DownloadPrefix = RepositoryUrl + "/releases/download/";
    const long MaxDownload = 64L * 1024 * 1024;
    const long MaxExtracted = 128L * 1024 * 1024;

    static readonly HttpClient Api = CreateClient(allowRedirect: false, TimeSpan.FromSeconds(15));
    // GitHub leitet Release-Downloads auf seinen Speicher (objects/release-assets.githubusercontent.com) um
    static readonly HttpClient Downloads = CreateClient(allowRedirect: true, TimeSpan.FromMinutes(5));

    static HttpClient CreateClient(bool allowRedirect, TimeSpan timeout)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = allowRedirect, UseCookies = false }) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Iperf3Gui");
        return client;
    }

    public static async Task<IperfRelease> GetLatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await Api.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("GitHub-Abfragelimit erreicht. Bitte später erneut versuchen.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub antwortete mit {(int)response.StatusCode} {response.ReasonPhrase}.");
        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return ParseRelease(json);
    }

    internal static IperfRelease ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("GitHub meldet keine reguläre iperf3-Version.");
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var version = ParseTag(tag) ?? throw new InvalidDataException($"Unbekanntes Versionsformat: \"{tag}\".");

        DateTimeOffset? published = release.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? when : null;
        var page = new Uri($"{RepositoryUrl}/releases/tag/{Uri.EscapeDataString(tag)}");

        // Standard-Build für Windows 10/11 x64 (ohne Authentifizierungs-Variante, nicht der Win7-Build)
        var wanted = $"iperf-{tag}-win64.zip";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            if (name != wanted) continue;
            if (asset.TryGetProperty("state", out var state) && state.GetString() != "uploaded")
                throw new InvalidDataException("Das Download-Paket ist auf GitHub noch nicht vollständig.");

            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || !Uri.TryCreate(url, UriKind.Absolute, out var download))
                throw new InvalidDataException("Unerwartete Download-Adresse.");

            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            if (!DigestRegex().IsMatch(digest))
                throw new InvalidDataException("GitHub liefert für das Paket keine SHA-256-Prüfsumme. Installation abgebrochen.");

            var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            return new IperfRelease(version, tag, name, download, digest["sha256:".Length..].ToLowerInvariant(), size, published, page);
        }
        throw new InvalidDataException($"Im Release {tag} fehlt das Paket \"{wanted}\".");
    }

    /// <summary>"3.22.1" bzw. "v3.22" → normalisierte Version mit drei Stellen.</summary>
    internal static Version? ParseTag(string tag)
    {
        var m = TagRegex().Match(tag);
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    public static bool IsNewer(Version candidate, Version? installed) =>
        installed is null || Normalize(candidate) > Normalize(installed);

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    public static Task InstallAsync(IperfRelease release, IProgress<double>? progress, CancellationToken token) =>
        InstallToAsync(release, IperfLocator.ManagedDir, progress, token);

    internal static async Task InstallToAsync(IperfRelease release, string targetDir, IProgress<double>? progress, CancellationToken token)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(targetDir))!;
        Directory.CreateDirectory(parent);
        var zipPath = Path.Combine(parent, "iperf3-download.tmp");
        var staging = targetDir + ".new";
        try
        {
            await DownloadAsync(release, zipPath, progress, token).ConfigureAwait(false);
            DeleteDirectory(staging);
            Extract(zipPath, staging);
            var info = JsonSerializer.Serialize(new { release.Tag, release.AssetName, release.Sha256, Source = release.Page.AbsoluteUri, InstalledAt = DateTimeOffset.Now },
                new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(staging, "version.json"), info, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Swap(staging, targetDir);
        }
        finally
        {
            try { File.Delete(zipPath); } catch (IOException) { }
            try { DeleteDirectory(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task DownloadAsync(IperfRelease release, string target, IProgress<double>? progress, CancellationToken token)
    {
        using var response = await Downloads.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Download fehlgeschlagen: {(int)response.StatusCode} {response.ReasonPhrase}.");
        var total = response.Content.Headers.ContentLength ?? release.Size;
        if (total > MaxDownload) throw new InvalidDataException("Das Download-Paket ist unerwartet groß.");

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                read += n;
                if (read > MaxDownload) throw new InvalidDataException("Das Download-Paket ist unerwartet groß.");
                sha.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                if (total > 0) progress?.Report(Math.Min(1, (double)read / total));
            }
        }
        var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
        if (!string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Prüfsumme stimmt nicht überein (erwartet {release.Sha256}, erhalten {hash}). Das Paket wurde verworfen.");
    }

    /// <summary>Übernimmt nur .exe/.dll aus der Wurzel (oder einem einzelnen Unterordner) des Archivs – ohne Pfade.</summary>
    internal static void Extract(string zipPath, string targetDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long totalSize = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/') || name.AsSpan().Count('/') > 1) continue;
            var slash = name.IndexOf('/');
            if (slash >= 0 && !IsPlainName(name[..slash])) continue;
            var fileName = name[(slash + 1)..];
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            if (ext is not (".exe" or ".dll")) continue;
            if (!IsPlainName(fileName)) continue;
            if (!files.TryAdd(fileName, entry)) throw new InvalidDataException($"Das Paket enthält \"{fileName}\" mehrfach.");
            totalSize += entry.Length;
        }
        if (!files.ContainsKey("iperf3.exe")) throw new InvalidDataException("Das Paket enthält keine iperf3.exe.");
        if (totalSize > MaxExtracted) throw new InvalidDataException("Das Paket ist entpackt unerwartet groß.");

        Directory.CreateDirectory(targetDir);
        foreach (var (fileName, entry) in files)
            entry.ExtractToFile(Path.Combine(targetDir, fileName), overwrite: false);
    }

    static bool IsPlainName(string name) =>
        name.Length > 0 && !name.StartsWith('.') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    static void Swap(string staging, string target)
    {
        var old = target + ".old";
        DeleteDirectory(old);
        if (Directory.Exists(target))
        {
            try { Directory.Move(target, old); }
            catch (IOException ex)
            {
                throw new IOException("Die vorhandene iperf3-Version ist noch in Benutzung. Bitte alle laufenden Tests und Server beenden.", ex);
            }
        }
        try { Directory.Move(staging, target); }
        catch
        {
            if (Directory.Exists(old) && !Directory.Exists(target)) Directory.Move(old, target);
            throw;
        }
        try { DeleteDirectory(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    [GeneratedRegex("^sha256:[0-9a-fA-F]{64}$")]
    private static partial Regex DigestRegex();

    [GeneratedRegex(@"^v?(\d+)\.(\d+)(?:\.(\d+))?$")]
    private static partial Regex TagRegex();
}
