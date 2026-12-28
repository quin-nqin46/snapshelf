using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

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

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static JsonElement MediaAt(JsonElement items, int index) =>
        items.ValueKind == JsonValueKind.Array && items.GetArrayLength() >= index ? items[index - 1] : default;

    private static bool HasType(JsonElement item, string type) =>
        Property(item, "type") is { ValueKind: JsonValueKind.String } value && value.ValueEquals(type);

    private static bool TryHttpUrl(JsonElement value, out string imageUrl)
    {
        imageUrl = "";
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } url
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !ImageUrlRule.IsHttp(uri)) return false;
        imageUrl = url;
        return true;
    }

    internal static bool TryExtractFxTwitterPhotoUrl(string json, int index, out string imageUrl)
    {
        imageUrl = "";
        if (index is < 1 or > 4) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var media = Property(Property(document.RootElement, "tweet"), "media");
            var item = MediaAt(Property(media, "all"), index);
            if (HasType(item, "photo") && TryHttpUrl(Property(item, "url"), out imageUrl)) return true;
            return TryHttpUrl(Property(MediaAt(Property(media, "photos"), index), "url"), out imageUrl);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    internal static bool TryExtractVxTwitterPhotoUrl(string json, int index, out string imageUrl)
    {
        imageUrl = "";
        if (index is < 1 or > 4) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var media = Property(root, "media_extended");
            if (media.ValueKind == JsonValueKind.Array)
            {
                var item = MediaAt(media, index);
                if (HasType(item, "image") && TryHttpUrl(Property(item, "url"), out imageUrl)) return true;
                var photo = media.EnumerateArray().Where(m => HasType(m, "image")).ElementAtOrDefault(index - 1);
                if (TryHttpUrl(Property(photo, "url"), out imageUrl)) return true;
            }
            return TryHttpUrl(MediaAt(Property(root, "mediaURLs"), index), out imageUrl);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    internal static async Task<byte[]> FetchXPhotoAsync(string spec, CancellationToken cancellationToken,
        HttpMessageHandler? handler = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        int maxBytes = ImageLimits.MaxEncodedBytes)
    {
        if (!ImageUrlRule.TryParseXPhotoSpec(spec, out var user, out var tweetId, out var index))
            throw new InvalidDataException("X 图片链接解析失败");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        // 两个服务的解析和原图下载共用总时限。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        foreach (var provider in new[] { "fxtwitter", "vxtwitter" })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var api = $"https://api.{provider}.com/{user}/status/{tweetId}";
                var bytes = await FetchBytesAsync(api, token, handler, resolve, 1024 * 1024, json: true)
                    .ConfigureAwait(false);
                var json = Encoding.UTF8.GetString(bytes);
                string imageUrl;
                var found = provider == "fxtwitter"
                    ? TryExtractFxTwitterPhotoUrl(json, index, out imageUrl)
                    : TryExtractVxTwitterPhotoUrl(json, index, out imageUrl);
                if (found) return await FetchAsync(imageUrl, token, handler, resolve, maxBytes).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                or SocketException or FormatException or ArgumentException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
            }
        }
        token.ThrowIfCancellationRequested();
        throw new InvalidDataException("X 图片链接解析失败");
    }

    internal static async Task<byte[]> FetchAsync(string url, CancellationToken cancellationToken,
        HttpMessageHandler? handler = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        int maxBytes = ImageLimits.MaxEncodedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        maxBytes = Math.Min(maxBytes, ImageLimits.MaxEncodedBytes);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return await FetchBytesAsync(url, timeout.Token, handler, resolve, maxBytes, json: false).ConfigureAwait(false);
    }

    private static async Task<byte[]> FetchBytesAsync(string url, CancellationToken token,
        HttpMessageHandler? handler, Func<string, CancellationToken, Task<IPAddress[]>>? resolve,
        int maxBytes, bool json)
    {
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
            client.DefaultRequestHeaders.Accept.ParseAdd(json ? "application/json" : "image/*,*/*;q=0.8");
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
            if (!json && (type == null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                || type.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase)))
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
