using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.Auth.Microsoft.Sessions;
using CmlLib.Core.FileExtractors;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ModLoaders.QuiltMC;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.VersionLoader;
using CmlLib.Core.VersionMetadata;
using Microsoft.Win32;
using ShiningGlowCraftLauncher.Models;
using XboxAuthNet.Game.Accounts;
using XboxAuthNet.OAuth;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 封装 CmlLib MinecraftLauncher：下载源切换、并发控制、进度事件（仅订阅一次）、
/// 版本扫描/下载/启动、指定目录安装、Fabric/Quilt 安装、微软登录。
/// </summary>
public sealed class LaunchService : IDisposable
{
    // 与设置页滑块上限（128）保持一致，否则用户选 64/128 会被静默压回 32
    private const int MaxThreadsHardLimit = 128;
    private const int DefaultThreads = 8;
    private const int InstallerMaxChecker = 4;
    private const int InstallerBoundedCapacity = 100;
    private const int MaxInheritDepth = 4;
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(10);

    // 复用的空进度对象：CmlLib 要求非空，避免每次下载都 new 两个空委托
    private static readonly Progress<ByteProgress> NoopByteProgress = new(_ => { });

    /// <summary>
    /// CmlLib 4.x 的 InstallAsync / InstallAndBuildProcessAsync 只通过传入的 IProgress 报告进度，
    /// 不会触发 FileProgressChanged 事件；这里包一层，同时转发给调用方进度与事件订阅者。
    /// </summary>
    private IProgress<InstallerProgressChangedEventArgs> CreateFileProgress(
        IProgress<InstallerProgressChangedEventArgs>? target) =>
        new ForwardProgress(e =>
        {
            target?.Report(e);
            FileProgressChanged?.Invoke(this, e);
        });

    private sealed class ForwardProgress : IProgress<InstallerProgressChangedEventArgs>
    {
        private readonly Action<InstallerProgressChangedEventArgs> _onReport;
        public ForwardProgress(Action<InstallerProgressChangedEventArgs> onReport) => _onReport = onReport;
        public void Report(InstallerProgressChangedEventArgs value) => _onReport(value);
    }

    private readonly HttpClient _http;
    private MinecraftLauncher? _launcher;
    private JELoginHandler? _msHandler;
    private string _gamePath;
    private string _downloadSource = "official";
    private int _maxDownloadThreads = DefaultThreads;
    /// <summary>官方源失败后已强制切到镜像（用户设置不变）。</summary>
    private bool _mirrorForced;

    /// <summary>文件下载进度（每个文件完成时触发）。只订阅一次，不会重复累加。</summary>
    public event EventHandler<InstallerProgressChangedEventArgs>? FileProgressChanged;

    /// <summary>官方源失败、已自动回退到 BMCLAPI 镜像时触发。</summary>
    public event EventHandler? MirrorFallbackActivated;

    public LaunchService()
    {
        // 修复：原先未设超时，网络异常时可能无限挂起；并统一 User-Agent
        _http = AppInfo.CreateHttpClient(HttpTimeout);
        _gamePath = ConfigService.DefaultGamePath();
        CurrentPath = new MinecraftPath(_gamePath);
    }

    public MinecraftPath CurrentPath { get; private set; }

    /// <summary>用新配置重建启动器（切换游戏路径/下载源/并发后调用）。</summary>
    public void Configure(string gamePath, string downloadSource, int maxDownloadThreads)
    {
        _gamePath = string.IsNullOrWhiteSpace(gamePath) ? ConfigService.DefaultGamePath() : gamePath;
        _downloadSource = downloadSource;
        _maxDownloadThreads = Math.Clamp(maxDownloadThreads, 1, MaxThreadsHardLimit);
        _mirrorForced = false; // 用户显式改配置后，重新按设置尝试
        RebuildLauncher();
    }

    private bool UseMirror => _downloadSource == "bmclapi" || _mirrorForced;

