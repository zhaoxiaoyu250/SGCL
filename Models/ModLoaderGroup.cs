namespace ShiningGlowCraftLauncher.Models;

/// <summary>模组加载器分组（详情页按加载器聚合文件）。</summary>
public class ModLoaderGroup
{
    public string LoaderName { get; set; } = string.Empty;
    public List<ModFileItemDetail> Files { get; set; } = new();
}
