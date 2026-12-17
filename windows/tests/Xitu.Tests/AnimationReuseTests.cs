using Xunit;

namespace Clothesline.Tests;

public class AnimationReuseTests
{
    private sealed class StubView
    {
        public int Steps { get; private set; }
        public bool KeepActive { get; set; } = true;
        public bool ThrowOnStep { get; set; }

        public bool Step(double dt)
        {
            Steps++;
            if (ThrowOnStep) throw new InvalidOperationException("step boom");
            return KeepActive;
        }
    }

    [Fact]
    public void SnapshotIterationAllowsRemovingItemsDuringStep()
    {
        var a = new StubView { KeepActive = false };
        var b = new StubView { KeepActive = true };
        var c = new StubView { KeepActive = false };
        var active = new List<StubView> { a, b, c };
        var buffer = new List<StubView>();

        SnapshotIteration.ForEach(active, buffer, (Active: active, Dt: 1.0 / 60), static (view, state) =>
        {
            if (!view.Step(state.Dt)) state.Active.Remove(view);
        });

        Assert.Equal(1, a.Steps);
        Assert.Equal(1, b.Steps);
        Assert.Equal(1, c.Steps);
        Assert.Equal(new[] { b }, active);
        Assert.Empty(buffer);
    }

    [Fact]
    public void SnapshotIterationClearsBufferWhenActionThrows()
    {
        var a = new StubView();
        var b = new StubView { ThrowOnStep = true };
        var c = new StubView();
        var active = new List<StubView> { a, b, c };
        var buffer = new List<StubView>();

        Assert.Throws<InvalidOperationException>(() =>
            SnapshotIteration.ForEach(active, buffer, 1.0 / 60, static (view, dt) => view.Step(dt)));

        Assert.Equal(1, a.Steps);
        Assert.Equal(1, b.Steps);
        Assert.Equal(0, c.Steps);
        Assert.Empty(buffer);
    }

