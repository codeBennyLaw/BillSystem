using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BillSystem.Models;
using BillSystem.Shared;

namespace BillSystem.Services;

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size, string? Sha256Digest = null);

public sealed record ReleaseInfo(
    string TagName,
    string Version,
    string Title,
    string Body,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    ReleaseAsset? InstallerAsset,
    bool HasUpdate);

public readonly record struct DownloadProgress(long BytesReceived, long? TotalBytes, double BytesPerSecond)
{
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0, 1) : null;
}

public sealed class UpdateException : Exception
{
    public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// 应用内更新服务：查询 GitHub Release 最新版本、挑选 .exe 安装包、流式下载并校验、
/// 拉起安装包原地覆盖更新当前目录。
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "codeBennyLaw";
    public const string RepoName = "BillSystem";
    public const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private readonly HttpClient _http;

    public UpdateService()
    {
        _http = CampusHttp.CreateExternalClient(TimeSpan.FromSeconds(30));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<ReleaseInfo> CheckLatestAsync(CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await _http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("连接 GitHub 超时，请检查网络或代理设置");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("无法连接 GitHub 检查更新，请检查网络或代理设置", ex);
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException("未找到已发布的版本");

            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub 接口请求受限，请稍后再试");

            if (!resp.IsSuccessStatusCode)
                throw new UpdateException($"检查更新失败（HTTP {(int)resp.StatusCode}）");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleaseJson(json, AppVersion.Current);
        }
    }

    internal static ReleaseInfo ParseReleaseJson(string json, string currentVersion)
    {
        GhRelease? dto;
        try
        {
            dto = JsonSerializer.Deserialize<GhRelease>(json, CampusHttp.JsonOpts);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("更新元数据解析失败", ex);
        }

        if (dto is null || string.IsNullOrWhiteSpace(dto.TagName))
            throw new UpdateException("发布信息缺少版本号");

        var assets = (dto.Assets ?? new List<GhAsset>())
            .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
            .Select(a => new ReleaseAsset(
                a.Name!.Trim(),
                a.BrowserDownloadUrl!.Trim(),
                a.Size,
                ExtractSha256(a.Digest)))
            .ToList();

        string tag = dto.TagName.Trim();
        string normVer = AppVersion.Normalize(tag);
        bool hasUpdate = AppVersion.IsNewer(tag, currentVersion);

        return new ReleaseInfo(
            TagName: tag,
            Version: normVer,
            Title: string.IsNullOrWhiteSpace(dto.Name) ? $"宿舍电费助手 {normVer}" : dto.Name.Trim(),
            Body: (dto.Body ?? "").Trim(),
            HtmlUrl: string.IsNullOrWhiteSpace(dto.HtmlUrl) ? ReleasesPageUrl : dto.HtmlUrl.Trim(),
            PublishedAt: dto.PublishedAt,
            InstallerAsset: SelectInstallerAsset(assets),
            HasUpdate: hasUpdate);
    }

    internal static ReleaseAsset? SelectInstallerAsset(IReadOnlyList<ReleaseAsset> assets)
    {
        List<ReleaseAsset> exes = assets
            .Where(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (exes.Count == 0) return null;

        return exes.FirstOrDefault(a =>
                   a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase)
                   || a.Name.Contains("installer", StringComparison.OrdinalIgnoreCase))
               ?? exes.FirstOrDefault(a => a.Name.Contains("billsystem", StringComparison.OrdinalIgnoreCase))
               ?? exes[0];
    }

