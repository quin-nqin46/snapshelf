using System.Text.Json;
using Xunit;

namespace Clothesline.Tests;

public class DesignTokensTests
{
    [Fact]
    public void EmbeddedScaleMatchesFallbackAndGalleryMappings()
    {
        using var stream = typeof(DesignTokens).Assembly.GetManifestResourceStream("design-tokens.json");
        Assert.NotNull(stream);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var tokens = DesignTokens.Current;
        var fallback = DesignTokens.Parse(null);
        Assert.Equal(9, tokens.Typography.Count);
        Assert.Equal(9, root.GetProperty("typography").EnumerateObject().Count());
        foreach (var (key, style) in tokens.Typography)
        {
            var raw = root.GetProperty("typography").GetProperty(key);
            Assert.Equal(raw.GetProperty("role").GetString(), style.Role);
            Assert.Equal(raw.GetProperty("fontSize").GetInt32(), style.FontSize);
            Assert.Equal(raw.GetProperty("fontWeight").GetInt32(), style.FontWeight);
            Assert.Equal(raw.GetProperty("lineHeight").GetInt32(), style.LineHeight);
            Assert.Equal(raw.GetProperty("letterSpacing").GetDouble(), style.LetterSpacing);
            Assert.Equal(root.GetProperty("fonts").GetProperty(style.Role).GetString(), tokens.Fonts[style.Role]);
            Assert.Equal(fallback.Typography[key], style);
            Assert.InRange(style.LineHeight, style.FontSize, 80);
        }
        Assert.Equal("Red Hat Mono", tokens.Fonts[tokens.Typography["label-sm"].Role]);
        Assert.Equal(new SpacingScale(4, 8, 12, 16, 24, 32), tokens.Spacing);
        Assert.Equal(16, tokens.Rounded.Card);
        Assert.Equal(12, tokens.Rounded.Thumbnail);
        Assert.Equal(13d, tokens.Rounded.Pill(26));
        Assert.Same(tokens.Motion, Motion.Gallery);
        Assert.Equal(new MotionDurations(120, 220, 160), Motion.Gallery);
        Assert.Equal(fallback.Motion, tokens.Motion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"fonts":[],"typography":42,"rounded":null,"motion":false}""")]
    public void InvalidDocumentOrGroupsUseDefaults(string? json)
    {
        var tokens = DesignTokens.Parse(json);
        Assert.Equal(9, tokens.Typography.Count);
        Assert.Equal("Alatsi", tokens.Fonts["display"]);
        Assert.Equal(new TextStyle("display", 24, 400, 32, -0.25), tokens.Typography["headline-lg"]);
        Assert.Equal(new RadiusScale(4, 8, 12, 16, 24), tokens.Rounded);
        Assert.Equal(new MotionDurations(120, 220, 160), tokens.Motion);
    }

    [Fact]
    public void InvalidFieldsDoNotDiscardValidSiblings()
    {
        var tokens = DesignTokens.Parse("""
            {
              "fonts": {"display":"  ", "body":" Test Sans ", "mono":"a,b"},
              "typography": {
                "headline-lg": {"role":[], "fontSize":36, "lineHeight":8, "letterSpacing":-3},
                "label-md": {"role":"mono", "fontSize":"13", "fontWeight":501, "letterSpacing":0.5}
              },
              "rounded": {"lg":20, "md":-1, "sm":true, "xl":65},
              "spacing": {"sm":10, "md":16, "lg":0},
              "motion": {"state-change":false, "surface-enter":300, "surface-exit":1001}
            }
            """);
        Assert.Equal("Test Sans", tokens.Fonts["body"]);
        Assert.Equal("Red Hat Mono", tokens.Fonts["mono"]);
        Assert.Equal("Alatsi", tokens.Fonts["display"]);
        Assert.Equal(new TextStyle("display", 36, 400, 36, -0.25), tokens.Typography["headline-lg"]);
        Assert.Equal(new TextStyle("mono", 12, 500, 16, 0.5), tokens.Typography["label-md"]);
        Assert.Equal(new RadiusScale(4, 8, 12, 20, 24), tokens.Rounded);
        Assert.Equal(20, tokens.Rounded.Card);
        Assert.Equal(new SpacingScale(4, 8, 16, 16, 24, 32), tokens.Spacing);
        Assert.Equal(new MotionDurations(120, 300, 160), tokens.Motion);
    }
}
