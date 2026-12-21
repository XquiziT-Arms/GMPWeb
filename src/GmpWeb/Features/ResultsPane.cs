// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Text;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb.Features;

/// <summary>GMP's results pane beyond the lists and the chart: the propellant mini-chart in the summary band
/// (DiagramHeaderView ▸ PropellantChartView), the GRTrace / PressureTrace overlays of the results menu with their
/// strip (Avg, All, 1..n), and the menu's unit cycling per quantity.</summary>
public static class ResultsPane
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // The propellant chart as GMP paints it (PropellantChartView.Render) in the Default or DefaultDark diagram colours.
        api.MapGet("/s/{id}/propellant", (string id, double? w, double? h, string? theme, double? px) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            double width = Math.Clamp(w ?? 200, 40, 2000), height = Math.Clamp(h ?? 200, 40, 2000);
            string svg;
            lock (s.Gate)
            {
                var doc = s.Document;
                // GMP (PropellantChartView.Render): while the load's BNP1 powder values show (BNP1 mode),
                // the chart draws BNP1's model = its Ba (in the book's units) with BNP1's form function, else GRT's
                bool bnp1 = s.Vm.Bnp1Panel is { IsVisible: true };
                Func<string, string?> column = n => doc.Get("propellant", n);
                if (bnp1) column = PropellantChart.Bnp1Column(column, s.Vm.Bnp1Panel.ChartBa);
                var texts = new ChartTexts(Grt.App.Strings.Plain("PropChart_AxisZ"), Grt.App.Strings.Plain(bnp1 ? "PropChart_Bnp1Model" : "PropChart_Model"), Grt.App.Strings.Plain("PropChart_TempDeviation"));
                var p = PropellantChart.Layout(column, width, height, CartridgeDrawing.EstimateText, texts, null, bnp1 ? Bnp1Model.FormFunction : null);
                // px = the page's device pixels per CSS pixel: below 1 (a zoomed-out browser) GMP's 1 px frame would be
                // thinner than a screen pixel and fade out, so it widens to one screen pixel
                svg = Svg(p, width, height, st.Colours(theme), frame: 1 / Math.Clamp(px ?? 1, 0.25, 1));
            }
            return Results.Text(svg, "image/svg+xml; charset=utf-8");
        });

        // The results menu's trace entries: read on demand, as the groups' traces cost to parse.
        api.MapGet("/s/{id}/trace/menu", (string id) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
                return Results.Json(new { overlay = Menu(s.Vm.OverlayMenu()), temporary = Menu(s.Vm.TemporaryOverlayMenu()) });
        });

        api.MapPost("/s/{id}/trace", (string id, TraceRequest r) => Api.Change(st, id, s =>
        {
            var vm = s.Vm;
            switch (r.Action)
            {
                case "overlay":
                case "temporary":
                    var items = r.Action == "overlay" ? vm.OverlayMenu() : vm.TemporaryOverlayMenu();
                    if (r.Index is not { } k || k < 0 || k >= items.Count || items[k] is not { } it) return Api.Bad("No such menu item.");
                    if (!it.IsEnabled) return Api.Bad("That entry is not available.");
                    it.Pick().GetAwaiter().GetResult();   // the picks that reach here are synchronous (Browse.. is the page's upload)
                    return null;
                case "remove": vm.Trace = null; return null;
                case "removeAll": vm.RemoveAllTraces(); return null;
                case "focus": if (r.Index is { } f) vm.TraceFocus = f; return null;
                case "hermite": st.UseTraceOptions(hermite: r.On ?? !vm.TraceHermite); return null;
                case "calibrate": st.UseTraceOptions(calibrate: r.On ?? !vm.TraceCalibrate); return null;
                default: return Api.Bad("Unknown trace action.");
            }
        }));

        // Overlay … (temporary) ▸ Browse..: the chosen file comes up from the browser; kept by nothing but the overlay, as in GMP.
        api.MapPost("/s/{id}/trace/upload", async (string id, IFormFile file) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var name = Path.GetFileName(file.FileName);
            if (file.Length > BoundedFile.MaxBytes) return Api.Bad($"{name} is too large.");
            byte[] bytes;
            using (var ms = new MemoryStream()) { await file.CopyToAsync(ms); bytes = ms.ToArray(); }
            lock (s.Gate)
            {
                try { s.Vm.Trace = Grt.Core.Import.TraceFile.Read(BoundedFile.Decode(bytes), name); }
                catch (Exception e) when (e is InvalidDataException or IOException)
                {
                    return Api.Bad($"Can't open {name}: {e.Message}");
                }
            }
            return await Api.Show(s);
        }).DisableAntiforgery();
    }

    static List<object?> Menu(IReadOnlyList<TraceMenuItem?> items) =>
        items.Select(i => i == null ? null : (object)new { label = Grt.App.Strings.WithoutAccessKey(i.Header), isChecked = i.IsChecked, enabled = i.IsEnabled }).ToList();

    // ---------- the propellant chart as SVG ----------

    static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);

    static string Key(ChartColour c) => c switch
    {
        ChartColour.Text => "color_diagram_text",
        ChartColour.LegendText => "color_diagram_graph_legend_text",
        ChartColour.Part1 => "color_diagram_graph_part1",
        ChartColour.Part2 => "color_diagram_graph_part2",
        ChartColour.Part3 => "color_diagram_graph_part3",
        ChartColour.Point => "color_diagram_graph_point",
        ChartColour.PointLine => "color_diagram_graph_point_line",
        ChartColour.Tcc => "color_diagram_graph_tcc",
        ChartColour.Tch => "color_diagram_graph_tch",
        _ => "color_diagram_text",
    };

    /// <summary>The picture as SVG. Powder Calibration adds the start powder's grey curve (<paramref name="start"/>) and,
    /// with <paramref name="handles"/>, the Ba / z1 / z2 dots as drag handles: the svg carries the plot box and the y
    /// scale (data-plot, data-yperba) and each dot a data-handle name for the page (app.js tool.handles).</summary>
    internal static string Svg(PropellantPicture p, double width, double height, PresetColours k, IReadOnlyList<Pt>? start = null, bool handles = false, double frame = 1)
    {
        string C(ChartColour c) => k.Hex(Key(c));
        var b = new StringBuilder();
        handles = handles && !p.Empty && p.Markers.Count >= 3 && p.Plot.W > 0 && p.YPerBa > 0;
        var geometry = handles ? $" data-plot=\"{N(p.Plot.X)} {N(p.Plot.Y)} {N(p.Plot.W)} {N(p.Plot.H)}\" data-yperba=\"{p.YPerBa.ToString("R", Inv)}\"" : "";
        b.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(width)}\" height=\"{N(height)}\" viewBox=\"0 0 {N(width)} {N(height)}\" font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\"{geometry}>");
        if (p.Frame is { } f)
        {
            b.Append(Inv, $"<rect x=\"{N(f.X)}\" y=\"{N(f.Y)}\" width=\"{N(f.W)}\" height=\"{N(f.H)}\" fill=\"{k.Hex("color_diagram_bg_graph")}\"/>");
            if (!p.Empty)
            {
                foreach (var s in p.Grid) Line(b, s, k.Hex("color_diagram_default_div"), 1, "1 2");
                foreach (var s in p.MarkerLines) Line(b, s, k.Hex("color_diagram_graph_point_line"), 1, "4 3");
                if (start is { Count: > 0 })   // GMP's StartPen: grey, 63 % opaque, 1.5 px
                    b.Append(Inv, $"<polyline points=\"{string.Join(" ", start.Select(q => N(q.X) + "," + N(q.Y)))}\" fill=\"none\" stroke=\"rgba(150,150,150,0.63)\" stroke-width=\"1.5\" stroke-linejoin=\"round\"/>");
                foreach (var l in p.Curve.Concat(p.TempLine).Concat(p.LegendLines))
                {
                    if (l.Points.Count == 0) continue;
                    var (w, dash) = l.Stroke switch
                    {
                        ChartStroke.Dotted => (1.5, "1 1.5"), ChartStroke.Dashed => (1.0, "4 3"), _ => (PropellantChart.CurveWidth, null),
                    };
                    b.Append(Inv, $"<polyline points=\"{string.Join(" ", l.Points.Select(q => N(q.X) + "," + N(q.Y)))}\" fill=\"none\" stroke=\"{C(l.Colour)}\" stroke-width=\"{N(w)}\" stroke-linejoin=\"round\"{(dash != null ? $" stroke-dasharray=\"{dash}\"" : "")}/>");
                }
                var dots = p.Markers.Concat(p.TempDots).Concat(p.LegendDots).ToList();
                for (var i = 0; i < dots.Count; i++)
                {
                    var d = dots[i];
                    var dot = handles && i < 3 ? $" data-dot=\"{new[] { "Ba", "z1", "z2" }[i]}\"" : "";
                    b.Append(Inv, $"<circle cx=\"{N(d.At.X)}\" cy=\"{N(d.At.Y)}\" r=\"{N(d.Size / 2)}\" fill=\"{C(d.Colour)}\"{dot}/>");
                }
                if (handles)   // a wider transparent grab circle over each dot (GMP takes the dot within 8 px)
                    foreach (var (d, name) in p.Markers.Take(3).Zip(new[] { "Ba", "z1", "z2" }))
                        b.Append(Inv, $"<circle cx=\"{N(d.At.X)}\" cy=\"{N(d.At.Y)}\" r=\"8\" fill=\"transparent\" data-handle=\"{name}\"/>");
                foreach (var s in p.Swatches)
                    b.Append(Inv, $"<rect x=\"{N(s.Box.X)}\" y=\"{N(s.Box.Y)}\" width=\"{N(s.Box.W)}\" height=\"{N(s.Box.H)}\" fill=\"{C(s.Colour)}\"/>");
            }
            foreach (var t in p.Texts)
                b.Append(Inv, $"<text x=\"{N(t.Box.X)}\" y=\"{N(t.Box.Y)}\" font-size=\"{N(t.Size)}\" dominant-baseline=\"text-before-edge\" fill=\"{C(t.Colour)}\">{E(t.Text)}</text>");
            b.Append(Inv, $"<rect x=\"{N(f.X + frame / 2)}\" y=\"{N(f.Y + frame / 2)}\" width=\"{N(f.W - frame)}\" height=\"{N(f.H - frame)}\" fill=\"none\" stroke=\"{k.Hex("color_diagram_border_light")}\" stroke-width=\"{N(frame)}\" shape-rendering=\"crispEdges\"/>");
        }
        b.Append("</svg>");
        return b.ToString();
    }

    static void Line(StringBuilder b, Segment s, string colour, double width, string dash) =>
        b.Append(Inv, $"<line x1=\"{N(s.A.X)}\" y1=\"{N(s.A.Y)}\" x2=\"{N(s.B.X)}\" y2=\"{N(s.B.Y)}\" stroke=\"{colour}\" stroke-width=\"{N(width)}\" stroke-dasharray=\"{dash}\" shape-rendering=\"crispEdges\"/>");
}

public record TraceRequest(string Action, int? Index, bool? On);