    /// <summary>按路径与下载源构造参数（供当前启动器和临时安装器共用）。</summary>
    private MinecraftLauncherParameters CreateParameters(MinecraftPath path, bool useMirror, int maxThreads)
    {
        var parameters = MinecraftLauncherParameters.CreateDefault(path, _http);

        // 镜像切换：不改 MojangServer 的 readonly 静态字段（运行时会抛 FieldAccessException），
        // 而是通过构造器/属性注入镜像地址。官方源即 CreateDefault 的默认值，无需处理。
        if (useMirror)
        {
            parameters.VersionLoader = new MojangJsonVersionLoaderV2(
                path,
                _http,
                "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json");

            if (parameters.FileExtractors is { } extractors)
            {
                foreach (var extractor in extractors)
                {
                    switch (extractor)
                    {
                        case LibraryFileExtractor lib:
                            lib.LibraryServer = "https://bmclapi2.bangbang93.com/maven/";
                            break;
                        case AssetFileExtractor asset:
                            asset.AssetServer = "https://bmclapi2.bangbang93.com/assets/";
                            break;
                    }
                }
            }
        }

        parameters.GameInstaller = new ParallelGameInstaller(
            maxChecker: InstallerMaxChecker,
            maxDownloader: Math.Clamp(maxThreads, 1, MaxThreadsHardLimit),
            boundedCapacity: InstallerBoundedCapacity,
            httpClient: _http);
        return parameters;
    }

    private void RebuildLauncher()
    {
        CurrentPath = new MinecraftPath(_gamePath);
        _launcher = new MinecraftLauncher(CreateParameters(CurrentPath, UseMirror, _maxDownloadThreads));
        // 关键：只在此处订阅一次，避免重复下载时回调刷屏
        _launcher.FileProgressChanged += OnFileProgressChanged;
    }

    private void OnFileProgressChanged(object? sender, InstallerProgressChangedEventArgs e)
        => FileProgressChanged?.Invoke(this, e);

    private void EnsureLauncher()
    {
        if (_launcher is null)
            RebuildLauncher();
    }

    // ===== 版本 =====

