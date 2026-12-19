using System.IO;
using System.Text.Json;

namespace Clothesline;

internal sealed record TextStyle(string Role, int FontSize, int FontWeight, int LineHeight, double LetterSpacing);
internal sealed record SpacingScale(int Xs, int Sm, int Md, int Lg, int Xl, int Xxl);
internal sealed record RadiusScale(int Sm, int Default, int Md, int Lg, int Xl)
{
    public int Card => Lg;
    public int Thumbnail => Md;
    // full (9999) 按控件的实际高度折算。
    public double Pill(double height) => height / 2;
}
internal sealed record MotionDurations(int StateChange, int SurfaceEnter, int SurfaceExit);

/// 逻辑像素在 WPF 中直接用 DIP。范围与 linux/xitu_lib/design_tokens.py 一致。
internal sealed class DesignTokens
{
    public static DesignTokens Current { get; } = Load();

    public IReadOnlyDictionary<string, string> Fonts { get; }
    public IReadOnlyDictionary<string, TextStyle> Typography { get; }
    public SpacingScale Spacing { get; }
    public RadiusScale Rounded { get; }
    public MotionDurations Motion { get; }

    private static DesignTokens Load()
    {
        using var stream = typeof(DesignTokens).Assembly.GetManifestResourceStream("design-tokens.json");
        if (stream == null) return new(default);
        try
        {
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (IOException) { return new(default); }
    }

    internal static DesignTokens Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(default);
        try
        {
            using var doc = JsonDocument.Parse(json);
            return new(doc.RootElement);
        }
        catch (JsonException) { return new(default); }
    }

    private static JsonElement Field(JsonElement obj, string key)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) ? field : default;

    private static int Integer(JsonElement obj, string key, int fallback, int min, int max, int step = 1)
    {
        var field = Field(obj, key);
        return field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var value)
            && value >= min && value <= max && value % step == 0 ? value : fallback;
    }

    private DesignTokens(JsonElement root)
    {
        string Family(string role, string fallback)
        {
            var field = Field(Field(root, "fonts"), role);
            var name = field.ValueKind == JsonValueKind.String ? field.GetString() : null;
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 80
                && !name.Any(c => c < ' ' || c == ',' || c == '#') ? name.Trim() : fallback;
        }
        Fonts = new Dictionary<string, string>
        {
            ["display"] = Family("display", "Alatsi"),
            ["body"] = Family("body", "Instrument Sans"),
            ["mono"] = Family("mono", "Red Hat Mono"),
        };

        var styles = new Dictionary<string, TextStyle>();
        void Style(string key, string role, int size, int weight, int height, double tracking)
        {
            var style = Field(Field(root, "typography"), key);
            var font = Field(style, "role");
            if (font.ValueKind == JsonValueKind.String && font.GetString() is string r && Fonts.ContainsKey(r))
                role = r;
            size = Integer(style, "fontSize", size, 8, 48);
            var spacing = Field(style, "letterSpacing");
            if (spacing.ValueKind == JsonValueKind.Number && spacing.TryGetDouble(out var value) && value is >= -2 and <= 4)
                tracking = value;
            styles[key] = new(role, size, Integer(style, "fontWeight", weight, 100, 900, 100),
                Integer(style, "lineHeight", Math.Max(height, size), size, 80), tracking);
        }
        Style("headline-lg", "display", 24, 400, 32, -0.25);
        Style("headline-sm", "display", 20, 400, 28, 0);
        Style("title-md", "body", 16, 600, 24, 0);
        Style("title-sm", "body", 14, 600, 20, 0.1);
        Style("body-md", "body", 14, 400, 20, 0.1);
        Style("body-sm", "body", 12, 400, 16, 0.2);
        Style("label-lg", "body", 14, 500, 20, 0.1);
        Style("label-md", "body", 12, 500, 16, 0.3);
        Style("label-sm", "mono", 12, 500, 16, 0.2);
        Typography = styles;

        int Gap(string key, int fallback) => Integer(Field(root, "spacing"), key, fallback, 4, 64, 4);
        Spacing = new(Gap("xs", 4), Gap("sm", 8), Gap("md", 12), Gap("lg", 16), Gap("xl", 24), Gap("2xl", 32));
        int Radius(string key, int fallback) => Integer(Field(root, "rounded"), key, fallback, 0, 64);
        Rounded = new(Radius("sm", 4), Radius("default", 8), Radius("md", 12), Radius("lg", 16), Radius("xl", 24));
        int Ms(string key, int fallback) => Integer(Field(root, "motion"), key, fallback, 1, 1000);
        Motion = new(Ms("state-change", 120), Ms("surface-enter", 220), Ms("surface-exit", 160));
    }
}

// 纯时长映射不依赖 WPF，可与主题解析一起测试。
internal static partial class Motion
{
    public static MotionDurations Gallery => DesignTokens.Current.Motion;
}
