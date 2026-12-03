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
}

/// <summary>
/// Checks GitHub Releases via System.Text.Json + HttpClient with strict URL/version validation
/// and exact asset-filename SHA-256 verification.
/// </summary>
public static partial class UpdateChecker
{
    public const string ApiUrl = "https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest";
    public const int CheckIntervalHours = 24;

    private static readonly string[] AllowedHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    ];

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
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

    public static bool IsSafeVersionString(string? ver)
        => !string.IsNullOrWhiteSpace(ver) && SafeVersionRegex().IsMatch(ver);

    [GeneratedRegex(@"^\d+(\.\d+){1,3}(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex SafeVersionRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await Http.GetStringAsync(ApiUrl, ct).ConfigureAwait(false);
            return ParseReleaseJson(json, AppInfo.Version);
        }
        catch (Exception ex)
        {
            AppLog.Info($"检查更新失败: {AppLog.Describe(ex)}");
            return null;
        }
    }

    public static UpdateInfo? ParseReleaseJson(string json, string currentVersion)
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
            IsNewer = CompareVersion(ver, currentVersion) > 0
        };
    }

    public static async Task<string?> DownloadSetupAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info is null || !IsAllowedDownloadUrl(info.SetupUrl) || !IsSafeVersionString(info.Version))
            return null;

        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            AppInfo.FolderName, "updates");
        try { Directory.CreateDirectory(dir); }
        catch { dir = Path.Combine(Path.GetTempPath(), "HOYORedirectX-update"); Directory.CreateDirectory(dir); }

        string safeFile = Path.Combine(dir, $"HOYORedirectX-Setup-{info.Version}.exe");
        string tmp = safeFile + $".{Guid.NewGuid():N}.part";
        try
        {
            using HttpResponseMessage resp = await Http.GetAsync(info.SetupUrl!, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;

            await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;
                    if (total is > 0) progress?.Report((double)downloaded / total.Value);
                }
            }

            File.Move(tmp, safeFile, overwrite: true);
            return safeFile;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            AppLog.Warn($"下载更新包失败: {AppLog.Describe(ex)}");
            return null;
        }
    }

    public static async Task<string?> DownloadSumsAsync(UpdateInfo info, CancellationToken ct = default)
    {
        if (info is null || !IsAllowedDownloadUrl(info.SumsUrl)) return null;
        try
        {
            return await Http.GetStringAsync(info.SumsUrl!, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"下载 SHA256SUMS.txt 失败: {AppLog.Describe(ex)}");
            return null;
        }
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

        string? expectedHash = null;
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
                expectedHash = hashPart;
                break;
            }
        }

        if (expectedHash is null) return false;

        string? actualHash = HashFile(filePath);
        bool ok = actualHash is not null && string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase);
        AppLog.Info($"更新包校验: {(ok ? "PASS" : "MISMATCH")} asset={expectedAssetName}");
        return ok;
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
