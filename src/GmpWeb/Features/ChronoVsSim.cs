// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Text;
using Avalonia;
using Grt.App;
using Grt.App.ViewModels;
using Grt.App.Views;

namespace GmpWeb.Features;

/// <summary>Measurement ▸ Chrono vs Sim.. as GMP's ChronoVsSimWindow: the measurement tab's own command builds GMP's
/// ChronoVsSimViewModel (the measured charges against the load run at each one), the dialog proxy hands it over, and
/// this dialog shows it: the chart as GMP's ChronoVsSimChart paints it (solid chrono averages in the velocity colour,
/// dashed simulated V₀ in the text colour, legend, hover readout), the table with the lowest-SD row bold, the summary,
/// and Save to Pictures/Files (the page draws the sheet below as a PNG and sends it; GMP's view model stores it in a
/// new Pictures/Files tab).</summary>
public sealed class ChronoVsSimTool : ITool
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const double ChartH = ChronoVsSimPainter.ChartH;
    // The window resizes and the chart fills its width (MinWidth 480 scaled), so the page reports the
    // chart box's width through the "chartsize" fit key and the chart and the saved sheet are drawn at it; 780 until then
    double _chartW = 780;
    double ChartW => _chartW;
    double MinChartW => Math.Round(480 * _text);

    readonly ChronoVsSimViewModel _vm;
    readonly PresetColours _k;
    readonly bool _dark;
    readonly double _text;   // View ▸ Size of text and toolbar.., the diagram text factor (GMP scales the chart's text by it)
    double LineH => 15 * _text;
    // the chart and the sheet are drawn from the result GMP's view model shows (its lists are replaced, never changed)
    readonly RenderedSvg<(object, string, string, double)> _chart = new();
    readonly RenderedSvg<(object, object, string, string, string, string, double, bool)> _sheet = new();

    public static void Map(AppState st) => st.Tools.Register("chrono-vs-sim", Open);

    static ChronoVsSimTool Open(ToolContext c)
    {
        var s = c.Load;
        if (!long.TryParse(c.Arg("tab"), NumberStyles.Integer, Inv, out var tab)
            || s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) is not MeasurementTabViewModel m)
            throw new ToolError("Not a measurement tab.");
        s.Dialogs.ChronoVsSim = null;
        // the runs go on the pool on the copy GMP's window took, and their results land under the load's gate; the
        // dialog shows GMP's "Working out.." until then and the page polls it (Busy), the load stays free to edit
        s.StartUnderGate(() =>
        {
            m.ChronoVsSimCommand.Execute(null);
            return Task.CompletedTask;
        });
        if (s.Dialogs.ChronoVsSim is not { } vm) throw new ToolError("No charge with a mass and a measured velocity to compare.");
        double.TryParse(c.Arg("text"), NumberStyles.Float, Inv, out var text);
        return new ChronoVsSimTool(vm, c.Arg("theme") == "dark", c.App.Colours(c.Arg("theme")), ViewSizes.ClampText(text == 0 ? 1 : text));
    }

    ChronoVsSimTool(ChronoVsSimViewModel vm, bool dark, PresetColours k, double text)
    {
        _vm = vm;
        _dark = dark;
        _k = k;
        _text = text;
    }

    public string Title => _vm.WindowTitle;
    public bool Wide => true;
    public bool Busy => _vm.Busy;

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Heading(Strings.Plain("ChronoVsSim_Title")),
            ToolRow.Note(Strings.Plain("ChronoVsSim_Subtitle"), "dim"),
        };
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel));
        if (_vm.Busy) rows.Add(ToolRow.Note(Strings.Plain("ChronoVsSim_Busy")));   // GMP's window, under the model label
        rows.Add(ToolRow.Svg(_chart.Get((_vm.Points, _vm.ChargeUnit, _vm.VelocityUnit, _chartW), () => Chart(0, 0, hover: true)), fit: "chartsize"));
        rows.Add(ToolRow.Table("rows", Columns(), Cells(), bold: _vm.Rows.Select((r, i) => (r, i)).Where(t => t.r.IsBest).Select(t => t.i).ToList()));
        if (_vm.Summary.Length > 0) rows.Add(ToolRow.Note(_vm.Summary));
        if (_vm.SaveStatus.Length > 0) rows.Add(ToolRow.Note(_vm.SaveStatus, "dim"));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions()
    {
        var list = new List<ToolAction>();
        // The "Light picture (less toner)" box before Save, shown with it, on by default
        if (_vm.CanSave) list.Add(new("light", Strings.Plain("ChronoVsSim_LightPicture"), Check: _vm.LightPicture));
        list.Add(new("save", Strings.Plain("ChronoVsSim_Save"), Enabled: _vm.CanSave && !_vm.Busy,
            Picture: _sheet.Get((_vm.Points, _vm.Rows, _vm.Summary, _vm.ModelLabel, _vm.ChargeUnit, _vm.VelocityUnit, _chartW, _vm.LightPicture), Sheet)));
        list.Add(new("close", Strings.Plain("ChronoVsSim_Close"), Primary: true));
        return list;
    }

    public void Set(string key, ToolInput input)
    {
        if (key == "light") { _vm.LightPicture = input.Checked == true; return; }
        // the chart box's width (GMP's resizable window: the chart fills it, never under its MinWidth)
        if (key == "chartsize" && double.TryParse(input.Text, NumberStyles.Float, Inv, out var w))
            _chartW = Math.Clamp(Math.Round(w), MinChartW, 1600);
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action != "save") return Task.FromResult(ToolResult.Cancel);
        // the page's PNG of the sheet, as a data URL
        const string head = "data:image/png;base64,";
        if (data == null || !data.StartsWith(head, StringComparison.Ordinal)) throw new ToolError("The picture did not arrive.");
        byte[] png;
        try { png = Convert.FromBase64String(data[head.Length..]); }
        catch (FormatException) { throw new ToolError("The picture did not arrive."); }
        _vm.Save(png);
        return Task.FromResult(new ToolResult(Reload: true));   // a saved picture is a new appendix tab
    }

    List<string> Columns() =>
    [
        Strings.Plain("ChronoVsSim_Name"), _vm.ChargeHeader, Strings.Plain("ChronoVsSim_Shots"), _vm.MeasuredHeader, _vm.SimHeader,
        Strings.Plain("ChronoVsSim_Diff"), Strings.Plain("ChronoVsSim_Sd"), Strings.Plain("ChronoVsSim_Es"),
    ];

    List<IReadOnlyList<string>> Cells() =>
        _vm.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Charge, r.Shots, r.Measured, r.Sim, r.Diff, r.Sd, r.Es]).ToList();

    // ---------- the chart (GMP's ChronoVsSimChart.Render, shared with OBT ▸ Auto Fit…) ----------

    ChronoVsSimPainter Paint => new(_k, _text, _vm.ChargeUnit, _vm.VelocityUnit);
    static string N(double v) => ChronoVsSimPainter.N(v);
    double W(string s, bool bold = false) => Paint.W(s, bold);
    static string Text(double x, double y, string s, string fill, string? anchor = null, bool bold = false) => ChronoVsSimPainter.Text(x, y, s, fill, anchor, bold);
    string Chart(double x, double y, bool hover, PresetColours? k = null) =>
        (k == null ? Paint : new ChronoVsSimPainter(k, _text, _vm.ChargeUnit, _vm.VelocityUnit)).Chart(_vm.Points, ChartW, x, y, hover ? MinChartW : null);

    // ---------- the sheet Save to Pictures/Files draws (GMP's window content without the buttons) ----------

    /// <summary>Title, subtitle, model label, chart, table and summary on the window's background, as wide as the dialog's
    /// chart plus the padding (the picture is the window's size, every column and row in it). With Light picture ticked it
    /// is drawn on paper = the light Default preset's chart colours and dark text, whatever the screen shows, like
    /// ChronoVsSimWindow.PicturePng(light).</summary>
    string Sheet()
    {
        bool light = _vm.LightPicture, dark = _dark && !light;
        var paper = light ? PresetColours.Default : null;
        string ink = paper?.Hex("color_diagram_text") ?? (dark ? "#e6e6e6" : "#000000"),
            back = paper?.Hex("color_diagram_bg") ?? (dark ? "#202020" : "#ffffff"), dim = dark ? "#aaaaaa" : "#555555";
        const double pad = 10, rowH = 19;
        double width = ChartW + 2 * pad;
        var cols = Columns();
        var cells = Cells();
        var body = new StringBuilder();
        double y = pad;
        body.Append(Text(pad, y, Strings.Plain("ChronoVsSim_Title"), ink, bold: true).Replace("<text ", $"<text font-size=\"{N(15 * _text)}\" "));
        y += 20;
        body.Append(Text(pad, y, Strings.Plain("ChronoVsSim_Subtitle"), dim));
        y += LineH;
        if (_vm.HasModelLabel) { y += 4; body.Append(Text(pad, y, _vm.ModelLabel, ink, bold: true)); y += LineH; }
        y += 6;
        body.Append(Chart(pad, y, hover: false, paper));
        y += ChartH + 8;
        // GMP's table (the first column left-aligned, the others right, the lowest-SD row semibold); the sheet is
        // narrower than GMP's window, so the value columns take what their text needs and the name column the rest
        double[] left = new double[8], right = new double[8];
        double[] need = new double[8];
        for (int c = 1; c < 8; c++) need[c] = Math.Max(W(cols[c], true), cells.Count == 0 ? 0 : cells.Max(r => W(r[c], true))) + 14;
        need[0] = Math.Max(60, ChartW - need.Skip(1).Sum());
        for (int c = 0; c < 8; c++)
        {
            double x0 = pad + need.Take(c).Sum();
            left[c] = x0 + 6; right[c] = x0 + need[c] - 6;
        }
        void Row(IReadOnlyList<string> t, bool bold)
        {
            for (int c = 0; c < 8; c++)
                body.Append(c == 0 ? Text(left[c], y + 2, t[c], ink, bold: bold) : Text(right[c], y + 2, t[c], ink, "end", bold));
            y += rowH;
        }
        Row(cols, true);
        for (int i = 0; i < cells.Count; i++) Row(cells[i], _vm.Rows[i].IsBest);
        y += 8;
        foreach (var line in _vm.Summary.Split('\n', StringSplitOptions.RemoveEmptyEntries)) { body.Append(Text(pad, y, line, ink)); y += LineH; }
        y += pad;
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(width)}\" height=\"{N(y)}\" viewBox=\"0 0 {N(width)} {N(y)}\" font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\" font-size=\"{N(12 * _text)}\">"
            + $"<rect width=\"{N(width)}\" height=\"{N(y)}\" fill=\"{back}\"/>" + body + "</svg>";
    }
}

