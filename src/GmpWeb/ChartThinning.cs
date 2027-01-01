// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App.Views;
using Grt.App.ViewModels;

namespace GmpWeb;

/// <summary>Which of a curve's samples the page gets (the curves were 177 of a state's 239 kB).
/// The engine gives ~2000 per curve, more than the diagram has pixels. Kept: every sample whose leaving out would move a
/// drawn line (the curve's pressure, velocity and energy lines at the layout's pixel scale) by more than
/// <see cref="TolerancePx"/>, the peak pressure's sample, the first and last, every sample next to a missing value, the energy squares' samples, and
/// on the main curve at least one sample per pixel across, so the pointer readout (the nearest sample's own values)
/// and the arrow keys still find one under every pixel. The values sent are the engine's, unchanged.</summary>
public static class ChartThinning
{
    /// <summary>How far, in the diagram's pixels, a line may move where samples are left out.</summary>
    public const double TolerancePx = 0.1;

    /// <summary>The kept sample indices of curve <paramref name="index"/>, ascending; all of them when the layout has no
    /// pixel scale or the curve isn't drawn.</summary>
    public static int[] Keep(ResultsChartLayout l, int index, ChartCurve c, IReadOnlyList<int>? squares)
    {
        int n = c.X.Length;
        var all = Enumerable.Range(0, n).ToArray();
        if (n < 3 || l.X is not { } xr || !(xr.Max > xr.Min)) return all;
        double left = l.Frame?.Left ?? 0, right = l.Frame?.Right ?? l.Width, top = l.Frame?.Top ?? 0, bottom = l.Frame?.Bottom ?? l.Height;
        if (!(right > left) || !(bottom > top)) return all;
        double sx = (right - left) / (xr.Max - xr.Min);

        // the lines drawn from this curve, each at its axis' pixel scale
        var lines = new List<(double[] Y, double Scale)>();
        foreach (var line in l.Lines)
        {
            if (line.Curve != index || line.Quantity is not ("p" or "v" or "e")) continue;   // a trace has its own points
            var (y, r) = line.Quantity switch
            {
                "p" => (c.Pressure, l.Pressure),
                "v" => (c.Velocity, l.Velocity),
                "e" => (c.Energy, l.Energy),
                _ => (c.Energy, l.Energy),
            };
            if (y.Length != n || r is not { } yr || !(yr.Max > yr.Min)) return all;   // not one we know: all
            lines.Add((y, (bottom - top) / (yr.Max - yr.Min)));
        }
        if (lines.Count == 0) return all;

        double Px(int i) => (c.X[i] - xr.Min) * sx;
        bool Finite(int i) => double.IsFinite(c.X[i]) && lines.All(k => double.IsFinite(k.Y[i]));

        var keep = new bool[n];
        keep[0] = keep[n - 1] = true;
        int peak = -1;   // the readout at the peak shows GMP's Pmax, not a neighbour's
        for (int i = 0; i < c.Pressure.Length && i < n; i++)
            if (double.IsFinite(c.Pressure[i]) && (peak < 0 || c.Pressure[i] > c.Pressure[peak])) peak = i;
        if (peak >= 0) keep[peak] = true;
        for (int i = 0; i < n; i++)
            if (!Finite(i)) { keep[i] = true; if (i > 0) keep[i - 1] = true; if (i + 1 < n) keep[i + 1] = true; }
        if (squares != null) foreach (var j in squares) if (j >= 0 && j < n) keep[j] = true;
        if (c.IsMain)
        {
            double last = double.NegativeInfinity;   // the first sample in each pixel column
            for (int i = 0; i < n; i++)
            {
                var px = Math.Floor(Px(i));
                if (double.IsFinite(px) && px != last) { keep[i] = true; last = px; }
            }
        }

        // Douglas–Peucker between each two kept samples: a sample stays when it lies further than the tolerance from the
        // straight piece the page would draw instead, on any of the curve's lines
        var fixedKeep = (bool[])keep.Clone();
        var stack = new Stack<(int A, int B)>();
        for (int a = 0, b = 1; b < n; b++)
            if (fixedKeep[b]) { if (b - a > 1) stack.Push((a, b)); a = b; }
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (!Finite(a) || !Finite(b)) continue;   // a gap's edges are kept; the page draws no line across it
            double worst = TolerancePx; int at = -1;
            for (int i = a + 1; i < b; i++)
                foreach (var (y, s) in lines)
                {
                    var d = Distance(Px(i), y[i] * s, Px(a), y[a] * s, Px(b), y[b] * s);
                    if (d > worst) { worst = d; at = i; }
                }
            if (at < 0) continue;
            keep[at] = true;
            if (at - a > 1) stack.Push((a, at));
            if (b - at > 1) stack.Push((at, b));
        }
        var list = new List<int>(n);
        for (int i = 0; i < n; i++) if (keep[i]) list.Add(i);
        return [.. list];
    }

    /// <summary>The energy squares' sample indices as indices into the kept samples (they are among them).</summary>
    public static IReadOnlyList<int> Renumber(IReadOnlyList<int> squares, int[]? keep)
    {
        if (keep == null) return squares;
        var list = new List<int>(squares.Count);
        foreach (var j in squares)
        {
            int k = Array.BinarySearch(keep, j);
            if (k >= 0) list.Add(k);
        }
        return list;
    }

    /// <summary>The distance from point (x, y) to the segment from (ax, ay) to (bx, by).</summary>
    static double Distance(double x, double y, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
        double t = len > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len, 0, 1) : 0;
        double ex = x - (ax + t * dx), ey = y - (ay + t * dy);
        return Math.Sqrt(ex * ex + ey * ey);
    }
}
