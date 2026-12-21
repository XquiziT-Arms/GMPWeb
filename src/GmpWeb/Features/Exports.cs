// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's three export windows as tool dialogs: File ▸ Save the simulation results as.. (ExportResultsViewModel,
/// the file as a download), File ▸ Save the results chart as an image.. (ExportDiagramViewModel; the page draws the picture
/// from the choice this dialog hands back) and Save the cartridge drawing as an image.. (ExportDrawingViewModel, from the
/// drawing pane's export icon or the Cartridge Designer; the sheet is drawn here as SVG and the page rasterizes it).
/// The settings live in gmp-web-prefs.json like GMP's session entries.</summary>
public static class Exports
{
    public static void Map(AppState st)
    {
        st.Tools.Register("exportresults", c => new ExportResultsTool(c));
        st.Tools.Register("exportdiagram", c => new ExportDiagramTool(c));
        st.Tools.Register("exportdrawing", c => new ExportDrawingTool(c));
    }

    internal static string S(string key) => Strings.Plain(key);
}

/// <summary>GMP's "Export simulation results" window on its view model: the specs and result values to include, the
/// whole ladder or the shown load, the format, the curves and their resolution. Export = the file as a download (CSV, a
/// folder in GMP, comes as a zip of it).</summary>
sealed class ExportResultsTool(ToolContext c) : ITool
{
    readonly LoadSession _s = c.Load;
    readonly AppState _app = c.App;
    readonly ExportResultsViewModel _vm = new(c.App.Prefs.ExportResults ?? ExportResultsConfig.Default);

    public string Title => Exports.S("ExpRes_Title");

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow> { ToolRow.Heading(Exports.S("ExpRes_Specs")) };
        rows.AddRange(_vm.Specs.Select(t => ToolRow.Check("spec:" + t.Key, t.Label, t.Ticked, "specs:2")));
        rows.Add(ToolRow.Heading(Exports.S("ExpRes_Results")));
        rows.AddRange(_vm.Results.Select(t => ToolRow.Check("res:" + t.Key, t.Label, t.Ticked, "res:2")));
        rows.Add(ToolRow.Heading(Exports.S("ExpRes_Load")));
        rows.Add(ToolRow.Select("ladder", Exports.S("ExpRes_Load"), [Exports.S("ExpRes_LadderAll"), Exports.S("ExpRes_LadderActive")], _vm.LadderAll ? 0 : 1));
        rows.Add(ToolRow.Select("format", Exports.S("ExpRes_Format"), _vm.Formats, _vm.Format));
        rows.Add(ToolRow.Check("curves", Exports.S("ExpRes_Curves"), _vm.Curves));
        rows.Add(ToolRow.Input("resolution", Exports.S("ExpRes_Resolution"), _vm.Resolution.ToString(CultureInfo.InvariantCulture), "%", readOnly: !_vm.Curves));
        rows.Add(ToolRow.Check("show", Exports.S("ExpDia_ShowAfter"), _vm.ShowAfter));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("export", Exports.S("ExpRes_Export"), Primary: true, Default: true),
        new("close", Exports.S("ExpRes_Close")),
    ];

    public void Set(string key, ToolInput input)
    {
        if (key.StartsWith("spec:") && input.Checked is { } sp) { _vm.Specs.First(t => t.Key == key[5..]).Ticked = sp; return; }
        if (key.StartsWith("res:") && input.Checked is { } rs) { _vm.Results.First(t => t.Key == key[4..]).Ticked = rs; return; }
        switch (key)
        {
            case "ladder" when input.Choice is { } l: _vm.LadderAll = l == 0; break;
            case "format" when input.Choice is { } f: _vm.Format = Math.Clamp(f, 0, _vm.Formats.Count - 1); break;
            case "curves" when input.Checked is { } cv: _vm.Curves = cv; break;
            case "show" when input.Checked is { } sh: _vm.ShowAfter = sh; break;
            case "resolution":
                if (!int.TryParse(input.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) || r is < 1 or > 100)
                    throw new ToolError("The resolution is a whole number from 1 to 100 %.");
                _vm.Resolution = r;
                break;
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action == "close") return ToolResult.Cancel;
        if (action != "export") throw new ToolError($"Unknown action {action}.");
        var (config, show) = _vm.Accept();
        _app.Prefs.ExportResults = config;
        _app.Prefs.Save();
        // GMP exports the computed results; a pending compute is waited for here instead of refused. Read again
        // as GMP does: when the wait ran out (or the input changed since), a pending compute has no results yet.
        await _s.WaitComputedAsync(TimeSpan.FromSeconds(30));
        ToolFile file;
        lock (_s.Gate)
        {
            if (_s.Workspace.CurrentStateOf(_s.Document)?.Outcome is not { } outcome) throw new ToolError(Exports.S("ExpRes_NoResults"));
            var format = config.Format;
            var name = _s.Document.Caption + "." + format;
            var tree = ResultsExport.Tree(_s.Document, outcome, _s.Workspace.Units, config, name);
            file = format switch
            {
                "json" => new ToolFile(name, ResultsExport.Json(tree), "application/json", Show: show),
                "ods" => new ToolFile(name, Convert.ToBase64String(ResultsExport.Ods(tree)), "application/vnd.oasis.opendocument.spreadsheet", Base64: true, Show: show),
                "csv" => new ToolFile(_s.Document.Caption + ".csv.zip", Convert.ToBase64String(CsvZip(name, tree)), "application/zip", Base64: true, Show: show),
                _ => new ToolFile(name, ResultsExport.Xml(tree), "application/xml", Show: show),
            };
        }
        return new ToolResult(Close: true, Download: file);
    }

    /// <summary>GMP's CSV export is a folder of files named after the load; a browser gets it zipped.</summary>
    static byte[] CsvZip(string name, System.Text.Json.Nodes.JsonObject tree)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gmpweb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var folder = ResultsExport.Write(Path.Combine(dir, name), tree, "csv");
            using var ms = new MemoryStream();
            ZipFile.CreateFromDirectory(folder, ms, CompressionLevel.Optimal, includeBaseDirectory: true);
            return ms.ToArray();
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}

