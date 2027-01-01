using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>世界存档预览与备份：解析 level.dat 中的 NBT 信息，并把存档打包为 zip 备份。</summary>
public static class SaveService
{
    public sealed class WorldInfo
    {
        public string LevelName { get; set; } = string.Empty;
        public string VersionName { get; set; } = string.Empty;
        public int GameType { get; set; }
        public long Seed { get; set; }
        public long LastPlayedMs { get; set; }
    }

    public static string GetBackupDir(string gamePath) => Path.Combine(gamePath, "backups", "saves");

    /// <summary>读取 worldDir/level.dat 的关键字段；文件缺失或损坏时返回 null（界面回退到文件夹信息）。</summary>
    public static WorldInfo? ReadWorldInfo(string worldDir)
    {
        try
        {
            var levelDat = Path.Combine(worldDir, "level.dat");
            if (!File.Exists(levelDat)) return null;

            using var fs = File.OpenRead(levelDat);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            ms.Position = 0;
            using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

            if (br.ReadByte() != 10) return null; // 根标签必须是 TAG_Compound
            ReadString(br);                        // 根名称（通常为空）
            var info = new WorldInfo();
            ReadCompound(br, "Root", info, 0);
            return info;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把整个世界文件夹压缩备份到 backups/saves，返回生成的 zip 路径。</summary>
    public static string CreateBackup(string worldDir, string gamePath)
    {
        var backupDir = GetBackupDir(gamePath);
        Directory.CreateDirectory(backupDir);
        var trimmed = worldDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var baseName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "world";
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(backupDir, $"{baseName}-{stamp}.zip");
        var index = 2;
        while (File.Exists(zipPath))
            zipPath = Path.Combine(backupDir, $"{baseName}-{stamp}-{index++}.zip");
        ZipFile.CreateFromDirectory(trimmed, zipPath, CompressionLevel.Optimal, includeBaseDirectory: true);
        return zipPath;
    }

    /// <summary>递归统计目录占用大小（字节）。</summary>
    public static long GetDirectorySize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; }
                catch { /* 单个文件被占用时忽略 */ }
            }
        }
        catch { }
        return total;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.##") + " GB";
    }

    public static string GameTypeName(int gameType) => gameType switch
    {
        1 => "创造模式",
        2 => "冒险模式",
        3 => "旁观模式",
        _ => "生存模式"
    };

    // ===================== 最小 NBT 读取器（仅提取预览字段，其余标签按类型跳过） =====================

    private static void ReadCompound(BinaryReader br, string parentKey, WorldInfo info, int depth)
    {
        if (depth > 24) throw new InvalidDataException("NBT 嵌套过深");
        while (true)
        {
            var type = br.ReadByte();
            if (type == 0) return;
            var name = ReadString(br);
            switch (type)
            {
                case 1: br.ReadSByte(); break;
                case 2: ReadInt16(br); break;
                case 3:
                {
                    var value = ReadInt32(br);
                    if (parentKey == "Data" && name == "GameType") info.GameType = value;
                    break;
                }
                case 4:
                {
                    var value = ReadInt64(br);
                    if (parentKey == "Data")
                    {
                        if (name == "RandomSeed") info.Seed = value;
                        else if (name == "LastPlayed") info.LastPlayedMs = value;
                    }
                    break;
                }
                case 5: br.ReadSingle(); break;
                case 6: br.ReadDouble(); break;
                case 7:
                {
                    var len = ReadInt32(br);
                    Skip(br, len);
                    break;
                }
                case 8:
                {
                    var value = ReadString(br);
                    if (parentKey == "Data" && name == "LevelName") info.LevelName = value;
                    else if (parentKey == "Version" && name == "Name") info.VersionName = value;
                    break;
                }
                case 9:
                {
                    var elementType = br.ReadByte();
                    var count = ReadInt32(br);
                    for (var i = 0; i < count; i++) SkipPayload(br, elementType, depth + 1);
                    break;
                }
                case 10:
                    ReadCompound(br, name, info, depth + 1);
                    break;
                case 11:
                {
                    var len = ReadInt32(br);
                    Skip(br, (long)len * 4);
                    break;
                }
                case 12:
                {
                    var len = ReadInt32(br);
                    Skip(br, (long)len * 8);
                    break;
                }
                default:
                    throw new InvalidDataException("未知 NBT 标签");
            }
        }
    }

    private static void SkipPayload(BinaryReader br, byte type, int depth)
    {
        if (depth > 24) throw new InvalidDataException("NBT 嵌套过深");
        switch (type)
        {
            case 1: br.ReadSByte(); break;
            case 2: ReadInt16(br); break;
            case 3: ReadInt32(br); break;
            case 4: ReadInt64(br); break;
            case 5: br.ReadSingle(); break;
            case 6: br.ReadDouble(); break;
            case 7: Skip(br, ReadInt32(br)); break;
            case 8: ReadString(br); break;
            case 9:
            {
                var elementType = br.ReadByte();
                var count = ReadInt32(br);
                for (var i = 0; i < count; i++) SkipPayload(br, elementType, depth + 1);
                break;
            }
            case 10:
            {
                while (true)
                {
                    var t = br.ReadByte();
                    if (t == 0) break;
                    ReadString(br);
                    SkipPayload(br, t, depth + 1);
                }
                break;
            }
            case 11: Skip(br, (long)ReadInt32(br) * 4); break;
            case 12: Skip(br, (long)ReadInt32(br) * 8); break;
            default: throw new InvalidDataException("未知 NBT 标签");
        }
    }

    private static void Skip(BinaryReader br, long count)
    {
        if (count < 0) throw new InvalidDataException("无效长度");
        if (br.BaseStream.CanSeek)
        {
            br.BaseStream.Seek(count, SeekOrigin.Current);
            return;
        }
        for (long i = 0; i < count; i++) br.ReadByte();
    }

    private static string ReadString(BinaryReader br)
    {
        var len = BinaryPrimitives.ReverseEndianness(br.ReadInt16());
        if (len < 0) throw new InvalidDataException("字符串长度无效");
        if (len == 0) return string.Empty;
        var bytes = br.ReadBytes(len);
        return Encoding.UTF8.GetString(bytes);
    }

    private static short ReadInt16(BinaryReader br) => BinaryPrimitives.ReverseEndianness(br.ReadInt16());
    private static int ReadInt32(BinaryReader br) => BinaryPrimitives.ReverseEndianness(br.ReadInt32());
    private static long ReadInt64(BinaryReader br) => BinaryPrimitives.ReverseEndianness(br.ReadInt64());
}
