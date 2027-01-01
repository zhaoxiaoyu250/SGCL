using System.IO;
using System.Linq;

namespace ShiningGlowCraftLauncher.Services;

public sealed record CrashFinding(string Title, string Suggestion);

/// <summary>崩溃诊断结果：命中的可能原因、建议，以及日志/崩溃报告路径。</summary>
public sealed record CrashReport(
    IReadOnlyList<CrashFinding> Findings,
    string? LogPath,
    string? CrashReportPath,
    string Excerpt);

/// <summary>
/// 读取 latest.log 与最新 crash-report，匹配常见崩溃特征，给出可读的中文诊断建议。
/// 只做只读分析，不修改任何游戏文件。
/// </summary>
public static class CrashDiagnosis
{
    // Weight：规则可信度。裸词（如 "requires"）命中量大但误诊率高，权重低的条目
    // 在取前 3 条时会被特征更明确的条目挤掉。
    private sealed record Rule(string[] Patterns, string Title, string Suggestion, int Weight);

    private static readonly Rule[] Rules =
    {
        new(new[] { "UnsupportedClassVersionError", "class file version" }, "Java 版本不匹配",
            "当前 Java 版本低于游戏要求。Minecraft 1.20.5 及以上需要 Java 21，请在设置中更换或让启动器自动下载 Java 21。", 10),
        new(new[] { "java.lang.OutOfMemoryError", "Java heap space", "GC overhead limit exceeded" }, "内存不足",
            "请调大该版本的内存分配（建议 4–8 GB），并确认没有同时运行过多程序。", 10),
        new(new[] { "ModResolutionException", "Incompatible mods found", "Incompatible mod set" }, "Mod 冲突",
            "存在互相冲突或版本不兼容的 Mod。请在「版本设置 → Mod」中禁用最近添加的 Mod，逐个排查。", 9),
        // 原裸词 "requires" 会命中任意含该词的堆栈，改为加载器报错里的固定搭配
        new(new[] { "Missing or unsupported mandatory dependencies", "requires mod", "requires a mod",
                    "requires libraries", "Missing dependency" }, "缺少前置 Mod",
            "部分 Mod 依赖的前置未安装或版本不符。Mod 列表中的「可能缺少前置」提示可帮助你定位。", 8),
        new(new[] { "java.lang.NoClassDefFoundError", "ClassNotFoundException" }, "缺少依赖库",
            "通常是 Mod/加载器文件不完整。请删除对应 Mod 重新下载，或重新安装游戏版本。", 7),
        new(new[] { "Mixin apply failed", "MixinTransformerError", "MixinException" }, "Mod 注入失败",
            "Mixin 冲突多由多个 Mod 修改同一处代码引起。请禁用功能重叠的 Mod（如多个优化/光影类 Mod）。", 7),
        new(new[] { "Failed to create display", "GLFW error", "Pixel format not accelerated", "EXCEPTION_ACCESS_VIOLATION" }, "显卡或驱动问题",
            "请更新显卡驱动；若为双显卡笔记本，尝试在显卡控制面板中为 Java 指定高性能显卡。", 8),
        new(new[] { "Could not find or load main class", "Couldn't extract jar" }, "游戏文件不完整",
            "版本核心文件可能缺失或损坏，请在「下载」页重新安装该版本。", 8),
        // 原裸词 "Unable to access" 过泛（该短语实为文件被占用类报错），已移到「权限问题」；
        // 本条只保留边界明确的网络/登录特征，且因泛化风险整体降权
        new(new[] { "Connection timed out", "Failed to verify username" }, "网络或登录问题",
            "请检查网络连接，或退出微软账号后重新登录。", 5),
        new(new[] { "java.lang.SecurityException", "Unable to access the following file(s)" }, "权限问题",
            "请确认游戏目录可写、没有其他程序（如另一个游戏实例或安全软件）占用游戏文件，且启动器未被安全软件拦截。", 6),
    };

    public static CrashReport Analyze(string gamePath, string version, int exitCode)
    {
        var logPath = FindLatestLog(gamePath, version);
        var crashPath = FindLatestCrashReport(gamePath, version);

        var text = "";
        if (crashPath != null) text += ReadTail(crashPath, 400);
        if (logPath != null) text += "\n" + ReadTail(logPath, 250);

        // 全量收集命中条目后按权重取前 3：泛化词命中的低权重结论会被高置信度结论挤掉，
        // 而不是像原来那样按声明顺序截断（权重相同保持规则声明顺序，OrderByDescending 是稳定排序）
        var matched = new List<(CrashFinding Finding, int Weight)>();
        foreach (var rule in Rules)
        {
            if (rule.Patterns.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)))
                matched.Add((new CrashFinding(rule.Title, rule.Suggestion), rule.Weight));
        }
        var findings = matched.OrderByDescending(m => m.Weight).Take(3).Select(m => m.Finding).ToList();

        if (findings.Count == 0)
        {
            findings.Add(new CrashFinding("未识别出明确原因",
                exitCode == 0
                    ? "游戏正常退出，但如果你遇到异常，可查看日志排查。"
                    : "请点击下方「打开日志」查看 latest.log 与 crash-reports 中的详细报错，或把日志反馈给开发者。"));
        }

        return new CrashReport(findings, logPath, crashPath, BuildExcerpt(text));
    }

    private static string? FindLatestLog(string gamePath, string version)
    {
        var candidates = new[]
        {
            Path.Combine(gamePath, "logs", "latest.log"),
            Path.Combine(gamePath, "versions", version, "logs", "latest.log"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindLatestCrashReport(string gamePath, string version)
    {
        var dirs = new[]
        {
            Path.Combine(gamePath, "crash-reports"),
            Path.Combine(gamePath, "versions", version, "crash-reports"),
        };
        foreach (var dir in dirs)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var newest = new DirectoryInfo(dir).GetFiles("crash-*.txt")
                    .OrderByDescending(f => f.LastWriteTime)
                    .FirstOrDefault();
                if (newest != null) return newest.FullName;
            }
            catch { }
        }
        return null;
    }

    /// <summary>只读文件末尾若干行，避免大日志一次性读入内存。</summary>
    private static string ReadTail(string path, int lineCount)
    {
        try
        {
            var lines = File.ReadLines(path).TakeLast(lineCount);
            return string.Join("\n", lines);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>截取报错附近的一小段，便于在提示框中直接展示关键行。</summary>
    private static string BuildExcerpt(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var marker = text.IndexOf("Exception", StringComparison.OrdinalIgnoreCase);
        var start = marker > 200 ? marker - 200 : 0;
        var len = Math.Min(500, Math.Max(0, text.Length - start));
        return text.Substring(start, len).Trim();
    }
}
