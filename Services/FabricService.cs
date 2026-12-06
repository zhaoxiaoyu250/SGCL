using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 自己实现 Fabric 安装（不依赖 CmlLib 的 FabricInstaller，避免网络卡住时一直“准备下载”）。
/// 优先使用官方 Fabric Meta，失败自动回退 BMCLAPI 镜像。
/// </summary>
public static class FabricService
{
    private const string OfficialMeta = "https://meta.fabricmc.net";
    private const string MirrorMeta = "https://bmclapi2.bangbang93.com/fabric-meta";
    private const string FabricMavenDefault = "https://maven.fabricmc.net/";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Http = AppInfo.CreateHttpClient(RequestTimeout);

    public static async Task<string> InstallAsync(
        string mcVersion, MinecraftPath path, bool useMirror,
        IProgress<string>? progress, CancellationToken ct)
    {
        var bases = useMirror ? new[] { MirrorMeta, OfficialMeta } : new[] { OfficialMeta, MirrorMeta };
        Exception? lastError = null;

        foreach (var baseUrl in bases)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));

                progress?.Report("正在获取 Fabric 版本列表...");
                var listJson = await Http.GetStringAsync(
                    $"{baseUrl}/v2/versions/loader/{Uri.EscapeDataString(mcVersion)}", timeout.Token).ConfigureAwait(false);
                var loaderVersion = PickLoaderVersion(listJson)
                    ?? throw new InvalidOperationException($"{mcVersion} 没有可用的 Fabric 版本");

                progress?.Report($"正在下载 Fabric {loaderVersion} 配置...");
                var profileJson = await Http.GetStringAsync(
                    $"{baseUrl}/v2/versions/loader/{Uri.EscapeDataString(mcVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json",
                    timeout.Token).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(profileJson);
                var id = doc.RootElement.GetProperty("id").GetString()
                         ?? throw new InvalidOperationException("Fabric 返回的配置缺少版本 id");

                var versionDir = Path.Combine(path.BasePath, "versions", id);
                Directory.CreateDirectory(versionDir);
                File.WriteAllText(Path.Combine(versionDir, id + ".json"), profileJson);

                await DownloadLibrariesAsync(doc.RootElement, path, progress, timeout.Token).ConfigureAwait(false);
                progress?.Report($"Fabric {loaderVersion} 安装完成");
                return id;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex; // 当前源失败，换下一个源
            }
        }

        throw new InvalidOperationException("Fabric 安装失败：" + (lastError?.Message ?? "网络错误"));
    }

    private static string? PickLoaderVersion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        string? first = null;
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (!entry.TryGetProperty("loader", out var loader)) continue;
            if (!loader.TryGetProperty("version", out var ver)) continue;
            var version = ver.GetString();
            if (string.IsNullOrWhiteSpace(version)) continue;
            first ??= version;
            if (loader.TryGetProperty("stable", out var stable) && stable.ValueKind == JsonValueKind.True)
                return version;
        }
        return first;
    }

    /// <summary>下载 profile 里列出的 Fabric 库（体积很小），失败不阻断安装。</summary>
    private static async Task DownloadLibrariesAsync(
        JsonElement profile, MinecraftPath path, IProgress<string>? progress, CancellationToken ct)
    {
        if (!profile.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Array)
            return;

        var librariesDir = Path.Combine(path.BasePath, "libraries");
        var pending = new List<(string Url, string Dest)>();
        foreach (var lib in libs.EnumerateArray())
        {
            var name = lib.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var relative = MavenPath(name);
            if (relative == null) continue;
            var dest = Path.Combine(librariesDir, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(dest)) continue;

            var baseUrl = lib.TryGetProperty("url", out var u) ? u.GetString() : FabricMavenDefault;
            if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = FabricMavenDefault;
            if (!baseUrl.EndsWith('/')) baseUrl += "/";
            pending.Add((baseUrl + relative, dest));
        }

        progress?.Report($"正在下载 Fabric 依赖（{pending.Count} 个）...");
        foreach (var (url, dest) in pending)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(fs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 单个依赖失败不影响启动，启动时 CmlLib 会再补
            }
        }
    }

    /// <summary>把 Maven 坐标转成仓库相对路径。</summary>
    private static string? MavenPath(string name)
    {
        var ext = "jar";
        var at = name.IndexOf('@');
        if (at >= 0)
        {
            ext = name[(at + 1)..];
            name = name[..at];
        }

        var parts = name.Split(':');
        if (parts.Length < 3) return null;

        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length >= 4 ? "-" + parts[3] : "";
        return $"{group}/{artifact}/{version}/{artifact}-{version}{classifier}.{ext}";
    }
}
