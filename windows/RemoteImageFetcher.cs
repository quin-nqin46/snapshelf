using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Clothesline;

internal static class RemoteImageFetcher
{
    public static bool IsPublicIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224
                || b[0] == 100 && b[1] is >= 64 and <= 127
                || b[0] == 169 && b[1] == 254
                || b[0] == 172 && b[1] is >= 16 and <= 31
                || b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99)
                || b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)
                || b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        // 只收 2000::/3 中的全球单播，排除协议分配、文档和 6to4 地址。
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0
            && (b[0] & 0xe0) == 0x20
            && !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8))
            && !(b[0] == 0x20 && b[1] == 0x02)
            && !(b[0] == 0x3f && b[1] == 0xff && b[2] < 0x10);
    }

    internal static bool IsFakeIpAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 198 && b[1] is 18 or 19;
    }

    internal static bool IsAllowedResolvedAddress(IPAddress address, bool isIpLiteral)
        => IsPublicIpAddress(address) || (!isIpLiteral && IsFakeIpAddress(address));

    // 每跳独立建连，保留原域名供 Host 和 TLS 校验，套接字仅使用本次验证过的地址。
    private static SocketsHttpHandler PinnedHandler(IPAddress[] addresses) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        MaxResponseDrainSize = 0,
        ConnectCallback = async (context, token) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    internal static async Task<byte[]> FetchAsync(string url, CancellationToken cancellationToken,
        HttpMessageHandler? handler = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        int maxBytes = ImageLimits.MaxEncodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        maxBytes = Math.Min(maxBytes, ImageLimits.MaxEncodedBytes);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        resolve ??= Dns.GetHostAddressesAsync;
        var uri = new Uri(url, UriKind.Absolute);
        for (var redirects = 0; ; redirects++)
        {
            token.ThrowIfCancellationRequested();
            if (!ImageUrlRule.IsHttp(uri)) throw new InvalidDataException("不允许的图片链接");
            var host = uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ? uri.DnsSafeHost : uri.IdnHost;
            var isIpLiteral = IPAddress.TryParse(host, out var literal);
            IPAddress[] addresses = isIpLiteral
                ? [literal!] : await resolve(host, token).ConfigureAwait(false);
            if (addresses.Length == 0 || !addresses.All(ip => IsAllowedResolvedAddress(ip, isIpLiteral)))
                throw new InvalidDataException("图片地址不是公网单播地址");

            using var client = new HttpClient(handler ?? PinnedHandler(addresses), disposeHandler: handler == null);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SnapShelf/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("image/*,*/*;q=0.8");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (redirects >= 5 || response.Headers.Location is not { } next)
                    throw new InvalidDataException("图片重定向过多或目标缺失");
                uri = new Uri(uri, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            var type = headers.ContentType?.MediaType;
            if (type == null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                || type.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不支持的图片类型");
            if (headers.ContentLength is long length) ImageLimits.EnsureValidByteCount(length, maxBytes);
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var count = (int)Math.Min(buffer.Length, maxBytes - output.Length + 1);
                var read = await stream.ReadAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (read == 0) break;
                ImageLimits.EnsureValidByteCount(output.Length + read, maxBytes);
                output.Write(buffer, 0, read);
            }
            ImageLimits.EnsureValidByteCount(output.Length, maxBytes);
            return output.ToArray();
        }
    }
}
