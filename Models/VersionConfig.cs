namespace ShiningGlowCraftLauncher.Models;

/// <summary>单个游戏版本的独立配置（JSON 持久化）。</summary>
public class VersionConfig
{
    public bool IsVersionIsolated { get; set; } = true;
    public int RamMb { get; set; } = 4096;
    public string JavaPath { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}