    public async Task<string> DownloadInstallerAsync(
        ReleaseInfo release,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (release.InstallerAsset is not { } asset)
            throw new UpdateException("当前最新 Release 未包含 .exe 安装包，请前往发布页手动下载");

        string dir = Path.Combine(Path.GetTempPath(), "BillSystem-Update", SanitizeSegment(release.Version));
        Directory.CreateDirectory(dir);

        string safeName = SanitizeFileName(asset.Name);
        string destPath = Path.Combine(dir, safeName);
        string partPath = destPath + ".part";

        using HttpClient downloader = CampusHttp.CreateExternalClient(TimeSpan.FromMinutes(15));
        HttpResponseMessage resp;
        try
        {
            resp = await downloader.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("下载安装包超时，请检查网络后重试");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("下载安装包失败，请检查网络或代理设置", ex);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new UpdateException($"下载安装包失败（HTTP {(int)resp.StatusCode}）");

            long? total = resp.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : null);

            await using Stream net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            try
            {
                await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    long received = 0;
                    var sw = Stopwatch.StartNew();
                    long lastReportMs = -100;

                    while (true)
                    {
                        int n = await net.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                        if (n == 0) break;

                        await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        sha.AppendData(buffer, 0, n);
                        received += n;

                        long nowMs = sw.ElapsedMilliseconds;
                        if (nowMs - lastReportMs >= 80 || (total.HasValue && received >= total.Value))
                        {
                            lastReportMs = nowMs;
                            double speed = nowMs > 0 ? received * 1000.0 / nowMs : 0;
                            progress?.Report(new DownloadProgress(received, total, speed));
                        }
                    }

                    if (received < 1024)
                        throw new UpdateException("下载的安装包体积异常，已中止安装");
                }

                byte[] magic = new byte[2];
                await using (var checkFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (await checkFs.ReadAsync(magic.AsMemory(0, 2), ct).ConfigureAwait(false) != 2
                        || magic[0] != 0x4D || magic[1] != 0x5A)
                    {
                        throw new UpdateException("下载的文件不是有效的 Windows 安装程序");
                    }
                }

                if (!string.IsNullOrEmpty(asset.Sha256Digest))
                {
                    string actual = Convert.ToHexString(sha.GetHashAndReset());
                    if (!string.Equals(actual, asset.Sha256Digest, StringComparison.OrdinalIgnoreCase))
                        throw new UpdateException("安装包 SHA-256 校验未通过，请重试下载");
                }

                File.Move(partPath, destPath, overwrite: true);
                return destPath;
            }
            catch
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                throw;
            }
        }
    }

    public static void LaunchInstallerForUpdate(string installerExePath, string? installDir = null)
    {
        if (!File.Exists(installerExePath))
            throw new UpdateException("安装包文件不存在");

        string targetDir = string.IsNullOrWhiteSpace(installDir)
            ? InstallLocator.CurrentAppDir()
            : InstallLocator.NormalizeDir(installDir);

        var start = new ProcessStartInfo(installerExePath)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(installerExePath) ?? Path.GetTempPath(),
        };
        start.ArgumentList.Add("--update");
        start.ArgumentList.Add("--install-dir");
        start.ArgumentList.Add(targetDir);
        start.ArgumentList.Add("--wait-pid");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        start.ArgumentList.Add("--relaunch");
        using Process? installer = Process.Start(start);
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private static string? ExtractSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        string s = digest.Trim();
        const string prefix = "sha256:";
        if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            s = s[prefix.Length..].Trim();
        return s.Length == 64 ? s : null;
    }

    private static string SanitizeSegment(string s)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new(s.Where(c => !invalid.Contains(c)).ToArray());
        return clean.Length > 0 ? clean : "latest";
    }

    private static string SanitizeFileName(string name)
    {
        string file = Path.GetFileName(name);
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new(file.Where(c => !invalid.Contains(c)).ToArray());
        return clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean : "BillSystem-Setup.exe";
    }

    public void Dispose() => _http.Dispose();

    private sealed class GhRelease
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
        [JsonPropertyName("published_at")] public DateTimeOffset? PublishedAt { get; set; }
        [JsonPropertyName("assets")] public List<GhAsset>? Assets { get; set; }
    }

    private sealed class GhAsset
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("digest")] public string? Digest { get; set; }
    }
}
