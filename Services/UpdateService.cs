using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace SessionGuard.Services;

public sealed record UpdateCheckResult(
    string Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? PublishedAt,
    string Message);

public readonly struct SemVer : IComparable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }

    public SemVer(int major, int minor, int patch, string? prerelease = null)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = string.IsNullOrEmpty(prerelease) ? null : prerelease;
    }

    public int CompareTo(SemVer other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        bool thisHasPre = !string.IsNullOrEmpty(Prerelease);
        bool otherHasPre = !string.IsNullOrEmpty(other.Prerelease);

        if (!thisHasPre && !otherHasPre) return 0;
        if (!thisHasPre) return 1;
        if (!otherHasPre) return -1;

        string[] aParts = Prerelease!.Split('.');
        string[] bParts = other.Prerelease!.Split('.');
        int count = Math.Min(aParts.Length, bParts.Length);

        for (int i = 0; i < count; i++)
        {
            string a = aParts[i];
            string b = bParts[i];
            bool aNum = IsAsciiDigits(a);
            bool bNum = IsAsciiDigits(b);

            if (aNum && bNum)
            {
                cmp = CompareNumericIdentifiers(a, b);
            }
            else if (aNum)
            {
                return -1;
            }
            else if (bNum)
            {
                return 1;
            }
            else
            {
                cmp = StringComparer.Ordinal.Compare(a, b);
            }

            if (cmp != 0) return cmp;
        }

        return aParts.Length.CompareTo(bParts.Length);
    }

    private static bool IsAsciiDigits(string s)
    {
        if (s.Length == 0) return false;
        foreach (char c in s)
        {
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static int CompareNumericIdentifiers(string a, string b)
    {
        string aTrim = a.TrimStart('0');
        string bTrim = b.TrimStart('0');
        if (aTrim.Length == 0) aTrim = "0";
        if (bTrim.Length == 0) bTrim = "0";

        int lenCmp = aTrim.Length.CompareTo(bTrim.Length);
        return lenCmp != 0 ? lenCmp : StringComparer.Ordinal.Compare(aTrim, bTrim);
    }

    public override string ToString()
        => string.IsNullOrEmpty(Prerelease)
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}

public static class UpdateService
{
    public const string DefaultGitHubRepo = "ismimberkay/session-guard";

    public const string StatusUpToDate = "up_to_date";
    public const string StatusUpdateAvailable = "update_available";
    public const string StatusNoRelease = "no_release";
    public const string StatusError = "error";

    private const int MaxResponseBytes = 512 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly HttpClient SharedClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = RequestTimeout
        };
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SessionGuard", GetCurrentVersion()));
        return client;
    }

    public static string GetCurrentVersion()
    {
        var assembly = typeof(UpdateService).Assembly;

        var infoAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(infoAttr?.InformationalVersion))
        {
            string raw = infoAttr.InformationalVersion.Trim();
            int plusIdx = raw.IndexOf('+');
            if (plusIdx >= 0) raw = raw[..plusIdx];
            if (raw.StartsWith('v') || raw.StartsWith('V')) raw = raw[1..];
            if (TryParseSemVer(raw, out var parsedInfo))
                return parsedInfo.ToString();
        }

        var ver = assembly.GetName().Version;
        if (ver == null) return "0.0.0";

        int major = Math.Max(0, ver.Major);
        int minor = Math.Max(0, ver.Minor);
        int build = Math.Max(0, ver.Build);
        return ver.Revision > 0
            ? $"{major}.{minor}.{build}.{ver.Revision}"
            : $"{major}.{minor}.{build}";
    }

    public static bool TryParseSemVer(string? raw, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
        {
            string meta = s[(plusIdx + 1)..];
            if (meta.Length == 0) return false;
            s = s[..plusIdx];
        }

        string core;
        string? prerelease = null;
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            core = s[..dashIdx];
            prerelease = s[(dashIdx + 1)..];
            if (!IsValidPrerelease(prerelease)) return false;
        }
        else
        {
            core = s;
        }

        string[] parts = core.Split('.');
        if (parts.Length != 3) return false;

        if (!TryParseNonNegativeInt(parts[0], out int major) ||
            !TryParseNonNegativeInt(parts[1], out int minor) ||
            !TryParseNonNegativeInt(parts[2], out int patch))
        {
            return false;
        }

        version = new SemVer(major, minor, patch, prerelease);
        return true;
    }

    public static bool IsNewerVersion(string? current, string? latest)
    {
        if (!TryParseSemVer(current, out var currentVer) ||
            !TryParseSemVer(latest, out var latestVer))
        {
            return false;
        }

        return latestVer.CompareTo(currentVer) > 0;
    }

    public static string? SanitizeReleaseUrl(string? url, string repo = DefaultGitHubRepo)
    {
        if (string.IsNullOrEmpty(url) || !IsValidRepo(repo)) return null;
        if (HasForbiddenChars(url)) return null;
        if (url.Contains("..", StringComparison.Ordinal)) return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (!uri.IsDefaultPort) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return null;

        string path = uri.AbsolutePath;
        if (path.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("%40", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string decodedPath;
        try
        {
            decodedPath = Uri.UnescapeDataString(path);
        }
        catch
        {
            return null;
        }

        if (HasForbiddenChars(decodedPath) || decodedPath.Contains("..", StringComparison.Ordinal))
            return null;

        string prefix = $"/{repo}/releases/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        string rest = path[prefix.Length..];
        if (string.Equals(rest, "latest", StringComparison.OrdinalIgnoreCase))
            return url;

        if (rest.StartsWith("tag/", StringComparison.OrdinalIgnoreCase))
            return IsValidReleaseTail(rest[4..]) ? url : null;

        if (rest.StartsWith("download/", StringComparison.OrdinalIgnoreCase))
            return IsValidReleaseTail(rest[9..]) ? url : null;

        return null;
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string currentVersion = GetCurrentVersion();
        string endpoint = $"https://api.github.com/repos/{DefaultGitHubRepo}/releases/latest";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            using var response = await SharedClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    StatusNoRelease,
                    currentVersion,
                    null,
                    null,
                    null,
                    "Henüz yayınlanmış bir sürüm bulunamadı.");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    StatusError,
                    currentVersion,
                    null,
                    null,
                    null,
                    "GitHub API istek limiti aşıldı. Lütfen daha sonra tekrar dene.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    StatusError,
                    currentVersion,
                    null,
                    null,
                    null,
                    $"Güncelleme kontrolü başarısız (HTTP {(int)response.StatusCode}).");
            }

            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaxResponseBytes)
            {
                return new UpdateCheckResult(
                    StatusError,
                    currentVersion,
                    null,
                    null,
                    null,
                    "GitHub yanıtı beklenenden büyük.");
            }

            byte[] payload = await ReadResponseWithLimitAsync(response.Content, MaxResponseBytes, ct)
                .ConfigureAwait(false);

            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new UpdateCheckResult(
                    StatusError,
                    currentVersion,
                    null,
                    null,
                    null,
                    "GitHub yanıtı geçersiz.");
            }

            string? rawTag = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
                ? tagProp.GetString()
                : null;
            string? rawHtmlUrl = root.TryGetProperty("html_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;
            string? publishedAt = root.TryGetProperty("published_at", out var pubProp) && pubProp.ValueKind == JsonValueKind.String
                ? pubProp.GetString()
                : null;

            if (!TryParseSemVer(rawTag, out var latestSemVer))
            {
                return new UpdateCheckResult(
                    StatusError,
                    currentVersion,
                    null,
                    null,
                    publishedAt,
                    "Yayınlanan sürüm etiketi okunamadı.");
            }

            string latestVersion = latestSemVer.ToString();
            string? safeUrl = SanitizeReleaseUrl(rawHtmlUrl);

            if (IsNewerVersion(currentVersion, latestVersion))
            {
                return new UpdateCheckResult(
                    StatusUpdateAvailable,
                    currentVersion,
                    latestVersion,
                    safeUrl,
                    publishedAt,
                    $"Yeni sürüm mevcut: v{latestVersion}");
            }

            return new UpdateCheckResult(
                StatusUpToDate,
                currentVersion,
                latestVersion,
                safeUrl,
                publishedAt,
                $"Uygulama güncel (v{currentVersion})");
        }
        catch (InvalidDataException)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                "GitHub yanıtı beklenenden büyük.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                "Güncelleme kontrolü zaman aşımına uğradı.");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                "Güncelleme kontrolü iptal edildi.");
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                "GitHub sunucusuna bağlanılamadı. İnternet bağlantını kontrol et.");
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                "GitHub yanıtı işlenemedi.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                StatusError,
                currentVersion,
                null,
                null,
                null,
                $"Güncelleme kontrolü başarısız: {ex.Message}");
        }
    }

    public static bool OpenReleaseUrl(string? url)
    {
        string? safeUrl = SanitizeReleaseUrl(url);
        if (safeUrl == null) return false;

        try
        {
            Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<byte[]> ReadResponseWithLimitAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;

            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("Response exceeded maximum allowed size.");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static bool TryParseNonNegativeInt(string part, out int value)
    {
        value = 0;
        if (part.Length == 0) return false;
        foreach (char c in part)
        {
            if (c < '0' || c > '9') return false;
        }
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsValidPrerelease(string prerelease)
    {
        if (prerelease.Length == 0) return false;
        string[] identifiers = prerelease.Split('.');
        foreach (string id in identifiers)
        {
            if (id.Length == 0) return false;
            foreach (char c in id)
            {
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-';
                if (!ok) return false;
            }
        }
        return true;
    }

    private static bool IsValidRepo(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo) || HasForbiddenChars(repo) || repo.Contains("..", StringComparison.Ordinal))
            return false;

        string[] parts = repo.Split('/');
        if (parts.Length != 2) return false;

        foreach (string part in parts)
        {
            if (part.Length == 0) return false;
            foreach (char c in part)
            {
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c is '.' or '_' or '-';
                if (!ok) return false;
            }
        }
        return true;
    }

    private static bool IsValidReleaseTail(string tail)
    {
        if (tail.Length == 0) return false;
        string[] segments = tail.Split('/');
        foreach (string seg in segments)
        {
            if (seg.Length == 0 || seg == "." || seg == "..") return false;
        }
        return true;
    }

    private static bool HasForbiddenChars(string s)
    {
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\' || c == '@')
                return true;
        }
        return false;
    }
}
