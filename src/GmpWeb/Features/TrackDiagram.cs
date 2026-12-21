// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Text;
using Avalonia;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's LabRadar tracking diagram (Views/TrackDiagram.cs): the Measurement tab's Diagram row across the table and
/// the report's appendix.MeasurementTrackDiagram.png, laid out by GMP's TrackDiagramLayout and painted as SVG in the preset's
/// diagram colours. The SVG carries what the page needs for GMP's pointer work: every shot's curve as a polyline with its
/// index, the distance labels of every shot (the highlighted one shown), and the hover readout lines per point in the JSON,
/// so the page draws the hovered shot's highlight, the dashed line, the dot and the mousetip box itself (js/track-diagram.js).
/// The report page fills its picture holders the same way at the width the page fitted them to, like GMP's live control.</summary>
public static class TrackDiagram
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // a shot's curve colour, cycling by shot index, as GMP's TrackDiagram.Curves
    static readonly string[] Curves = ["#4FC3F7", "#FFB74D", "#81C784", "#E57373", "#BA68C8", "#FFF176", "#4DB6AC", "#F06292", "#A1887F", "#90A4AE"];

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // The Diagram row's picture for the page's size: row is the measurement row index of the Diagram row.
        api.MapGet("/s/{id}/tabs/{tab}/track", (string id, long tab, int row, double? w, double? h, string? theme, double? text) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                if (s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) is not MeasurementTabViewModel m) return Api.Bad("Not a measurement tab.");
                if (row < 0 || row >= m.Rows.Count || m.Rows[row].Diagram is not { } p) return Api.Bad("Not a diagram row.");
                return Results.Json(Picture(p, w, h, st.Colours(theme), text));
            }
        });
        // The report's picture (appendix.MeasurementTrackDiagram.png): the series' diagram with one shot highlighted, by GMP's
        // TrackPicture rule (the tab's id, group and shot 0-based), at the size the report page fitted it to.
        api.MapGet("/s/{id}/track-picture", (string id, long tab, int group, int shot, double? w, double? h, string? theme, double? text) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                if (Find(s, tab, group, shot) is not { } charge) return Api.Bad("No such tracking series or shot.");
                var p = TrackDiagramPicture.Of(charge, shot, s.Vm.Units.Result(Quantity.Velocity));
                return Results.Json(Picture(p, w, h, st.Colours(theme), text));
            }
        });
    }

    /// <summary>GMP's TrackPicture rule for the report's picture: appendixID = the tab's id, group and shot 0-based, all
    /// required; null for an unknown tab, series or shot or a series without tracking points, which leaves the picture out.</summary>
    public static (long Tab, int Group, int Shot)? ReportPicture(LoadSession s, Grt.Core.Report.DokuImage image) =>
        image is { AppendixId: >= 1 and var id, Group: >= 0 and var group, Shot: >= 0 and var shot } && Find(s, id, group, shot) != null
            ? (id, group, shot) : null;

    static Charge? Find(LoadSession s, long tab, int group, int shot)
    {
        var t = LoadAppendix.Read(s.Document).OfType<MeasurementTab>().FirstOrDefault(t => t.Id == tab);
        return t != null && group >= 0 && group < t.Charges.Count && t.Charges[group] is { HasTrack: true } charge && shot >= 0 && shot < charge.Shots.Count
            ? charge : null;
    }

    /// <summary>The picture for a size with what the page's pointer work needs: GMP's Nearest / Readout per point as the
    /// curve points and the three readout lines of each, the plot, the colours and the text metrics.</summary>
    static object Picture(TrackDiagramPicture p, double? w, double? h, PresetColours k, double? text)
    {
        var size = new Size(Math.Clamp(w ?? 600, 120, 4000), Math.Clamp(h ?? 300, 80, 4000));
        var textScale = ViewSizes.ClampText(text ?? 1);
        var l = TrackDiagramLayout.Of(p, size, Measure(textScale));
        return new
        {
            svg = Svg(p, l, size, k, textScale),
            isEmpty = l.IsEmpty,
            highlight = p.Highlight,
            plot = new { x = l.Plot.X, y = l.Plot.Y, w = l.Plot.Width, h = l.Plot.Height },
            fontSize = 12 * textScale,
            lineHeight = Measure(textScale)("0").Height,
            colours = Curves,
            curve = k.Hex("color_diagram_text_highlight"), frame = k.Hex("color_diagram_border_light"),
            tipBg = k.Hex("color_diagram_mousetip_bg"), tipBorder = k.Hex("color_diagram_mousetip_border"), tipText = k.Hex("color_diagram_mousetip_text"),
            shots = l.Curves.OrderBy(c => c.Shot).Select(c => new
            {
                shot = c.Shot,
                points = c.Points.Select(pt => new[] { Math.Round(pt.X, 2), Math.Round(pt.Y, 2) }),
                tips = c.Points.Select((_, i) => l.Readout(new TrackHit(c.Shot, i, c.Points[i])).Lines),
            }),
        };
    }

    static Func<string, Size> Measure(double textScale) => s =>
    {
        var (w, h) = CartridgeDrawing.EstimateText(s, 12 * textScale);
        return new Size(w, h);
    };

    static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>GMP's TrackDiagram.Render without the hover: background, velocity grid and labels, dashed distance grid with
    /// labels above, time labels below, the curves clipped to the plot (highlighted shot last and thicker), the MenuValue marker,
    /// the distance labels of every shot (the highlighted one visible), the plot and outer frames.</summary>
    static string Svg(TrackDiagramPicture p, TrackDiagramLayout l, Size size, PresetColours k, double textScale)
    {
        var fontSize = 12 * textScale;
        var measure = Measure(textScale);
        string ink = k.Hex("color_diagram_text"), range = k.Hex("color_diagram_range"), frame = k.Hex("color_diagram_border_light");
        var b = new StringBuilder();
        b.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(size.Width)}\" height=\"{N(size.Height)}\" viewBox=\"0 0 {N(size.Width)} {N(size.Height)}\" font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\" font-size=\"{N(fontSize)}\" class=\"track\">");
        b.Append(Inv, $"<rect width=\"{N(size.Width)}\" height=\"{N(size.Height)}\" fill=\"{k.Hex("color_diagram_bg_diagram")}\"/>");
        void Text(string s, double x, double y, string colour) =>
            b.Append(Inv, $"<text x=\"{N(x)}\" y=\"{N(y)}\" fill=\"{colour}\" dominant-baseline=\"text-before-edge\">{E(s)}</text>");
        void Line(double x1, double y1, double x2, double y2, string colour, double width = 1, string? dash = null) =>
            b.Append(Inv, $"<line x1=\"{N(x1)}\" y1=\"{N(y1)}\" x2=\"{N(x2)}\" y2=\"{N(y2)}\" stroke=\"{colour}\" stroke-width=\"{N(width)}\"{(dash != null ? $" stroke-dasharray=\"{dash}\"" : "")}/>");
        var plot = l.Plot;
        foreach (var t in l.VelocityTicks)
        {
            Line(plot.Left, t.At, plot.Right, t.At, k.Hex("color_diagram_light_div"));
            var ft = measure(t.Label);
            Text(t.Label, plot.Left - 5 - ft.Width, t.At - ft.Height / 2, ink);
        }
        foreach (var t in l.DistanceTicks)
        {
            Line(t.At, plot.Top, t.At, plot.Bottom, k.Hex("color_diagram_range_div"), 1, "4 3");
            if (t.Label.Length == 0) continue;
            var ft = measure(t.Label);
            Text(t.Label, Math.Max(plot.Left, t.At - ft.Width / 2), plot.Top - ft.Height - 2, range);
        }
        foreach (var t in l.TimeTicks)
        {
            var ft = measure(t.Label);
            var x = Math.Clamp(t.At - ft.Width / 2, plot.Left, Math.Max(plot.Left, size.Width - ft.Width));   // clear of the velocity labels
            Text(t.Label, x, plot.Bottom + 2, ink);
        }
        // an id of its own: two diagrams in one page (a report and the tab's row) must not clip to each other's plot
        var clip = "td" + Guid.NewGuid().ToString("N")[..8];
        b.Append(Inv, $"<clipPath id=\"{clip}\"><rect x=\"{N(plot.X)}\" y=\"{N(plot.Y)}\" width=\"{N(plot.Width)}\" height=\"{N(plot.Height)}\"/></clipPath><g clip-path=\"url(#{clip})\">");
        b.Append("<g class=\"curves\">");
        foreach (var c in l.Curves)
        {
            if (c.Points.Count < 2) continue;
            var pts = string.Join(" ", c.Points.Select(pt => $"{N(pt.X)},{N(pt.Y)}"));
            b.Append(Inv, $"<polyline class=\"cv\" data-shot=\"{c.Shot}\" points=\"{pts}\" fill=\"none\" stroke=\"{Curves[c.Shot % Curves.Length]}\" stroke-width=\"{(c.Highlight ? "3" : "1.25")}\" stroke-linejoin=\"round\"/>");
        }
        b.Append("</g>");
        if (l.Marker is { } mk)
        {
            Line(mk.X, plot.Top, mk.X, plot.Bottom, k.Hex("color_diagram_text_highlight"), 1, "4 3");
            Text(mk.Label, mk.X + 3, plot.Top + 2, ink);
        }
        // every shot's distance labels, the highlighted shot's shown: the page shows the hovered shot's instead
        foreach (var c in l.Curves.OrderBy(c => c.Shot))
        {
            var labels = l.DistanceLabels(c.Shot);
            if (labels.Count == 0) continue;
            b.Append(Inv, $"<g class=\"dl\" data-shot=\"{c.Shot}\"{(c.Shot == p.Highlight ? "" : " visibility=\"hidden\"")}>");
            foreach (var d in labels)
            {
                b.Append(Inv, $"<circle cx=\"{N(d.At.X)}\" cy=\"{N(d.At.Y)}\" r=\"2\" fill=\"{range}\"/>");
                Text(d.Text, d.At.X + 4, d.At.Y - fontSize - 6, range);
            }
            b.Append("</g>");
        }
        b.Append("<g class=\"hover\"></g></g>");
        b.Append(Inv, $"<rect x=\"{N(plot.X + 0.5)}\" y=\"{N(plot.Y + 0.5)}\" width=\"{N(Math.Max(0, plot.Width - 1))}\" height=\"{N(Math.Max(0, plot.Height - 1))}\" fill=\"none\" stroke=\"{frame}\"/>");
        b.Append(Inv, $"<rect x=\"0.5\" y=\"0.5\" width=\"{N(size.Width - 1)}\" height=\"{N(size.Height - 1)}\" fill=\"none\" stroke=\"{frame}\"/></svg>");
        return b.ToString();
    }
}
