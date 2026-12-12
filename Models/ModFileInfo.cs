namespace ShiningGlowCraftLauncher.Models;

/// <summary>本地已安装的模组文件信息。</summary>
public class ModFileInfo
{
    public string Name { get; set; } = string.Empty;
    public string Size { get; set; } = string.Empty;

    /// <summary>完整路径，用于启用/禁用与删除。</summary>
    public string FullPath { get; set; } = string.Empty;

    /// <summary>当前是否启用（禁用即文件名为 .jar.disabled）。</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>状态提示：已禁用 / 重复 / 可能缺少前置 xxx。</summary>
    public string Note { get; set; } = string.Empty;

    public string ToggleLabel => IsEnabled ? "禁用" : "启用";

    public double RowOpacity => IsEnabled ? 1.0 : 0.55;
}
