using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShiningGlowCraftLauncher.Services;

namespace ShiningGlowCraftLauncher;

/// <summary>
/// 皮肤素材工具（皮肤界面已按需求移除，这里只保留账号头像需要的贴图加载与裁剪）。
/// </summary>
public partial class MainWindow
{
    private const string BuiltinPrefix = "builtin:";

    private static readonly (string Id, string Name)[] BuiltinSkins =
    {
        ("steve", "史蒂夫"), ("alex", "艾莉克斯"),
        ("creeper", "苦力怕"), ("diamond", "钻石骑士"),
        ("redstone", "红石工程师"), ("ender", "末影忍者")
    };

    private static readonly (string Id, string Name)[] BuiltinCapes =
    {
        ("redstone", "红石披风"), ("creeper", "苦力怕披风"), ("diamond", "钻石披风"),
        ("flame", "烈焰披风"), ("starry", "星空披风"), ("grass", "草地披风")
    };

    private static readonly Dictionary<string, BitmapImage?> AssetCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>修复配置里失效的内置 id 或已被删除的自定义文件（皮肤页移除后仍兼容旧配置）。</summary>
    private void NormalizeSelectedAssets()
    {
        var changed = false;
        if (!string.IsNullOrEmpty(_config.SelectedSkin))
        {
            if (_config.SelectedSkin.StartsWith(BuiltinPrefix, StringComparison.Ordinal))
            {
                var id = _config.SelectedSkin.Substring(BuiltinPrefix.Length);
                if (!BuiltinSkins.Any(s => s.Id == id)) { _config.SelectedSkin = string.Empty; changed = true; }
            }
            else if (!File.Exists(_config.SelectedSkin))
            {
                _config.SelectedSkin = string.Empty;
                changed = true;
            }
        }
        if (!string.IsNullOrEmpty(_config.SelectedCape))
        {
            if (_config.SelectedCape.StartsWith(BuiltinPrefix, StringComparison.Ordinal))
            {
                var id = _config.SelectedCape.Substring(BuiltinPrefix.Length);
                if (!BuiltinCapes.Any(c => c.Id == id)) { _config.SelectedCape = string.Empty; changed = true; }
            }
            else if (!File.Exists(_config.SelectedCape))
            {
                _config.SelectedCape = string.Empty;
                changed = true;
            }
        }
        if (changed) ConfigService.SaveGlobal(_config);
    }

    /// <summary>点击头像（侧边栏顶部）→ 进入账号管理页。</summary>
    private void Avatar_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        DismissBubble(FindBubble("avatar"));
        ShowPage(Page_Accounts);
    }

    // ===================== 素材加载与裁剪 =====================

    private static BitmapImage? LoadBitmapSafe(string pathOrResource, bool isFile)
    {
        var cacheKey = (isFile ? "file:" : "pack:") + pathOrResource;
        if (AssetCache.TryGetValue(cacheKey, out var cached)) return cached;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.UriSource = isFile ? new Uri(pathOrResource) : new Uri("pack://application:,,," + pathOrResource);
            bmp.EndInit();
            bmp.Freeze();
            AssetCache[cacheKey] = bmp;
            return bmp;
        }
        catch
        {
            // 本地文件不写负缓存：用户修复 / 重新下载同名文件后应能再次显示
            if (!isFile) AssetCache[cacheKey] = null;
            return null;
        }
    }

    private BitmapImage? LoadSkinAsset(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.StartsWith(BuiltinPrefix, StringComparison.Ordinal))
        {
            var id = value.Substring(BuiltinPrefix.Length);
            return LoadBitmapSafe($"/Assets/skins/{id}.png", false);
        }
        return File.Exists(value) ? LoadBitmapSafe(value, true) : null;
    }

    private static BitmapSource? Crop(BitmapSource? source, int x, int y, int w, int h)
    {
        if (source is null || w <= 0 || h <= 0) return null;
        // 兼容 64×32 经典格式：若源图比目标区域小，直接返回源图
        if (x + w > source.PixelWidth || y + h > source.PixelHeight) return source;
        try
        {
            var crop = new CroppedBitmap(source, new Int32Rect(x, y, w, h));
            crop.Freeze();
            return crop;
        }
        catch { return null; }
    }

    /// <summary>
    /// 取皮肤正脸用于账号头像：标准 64×64 / 64×32 贴图的头部正面位于 (8,8) 起 8×8，
    /// 裁出后按整数倍放大，交给 Image 的 NearestNeighbor 缩放保持像素风。
    /// </summary>
    private static BitmapSource? CropFace(BitmapSource? skin)
    {
        var face = Crop(skin, 8, 8, 8, 8);
        if (face is null) return null;
        try
        {
            var scaled = new TransformedBitmap(face, new ScaleTransform(8, 8));
            if (scaled.CanFreeze) scaled.Freeze();
            return scaled;
        }
        catch { return face; }
    }

    /// <summary>旧配置里选过皮肤时，头像直接显示该皮肤的正脸（皮肤页已移除，仅兼容历史数据）。</summary>
    private bool TryApplySelectedSkinAvatar()
    {
        if (string.IsNullOrWhiteSpace(_config.SelectedSkin)) return false;
        var head = Crop(LoadSkinAsset(_config.SelectedSkin), 8, 8, 8, 8);
        if (head is null) return false;
        SetAvatarSources(head);
        return true;
    }
}
