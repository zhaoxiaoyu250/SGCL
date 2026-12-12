using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>官网 version.json 中的一条版本信息。</summary>
public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string InstallerUrl { get; init; } = "";
    public long Size { get; init; }
    public string Sha256 { get; init; } = "";
    public string Notes { get; init; } = "";
    public string SourcePath { get; init; } = "";
}

/// <summary>
/// 读取官网最新版本号并下载安装包。远程更新源只接受 https；
/// 下载后强制校验 SHA-256，校验不通过一律删除并拒绝执行。
/// </summary>
public static class UpdateService
{
    // 元数据（version.json）很短，单独用短超时；安装包下载用长超时
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);
    private const double ProgressReportStep = 1.0;

    private static readonly HttpClient MetaHttp =
        AppInfo.CreateHttpClient(MetadataTimeout, AppInfo.UpdateUserAgent);

    private static readonly HttpClient Http =
        AppInfo.CreateHttpClient(DownloadTimeout, AppInfo.UpdateUserAgent);

    /// <summary>
    /// 按优先级列出候选更新源：用户显式配置（远程必须 https）→ 程序目录下的 version.json。
    /// 不再枚举用户桌面/文档/盘根等可写目录，避免本地文件把更新源指向恶意安装包。
    /// </summary>
    public static IEnumerable<string> ResolveCandidates(string? configured)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var value = path.Trim();
            if (seen.Add(value)) result.Add(value);
        }

        if (!string.IsNullOrWhiteSpace(configured))
        {
            var custom = configured.Trim();
            // 允许直接填网站目录（本地路径）
            if (!custom.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !IsHttp(custom))
                custom = Path.Combine(custom, "version.json");
            Add(custom);
        }

        // 程序目录旁的 version.json 仅供离线安装包内置使用
        var baseDir = AppContext.BaseDirectory;
        Add(Path.Combine(baseDir, "version.json"));

        return result;
    }

    /// <summary>校验更新源协议：远程地址必须是 https，本地路径放行。</summary>
    public static bool IsAllowedSource(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var v = value.Trim();
        if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
        if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
        // 其余按本地路径处理，必须是绝对路径或不含协议
        return !v.Contains("://", StringComparison.Ordinal);
    }

    public static async Task<(UpdateInfo? Info, string? Error)> CheckAsync(string? configured, CancellationToken ct = default)
    {
        string? lastError = null;

        foreach (var source in ResolveCandidates(configured))
        {
            try
            {
                var json = await ReadTextAsync(source, ct);
                var info = Parse(json, source);
                if (info == null) { lastError = "version.json 格式不正确"; continue; }
                return (info, null);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        return (null, lastError ?? "未找到可用的更新源，请检查更新源地址");
    }

    private static async Task<string> ReadTextAsync(string source, CancellationToken ct)
    {
        if (IsHttp(source))
            return await MetaHttp.GetStringAsync(source, ct).ConfigureAwait(false);
        if (!File.Exists(source))
            throw new FileNotFoundException("未找到 version.json", source);
        return await File.ReadAllTextAsync(source, ct).ConfigureAwait(false);
    }

    private static UpdateInfo? Parse(string json, string source)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var version = GetString(root, "version");
        if (string.IsNullOrWhiteSpace(version)) return null;

        var installer = GetString(root, "installer");
        if (string.IsNullOrWhiteSpace(installer)) installer = GetString(root, "installerUrl");
        if (string.IsNullOrWhiteSpace(installer)) installer = GetString(root, "url");

        var size = root.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
            ? s.GetInt64() : 0;

        return new UpdateInfo
        {
            Version = version.Trim(),
            InstallerUrl = ResolveInstaller(source, installer),
            Size = size,
            Sha256 = GetString(root, "sha256").Trim(),
            Notes = GetString(root, "notes"),
            SourcePath = source
        };
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? "" : "";

    private static string ResolveInstaller(string source, string installer)
    {
        if (string.IsNullOrWhiteSpace(installer)) return "";
        if (IsHttp(installer) || Path.IsPathRooted(installer)) return installer;
        if (IsHttp(source)) return new Uri(new Uri(source), installer).ToString();
        var dir = Path.GetDirectoryName(source) ?? AppContext.BaseDirectory;
        return Path.GetFullPath(Path.Combine(dir, installer));
    }

    private static bool IsHttp(string value) =>
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>比较版本号，1.0.0 与 1.0 视为相同。</summary>
    public static bool IsNewer(string latest, string current)
    {
        if (!TryParseVersion(latest, out var l) || !TryParseVersion(current, out var c)) return false;
        return l > c;
    }

    /// <summary>
    /// 严格解析 1~4 段纯数字版本号；超过 4 段或含非数字（如 1.0.3-beta）一律视为无法比较。
    /// </summary>
    private static bool TryParseVersion(string text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Trim().TrimStart('v', 'V').Split('.');
        if (parts.Length == 0 || parts.Length > 4) return false;

        var nums = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 0)
                return false;
            nums[i] = n;
        }
        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    /// <summary>下载安装包到临时目录；本地路径与网络地址都支持。</summary>
    public static async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<double>? progress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.InstallerUrl))
            throw new InvalidOperationException("版本信息中没有安装包地址");

        // 文件名带随机段，避免落在可预测路径被同机低权限进程抢先替换
        var target = Path.Combine(Path.GetTempPath(),
            $"SGCL-Setup-{info.Version}-{Guid.NewGuid():N}.exe");
        if (File.Exists(target)) File.Delete(target);

        if (!IsHttp(info.InstallerUrl))
        {
            if (!File.Exists(info.InstallerUrl))
                throw new FileNotFoundException("未找到安装包", info.InstallerUrl);
            File.Copy(info.InstallerUrl, target, true);
            progress?.Report(100);
            // 本地文件同样要过下面的哈希校验，不在此处提前返回
        }
        else
        {
            using var response = await Http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? info.Size;

            try
            {
                await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[AppInfo.DownloadBufferSize];
                    long done = 0;
                    var lastReported = -1.0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await dest.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        if (total > 0)
                        {
                            var percent = done * 100.0 / total;
                            if (percent - lastReported >= ProgressReportStep)
                            {
                                progress?.Report(percent);
                                lastReported = percent;
                            }
                        }
                    }
                }
                progress?.Report(100);
            }
            catch
            {
                // 下载中断时清理不完整的安装包，避免下次被当成有效文件复用
                TryDeleteFile(target);
                throw;
            }
        }

        if (info.Size > 0 && new FileInfo(target).Length != info.Size)
        {
            TryDeleteFile(target);
            throw new IOException("安装包大小与版本信息不一致，可能下载不完整");
        }

        // 强制校验 SHA-256：缺少哈希或校验失败都必须拒绝执行，防止被替换/篡改的安装包提权运行
        if (string.IsNullOrWhiteSpace(info.Sha256))
        {
            TryDeleteFile(target);
            throw new IOException("版本信息缺少 SHA-256，出于安全考虑已拒绝执行安装包");
        }

        string actual;
        await using (var fs = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));

        if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(target);
            throw new IOException("安装包 SHA-256 校验失败，已拒绝执行（文件可能被篡改或下载损坏）");
        }

        return target;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
