using Xunit;

namespace Clothesline.Tests;

public class Pr3RegressionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScreenshotAndClipboardKeepDifferentPixelsAtSameDimensions(bool clipboardFirst)
    {
        var imports = new RecentShotImports();
        var first = RecentShotImports.PixelDigest(1, 1, new byte[] { 255, 0, 0, 255 });
        var second = RecentShotImports.PixelDigest(1, 1, new byte[] { 0, 0, 255, 255 });
        imports.Remember(first, clipboardFirst, "first.png", "first-encoding", 1000);

        Assert.Null(imports.Find(second, !clipboardFirst, 1100));
        imports.Remember(second, !clipboardFirst, "second.png", "second-encoding", 1100);

        Assert.Equal("first.png", imports.Find(first, !clipboardFirst, 1200)?.Path);
        Assert.Equal("second.png", imports.Find(second, clipboardFirst, 1200)?.Path);
        Assert.Null(imports.Find(first, clipboardFirst, 1200));
        Assert.Null(imports.Find(first, !clipboardFirst, 1000 + (long)RecentShotImports.Window.TotalMilliseconds));
    }

    [Fact]
    public void WideScreenRestoresAllTwelveInSavedOrder()
    {
        var paths = Enumerable.Range(1, 12).Select(i => $"{i}.png").ToArray();
        var capacity = LineCapacity.ForScreens(new[] { 3840.0, 2560.0 });

        Assert.Equal(paths, LineCapacity.Restore<string>(paths, capacity, (path, _) => path).ToArray());
    }

    [Fact]
    public void RestoreUsesOlderAvailablePhotosToFillCapacity()
    {
        var paths = new[] { "1.png", "2.png", "3.png", "4.png", "offline.png" };

        var restored = LineCapacity.Restore<string>(paths, 3, (path, _) => path == "offline.png" ? null : path);

        Assert.Equal(new[] { "2.png", "3.png", "4.png" }, restored.ToArray());
    }

    [Fact]
    public void ReselectingSavedHotkeyRetriesWhenTheRegistrationIsMissing()
    {
        var saved = HotkeyChord.CaptureDefault;
        var blocked = true;
        var attempts = 0;
        bool Register(HotkeyChord chord)
        {
            Assert.Equal(saved, chord);
            attempts++;
            return !blocked;
        }
        void Unregister() => throw new InvalidOperationException("No registered chord to remove");

        var startup = HotkeyRegistration.Replace(saved, null, Register, Unregister);
        Assert.False(startup.Applied);
        Assert.Null(startup.Registered);

        blocked = false;
        var reselection = HotkeyRegistration.Replace(saved, startup.Registered, Register, Unregister);
        Assert.True(reselection.Applied);
        Assert.Equal<HotkeyChord?>(saved, reselection.Registered);
        Assert.Equal(2, attempts);
    }
}
