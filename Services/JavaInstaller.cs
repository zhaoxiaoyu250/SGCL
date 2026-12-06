using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>自动下载并安装 Java 21（Adoptium Temurin 便携版）到程序目录。</summary>
public static class JavaInstaller
{
    private const string AdoptiumUrl =
        "https://api.adoptium.net/v3/binary/latest/21/ga/windows/x64/jdk/hotspot/normal/eclipse?project=jdk";

    private const string TunaDir = "https://mirrors.tuna.tsinghua.edu.cn/Adoptium/21/jdk/x64/windows/";

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    // 编译缓存：避免每次下载都重新解析正则
    private static readonly Regex ZipLinkRegex = new(
        "href=\"(OpenJDK21U-jdk_x64_windows_hotspot_[^\"]+\\.zip)\"",
        RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    /// <summary>Java 解压目录：优先放到非 C 盘最大磁盘的 SGCL\Java21。</summary>
    public static string JavaDir => Path.Combine(ConfigService.PreferredDataRoot(), "Java21");
    public static string DefaultJavaPath => Path.Combine(JavaDir, "bin", "java.exe");
    public static bool IsInstalled => File.Exists(DefaultJavaPath);

    /// <summary>下载并安装 Java。onProgress(已下载字节, 总字节)。优先使用清华镜像，失败再回退官方源。</summary>
    public static async Task InstallAsync(Action<long, long>? onProgress = null, CancellationToken ct = default)
    {
        using var http = AppInfo.CreateHttpClient(DownloadTimeout);

        foreach (var url in await GetDownloadUrlsAsync(http, ct).ConfigureAwait(false))
        {
            var zipPath = Path.Combine(Path.GetTempPath(), $"sgcl_java21_{Guid.NewGuid():N}.zip");
            try
            {
                await DownloadAsync(http, url, zipPath, onProgress, ct);

                if (Directory.Exists(JavaDir))
                    Directory.Delete(JavaDir, true);

                ZipFile.ExtractToDirectory(zipPath, JavaDir);
                NormalizeExtractedLayout();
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

        throw new InvalidOperationException("Java 下载失败，请检查网络后重试，或手动安装 Java 并在设置中填写路径。");
    }

    /// <summary>清华镜像目录（国内较快）→ Adoptium 官方 API。</summary>
    private static async Task<List<string>> GetDownloadUrlsAsync(HttpClient http, CancellationToken ct)
    {
        var urls = new List<string>();
        try
        {
            var html = await http.GetStringAsync(TunaDir, ct).ConfigureAwait(false);
            var matches = ZipLinkRegex.Matches(html);
            var best = matches.Select(m => m.Groups[1].Value)
                .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (best != null) urls.Add(TunaDir + best);
        }
        catch { /* 镜像不可用时只用官方源 */ }

        urls.Add(AdoptiumUrl);
        return urls;
    }

    private static async Task DownloadAsync(HttpClient http, string url, string zipPath,
        Action<long, long>? onProgress, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[AppInfo.DownloadBufferSize];
            int read;
            long downloaded = 0;
            while ((read = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                downloaded += read;
                onProgress?.Invoke(downloaded, total);
            }
        }
    }

    /// <summary>Adoptium 压缩包解压后顶层是 jdk-xx 目录，把其内容上移一层。</summary>
    private static void NormalizeExtractedLayout()
    {
        var dirs = Directory.GetDirectories(JavaDir);
        if (dirs.Length != 1) return;

        var sub = dirs[0];
        foreach (var entry in Directory.GetFileSystemEntries(sub))
        {
            var dest = Path.Combine(JavaDir, Path.GetFileName(entry));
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
