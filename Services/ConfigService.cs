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
    /// <summary>下载线程数上限，与设置页滑块（16–128）保持一致，避免合法值被重置。</summary>
    private const int MaxThreadsHardLimit = 128;
    /// <summary>选盘时要求的最小可用空间，避免选中总容量大但已快满的盘。</summary>
    private const long MinFreeSpaceBytes = 20L * 1024 * 1024 * 1024;
    private const int MinWindowWidth = 320;
    private const int MinWindowHeight = 240;
    private const int DefaultWindowWidth = 854;
    private const int DefaultWindowHeight = 480;

    // 磁盘探测有写入副作用，缓存结果避免每次取默认路径都写一次测试文件
    private static DriveInfo? _largestDriveCache;
    private static bool _largestDriveResolved;

    public static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;

    /// <summary>
    /// 用户数据目录：默认 %APPDATA%\SGCL；若程序目录下存在 portable.txt 标记文件，
    /// 则改用程序目录下的 data 子目录（便携模式，可随 U 盘携带）。
    /// </summary>
    public static string UserDataDir
    {
        get
        {
            try
            {
                if (File.Exists(Path.Combine(BaseDir, "portable.txt")))
                    return Path.Combine(BaseDir, "data");
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SGCL");
        }
    }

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
                    // 账号列表容错：旧配置没有该字段时补空集合，避免后续判空
                    cfg.Accounts ??= new();
                    cfg.Accounts.RemoveAll(a => a is null || string.IsNullOrWhiteSpace(a.Name));
                    cfg.CurrentAccountId ??= string.Empty;
                    // 越界时钳位到边界而不是重置为默认值，尊重用户已选线程数
                    cfg.MaxDownloadThreads = Math.Clamp(cfg.MaxDownloadThreads, 1, MaxThreadsHardLimit);
                    if (cfg.GlobalRamMb < MinRamMb)
                        cfg.GlobalRamMb = DefaultRamMb;
                    if (cfg.WindowWidth < MinWindowWidth) cfg.WindowWidth = DefaultWindowWidth;
                    if (cfg.WindowHeight < MinWindowHeight) cfg.WindowHeight = DefaultWindowHeight;
                    if (string.IsNullOrWhiteSpace(cfg.ModSort))
                        cfg.ModSort = "relevance";
                    if (string.IsNullOrWhiteSpace(cfg.ThemeColor))
                        cfg.ThemeColor = "#1772E2";
                    if (string.IsNullOrWhiteSpace(cfg.ThemeMode) || cfg.ThemeMode is not ("system" or "light" or "dark"))
                        cfg.ThemeMode = "system";
                    cfg.SelectedSkin ??= string.Empty;
                    cfg.SelectedCape ??= string.Empty;
                    // 个性化新增字段容错：旧配置没有时补空串（= 默认值）
                    cfg.SideBarColor ??= string.Empty;
                    cfg.PageBackground ??= string.Empty;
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
    /// 用于「新下载」的目录：只有当传入值仍是旧版默认目录（%APPDATA%\.minecraft）时，
    /// 才替换为可用空间最大的非 C 盘；用户显式选择过的目录（包括 C 盘）一律尊重原值。
    /// </summary>
    public static string PreferNonSystemDrive(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return DefaultGamePath();

            var full = Path.GetFullPath(path).TrimEnd('\\');
            var legacyDefault = Path.GetFullPath(AppDataMinecraftPath()).TrimEnd('\\');
            // 只有“从未改过路径”的旧默认目录才做迁移，已保存的选择不静默改写
            if (!string.Equals(full, legacyDefault, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>按可用空间从大到小找第一个可写的非 C 固定磁盘（结果缓存，避免重复写入测试文件）。</summary>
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
                         .Where(d => SafeFreeSpace(d) >= MinFreeSpaceBytes)
                         .OrderByDescending(SafeFreeSpace))
            {
                if (IsDirectoryWritable(drive.RootDirectory.FullName))
                    return drive;
            }
        }
        catch { /* 磁盘枚举失败按只有 C 盘处理 */ }
        return null;
    }

    private static long SafeFreeSpace(DriveInfo drive)
    {
        try { return drive.AvailableFreeSpace; }
        catch { return 0; }
    }

    /// <summary>
    /// 用临时子目录探测可写性，结束后连目录一起删除，不在用户盘上留下 SGCL 空目录。
    /// </summary>
    private static bool IsDirectoryWritable(string root)
    {
        var probe = Path.Combine(root, "SGCL_probe_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probe);
            var testFile = Path.Combine(probe, ".write_test");
            File.WriteAllText(testFile, "ok");
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { Directory.Delete(probe, true); } catch { }
        }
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

            // 版本、模组、存档、资源包、光影、截图…只要任一项有内容，就视为“有数据”，不迁移
            string[] dataDirs = { "versions", "mods", "saves", "resourcepacks", "shaderpacks", "screenshots" };
            foreach (var dir in dataDirs)
            {
                var target = Path.Combine(full, dir);
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                    return false;
            }

            // 根目录下若还有配置文件（options.txt、launcher_profiles.json 等）也不迁移
            if (Directory.Exists(full) && Directory.EnumerateFiles(full).Any())
                return false;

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