/// <summary>GMP's "Save the results chart as an image" window on its view model: size in pixels, what to draw (complete
/// header + diagram, diagram only, propellant graph only), the colour style and Show exported file. OK hands the choice
/// to the page (js/results.js draws the picture from the live chart), the size and output kept like GMP's prefs. The
/// page's theme stands in for GMP's "currently used preset" (arg theme: light | dark).</summary>
sealed class ExportDiagramTool(ToolContext c) : ITool
{
    readonly AppState _app = c.App;
    readonly ExportDiagramViewModel _vm = new(c.App.Prefs.ExportDiagram);
    readonly bool _light = c.Arg("theme") != "dark";

    public string Title => Exports.S("ExpDia_Title");

    public IReadOnlyList<ToolRow> Rows()
    {
        var bad = $"1 … {ExportDiagramViewModel.MaxSize} px, at most {ExportDiagramViewModel.MaxPixels / 1e6:0} Mpx together";
        return
        [
            ToolRow.Input("width", Exports.S("ExpDia_Width"), _vm.Width, "px", _vm.WidthInvalid ? bad : null),
            ToolRow.Input("height", Exports.S("ExpDia_Height"), _vm.Height, "px", _vm.HeightInvalid ? bad : null),
            ToolRow.Select("output", Exports.S("ExpDia_Output"), _vm.Outputs, _vm.Output),
            ToolRow.Select("style", Exports.S("ExpDia_Style"), _vm.Styles, _vm.Style),
            ToolRow.Check("show", Exports.S("ExpDia_ShowAfter"), _vm.ShowAfter),
        ];
    }

    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("ok", "OK", Primary: true, Enabled: _vm.IsValid, Default: true),
        new("cancel", Exports.S("Cancel")),
    ];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "width": _vm.Width = input.Text ?? ""; break;
            case "height": _vm.Height = input.Text ?? ""; break;
            case "output" when input.Choice is { } o: _vm.Output = o; break;
            case "style" when input.Choice is { } s: _vm.Style = s; break;
            case "show" when input.Checked is { } sh: _vm.ShowAfter = sh; break;
        }
    }

    public Task<ToolResult> DoAsync(string action)
    {
        if (action == "cancel") return Task.FromResult(ToolResult.Cancel);
        if (action != "ok") throw new ToolError($"Unknown action {action}.");
        if (_vm.Accept() is not { } choice) throw new ToolError("The size is not valid.");
        _app.Prefs.Save();
        var data = JsonSerializer.Serialize(new
        {
            output = (int)choice.Output, width = choice.Width, height = choice.Height,
            light = _vm.Style == 1 || _vm.Style == 0 && _light, showAfter = choice.ShowAfter,
        });
        return Task.FromResult(new ToolResult(Close: true, Data: data));
    }
}

