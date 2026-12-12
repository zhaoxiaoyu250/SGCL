using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>单个 Mod 文件的元数据：提供的模组 id 与必需的前置 id。</summary>
public sealed class ModMeta
{
    public string? Id { get; init; }
    public List<string> Required { get; init; } = new();
}

/// <summary>
/// 轻量读取 Mod jar 内的元数据（fabric.mod.json / quilt.mod.json / mods.toml），
/// 用于重复检测与“缺少前置”提示。解析失败时返回空元数据，不影响列表展示。
/// </summary>
public static class ModAnalyzer
{
    // 这些是运行环境/原版自带，不能算作需要用户安装的前置
    private static readonly HashSet<string> BuiltinIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "java", "fabricloader", "fabric-loader", "quilt_loader", "quiltloader",
        "forge", "neoforge", "fabric", "cloth-config", "cloth_config"
    };

    private static readonly Regex TomlModIdRegex = new("modId\\s*=\\s*\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex TomlSectionRegex = new(@"^\s*\[\[", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex TomlMandatoryRegex = new("mandatory\\s*=\\s*true", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>读取 jar 元数据；非 zip 或读取失败时返回 null。</summary>
    public static ModMeta? TryRead(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);

            var fabric = ReadEntry(zip, "fabric.mod.json");
            if (fabric != null) return ParseFabric(fabric, "id", "depends");

            var quilt = ReadEntry(zip, "quilt.mod.json");
            if (quilt != null) return ParseQuilt(quilt);

            var toml = ReadEntry(zip, "META-INF/neoforge.mods.toml") ?? ReadEntry(zip, "META-INF/mods.toml");
            if (toml != null) return ParseToml(toml);
        }
        catch
        {
            // 非 zip、文件被占用或结构异常：忽略
        }
        return null;
    }

    private static string? ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry == null) return null;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static ModMeta? ParseFabric(string json, string idKey, string dependsKey)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var id = root.TryGetProperty(idKey, out var idEl) ? idEl.GetString() : null;
        var required = new List<string>();

        if (root.TryGetProperty(dependsKey, out var dep))
        {
            if (dep.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in dep.EnumerateObject())
                    if (!BuiltinIds.Contains(p.Name)) required.Add(p.Name);
            }
            else if (dep.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dep.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        if (!BuiltinIds.Contains(item.GetString() ?? "")) required.Add(item.GetString() ?? "");
                    }
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("id", out var iel))
                    {
                        var v = iel.GetString() ?? "";
                        if (!BuiltinIds.Contains(v)) required.Add(v);
                    }
                }
            }
        }
        return new ModMeta { Id = id, Required = required };
    }

    private static ModMeta? ParseQuilt(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("quilt_loader", out var ql) ||
            ql.ValueKind != JsonValueKind.Object) return null;

        var id = ql.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var required = new List<string>();
        if (ql.TryGetProperty("depends", out var dep) && dep.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dep.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var iel))
                {
                    var v = iel.GetString() ?? "";
                    if (!BuiltinIds.Contains(v)) required.Add(v);
                }
            }
        }
        return new ModMeta { Id = id, Required = required };
    }

    private static ModMeta? ParseToml(string toml)
    {
        string? id = null;
        var required = new List<string>();

        // [[dependencies.xxx]] 段落中 mandatory=true 的 modId 视为必需前置
        var sections = TomlSectionRegex.Split(toml);
        foreach (var raw in sections)
        {
            var idx = raw.IndexOf(']');
            var header = idx > 0 ? raw[..idx] : raw;
            var isDepSection = header.StartsWith("dependencies.", StringComparison.OrdinalIgnoreCase);
            if (!isDepSection) continue;
            if (!TomlMandatoryRegex.IsMatch(raw)) continue;
            var m = TomlModIdRegex.Match(raw);
            if (m.Success)
            {
                var v = m.Groups[1].Value;
                if (!BuiltinIds.Contains(v)) required.Add(v);
            }
        }

        // 顶层 modId 作为本模组 id（取第一个）
        var top = TomlModIdRegex.Match(toml);
        if (top.Success) id = top.Groups[1].Value;

        return new ModMeta { Id = id, Required = required };
    }

    /// <summary>去掉版本号后的文件名主干，用于重复检测。</summary>
    public static string NormalizeBaseName(string fileName)
    {
        var name = fileName;
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            name = name[..^".disabled".Length];
        if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            name = name[..^".jar".Length];
        else if (name.EndsWith(".litemod", StringComparison.OrdinalIgnoreCase))
            name = name[..^".litemod".Length];

        // 去掉结尾的 -1.2.3 / _v1.2 / -mc1.20.1 等版本片段
        return Regex.Replace(name, @"[-_ ](v|mc)?\d[\w.\-+]*$", "",
            RegexOptions.IgnoreCase).Trim().ToLowerInvariant();
    }
}
