using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// Forge / NeoForge 支持：读取版本列表、下载官方安装器、用 Java 无界面安装到指定游戏目录。
/// CmlLib 只内置 Fabric/Quilt，所以这里自己实现 Forge 系加载器。
/// </summary>
public static class LoaderService
{
    private const string ForgeMaven = "https://maven.minecraftforge.net/";
    private const string NeoMaven = "https://maven.neoforged.net/releases/";
    private const string MirrorMaven = "https://bmclapi2.bangbang93.com/maven/";
    // 额外镜像：BMCLAPI 的第三方镜像站，网络抖动时可自动切换
    private const string NyistMaven = "https://mirror4.nyist.edu.cn/bmclapi/maven/";
    private const string SjtuMaven = "https://mirror.sjtu.edu.cn/bmclapi/maven/";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);
    private const int TailLength = 1000;

    private static readonly HttpClient Http = AppInfo.CreateHttpClient(RequestTimeout);

    // ===================== 版本列表 =====================

    /// <summary>获取某 MC 版本可用的 Forge 版本（倒序，最新在前）。</summary>
    public static async Task<List<string>> GetForgeVersionsAsync(
        string mcVersion, bool useMirror, CancellationToken ct = default)
    {
        var bases = useMirror
            ? new[] { MirrorMaven, NyistMaven, SjtuMaven, ForgeMaven }
            : new[] { ForgeMaven, MirrorMaven, NyistMaven, SjtuMaven };
        var xml = await GetStringAnyAsync(
            bases.Select(b => b + "net/minecraftforge/forge/maven-metadata.xml"), ct).ConfigureAwait(false);

        var prefix = mcVersion + "-";
        return ParseVersions(xml)
            .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(v => v[prefix.Length..])
            .Distinct()
            .OrderByDescending(v => v, VersionComparer.Instance)
            .ToList();
    }

    /// <summary>获取某 MC 版本可用的 NeoForge 版本（倒序）。1.20.1 无独立 NeoForge。</summary>
    public static async Task<List<string>> GetNeoForgeVersionsAsync(
        string mcVersion, CancellationToken ct = default)
    {
        if (mcVersion == "1.20.1") return new List<string>();

        var prefix = NeoVersionPrefix(mcVersion);
        if (prefix.Length == 0) return new List<string>();

        var xml = await GetStringAnyAsync(new[]
        {
            MirrorMaven + "net/neoforged/neoforge/maven-metadata.xml",
            NyistMaven + "net/neoforged/neoforge/maven-metadata.xml",
            SjtuMaven + "net/neoforged/neoforge/maven-metadata.xml",
            NeoMaven + "net/neoforged/neoforge/maven-metadata.xml"
        }, ct).ConfigureAwait(false);

        return ParseVersions(xml)
            .Where(v => v.StartsWith(prefix, StringComparison.Ordinal)
                        && !v.Contains('-') && !v.Contains('+'))
            .Distinct()
            .OrderByDescending(v => v, VersionComparer.Instance)
            .ToList();
    }

    /// <summary>NeoForge 版本号与 MC 对应：1.20.2→20.2.x，1.21→21.0.x，1.21.1→21.1.x，26.3→26.3.x。</summary>
    private static string NeoVersionPrefix(string mcVersion)
    {
        if (mcVersion == "1.20.1") return "";
        if (mcVersion.StartsWith("1."))
            return mcVersion == "1.21" ? "21.0." : mcVersion[2..] + ".";
        // 新版本号（26.3 等）：NeoForge 使用与 MC 相同的年份.版本前缀
        return mcVersion + ".";
    }

    private static IEnumerable<string> ParseVersions(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return Array.Empty<string>(); }

        return doc.Descendants()
            .Where(e => e.Name.LocalName == "version")
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0);
    }

    /// <summary>依次尝试多个地址，返回第一个成功的内容。</summary>
    private static async Task<string> GetStringAnyAsync(IEnumerable<string> urls, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var url in urls.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { return await Http.GetStringAsync(url, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new InvalidOperationException("没有可用的下载地址");
    }

    // ===================== 安装 =====================

    /// <summary>安装 Forge 到 gameDir，返回生成的版本目录名（如 1.20.1-forge-47.2.0）。</summary>
    public static async Task<string> InstallForgeAsync(
        string mcVersion, string forgeVersion, string gameDir, string? javaPath,
        bool useMirror, IProgress<string>? progress, CancellationToken ct)
    {
        var full = $"{mcVersion}-{forgeVersion}";
        var relative = $"net/minecraftforge/forge/{full}/forge-{full}-installer.jar";
        var sources = useMirror
            ? new[] { MirrorMaven, NyistMaven, SjtuMaven, ForgeMaven }
            : new[] { ForgeMaven, MirrorMaven, NyistMaven, SjtuMaven };

        var jar = await DownloadInstallerAsync(
            sources.Select(s => s + relative), $"forge-{full}-installer.jar", progress, ct).ConfigureAwait(false);
        try
        {
            Exception? last = null;
            foreach (var source in sources)
            {
                try
                {
                    progress?.Report($"正在使用下载源安装 Forge：{source}");
                    return await RunInstallerAsync(jar, gameDir, javaPath,
                        source == ForgeMaven ? null : source, progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    progress?.Report($"该下载源安装失败，尝试下一个：{ex.Message}");
                }
            }
            throw new InvalidOperationException(
                "Forge 安装失败：已尝试全部下载源。\n建议开启系统代理后重试，或稍后再试。\n\n" +
                (last?.Message ?? ""), last);
        }
        finally
        {
            TryDelete(jar);
        }
    }

    /// <summary>安装 NeoForge 到 gameDir，返回生成的版本目录名（如 neoforge-21.1.268）。</summary>
    public static async Task<string> InstallNeoForgeAsync(
        string neoVersion, string gameDir, string? javaPath,
        bool useMirror, IProgress<string>? progress, CancellationToken ct)
    {
        var relative = $"net/neoforged/neoforge/{neoVersion}/neoforge-{neoVersion}-installer.jar";
        var sources = useMirror
            ? new[] { MirrorMaven, NyistMaven, SjtuMaven, NeoMaven }
            : new[] { NeoMaven, MirrorMaven, NyistMaven, SjtuMaven };

        var jar = await DownloadInstallerAsync(
            sources.Select(s => s + relative), $"neoforge-{neoVersion}-installer.jar", progress, ct).ConfigureAwait(false);
        try
        {
            Exception? last = null;
            foreach (var source in sources)
            {
                try
                {
                    progress?.Report($"正在使用下载源安装 NeoForge：{source}");
                    // 官方源不加 --mirror；镜像源让安装器从镜像拉取依赖
                    return await RunInstallerAsync(jar, gameDir, javaPath,
                        source == NeoMaven ? null : source, progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    last = ex;
                    progress?.Report($"该下载源安装失败，尝试下一个：{ex.Message}");
                }
            }
            throw new InvalidOperationException(
                "NeoForge 安装失败：已尝试全部下载源（官方 / BMCLAPI / 南洋理工 / 上海交大）。\n" +
                "常见原因：网络无法访问 NeoForge 官方仓库，或镜像尚未缓存该版本所需的补丁文件。\n" +
                "建议：稍后重试、换用较旧的 NeoForge 版本、为系统开启代理，或改用 Forge。\n\n" +
                (last?.Message ?? ""), last);
        }
        finally
        {
            TryDelete(jar);
        }
    }

    private static async Task<string> DownloadInstallerAsync(
        IEnumerable<string> urls, string fileName, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report($"正在下载加载器安装器：{fileName}");
        var dest = Path.Combine(Path.GetTempPath(), "SGCL_loader_" + Guid.NewGuid().ToString("N"),
            fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

        foreach (var url in urls.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await TryDownloadFileAsync(url, dest, ct).ConfigureAwait(false))
            {
                progress?.Report("安装器下载完成，开始安装...");
                return dest;
            }
            progress?.Report($"下载源不可用，尝试下一个：{url}");
        }

        throw new InvalidOperationException("加载器安装器下载失败：已尝试全部下载源，请检查网络或切换下载源后重试。");
    }

    private static async Task<bool> TryDownloadFileAsync(string url, string dest, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            await src.CopyToAsync(fs, ct).ConfigureAwait(false);
            return fs.Length > 0;
        }
        catch when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>用 Java 执行安装器的 --installClient（无图形界面）。</summary>
    private static async Task<string> RunInstallerAsync(
        string jarPath, string gameDir, string? javaPath, string? mirrorBase,
        IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(gameDir);
        EnsureLauncherProfiles(gameDir);

        var expectedId = ReadInstalledVersionId(jarPath);
        var java = JavaLocator.Find(javaPath)
                   ?? throw new InvalidOperationException(
                       "未找到可用的 Java，无法安装 Forge/NeoForge。\n" +
                       "请先在「设置 → 启动设置」点击「下载并配置 Java 21」，或手动填写 java.exe 路径。");

        var psi = new ProcessStartInfo
        {
            FileName = java,
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-Djava.awt.headless=true");
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(jarPath);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(gameDir);
        if (!string.IsNullOrWhiteSpace(mirrorBase))
        {
            psi.ArgumentList.Add("--mirror");
            psi.ArgumentList.Add(mirrorBase);
        }

        var log = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            log.AppendLine(e.Data);
            progress?.Report(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            log.AppendLine(e.Data);
            progress?.Report(e.Data);
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("加载器安装超时（10 分钟），请检查网络后重试。");
        }

        if (proc.ExitCode != 0)
        {
            var logText = log.ToString();
            var hint = logText.Contains("maven.neoforged.net", StringComparison.OrdinalIgnoreCase)
                ? "\n\n提示：当前网络无法访问 NeoForge 官方 Maven 仓库（maven.neoforged.net）。\n" +
                  "请开启系统代理后重试，或改用 Forge 加载器（Forge 仓库可正常访问）。"
                : "";
            throw new InvalidOperationException(
                $"加载器安装失败（退出码 {proc.ExitCode}）。{hint}\n{Tail(logText, TailLength)}");
        }

        var installed = FindInstalledVersionId(gameDir, expectedId);
        if (installed == null)
        {
            throw new InvalidOperationException(
                $"加载器安装结束，但没有找到生成的版本目录。\n{Tail(log.ToString(), TailLength)}");
        }

        progress?.Report($"加载器安装完成：{installed}");
        return installed;
    }

    /// <summary>Forge 安装器要求目标目录存在 launcher_profiles.json，否则直接报错。</summary>
    private static void EnsureLauncherProfiles(string gameDir)
    {
        var path = Path.Combine(gameDir, "launcher_profiles.json");
        if (File.Exists(path)) return;
        File.WriteAllText(path,
            "{\n  \"profiles\": {},\n  \"settings\": { \"language\": \"zh_CN\" },\n  \"version\": 3\n}");
    }

    /// <summary>从安装器 jar 的 install_profile.json 读取将生成的版本 id。</summary>
    private static string? ReadInstalledVersionId(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            var entry = zip.GetEntry("install_profile.json");
            if (entry == null) return null;
            using var reader = new StreamReader(entry.Open());
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        }
        catch { /* 解析失败时改用目录探测 */ }
        return null;
    }

    /// <summary>优先取 install_profile 中的版本名，否则取 versions 下最新生成的、带 json 的目录。</summary>
    private static string? FindInstalledVersionId(string gameDir, string? expectedId)
    {
        var versionsDir = Path.Combine(gameDir, "versions");
        if (expectedId != null)
        {
            var json = Path.Combine(versionsDir, expectedId, expectedId + ".json");
            if (File.Exists(json)) return expectedId;
        }
        if (!Directory.Exists(versionsDir)) return null;

        try
        {
            return Directory.GetDirectories(versionsDir)
                .Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")))
                .OrderByDescending(d => new FileInfo(Path.Combine(d, Path.GetFileName(d) + ".json")).LastWriteTimeUtc)
                .Select(Path.GetFileName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string Tail(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = text.Trim();
        return text.Length <= maxChars ? text : "..." + text[^maxChars..];
    }

    private static void TryDelete(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { /* 临时文件清理失败不影响结果 */ }
    }

    /// <summary>版本号比较：按 . - + 分段，数字段按数值比较。</summary>
    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;

            var a = x.Split('.', '-', '+');
            var b = y.Split('.', '-', '+');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                int cmp = long.TryParse(a[i], out var na) && long.TryParse(b[i], out var nb)
                    ? na.CompareTo(nb)
                    : string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) return cmp;
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