/// <summary>GMP's "Save the cartridge drawing as an image" window on its view model, for the open load's caliber or the
/// Cartridge Designer's (arg tool = the designer dialog's id): page format with portrait / landscape, size and line
/// thickness in the case length's unit, colours, 3D-effect, Glow/Shadow, dimensioning, dimensions table, Show exported
/// file. Save image = the sheet drawn by Drawing.ExportSvg at the page's pixel size, which the page rasterizes and sends
/// back as the PNG to download; the window stays open like GMP's.</summary>
sealed class ExportDrawingTool : ITool
{
    readonly AppState _app;
    readonly ExportDrawingViewModel _vm;
    // GMP's one shared config is one user's app; here every dialog keeps its own, seeded from this user's prefs
    readonly ExportDrawingPrefs _prefs = new();
    readonly Func<string, string?> _column;
    readonly UnitSet _units;
    readonly string _name;
    readonly double _text;   // View ▸ Size of text and toolbar.. Diagram: GMP's PaintExport measures and paints the sheet's texts at it

    public ExportDrawingTool(ToolContext c)
    {
        _app = c.App;
        _text = c.TextScale;
        LoadDocument doc;
        if (c.Arg("tool") is { } id)
        {
            if (c.App.Tools.Find(id) is not CartridgeDesignerTool designer) throw new ToolError("The Cartridge Designer is closed; open it again.");
            (doc, _units) = (designer.Document, designer.Units);
        }
        else (doc, _units) = (c.Load.Document, c.Load.Vm.Units);
        _column = n => doc.GetVar("caliberfile", n);
        _name = _column("cipname") is { Length: > 0 } cip ? cip : "caliber";
        _prefs.Config = c.App.Prefs.ExportDrawing ?? new();
        _vm = new ExportDrawingViewModel(_prefs, _units["caselen", Quantity.Length], WebDialogs.New().Dialogs, _column, _units, _name);
        Keep();
    }

    public string Title => Exports.S("ExpDrw_Title");

    ExportDrawingConfig Config => _prefs.Config;

    public IReadOnlyList<ToolRow> Rows()
    {
        string u = _vm.Unit.Symbol;
        return
        [
            ToolRow.Heading(Exports.S("ExpDrw_Format")),
            ToolRow.Select("format", Exports.S("ExpDrw_Size"), _vm.Formats.Select(f => f.Caption).ToList(), _vm.Formats.ToList().IndexOf(_vm.Format)),
            // GMP's two radio buttons under the size, unlabelled
            ToolRow.Select("direction", "", [Exports.S("ExpDrw_Portrait"), Exports.S("ExpDrw_Landscape")], _vm.Landscape ? 1 : 0, readOnly: !_vm.DirectionEnabled),
            ToolRow.Input("width", Exports.S("ExpDrw_Width"), _vm.WidthText, u),
            ToolRow.Input("height", Exports.S("ExpDrw_Height"), _vm.HeightText, u),
            ToolRow.Input("pen", Exports.S("ExpDrw_PenSize"), _vm.PenText, u),
            ToolRow.Check("colors", Exports.S("ExpDrw_Colors"), _vm.Colors),
            ToolRow.Check("effect3d", Exports.S("ExpDrw_Effect3D"), _vm.Effect3D, readOnly: !_vm.Effect3DEnabled),
            ToolRow.Check("shadow", Exports.S("ExpDrw_Glow"), _vm.Shadow, readOnly: !_vm.ShadowEnabled),
            ToolRow.Check("dimensioning", Exports.S("ExpDrw_Dimensioning"), _vm.Dimensioning),
            ToolRow.Check("table", Exports.S("ExpDrw_DimensionsTable"), _vm.DimensionsTable),
            ToolRow.Check("show", Exports.S("ExpDrw_ShowAfter"), _vm.ShowAfter),
        ];
    }

