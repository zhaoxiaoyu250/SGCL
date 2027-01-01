using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

public sealed class NewsItem
{
    public string Version { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime ReleaseTime { get; set; }
    public string TypeText => Type switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "旧 Beta",
        "old_alpha" => "旧 Alpha",
        _ => Type
    };
    public string DateText => ReleaseTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// 版本动态：读取 Mojang 公开版本清单，展示最新正式版与最近发布的版本列表。
/// 只是公开信息的只读展示，不涉及账号数据。
/// </summary>
public partial class NewsWindow : Window
{
    private const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private static readonly HttpClient Http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(15));

    public NewsWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ReloadAsync();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private async void BtnReload_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async System.Threading.Tasks.Task ReloadAsync()
    {
        try
        {
            TxtHint.Text = "正在获取版本清单…";
            var json = await Http.GetStringAsync(ManifestUrl);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var items = new List<NewsItem>();
            if (root.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in versions.EnumerateArray().Take(60))
                {
                    var id = v.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    var type = v.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
                    var time = v.TryGetProperty("releaseTime", out var rEl) &&
                               DateTime.TryParse(rEl.GetString(), out var dt) ? dt : default;
                    items.Add(new NewsItem { Version = id, Type = type, ReleaseTime = time });
                }
            }

            LstVersions.ItemsSource = items;

            var latest = root.TryGetProperty("latest", out var l) ? l : default;
            var release = latest.ValueKind == JsonValueKind.Object && latest.TryGetProperty("release", out var rel)
                ? rel.GetString() ?? "" : "";
            var snapshot = latest.ValueKind == JsonValueKind.Object && latest.TryGetProperty("snapshot", out var snap)
                ? snap.GetString() ?? "" : "";

            var latestItem = items.FirstOrDefault(i => i.Version == release);
            TxtLatest.Text = string.IsNullOrEmpty(release) ? "未获取到最新正式版" : $"最新正式版：{release}";
            TxtLatestDate.Text = (latestItem != null ? latestItem.DateText + "　" : "") +
                                 (string.IsNullOrEmpty(snapshot) ? "" : $"最新快照：{snapshot}");
            TxtHint.Text = $"共 {items.Count} 条记录（{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            TxtLatest.Text = "获取失败";
            TxtHint.Text = "网络错误：" + ex.Message;
        }
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (LstVersions.SelectedItem is not NewsItem item) return;
        try { Clipboard.SetText(item.Version); TxtHint.Text = "已复制版本号：" + item.Version; }
        catch { TxtHint.Text = "复制失败"; }
    }
}
