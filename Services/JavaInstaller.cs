using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 自动下载并安装指定大版本的 Java（Adoptium Temurin 便携版）到程序数据目录。
/// 支持 8 / 17 / 21：1.16.5 及以下用 8，1.18~1.20.4 用 17，1.20.5+ 用 21。
/// </summary>
public static class JavaInstaller
{
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);
    private static readonly HttpClient Http = AppInfo.CreateHttpClient(DownloadTimeout);

    // 编译缓存：避免每次下载都重新解析正则
    private static readonly Regex ZipLinkRegex = new(
        "href=\"(OpenJDK\\d+U-jdk_x64_windows_hotspot_[^\"]+\\.zip)\"",
        RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    /// <summary>默认（Java 21）目录，保持兼容。</summary>
    public static string JavaDir => GetJavaDir(21);
    public static string DefaultJavaPath => GetJavaPath(21);
    public static bool IsInstalled => File.Exists(DefaultJavaPath);

    public static string GetJavaDir(int major) =>
        Path.Combine(ConfigService.PreferredDataRoot(), "Java" + major);

    public static string GetJavaPath(int major) =>
        Path.Combine(GetJavaDir(major), "bin", "java.exe");

    public static bool IsInstalledFor(int major) => File.Exists(GetJavaPath(major));

    /// <summary>按游戏版本推荐的 Java 大版本：1.20.5+ → 21，1.18~1.20.4 → 17，其余 → 8。</summary>
    public static int RecommendMajor(string mcVersion)
    {
        var text = (mcVersion ?? "").TrimStart('v', 'V');
        var parts = text.Split('.');
        if (parts.Length < 2 ||
            !int.TryParse(parts[0], out var major) ||
            !int.TryParse(parts[1], out var minor))
            return 21;

        // 1.20.x：补丁号 >= 5 才需要 Java 21
        if (major == 1 && minor == 20)
            return parts.Length >= 3 && int.TryParse(parts[2], out var patch) && patch >= 5 ? 21 : 17;
        if (major == 1) return minor >= 21 ? 21 : minor >= 18 ? 17 : 8;
        return 21;
    }

    /// <summary>下载并安装 Java 21（兼容旧调用）。</summary>
    public static Task InstallAsync(Action<long, long>? onProgress = null, CancellationToken ct = default)
        => InstallAsync(21, onProgress, ct);

    /// <summary>下载并安装指定大版本。优先清华镜像，失败回退 Adoptium 官方源。</summary>
    public static async Task InstallAsync(int majorVersion, Action<long, long>? onProgress = null, CancellationToken ct = default)
    {
        var javaDir = GetJavaDir(majorVersion);

        foreach (var url in await GetDownloadUrlsAsync(majorVersion, ct).ConfigureAwait(false))
        {
            var zipPath = Path.Combine(Path.GetTempPath(), $"sgcl_java{majorVersion}_{Guid.NewGuid():N}.zip");
            try
            {
                await DownloadAsync(majorVersion, url, zipPath, onProgress, ct).ConfigureAwait(false);

                // 先解压到临时目录并确认 java.exe 存在，再原子替换旧目录
                var staging = javaDir + ".new-" + Guid.NewGuid().ToString("N");
                try
                {
                    ZipFile.ExtractToDirectory(zipPath, staging);
                    NormalizeExtractedLayout(staging);
                    if (!File.Exists(Path.Combine(staging, "bin", "java.exe")))
                        throw new InvalidDataException("解压后的 Java 目录缺少 bin\\java.exe");

                    if (Directory.Exists(javaDir))
                        Directory.Delete(javaDir, true);
                    Directory.Move(staging, javaDir);
                }
                catch
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                    throw;
                }
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 当前源失败，换下一个源
            }
            finally
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            }
        }

        throw new InvalidOperationException($"Java {majorVersion} 下载失败，请检查网络后重试，或手动安装后在设置中填写路径。");
    }

    private static string TunaDir(int major) =>
        $"https://mirrors.tuna.tsinghua.edu.cn/Adoptium/{major}/jdk/x64/windows/";

    private static string AdoptiumUrl(int major) =>
        $"https://api.adoptium.net/v3/binary/latest/{major}/ga/windows/x64/jdk/hotspot/normal/eclipse?project=jdk";

    private static string AdoptiumAssetsUrl(int major) =>
        $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?os=windows&architecture=x64&image_type=jdk";

    private static async Task<List<string>> GetDownloadUrlsAsync(int major, CancellationToken ct)
    {
        var urls = new List<string>();
        try
        {
            var html = await Http.GetStringAsync(TunaDir(major), ct).ConfigureAwait(false);
            var best = ZipLinkRegex.Matches(html)
                .Select(m => m.Groups[1].Value)
                .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (best != null) urls.Add(TunaDir(major) + best);
        }
        catch { /* 镜像不可用时只用官方源 */ }

        urls.Add(AdoptiumUrl(major));
        return urls;
    }

    private static async Task<string> GetExpectedSha256Async(int major, string downloadUrl, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync(AdoptiumAssetsUrl(major), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            var target = "";
            if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
                target = Path.GetFileName(uri.AbsolutePath);
            var isOfficialApi = downloadUrl.Contains("api.adoptium.net", StringComparison.OrdinalIgnoreCase);

            var firstChecksum = "";
            foreach (var pkg in doc.RootElement.EnumerateArray())
            {
                if (!pkg.TryGetProperty("binary", out var binary)) continue;
                if (!binary.TryGetProperty("package", out var package)) continue;

                var checksum = package.TryGetProperty("checksum", out var c) ? c.GetString() : null;
                if (string.IsNullOrWhiteSpace(checksum)) continue;

                if (firstChecksum.Length == 0) firstChecksum = checksum;
                if (isOfficialApi) return checksum;

                var name = package.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrEmpty(name) && name.Equals(target, StringComparison.OrdinalIgnoreCase))
                    return checksum;
            }

            return isOfficialApi ? firstChecksum : "";
        }
        catch { /* 拿不到官方校验值时，下面会明确拒绝 */ }
        return string.Empty;
    }

    private static async Task DownloadAsync(int major, string url, string zipPath,
        Action<long, long>? onProgress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[AppInfo.DownloadBufferSize];
            int read;
            long downloaded = 0;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                downloaded += read;
                onProgress?.Invoke(downloaded, total);
            }
        }

        // 校验压缩包 SHA-256：官方源可查校验值；查不到就拒绝，避免装载被污染的 JDK
        var expected = await GetExpectedSha256Async(major, url, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(expected))
            throw new InvalidDataException("无法获取该 Java 压缩包的官方 SHA-256，出于安全考虑已取消安装");

        await using var fs2 = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(fs2, ct).ConfigureAwait(false));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Java 压缩包 SHA-256 校验失败，已取消安装（可能被篡改或下载损坏）");
    }

    /// <summary>Adoptium 压缩包解压后顶层是 jdk-xx 目录，把其内容上移一层。</summary>
    private static void NormalizeExtractedLayout(string javaDir)
    {
        var dirs = Directory.GetDirectories(javaDir);
        if (dirs.Length != 1) return;

        var sub = dirs[0];
        foreach (var entry in Directory.GetFileSystemEntries(sub))
        {
            var dest = Path.Combine(javaDir, Path.GetFileName(entry));
            try
            {
                if (Directory.Exists(entry))
                    Directory.Move(entry, dest);
                else
                    File.Move(entry, dest);
            }
            catch
            {
                // 目标已存在或被占用时跳过该项：JavaLocator 会递归搜索，仍能找到 java.exe
            }
        }
        try { Directory.Delete(sub, true); } catch { }
    }
}
