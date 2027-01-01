using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShiningGlowCraftLauncher.Models;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

/// <summary>
/// 好友页（Page_Friends）：本地好友列表（friends.json）+ sgcl.pages.dev 好友/在线服务对接。
/// 账号注册（friend_keys.json 存本地密钥）→ 60 秒心跳 → 30 秒轮询好友状态与房间邀请。
/// 所有请求静默容错：网络失败不弹窗轰炸，状态显示「未知」，下次轮询自动重试。
/// </summary>
public partial class MainWindow
{
    // ===================== 常量与状态 =====================

    private const string FriendApiBase = "https://sgcl.pages.dev/api";

    /// <summary>好友服务专用 HttpClient（15 秒超时，请求全部 try-catch）。</summary>
    private static readonly HttpClient FriendsHttp = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(15));

    private static string FriendKeysPath => Path.Combine(ConfigService.UserDataDir, "friend_keys.json");
    private static string FriendsFilePath => Path.Combine(ConfigService.UserDataDir, "friends.json");

    /// <summary>账号标识 → 本地密钥（32 位 hex），持久化在 friend_keys.json。</summary>
    private Dictionary<string, string> _friendKeys = new();
    private readonly ObservableCollection<FriendRow> _friendRows = new();

    private string _friendId = "";        // 当前账号注册到的 5 位数字 ID
    private string _friendIdFor = "";     // 该 ID 对应的账号标识（切号后自动重新注册）
    private string _activeFriendKey = ""; // 当前生效的本地密钥
    private bool _friendRegistering;
    private bool _friendFilesLoaded;

    private DispatcherTimer? _friendsPollTimer; // 好友状态 + 收到邀请（30 秒，仅停留在好友页时运行）
    private DispatcherTimer? _friendBeatTimer;  // 心跳（60 秒，注册成功后一直跑）
    private readonly List<RoomInvite> _pendingInvites = new();
    private RoomInvite? _shownInvite;
    private readonly HashSet<string> _handledInvites = new(); // fromId|ts，已加入/已忽略的邀请不再重复弹卡

    private sealed class FriendRow : INotifyPropertyChanged
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();
        public Brush AvatarBrush { get; set; } = Brushes.Gray;

        /// <summary>0=未知（网络失败） 1=离线 2=在线。</summary>
        private int _status;
        public int Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                OnChanged(nameof(Status));
                OnChanged(nameof(StatusText));
            }
        }
        public string StatusText => Status switch { 2 => "在线", 1 => "离线", _ => "未知" };

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class RoomInvite
    {
        public string FromId = "";
        public string FromName = "";
        public string Ip = "";
        public string Port = "";
        public string Desc = "";
        public string Ts = "";
    }

    private sealed class FriendEntry
    {
        public string id { get; set; } = "";
        public string name { get; set; } = "";
    }

    // ===================== 页面进入 / 离开 =====================

    /// <summary>ShowPage 进入好友页时调用：加载本地数据、确保注册、启动 30 秒轮询。</summary>
    private void StartFriendsRefresh()
    {
        try
        {
            if (!_friendFilesLoaded)
            {
                LoadFriendKeys();
                LoadFriends();
                LstFriends.ItemsSource = _friendRows;
                _friendFilesLoaded = true;
            }
            UpdateMyIdCard();
            _ = EnsureFriendRegistrationAsync();

            _friendsPollTimer ??= CreateFriendsPollTimer();
            if (!_friendsPollTimer.IsEnabled) _friendsPollTimer.Start();
        }
        catch { /* 好友页刷新失败不影响启动器其它部分 */ }
    }

    /// <summary>离开好友页：停止状态/邀请轮询（心跳继续后台运行）。</summary>
    private void StopFriendsRefresh() => _friendsPollTimer?.Stop();

    private DispatcherTimer CreateFriendsPollTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += async (_, _) =>
        {
            UpdateMyIdCard();
            await EnsureFriendRegistrationAsync();
            await RefreshFriendStatusesAsync();
            await PollRoomInvitesAsync();
        };
        return timer;
    }

    // ===================== 本地文件 =====================

    /// <summary>账号标识：类型|名字|本地账号 Id（UUID），保证同账号密钥稳定。</summary>
    private static string AccountFriendIdent(AccountEntry acc) =>
        acc.Type + "|" + acc.Name + (string.IsNullOrWhiteSpace(acc.Id) ? "" : "|" + acc.Id);

    private void LoadFriendKeys()
    {
        try
        {
            if (File.Exists(FriendKeysPath))
                _friendKeys = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FriendKeysPath)) ?? new();
            else
                _friendKeys = new();
        }
        catch { _friendKeys = new(); }
    }

    private void SaveFriendKeys()
    {
        try
        {
            Directory.CreateDirectory(ConfigService.UserDataDir);
            File.WriteAllText(FriendKeysPath, JsonSerializer.Serialize(_friendKeys, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 落盘失败下次读写重试 */ }
    }

    private string GetOrCreateFriendKey(string ident)
    {
        if (!_friendKeys.TryGetValue(ident, out var key) || string.IsNullOrWhiteSpace(key))
        {
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            _friendKeys[ident] = key;
            SaveFriendKeys();
        }
        return key;
    }

    private void LoadFriends()
    {
        _friendRows.Clear();
        try
        {
            if (File.Exists(FriendsFilePath))
            {
                var list = JsonSerializer.Deserialize<List<FriendEntry>>(File.ReadAllText(FriendsFilePath));
                if (list != null)
                    foreach (var f in list.Where(f => !string.IsNullOrWhiteSpace(f.id)))
                        _friendRows.Add(NewFriendRow(f.id, f.name));
            }
        }
        catch { /* 文件损坏按空列表处理 */ }
        UpdateFriendsEmptyHint();
    }

    private void SaveFriends()
    {
        try
        {
            var data = _friendRows.Select(r => new FriendEntry { id = r.Id, name = r.Name }).ToList();
            Directory.CreateDirectory(ConfigService.UserDataDir);
            File.WriteAllText(FriendsFilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 落盘失败不阻塞界面 */ }
    }

    private static FriendRow NewFriendRow(string id, string name) => new()
    {
        Id = id,
        Name = string.IsNullOrWhiteSpace(name) ? id : name,
        AvatarBrush = FriendAvatarBrush(id + name)
    };

    private void UpdateFriendsEmptyHint()
    {
        if (TxtFriendsEmpty != null)
            TxtFriendsEmpty.Visibility = _friendRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>按 ID+名字生成稳定色相的头像色块（数据配色，不参与主题换肤）。</summary>
    private static SolidColorBrush FriendAvatarBrush(string seed)
    {
        uint h = 2166136261;
        foreach (var ch in seed) { h ^= ch; h *= 16777619; }
        var (r, g, b) = HsvToRgb(h % 360.0, 0.55, 0.82);
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static (byte, byte, byte) HsvToRgb(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    // ===================== 注册与心跳 =====================

    /// <summary>当前账号为微软/离线时确保已在好友服务注册；失败静默，下次进入页面或轮询时重试。</summary>
    private async Task EnsureFriendRegistrationAsync()
    {
        var acc = CurrentAccount();
        if (acc == null || acc.Type is not ("microsoft" or "offline") || _friendRegistering) return;
        var ident = AccountFriendIdent(acc);
        if (_friendId != "" && _friendIdFor == ident) return;

        _friendRegistering = true;
        try
        {
            var key = GetOrCreateFriendKey(ident);
            using var body = JsonBody(new Dictionary<string, string>
            {
                ["key"] = key,
                ["name"] = acc.Name,
                ["type"] = acc.Type == "microsoft" ? "microsoft" : "offline"
            });
            using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/register", body);
            if (!resp.IsSuccessStatusCode) return;
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            var id = doc.RootElement.TryGetProperty("id", out var idEl) ? JsonIdToString(idEl) : "";
            if (string.IsNullOrWhiteSpace(id)) return;

            _friendId = id;
            _friendIdFor = ident;
            _activeFriendKey = key;
            UpdateMyIdCard();
            StartFriendBeat();
            _ = RefreshFriendStatusesAsync();
            _ = PollRoomInvitesAsync();
        }
        catch { /* 网络失败：保持「注册中…」，稍后自动重试 */ }
        finally { _friendRegistering = false; }
    }

    private void UpdateMyIdCard()
    {
        if (PanelMyIdInfo == null || PanelThirdPartyHint == null || TxtMyId == null) return;
        var acc = CurrentAccount();
        if (acc == null || acc.Type is not ("microsoft" or "offline"))
        {
            PanelMyIdInfo.Visibility = Visibility.Collapsed;
            PanelThirdPartyHint.Visibility = Visibility.Visible;
            PanelThirdPartyHint.Text = acc == null
                ? "请先在「账号管理」中添加微软或离线账号，才能使用好友功能。"
                : "第三方账号暂不支持好友功能。";
            return;
        }
        PanelThirdPartyHint.Visibility = Visibility.Collapsed;
        PanelMyIdInfo.Visibility = Visibility.Visible;
        TxtMyId.Text = _friendId != "" && _friendIdFor == AccountFriendIdent(acc) ? _friendId : "注册中…";
    }

    /// <summary>注册成功后启动 60 秒心跳；online 取游戏进程是否在运行。</summary>
    private void StartFriendBeat()
    {
        if (_friendBeatTimer != null)
        {
            if (!_friendBeatTimer.IsEnabled) _friendBeatTimer.Start();
            return;
        }
        _friendBeatTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _friendBeatTimer.Tick += async (_, _) => await SendFriendBeatAsync();
        _friendBeatTimer.Start();
        _ = SendFriendBeatAsync();
    }

    private async Task SendFriendBeatAsync()
    {
        if (string.IsNullOrEmpty(_activeFriendKey)) return;
        try
        {
            var online = _gameProcess is { HasExited: false } ? 1 : 0;
            using var body = JsonBody(new Dictionary<string, object> { ["key"] = _activeFriendKey, ["online"] = online });
            using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/beat", body);
            resp.EnsureSuccessStatusCode();
        }
        catch { /* 心跳失败静默，下一轮自动重试 */ }
    }

    /// <summary>游戏进程退出时调用：立刻 beat online=0，让好友更早看到离线。</summary>
    private void FriendsNotifyGameExit()
    {
        var key = _activeFriendKey;
        if (string.IsNullOrEmpty(key)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var body = JsonBody(new Dictionary<string, object> { ["key"] = key, ["online"] = 0 });
                using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/beat", body);
            }
            catch { /* 尽力而为 */ }
        });
    }

    /// <summary>删除账号时调用：注销好友服务身份并清理本地密钥（失败忽略）。</summary>
    private void UnregisterFriendIdentity(AccountEntry acc)
    {
        try
        {
            var ident = AccountFriendIdent(acc);
            if (!_friendKeys.TryGetValue(ident, out var key) || string.IsNullOrWhiteSpace(key)) return;
            _friendKeys.Remove(ident);
            SaveFriendKeys();

            if (_friendIdFor == ident)
            {
                _friendId = "";
                _friendIdFor = "";
                _activeFriendKey = "";
                _friendBeatTimer?.Stop();
                if (Page_Friends.IsVisible) UpdateMyIdCard();
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using var body = JsonBody(new Dictionary<string, string> { ["key"] = key });
                    using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/unregister", body);
                }
                catch { /* 注销失败忽略 */ }
            });
        }
        catch { /* 不影响账号删除流程 */ }
    }

    // ===================== 好友状态与邀请轮询 =====================

    private async Task RefreshFriendStatusesAsync()
    {
        if (_friendRows.Count == 0) return;
        foreach (var row in _friendRows.ToList())
        {
            try
            {
                using var resp = await FriendsHttp.GetAsync($"{FriendApiBase}/lookup?id={Uri.EscapeDataString(row.Id)}");
                if (resp.StatusCode == HttpStatusCode.NotFound) { row.Status = 1; continue; } // 已注销：按离线处理
                if (!resp.IsSuccessStatusCode) continue;
                using var stream = await resp.Content.ReadAsStreamAsync();
                using var doc = await JsonDocument.ParseAsync(stream);
                var online = doc.RootElement.TryGetProperty("online", out var o) &&
                             (o.ValueKind == JsonValueKind.True || (o.ValueKind == JsonValueKind.Number && o.GetInt32() != 0));
                row.Status = online ? 2 : 1;
            }
            catch { row.Status = 0; } // 网络失败：未知
        }
    }

    private async Task PollRoomInvitesAsync()
    {
        if (string.IsNullOrEmpty(_friendId)) return;
        try
        {
            using var resp = await FriendsHttp.GetAsync($"{FriendApiBase}/invites?id={Uri.EscapeDataString(_friendId)}");
            if (!resp.IsSuccessStatusCode) return;
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            if (!doc.RootElement.TryGetProperty("invites", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            foreach (var el in arr.EnumerateArray())
            {
                var inv = new RoomInvite
                {
                    FromId = el.TryGetProperty("fromId", out var a) ? JsonIdToString(a) : "",
                    FromName = el.TryGetProperty("fromName", out var b) ? b.GetString() ?? "" : "",
                    Ip = el.TryGetProperty("ip", out var c) ? c.GetString() ?? "" : "",
                    Port = el.TryGetProperty("port", out var d) ? JsonIdToString(d) : "",
                    Desc = el.TryGetProperty("desc", out var e) ? e.GetString() ?? "" : "",
                    Ts = el.TryGetProperty("ts", out var f) ? f.GetRawText() : "",
                };
                if (string.IsNullOrEmpty(inv.FromId) || string.IsNullOrEmpty(inv.Ip)) continue;
                var stamp = inv.FromId + "|" + inv.Ts;
                if (_handledInvites.Contains(stamp)) continue;
                if (_shownInvite != null && _shownInvite.FromId == inv.FromId) continue;
                if (_pendingInvites.Any(p => p.FromId == inv.FromId && p.Ts == inv.Ts)) continue;
                _pendingInvites.Add(inv);
            }
            ShowNextInvite();
        }
        catch { /* 轮询失败静默 */ }
    }

    private void ShowNextInvite()
    {
        if (_shownInvite != null || _pendingInvites.Count == 0) return;
        _shownInvite = _pendingInvites[0];
        _pendingInvites.RemoveAt(0);
        var inv = _shownInvite;
        var desc = string.IsNullOrWhiteSpace(inv.Desc) ? "好友的服务器" : inv.Desc;
        TxtRoomInvite.Text = $"{(string.IsNullOrWhiteSpace(inv.FromName) ? "好友 " + inv.FromId : inv.FromName)} 邀请你加入：{desc}（{inv.Ip}:{inv.Port}）";
        PanelRoomInvite.Visibility = Visibility.Visible;
    }

    private async Task AckInviteAsync(RoomInvite inv)
    {
        _handledInvites.Add(inv.FromId + "|" + inv.Ts);
        try
        {
            using var body = JsonBody(new Dictionary<string, string> { ["id"] = _friendId, ["fromId"] = inv.FromId });
            using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/invite/ack", body);
        }
        catch { /* ack 失败忽略，服务端邀请会自然过期 */ }
    }

    private async void BtnInviteJoin_Click(object sender, RoutedEventArgs e)
    {
        var inv = _shownInvite;
        if (inv == null) return;
        _shownInvite = null;
        PanelRoomInvite.Visibility = Visibility.Collapsed;
        await AckInviteAsync(inv);
        await JoinServerAsync($"{inv.Ip}:{inv.Port}");
        ShowNextInvite();
    }

    private async void BtnInviteIgnore_Click(object sender, RoutedEventArgs e)
    {
        var inv = _shownInvite;
        if (inv == null) return;
        _shownInvite = null;
        PanelRoomInvite.Visibility = Visibility.Collapsed;
        await AckInviteAsync(inv);
        ShowNextInvite();
    }

    // ===================== 页面交互 =====================

    private void BtnCopyId_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_friendId))
        {
            ThemedMsg.Show(this, "你的 ID 还没注册成功（可能网络不通），请稍后再试。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Clipboard.SetText(_friendId);
            SetStatus($"已复制你的 ID：{_friendId}");
        }
        catch { /* 剪贴板偶发被占用 */ }
    }

    private void TxtFriendAddId_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = AddFriendAsync();
    }

    private async void BtnAddFriend_Click(object sender, RoutedEventArgs e) => await AddFriendAsync();

    private async Task AddFriendAsync()
    {
        var input = TxtFriendAddId.Text.Trim();
        if (input.Length != 5 || !input.All(char.IsDigit))
        {
            ThemedMsg.Show(this, "请输入对方的 5 位数字 ID。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrEmpty(_friendId))
        {
            ThemedMsg.Show(this, "你的 ID 还没注册成功（可能网络不通），请稍后再试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (input == _friendId)
        {
            ThemedMsg.Show(this, "不能添加自己。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_friendRows.Any(r => r.Id == input))
        {
            ThemedMsg.Show(this, "好友列表里已经有 TA 了。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string name;
        try
        {
            using var resp = await FriendsHttp.GetAsync($"{FriendApiBase}/lookup?id={input}");
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                ThemedMsg.Show(this, "没有找到这个 ID 的用户（用户可能已注销）。", "添加失败",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!resp.IsSuccessStatusCode)
            {
                ThemedMsg.Show(this, "查询失败，请稍后重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        }
        catch
        {
            ThemedMsg.Show(this, "网络请求失败，请稍后重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var row = NewFriendRow(input, name);
        _friendRows.Add(row);
        SaveFriends();
        UpdateFriendsEmptyHint();
        TxtFriendAddId.Clear();
        SetStatus($"已添加好友 {row.Name}（ID {input}）");
        _ = RefreshFriendStatusesAsync();
    }

    private void BtnRemoveFriend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FriendRow row }) return;
        var r = ThemedMsg.Show(this, $"确定删除好友「{row.Name}」吗？只删除本机列表，对方不会收到通知。",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        _friendRows.Remove(row);
        SaveFriends();
        UpdateFriendsEmptyHint();
        SetStatus($"已删除好友 {row.Name}");
    }

    private async void BtnInviteFriend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FriendRow row }) return;
        if (string.IsNullOrEmpty(_activeFriendKey) || string.IsNullOrEmpty(_friendId))
        {
            ThemedMsg.Show(this, "你的 ID 还没注册成功，请稍后再试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_serverProcess is not { HasExited: false } || string.IsNullOrEmpty(_serverDir))
        {
            ThemedMsg.Show(this, "本机没有正在运行的服务器。\n请先到「联机」页创建并启动服务器，再邀请好友加入。",
                "还差一个服务器", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var ip = GetLanIp();
        if (string.IsNullOrEmpty(ip))
        {
            ThemedMsg.Show(this, "未能检测到本机局域网 IP，请检查网络后重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var port = int.TryParse(TxtServerPort.Text.Trim(), out var p) && p is > 0 and < 65536 ? p : 25565;
        var desc = string.IsNullOrWhiteSpace(TxtServerName.Text) ? "我的服务器" : TxtServerName.Text.Trim();
        try
        {
            using var body = JsonBody(new Dictionary<string, object>
            {
                ["key"] = _activeFriendKey,
                ["toId"] = row.Id,
                ["ip"] = ip,
                ["port"] = port,
                ["desc"] = desc
            });
            using var resp = await FriendsHttp.PostAsync($"{FriendApiBase}/room", body);
            if (resp.IsSuccessStatusCode)
                ThemedMsg.Show(this, $"邀请已发出，好友的启动器里会收到（{desc} · {ip}:{port}）。",
                    $"邀请 {row.Name}", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                ThemedMsg.Show(this, "邀请发送失败，请稍后重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            ThemedMsg.Show(this, "网络请求失败，邀请未送达。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ===================== 小工具 =====================

    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    /// <summary>服务端 id 字段可能是数字或字符串，统一转字符串。</summary>
    private static string JsonIdToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.Number => el.GetRawText(),
        _ => ""
    };
}