    public IReadOnlyList<ToolAction> Actions()
    {
        // the picture the Save button rasterizes: only when the size is valid (GMP's CanSave and DrawingPicture.Png's checks)
        string? picture = null;
        if (_vm.CanSave)
        {
            try { picture = Drawing.ExportSvg(_column, _units, DrawingExport.Normalise(Config, _vm.Unit, false), _text); }
            catch (ToolError) { }
        }
        return
        [
            new("save", Exports.S("ExpDrw_Save"), Primary: true, Enabled: picture != null, Picture: picture, Scale: 1, Default: true),
            new("close", Exports.S("ExpDrw_Close")),
        ];
    }

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "format" when input.Choice is { } f && f >= 0 && f < _vm.Formats.Count: _vm.Format = _vm.Formats[f]; break;
            case "direction" when input.Choice is { } d: _vm.Landscape = d == 1; break;
            case "width": _vm.WidthText = input.Text ?? ""; break;
            case "height": _vm.HeightText = input.Text ?? ""; break;
            case "pen": _vm.PenText = input.Text ?? ""; break;
            case "colors" when input.Checked is { } co: _vm.Colors = co; break;
            case "effect3d" when input.Checked is { } e3: _vm.Effect3D = e3; break;
            case "shadow" when input.Checked is { } sh: _vm.Shadow = sh; break;
            case "dimensioning" when input.Checked is { } di: _vm.Dimensioning = di; break;
            case "table" when input.Checked is { } ta: _vm.DimensionsTable = ta; break;
            case "show" when input.Checked is { } so: _vm.ShowAfter = so; break;
        }
        // the typed fields and switches reach the dialog's config through the view model's SetFormat only on a format
        // change; GMP writes them on Save (SetFormat(false)); here every change is kept
        _prefs.Config = DrawingExport.Normalise(new ExportDrawingConfig(_vm.Format.Format.Name,
            DrawingExport.ParseMm(_vm.WidthText, _vm.Unit), DrawingExport.ParseMm(_vm.HeightText, _vm.Unit), DrawingExport.ParseMm(_vm.PenText, _vm.Unit),
            _vm.Landscape, _vm.Colors, _vm.Effect3D, _vm.Shadow, _vm.Dimensioning, _vm.DimensionsTable, _vm.ShowAfter), _vm.Unit, false);
        Keep();
    }

    void Keep()
    {
        _app.Prefs.ExportDrawing = Config;
        _app.Prefs.Save();
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action == "close") return Task.FromResult(ToolResult.Cancel);
        if (action != "save") throw new ToolError($"Unknown action {action}.");
        // the page rasterized the sheet; GMP's SetFormat(false) clamped the sizes before the picture was made
        const string prefix = "data:image/png;base64,";
        if (data == null || !data.StartsWith(prefix, StringComparison.Ordinal)) throw new ToolError(Exports.S("ExpDrw_Failed"));
        var file = new ToolFile(_name + ".png", data[prefix.Length..], "image/png", Base64: true, Show: Config.ShowAfter);
        return Task.FromResult(ToolResult.Stay with { Download = file });
    }
}
