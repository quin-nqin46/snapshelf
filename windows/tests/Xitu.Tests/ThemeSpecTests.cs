using Xunit;

namespace Clothesline.Tests;

/// 主题文件在 shared/themes，Windows 和 Linux 共用。这里读仓库里的那份。
public class ThemeSpecTests
{
    private static string ThemesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "shared", "themes");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("找不到 shared/themes");
    }

    private static string Json(string id) => File.ReadAllText(Path.Combine(ThemesDir(), id + ".json"));

    private static ThemeLook Load(string id) => ThemeSpec.Parse(id, Json(id), Json(ThemeSpec.DefaultId));

    public static IEnumerable<object[]> AllThemes() =>
        Directory.GetFiles(ThemesDir(), "*.json").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(AllThemes))]
    public void EveryBuiltinThemeParses(string id)
    {
        Assert.True(ThemeSpec.IsValidId(id));
        var t = Load(id);
        Assert.False(string.IsNullOrWhiteSpace(t.Name));
        Assert.Contains(t.Ends.Style, new[] { "pin", "knot", "none" });
        Assert.Contains(t.Rope.Texture, new[] { "none", "twist" });
        Assert.True(t.Rope.Width > 0);
        Assert.True(t.Clip.Width > 0 && t.Clip.Height > 0);
    }

    [Fact]
    public void PreferredThemesExist()
    {
        foreach (var id in ThemeSpec.PreferredOrder)
            Assert.True(File.Exists(Path.Combine(ThemesDir(), id + ".json")), id);
    }

    [Fact]
    public void AccentStrongMatchesLinux()
    {
        // linux/tools/render-rope.qml 注明 #3D6FE0 的 accent-strong 是 #2C62DD
        Assert.Equal(new Argb(255, 0x2C, 0x62, 0xDD), ThemeSpec.Strengthen(ThemeSpec.ParseColor("#3D6FE0")));
    }

    [Fact]
    public void DefaultThemeIsBlueRopeWithPins()
    {
        var t = Load(ThemeSpec.DefaultId);
        Assert.Equal("pin", t.Ends.Style);
        Assert.Equal(t.AccentStrong, t.Rope.Color);
        Assert.Equal(t.AccentStrong, t.Clip.Color);
        Assert.Equal(22, t.Frame.PadBottom);
    }

    [Fact]
    public void FallbackMatchesPolaroidBlueFile()
    {
        var file = Load(ThemeSpec.DefaultId);
        var fallback = ThemeSpec.Parse(ThemeSpec.DefaultId, ThemeSpec.FallbackJson);
        Assert.Equal(file.Rope, fallback.Rope);
        Assert.Equal(file.Ends, fallback.Ends);
        Assert.Equal(file.Clip, fallback.Clip);
        Assert.Equal(file.Frame, fallback.Frame);
        Assert.Equal(file.Hint, fallback.Hint);
        Assert.Equal(file.GalleryBg, fallback.GalleryBg);
        Assert.Equal(file.Gallery, fallback.Gallery);
    }

    [Fact]
    public void RedRopeLooksLikeTheOldWindowsRope()
    {
        // 换主题之前 Windows 写死的样子（Theme.cs / Layout.cs / Clothespin）
        var t = Load("red-rope");
        Assert.Equal(new Argb(255, 0xB5, 0x30, 0x2A), t.Rope.Color);
        Assert.Equal(2.5, t.Rope.Width);
        Assert.Equal("knot", t.Ends.Style);
        Assert.Equal(90, t.Ends.Inset);
        Assert.Equal(14, t.Ends.Radius);
        Assert.Equal(new Argb(255, 0xC8, 0xA5, 0x7A), t.Clip.Color);
        Assert.Equal(new Argb(255, 0x94, 0x74, 0x4C), t.Clip.Border);
        Assert.Equal(10, t.Clip.Width);
        Assert.Equal(28, t.Clip.Height);
        Assert.Equal(9.5, t.Clip.Above);
        Assert.Equal(16, t.FrameTop);   // 老的 Clothespin.HeightDip - 12
        Assert.Equal(5, t.Frame.PadLeft);
        Assert.Equal(10, t.Frame.Radius);
        Assert.Equal(6, t.Frame.PhotoRadius);
        Assert.True(t.Clip.Highlight.IsTransparent);
    }

    [Fact]
    public void MissingAndBadFieldsFallBackToTemplate()
    {
        var t = ThemeSpec.Parse("x", """{ "name": "  ", "rope": { "color": "not-a-color", "width": "4" }, "ends": { "style": "weird" } }""");
        var d = ThemeSpec.Parse("x", ThemeSpec.FallbackJson);
        Assert.Equal(d.Name, t.Name);
        Assert.Equal(d.Rope.Color, t.Rope.Color);
        Assert.Equal(4, t.Rope.Width);
        Assert.Equal("pin", t.Ends.Style);
        Assert.Equal(d.Clip, t.Clip);
    }

    [Fact]
    public void EmptyBorderMeansNone()
    {
        var t = ThemeSpec.Parse("x", """{ "clip": { "border": "" }, "hint": { "border": "" } }""");
        Assert.True(t.Clip.Border.IsTransparent);
        Assert.True(t.Hint.Border.IsTransparent);
    }

    [Fact]
    public void NonObjectThrows()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ThemeSpec.Parse("x", "[1,2]"));
    }

    [Theory]
    [InlineData("#3D6FE0", 255, 0x3D, 0x6F, 0xE0)]
    [InlineData("#803D6FE0", 0x80, 0x3D, 0x6F, 0xE0)]   // 和 Qt 一样 alpha 在前
    [InlineData("rgba(20,30,60,0.20)", 51, 20, 30, 60)]
    [InlineData("rgb(1, 2, 3)", 255, 1, 2, 3)]
    public void ParseColor(string s, int a, int r, int g, int b)
    {
        Assert.Equal(new Argb((byte)a, (byte)r, (byte)g, (byte)b), ThemeSpec.ParseColor(s));
    }

    [Theory]
    [InlineData("polaroid-blue", true)]
    [InlineData("my_theme-2", true)]
    [InlineData("../etc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IdValidation(string? id, bool ok)
    {
        Assert.Equal(ok, ThemeSpec.IsValidId(id));
    }

    [Fact]
    public void LuminanceAndContrastHelpersMatchWcag()
    {
        var black = ThemeSpec.ParseColor("#000000");
        var white = ThemeSpec.ParseColor("#FFFFFF");
        Assert.Equal(0.0, ThemeSpec.RelativeLuminance(black), precision: 4);
        Assert.Equal(1.0, ThemeSpec.RelativeLuminance(white), precision: 4);
        Assert.Equal(21.0, ThemeSpec.ContrastRatio(white, black), precision: 4);

        var caelestiaBg = ThemeSpec.ParseColor("#0C0E12");
        Assert.True(ThemeSpec.RelativeLuminance(caelestiaBg) < ThemeSpec.DarkSurfaceThreshold);
        Assert.InRange(ThemeSpec.ContrastRatio(ThemeSpec.ParseColor("#2E3440"), caelestiaBg), 1.5, 1.6);
        Assert.InRange(ThemeSpec.ContrastRatio(ThemeSpec.ParseColor("#E1E5EF"), caelestiaBg), 15.2, 15.4);
    }

    [Theory]
    [InlineData("polaroid-blue")]
    [InlineData("graphite")]
    [InlineData("linen")]
    [InlineData("red-rope")]
    public void LightThemesKeepExistingGalleryColors(string id)
    {
        var t = Load(id);
        Assert.True(ThemeSpec.RelativeLuminance(t.GalleryBg) >= ThemeSpec.DarkSurfaceThreshold);
        Assert.Equal(t.GalleryBg, t.Gallery.Bg);
        Assert.Equal(ThemeSpec.ParseColor("#2E3440"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#B5302A"), t.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#8A8478"), t.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#EFDDD6"), t.Gallery.SelectedBg);
        Assert.Equal(ThemeSpec.ParseColor("#F0E9DC"), t.Gallery.HoverBg);
        Assert.Equal(ThemeSpec.ParseColor("#E3DAC8"), t.Gallery.Rule);
        Assert.Equal(t.Frame.Paper, t.Gallery.CardBg);
        Assert.Equal(ThemeSpec.ParseColor("#E8E0D4"), t.Gallery.CardPlaceBg);
        Assert.Equal(t.Gallery.Muted, t.Gallery.CardMuted);
    }

    [Fact]
    public void CaelestiaResolvesHighContrastDarkGalleryPalette()
    {
        var t = Load("caelestia");
        Assert.True(ThemeSpec.RelativeLuminance(t.GalleryBg) < ThemeSpec.DarkSurfaceThreshold);
        Assert.Equal(ThemeSpec.ParseColor("#0C0E12"), t.Gallery.Bg);
        Assert.Equal(ThemeSpec.ParseColor("#E1E5EF"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#AFC9EB"), t.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#B2B6BE"), t.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#1F252E"), t.Gallery.HoverBg);
        Assert.Equal(ThemeSpec.ParseColor("#262D38"), t.Gallery.SelectedBg);
        Assert.Equal(ThemeSpec.ParseColor("#2B313B"), t.Gallery.Rule);
        Assert.Equal(t.Frame.Paper, t.Gallery.CardBg);
        Assert.Equal(ThemeSpec.ParseColor("#2B313B"), t.Gallery.CardPlaceBg);
        Assert.Equal(t.Gallery.Muted, t.Gallery.CardMuted);
        Assert.True(ThemeSpec.ContrastRatio(t.Gallery.CardMuted, t.Frame.Paper) >= 4.5);

        foreach (var surface in new[] { t.GalleryBg, t.Gallery.HoverBg, t.Gallery.SelectedBg })
        {
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Fg, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Link, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Muted, surface) >= 4.5);
        }
    }

    [Theory]
    [MemberData(nameof(AllThemes))]
    public void EveryBuiltinThemeMeetsGalleryContrast(string id)
    {
        var t = Load(id);
        Assert.Equal(t.GalleryBg, t.Gallery.Bg);
        var isDark = ThemeSpec.RelativeLuminance(t.GalleryBg) < ThemeSpec.DarkSurfaceThreshold;
        foreach (var surface in new[] { t.GalleryBg, t.Gallery.HoverBg, t.Gallery.SelectedBg })
        {
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Fg, surface) >= 4.5, $"{id} Fg contrast failed");
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Link, surface) >= 4.5, $"{id} Link contrast failed");
            if (isDark)
                Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Muted, surface) >= 4.5, $"{id} Muted contrast failed");
        }
    }

    [Fact]
    public void CustomDarkThemeFallsBackWhenHintOrAccentHasLowContrast()
    {
        var json = """
            {
              "name": "Custom Dark Low Contrast",
              "accent": "#3D6FE0",
              "frame": { "paper": "#161A1F" },
              "hint": { "bg": "#161A1F", "fg": "#2E3440", "border": "" },
              "gallery": { "bg": "#101318" }
            }
            """;
        var t = ThemeSpec.Parse("custom-dark-fallback", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#E1E5EF"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#AFC9EB"), t.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#B2B6BE"), t.Gallery.Muted);
        foreach (var surface in new[] { t.GalleryBg, t.Gallery.HoverBg, t.Gallery.SelectedBg })
        {
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Fg, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Link, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Muted, surface) >= 4.5);
        }
    }

    [Fact]
    public void CustomDarkThemePreservesHighContrastHintAndAccent()
    {
        var json = """
            {
              "name": "Custom Dark High Contrast",
              "accent": "#80CBC4",
              "frame": { "paper": "#161A1F" },
              "hint": { "bg": "#161A1F", "fg": "#F4F6FA", "border": "" },
              "gallery": { "bg": "#101318" }
            }
            """;
        var t = ThemeSpec.Parse("custom-dark-custom", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#F4F6FA"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#80CBC4"), t.Gallery.Link);
        foreach (var surface in new[] { t.GalleryBg, t.Gallery.HoverBg, t.Gallery.SelectedBg })
        {
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Fg, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Link, surface) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Muted, surface) >= 4.5);
        }
    }

    [Theory]
    [InlineData("#101318", "#FFFFFF", "#E8E0D4")]
    [InlineData("#FFFFFF", "#161A1F", "#2B313B")]
    [InlineData("#747474", "#757575", "#2B313B")]
    [InlineData("#767676", "#787878", "#E8E0D4")]
    public void CustomGalleryAndCardContrastFollowTheirOwnSurfaces(string bg, string paper, string placeholder)
    {
        var json = $$"""
            {
              "gallery": { "bg": "{{bg}}" },
              "frame": { "paper": "{{paper}}" },
              "hint": { "fg": "#80FFFFFF" },
              "accent": "#80777777"
            }
            """;
        var t = ThemeSpec.Parse("mixed", json, Json(ThemeSpec.DefaultId));
        var g = t.Gallery;
        Assert.Equal(ThemeSpec.ParseColor(bg), g.Bg);
        Assert.Equal(t.Frame.Paper, g.CardBg);
        Assert.Equal(ThemeSpec.ParseColor(placeholder), g.CardPlaceBg);
        Assert.True(ThemeSpec.ContrastRatio(g.CardMuted, g.CardBg) >= 4.5);
        foreach (var color in new[] { g.Fg, g.Link, g.Muted })
        {
            Assert.Equal(byte.MaxValue, color.A);
            foreach (var surface in new[] { g.Bg, g.HoverBg, g.SelectedBg })
                Assert.True(ThemeSpec.ContrastRatio(color, surface) >= 4.5);
        }
    }

    [Fact]
    public void TranslucentPaperUsesVisibleCardColor()
    {
        var json = """
            { "gallery": { "bg": "#000000" }, "frame": { "paper": "#40FFFFFF" } }
            """;
        var t = ThemeSpec.Parse("translucent", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#40FFFFFF"), t.Frame.Paper);
        Assert.Equal(ThemeSpec.ParseColor("#404040"), t.Gallery.CardBg);
        Assert.True(ThemeSpec.ContrastRatio(t.Gallery.CardMuted, t.Gallery.CardBg) >= 4.5);
    }

    [Fact]
    public void ExplicitGalleryRolesOverrideLightDerivation()
    {
        var json = """
            {
              "gallery": {
                "bg": "#FAF8FF",
                "fg": "#191B23",
                "muted": "#434654",
                "primary": "#2557D6",
                "hover": "#F3F3FE",
                "selected": "#E8E7F2",
                "outline": "#C3C5D7",
                "card": "#FFFFFF",
                "cardMuted": "#434654",
                "danger": "#BA1A1A"
              }
            }
            """;
        var t = ThemeSpec.Parse("roles", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#191B23"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#434654"), t.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#2557D6"), t.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#F3F3FE"), t.Gallery.HoverBg);
        Assert.Equal(ThemeSpec.ParseColor("#E8E7F2"), t.Gallery.SelectedBg);
        Assert.Equal(ThemeSpec.ParseColor("#C3C5D7"), t.Gallery.Rule);
        Assert.Equal(ThemeSpec.ParseColor("#FFFFFF"), t.Gallery.CardBg);
        Assert.Equal(ThemeSpec.ParseColor("#434654"), t.Gallery.CardMuted);
        Assert.Equal(ThemeSpec.ParseColor("#BA1A1A"), t.Gallery.Danger);
    }

    [Fact]
    public void TranslucentGalleryCardOverrideBlendsOverBackground()
    {
        var json = """
            { "gallery": { "bg": "#000000", "card": "#40FFFFFF", "hover": "#80FFFFFF" } }
            """;
        var t = ThemeSpec.Parse("translucent-card", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#404040"), t.Gallery.CardBg);
        Assert.Equal(ThemeSpec.ParseColor("#808080"), t.Gallery.HoverBg);
    }

    [Fact]
    public void LowContrastExplicitGalleryRolesFallBackToDerived()
    {
        var json = """
            {
              "gallery": {
                "bg": "#FAF8FF",
                "fg": "#FFFFFF",
                "primary": "#FFFFFF",
                "muted": "#FFFFFF",
                "card": "#FFFFFF",
                "cardMuted": "#FFFFFF",
                "hover": "#FFFFFF",
                "selected": "#FFFFFF"
              }
            }
            """;
        var t = ThemeSpec.Parse("bad-roles", json, Json(ThemeSpec.DefaultId));
        Assert.Equal(ThemeSpec.ParseColor("#2E3440"), t.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#B5302A"), t.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#655F55"), t.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#655F55"), t.Gallery.CardMuted);
    }

    [Fact]
    public void CobaltThemesCarryMaterialGalleryRoles()
    {
        var light = Load("cobalt");
        Assert.Equal(ThemeSpec.ParseColor("#FAF8FF"), light.Gallery.Bg);
        Assert.Equal(ThemeSpec.ParseColor("#191B23"), light.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#434654"), light.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#2557D6"), light.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#F3F3FE"), light.Gallery.HoverBg);
        Assert.Equal(ThemeSpec.ParseColor("#E8E7F2"), light.Gallery.SelectedBg);
        Assert.Equal(ThemeSpec.ParseColor("#C3C5D7"), light.Gallery.Rule);
        Assert.Equal(ThemeSpec.ParseColor("#BA1A1A"), light.Gallery.Danger);

        var dark = Load("cobalt-dark");
        Assert.Equal(ThemeSpec.ParseColor("#11131A"), dark.Gallery.Bg);
        Assert.Equal(ThemeSpec.ParseColor("#E2E1EC"), dark.Gallery.Fg);
        Assert.Equal(ThemeSpec.ParseColor("#C3C5D7"), dark.Gallery.Muted);
        Assert.Equal(ThemeSpec.ParseColor("#B5C4FF"), dark.Gallery.Link);
        Assert.Equal(ThemeSpec.ParseColor("#1E1F27"), dark.Gallery.HoverBg);
        Assert.Equal(ThemeSpec.ParseColor("#282A32"), dark.Gallery.SelectedBg);
        Assert.Equal(ThemeSpec.ParseColor("#434654"), dark.Gallery.Rule);
        Assert.Equal(ThemeSpec.ParseColor("#FFB4AB"), dark.Gallery.Danger);

        foreach (var t in new[] { light, dark })
        {
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.Danger, t.Gallery.Bg) >= 4.5);
            Assert.True(ThemeSpec.ContrastRatio(t.Gallery.CardMuted, t.Gallery.CardBg) >= 4.5);
        }
    }
}
