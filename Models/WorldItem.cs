using System.Windows;

namespace ShiningGlowCraftLauncher.Models;

/// <summary>世界存档列表项：展示 level.dat 预览信息，并提供备份/打开操作。</summary>
public class WorldItem
{
    public string Name { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public Visibility ActionVisibility => string.IsNullOrEmpty(FolderPath) ? Visibility.Collapsed : Visibility.Visible;
}
