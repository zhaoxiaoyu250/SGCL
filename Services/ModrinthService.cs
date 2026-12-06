using System.Net.Http;
using System.Text.Json;
using ShiningGlowCraftLauncher.Models;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>Modrinth API 封装：搜索项目（支持分页/排序）、获取版本文件列表。</summary>
public static class ModrinthService
{
    private const string BaseUrl = "https://api.modrinth.com/v2";
    private const string DefaultSort = "relevance";
    private const int DefaultLimit = 30;
    private const int MaxLimit = 50;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Http = AppInfo.CreateHttpClient(RequestTimeout);

    /// <summary>搜索结果（含总数，便于“加载更多”）。</summary>
    public sealed record SearchResult(List<ProjectItem> Items, int TotalHits);

    /// <param name="searchType">mod / modpack / resourcepack / shader / datapack</param>
    /// <param name="offset">分页起始位置</param>
    /// <param name="sortIndex">relevance / downloads / follows / newest / updated</param>
    /// <param name="limit">每页数量</param>
    /// <param name="gameVersion">按游戏版本过滤（如 1.20.1），空表示不限</param>
    /// <param name="loader">按加载器过滤（forge/neoforge/fabric/quilt），空表示不限</param>
    public static async Task<SearchResult> SearchAsync(
        string query,
        string searchType,
        int offset = 0,
        string sortIndex = DefaultSort,
        int limit = DefaultLimit,
        string? gameVersion = null,
        string? loader = null)
    {
        // 仅允许合法项目类型，避免传入任意值造成 facets 非法或无意义查询
        if (searchType is not ("mod" or "modpack" or "resourcepack" or "shader"))
            searchType = "mod";

        // Modrinth facets：外层数组里每个子数组之间是「且」的关系
        var groups = new List<string> { $"[\"project_type:{searchType}\"]" };
        if (!string.IsNullOrWhiteSpace(gameVersion))
            groups.Add($"[\"versions:{gameVersion}\"]");
        if (!string.IsNullOrWhiteSpace(loader) && searchType is "mod" or "modpack")
            groups.Add($"[\"categories:{loader}\"]");
        string facets = "[" + string.Join(",", groups) + "]";

        var sort = string.IsNullOrWhiteSpace(sortIndex) ? DefaultSort : sortIndex;
        // facets 是 JSON 数组，必须整体 URL 编码；否则含 []" 的地址可能被网关拒绝，导致搜不到结果
        string url = $"{BaseUrl}/search?query={Uri.EscapeDataString(query)}" +
                     $"&facets={Uri.EscapeDataString(facets)}" +
                     $"&index={Uri.EscapeDataString(sort)}" +
                     $"&offset={Math.Max(0, offset)}&limit={Math.Clamp(limit, 1, MaxLimit)}";

        using var res = await Http.GetAsync(url).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));

        var list = new List<ProjectItem>();
        int totalHits = 0;
        if (doc.RootElement.TryGetProperty("total_hits", out var th) && th.ValueKind == JsonValueKind.Number)
            totalHits = th.GetInt32();

        if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array)
            return new SearchResult(list, totalHits);

        foreach (var hit in hits.EnumerateArray())
        {
            var title = GetString(hit, "title");
            list.Add(new ProjectItem
            {
                Id = GetString(hit, "project_id"),
                Title = string.IsNullOrWhiteSpace(title) ? "未知项目" : title,
                Description = GetString(hit, "description"),
                IconUrl = GetString(hit, "icon_url"),
                Downloads = hit.TryGetProperty("downloads", out var d) && d.ValueKind == JsonValueKind.Number
                    ? $"⬇ {FormatCount(d.GetInt64())}"
                    : "",
                Tags = hit.TryGetProperty("versions", out var v) && v.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", v.EnumerateArray().Take(3).Select(x => x.GetString()))
                    : ""
            });
        }
        return new SearchResult(list, totalHits);
    }

    public static async Task<List<ModFileItemDetail>> GetVersionsAsync(string projectId)
    {
        string url = $"{BaseUrl}/project/{projectId}/version";
        using var res = await Http.GetAsync(url).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));

        var allFiles = new List<ModFileItemDetail>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return allFiles;

        foreach (var ver in doc.RootElement.EnumerateArray())
        {
            if (!ver.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Array)
                continue;
            var files = filesEl.EnumerateArray().ToList();
            if (files.Count == 0)
                continue;

            var file = files.FirstOrDefault(f =>
                f.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True);
            if (file.ValueKind == JsonValueKind.Undefined)
                file = files[0];

            string loaderStr = ver.TryGetProperty("loaders", out var loaders)
                               && loaders.ValueKind == JsonValueKind.Array
                               && loaders.GetArrayLength() > 0
                ? string.Join(" / ", loaders.EnumerateArray().Select(x => x.GetString()))
                : "通用（所有加载器）";

            string gameVersionStr = ver.TryGetProperty("game_versions", out var gv)
                                    && gv.ValueKind == JsonValueKind.Array
                ? string.Join(", ", gv.EnumerateArray().Select(x => x.GetString()))
                : "";
            if (string.IsNullOrWhiteSpace(gameVersionStr))
                gameVersionStr = "All Versions";

            allFiles.Add(new ModFileItemDetail
            {
                FileName = GetString(file, "filename"),
                DownloadUrl = GetString(file, "url"),
                GameVersion = gameVersionStr,
                LoaderName = loaderStr
            });
        }
        return allFiles;
    }

    private static string FormatCount(long count) => count switch
    {
        >= 100_000_000 => $"{count / 100_000_000.0:F2} 亿",
        >= 10_000 => $"{count / 10_000.0:F1} 万",
        _ => count.ToString("N0")
    };

    private static string GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? ""
            : "";
}
