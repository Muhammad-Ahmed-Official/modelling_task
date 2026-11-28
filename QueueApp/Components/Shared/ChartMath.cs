using System.Globalization;

namespace QueueApp.Components.Shared;

/// Small helpers shared by the SVG chart components.
public static class ChartMath
{
    /// SVG number: invariant culture, 2 decimals max.
    public static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// Tick step of 1, 2 or 5 × 10ⁿ so that there are at most ~`ticks` ticks up to `max`.
    public static double NiceStep(double max, int ticks)
    {
        double raw = max / ticks, p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1.0, 2, 5, 10 }) if (m * p >= raw) return m * p;
        return 10 * p;
    }

    /// Bar path with only the top (data end) corners rounded; the base sits flat on the axis.
    public static string TopRounded(double x, double y, double w, double h)
    {
        double r = Math.Min(4, Math.Min(w / 2, h));
        return $"M{F(x)},{F(y + h)} V{F(y + r)} Q{F(x)},{F(y)} {F(x + r)},{F(y)} " +
               $"H{F(x + w - r)} Q{F(x + w)},{F(y)} {F(x + w)},{F(y + r)} V{F(y + h)} Z";
    }
}
