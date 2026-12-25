// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Text;
using Avalonia;
using Grt.App;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>The Measurement tab's Chart sub-tab as GMP paints it (Views/MeasurementChart.cs): the picture laid out by
/// MeasurementChartLayout for the page's size and zoom, painted as SVG in the preset's diagram colours, with the
/// geometry the page needs for GMP's pointer work (the charge clusters and markers, with each marker's shot, for the hover / pinned info box,
/// the axes for the shot-view readout, the scroll arrows) and the two exports of GMP's chart menu.</summary>
public static class MeasurementChart
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // The chart for the page's size. zx/zy/cx/cy carry the page's zoom (GMP's ChartZoom, view state); op applies one
        // of GMP's pointer actions to it first: wheel (steps, axis x | y | xy), pan (dx, dy pixels), scroll (side L R T B).
        api.MapGet("/s/{id}/tabs/{tab}/chart", (string id, long tab, double? w, double? h, string? theme, double? text,
            double? zx, double? zy, double? cx, double? cy, string? op, int? steps, string? axis, double? dx, double? dy, string? side) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var size = new Size(Math.Clamp(w ?? 600, 120, 4000), Math.Clamp(h ?? 360, 80, 4000));
            var k = st.Colours(theme);
            var textScale = ViewSizes.ClampText(text ?? 1);   // View ▸ Size of text and toolbar.., the diagram text
            lock (s.Gate)
            {
                if (s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) is not MeasurementTabViewModel m) return Api.Bad("Not a measurement tab.");
                var zoom = new ChartZoom(Math.Clamp(zx ?? 1, 1, ChartZoom.Max), Math.Clamp(zy ?? 1, 1, ChartZoom.Max), cx ?? 0.5, cy ?? 0.5);
                var p = m.Picture ?? new MeasurementChartPicture(m.Title, [], m.Mode, m.Focus,
                    s.Vm.Units.Result(Quantity.Velocity), s.Vm.Units.Result(Quantity.Pressure), s.Vm.Units["charge", Quantity.Mass]);
                var plot0 = MeasurementChartLayout.Of(p, size, zoom).Plot;
                zoom = op switch
                {
                    "wheel" => zoom.Wheel(steps ?? 1, axis != "y", axis != "x"),
                    "pan" => zoom.Pan(new Vector(dx ?? 0, dy ?? 0), plot0.Size),
                    "scroll" when side is { Length: 1 } => zoom.Scroll(side[0]),
                    _ => zoom,
                };
                var l = MeasurementChartLayout.Of(p, size, zoom);
                var charges = l.Clusters.Select(c => c.Charge).ToList();
                return Results.Json(new
                {
                    svg = Svg(p, l, size, k, textScale),
                    isEmpty = l.IsEmpty,
                    isShotView = l.IsShotView,
                    tick = p.Mode == ChartMode.VP,
                    zoom = new { x = zoom.X, y = zoom.Y, cx = zoom.CentreX, cy = zoom.CentreY, zoomed = zoom.IsZoomed },
                    plot = R(l.Plot),
                    x = Axis(l.X), v = Axis(l.Velocity), p = Axis(l.Pressure),
                    vSymbol = p.Velocity.Symbol, pSymbol = p.Pressure.Symbol,
                    clusters = l.Clusters.Select(c => new { charge = c.Charge, box = R(c.Bounds) }),
                    markers = l.Markers.Select(mk => new { charge = mk.Charge, shot = mk.Shot, x = mk.At.X, y = mk.At.Y, pressure = mk.IsPressure }),
                    // how near a marker the pointer still counts as on it (GMP's MarkerAt: Square / 2 + 3)
                    reach = MeasurementChartLayout.Square / 2 + 3,
                    arrows = l.Arrows.Select(a => new { side = a.Side.ToString(), box = R(a.At) }),
                    info = charges.Select(c => MeasurementChartLayout.Info(p, c)).Select((i, n) => new { charge = charges[n], title = i?.Title, rows = i?.Rows }),
                    colours = new
                    {
                        ink = k.Hex("color_diagram_text"), velocity = k.Hex("color_diagram_velocity"), pressure = k.Hex("color_diagram_pressure"),
                        back = k.Hex("color_diagram_bg"), boxBack = k.Hex("color_diagram_mousetip_bg"), boxBorder = k.Hex("color_diagram_mousetip_border"),
                    },
                    shotLabel = Strings.Plain("Meas_ChartShot"),
                    fileName = Grt.App.Services.SafeFileName.Of($"{s.Document.Caption} - {m.Title}", "Chart"),
                });
            }
        });

        // GMP's chart menu "Export chart data.. (JSON)": the chart's data as drawn at the page's size and zoom.
        api.MapGet("/s/{id}/tabs/{tab}/chart/data", (string id, long tab, double? w, double? h, double? zx, double? zy, double? cx, double? cy) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var size = new Size(Math.Clamp(w ?? 600, 120, 4000), Math.Clamp(h ?? 360, 80, 4000));
            string json, name;
            lock (s.Gate)
            {
                if (s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) is not MeasurementTabViewModel m || m.Picture is not { } p) return Api.Bad("Not a measurement tab.");
                var zoom = new ChartZoom(Math.Clamp(zx ?? 1, 1, ChartZoom.Max), Math.Clamp(zy ?? 1, 1, ChartZoom.Max), cx ?? 0.5, cy ?? 0.5);
                json = MeasurementChartData.Json(p, size, zoom);
                name = Grt.App.Services.SafeFileName.Of($"{s.Document.Caption} - {m.Title}", "Chart") + ".json";
            }
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json", name);
        });
    }

    static object R(Rect r) => new { x = r.X, y = r.Y, w = r.Width, h = r.Height };
    static object? Axis(MeasurementChartAxis? a) => a == null ? null : new { min = a.Min, max = a.Max };

    static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);

    const string DashDot = "6 3 1 3";

    // The chart as MeasurementChart.Render paints it, without the pointer parts (info box, readout): the page draws those.
    static string Svg(MeasurementChartPicture p, MeasurementChartLayout l, Size size, PresetColours k, double textScale)
    {
        string ink = k.Hex("color_diagram_text"), vel = k.Hex("color_diagram_velocity"), red = k.Hex("color_diagram_pressure"),
            mass = k.Hex("color_diagram_force"), grid = k.Hex("color_diagram_default_div");
        var b = new StringBuilder();
        b.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(size.Width)}\" height=\"{N(size.Height)}\" viewBox=\"0 0 {N(size.Width)} {N(size.Height)}\" font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\" font-size=\"{N(12 * textScale)}\">");
        b.Append(Inv, $"<rect width=\"{N(size.Width)}\" height=\"{N(size.Height)}\" fill=\"{k.Hex("color_diagram_bg")}\"/>");
        void Text(string s, double x, double y, string colour, string anchor = "start") =>
            b.Append(Inv, $"<text x=\"{N(x)}\" y=\"{N(y)}\" fill=\"{colour}\" text-anchor=\"{anchor}\" dominant-baseline=\"text-before-edge\">{E(s)}</text>");
        void Line(double x1, double y1, double x2, double y2, string colour, double width = 1, string? dash = null) =>
            b.Append(Inv, $"<line x1=\"{N(x1)}\" y1=\"{N(y1)}\" x2=\"{N(x2)}\" y2=\"{N(y2)}\" stroke=\"{colour}\" stroke-width=\"{N(width)}\"{(dash != null ? $" stroke-dasharray=\"{dash}\"" : "")} shape-rendering=\"crispEdges\"/>");
        // the title as GMP's, but kept off the pressure unit at the right (GMP lets a long title run under it)
        var clip = "mc" + Guid.NewGuid().ToString("N")[..8];   // ids of its own: two charts in one page must not share them
        b.Append(Inv, $"<clipPath id=\"{clip}t\"><rect x=\"0\" y=\"0\" width=\"{N(Math.Max(0, l.IsEmpty ? size.Width : l.Plot.Right))}\" height=\"{N(MeasurementChartLayout.Top)}\"/></clipPath><g clip-path=\"url(#{clip}t)\">");
        Text(p.Title, MeasurementChartLayout.Left, 6, ink);
        b.Append("</g>");
        if (l.IsEmpty)
        {
            b.Append(Inv, $"<text x=\"{N(size.Width / 2)}\" y=\"{N(size.Height / 2)}\" fill=\"{ink}\" text-anchor=\"middle\" dominant-baseline=\"middle\">{E(Strings.Plain("Meas_ChartEmpty"))}</text></svg>");
            return b.ToString();
        }
        var plot = l.Plot;
        const double lineH = 15;   // a 12 px line as GMP's FormattedText measures it
        b.Append(Inv, $"<rect x=\"{N(plot.X)}\" y=\"{N(plot.Y)}\" width=\"{N(plot.Width)}\" height=\"{N(plot.Height)}\" fill=\"{k.Hex("color_diagram_bg_graph")}\"/>");
        foreach (var t in l.XTicks)
        {
            Line(t.At, plot.Top, t.At, plot.Bottom, grid, 1, "1 2");
            Text(t.Label, t.At, plot.Bottom + 4, mass, "middle");
        }
        foreach (var t in l.VelocityTicks)
        {
            Line(plot.Left, t.At, plot.Right, t.At, grid, 1, "1 2");
            Text(t.Label, plot.Left - 4, t.At - lineH / 2, vel, "end");
        }
        foreach (var t in l.PressureTicks) Text(t.Label, plot.Right + 4, t.At - lineH / 2, red);
        b.Append(Inv, $"<rect x=\"{N(plot.X + 0.5)}\" y=\"{N(plot.Y + 0.5)}\" width=\"{N(plot.Width - 1)}\" height=\"{N(plot.Height - 1)}\" fill=\"none\" stroke=\"{k.Hex("color_diagram_border_light")}\" shape-rendering=\"crispEdges\"/>");
        // units on the title row, the mass label (or "Shot") under the x axis at the right
        Text(p.Velocity.Symbol, plot.Left - 4, 6, vel, "end");
        Text(p.Pressure.Symbol, plot.Right + 4, 6, red);
        Text(l.IsShotView ? Strings.Plain("Meas_ChartShot") : p.Mass.Label, plot.Right, plot.Bottom + 4 + lineH, mass, "end");

        // a zoom pushes data past the plot's edges: clipped there
        b.Append(Inv, $"<clipPath id=\"{clip}p\"><rect x=\"{N(plot.X)}\" y=\"{N(plot.Y)}\" width=\"{N(plot.Width)}\" height=\"{N(plot.Height)}\"/></clipPath><g clip-path=\"url(#{clip}p)\">");
        void Polyline(IReadOnlyList<Point> pts, string colour)
        {
            if (pts.Count < 2) return;
            b.Append(Inv, $"<polyline points=\"{string.Join(" ", pts.Select(q => N(q.X) + "," + N(q.Y)))}\" fill=\"none\" stroke=\"{colour}\" stroke-width=\"1\" stroke-dasharray=\"{DashDot}\"/>");
        }
        Polyline(l.VelocityLine, vel);
        Polyline(l.PressureLine, red);
        // GMP 1.1.33: each charge's shots joined (v~p and a charge's view), 2 px solid
        foreach (var sl in l.ShotLines)
            if (sl.Points.Count > 1)
                b.Append(Inv, $"<polyline points=\"{string.Join(" ", sl.Points.Select(q => N(q.X) + "," + N(q.Y)))}\" fill=\"none\" stroke=\"{(sl.IsPressure ? red : vel)}\" stroke-width=\"2\"/>");
        // the average's value in a small filled box centred on the end of its line, kept on the plot (GMP's AverageLabel)
        foreach (var a in l.AverageLabels)
        {
            const double pad = 4;
            var w = ShotGroupsTool.TextWidth(a.Text, 12 * textScale) * 1.08 + 2 * pad;   // the estimate runs a little short of the browser's width
            var x = Math.Clamp(a.At.X - w / 2, plot.Left + 1, Math.Max(plot.Left + 1, plot.Right - w - 1));
            var y = a.At.Y - lineH * textScale / 2 - 2;
            b.Append(Inv, $"<rect x=\"{N(x + 0.5)}\" y=\"{N(y + 0.5)}\" width=\"{N(w - 1)}\" height=\"{N(lineH * textScale + 3)}\" fill=\"{k.Hex("color_diagram_mousetip_bg")}\" stroke=\"{k.Hex("color_diagram_mousetip_border")}\"/>");
            Text(a.Text, x + w / 2, y + 2, ink, "middle");   // centred, so a width estimate that is off stays inside the box
        }
        var tick = p.Mode == ChartMode.VP && !l.IsShotView;
        const double sq = MeasurementChartLayout.Square;
        foreach (var m in l.Markers)
        {
            var colour = m.IsPressure ? red : vel;
            b.Append(m.Hollow
                ? $"<rect x=\"{N(m.At.X - sq / 2 + 0.5)}\" y=\"{N(m.At.Y - sq / 2 + 0.5)}\" width=\"{N(sq - 1)}\" height=\"{N(sq - 1)}\" fill=\"none\" stroke=\"{colour}\"/>"
                : $"<rect x=\"{N(m.At.X - sq / 2)}\" y=\"{N(m.At.Y - sq / 2)}\" width=\"{N(sq)}\" height=\"{N(sq)}\" fill=\"{colour}\"/>");
            if (tick) Line(m.At.X - sq, m.At.Y, m.At.X + sq, m.At.Y, colour);
        }
        foreach (var br in l.Brackets)
        {
            const double bt = MeasurementChartLayout.BracketTick;
            b.Append(Inv, $"<polyline points=\"{N(br.Left)},{N(br.Y - bt)} {N(br.Left)},{N(br.Y)} {N(br.Right)},{N(br.Y)} {N(br.Right)},{N(br.Y - bt)}\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"1\"/>");
            Text(br.Label, (br.Left + br.Right) / 2, br.Y + 3, ink, "middle");
        }
        b.Append("</g>");
        // ◀ ▶ ▲ ▼ in small framed squares when zoomed
        foreach (var a in l.Arrows)
        {
            var r = a.At;
            b.Append(Inv, $"<rect x=\"{N(r.X + 0.5)}\" y=\"{N(r.Y + 0.5)}\" width=\"{N(r.Width - 1)}\" height=\"{N(r.Height - 1)}\" fill=\"{k.Hex("color_diagram_mousetip_bg")}\" stroke=\"{k.Hex("color_diagram_mousetip_border")}\"/>");
            r = r.Deflate(4);
            var pts = a.Side switch
            {
                'L' => $"{N(r.Right)},{N(r.Top)} {N(r.Left)},{N(r.Center.Y)} {N(r.Right)},{N(r.Bottom)}",
                'R' => $"{N(r.Left)},{N(r.Top)} {N(r.Right)},{N(r.Center.Y)} {N(r.Left)},{N(r.Bottom)}",
                'T' => $"{N(r.Left)},{N(r.Bottom)} {N(r.Center.X)},{N(r.Top)} {N(r.Right)},{N(r.Bottom)}",
                _ => $"{N(r.Left)},{N(r.Top)} {N(r.Center.X)},{N(r.Bottom)} {N(r.Right)},{N(r.Top)}",
            };
            b.Append(Inv, $"<polygon points=\"{pts}\" fill=\"{ink}\"/>");
        }
        b.Append("</svg>");
        return b.ToString();
    }
}
