using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HOYORedirectX.Core.Config;
using HOYORedirectX.Core.Logging;

namespace HOYORedirectX.Core.Update;

public sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = "";
}

public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = "";

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = "";

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto> Assets { get; set; } = [];
}

public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string? SetupUrl { get; init; }
    public string? SetupAssetName { get; init; }
    public string? SumsUrl { get; init; }
    public string PageUrl { get; init; } = "";
    public bool IsNewer { get; init; }
    public string SourceLabel { get; init; } = "GitHub 直连";
}

public sealed record UpdateDownloadProgress(
    double Fraction,
    long DownloadedBytes,
    long? TotalBytes,
    double BytesPerSecond,
    string SourceLabel);

/// <summary>
/// Checks GitHub Releases via System.Text.Json + HttpClient with domestic mirror acceleration,
/// automatic failover to direct GitHub, strict URL/version validation, and exact SHA-256 verification.
/// </summary>
public static partial class UpdateChecker
{
    public const string ApiUrl = "https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest";
    public const int CheckIntervalHours = 24;

    public const string ChannelAuto = "auto";
    public const string ChannelMirror = "mirror";
    public const string ChannelDirect = "direct";

    /// <summary>
    /// Built-in domestic GitHub release acceleration proxies tried in order before falling back to direct GitHub.
    /// Every downloaded binary is still strictly verified against SHA256SUMS.txt.
    /// </summary>
    public static readonly string[] BuiltInMirrors =
    [
        "https://gh-proxy.com/",
        "https://cdn.gh-proxy.com/",
        "https://hk.gh-proxy.com/",
        "https://ghfast.top/",
        "https://ghproxy.net/"
    ];

