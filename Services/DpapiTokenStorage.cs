using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XboxAuthNet.Game.Accounts.JsonStorage;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>
/// 用 Windows DPAPI（当前用户范围）加密保存微软账号令牌的 JSON 存储。
/// 通过实现 CmlLib 的 IJsonStorage 接入，序列化仍由库完成，只在落盘/读取时做加解密，
/// 避免“在文件外套一层加密”与库的读写冲突。
/// </summary>
public sealed class DpapiTokenStorage : IJsonStorage
{
    private readonly string _path;

    public DpapiTokenStorage(string path) => _path = path;

    public JsonNode? ReadAsJsonNode()
    {
        if (!File.Exists(_path)) return null;

        try
        {
            var bytes = File.ReadAllBytes(_path);
            if (bytes.Length == 0) return null;

            // 旧版本是明文 JSON：读出来后就地重写为密文（一次性迁移）
            if (LooksLikePlainJson(bytes))
            {
                var plainNode = JsonNode.Parse(Encoding.UTF8.GetString(bytes));
                TryWriteEncrypted(plainNode, new JsonSerializerOptions());
                return plainNode;
            }

            var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return JsonNode.Parse(plain);
        }
        catch
        {
            // 文件损坏或不是当前用户加密的：当作未登录处理，不抛异常
            return null;
        }
    }

    public void Write(JsonNode? node, JsonSerializerOptions? options)
    {
        var json = node?.ToJsonString(options) ?? "null";
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);

        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, cipher);
        File.Move(temp, _path, true);
    }

    private void TryWriteEncrypted(JsonNode? node, JsonSerializerOptions options)    {
        try { Write(node, options); } catch { /* 迁移失败下次再试，不影响本次登录 */ }
    }

    private static bool LooksLikePlainJson(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return b is (byte)'{' or (byte)'[' or (byte)'n';
        }
        return false;
    }
}
