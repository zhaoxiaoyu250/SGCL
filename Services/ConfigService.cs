using System.IO;
using System.Text.Json;
using ShiningGlowCraftLauncher.Models;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 配置读写服务。配置与账号缓存在 %APPDATA%\SGCL，避免写入安装目录；
/// 存储格式为 JSON，并自动迁移旧版按行 txt 与旧版程序目录中的配置。
/// </summary>
public static class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private const int DefaultRamMb = 4096;
    private const int MinRamMb = 512;
    private const int DefaultMaxThreads = 64;
    private const int MaxThreadsHardLimit = 128;
    private const int MinWindowWidth = 320;
    private const int MinWindowHeight = 240;
    private const int DefaultWindowWidth = 854;
    private const int DefaultWindowHeight = 480;

    // 磁盘探测有写入副作用，缓存结果避免每次取默认路径都写一次测试文件
    private static DriveInfo? _largestDriveCache;
    private static bool _largestDriveResolved;

    public static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;

    /// <summary>用户数据目录（%APPDATA%\SGCL），配置与账号缓存都写在这里。</summary>
    public static string UserDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SGCL");

    public static string GlobalConfigPath => Path.Combine(UserDataDir, "sgcl_config.json");
    public static string LegacyGlobalConfigPath => Path.Combine(BaseDir, "sgcl_config.txt");

    // 旧版本把配置写在程序目录，用于一次性迁移
    private static string LegacyProgramDirConfigPath => Path.Combine(BaseDir, "sgcl_config.json");
    private static string LegacyProgramDirAccountPath => Path.Combine(BaseDir, "sgcl_accounts.bin");

    /// <summary>微软账号缓存文件路径（供 JELoginHandler 持久化）。</summary>
    public static string AccountStorePath => Path.Combine(UserDataDir, "sgcl_accounts.bin");

    static ConfigService()
    {
        try
        {
            Directory.CreateDirectory(UserDataDir);
            MigrateFile(LegacyProgramDirConfigPath, GlobalConfigPath);
            MigrateFile(LegacyProgramDirAccountPath, AccountStorePath);
        }
        catch
        {
            // 用户目录不可用时保持可运行
        }
    }

    /// <summary>把旧版程序目录中的文件迁移到用户目录，成功后删除旧文件。</summary>
    private static void MigrateFile(string oldPath, string newPath)
    {
        try
        {
            if (File.Exists(newPath) || !File.Exists(oldPath)) return;
            File.Copy(oldPath, newPath, false);
            try { File.Delete(oldPath); } catch { /* 安装目录只读时忽略 */ }
        }
        catch
        {
            // 迁移失败保留旧文件，下次启动再尝试
        }
    }

    public static AppConfig LoadGlobal()
    {
        MigrateLegacyGlobalIfNeeded();

        if (File.Exists(GlobalConfigPath))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(GlobalConfigPath));
                if (cfg != null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.GamePath))
                        cfg.GamePath = DefaultGamePath();
                    else if (IsLegacyEmptyGamePath(cfg.GamePath))
                        cfg.GamePath = DefaultGamePath(); // 旧默认目录在 C 盘且为空：迁移到容量最大的非 C 盘
                    if (cfg.LastUsername == null)
                        cfg.LastUsername = string.Empty;
                    if (cfg.MaxDownloadThreads < 1 || cfg.MaxDownloadThreads > MaxThreadsHardLimit)
                        cfg.MaxDownloadThreads = DefaultMaxThreads;
                    if (cfg.GlobalRamMb < MinRamMb)
                        cfg.GlobalRamMb = DefaultRamMb;
                    if (cfg.WindowWidth < MinWindowWidth) cfg.WindowWidth = DefaultWindowWidth;
                    if (cfg.WindowHeight < MinWindowHeight) cfg.WindowHeight = DefaultWindowHeight;
                    if (string.IsNullOrWhiteSpace(cfg.ModSort))
                        cfg.ModSort = "relevance";
                    if (string.IsNullOrWhiteSpace(cfg.ThemeColor))
                        cfg.ThemeColor = "#1772E2";
                    if (string.IsNullOrWhiteSpace(cfg.GcMode) || cfg.GcMode is not ("auto" or "g1" or "zgc"))
                        cfg.GcMode = "auto";
                    return cfg;
                }
            }
            catch
            {
                // JSON 损坏时回退默认，不崩溃
            }
        }
        return new AppConfig { GamePath = DefaultGamePath() };
    }

    public static void SaveGlobal(AppConfig cfg)
    {
        WriteJsonAtomic(GlobalConfigPath, cfg);
    }

    private static void WriteJsonAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = path + ".tmp";
        // 先序列化再写盘：序列化失败时不会留下半成品临时文件
        var json = JsonSerializer.Serialize(value, JsonOpts);
        File.WriteAllText(temp, json);
        try
        {
            File.Move(temp, path, true);
        }
        catch
        {
            // 覆盖失败（目标被占用等）时清理临时文件，避免残留
            TryDeleteFile(temp);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>传统默认目录（C 盘 AppData 下的 .minecraft）。</summary>
    public static string AppDataMinecraftPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

    /// <summary>
    /// 默认游戏目录：优先选择非 C 盘中总容量最大的可写磁盘，
    /// 放在 &lt;盘符&gt;:\SGCL\.minecraft；只有 C 盘可用时才用 AppData。
    /// </summary>
    public static string DefaultGamePath()
    {
        var drive = LargestWritableNonSystemDrive();
        return drive != null
            ? Path.Combine(drive.RootDirectory.FullName, "SGCL", ".minecraft")
            : AppDataMinecraftPath();
    }

    /// <summary>下载 Java 等运行数据的根目录（同样优先非 C 盘最大磁盘）。</summary>
    public static string PreferredDataRoot()
    {
        var drive = LargestWritableNonSystemDrive();
        if (drive != null)
        {
            var root = Path.Combine(drive.RootDirectory.FullName, "SGCL");
            try
            {
                Directory.CreateDirectory(root);
                return root;
            }
            catch { /* 目录建立失败时回退用户目录 */ }
        }
        try
        {
            Directory.CreateDirectory(UserDataDir);
            return UserDataDir;
        }
        catch { }
        return BaseDir;
    }

    /// <summary>
    /// 用于「新下载」的目录：如果目标在 C 盘且存在可写的非 C 盘，
    /// 返回非 C 盘的最大磁盘默认目录；否则原样返回。
    /// </summary>
    public static string PreferNonSystemDrive(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return DefaultGamePath();
            // 提升：Path.GetFullPath 原值只算一次，避免重复计算
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (!full.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase))
                return path;

            var target = DefaultGamePath();
            return string.Equals(full, Path.GetFullPath(target).TrimEnd('\\'),
                       StringComparison.OrdinalIgnoreCase)
                ? path
                : target;
        }
        catch
        {
            return path;
        }
    }

    /// <summary>按总容量从大到小找第一个可写的非 C 固定磁盘（结果缓存，避免重复写入测试文件）。</summary>
    private static DriveInfo? LargestWritableNonSystemDrive()
    {
        if (!_largestDriveResolved)
        {
            _largestDriveCache = FindLargestWritableNonSystemDrive();
            _largestDriveResolved = true;
        }
        return _largestDriveCache;
    }

    private static DriveInfo? FindLargestWritableNonSystemDrive()
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives()
                         .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                         .Where(d => !string.Equals(d.Name.Substring(0, 1), "C", StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(d => d.TotalSize))
            {
                try
                {
                    var probe = Path.Combine(drive.RootDirectory.FullName, "SGCL");
                    Directory.CreateDirectory(probe);
                    var testFile = Path.Combine(probe, ".write_test");
                    File.WriteAllText(testFile, "ok");
                    File.Delete(testFile);
                    return drive;
                }
                catch { /* 该磁盘不可写，尝试下一个 */ }
            }
        }
        catch { /* 磁盘枚举失败按只有 C 盘处理 */ }
        return null;
    }

    /// <summary>是否是旧的 C 盘默认目录且里面没有任何游戏数据（可用于安全迁移）。</summary>
    private static bool IsLegacyEmptyGamePath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (!string.Equals(full, Path.GetFullPath(AppDataMinecraftPath()).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                return false;

            var versions = Path.Combine(full, "versions");
            if (Directory.Exists(versions) && Directory.GetDirectories(versions).Length > 0) return false;
            var mods = Path.Combine(full, "mods");
            if (Directory.Exists(mods) && Directory.GetFiles(mods).Length > 0) return false;
            var saves = Path.Combine(full, "saves");
            if (Directory.Exists(saves) && Directory.GetDirectories(saves).Length > 0) return false;

            return !string.Equals(DefaultGamePath(), path, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void MigrateLegacyGlobalIfNeeded()
    {
        if (!File.Exists(LegacyGlobalConfigPath) || File.Exists(GlobalConfigPath))
            return;

        try
        {
            var lines = File.ReadAllLines(LegacyGlobalConfigPath);
            var cfg = new AppConfig();
            if (lines.Length >= 1 && !string.IsNullOrWhiteSpace(lines[0]))
                cfg.GamePath = lines[0];
            if (lines.Length >= 2) { int.TryParse(lines[1], out var ram); cfg.GlobalRamMb = ram; }
            if (lines.Length >= 3) cfg.JavaPath = lines[2];
            if (string.IsNullOrWhiteSpace(cfg.GamePath))
                cfg.GamePath = DefaultGamePath();

            SaveGlobal(cfg);
            File.Copy(LegacyGlobalConfigPath, LegacyGlobalConfigPath + ".bak", true);
            File.Delete(LegacyGlobalConfigPath);
        }
        catch
        {
            // 迁移失败则保留旧文件，下次启动再尝试
        }
    }

    // ===== 版本级配置 =====

    public static string GetVersionConfigPath(string gamePath, string version) =>
        Path.Combine(gamePath, "versions", version, "sgcl_config.json");

    private static string LegacyVersionConfigPath(string gamePath, string version) =>
        Path.Combine(gamePath, "versions", version, "sgcl_version_config.txt");

    private static string LegacyVersionDescPath(string gamePath, string version) =>
        Path.Combine(gamePath, "versions", version, "description.txt");

    public static VersionConfig LoadVersion(string gamePath, string version)
    {
        MigrateLegacyVersionIfNeeded(gamePath, version);

        var path = GetVersionConfigPath(gamePath, version);
        if (File.Exists(path))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<VersionConfig>(File.ReadAllText(path));
                if (cfg != null) return cfg;
            }
            catch { }
        }
        return new VersionConfig();
    }

    public static void SaveVersion(string gamePath, string version, VersionConfig cfg)
    {
        var dir = Path.Combine(gamePath, "versions", version);
        Directory.CreateDirectory(dir);
        WriteJsonAtomic(GetVersionConfigPath(gamePath, version), cfg);
    }

    private static void MigrateLegacyVersionIfNeeded(string gamePath, string version)
    {
        var newPath = GetVersionConfigPath(gamePath, version);
        if (File.Exists(newPath)) return;

        var legacy = LegacyVersionConfigPath(gamePath, version);
        var legacyDesc = LegacyVersionDescPath(gamePath, version);
        if (!File.Exists(legacy) && !File.Exists(legacyDesc)) return;

        try
        {
            var cfg = new VersionConfig();
            if (File.Exists(legacy))
            {
                var lines = File.ReadAllLines(legacy);
                if (lines.Length >= 1) cfg.IsVersionIsolated = lines[0] == "1";
                if (lines.Length >= 2) { int.TryParse(lines[1], out var ram); cfg.RamMb = ram; }
                if (lines.Length >= 3) cfg.JavaPath = lines[2];
            }
            if (File.Exists(legacyDesc))
                cfg.Description = File.ReadAllText(legacyDesc);

            SaveVersion(gamePath, version, cfg);
            if (File.Exists(legacy))
            {
                File.Copy(legacy, legacy + ".bak", true);
                File.Delete(legacy);
            }
            if (File.Exists(legacyDesc))
                File.Delete(legacyDesc);
        }
        catch
        {
            // 保留旧文件，下次再试
        }
    }
}
