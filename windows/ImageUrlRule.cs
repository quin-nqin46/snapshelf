using System.Text.RegularExpressions;

namespace Clothesline;

internal enum ImageUrlKind { Http, Data, XPhoto }
internal readonly record struct ParsedImageUrl(ImageUrlKind Kind, string Value, string? MediaType = null);

internal static class ImageUrlRule
{
    private static bool IsRaster(string type) => type.ToLowerInvariant() is
        "png" or "jpeg" or "jpg" or "webp" or "gif" or "bmp" or "tif" or "tiff" or "avif";

    public static bool TryParse(string? raw, out ParsedImageUrl parsed)
    {
        parsed = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        const string prefix = "data:image/";
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var comma = text.IndexOf(',');
            if (comma < 0 || comma == text.Length - 1 ||
                text.Length - comma - 1 > (ImageLimits.MaxEncodedBytes + 2) / 3 * 4) return false;
            var header = text.AsSpan(prefix.Length, comma - prefix.Length);
            var separator = header.IndexOf(';');
            if (separator < 1) return false;
            var subtype = header[..separator].ToString().ToLowerInvariant();
            if (!IsRaster(subtype)) return false;
            header = header[(separator + 1)..];
            while ((separator = header.IndexOf(';')) >= 0)
            {
                var parameter = header[..separator];
                var eq = parameter.IndexOf('=');
                if (eq <= 0 || eq == parameter.Length - 1) return false;
                foreach (var c in parameter)
                    if (char.IsWhiteSpace(c)) return false;
                header = header[(separator + 1)..];
            }
            if (!header.Equals("base64", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var c in text.AsSpan(comma + 1))
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '=')) return false;
            parsed = new(ImageUrlKind.Data, text[(comma + 1)..], "image/" + subtype);
            return true;
        }
        if (text.Length > 4096 || text.Any(char.IsWhiteSpace) ||
            !(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
              text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || !IsHttp(uri))
            return false;
        if (uri.Host.ToLowerInvariant() is "x.com" or "www.x.com" or "mobile.x.com"
            or "twitter.com" or "www.twitter.com" or "mobile.twitter.com"
            or "fxtwitter.com" or "vxtwitter.com" or "fixupx.com" or "fixvx.com")
        {
            if (TryParseXPhotoSpec(uri.AbsolutePath[1..], out var user, out var tweetId, out var index))
            {
                parsed = new(ImageUrlKind.XPhoto, $"{user}/status/{tweetId}/photo/{index}");
                return true;
            }
        }
        if (!LooksLikeImage(uri)) return false;
        parsed = new(ImageUrlKind.Http, text);
        return true;
    }

    private static readonly Regex XPhotoSpec = new(
        @"^([A-Za-z0-9_]{1,30})/status/([0-9]{1,25})/photo/([1-4])/?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TryParseXPhotoSpec(string spec, out string user, out string tweetId, out int index)
    {
        user = tweetId = "";
        index = 0;
        var match = XPhotoSpec.Match(spec);
        if (!match.Success) return false;
        user = match.Groups[1].Value;
        tweetId = match.Groups[2].Value;
        index = match.Groups[3].Value[0] - '0';
        return true;
    }

    internal static bool IsHttp(Uri uri) => uri.IsAbsoluteUri && uri.Scheme is "http" or "https"
        && uri.Host.Length > 0 && string.IsNullOrEmpty(uri.UserInfo);

    private static bool LooksLikeImage(Uri uri)
    {
        var path = uri.AbsolutePath;
        var file = path[(path.LastIndexOf('/') + 1)..];
        static bool HasSuffix(string name)
        {
            var dot = name.LastIndexOf('.');
            return dot >= 0 && IsRaster(name[(dot + 1)..]);
        }
        var marker = file.IndexOfAny([':', '!', '@']);
        if (HasSuffix(file) || (marker >= 0 && HasSuffix(file[..marker]))) return true;

        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            var pair = part.Split('=', 2);
            var key = pair[0].ToLowerInvariant();
            if (key.StartsWith("imageview2", StringComparison.Ordinal) ||
                key.StartsWith("imagemogr2", StringComparison.Ordinal)) return true;
            if (pair.Length != 2) continue;
            var value = SafeUnescape(pair[1]);
            if (key == "x-oss-process" && value.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return true;
            if (key is "format" or "wx_fmt" or "fm" or "ext" or "img_format" && IsRaster(value.Trim('.'))) return true;
        }
        return false;
    }

    private static string SafeUnescape(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }

    public static bool TryDecodeDataImage(string base64Payload, out byte[] bytes, int maxBytes = ImageLimits.MaxEncodedBytes)
    {
        bytes = [];
        if (maxBytes <= 0 || base64Payload.Length > (maxBytes + 2L) / 3 * 4) return false;
        try
        {
            var decoded = Convert.FromBase64String(base64Payload);
            if (!ImageLimits.IsValidByteCount(decoded.Length, maxBytes)) return false;
            bytes = decoded;
            return true;
        }
        catch (FormatException) { return false; }
    }
}
