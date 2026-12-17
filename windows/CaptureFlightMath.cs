namespace Clothesline;

internal readonly record struct FlightRect(double Left, double Top, double Width, double Height);

internal readonly record struct FlightTransform(
    double ScaleX,
    double ScaleY,
    double ShadowScaleX,
    double ShadowScaleY,
    double PivotX,
    double PivotY,
    double Angle,
    double TranslateX,
    double TranslateY,
    double Chrome);

/// 截图飞行逐帧变换计算（纯逻辑，供 CaptureFlight 与单测共用）。
internal static class CaptureFlightMath
{
    internal const double ShadowBlur = 14;
    internal const double ShadowDepth = 6;

    public static FlightTransform Evaluate(
        FlightRect from,
        FlightRect to,
        FlightRect area,
        double tilt,
        double arcHeight,
        double raw)
    {
        var k = Ease(raw);
        var width = Lerp(from.Width, to.Width, k);
        var height = Lerp(from.Height, to.Height, k);
        var clampedWidth = Math.Max(1, width);
        var clampedHeight = Math.Max(1, height);
        var baseWidth = Math.Max(1, to.Width);
        var baseHeight = Math.Max(1, to.Height);

        var center = Lerp(from.Left + from.Width / 2, to.Left + to.Width / 2, k);
        var top = Lerp(from.Top, to.Top, k) - Math.Sin(Math.PI * k) * arcHeight;
        var pivotX = baseWidth / 2;

        return new FlightTransform(
            ScaleX: clampedWidth / baseWidth,
            ScaleY: clampedHeight / baseHeight,
            ShadowScaleX: (clampedWidth + 2 * ShadowBlur) / (baseWidth + 2 * ShadowBlur),
            ShadowScaleY: (clampedHeight + 2 * ShadowBlur) / (baseHeight + 2 * ShadowBlur),
            PivotX: pivotX,
            PivotY: 0,
            Angle: tilt * k,
            TranslateX: center - width / 2 + clampedWidth / 2 - pivotX - area.Left,
            TranslateY: top - area.Top,
            Chrome: Smooth(k, 0.35, 1));
    }

    public static double Ease(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    public static double Smooth(double t, double a, double b)
    {
        var u = Math.Clamp((t - a) / (b - a), 0, 1);
        return u * u * (3 - 2 * u);
    }

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
