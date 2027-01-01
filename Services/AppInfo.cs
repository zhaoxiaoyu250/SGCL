using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShiningGlowCraftLauncher;

/// <summary>全局版本信息，供设置页与更新检查使用。</summary>
public static class AppInfo
{
    public const string Version = "1.0.5";
    public const string DisplayVersion = "v" + Version;
    public const string ProductName = "SGCL";
    public const string FullName = "Shining Glow Craft Launcher";
    public const string Author = "曙光鸽鸽";

    /// <summary>随版本号自动更新的 User-Agent，所有 HTTP 请求统一使用，避免各处硬编码旧版本。</summary>
    public const string UserAgent = "SGCL/" + Version + " (" + FullName + ")";
    public const string UpdateUserAgent = "SGCL-Update/" + Version;

    /// <summary>流式下载统一缓冲区大小（80 KB），多处共用避免重复定义。</summary>
    public const int DownloadBufferSize = 81920;

    /// <summary>是否启用 DoH 解析下载域名（默认开启）。请求时读取，切换后立即生效。</summary>
    public static bool DohEnabled { get; set; } = true;

    private static readonly TimeSpan DohTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DohCacheTtl = TimeSpan.FromMinutes(5);

    // 国内可直连的 DoH JSON 接口，按顺序尝试；全部失败则回退系统 DNS
    private static readonly string[] DohEndpoints =
    {
        "https://dns.alidns.com/resolve",
        "https://doh.pub/dns-query"
    };

    private static readonly ConcurrentDictionary<string, (IPAddress[] Addresses, DateTime ExpireAt)> DohCache = new();

    // DoH 客户端自身使用系统 DNS，不能再走 DoH 回调，避免递归
    private static readonly HttpClient DohHttp = CreateDohHttpClient();

    private static HttpClient CreateDohHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = DohTimeout
        };
        var client = new HttpClient(handler) { Timeout = DohTimeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>创建带统一 User-Agent、超时与 DoH 解析的 HttpClient，避免各服务重复造客户端与 UA。</summary>
    public static HttpClient CreateHttpClient(TimeSpan timeout, string? userAgent = null)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = DohConnectAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.Add("User-Agent", userAgent ?? UserAgent);
        return client;
    }

    /// <summary>连接回调：域名优先走 DoH 解析，失败或超时自动回退系统 DNS，并按顺序尝试各地址。</summary>
    private static async ValueTask<Stream> DohConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;

        bool usedDoh = false;
        IPAddress[] addresses;
        if (!DohEnabled || IPAddress.TryParse(endpoint.Host, out _))
        {
            addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
        }
        else
        {
            addresses = await ResolveWithDohAsync(endpoint.Host, ct).ConfigureAwait(false);
            if (addresses.Length == 0)
                addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
            else
                usedDoh = true;
        }

        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        Exception? lastError = null;
        var tried = new HashSet<IPAddress>();
        foreach (var address in addresses)
        {
            if (ct.IsCancellationRequested) break;
            tried.Add(address);
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastError = ex;
            }
        }

        // DoH 记录可能过期或被污染：候选 IP 全部连不上时回退系统 DNS 再试一轮，而不是直接抛错
        if (usedDoh && !ct.IsCancellationRequested)
        {
            try
            {
                var fallback = await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
                foreach (var address in fallback)
                {
                    if (ct.IsCancellationRequested) break;
                    if (!tried.Add(address)) continue; // 跳过 DoH 轮已试过的 IP
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex)
                    {
                        socket.Dispose();
                        lastError = ex;
                    }
                }
            }
            catch (Exception ex)
            {
                // 系统 DNS 解析失败时沿用第一轮的连接错误
                lastError ??= ex;
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostNotFound);
    }

    private static async Task<IPAddress[]> ResolveWithDohAsync(string host, CancellationToken ct)
    {
        if (DohCache.TryGetValue(host, out var cached) &&
            cached.ExpireAt > DateTime.UtcNow && cached.Addresses.Length > 0)
            return cached.Addresses;

        foreach (var endpoint in DohEndpoints)
        {
            var addresses = await QueryDohAsync(endpoint, host, ct).ConfigureAwait(false);
            if (addresses.Length > 0)
            {
                DohCache[host] = (addresses, DateTime.UtcNow.Add(DohCacheTtl));
                return addresses;
            }
        }
        return Array.Empty<IPAddress>();
    }

    private static async Task<IPAddress[]> QueryDohAsync(string endpoint, string host, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(DohTimeout);
            var url = endpoint + "?name=" + Uri.EscapeDataString(host) + "&type=A";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
            using var response = await DohHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<IPAddress>();

            var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("Status", out var status) && status.ValueKind == JsonValueKind.Number &&
                status.GetInt32() != 0)
                return Array.Empty<IPAddress>();

            var result = new List<IPAddress>(4);
            if (root.TryGetProperty("Answer", out var answers) && answers.ValueKind == JsonValueKind.Array)
            {
                foreach (var answer in answers.EnumerateArray())
                {
                    if (answer.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Number &&
                        type.GetInt32() == 1 &&
                        answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String &&
                        IPAddress.TryParse(data.GetString(), out var ip))
                        result.Add(ip);
                }
            }
            return result.ToArray();
        }
        catch
        {
            // 单个 DoH 服务不可用不影响整体流程，交由下一个服务或系统 DNS 兜底
            return Array.Empty<IPAddress>();
        }
    }
}
