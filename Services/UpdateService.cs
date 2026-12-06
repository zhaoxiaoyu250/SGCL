using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>官网 version.json 中的一条版本信息。</summary>
public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string InstallerUrl { get; init; } = "";
    public long Size { get; init; }
    public string Notes { get; init; } = "";
    public string SourcePath { get; init; } = "";
}

/// <summary>读取官网最新版本号并下载安装包。支持 http(s) 地址与本地 version.json。</summary>
public static class UpdateService
{
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);
    private const double ProgressReportStep = 1.0;

    private static readonly HttpClient Http =
        AppInfo.CreateHttpClient(DownloadTimeout, AppInfo.UpdateUserAgent);

    /// <summary>按优先级列出候选更新源：用户配置 → 程序目录 → 上层目录 → 本机官网目录。</summary>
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
            // 允许直接填网站目录
            if (!custom.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !custom.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                custom = Path.Combine(custom, "version.json");
            Add(custom);
        }

        var baseDir = AppContext.BaseDirectory;
        Add(Path.Combine(baseDir, "version.json"));
        Add(Path.Combine(baseDir, "..", "version.json"));

        foreach (var found in FindLocalSites())
            Add(Path.Combine(found, "version.json"));

        return result;
    }

    /// <summary>在本机常见的站点目录中寻找 version.json，方便本地测试。</summary>
    private static IEnumerable<string> FindLocalSites()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Trae-CN"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Trae-CN"),
            Path.GetPathRoot(Environment.CurrentDirectory) ?? "C:\\"
        };

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> dirs;
            try
            {
                dirs = root.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
                    ? Array.Empty<string>()
                    : Directory.EnumerateDirectories(root);
            }
            catch
            {
                continue;
            }

            foreach (var dir in dirs.Take(40))
            {
                var site = Path.Combine(dir, "sgcl-site");
                if (File.Exists(Path.Combine(site, "version.json")))
                    yield return site;
                if (File.Exists(Path.Combine(dir, "version.json")))
                    yield return dir;
            }
        }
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
            return await Http.GetStringAsync(source, ct).ConfigureAwait(false);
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
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>比较版本号，1.0.0 与 1.0 视为相同。</summary>
    public static bool IsNewer(string latest, string current)
    {
        if (!TryParseVersion(latest, out var l) || !TryParseVersion(current, out var c)) return false;
        return l > c;
    }

    private static bool TryParseVersion(string text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().TrimStart('v', 'V').Split('.');
        var nums = new int[4];
        for (var i = 0; i < 4; i++)
        {
            if (i < parts.Length && int.TryParse(parts[i].Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var n) && n >= 0)
                nums[i] = n;
            else if (i < parts.Length)
                return false;
        }
        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return parts.Length > 0;
    }

    /// <summary>下载安装包到临时目录；本地路径与网络地址都支持。</summary>
    public static async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<double>? progress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.InstallerUrl))
            throw new InvalidOperationException("版本信息中没有安装包地址");

        var target = Path.Combine(Path.GetTempPath(), $"SGCL-Setup-{info.Version}.exe");
        if (File.Exists(target)) File.Delete(target);

        if (!IsHttp(info.InstallerUrl))
        {
            if (!File.Exists(info.InstallerUrl))
                throw new FileNotFoundException("未找到安装包", info.InstallerUrl);
            File.Copy(info.InstallerUrl, target, true);
            progress?.Report(100);
            return target;
        }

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

        if (info.Size > 0 && new FileInfo(target).Length != info.Size)
        {
            TryDeleteFile(target);
            throw new IOException("安装包大小与版本信息不一致，可能下载不完整");
        }
        return target;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
