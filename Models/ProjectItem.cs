namespace ShiningGlowCraftLauncher.Models;

/// <summary>Modrinth 在线项目信息。</summary>
public class ProjectItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public string Downloads { get; set; } = string.Empty;
}