/// <summary>GMP's ChronoVsSimChart as SVG in the active preset's colours: solid chrono averages in the velocity colour,
/// dashed simulated V₀ in the text colour, legend and hover readouts. The Chrono vs Sim window and OBT ▸ Auto Fit… (whose
/// window shows the same control) draw with it.</summary>
internal sealed class ChronoVsSimPainter(PresetColours k, double text, string chargeUnit, string velocityUnit)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const double ChartH = 300, Dot = 4.5;
    double LineH => 15 * text;

    public static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);
    public double W(string s, bool bold = false) => s.Length * (bold ? 7.0 : 6.6) * text;   // text width at 12 px × the factor, near enough for boxes
    public static string Text(double x, double y, string s, string fill, string? anchor = null, bool bold = false) =>
        $"<text x=\"{N(x)}\" y=\"{N(y)}\" fill=\"{fill}\"{(anchor != null ? $" text-anchor=\"{anchor}\"" : "")}{(bold ? " font-weight=\"600\"" : "")} dominant-baseline=\"text-before-edge\">{E(s)}</text>";

    /// <summary>The chart as an svg element at (x, y), <paramref name="chartW"/> wide; with <paramref name="hoverMinW"/> (the
    /// dialog's fit minimum) each dot carries its readout, shown by the page's hover (a saved sheet leaves them out).</summary>
    public string Chart(IReadOnlyList<ChronoVsSimPoint> pts, double chartW, double x, double y, double? hoverMinW)
    {
        var hover = hoverMinW != null;
        string ink = k.Hex("color_diagram_text"), vel = k.Hex("color_diagram_velocity"), back = k.Hex("color_diagram_bg_graph");
        var size = new Size(chartW, ChartH);
        var l = ChronoVsSimChartLayout.Of(pts, size);
        var plot = l.Plot;
        var b = new StringBuilder();
        b.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(chartW)}\" height=\"{N(ChartH)}\" viewBox=\"0 0 {N(chartW)} {N(ChartH)}\"{(hover ? $" data-fit-min=\"{N(hoverMinW!.Value)}\"" : "")} font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\" font-size=\"{N(12 * text)}\">");
        if (hover) b.Append("<style>.cvs-h .tip{display:none}.cvs-h:hover .tip{display:block}</style>");
        b.Append(Inv, $"<rect width=\"{N(chartW)}\" height=\"{N(ChartH)}\" fill=\"{k.Hex("color_diagram_bg")}\"/>");
        b.Append(Inv, $"<rect x=\"{N(plot.X)}\" y=\"{N(plot.Y)}\" width=\"{N(plot.Width)}\" height=\"{N(plot.Height)}\" fill=\"{back}\"/>");
        if (l.IsEmpty)
        {
            b.Append("</svg>");
            return b.ToString();
        }

        // grid, ticks and axes: recessive, the data on top
        string grid = k.Hex("color_diagram_default_div");
        foreach (var v in l.Y.Ticks())
        {
            var yy = Math.Round(l.Y.Map(v, plot.Bottom, plot.Top)) + 0.5;
            b.Append(Inv, $"<line x1=\"{N(plot.Left)}\" y1=\"{N(yy)}\" x2=\"{N(plot.Right)}\" y2=\"{N(yy)}\" stroke=\"{grid}\" stroke-dasharray=\"1 2\" shape-rendering=\"crispEdges\"/>");
            b.Append(Text(plot.Left - 6, yy - LineH / 2, l.Y.Label(v), ink, "end"));
        }
        foreach (var v in l.X.Ticks())
        {
            var xx = Math.Round(l.X.Map(v, plot.Left, plot.Right)) + 0.5;
            b.Append(Inv, $"<line x1=\"{N(xx)}\" y1=\"{N(plot.Top)}\" x2=\"{N(xx)}\" y2=\"{N(plot.Bottom)}\" stroke=\"{grid}\" stroke-dasharray=\"1 2\" shape-rendering=\"crispEdges\"/>");
            b.Append(Text(xx, plot.Bottom + 4, l.X.Label(v), ink, "middle"));
        }
        b.Append(Inv, $"<rect x=\"{N(plot.X + 0.5)}\" y=\"{N(plot.Y + 0.5)}\" width=\"{N(plot.Width - 1)}\" height=\"{N(plot.Height - 1)}\" fill=\"none\" stroke=\"{k.Hex("color_diagram_border_light")}\" shape-rendering=\"crispEdges\"/>");
        b.Append(Text(plot.Center.X, plot.Bottom + 6 + LineH, Strings.Format("ChronoVsSim_AxisCharge", chargeUnit), ink, "middle"));
        b.Append(Text(4, plot.Top - LineH - 6, Strings.Format("ChronoVsSim_AxisVelocity", velocityUnit), ink));

        // sim first (dashed, hollow dots), the measured line over it (solid, filled dots)
        if (l.Sim.Count > 1)
            b.Append(Inv, $"<polyline points=\"{Points(l.Sim)}\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"2\" stroke-dasharray=\"4 3\"/>");
        foreach (var p in l.Sim)
            b.Append(Inv, $"<circle cx=\"{N(p.X)}\" cy=\"{N(p.Y)}\" r=\"{N(Dot - 1)}\" fill=\"{back}\" stroke=\"{ink}\" stroke-width=\"2\"/>");
        if (l.Measured.Count > 1)
            b.Append(Inv, $"<polyline points=\"{Points(l.Measured)}\" fill=\"none\" stroke=\"{vel}\" stroke-width=\"2\"/>");
        foreach (var p in l.Measured)
            b.Append(Inv, $"<circle cx=\"{N(p.X)}\" cy=\"{N(p.Y)}\" r=\"{N(Dot)}\" fill=\"{vel}\" stroke=\"{back}\" stroke-width=\"2\"/>");

        Legend(b, plot, ink, vel, back);
        if (hover)
            for (int i = 0; i < pts.Count; i++)
            {
                Readout(b, l, pts[i], l.Anchor(i, false), size);
                if (pts[i].Sim != null) Readout(b, l, pts[i], l.Anchor(i, true), size);
            }
        b.Append("</svg>");
        return b.ToString();
    }

    /// <summary>A difference with its sign, rounded first so a tiny value reads "0.0", not "+0.0" (GMP's rule).</summary>
    static string Signed(double v)
    {
        var x = Math.Round(v, 1);
        if (x == 0) x = 0;   // no "-0.0"
        return (x > 0 ? "+" : "") + x.ToString("0.0", Inv);
    }

    static string Points(IReadOnlyList<Point> pts) => string.Join(" ", pts.Select(p => $"{N(p.X)},{N(p.Y)}"));

    void Legend(StringBuilder b, Rect plot, string ink, string vel, string back)
    {
        string a = Strings.Plain("ChronoVsSim_LegendMeasured"), c = Strings.Plain("ChronoVsSim_LegendSim");
        double sw = 22, gap = 16, y = plot.Top - LineH - 8;
        double x = plot.Right - (sw + 6 + W(a) + gap + sw + 6 + W(c));
        var cy = y + LineH / 2;
        b.Append(Inv, $"<line x1=\"{N(x)}\" y1=\"{N(cy)}\" x2=\"{N(x + sw)}\" y2=\"{N(cy)}\" stroke=\"{vel}\" stroke-width=\"2\"/>");
        b.Append(Inv, $"<circle cx=\"{N(x + sw / 2)}\" cy=\"{N(cy)}\" r=\"{N(Dot)}\" fill=\"{vel}\"/>");
        b.Append(Text(x + sw + 6, y, a, ink));
        x += sw + 6 + W(a) + gap;
        b.Append(Inv, $"<line x1=\"{N(x)}\" y1=\"{N(cy)}\" x2=\"{N(x + sw)}\" y2=\"{N(cy)}\" stroke=\"{ink}\" stroke-width=\"2\" stroke-dasharray=\"4 3\"/>");
        b.Append(Inv, $"<circle cx=\"{N(x + sw / 2)}\" cy=\"{N(cy)}\" r=\"{N(Dot - 1)}\" fill=\"{back}\" stroke=\"{ink}\" stroke-width=\"2\"/>");
        b.Append(Text(x + sw + 6, y, c, ink));
    }

    /// <summary>GMP's hover readout beside the dot at <paramref name="at"/>: the point's name, charge and values in the
    /// mouse-tip colours, shown while the pointer is on the dot.</summary>
    void Readout(StringBuilder b, ChronoVsSimChartLayout l, ChronoVsSimPoint p, Point at, Size bounds)
    {
        string ink = k.Hex("color_diagram_text");
        string Num(double v) => v.ToString("0.0", Inv);
        var lines = new List<string>
        {
            $"{p.Name}  {p.Charge.ToString("0.0##", Inv)} {chargeUnit}",
            $"{Strings.Plain("ChronoVsSim_LegendMeasured")}: {Num(p.Measured)} {velocityUnit}",
        };
        if (p.Sim is { } s)
        {
            lines.Add($"{Strings.Plain("ChronoVsSim_LegendSim")}: {Num(s)} {velocityUnit}");
            lines.Add($"{Strings.Plain("ChronoVsSim_Diff")}: {Signed(p.Measured - s)} {velocityUnit}");
        }
        double w = lines.Select((t, i) => W(t, i == 0)).Max() + 12, h = lines.Count * LineH + 8;
        var box = l.ReadoutBox(at, new Size(w, h), bounds);
        b.Append(Inv, $"<g class=\"cvs-h\"><circle cx=\"{N(at.X)}\" cy=\"{N(at.Y)}\" r=\"{N(ChronoVsSimChartLayout.Reach)}\" fill=\"none\" pointer-events=\"all\"/><g class=\"tip\">");
        b.Append(Inv, $"<rect x=\"{N(box.X + 0.5)}\" y=\"{N(box.Y + 0.5)}\" width=\"{N(box.Width)}\" height=\"{N(box.Height)}\" fill=\"{k.Hex("color_diagram_mousetip_bg")}\" stroke=\"{k.Hex("color_diagram_mousetip_border")}\"/>");
        double ty = box.Y + 4;
        for (int i = 0; i < lines.Count; i++, ty += LineH) b.Append(Text(box.X + 6, ty, lines[i], ink, bold: i == 0));
        b.Append("</g></g>");
    }
}
