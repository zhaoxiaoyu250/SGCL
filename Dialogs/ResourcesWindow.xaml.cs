using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher.Dialogs;

/// <summary>资源包条目：Name 为显示名，Entry 为 options.txt 里的写法（file/xxx.zip）。</summary>
public sealed class PackEntry
{
    public string Name { get; set; } = "";
    public string Entry { get; set; } = "";
    public bool IsVanilla { get; set; }
}

/// <summary>
/// 资源包排序：读取/写入 options.txt 的 resourcePacks 字段，支持上下移动优先级。
/// 光影只提供目录与列表浏览（不同光影加载器配置位置不同，避免写错）。
/// </summary>
public partial class ResourcesWindow : Window
{
    private readonly string _gameDir;
    private readonly string _packsDir;
    private readonly string _shadersDir;
    private readonly string _optionsPath;
    private readonly List<PackEntry> _enabled = new();
    private readonly List<PackEntry> _available = new();

    public ResourcesWindow(string gameDir)
    {
        InitializeComponent();
        _gameDir = gameDir;
        _packsDir = Path.Combine(gameDir, "resourcepacks");
        _shadersDir = Path.Combine(gameDir, "shaderpacks");
        _optionsPath = Path.Combine(gameDir, "options.txt");
        TxtPath.Text = _packsDir;

        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _enabled.Clear();
        _available.Clear();

        var enabledEntries = ReadEnabledEntries();

        // vanilla 永远在最前
        _enabled.Add(new PackEntry { Name = "原版（默认）", Entry = "vanilla", IsVanilla = true });

        var installed = EnumeratePacks();
        foreach (var entry in enabledEntries)
        {
            if (entry == "vanilla") continue;
            var pack = installed.FirstOrDefault(p => p.Entry.Equals(entry, StringComparison.OrdinalIgnoreCase));
            _enabled.Add(pack ?? new PackEntry { Name = Path.GetFileName(entry), Entry = entry });
        }

        foreach (var pack in installed)
        {
            if (_enabled.Any(e => e.Entry.Equals(pack.Entry, StringComparison.OrdinalIgnoreCase))) continue;
            _available.Add(pack);
        }

        RefreshLists();
        TxtHint.Text = $"共 {installed.Count} 个资源包；保存后需重启游戏生效。";
    }

    private void RefreshLists()
    {
        LstEnabled.ItemsSource = null;
        LstEnabled.ItemsSource = _enabled;
        LstAvailable.ItemsSource = null;
        LstAvailable.ItemsSource = _available;
    }

    /// <summary>枚举 resourcepacks 下的 zip 与文件夹（跳过隐藏项与 .disabled）。</summary>
    private List<PackEntry> EnumeratePacks()
    {
        var list = new List<PackEntry>();
        try
        {
            if (!Directory.Exists(_packsDir)) return list;
            foreach (var dir in Directory.GetDirectories(_packsDir))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".")) continue;
                // 只有含 pack.mcmeta 的目录才是合法资源包
                if (!File.Exists(Path.Combine(dir, "pack.mcmeta"))) continue;
                list.Add(new PackEntry { Name = name, Entry = "file/" + name });
            }
            foreach (var file in Directory.GetFiles(_packsDir, "*.zip"))
            {
                var name = Path.GetFileName(file);
                list.Add(new PackEntry { Name = name, Entry = "file/" + name });
            }
        }
        catch { }
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<string> ReadEnabledEntries()
    {
        var result = new List<string>();
        try
        {
            if (!File.Exists(_optionsPath)) return result;
            foreach (var line in File.ReadAllLines(_optionsPath))
            {
                if (!line.StartsWith("resourcePacks:", StringComparison.Ordinal)) continue;
                var array = line["resourcePacks:".Length..];
                foreach (Match m in Regex.Matches(array, "\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    var v = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (!string.IsNullOrWhiteSpace(v)) result.Add(v);
                }
                break;
            }
        }
        catch { }
        return result;
    }

    /// <summary>只改写 resourcePacks 这一行，其余设置原样保留。</summary>
    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entries = _enabled.Select(p => "\"" + p.Entry.Replace("\\", "\\\\") + "\"");
            var newLine = "resourcePacks:[" + string.Join(",", entries) + "]";

            var lines = File.Exists(_optionsPath)
                ? File.ReadAllLines(_optionsPath).ToList()
                : new List<string>();

            var index = lines.FindIndex(l => l.StartsWith("resourcePacks:", StringComparison.Ordinal));
            if (index >= 0) lines[index] = newLine;
            else lines.Add(newLine);

            Directory.CreateDirectory(_gameDir);
            File.WriteAllLines(_optionsPath, lines, new UTF8Encoding(false));
            TxtHint.Text = "已保存到 options.txt。";
            ThemedMsg.Show("资源包顺序已保存。\n重启游戏后生效。", "完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMsg.Show("保存失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnReload_Click(object sender, RoutedEventArgs e) => Reload();

    private void BtnEnable_Click(object sender, RoutedEventArgs e)
    {
        if (LstAvailable.SelectedItem is not PackEntry pack) return;
        _available.Remove(pack);
        _enabled.Add(pack);
        RefreshLists();
        LstEnabled.SelectedItem = pack;
    }

    private void BtnDisable_Click(object sender, RoutedEventArgs e)
    {
        if (LstEnabled.SelectedItem is not PackEntry pack || pack.IsVanilla) return;
        _enabled.Remove(pack);
        _available.Add(pack);
        RefreshLists();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => Move(-1);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (LstEnabled.SelectedItem is not PackEntry pack || pack.IsVanilla) return;
        var i = _enabled.IndexOf(pack);
        var j = i + delta;
        // 不能移动到 vanilla 之前
        if (j <= 0 || j >= _enabled.Count) return;
        _enabled.RemoveAt(i);
        _enabled.Insert(j, pack);
        RefreshLists();
        LstEnabled.SelectedItem = pack;
    }

    private void BtnOpenPacks_Click(object sender, RoutedEventArgs e) => OpenDir(_packsDir);

    private void BtnOpenShaders_Click(object sender, RoutedEventArgs e) => OpenDir(_shadersDir);

    private static void OpenDir(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }
}