    public string[] GetLocalVersions()
    {
        var versionsDir = Path.Combine(_gamePath, "versions");
        if (!Directory.Exists(versionsDir)) return Array.Empty<string>();
        // 只列出真正含版本 json 的目录，避免把无效子目录当成可启动版本
        return Directory.GetDirectories(versionsDir)
            .Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>显示名 → 真实目录名 的映射（用于把加载器版本显示成纯游戏版本）。</summary>
    public readonly Dictionary<string, string> DisplayToRealVersion = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>显示名 → 真实版本目录名（Fabric/Forge 加载器目录）；无映射时回退原值。</summary>
    public string ResolveRealVersion(string? display) =>
        !string.IsNullOrWhiteSpace(display) && DisplayToRealVersion.TryGetValue(display, out var real)
        && !string.IsNullOrWhiteSpace(real) ? real : display ?? "";

    /// <summary>
    /// 可显示、可选择的版本列表：
    /// 1) 排除仅作为其他版本 inheritsFrom 父版本的原版目录
    /// 2) 加载器版本（如 "fabric-loader-0.20.1-26.4.1"）不显示原名，
    ///    只显示提取出的游戏版本号（如 "26.4.1"）。安装模组时自动从版本 json 识别加载器。
    /// </summary>
    public string[] GetSelectableVersions()
    {
        var all = GetLocalVersions();
        if (all.Length <= 1) return all;

        var inheritedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in all)
        {
            try
            {
                var jsonPath = Path.Combine(_gamePath, "versions", name, name + ".json");
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                if (doc.RootElement.TryGetProperty("inheritsFrom", out var parentEl)
                    && parentEl.ValueKind == JsonValueKind.String)
                {
                    var parent = parentEl.GetString();
                    if (!string.IsNullOrWhiteSpace(parent)) inheritedParents.Add(parent);
                }
            }
            catch { }
        }

        DisplayToRealVersion.Clear();
        var loaderKeywords = new[] { "forge", "fabric", "neoforge", "quilt", "lite" };
        var result = new List<string>();

        foreach (var name in all)
        {
            if (inheritedParents.Contains(name)) continue;

            var lower = name.ToLowerInvariant();
            bool isLoaderVariant = loaderKeywords.Any(k => lower.Contains(k));

            if (isLoaderVariant)
            {
                // 从 "fabric-loader-0.20.1-26.4.1" 提取游戏版本 "26.4.1"
                var parts = name.Split('-');
                var gameVer = parts[^1]; // 最后一段是游戏版本
                if (!string.IsNullOrWhiteSpace(gameVer))
                {
                    // 映射显示名 → 真实目录名
                    DisplayToRealVersion[gameVer] = name;
                    if (!result.Contains(gameVer))
                        result.Add(gameVer);
                }
            }
            else
            {
                // 纯游戏版本，直接显示
                result.Add(name);
                DisplayToRealVersion[name] = name;
            }
        }

        return result.Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// 自动识别某个本地版本装了什么加载器（forge / neoforge / fabric / quilt / 无）。
    /// 通过读版本 json 的 mainClass / id / libraries 判断。
    /// </summary>
    public string DetectLoader(string versionName)
    {
        try
        {
            var versionsDir = Path.Combine(_gamePath, "versions");
            // 1) 先找同名目录
            var actualDir = Path.Combine(versionsDir, versionName);
            if (!Directory.Exists(actualDir))
            {
                // 2) 找"以 -版本名 结尾"的目录（如 fabric-0.16.5-1.20.1）
                var match = Directory.GetDirectories(versionsDir)
                    .FirstOrDefault(d => Path.GetFileName(d)!.EndsWith("-" + versionName, StringComparison.OrdinalIgnoreCase));
                if (match != null) actualDir = match;
            }
            var jsonPath = Path.Combine(actualDir, Path.GetFileName(actualDir) + ".json");
            if (!File.Exists(jsonPath)) return "";

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            // 检查 id
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                var id = idEl.GetString()!.ToLowerInvariant();
                if (id.Contains("forge")) return "forge";
                if (id.Contains("neoforge")) return "neoforge";
                if (id.Contains("fabric")) return "fabric";
                if (id.Contains("quilt")) return "quilt";
            }
            // 检查 mainClass
            if (root.TryGetProperty("mainClass", out var mcEl) && mcEl.ValueKind == JsonValueKind.String)
            {
                var mc = mcEl.GetString()!.ToLowerInvariant();
                if (mc.Contains("fabric")) return "fabric";
                if (mc.Contains("quilt")) return "quilt";
                if (mc.Contains("forge")) return "forge";
                if (mc.Contains("neoforge")) return "neoforge";
            }
            // 检查 libraries 里的加载器关键字
            if (root.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array)
            {
                foreach (var lib in libs.EnumerateArray())
                {
                    if (!lib.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;
                    var libName = nameEl.GetString()!.ToLowerInvariant();
                    if (libName.Contains("fabric")) return "fabric";
                    if (libName.Contains("forge")) return "forge";
                    if (libName.Contains("neoforge")) return "neoforge";
                    if (libName.Contains("quilt")) return "quilt";
                }
            }
        }
        catch { }
        return "";
    }

    public async Task<IVersionMetadata[]> GetOnlineVersionsAsync()
    {
        EnsureLauncher();
        try
        {
            return await FetchVersionsAsync(_launcher!);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // 游戏目录不可写（例如装在 Program Files）时，版本清单无法缓存：
            // 改用临时目录只读取在线列表，保证「原版游戏」页仍能显示版本并下载到其他目录
            return await FetchVersionsFromTempAsync(UseMirror).ConfigureAwait(false);
        }
        catch (Exception) when (!UseMirror)
        {
            // 官方源不可达时自动回退镜像再试一次
            ActivateMirrorFallback();
            try
            {
                return await FetchVersionsAsync(_launcher!).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return await FetchVersionsFromTempAsync(true).ConfigureAwait(false);
            }
        }
    }

    private static async Task<IVersionMetadata[]> FetchVersionsAsync(MinecraftLauncher launcher)
    {
        var col = await launcher.GetAllVersionsAsync().ConfigureAwait(false);
        return col.Cast<IVersionMetadata>().ToArray();
    }

    private async Task<IVersionMetadata[]> FetchVersionsFromTempAsync(bool useMirror)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "SGCL_version_cache");
        Directory.CreateDirectory(tempDir);
        var launcher = new MinecraftLauncher(CreateParameters(new MinecraftPath(tempDir), useMirror, _maxDownloadThreads));
        return await FetchVersionsAsync(launcher).ConfigureAwait(false);
    }

    public async Task DownloadVersionAsync(string version)
    {
        EnsureLauncher();
        var fileProgress = CreateFileProgress(null);
        try
        {
            await _launcher!.InstallAsync(version, fileProgress, NoopByteProgress, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) when (!UseMirror)
        {
            ActivateMirrorFallback();
            await _launcher!.InstallAsync(version, fileProgress, NoopByteProgress, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>官方源失败后强制镜像重建启动器并通知 UI。</summary>
    private void ActivateMirrorFallback()
    {
        if (_mirrorForced) return;
        _mirrorForced = true;
        RebuildLauncher();
        MirrorFallbackActivated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 把指定版本安装到任意目录（下载弹窗使用），可选同时安装 Fabric/Quilt。
    /// 返回最终可启动的版本名（加载器安装成功时为其新版本名）。
    /// </summary>
    public async Task<string> InstallVersionToAsync(
        string version,
        string targetDir,
        string downloadSource,
        int maxThreads,
        string loader,
        string? loaderVersion = null,
        string? javaPath = null,
        IProgress<InstallerProgressChangedEventArgs>? progress = null,
        IProgress<string>? loaderProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
            throw new ArgumentException("安装目录不能为空", nameof(targetDir));

        Directory.CreateDirectory(targetDir);
        var path = new MinecraftPath(targetDir);
        bool useMirror = downloadSource == "bmclapi";
        Exception? firstError = null;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            var launcher = new MinecraftLauncher(CreateParameters(path, useMirror || attempt == 1, maxThreads));
            // CmlLib 4.x 不会触发 FileProgressChanged 事件，必须把进度对象传进 InstallAsync
            var fileProgress = CreateFileProgress(progress);
            try
            {
                loaderProgress?.Report($"正在获取 {version} 的版本信息...");
                await launcher.InstallAsync(version, fileProgress, NoopByteProgress, cancellationToken).ConfigureAwait(false);

                loaderProgress?.Report("原版下载完成，正在安装加载器...");
                return loader switch
                {
                    "fabric" => await FabricService.InstallAsync(version, path, useMirror || attempt == 1,
                        loaderProgress, cancellationToken).ConfigureAwait(false),
                    "quilt" => await new QuiltInstaller(_http).Install(version, path).ConfigureAwait(false) ?? version,
                    "forge" => await LoaderService.InstallForgeAsync(
                        version, RequireLoaderVersion(loader, loaderVersion), targetDir, javaPath,
                        useMirror || attempt == 1, loaderProgress, cancellationToken).ConfigureAwait(false),
                    "neoforge" => await LoaderService.InstallNeoForgeAsync(
                        RequireLoaderVersion(loader, loaderVersion), targetDir, javaPath,
                        useMirror || attempt == 1, loaderProgress, cancellationToken).ConfigureAwait(false),
                    _ => version
                };
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                firstError = ex;
                if (useMirror || attempt == 1) throw;
                MirrorFallbackActivated?.Invoke(this, EventArgs.Empty);
            }
        }

        throw firstError ?? new InvalidOperationException("下载失败");
    }

    private static string RequireLoaderVersion(string loader, string? loaderVersion)
    {
        if (string.IsNullOrWhiteSpace(loaderVersion))
            throw new InvalidOperationException($"请先选择要安装的 {loader} 版本");
        return loaderVersion.Trim();
    }

    // ===== 启动 =====

    public static MLaunchOption BuildLaunchOption(
        MSession session,
        int maxRamMb,
        string javaPath,
        string extraJvmArguments = "",
        int screenWidth = 854,
        int screenHeight = 480,
        bool fullScreen = false)
    {
        var option = new MLaunchOption
        {
            Session = session,
            MaximumRamMb = maxRamMb,
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            FullScreen = fullScreen
        };
        // 留空时让 CmlLib 按版本自动探测 Java。原来写死 "java" 会忽略系统已安装的 Java，导致启动失败
        if (!string.IsNullOrWhiteSpace(javaPath))
            option.JavaPath = javaPath;
        if (!string.IsNullOrWhiteSpace(extraJvmArguments))
        {
            // 支持引号包裹的含空格参数（如 -Dfoo="a b"），不再按空格裸拆
            option.ExtraJvmArguments = SplitCommandLine(extraJvmArguments)
                .Select(token => new MArgument(token))
                .ToArray();
        }
        return option;
    }

    /// <summary>按 Windows 命令行引号规则拆分参数：双引号内的空格不作为分隔符。</summary>
    internal static IEnumerable<string> SplitCommandLine(string input)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        var inQuote = false;
        foreach (var ch in input)
        {
            if (ch == '"')
            {
                inQuote = !inQuote;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !inQuote)
            {
                if (sb.Length > 0)
                {
                    list.Add(sb.ToString());
                    sb.Clear();
                }
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }

    public async Task<Process?> LaunchAsync(string version, MLaunchOption option, bool installIfNeeded = true)
    {
        EnsureLauncher();
        // 显示名 → 真实版本目录名：装了 Fabric/Forge 时下拉框显示「1.20.1」，
        // 必须换成加载器目录名再交给 CmlLib，否则启动的是不带加载器的裸原版
        version = ResolveRealVersion(version);
        try
        {
            if (installIfNeeded)
            {
                // 传进度对象，启动前补全文件时界面才能刷新下载进度
                return await _launcher!.InstallAndBuildProcessAsync(
                    version, option, CreateFileProgress(null), NoopByteProgress, CancellationToken.None).ConfigureAwait(false);
            }

            // 文件已完整：跳过下载，直接构建并启动进程
            var process = await _launcher!.BuildProcessAsync(version, option, CancellationToken.None).ConfigureAwait(false);
            try { _ = process.Id; }
            catch (InvalidOperationException) { process.Start(); }
            return process;
        }
        catch (Exception) when (!UseMirror && installIfNeeded)
        {
            // 启动前若需补全游戏文件，官方源不可达时自动回退镜像重试
            ActivateMirrorFallback();
            return await _launcher!.InstallAndBuildProcessAsync(
                version, option, CreateFileProgress(null), NoopByteProgress, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 检查版本文件是否齐全（版本 json、客户端 jar、资源索引、库文件）。
    /// 齐全则启动时无需再下载，直接启动。
    /// </summary>
    public bool IsVersionReady(string version)
    {
        try
        {
            // 与 LaunchAsync 一致：按真实版本目录检查文件是否齐全
            return CheckVersionReady(ResolveRealVersion(version), 0);
        }
        catch
        {
            return false;
        }
    }

    private bool CheckVersionReady(string version, int depth)
    {
        if (depth > MaxInheritDepth) return false;

        var dir = Path.Combine(_gamePath, "versions", version);
        var jsonPath = Path.Combine(dir, version + ".json");
        if (!File.Exists(jsonPath)) return false;

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;

        // 继承版本：先确认父版本完整
        if (root.TryGetProperty("inheritsFrom", out var inherited))
        {
            var parent = inherited.GetString();
            if (string.IsNullOrWhiteSpace(parent) || !CheckVersionReady(parent, depth + 1))
                return false;
        }
        else
        {
            var jarName = root.TryGetProperty("jar", out var jar) ? jar.GetString() : version;
            if (string.IsNullOrWhiteSpace(jarName)) jarName = version;
            if (!File.Exists(Path.Combine(dir, jarName + ".jar"))) return false;
        }

        // 资源索引
        if (root.TryGetProperty("assetIndex", out var assetIndex)
            && assetIndex.TryGetProperty("id", out var assetId))
        {
            var id = assetId.GetString();
            if (!string.IsNullOrWhiteSpace(id)
                && !File.Exists(Path.Combine(_gamePath, "assets", "indexes", id + ".json")))
                return false;
        }

        // 库文件（只检查 Windows 上实际会用到的普通库）
        if (root.TryGetProperty("libraries", out var libraries)
            && libraries.ValueKind == JsonValueKind.Array)
        {
            foreach (var lib in libraries.EnumerateArray())
            {
                if (!lib.TryGetProperty("downloads", out var downloads)) continue;
                if (!downloads.TryGetProperty("artifact", out var artifact)) continue;
                if (!artifact.TryGetProperty("path", out var pathElement)) continue;
                var rel = pathElement.GetString();
                if (string.IsNullOrWhiteSpace(rel)) continue;
                // 按 rules 过滤：Linux/macOS 专用库在 Windows 上不需要，避免误判为「文件缺失」而重复下载
                if (!IsLibraryAllowedOnWindows(lib)) continue;
                if (!File.Exists(Path.Combine(_gamePath, "libraries", rel))) return false;
            }
        }

        return true;
    }

    /// <summary>按 Mojang 规则判断该库在当前 Windows 平台是否启用。</summary>
    private static bool IsLibraryAllowedOnWindows(JsonElement lib)
    {
        if (!lib.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
            return true; // 无 rules 视为全平台启用

        bool result = false; // 有 rules 时默认不启用
        foreach (var rule in rules.EnumerateArray())
        {
            bool matches = true;
            if (rule.TryGetProperty("os", out var os)
                && os.TryGetProperty("name", out var osName))
            {
                var name = osName.GetString();
                if (!string.IsNullOrWhiteSpace(name)
                    && !name.Equals("windows", StringComparison.OrdinalIgnoreCase))
                    matches = false;
            }
            if (!matches) continue;
            var action = rule.TryGetProperty("action", out var a) ? a.GetString() : "allow";
            result = !string.Equals(action, "disallow", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    // ===== 加载器 =====

    public async Task<string?> InstallFabricAsync(string gameVersion)
    {
        EnsureLauncher();
        var installer = new FabricInstaller(_http);
        return await installer.Install(gameVersion, CurrentPath).ConfigureAwait(false);
    }

    public async Task<string?> InstallQuiltAsync(string gameVersion)
    {
        EnsureLauncher();
        var installer = new QuiltInstaller(_http);
        return await installer.Install(gameVersion, CurrentPath).ConfigureAwait(false);
    }

    // ===== 微软登录 =====

    private JELoginHandler EnsureMsHandler() =>
        _msHandler ??= new JELoginHandlerBuilder()
            .WithAccountManager(CreateProtectedAccountManager())
            .Build();

    /// <summary>
    /// 用 DPAPI 加密的存储构建账号管理器：令牌落盘为密文，只有当前 Windows 用户能解密。
    /// 序列化仍交给 CmlLib，避免在文件外再套一层导致读写冲突。
    /// </summary>
    private static JsonXboxGameAccountManager CreateProtectedAccountManager()
    {
        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        return new JsonXboxGameAccountManager(
            new DpapiTokenStorage(ConfigService.AccountStorePath),
            JEGameAccount.FromSessionStorage,
            options);
    }

    /// <summary>检测系统是否安装了 WebView2 运行时（微软登录窗口依赖）。</summary>
    public static bool IsWebView2RuntimeInstalled()
    {
        const string guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        var keyPaths = new[]
        {
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + guid,
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid
        };
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var keyPath in keyPaths)
            {
                try
                {
                    using var key = root.OpenSubKey(keyPath);
                    if (key?.GetValue("pv") is string pv && !string.IsNullOrWhiteSpace(pv))
                        return true;
                }
                catch { /* 无权限时忽略 */ }
            }
        }
        return false;
    }

    /// <summary>尝试用已缓存的账号静默登录（不弹窗）。失败返回 null。</summary>
    public async Task<MSession?> TrySilentMicrosoftLoginAsync()
    {
        if (!File.Exists(ConfigService.AccountStorePath)) return null;
        try
        {
            return await EnsureMsHandler().AuthenticateSilently().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>交互式微软登录（弹出 WebView2 登录窗口）。</summary>
    public async Task<MSession?> LoginMicrosoftAsync()
    {
        if (!IsWebView2RuntimeInstalled())
        {
            throw new InvalidOperationException(
                "系统未安装 Microsoft Edge WebView2 运行时，无法打开微软登录窗口。\n" +
                "请安装后重试：https://go.microsoft.com/fwlink/p/?LinkId=2124703");
        }

        return await EnsureMsHandler().AuthenticateInteractively();
    }

    /// <summary>
    /// 清除本地微软账号缓存（用于登录异常时重来）。
    /// 先调用库的 Signout 让令牌失效，再删除本地密文文件；删除失败会抛出，
    /// 以便界面明确告知用户“未能清除本地凭据”，而不是静默留下令牌。
    /// </summary>
    public async Task ClearMicrosoftAccountAsync()
    {
        try
        {
            if (_msHandler != null)
                await _msHandler.Signout().ConfigureAwait(false);
        }
        catch { /* 缓存已损坏时忽略 */ }

        _msHandler = null;
        TryDeleteTokenFile();
    }

    private static void TryDeleteTokenFile()
    {
        var path = ConfigService.AccountStorePath;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.Delete(path);
                return;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }

        if (File.Exists(path))
            throw new IOException("未能删除本地登录凭据文件，可能被其他进程占用。请关闭启动器后手动删除：" + path);
    }

    /// <summary>把登录异常翻译成用户能看懂的中文排查建议。</summary>
    public static string DescribeLoginException(Exception ex)
    {
        var flat = Flatten(ex);
        var sb = new StringBuilder();
        sb.AppendLine("微软登录失败：");

        foreach (var e in flat)
        {
            switch (e)
            {
                case MicrosoftOAuthException oauth:
                    sb.AppendLine("• 微软账号授权失败");
                    if (!string.IsNullOrWhiteSpace(oauth.Error))
                        sb.AppendLine($"  错误代码：{oauth.Error}");
                    if (!string.IsNullOrWhiteSpace(oauth.ErrorDescription))
                        sb.AppendLine($"  说明：{oauth.ErrorDescription}");
                    break;

                case JEAuthException je:
                    sb.AppendLine("• 已登录微软账号，但获取 Xbox / Minecraft 档案失败");
                    if (!string.IsNullOrWhiteSpace(je.ErrorType))
                        sb.AppendLine($"  类型：{je.ErrorType}");
                    if (!string.IsNullOrWhiteSpace(je.ErrorMessage))
                        sb.AppendLine($"  说明：{je.ErrorMessage}");
                    else if (!string.IsNullOrWhiteSpace(je.Message))
                        sb.AppendLine($"  说明：{je.Message}");
                    break;

                default:
                    var text = e.Message;
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    if (e.GetType().Name.Contains("WebView2RuntimeNotFound"))
                    {
                        sb.AppendLine("• 未检测到 WebView2 运行时");
                        sb.AppendLine("  请安装：https://go.microsoft.com/fwlink/p/?LinkId=2124703");
                    }
                    else
                    {
                        sb.AppendLine("• " + text);
                    }
                    break;
            }
        }

        sb.AppendLine();
        sb.AppendLine("常见原因与处理：");
        sb.AppendLine("1. 该微软账号未拥有 Minecraft: Java Edition（需在 minecraft.net 购买/绑定）；");
        sb.AppendLine("2. 账号没有 Xbox 档案，或未成年账号受家庭安全限制 —— 请到 xbox.com 创建档案/调整家庭设置；");
        sb.AppendLine("3. 网络无法访问 login.microsoftonline.com / xboxlive.com —— 可尝试更换网络或系统代理后重试；");
        sb.AppendLine("4. 登录窗口显示异常 —— 请安装/修复 WebView2 运行时，并清除本地登录缓存后重试。");
        return sb.ToString().TrimEnd();
    }

    private static List<Exception> Flatten(Exception ex)
    {
        var list = new List<Exception>();
        void Walk(Exception e)
        {
            if (e is AggregateException agg)
            {
                foreach (var inner in agg.InnerExceptions) Walk(inner);
                return;
            }
            list.Add(e);
            if (e.InnerException != null) Walk(e.InnerException);
        }
        Walk(ex);
        return list;
    }

    public void Dispose()
    {
        _http.Dispose();
        _launcher = null!;
        _msHandler = null;
    }
}
