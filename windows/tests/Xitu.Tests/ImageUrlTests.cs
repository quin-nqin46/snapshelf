using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Xunit;

namespace Clothesline.Tests;

public class ImageUrlTests
{
    private const string Url = "https://example.com/a.png";

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"CollectImageUrls\":null}")]
    public void SettingsDefaultOnAndPersistBothValues(string json)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, json);
            var settings = AppSettings.Read(path);
            Assert.True(settings.CollectImageUrls);
            foreach (var enabled in new[] { false, true })
            {
                settings.CollectImageUrls = enabled;
                Assert.True(settings.SaveTo(path, directory.FullName));
                Assert.Equal(enabled, AppSettings.Read(path).CollectImageUrls);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void DataUrlRequiresRasterTypeAndBoundedValidBase64()
    {
        Assert.True(ImageUrlRule.TryParse(" DATA:IMAGE/JPG;x=1;BASE64,AQI= ", out var parsed));
        Assert.Equal(new ParsedImageUrl(ImageUrlKind.Data, "AQI=", "image/jpg"), parsed);
        Assert.True(ImageUrlRule.TryDecodeDataImage(parsed.Value, out var bytes, 2));
        Assert.Equal(new byte[] { 1, 2 }, bytes);
        Assert.False(ImageUrlRule.TryDecodeDataImage(parsed.Value, out _, 1));
        Assert.False(ImageUrlRule.TryDecodeDataImage("", out _));
        Assert.False(ImageUrlRule.TryDecodeDataImage("A===", out _));
        Assert.False(ImageUrlRule.TryParse("data:image/png;base64,AB-=", out _));
        Assert.False(ImageUrlRule.TryParse("data:image/png;foo;base64,AQI=", out _));
        Assert.False(ImageUrlRule.TryParse("data:image/png;base64,A\u2003QI=", out _));
    }

    [Fact]
    public void QueryDecodingAndUrlLength()
    {
        Assert.True(ImageUrlRule.TryParse("https://example.com/a?IMG_FORMAT=%2ETiFF", out _));
        Assert.True(ImageUrlRule.TryParse("https://example.com/a?x-oss-process=Image%2Fresize", out _));
        Assert.True(ImageUrlRule.TryParse("https://example.com/a?format=jpg&note=100%", out _));
        Assert.False(ImageUrlRule.TryParse("https://example.com/a?note=%ZZ", out _));
        Assert.False(ImageUrlRule.TryParse("https://example.com/a.png!large/folder", out _));
        var limit = (Url + "?").PadRight(4096, 'a');
        Assert.True(ImageUrlRule.TryParse(limit, out _));
        Assert.False(ImageUrlRule.TryParse(limit + "a", out _));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("127.42.0.1", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("100.128.0.1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("198.51.100.1", false)]
    [InlineData("203.0.113.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    public void PublicAddresses(string ip, bool expected) =>
        Assert.Equal(expected, RemoteImageFetcher.IsPublicIpAddress(IPAddress.Parse(ip)));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("SnapShelf/1.0", request.Headers.UserAgent.ToString());
            Assert.False(request.Headers.Contains("Cookie"));
            if (request.RequestUri!.Host is "api.fxtwitter.com" or "api.vxtwitter.com")
                Assert.Equal("application/json", Assert.Single(request.Headers.Accept).MediaType);
            else Assert.Collection(request.Headers.Accept,
                first => Assert.Equal("image/*", first.MediaType),
                second =>
                {
                    Assert.Equal("*/*", second.MediaType);
                    Assert.Equal(0.8, second.Quality);
                });
            return Task.FromResult(respond(request));
        }
    }

    private static Task<IPAddress[]> PublicDns(string host, CancellationToken token) =>
        Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });

    private static HttpResponseMessage Image(string type = "image/png")
    {
        var content = new ByteArrayContent(new byte[] { 1, 2, 3 });
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public void FxUsesMediaPositionThenPhotos()
    {
        const string json = """
            {"tweet":{"media":{
                "all":[{"type":"video","url":"https://cdn/video"},{"type":"photo","url":"https://cdn/first"}],
                "photos":[{"url":"https://cdn/first"},{"url":"https://cdn/second"},{"url":"https://cdn/third"}]
            }}}
            """;
        Assert.True(RemoteImageFetcher.TryExtractFxTwitterPhotoUrl(json, 1, out var first));
        Assert.Equal("https://cdn/first", first);
        Assert.True(RemoteImageFetcher.TryExtractFxTwitterPhotoUrl(json, 2, out var second));
        Assert.Equal("https://cdn/first", second);
        Assert.True(RemoteImageFetcher.TryExtractFxTwitterPhotoUrl(json, 3, out var third));
        Assert.Equal("https://cdn/third", third);
        Assert.False(RemoteImageFetcher.TryExtractFxTwitterPhotoUrl(json, 4, out _));
    }

    [Fact]
    public void VxUsesMediaPositionThenImagePositionThenMediaUrls()
    {
        const string json = """
            {"media_extended":[{"type":"video"},{"type":"image","url":"https://cdn/a"},
                {"type":"image","url":"https://cdn/b"}],
             "mediaURLs":["https://cdn/1","https://cdn/2","https://cdn/3","https://cdn/4"]}
            """;
        Assert.True(RemoteImageFetcher.TryExtractVxTwitterPhotoUrl(json, 1, out var first));
        Assert.Equal("https://cdn/a", first);
        Assert.True(RemoteImageFetcher.TryExtractVxTwitterPhotoUrl(json, 2, out var second));
        Assert.Equal("https://cdn/a", second);
        Assert.True(RemoteImageFetcher.TryExtractVxTwitterPhotoUrl(json, 4, out var fourth));
        Assert.Equal("https://cdn/4", fourth);
    }

    [Fact]
    public async Task XPhotoDropsTrackingAndDownloadsFxPhoto()
    {
        Assert.True(ImageUrlRule.TryParse("https://WWW.X.COM/A_b/Status/123/PHOTO/1/?s=20&format=jpg#tag", out var url));
        Assert.Equal(new ParsedImageUrl(ImageUrlKind.XPhoto, "A_b/status/123/photo/1"), url);
        using var handler = new Handler(request => request.RequestUri!.AbsoluteUri switch
        {
            "https://api.fxtwitter.com/A_b/status/123" =>
                Json("""{"tweet":{"media":{"all":[{"type":"photo","url":"https://example.com/a.png"}]}}}"""),
            Url => Image(),
            _ => throw new InvalidOperationException()
        });
        var bytes = await RemoteImageFetcher.FetchXPhotoAsync(url.Value, default, handler, PublicDns, maxBytes: 3);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"tweet":{"media":{"photos":[{"url":"http://127.0.0.1/private"}]}}}""")]
    public async Task FallsBackToVxOnFxParseOrImageFailure(string fx)
    {
        var requests = new List<string>();
        using var handler = new Handler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            return requests.Count switch
            {
                1 => Json(fx),
                2 => Json("""{"mediaURLs":["https://example.com/a.png"]}"""),
                _ => Image()
            };
        });
        var bytes = await RemoteImageFetcher.FetchXPhotoAsync("A/status/123/photo/1", default, handler, PublicDns);
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(new[] { "https://api.fxtwitter.com/A/status/123", "https://api.vxtwitter.com/A/status/123", Url }, requests);
    }

    [Fact]
    public async Task RejectsOversizedFxAndUnsafeVx()
    {
        using var handler = new Handler(request => request.RequestUri!.Host == "api.fxtwitter.com"
            ? Json("""{"tweet":{"media":{"photos":[{"url":"https://example.com/a.png"}]}}}""" + new string(' ', 1024 * 1024))
            : Json("""{"mediaURLs":["https://user:pass@example.com/a.png"]}"""));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            RemoteImageFetcher.FetchXPhotoAsync("A/status/123/photo/1", default, handler, PublicDns));
        Assert.Equal("X 图片链接解析失败", error.Message);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task XPhotoRejectsInvalidSpecAndDoesNotRetryCancellation()
    {
        using var cancel = new CancellationTokenSource();
        using var handler = new Handler(_ =>
        {
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RemoteImageFetcher.FetchXPhotoAsync("A/status/123/photo/1?tracking", default, handler, PublicDns));
        Assert.Equal(0, handler.Calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RemoteImageFetcher.FetchXPhotoAsync("A/status/123/photo/1", cancel.Token, handler, PublicDns));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task FollowsFiveRedirectsAndChecksDnsEachTime()
    {
        var lookups = 0;
        using var handler = new Handler(request =>
            request.RequestUri!.AbsolutePath == "/5" ? Image() : Redirect("/" + lookups));
        var bytes = await RemoteImageFetcher.FetchAsync(Url, default, handler,
            (host, token) => { lookups++; return PublicDns(host, token); });
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(6, lookups);
        Assert.Equal(6, handler.Calls);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("image/SVG+xml")]
    public async Task RejectsInvalidContentType(string type)
    {
        using var handler = new Handler(_ => Image(type));
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteImageFetcher.FetchAsync(Url, default, handler, PublicDns));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    public async Task BoundsDeclaredAndActualBytes(int declared)
    {
        using var handler = new Handler(_ =>
        {
            var response = Image();
            response.Content.Headers.ContentLength = declared;
            return response;
        });
        await Assert.ThrowsAsync<ImageLimitExceededException>(() =>
            RemoteImageFetcher.FetchAsync(Url, default, handler, PublicDns, maxBytes: 2));
    }

    [Theory]
    [InlineData("ftp://example.com/a.png")]
    [InlineData("https://user:pass@example.com/a.png")]
    [InlineData("http://127.0.0.1/a.png")]
    [InlineData("http://[::ffff:10.0.0.1]/a.png")]
    [InlineData("https://mixed.example.com/a.png")]
    public async Task RejectsUnsafeRedirectBeforeSecondRequest(string location)
    {
        using var handler = new Handler(_ => Redirect(location));
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteImageFetcher.FetchAsync(Url, default, handler,
            (host, token) => host == "mixed.example.com"
                ? Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Loopback })
                : PublicDns(host, token)));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task StopsAfterFiveRedirects()
    {
        using var handler = new Handler(_ => Redirect(Url));
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteImageFetcher.FetchAsync(Url, default, handler, PublicDns));
        Assert.Equal(6, handler.Calls);
    }

    [Fact]
    public async Task AllowsDomainResolvedFakeIpButRejectsLiteralFakeIp()
    {
        using var handler = new Handler(_ => Image());
        var bytes = await RemoteImageFetcher.FetchAsync(Url, default, handler,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("198.18.2.170") }));
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(1, handler.Calls);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            RemoteImageFetcher.FetchAsync("https://198.18.2.170/a.png", default, handler, PublicDns));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task CancellationPreventsNetworkAccess()
    {
        using var handler = new Handler(_ => Image());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RemoteImageFetcher.FetchAsync(Url, new CancellationToken(true), handler, PublicDns));
        Assert.Equal(0, handler.Calls);
    }
}
