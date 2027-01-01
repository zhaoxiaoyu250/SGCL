using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>服务器状态查询结果。</summary>
public sealed record ServerStatus(string Motd, int Online, int Max, string VersionName, long LatencyMs, bool Online_);

/// <summary>
/// Minecraft 服务器列表查询（Server List Ping，1.7+ 协议）：
/// 发送握手 + 状态请求，解析 JSON 得到 MOTD、在线人数、版本与延迟。
/// 不依赖任何第三方 API，也不经过启动器服务器。
/// </summary>
public static class ServerPing
{
    public static async Task<ServerStatus> PingAsync(string host, int port = 25565, int timeoutMs = 4000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            // 握手包：protocol=47(1.8), host, port, nextState=1
            var handshake = new MemoryStream();
            WriteVarInt(handshake, 0x00);
            WriteVarInt(handshake, 47);
            WriteString(handshake, host);
            WriteUShort(handshake, (ushort)port);
            WriteVarInt(handshake, 1);
            await WritePacketAsync(stream, handshake.ToArray(), cts.Token).ConfigureAwait(false);

            // 状态请求
            var request = new MemoryStream();
            WriteVarInt(request, 0x00);
            await WritePacketAsync(stream, request.ToArray(), cts.Token).ConfigureAwait(false);

            var json = await ReadStatusJsonAsync(stream, cts.Token).ConfigureAwait(false);
            sw.Stop();

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var motd = ReadMotd(root);
            var (online, max) = ReadPlayers(root);
            var versionName = root.TryGetProperty("version", out var v) && v.TryGetProperty("name", out var n)
                ? n.GetString() ?? "" : "";

            return new ServerStatus(motd, online, max, versionName, sw.ElapsedMilliseconds, true);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ServerStatus("无法连接：" + ex.Message, 0, 0, "", sw.ElapsedMilliseconds, false);
        }
    }

    private static string ReadMotd(JsonElement root)
    {
        if (!root.TryGetProperty("description", out var desc)) return "";
        if (desc.ValueKind == JsonValueKind.String) return StripColor(desc.GetString() ?? "");

        var sb = new StringBuilder();
        CollectText(desc, sb);
        return StripColor(sb.ToString());
    }

    private static void CollectText(JsonElement el, StringBuilder sb)
    {
        if (el.ValueKind == JsonValueKind.String) { sb.Append(el.GetString()); return; }
        if (el.ValueKind != JsonValueKind.Object) return;
        if (el.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
            sb.Append(t.GetString());
        if (el.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array)
            foreach (var item in extra.EnumerateArray()) CollectText(item, sb);
    }

    private static (int online, int max) ReadPlayers(JsonElement root)
    {
        if (!root.TryGetProperty("players", out var p) || p.ValueKind != JsonValueKind.Object)
            return (0, 0);
        var online = p.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt32() : 0;
        var max = p.TryGetProperty("max", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0;
        return (online, max);
    }

    /// <summary>去掉 §x 颜色代码，MOTD 里常见。</summary>
    private static string StripColor(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '§' && i + 1 < s.Length) { i++; continue; }
            sb.Append(s[i]);
        }
        return sb.ToString().Trim();
    }

    private static async Task<string> ReadStatusJsonAsync(NetworkStream stream, CancellationToken ct)
    {
        var length = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
        if (length <= 0 || length > 4 * 1024 * 1024) throw new InvalidDataException("服务器返回数据长度异常");

        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, length - read), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }

        using var ms = new MemoryStream(buffer);
        var packetId = ReadVarInt(ms);
        if (packetId != 0x00) throw new InvalidDataException("非预期的响应包");

        var strLen = ReadVarInt(ms);
        var bytes = new byte[strLen];
        ms.ReadExactly(bytes, 0, strLen);
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task WritePacketAsync(NetworkStream stream, byte[] payload, CancellationToken ct)
    {
        var ms = new MemoryStream();
        WriteVarInt(ms, payload.Length);
        ms.Write(payload, 0, payload.Length);
        await stream.WriteAsync(ms.ToArray(), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static void WriteVarInt(Stream s, int value)
    {
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            s.WriteByte(b);
        } while (v != 0);
    }

    private static int ReadVarInt(Stream s)
    {
        var result = 0;
        var shift = 0;
        while (true)
        {
            var b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            // 先判后累加：VarInt 最多 5 字节，第 5 字节 shift=28，再往后即为非法编码
            if (shift > 28) throw new InvalidDataException("VarInt 过长");
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
    }

    private static async Task<int> ReadVarIntAsync(NetworkStream s, CancellationToken ct)
    {
        var result = 0;
        var shift = 0;
        var one = new byte[1];
        while (true)
        {
            var n = await s.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException();
            var b = one[0];
            // 同同步版：第 5 字节之后（shift>28）直接判非法，避免 int 位移回绕读出脏数据
            if (shift > 28) throw new InvalidDataException("VarInt 过长");
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
    }

    private static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(s, bytes.Length);
        s.Write(bytes, 0, bytes.Length);
    }

    private static void WriteUShort(Stream s, ushort value)
    {
        s.WriteByte((byte)(value >> 8));
        s.WriteByte((byte)(value & 0xFF));
    }
}
