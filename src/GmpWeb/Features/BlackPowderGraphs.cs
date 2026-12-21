// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Text;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's BlackPowderGraphsWindow over the calculator (BNP1): Kolbe's result at the top, then pressure over time,
/// pressure over travel and velocity over travel stacked, each from 0 to its largest x and to 1.05 × its largest y, the
/// line 2 px in the results diagram's pressure or velocity colour with the left axis title in that colour. The server
/// draws the graphs (BlackPowderGraphs' numbers, the lines thinned to the pixel columns with each column's extremes
/// kept); js/bpgraphs.js puts the pointer's step on all three with GMP's t x v p readout under them.</summary>
sealed class BlackPowderGraphsTool : ITool
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const double W = 720, PlotH = 270, L = 70, R = 18, T = 12, B = 46;

    readonly BlackPowderTool _calc;
    readonly PresetColours _k;
    readonly double _text;

    public BlackPowderGraphsTool(ToolContext c)
    {
        _calc = c.App.Tools.Find(c.Arg("tool") ?? "") as BlackPowderTool
            ?? throw new ToolError("The Black Powder Calculator is closed; open it again.");
        _k = c.App.Colours(c.Arg("theme"));
        _text = c.TextScale;
    }

    public string Title => Strings.Plain("BlackPowder_GraphsTitle");
    public bool Wide => true;
    public string? Help => "doku:bpcalculator";

    public IReadOnlyList<ToolRow> Rows()
    {
        var vm = _calc.Vm;
        var g = vm.KolbeTrace is { } trace ? new BlackPowderGraphs(trace, vm.Units()) : null;
        return [ToolRow.Note(vm.KolbeText), ToolRow.Svg(Svg(g, vm.Units()))];
    }

    public IReadOnlyList<ToolAction> Actions() => [Extras.Close("BlackPowder_Close")];
    public void Set(string key, ToolInput input) { }
    public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);

    static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);
    static string G(double v) => v.ToString("G6", Inv);

    /// <summary>The three graphs as one svg, with the run for the page's pointer in data-bp: per graph its plot box
    /// and axis maxima, the steps' t, x, p and v and the readout's unit symbols.</summary>
    string Svg(BlackPowderGraphs? g, UnitSet units)
    {
        string bg = _k.Hex("color_diagram_bg"), data = _k.Hex("color_diagram_bg_diagram"), grid = _k.Hex("color_diagram_light_div"),
            ink = _k.Hex("color_diagram_text"), pre = _k.Hex("color_diagram_pressure"), vel = _k.Hex("color_diagram_velocity");
        double fs = 12 * _text, H = PlotH * 3;
        var b = new StringBuilder();
        var plots = new List<string>();
        void Graph(int k, double[]? xs, double[]? ys, string? xLabel, string? yLabel, string line)
        {
            double top = k * PlotH, l = L, t = top + T, w = W - L - R, h = PlotH - T - B;
            b.Append(Inv, $"<rect x=\"0\" y=\"{N(top)}\" width=\"{N(W)}\" height=\"{N(PlotH)}\" fill=\"{bg}\"/>");
            b.Append(Inv, $"<rect x=\"{N(l)}\" y=\"{N(t)}\" width=\"{N(w)}\" height=\"{N(h)}\" fill=\"{data}\"/>");
            double xMax = xs is { Length: > 0 } ? xs.Max() : 1, yMax = ys is { Length: > 0 } ? ys.Max() * 1.05 : 1;
            if (!(xMax > 0)) xMax = 1;
            if (!(yMax > 0)) yMax = 1;
            double X(double v) => l + v / xMax * w;
            double Y(double v) => t + h - v / yMax * h;
            foreach (var v in Ticks(xMax))
            {
                var px = Math.Round(X(v)) + .5;
                b.Append(Inv, $"<line x1=\"{N(px)}\" y1=\"{N(t)}\" x2=\"{N(px)}\" y2=\"{N(t + h)}\" stroke=\"{grid}\"/>");
                b.Append(Inv, $"<text x=\"{N(px)}\" y=\"{N(t + h + 4 + fs)}\" fill=\"{ink}\" text-anchor=\"middle\">{Label(v, xMax)}</text>");
            }
            foreach (var v in Ticks(yMax))
            {
                var py = Math.Round(Y(v)) + .5;
                b.Append(Inv, $"<line x1=\"{N(l)}\" y1=\"{N(py)}\" x2=\"{N(l + w)}\" y2=\"{N(py)}\" stroke=\"{grid}\"/>");
                b.Append(Inv, $"<text x=\"{N(l - 5)}\" y=\"{N(py + fs * .35)}\" fill=\"{ink}\" text-anchor=\"end\">{Label(v, yMax)}</text>");
            }
            b.Append(Inv, $"<rect x=\"{N(l + .5)}\" y=\"{N(t + .5)}\" width=\"{N(w - 1)}\" height=\"{N(h - 1)}\" fill=\"none\" stroke=\"{ink}\"/>");
            b.Append(Inv, $"<text x=\"{N(l + w / 2)}\" y=\"{N(top + PlotH - 8)}\" fill=\"{ink}\" text-anchor=\"middle\">{E(xLabel ?? "")}</text>");
            double cy = t + h / 2, cx = 4 + fs;
            b.Append(Inv, $"<text x=\"{N(cx)}\" y=\"{N(cy)}\" fill=\"{line}\" text-anchor=\"middle\" transform=\"rotate(-90 {N(cx)} {N(cy)})\">{E(yLabel ?? "")}</text>");
            if (xs is { Length: > 0 } && ys != null)
                b.Append(Inv, $"<polyline points=\"{Thin(xs, ys, X, Y)}\" fill=\"none\" stroke=\"{line}\" stroke-width=\"2\" stroke-linejoin=\"round\"/>");
            b.Append(Inv, $"<g class=\"bpcross\" visibility=\"hidden\" stroke=\"{ink}\" stroke-opacity=\".6\"><line x1=\"{N(l)}\" x2=\"{N(l + w)}\"/><line y1=\"{N(t)}\" y2=\"{N(t + h)}\"/></g>");
            plots.Add($"[{N(l)},{N(t)},{N(w)},{N(h)},{G(xMax)},{G(yMax)}]");
        }
        Graph(0, g?.TimeMs, g?.Pressure, g?.TimeLabel, g?.PressureLabel, pre);
        Graph(1, g?.Travel, g?.Pressure, g?.TravelLabel, g?.PressureLabel, pre);
        Graph(2, g?.Travel, g?.Velocity, g?.TravelLabel, g?.VelocityLabel, vel);

        var run = g == null ? "null" : string.Concat(
            "{\"plots\":[", string.Join(",", plots), "]",
            ",\"t\":[", string.Join(",", g.TimeMs.Select(G)), "]",
            ",\"x\":[", string.Join(",", g.Travel.Select(G)), "]",
            ",\"p\":[", string.Join(",", g.Pressure.Select(G)), "]",
            ",\"v\":[", string.Join(",", g.Velocity.Select(G)), "]",
            ",\"u\":", System.Text.Json.JsonSerializer.Serialize(new { x = units.Result(Quantity.Length).Symbol, v = units.Result(Quantity.Velocity).Symbol, p = units.Result(Quantity.Pressure).Symbol }), "}");
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"bpgraphs\" width=\"{N(W)}\" height=\"{N(H)}\" viewBox=\"0 0 {N(W)} {N(H)}\" "
            + $"font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\" font-size=\"{N(fs)}\" data-bp=\"{E(run)}\">{b}</svg>"
            + "<div class=\"bpreadout\"></div>";
    }

    /// <summary>The polyline's points: per pixel column the first, lowest, highest and last step, in run order.</summary>
    static string Thin(double[] xs, double[] ys, Func<double, double> X, Func<double, double> Y)
    {
        var sb = new StringBuilder();
        void Add(int i) => sb.Append(N(X(xs[i]))).Append(',').Append(N(Y(ys[i]))).Append(' ');
        int start = 0;
        while (start < xs.Length)
        {
            var col = Math.Floor(X(xs[start]));
            int end = start, lo = start, hi = start;
            while (end + 1 < xs.Length && Math.Floor(X(xs[end + 1])) == col)
            {
                end++;
                if (ys[end] < ys[lo]) lo = end;
                if (ys[end] > ys[hi]) hi = end;
            }
            foreach (var i in new[] { start, lo, hi, end }.Distinct().Order()) Add(i);
            start = end + 1;
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Ticks from 0 at a 1, 2 or 5 × 10ⁿ step, about five over the axis.</summary>
    static IEnumerable<double> Ticks(double max)
    {
        var step = Step(max);
        for (int i = 0; i * step <= max * (1 + 1e-9); i++) yield return i * step;
    }

    static double Step(double max)
    {
        var raw = max / 5;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    static string Label(double v, double max) =>
        v.ToString("F" + Math.Max(0, -(int)Math.Floor(Math.Log10(Step(max)) + 1e-9)), Inv);
}