    [Fact]
    public void SnapshotIterationAllocatesZeroBytesPerTickAfterWarmup()
    {
        var active = Enumerable.Range(0, 12).Select(_ => new StubView()).ToList();
        var buffer = new List<StubView>();

        static void RunTick(List<StubView> src, List<StubView> buf)
        {
            SnapshotIteration.ForEach(src, buf, (Active: src, Dt: 1.0 / 60), static (view, state) =>
            {
                if (!view.Step(state.Dt)) state.Active.Remove(view);
            });
        }

        // Warm up buffer capacity, cached delegate, and JIT
        RunTick(active, buffer);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 120; frame++)
            RunTick(active, buffer);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Empty(buffer);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.15)]
    [InlineData(0.35)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(1.0)]
    public void CaptureFlightTransformMatchesLegacyLayoutCoordinates(double raw)
    {
        var from = new FlightRect(320, 180, 640, 420);
        var to = new FlightRect(90, 24, 136, 98);
        var area = new FlightRect(20, 0, 1020, 680);
        const double tilt = -4.2;
        const double arc = 30;

        var t = CaptureFlightMath.Evaluate(from, to, area, tilt, arc, raw);

        // Compute expected coordinates using legacy Canvas.Left/Top + Card.Width/Height + RotateTransform(0.5, 0)
        var k = CaptureFlightMath.Ease(raw);
        var width = CaptureFlightMath.Lerp(from.Width, to.Width, k);
        var height = CaptureFlightMath.Lerp(from.Height, to.Height, k);
        var cardW = Math.Max(1, width);
        var cardH = Math.Max(1, height);
        var center = CaptureFlightMath.Lerp(from.Left + from.Width / 2, to.Left + to.Width / 2, k);
        var top = CaptureFlightMath.Lerp(from.Top, to.Top, k) - Math.Sin(Math.PI * k) * arc;
        var legacyLeft = center - width / 2 - area.Left;
        var legacyTop = top - area.Top;
        var legacyAngle = tilt * k;

        var baseW = Math.Max(1, to.Width);
        var baseH = Math.Max(1, to.Height);

        var normalizedPoints = new[]
        {
            (0.0, 0.0),
            (0.5, 0.0),
            (1.0, 0.0),
            (0.0, 0.5),
            (1.0, 0.5),
            (0.0, 1.0),
            (0.5, 1.0),
            (1.0, 1.0),
        };

        foreach (var (u, v) in normalizedPoints)
        {
            var expected = ApplyLegacy(u * cardW, v * cardH, cardW / 2, 0, legacyAngle, legacyLeft, legacyTop);
            var actual = ApplyTransformGroup(u * baseW, v * baseH, t);
            Assert.Equal(expected.X, actual.X, precision: 9);
            Assert.Equal(expected.Y, actual.Y, precision: 9);

            // Legacy shadow bounds extend 14 DIP on each side, then drop 6 DIP before rotation.
            var expectedShadow = ApplyLegacy(
                u * (cardW + 28) - 14, v * (cardH + 28) - 14 + 6,
                cardW / 2, 0, legacyAngle, legacyLeft, legacyTop);
            const double blur = CaptureFlightMath.ShadowBlur;
            var x = u * (baseW + 2 * blur) - blur;
            var y = v * (baseH + 2 * blur) - blur;
            var scaledX = t.PivotX + (x - t.PivotX) * t.ShadowScaleX;
            var scaledY = -blur + (y + blur) * t.ShadowScaleY + CaptureFlightMath.ShadowDepth;
            var actualShadow = ApplyLegacy(
                scaledX, scaledY, t.PivotX, t.PivotY, t.Angle, t.TranslateX, t.TranslateY);
            Assert.Equal(expectedShadow.X, actualShadow.X, precision: 9);
            Assert.Equal(expectedShadow.Y, actualShadow.Y, precision: 9);
        }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.25, 0.5)]
    [InlineData(-10.0, 0.0)]
    public void CaptureFlightGuardsZeroAndSubPixelTargetDimensions(double toW, double toH)
    {
        var from = new FlightRect(100, 100, 200, 150);
        var to = new FlightRect(20, 10, toW, toH);
        var area = new FlightRect(0, 0, 400, 400);

        var start = CaptureFlightMath.Evaluate(from, to, area, 3.0, 30, 0);
        var end = CaptureFlightMath.Evaluate(from, to, area, 3.0, 30, 1);

        Assert.True(double.IsFinite(start.ScaleX) && start.ScaleX > 0);
        Assert.True(double.IsFinite(start.ScaleY) && start.ScaleY > 0);
        Assert.Equal(0.5, start.PivotX, precision: 9);
        Assert.Equal(1.0, end.ScaleX, precision: 9);
        Assert.Equal(1.0, end.ScaleY, precision: 9);
        Assert.Equal(1.0, end.ShadowScaleX, precision: 9);
        Assert.Equal(1.0, end.ShadowScaleY, precision: 9);
        Assert.True(double.IsFinite(end.TranslateX) && double.IsFinite(end.TranslateY));
    }

    [Fact]
    public void CaptureFlightChromeStaysZeroUntilThresholdAndAllocatesZeroBytes()
    {
        var from = new FlightRect(300, 200, 500, 300);
        var to = new FlightRect(80, 20, 140, 100);
        var area = new FlightRect(0, 0, 900, 600);

        // Ease(0.4) = 4 * 0.4^3 = 0.256 <= 0.35 -> chrome == 0
        Assert.Equal(0, CaptureFlightMath.Evaluate(from, to, area, 2.5, 30, 0.0).Chrome);
        Assert.Equal(0, CaptureFlightMath.Evaluate(from, to, area, 2.5, 30, 0.4).Chrome);
        Assert.InRange(CaptureFlightMath.Evaluate(from, to, area, 2.5, 30, 0.7).Chrome, 0.001, 0.999);
        Assert.Equal(1, CaptureFlightMath.Evaluate(from, to, area, 2.5, 30, 1.0).Chrome);

        var before = GC.GetAllocatedBytesForCurrentThread();
        double sink = 0;
        for (var i = 0; i <= 100; i++)
        {
            var t = CaptureFlightMath.Evaluate(from, to, area, 2.5, 30, i / 100.0);
            sink += t.ScaleX + t.ShadowScaleX + t.ShadowScaleY + t.TranslateX + t.Chrome;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(double.IsFinite(sink));
        Assert.Equal(0, allocated);
    }

    private static (double X, double Y) ApplyLegacy(
        double x, double y, double pivotX, double pivotY, double angleDeg, double left, double top)
    {
        var (rx, ry) = Rotate(x, y, pivotX, pivotY, angleDeg);
        return (rx + left, ry + top);
    }

    private static (double X, double Y) ApplyTransformGroup(double x, double y, FlightTransform t)
    {
        var sx = t.PivotX + (x - t.PivotX) * t.ScaleX;
        var sy = t.PivotY + (y - t.PivotY) * t.ScaleY;
        var (rx, ry) = Rotate(sx, sy, t.PivotX, t.PivotY, t.Angle);
        return (rx + t.TranslateX, ry + t.TranslateY);
    }

    private static (double X, double Y) Rotate(double x, double y, double cx, double cy, double angleDeg)
    {
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var dx = x - cx;
        var dy = y - cy;
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }
}
