using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ShiningGlowCraftLauncher.Models;

/// <summary>在线原版游戏版本信息。IsInstalled 变化需通知绑定，安装完成后按钮文案才会即时刷新。</summary>
public class OnlineVersionItem : INotifyPropertyChanged
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;

    private bool _isInstalled;
    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled == value) return;
            _isInstalled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TypeDisplay));
            OnPropertyChanged(nameof(ActionText));
        }
    }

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

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
