namespace ShiningGlowCraftLauncher.Models;

/// <summary>在线原版游戏版本信息。</summary>
public class OnlineVersionItem
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public bool IsInstalled { get; set; }

    public string TypeDisplay => Type switch
    {
        "release" => "正式版",
        "snapshot" => "快照版",
        "old_alpha" => "远古 Alpha",
        "old_beta" => "远古 Beta",
        _ => Type
    } + (IsInstalled ? " · 已安装" : "");

    public string ActionText => Name.StartsWith("⚠") ? "暂不可用" : IsInstalled ? "重新安装" : "下载此版本";
    public bool IsActionEnabled => !Name.StartsWith("⚠");
}
