using System.IO;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>查找可用的 java.exe：配置路径 → 启动器自带 Java21 → JAVA_HOME → PATH → 常见 JDK 目录。</summary>
public static class JavaLocator
{
    public static string? Find(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        return FindAll().FirstOrDefault();
    }

    /// <summary>列出本机检测到的全部 Java（去重）。</summary>
    public static List<string> FindAll()
    {
        var result = new List<string>();

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (!File.Exists(path)) return;
                var full = Path.GetFullPath(path);
                if (!result.Contains(full, StringComparer.OrdinalIgnoreCase))
                    result.Add(full);
            }
            catch { /* 非法路径忽略 */ }
        }

        Add(JavaInstaller.DefaultJavaPath);
        // 自动下载的 Java 8 / 17 / 21 均在用户数据目录下
        Add(JavaInstaller.GetJavaPath(17));
        Add(JavaInstaller.GetJavaPath(8));
        // 新版本 Java 安装在用户数据目录
        Add(Path.Combine(ConfigService.UserDataDir, "Java21", "bin", "java.exe"));
        // 兼容旧版本安装在程序目录下的 Java21
        Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Java21", "bin", "java.exe"));

        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home))
            Add(Path.Combine(home.Trim().Trim('"'), "bin", "java.exe"));

        // PATH 里的 java
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { Add(Path.Combine(dir.Trim().Trim('"'), "java.exe")); }
            catch { /* 非法 PATH 项忽略 */ }
        }

        // 常见 JDK 安装位置
        var roots = new[]
        {
            @"C:\Program Files\Java",
            @"C:\Program Files\Eclipse Adoptium",
            @"C:\Program Files\Microsoft",
            @"C:\Program Files\BellSoft",
            @"C:\Program Files\Zulu",
            @"C:\Program Files (x86)\Java",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Eclipse Adoptium"),
            AppDomain.CurrentDomain.BaseDirectory
        };

        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                // 优化：java.exe 固定位于 <jdk>\bin\java.exe，直接拼接即可，
                // 避免用 AllDirectories 递归扫描整个 JDK（动辄上万个文件）拖慢启动
                Add(Path.Combine(root, "bin", "java.exe"));
                foreach (var sub in Directory.EnumerateDirectories(root))
                    Add(Path.Combine(sub, "bin", "java.exe"));
            }
            catch { /* 无权限目录忽略 */ }
        }

        return result;
    }
}
