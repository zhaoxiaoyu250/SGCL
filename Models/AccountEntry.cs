namespace ShiningGlowCraftLauncher.Models;

/// <summary>启动器账号条目（离线 / 微软 / 第三方）。</summary>
public class AccountEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>offline / microsoft / thirdparty</summary>
    public string Type { get; set; } = "offline";
    public string Name { get; set; } = "";
    /// <summary>头像：空=跟随玩家名在线头像；builtin:steve 等=内置；其余为本地 PNG 绝对路径。</summary>
    public string Avatar { get; set; } = "";
    /// <summary>第三方验证服地址（仅 thirdparty）。</summary>
    public string AuthServer { get; set; } = "";
}
