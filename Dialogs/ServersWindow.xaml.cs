using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>服务器条目（含运行时状态字段）。</summary>
public sealed class ServerEntry : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 25565;

    public string Address => Port == 25565 ? Host : $"{Host}:{Port}";

    private string _statusText = "未测试";
    public string StatusText { get => _statusText; set { _statusText = value; Raise(); } }

    private string _playersText = "—";
    public string PlayersText { get => _playersText; set { _playersText = value; Raise(); } }

    private string _latencyText = "—";
    public string LatencyText { get => _latencyText; set { _latencyText = value; Raise(); } }

    private string _versionText = "—";
    public string VersionText { get => _versionText; set { _versionText = value; Raise(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>服务器列表：本地收藏、Server List Ping 状态查询、地址复制。</summary>
public partial class ServersWindow : Window
{
    private readonly ObservableCollection<ServerEntry> _servers = new();
    private readonly DispatcherTimer _timer;
    private bool _closed; // 窗口是否已关闭，防止 Loaded 异步续体在关闭后再启动定时器
    private static string FilePath => Path.Combine(ConfigService.UserDataDir, "servers.json");

    public ServersWindow()
    {
        InitializeComponent();
        LstServers.ItemsSource = _servers;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) => await RefreshAllAsync();
        Loaded += async (_, _) =>
        {
            Load();
            await RefreshAllAsync();
            if (_closed) return; // 打开后立即关闭时不再启动，避免定时器泄漏并持续发起 TCP 探测
            _timer.Start();
        };
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var list = JsonSerializer.Deserialize<System.Collections.Generic.List<ServerEntry>>(File.ReadAllText(FilePath));
            if (list == null) return;
            foreach (var s in list) _servers.Add(s);
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigService.UserDataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_servers.ToList(),
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private async void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var address = TxtAddress.Text.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            ThemedMsg.Show("请填写服务器地址。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var host = address;
        var port = 25565;
        var colon = address.LastIndexOf(':');
        if (colon > 0 && int.TryParse(address[(colon + 1)..], out var p) && p is > 0 and < 65536)
        {
            host = address[..colon];
            port = p;
        }

        var entry = new ServerEntry
        {
            Name = string.IsNullOrWhiteSpace(TxtName.Text) ? host : TxtName.Text.Trim(),
            Host = host,
            Port = port
        };
        _servers.Add(entry);
        Save();
        TxtName.Clear();
        TxtAddress.Clear();
        await PingOneAsync(entry);
    }

    private void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (LstServers.SelectedItem is not ServerEntry entry) return;
        _servers.Remove(entry);
        Save();
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (LstServers.SelectedItem is not ServerEntry entry) return;
        try { Clipboard.SetText(entry.Address); TxtHint.Text = "已复制：" + entry.Address; }
        catch { TxtHint.Text = "复制失败，剪贴板被占用"; }
    }

    private void LstServers_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (LstServers.SelectedItem is ServerEntry entry)
            try { Clipboard.SetText(entry.Address); TxtHint.Text = "已复制：" + entry.Address; } catch { }
    }

    private async void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private async Task RefreshAllAsync()
    {
        if (_servers.Count == 0) { TxtHint.Text = "还没有收藏服务器。"; return; }
        TxtHint.Text = "正在查询服务器状态…";
        // 并发查询，最多 3 秒超时；失败不影响其它服务器
        await Task.WhenAll(_servers.Select(s => PingOneAsync(s, 3500)));
        TxtHint.Text = $"已刷新 {_servers.Count} 个服务器（{DateTime.Now:HH:mm:ss}）";
    }

    private static async Task PingOneAsync(ServerEntry entry, int timeoutMs = 4000)
    {
        var status = await ServerPing.PingAsync(entry.Host, entry.Port, timeoutMs);
        if (!status.Online_)
        {
            entry.StatusText = "离线";
            entry.PlayersText = "—";
            entry.LatencyText = "—";
            entry.VersionText = "—";
            return;
        }
        entry.StatusText = string.IsNullOrWhiteSpace(status.Motd) ? "在线" : Truncate(status.Motd, 12);
        entry.PlayersText = $"{status.Online}/{status.Max}";
        entry.LatencyText = status.LatencyMs + " ms";
        entry.VersionText = Truncate(status.VersionName, 14);
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");
}