    private static readonly string[] AllowedHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    ];

    private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient DownloadHttp = CreateClient(Timeout.InfiniteTimeSpan);

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.ProductName}/{AppInfo.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static bool ShouldAutoCheck(long lastCheckUtcTicks)
    {
        if (lastCheckUtcTicks <= 0) return true;
        return (DateTime.UtcNow.Ticks - lastCheckUtcTicks) >= TimeSpan.FromHours(CheckIntervalHours).Ticks;
    }

    public static bool IsAllowedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        return AllowedHosts.Any(h => string.Equals(uri.Host, h, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Validates and normalizes an optional custom HTTPS mirror prefix (e.g. "https://mirror.example.com/").
    /// Rejects non-HTTPS, credentials, queries, or fragments.
    /// </summary>
    public static string? NormalizeMirrorPrefix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)) return null;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return null;
        if (string.IsNullOrWhiteSpace(uri.Host)) return null;

        string normalized = uri.GetLeftPart(UriPartial.Path);
        if (!normalized.EndsWith('/')) normalized += "/";
        return normalized;
    }

    /// <summary>
    /// Builds the ordered list of candidate URLs to attempt for a validated canonical GitHub HTTPS URL.
    /// </summary>
    public static List<(string Url, string SourceLabel)> BuildCandidateUrls(
        string? canonicalUrl,
        string? channel = ChannelAuto,
        string? customMirror = null)
    {
        var list = new List<(string Url, string SourceLabel)>();
        if (!IsAllowedDownloadUrl(canonicalUrl))
            return list;

        string mode = (channel ?? ChannelAuto).Trim().ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddMirror(string prefix, bool isCustom)
        {
            string? norm = NormalizeMirrorPrefix(prefix);
            if (norm is null) return;
            string host = new Uri(norm).Host;
            string full = norm + canonicalUrl;
            if (seen.Add(full))
                list.Add((full, isCustom ? $"自定义加速 ({host})" : $"国内加速 ({host})"));
        }

        if (mode is ChannelAuto or ChannelMirror)
        {
            if (!string.IsNullOrWhiteSpace(customMirror))
                AddMirror(customMirror, isCustom: true);

            foreach (string mirror in BuiltInMirrors)
                AddMirror(mirror, isCustom: false);
        }

        if (mode != ChannelMirror)
        {
            if (seen.Add(canonicalUrl!))
                list.Add((canonicalUrl!, "GitHub 直连"));
        }

        return list;
    }

    public static bool IsSafeVersionString(string? ver)
        => !string.IsNullOrWhiteSpace(ver) && SafeVersionRegex().IsMatch(ver);

    [GeneratedRegex(@"^\d+(\.\d+){1,3}(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex SafeVersionRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    public static async Task<UpdateInfo?> CheckAsync(
        string? channel = ChannelAuto,
        string? customMirror = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        HttpClient client = httpClient ?? ApiHttp;
        List<(string Url, string SourceLabel)> candidates = BuildCandidateUrls(ApiUrl, channel, customMirror);
        foreach ((string url, string label) in candidates)
        {
            try
            {
                using var perTry = CancellationTokenSource.CreateLinkedTokenSource(ct);
                perTry.CancelAfter(TimeSpan.FromSeconds(8));

                using HttpResponseMessage resp = await client.GetAsync(url, perTry.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLog.Info($"检查更新跳过 [{label}]: HTTP {(int)resp.StatusCode}");
                    continue;
                }

                string json = await resp.Content.ReadAsStringAsync(perTry.Token).ConfigureAwait(false);
                UpdateInfo? parsed = ParseReleaseJson(json, AppInfo.Version, label);
                if (parsed is not null)
                {
                    AppLog.Info($"检查更新成功 [{label}]: latest=v{parsed.Version}, isNewer={parsed.IsNewer}");
                    return parsed;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Info($"检查更新跳过 [{label}]: {AppLog.Describe(ex)}");
            }
        }

        AppLog.Warn("检查更新失败: 所有线路均不可达");
        return null;
    }

    public static UpdateInfo? ParseReleaseJson(string json, string currentVersion, string sourceLabel = "GitHub 直连")
    {
        try
        {
            GitHubReleaseDto? dto = JsonSerializer.Deserialize(json, AppJsonContext.Default.GitHubReleaseDto);
            if (dto is null || string.IsNullOrWhiteSpace(dto.TagName)) return null;

            string ver = dto.TagName.TrimStart('v', 'V');
            if (!IsSafeVersionString(ver)) return null;

            GitHubAssetDto? setup = dto.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, AppInfo.SetupExe, StringComparison.OrdinalIgnoreCase));
            GitHubAssetDto? sums = dto.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

            string? setupUrl = setup is not null && IsAllowedDownloadUrl(setup.BrowserDownloadUrl) ? setup.BrowserDownloadUrl : null;
            string? sumsUrl = sums is not null && IsAllowedDownloadUrl(sums.BrowserDownloadUrl) ? sums.BrowserDownloadUrl : null;
            string pageUrl = IsAllowedDownloadUrl(dto.HtmlUrl)
                ? dto.HtmlUrl
                : $"https://github.com/{AppInfo.Repo}/releases/tag/{dto.TagName}";

            return new UpdateInfo
            {
                Version = ver,
                SetupUrl = setupUrl,
                SetupAssetName = setup?.Name ?? AppInfo.SetupExe,
                SumsUrl = sumsUrl,
                PageUrl = pageUrl,
                IsNewer = CompareVersion(ver, currentVersion) > 0,
                SourceLabel = sourceLabel
            };
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> DownloadSetupAsync(
        UpdateInfo info,
        IProgress<UpdateDownloadProgress>? progress = null,
        string? channel = ChannelAuto,
        string? customMirror = null,
        HttpClient? httpClient = null,
        string? outputDirOverride = null,
        CancellationToken ct = default)
    {
        if (info is null || !IsAllowedDownloadUrl(info.SetupUrl) || !IsSafeVersionString(info.Version))
            return null;

        HttpClient client = httpClient ?? DownloadHttp;
        string dir = !string.IsNullOrWhiteSpace(outputDirOverride)
            ? outputDirOverride
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                AppInfo.FolderName, "updates");
        try { Directory.CreateDirectory(dir); }
        catch { dir = Path.Combine(Path.GetTempPath(), "HOYORedirectX-update"); Directory.CreateDirectory(dir); }

        string safeFile = Path.Combine(dir, $"HOYORedirectX-Setup-{info.Version}.exe");
        List<(string Url, string SourceLabel)> candidates = BuildCandidateUrls(info.SetupUrl, channel, customMirror);

        foreach ((string url, string label) in candidates)
        {
            string tmp = safeFile + $".{Guid.NewGuid():N}.part";
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headerCts.CancelAfter(TimeSpan.FromSeconds(12));

                using HttpResponseMessage resp = await client.GetAsync(
                    url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLog.Warn($"下载更新包跳过 [{label}]: HTTP {(int)resp.StatusCode}");
                    continue;
                }

                string? mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrEmpty(mediaType) &&
                    mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                {
                    AppLog.Warn($"下载更新包跳过 [{label}]: 返回了 HTML 页面而非二进制文件");
                    continue;
                }

                long? total = resp.Content.Headers.ContentLength;
                progress?.Report(new UpdateDownloadProgress(0, 0, total, 0, label));

                using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                bodyCts.CancelAfter(TimeSpan.FromMinutes(15));

                await using Stream src = await resp.Content.ReadAsStreamAsync(bodyCts.Token).ConfigureAwait(false);
                await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[81920];
                    long downloaded = 0;
                    bool checkedMagic = false;
                    var sw = Stopwatch.StartNew();
                    long lastReportMs = 0;

                    int read;
                    while ((read = await src.ReadAsync(buf, bodyCts.Token).ConfigureAwait(false)) > 0)
                    {
                        if (!checkedMagic)
                        {
                            checkedMagic = true;
                            if (read < 2 || buf[0] != (byte)'M' || buf[1] != (byte)'Z')
                                throw new InvalidDataException("下载内容不是有效的 Windows 可执行文件");
                        }

                        await dst.WriteAsync(buf.AsMemory(0, read), bodyCts.Token).ConfigureAwait(false);
                        downloaded += read;

                        long elapsedMs = sw.ElapsedMilliseconds;
                        if (elapsedMs - lastReportMs >= 150 || (total is > 0 && downloaded >= total.Value))
                        {
                            lastReportMs = elapsedMs;
                            double fraction = total is > 0 ? Math.Clamp((double)downloaded / total.Value, 0, 1) : 0;
                            double bps = elapsedMs > 0 ? downloaded * 1000.0 / elapsedMs : 0;
                            progress?.Report(new UpdateDownloadProgress(fraction, downloaded, total, bps, label));
                        }
                    }

                    if (downloaded < 64 * 1024)
                        throw new InvalidDataException($"下载文件异常过小 ({downloaded} bytes)");
                }

                File.Move(tmp, safeFile, overwrite: true);
                AppLog.Info($"下载更新包成功 [{label}]: {safeFile}");
                return safeFile;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                AppLog.Warn($"下载更新包跳过 [{label}]: {AppLog.Describe(ex)}");
            }
        }

        AppLog.Warn("下载更新包失败: 所有线路均不可用");
        return null;
    }

    public static async Task<string?> DownloadSumsAsync(
        UpdateInfo info,
        string? channel = ChannelAuto,
        string? customMirror = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        if (info is null || !IsAllowedDownloadUrl(info.SumsUrl)) return null;
        HttpClient client = httpClient ?? ApiHttp;
        string expectedName = info.SetupAssetName ?? AppInfo.SetupExe;
        List<(string Url, string SourceLabel)> candidates = BuildCandidateUrls(info.SumsUrl, channel, customMirror);

        foreach ((string url, string label) in candidates)
        {
            try
            {
                using var perTry = CancellationTokenSource.CreateLinkedTokenSource(ct);
                perTry.CancelAfter(TimeSpan.FromSeconds(8));

                using HttpResponseMessage resp = await client.GetAsync(url, perTry.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLog.Warn($"下载 SHA256SUMS.txt 跳过 [{label}]: HTTP {(int)resp.StatusCode}");
                    continue;
                }

                string text = await resp.Content.ReadAsStringAsync(perTry.Token).ConfigureAwait(false);
                if (TryExtractExpectedHash(text, expectedName, out _))
                {
                    AppLog.Info($"下载 SHA256SUMS.txt 成功 [{label}]");
                    return text;
                }

                AppLog.Warn($"下载 SHA256SUMS.txt 跳过 [{label}]: 内容格式无效");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"下载 SHA256SUMS.txt 跳过 [{label}]: {AppLog.Describe(ex)}");
            }
        }

        AppLog.Warn("下载 SHA256SUMS.txt 失败: 所有线路均不可用");
        return null;
    }

    /// <summary>
    /// Verifies <paramref name="filePath"/> against <paramref name="sumsText"/> using exact filename match
    /// against <paramref name="expectedAssetName"/> (e.g. HOYORedirectX-Setup.exe).
    /// </summary>
    public static bool Verify(string filePath, string expectedAssetName, string sumsText)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(expectedAssetName) || string.IsNullOrWhiteSpace(sumsText))
            return false;
        if (!File.Exists(filePath)) return false;

        if (!TryExtractExpectedHash(sumsText, expectedAssetName, out string? expectedHash) || expectedHash is null)
            return false;

        string? actualHash = HashFile(filePath);
        bool ok = actualHash is not null && string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase);
        AppLog.Info($"更新包校验: {(ok ? "PASS" : "MISMATCH")} asset={expectedAssetName}");
        return ok;
    }

    private static bool TryExtractExpectedHash(string sumsText, string expectedAssetName, out string? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(expectedAssetName))
            return false;

        foreach (string rawLine in sumsText.Replace("\r", "").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int sp = line.IndexOfAny([' ', '\t']);
            if (sp <= 0) continue;

            string hashPart = line[..sp].Trim();
            string namePart = line[sp..].Trim().TrimStart('*');
            string fileName = Path.GetFileName(namePart);

            if (string.Equals(fileName, expectedAssetName, StringComparison.OrdinalIgnoreCase))
            {
                if (!Sha256HexRegex().IsMatch(hashPart)) return false;
                hash = hashPart;
                return true;
            }
        }
        return false;
    }

    public static string? HashFile(string path)
    {
        try
        {
            using FileStream fs = File.OpenRead(path);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"计算 SHA-256 失败: {AppLog.Describe(ex)}");
            return null;
        }
    }

    /// <summary>
    /// SemVer-aware version comparison. Pre-release (e.g. 2.0.0-beta) sorts lower than release (2.0.0).
    /// </summary>
    public static int CompareVersion(string? a, string? b)
    {
        (int[] numsA, string? preA) = ParseVer(a);
        (int[] numsB, string? preB) = ParseVer(b);
        int len = Math.Max(numsA.Length, numsB.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < numsA.Length ? numsA[i] : 0;
            int vb = i < numsB.Length ? numsB[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }

        if (preA is null && preB is null) return 0;
        if (preA is null) return 1;
        if (preB is null) return -1;
        return string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase);
    }

    private static (int[] Nums, string? Pre) ParseVer(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return ([0], null);
        string s = v.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        string core = dash >= 0 ? s[..dash] : s;
        string? pre = dash >= 0 ? s[(dash + 1)..] : null;
        string[] parts = core.Split('.');
        int[] nums = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            nums[i] = int.TryParse(parts[i], out int n) ? n : 0;
        return (nums, pre);
    }
}
