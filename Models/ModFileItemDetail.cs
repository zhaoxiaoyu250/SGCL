namespace ShiningGlowCraftLauncher.Models;

/// <summary>具体的模组文件下载信息。</summary>
public class ModFileItemDetail
{
    public string FileName { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string LoaderName { get; set; } = string.Empty;

    /// <summary>智能排序优先级评分（越高越靠前）。</summary>
    public int PriorityScore { get; set; }
}
