// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb.Features;

/// <summary>Extras ▸ Powder Calibration.. as GMP's PowderCalibrationWindow on GMP's PowderCalibrationViewModel: the
/// load files by powder (ticked files go into the fit), the propellant chart with the grey start curve and the Ba / z1 /
/// z2 drag handles, the model parameters (typed, lockable), BNP1 mode, the offsets per measured charge with their stats,
/// Fit / Reset / Save to user DB / Apply to load files, and the log. GMP's confirm windows (clear, apply, switch powder,
/// update-or-copy, close with an unsaved fit) are asked inline: the dialog shows the question with its buttons.
/// The dialog is opened without a load session; the tool has a gate of its own that GMP's command continuations run
/// under like GMP's UI thread, so the fit runs in the background with GMP's progress bar and Abort (Ctrl+B) while the
/// page polls the dialog. The load open on the page only gives the units and GMP's "current path" (its powder is shown
/// when that file is in the list). The remembered file list lives in the web prefs like GMP's session. The parameters
/// get GMP's sliders under their boxes and the offsets are GMP's PowderCalibrationOffsetsView drawn as SVG (stats, row
/// ticks, the ±25 % bars). After Save to user DB added a copy, GMP's DB entry editor opens over the window through
/// IEntryEditorHost like the Add to DB dialog hosts it.</summary>
public sealed class PowderCalibrationTool : ITool, IEntryEditorHost
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const double ChartW = 470, ChartH = 250;

    readonly AppState _app;
    readonly LoadSession? _s;
    readonly PowderCalibrationViewModel _vm;
    readonly WebDialogs _dialogs;
    readonly PresetColours _k;
    (string Text, IReadOnlyList<ToolAction> Choices)? _question;
    bool _picking;
    // After Save to user DB a new copy opens in the DB entry editor; the save command waits for its answer
    EntryEditorViewModel? _editor;
    TaskCompletionSource<bool>? _editorAnswer;
    TaskCompletionSource _asked = new();
    TaskCompletionSource<string?>? _text;   // the name question GMP asked, waiting for the page's answer
    ToolAsk? _textAsk;
    TaskCompletionSource<CalibrationSaveChoice>? _saveAsk;   // GMP's "update or copy?" asked while its Save waits
    Task? _save;
    // GMP's UI thread for this window: the fit's continuations (model, offsets, log, progress) run under this gate, and the
    // dialog's rows and edits lock it, so a poll during the fit sees settled values
    readonly object _gate = new();
    readonly SynchronizationContext _context;
    // the pictures, drawn again when what they show changes (GMP's models and results are replaced, never changed)
    readonly RenderedSvg<(PowderModel?, PowderModel?, bool, double?, bool, UnitSet)> _chart = new();
    readonly RenderedSvg<(CalibrationResult?, double, UnitSet)> _offsets = new();

    public static void Map(AppState st) => st.Tools.Register("powder-calibration", c => new PowderCalibrationTool(c));

    PowderCalibrationTool(ToolContext c)
    {
        _app = c.App;
        _s = c.Arg("load") is { Length: > 0 } id ? _app.Sessions.Find(id) : null;
        _k = c.App.Colours(c.Arg("theme"));
        var (proxy, state) = WebDialogs.New();
        _dialogs = state;
        _context = new LoadSession.GateContext(_gate);
        // GMP 1.1.41: Remember my settings and the settings it keeps, as MainWindowViewModel loads and saves them
        var remember = _app.Prefs.CalibrationRemember == true;
        var prefs = new CalibrationPrefs { Files = [.. _app.Prefs.CalibrationFiles], Remember = remember, Settings = remember ? _app.Prefs.Calibration : null };
        prefs.Changed = () =>
        {
            _app.Prefs.CalibrationFiles = [.. prefs.Files];
            _app.Prefs.CalibrationRemember = prefs.Remember ? true : null;
            _app.Prefs.Calibration = prefs.Remember ? prefs.Settings : null;
            _app.Prefs.Save();
        };
        var s = _s;
        // The selected load's own model when it has one (Selected?.ModelSettings)
        _vm = new PowderCalibrationViewModel(s?.Vm.ModelSettings ?? _app.Settings,_app.User, proxy, () => _app.Sessions.All.Select(x => x.Document).ToList(),
            Reload, prefs, s?.LoadsFile, () => _app.Units, () => _app.Bnp1, db: _app.Db,
            setUnits: _app.SetUnits,   // Pc / pcd's unit picker sets the app's unit (MainWindowViewModel: _ws.SetUnits)
            chronoDistance: () => _app.Prefs.Obt.ChronoDistance);   // OBT's chronograph distance (MainWindowViewModel: Obt.ChronoDistance)
        // The Save in Kolbe mode asks the User line's name (AskTextAsync): a box over the dialog (ToolAsk.Input)
        _dialogs.Text = (title, suggested) =>
        {
            var parts = title.Split('\n', 2);
            var tcs = _text = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _textAsk = new ToolAsk(parts[0], parts.Length > 1 ? parts[1] : "", [new("line-ok", Strings.WithoutAccessKey(Strings.Plain("Ok"))),
                new("line-cancel", Strings.WithoutAccessKey(Strings.Plain("Cancel")))], Input: suggested);
            _asked.TrySetResult();
            return tcs.Task;
        };
        // One Save saves Gordon's model, then Kolbe's; Gordon's "update the entry or save a dated copy?" is asked
        // when GMP asks it (the window's question with its buttons), and GMP's save goes on with the answer
        _dialogs.CalibrationAsk = name =>
        {
            var tcs = _saveAsk = new TaskCompletionSource<CalibrationSaveChoice>();   // answered inline, under the gates (SaveAnswer)
            _question = (Strings.Format("Calibration_SaveAsk", name),
                [new("save-update", S("Calibration_Update"), true, Default: true), new("save-copy", S("Calibration_Copy"))]);
            _asked.TrySetResult();
            return tcs.Task;
        };
        _dialogs.EntryEditor = editor =>
        {
            _editor = editor;
            _editorAnswer = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _editorAnswer.Task;
        };
    }

    public AppState App => _app;
    public WebDialogs Dialogs => _dialogs;
    public EntryEditorViewModel TakeEditor() => _editor ?? throw new ToolError("GMP asked for no entry editor.");

    /// <summary>The editor's Save / Cancel: GMP's save command goes on (Save writes the editor's result into the copy), its
    /// error box comes back as the message; the page re-reads this window when the editor closes.</summary>
    public async Task<(EntryEditorViewModel? Next, string? Message)> AnswerAsync(bool saved)
    {
        if (_editorAnswer is not { } answer) return (null, null);
        _editor = null;
        _editorAnswer = null;
        _asked = new TaskCompletionSource();
        // GMP's save goes on inline (this window's UI thread is current), under the gate and the database gate as the user
        // DB's other writers
        lock (_gate) lock (_app.DbGate) LoadSession.StartUnder(_context, () => { answer.TrySetResult(saved); return Task.CompletedTask; });
        string? later = null;
        if (_save != null)
        {
            // Kolbe's model is saved after Gordon's and asks its User line's name, which the editor's close can't
            // show: the question is cancelled (GMP's Cancel: Kolbe's stays unsaved) and the next Save asks it
            await Task.WhenAny(_save, _asked.Task);
            if (_text is { } t)
            {
                _text = null;
                _textAsk = null;
                later = "Kolbe's model is not saved yet: press Save to user DB again to name its User line.";
                lock (_gate) LoadSession.StartUnder(_context, () => { t.TrySetResult(null); return Task.CompletedTask; });
            }
            await _save;
        }
        _save = null;
        var notes = _dialogs.TakeNotices();
        if (later != null) notes.Add(later);
        var text = string.Join("\n", notes);
        return (null, text.Length > 0 ? text : null);
    }

    /// <summary>GMP's SaveToUserDb: runs to its end, or up to the editor it asks for after a new copy (the page opens the editor
    /// over this window, "was added" as the message).</summary>
    async Task<ToolResult> SaveAsync()
    {
        _asked = new TaskCompletionSource();
        lock (_app.DbGate) _save = _vm.SaveToUserDbCommand.ExecuteAsync(null);
        return await SaveGoesOn();
    }

    /// <summary>GMP's Save after it started or got an answer: up to its next question (a User line's name, Gordon's update or
    /// copy, the editor of a new copy) or its end.</summary>
    async Task<ToolResult> SaveGoesOn()
    {
        if (_save == null) return Notices(ToolResult.Stay);
        await Task.WhenAny(_save, _asked.Task);
        if (_textAsk is { } ask) { _textAsk = null; return new ToolResult(Ask: ask); }
        if (_saveAsk != null) return Notices(ToolResult.Stay);   // the window shows the question with its buttons
        if (_editor != null) return Notices(new ToolResult(Open: "entry-editor"));
        await _save;
        _save = null;
        return Notices(ToolResult.Stay);
    }

    /// <summary>The page's answer to Gordon's "update or copy?": GMP's Save goes on inline under the gates, as after the editor.</summary>
    async Task<ToolResult> SaveAnswer(CalibrationSaveChoice choice)
    {
        if (_saveAsk is not { } tcs) return ToolResult.Stay;
        _saveAsk = null;
        _question = null;
        _asked = new TaskCompletionSource();
        lock (_gate) lock (_app.DbGate) LoadSession.StartUnder(_context, () => { tcs.TrySetResult(choice); return Task.CompletedTask; });
        return await SaveGoesOn();
    }

    public string Title => Strings.Plain("Calibration_Title");
    public bool Wide => true;
    /// <summary>✕ / Escape = GMP's PowderCalibrationWindow.OnClosing: the Close with its unsaved-fit question.</summary>
    public string? CloseAction => _question != null ? "no" : "close";

    /// <summary>Apply to load files wrote an open load: re-read it under its own gate, as GMP's main window does.</summary>
    void Reload(LoadDocument doc)
    {
        if (_app.Sessions.All.FirstOrDefault(x => x.Document == doc) is not { } s) return;
        lock (s.Gate) GrtLoadFile.Reload(doc);
    }

    /// <summary>The remembered files read in, the newest offsets run and the BNP1 seeding: the dialog shows settled values.
    /// Awaited by the host before each description (no request thread blocks on them); never under the gate:
    /// their continuations need it.</summary>
    public async Task SettleAsync()
    {
        try { await _vm.Ready.WaitAsync(TimeSpan.FromSeconds(90)); } catch (Exception) { }   // a file that fails is a notice
        try { await Task.WhenAll(_vm.Computing, _vm.Bnp1SeedTask).WaitAsync(TimeSpan.FromSeconds(90)); }
        catch (Exception) { }
    }

    // ---------- rows ----------

    static string S(string key) => Strings.Plain(key);
    static string Pct(double? v) => v is { } d ? d.ToString("+0.0%;-0.0%;0.0%", Inv) : "—";

    /// <summary>The tree as a flat list: each powder, then its files.</summary>
    List<(CalibrationPowderNode P, CalibrationFileNode? F)> Nodes()
    {
        var list = new List<(CalibrationPowderNode, CalibrationFileNode?)>();
        foreach (var p in _vm.Powders)
        {
            list.Add((p, null));
            foreach (var f in p.Files) list.Add((p, f));
        }
        return list;
    }

    /// <summary>GMP's Busy: a fit runs in the background and the page polls the dialog while it does.</summary>
    public bool Busy => _vm.Busy;

    public IReadOnlyList<ToolRow> Rows()
    {
        lock (_gate) return RowsCore();
    }

    IReadOnlyList<ToolRow> RowsCore()
    {
        if (_question is { } q) return [ToolRow.Note(q.Text, "warn")];
        var vm = _vm;
        var rows = new List<ToolRow>();
        if (!vm.HasFiles)
            rows.Add(ToolRow.Note("No load files yet: press From open loads, or Add files.. to pick load files from the loads folder.", "dim"));

        // the files by powder beside the chart
        var nodes = Nodes();
        var selected = nodes.FindIndex(n => n.F == null ? ReferenceEquals(n.P, vm.SelectedNode) : ReferenceEquals(n.F, vm.SelectedNode));
        rows.Add(ToolRow.Table("files", [S("Calibration_Files")],
            nodes.Select(n => (IReadOnlyList<string>)[n.F == null ? n.P.Name : "    " + n.F.Name]).ToList(),
            pick: true, selected: selected < 0 ? null : selected,
            bold: nodes.Select((n, i) => (n, i)).Where(t => t.n.F == null).Select(t => t.i).ToList(),
            checks: nodes.Select(n => (bool?)(n.F?.IsChecked ?? n.P.IsChecked)).ToList(), group: "top:2",
            delete: "remove"));   // GMP's OnTreeKey: Delete takes the picked file or powder off the list
        rows.Add(ToolRow.Svg(_chart.Get((vm.Model, vm.StartModel, vm.ShowKolbe, vm.Bnp1Ba, vm.Busy, vm.Units), Chart), "chart", "top:2"));
        rows.Add(ToolRow.Note(S(vm.ShowKolbe ?"Calibration_Bnp1Hint" : "Calibration_Hint"), "dim"));

        // the model
        foreach (var p in vm.Parameters)
            rows.Add(ToolRow.Input("p:" + p.Name, p.Name, p.Text, p.ShowsUnitText ? p.Unit : null, tip: p.Tip, readOnly: vm.Busy || vm.Model == null, group: "params:4",
                slider: p.HasRange ? (p.Minimum, p.Maximum, p.SmallStep, p.SliderValue) : null, sliderKey: "slide:" + p.Name, fieldKeys: true,
                // Pc and pcd pick their unit (kg/m³ or lb/ft³) in the unit column
                units: p.HasUnitChoice ? ("unit:" + p.Name, p.UnitChoices, p.UnitIndex, S("Field_ChangeUnit")) : null));
        if (vm.ShowGordons)
            foreach (var p in vm.Parameters.Where(p => p.Lockable))
                rows.Add(ToolRow.Check("lock:" + p.Name, S("Calibration_Locked") + " " + p.Name, p.IsLocked, "locks:5"));

        // options. GMP (as OBT Auto Fit): which models Fit fits (both ticked at first; Kolbe's greyed, with a
        // note, while the powder has no Kolbe Ba) and, while both can be shown, which one the table, chart and warnings show
        // (GMP's radio buttons as a choice, as the Auto Fit dialog)
        rows.Add(ToolRow.Note(S("AutoFit_FitWith")));   // above the options' grid; the notes below come after it
        rows.Add(ToolRow.Check("fit-gordons", S("AutoFit_ModelGordons"), vm.FitGordons, "opts:3", readOnly: vm.Busy));
        rows.Add(ToolRow.Check("fit-kolbe", S("AutoFit_ModelKolbe"), vm.KolbeTicked, "opts:3", readOnly: vm.Busy || !vm.KolbeAvailable));
        if (vm.CanShowBoth)
            rows.Add(ToolRow.Select("show", S("AutoFit_Show"), [S("AutoFit_ModelGordons"), S("AutoFit_ModelKolbe")], vm.ShowKolbe ? 1 : 0, "opts:3",
                readOnly: vm.Busy));
        if (vm.KolbeNote.Length > 0) rows.Add(ToolRow.Note(vm.KolbeNote, "dim"));
        if (vm.ModelWarning.Length > 0) rows.Add(ToolRow.Note(vm.ModelWarning, "warn"));
        rows.Add(ToolRow.Input("weight", "Pressure weight", vm.PressureWeight.ToString("0.00", Inv), tip: S("Calibration_PressureWeight"), group: "opts:3",
            slider: (0, 1, 0.05, vm.PressureWeight)));
        if (vm.ShowKolbe)
        {
            rows.Add(ToolRow.Select("bnp1base", S("Label_Bnp1Base"), vm.Bnp1BaseChoices, vm.Bnp1BaseIndex, "opts:3"));
            rows.Add(ToolRow.Input("bnp1ba", S("Label_Bnp1Ba"), vm.Bnp1BaText, readOnly: vm.Busy, group: "opts:3", fieldKeys: true));
            if (vm.Bnp1Seeded) rows.Add(ToolRow.Note(S("Label_Bnp1SeededLoad"), "dim"));
            // The BNP1 heat loss the fit runs with, in the derived colour (its tip, Tip_Bnp1HeatLoss, has
            // no web place: note rows carry none)
            rows.Add(ToolRow.Note(vm.Bnp1HeatLossText, "dim"));
            // The chronograph distance from OBT that Kolbe's speeds are worked back from (tip Tip_Bnp1Chrono: no web place)
            rows.Add(ToolRow.Note(vm.Bnp1ChronoText, "dim"));
            rows.Add(ToolRow.Note(vm.Bnp1CovolumeText, "dim"));   // The covolume setting under it (tip Tip_Bnp1Covolume: no web place either)
            if (vm.Bnp1Message.Length > 0) rows.Add(ToolRow.Note(vm.Bnp1Message, "warn"));
        }
        else   // GMP's Ba only button on the model switch's line: ticks every lock box but Ba's, so Fit moves Ba alone
            rows.Add(ToolRow.ButtonRow([new("ba-only", S("Calibration_BaOnly"), Enabled: !vm.Busy && vm.BaOnlyCommand.CanExecute(null))]));

        // the offsets: GMP's PowderCalibrationOffsetsView
        rows.Add(ToolRow.Svg(_offsets.Get((vm.Offsets, _offW, vm.Units), OffsetsSvg), "offsets", fit: "offsize"));   // drawn at the box's width like GMP's control filling its column
        // The fit's values (Gordon's model: Qex / pc / pcd free without a pressure, pc outside smokeless powders'
        // range), then the loads' data-rule warnings in both models, under "Load data warnings" / "BNP1 model data warnings"
        if (vm.HasWarnings)
        {
            rows.Add(ToolRow.Heading(vm.WarningsHeading));
            foreach (var w in vm.Warnings) rows.Add(ToolRow.Note($"{w.Label}: {w.Text}", "warn"));
        }

        // Add files..: the loads folder's files not yet listed (the web has no file dialog)
        if (_picking)
        {
            rows.Add(ToolRow.Heading(S("Calibration_AddFiles")));
            var listed = nodes.Where(n => n.F != null).Select(n => Path.GetFullPath(n.F!.Path)).ToHashSet(StringComparer.FromComparison(RecentFiles.PathComparison));
            var files = FolderLoads().Where(p => !listed.Contains(Path.GetFullPath(p))).ToList();
            if (files.Count == 0) rows.Add(ToolRow.Note("Every load file in the loads folder is already listed.", "dim"));
            else
            {
                rows.Add(ToolRow.Note("Click a load file to add it. Only files with measured velocities are usable.", "dim"));
                rows.Add(ToolRow.Table("addfile", null, files.Select(p => (IReadOnlyList<string>)[_app.LoadsName(p)]).ToList(), pick: true));
            }
        }

        if (vm.Log.Count > 0)
        {
            rows.Add(ToolRow.Heading("Log"));
            foreach (var line in vm.Log.TakeLast(8)) rows.Add(ToolRow.Note(line, "dim"));
        }
        if (vm.Busy) rows.Add(ToolRow.Progress(vm.Progress));   // GMP's ProgressBar above the buttons while the fit runs
        // GMP 1.1.41: Remember my settings, in GMP's bottom bar beside Close (its tip, Calibration_RememberTip:
        // check rows carry none)
        rows.Add(ToolRow.Check("remember", S("Db_FilterRemember"), vm.RememberSettings));
        return rows;
    }

    List<string> FolderLoads()
    {
        try
        {
            return Directory.EnumerateFiles(_app.Opts.Loads, "*", SearchOption.AllDirectories).Where(GrtLoadFile.IsLoadPath)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string[] Stats(DevStats? s) => s == null ? ["0", "—", "—", "—"]
        : [s.Count.ToString(Inv), Pct(s.Average), Pct(s.Sd), Pct(s.Es)];

    // ---------- the offsets (PowderCalibrationOffsetsView) ----------

    /// <summary>The offsets picture's width: GMP's PowderCalibrationOffsetsView measures to the width it is given (its column), so the page
    /// reports its box's width through the "offsize" fit key and the picture is drawn at it; 440 until the page has said.</summary>
    double _offW = 440;
    const double Range = 0.25, Line = 16, RowH = 52, Pad = 6, Box = 11, TextX = Pad + Box + 5, RowsTop = Pad + 4 * Line + Pad;
    static string E(string s) => WebUtility.HtmlEncode(s);
    static string F(double v) => v.ToString("0.##", Inv);

    /// <summary>GMP's offsets view as it paints: the title, the Vmax / Pmax stats in the velocity / pressure colours,
    /// then a row per measured charge with its tick box, head line, detail and the velocity / pressure bars over ±25 %;
    /// a muted dash when no fit has run. A click on a box toggles the charge (data-pick = the row).</summary>
    string OffsetsSvg()
    {
        var o = _vm.Offsets;
        var rows = o?.Rows ?? [];
        var h = Pad + 4 * Line + Pad + rows.Count * RowH + Pad;
        var units = _vm.Units;
        // As wide as its widest line (GMP's NaturalWidth; the text width estimated at 11 px), the box
        // scrolls sideways when that is wider than it, a wider box stretches the bars
        var natural = o == null ? 0 : Math.Ceiling(TextX + rows.SelectMany(r => Lines(r, units)).Select(EstWidth).DefaultIfEmpty(0).Max() + Pad);
        var w = Math.Max(_offW, natural);
        string ink = _k.Hex("color_diagram_text"), muted = _k.Light ? "#6B6B6B" : _k.Hex("color_diagram_cursor_line"),
            vel = _k.Hex("color_diagram_velocity"), pre = _k.Hex("color_diagram_pressure"), danger = _k.Hex("color_diagram_text_error"),
            accent = _k.Hex("color_bar_border");
        var sb = new System.Text.StringBuilder();
        sb.Append(Inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(w)}\" height=\"{F(h)}\" viewBox=\"0 0 {F(w)} {F(h)}\"{(natural > _offW ? $" data-fit-min=\"{F(w)}\"" : "")} font-family=\"system-ui, sans-serif\" font-size=\"11\">");
        void Text(double x, double y, string t, string fill, bool bold = false) =>
            sb.Append(Inv, $"<text x=\"{F(x)}\" y=\"{F(y + Line - 4)}\" fill=\"{fill}\"{(bold ? " font-weight=\"bold\"" : "")}>{E(t)}</text>");
        if (o == null)
        {
            Text(Pad, Pad, "—", muted);
            return sb.Append("</svg>").ToString();
        }
        var y = Pad;
        Text(Pad, y, S("Calibration_Offsets"), ink, bold: true); y += Line;
        double[] cols = [Pad, Pad + 44, Pad + 80, Pad + 140, Pad + 200];
        string[] head = ["", "n", "avg", "sd", "es"];
        for (var i = 1; i < 5; i++) Text(cols[i], y, head[i], muted);
        y += Line;
        void StatRow(string name, DevStats? s, string colour)
        {
            Text(cols[0], y, name, colour);
            var v = Stats(s);
            for (var i = 0; i < 4; i++) Text(cols[i + 1], y, v[i], colour);
            y += Line;
        }
        StatRow("Vmax", o.Vmax, vel);
        StatRow("Pmax", o.Pmax, pre);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var ry = RowsTop + i * RowH;
            var on = !r.Off;
            var main = on ? ink : muted;
            // the check box, with an inflated hit area like GMP's BoxRect(3)
            double bx = Pad, by0 = ry + (Line - Box) / 2;
            sb.Append(Inv, $"<g data-pick=\"{i}\" style=\"cursor:pointer\"><rect x=\"{F(bx - 3)}\" y=\"{F(by0 - 3)}\" width=\"{F(Box + 6)}\" height=\"{F(Box + 6)}\" fill=\"transparent\"/>");
            if (on)
                sb.Append(Inv, $"<rect x=\"{F(bx)}\" y=\"{F(by0)}\" width=\"{F(Box)}\" height=\"{F(Box)}\" rx=\"2\" fill=\"{accent}\"/>"
                    + $"<polyline fill=\"none\" stroke=\"#fff\" stroke-width=\"1.5\" points=\"{F(bx + .22 * Box)},{F(by0 + .52 * Box)} {F(bx + .42 * Box)},{F(by0 + .72 * Box)} {F(bx + .78 * Box)},{F(by0 + .3 * Box)}\"/>");
            else
                sb.Append(Inv, $"<rect x=\"{F(bx + .5)}\" y=\"{F(by0 + .5)}\" width=\"{F(Box - 1)}\" height=\"{F(Box - 1)}\" rx=\"2\" fill=\"none\" stroke=\"{muted}\"/>");
            sb.Append("</g>");
            var lines = Lines(r, units).ToList();
            if (r.Failed)
            {
                Text(TextX, ry, lines[0], on ? danger : muted);
                continue;
            }
            Text(TextX, ry, lines[0], main);
            Text(TextX, ry + Line, lines[1], muted);
            // the bars over ±25 %
            double barX = TextX + 10, barW = Math.Max(40, w - barX - Pad), mid = barX + barW / 2, by = ry + 2 * Line + 2;
            sb.Append(Inv, $"<line x1=\"{F(mid)}\" y1=\"{F(by - 1)}\" x2=\"{F(mid)}\" y2=\"{F(by + 15)}\" stroke=\"{muted}\"/>");
            Bar(r.VmaxDev, by, on ? vel : muted);
            Bar(r.PmaxDev, by + 7, on ? pre : muted);
            void Bar(double? dev, double yy, string colour)
            {
                if (dev is not { } d || !double.IsFinite(d)) return;
                var len = Math.Clamp(d / Range, -1, 1) * barW / 2;
                var x0 = Math.Min(mid, mid + len);
                sb.Append(Inv, $"<rect x=\"{F(x0)}\" y=\"{F(yy)}\" width=\"{F(Math.Abs(len))}\" height=\"6\" fill=\"{colour}\"/>");
                if (Math.Abs(d) > Range)
                    sb.Append(Inv, $"<rect x=\"{F(mid + len - (len > 0 ? 3 : 0))}\" y=\"{F(yy - 2)}\" width=\"3\" height=\"10\" fill=\"{colour}\"/>");
            }
        }
        return sb.Append("</svg>").ToString();
    }

    // GMP's CalibrationOffsetsView: the row's head line and its detail.
    static string Head(CalibrationRow r, UnitSet units) =>
        $"{Path.GetFileNameWithoutExtension(r.File)} · {r.Charge} · {ResultView.Charge(r.ChargeKg, units)}";

    static string Detail(CalibrationRow r, UnitSet units)
    {
        var v = units.Result(Quantity.Velocity);
        var p = units.Result(Quantity.Pressure);
        static string N(double? x, UnitDef? u) => x is { } d ? (u?.FromBase(d) ?? d).ToString("0", Inv) : "—";
        return string.Format(Inv, S("Calibration_RowDetail"), N(r.MeasuredMs, v), N(r.PredictedMs, v), v.Label,
            N(r.MeasuredBar, p), N(r.PredictedBar, p), p.Label, N(r.PercentOfMax, null), N(r.BurnPercent, null));
    }

    /// <summary>A row's text lines as the picture draws them (GMP's Lines): the head with the deviations, or the
    /// failure, then the detail line unless the row failed.</summary>
    static IEnumerable<string> Lines(CalibrationRow r, UnitSet units)
    {
        if (r.Failed)
        {
            yield return Head(r, units) + " — " + S("Calibration_Failed");
            yield break;
        }
        var pm = r.PmaxDev is { } ? Pct(r.PmaxDev) : S("Calibration_NoPressure");
        yield return $"{Head(r, units)}   v {Pct(r.VmaxDev)}   p {pm}";
        yield return Detail(r, units);
    }

    /// <summary>A line's width at the picture's 11 px system-ui, estimated per character (the server has no fonts): a
    /// little generous, so a line ends inside the picture.</summary>
    static double EstWidth(string s)
    {
        double w = 0;
        foreach (var c in s)
            w += c is ' ' or '.' or ',' or ':' or ';' or '·' or 'i' or 'l' or 'j' or 'I' or '|' or '\'' ? 3.2
                : char.IsUpper(c) || c is 'm' or 'w' or '%' or '—' ? 8.6
                : 6.2;
        return w;
    }

    // ---------- the chart (PowderCalibrationWindow.ShowModel + PropellantChartView) ----------

    string Chart()
    {
        var vm = _vm;
        var bnp1 = vm.ShowKolbe;
        var m = vm.Model;
        Func<string, string?>? column = m == null ? null
            : !bnp1 ? m.Text
            : PropellantChart.Bnp1Column(m.Text, vm.Bnp1Ba);   // The book's Ba; none yet = nothing drawn
        Func<string, string?>? startColumn = !bnp1 && vm.StartModel is { } s && m != null && !Equals(s, m) ? s.Text : null;
        column ??= _ => null;
        var texts = new ChartTexts(Strings.Plain("PropChart_AxisZ"), Strings.Plain(bnp1 ? "PropChart_Bnp1Model" : "PropChart_Model"), Strings.Plain("PropChart_TempDeviation"));
        var temperature = vm.Units["pt", Quantity.Temperature];
        var p = PropellantChart.Layout(column, ChartW, ChartH, CartridgeDrawing.EstimateText, texts, temperature, bnp1 ? Bnp1Model.FormFunction : null);
        var start = startColumn == null || p.Empty ? null : StartCurve(p, startColumn);
        return ResultsPane.Svg(p, ChartW, ChartH, _k, start, handles: !bnp1 && !vm.Busy && m != null);
    }

    /// <summary>GMP's PropellantChartView.StartCurve: the start powder's own BaΦ(z) on the picture's scale.</summary>
    static List<Pt> StartCurve(PropellantPicture p, Func<string, string?> column)
    {
        double V(string n) { var v = GrtLoad.Val(column(n) ?? ""); return double.IsFinite(v) ? v : 0; }
        var q = new Propellant { Ba = V("Ba"), a0 = V("a0"), a1 = V("a1"), z1 = V("z1"), z2 = V("z2") };
        if (!(q.Ba > 0) || !PropellantChart.ZbInReach(q)) return [];
        q.AutoCompute_zb();
        var z1 = Math.Clamp(q.z1, 0, 1);
        var plot = p.Plot;
        var bottom = plot.Y + plot.H;
        var pts = new List<Pt>(101);
        for (var i = 0; i <= 100; i++)
        {
            var z = i / 100.0;
            var phi = z <= z1 ? q.PhiProg(z) : q.PhiDeg(z);
            pts.Add(new Pt(plot.X + plot.W * z, Math.Clamp(bottom - q.Ba * phi * p.YPerBa, plot.Y, bottom)));
        }
        return pts;
    }

    // ---------- inputs ----------

    public void Set(string key, ToolInput input) { lock (_gate) SetCore(key, input); }

    void SetCore(string key, ToolInput input)
    {
        var vm = _vm;
        if (_question != null) return;
        switch (key)
        {
            case "files":
                {
                    var nodes = Nodes();
                    if (input.Choice is not { } i || i < 0 || i >= nodes.Count) return;
                    var (p, f) = nodes[i];
                    if (input.Checked is { } on)
                    {
                        if (f != null) f.IsChecked = on;
                        else p.IsChecked = on;
                        return;
                    }
                    vm.SelectedNode = (object?)f ?? p;
                    if (p == vm.SelectedPowder) return;
                    if (vm.HasUnsavedFit)
                        _question = (S("Calibration_SwitchUnsaved"), [new("switch:" + _vm.Powders.IndexOf(p), S("Calibration_SwitchAnyway"), true)]);
                    else vm.SelectPowderAsync(p).GetAwaiter().GetResult();
                    return;
                }
            case "offsets":
                // a click on a row's box toggles the charge like GMP's ChargeToggled; an explicit Checked sets it
                if (vm.Offsets is { } o && input.Choice is { } r && r >= 0 && r < o.Rows.Count)
                    vm.SetChargeOn(o.Rows[r], input.Checked ?? o.Rows[r].Off);
                return;
            case "offsize":   // the page's box width for the offsets picture (GMP's control fills its column)
                if (double.TryParse(input.Text, System.Globalization.NumberStyles.Float, Inv, out var ow)) _offW = Math.Clamp(Math.Round(ow), 240, 1600);
                return;
            case "addfile":
                {
                    var listed = Nodes().Where(n => n.F != null).Select(n => Path.GetFullPath(n.F!.Path)).ToHashSet(StringComparer.FromComparison(RecentFiles.PathComparison));
                    var files = FolderLoads().Where(p => !listed.Contains(Path.GetFullPath(p))).ToList();
                    if (input.Choice is not { } i || i < 0 || i >= files.Count) return;
                    vm.AddFilesAsync([files[i]]).GetAwaiter().GetResult();
                    return;
                }
            case "chart":
                Drag(input.Text ?? "");
                return;
            case "weight":
                if (!double.TryParse((input.Text ?? "").Replace(',', '.'), NumberStyles.Float, Inv, out var w)) throw new ToolError("Enter a number from 0 to 1.");
                vm.PressureWeight = Math.Clamp(w, 0, 1);
                return;
            // The model tick boxes and the shown model's switch, off while a fit runs (GMP's panel IsEnabled = !Busy)
            case "fit-gordons":
                if (!vm.Busy && input.Checked is { } g) vm.FitGordons = g;
                return;
            case "fit-kolbe":
                if (!vm.Busy && vm.KolbeAvailable && input.Checked is { } kb) vm.KolbeTicked = kb;
                return;
            case "show":
                if (!vm.Busy && vm.CanShowBoth && input.Choice is { } sh && sh is 0 or 1) vm.ShowKolbe = sh == 1;
                return;
            case "remember":   // GMP 1.1.41: kept in the prefs at once (CalibrationPrefs.Changed)
                if (input.Checked is { } rm) vm.RememberSettings = rm;
                return;
            case "bnp1base":
                if (input.Choice is { } k) vm.Bnp1BaseIndex = k;
                return;
            case "bnp1ba":
                vm.Bnp1BaText = input.Text ?? "";
                return;
        }
        if (key.StartsWith("p:", StringComparison.Ordinal))
        {
            if (vm.Busy || vm.Model == null) return;
            if (vm.Parameters.FirstOrDefault(p => p.Name == key[2..]) is { } param) param.Text = input.Text ?? "";
        }
        else if (key.StartsWith("slide:", StringComparison.Ordinal))
        {
            // GMP's Slider: its value goes through OnSliderValueChanged = EditModel with the clamped model
            if (vm.Busy || vm.Model == null) return;
            if (vm.Parameters.FirstOrDefault(p => p.Name == key[6..]) is { HasRange: true } param
                && double.TryParse((input.Text ?? "").Replace(',', '.'), NumberStyles.Float, Inv, out var v) && double.IsFinite(v))
                param.SliderValue = Math.Clamp(v, param.Minimum, param.Maximum);
        }
        else if (key.StartsWith("lock:", StringComparison.Ordinal))
        {
            if (vm.Parameters.FirstOrDefault(p => p.Name == key[5..]) is { } param && input.Checked is { } on) param.IsLocked = on;
        }
        else if (key.StartsWith("unit:", StringComparison.Ordinal))
        {
            // GMP's ComboBox SelectedIndex = UnitIndex: the app's unit for pc / pcd
            if (vm.Parameters.FirstOrDefault(p => p.Name == key[5..]) is { HasUnitChoice: true } param && input.Choice is { } i) param.UnitIndex = i;
        }
    }

    /// <summary>A handle was dragged on the page: "name:z:y:shift" in chart units (z along the axis, y in Ba), as
    /// GMP's OnHandleDragged maps it.</summary>
    void Drag(string text)
    {
        if (_vm is not { Model: { } m, Busy: false }) return;
        var parts = text.Split(':');
        if (parts.Length < 3 || !double.TryParse(parts[1], NumberStyles.Float, Inv, out var z) || !double.TryParse(parts[2], NumberStyles.Float, Inv, out var y)) return;
        var shift = parts.Length > 3 && parts[3] == "1";
        _vm.EditModel(parts[0] switch
        {
            "Ba" => PowderCalibrationHandles.DragBa(m, y),
            "z1" => PowderCalibrationHandles.DragZ1(m, z, shift ? null : y),
            "z2" => PowderCalibrationHandles.DragZ2(m, z),
            _ => m,
        });
    }

    // ---------- buttons ----------

    public IReadOnlyList<ToolAction> Actions()
    {
        if (_question is { } q) return [.. q.Choices, new("no", "Cancel")];
        var vm = _vm;
        return
        [
            // GMP's window keys: Ctrl+F / B / R / S are its KeyBindings, Ctrl+A / C its OnKeyDown outside a text box
            new("fit", S("Calibration_Fit"), Primary: true, Enabled: vm.FitCommand.CanExecute(null), Key: "Ctrl+F"),
            new("abort", S("Calibration_Abort"), Enabled: vm.AbortCommand.CanExecute(null), Key: "Ctrl+B"),
            new("reset", S("Calibration_Reset"), Enabled: vm.ResetCommand.CanExecute(null), Key: "Ctrl+R"),
            new("save", S("Calibration_SaveUserDb"), Enabled: vm.SaveToUserDbCommand.CanExecute(null), Key: "Ctrl+S"),
            new("apply", S("Calibration_ApplyFiles"), Enabled: vm.ApplyToFilesCommand.CanExecute(null), Key: "Ctrl+A"),
            // GMP's Undo: the last Save or Apply made in this window taken back (UndoWriteCommand)
            new("undo", S("Calibration_Undo"), Enabled: vm.UndoWriteCommand.CanExecute(null), Tip: S("Calibration_UndoTip")),
            new("add-open", S("Calibration_AddOpenLoads"), Enabled: !vm.Busy),
            new("add-files", _picking ? "Hide files" : S("Calibration_AddFilesButton"), Enabled: !vm.Busy),
            new("remove", S("Calibration_Remove"), Enabled: vm.RemoveCommand.CanExecute(null)),
            new("clear", S("Calibration_Clear"), Enabled: vm.ClearCommand.CanExecute(null), Key: "Ctrl+C"),
            new("close", S("Obt_Close")),
        ];
    }

    /// <summary>GMP's PowderCalibrationWindow.OnDrop: .grtload files dropped on the window are added to the list, none while a fit
    /// runs. The browser hands over the file's bytes, not its place, so the copy is kept in the user folder's "calibration" folder
    /// (a name taken by another file gets a number) and that path goes into the list and GMP's prefs like a dropped file's.</summary>
    public IReadOnlyCollection<string> Uploads => ["drop"];

    public ToolAction? Drop => new("drop", S("Calibration_AddFiles"), Upload: ".grtload,.gmpload", Enabled: !_vm.Busy);

    public Task<ToolResult> DoAsync(string action, string? data) =>
        action == "drop" && data != null ? Gated(() => DropAsync(data))
        : action is "line-ok" or "line-cancel" ? Gated(() => RunAsync(action, data)) : DoAsync(action);

    public Task<ToolResult> DoAsync(string action) => Gated(() => RunAsync(action));

    /// <summary>A button as GMP's UI thread runs it: started under the gate with this window's context, so its continuations
    /// come back under the gate too, and a poll never sees the lists half changed.</summary>
    async Task<ToolResult> Gated(Func<Task<ToolResult>> run)
    {
        ToolResult? r = null;
        Task t;
        lock (_gate) t = LoadSession.StartUnder(_context, async () => r = await run());
        await t;
        return r!;
    }

    async Task<ToolResult> DropAsync(string data)
    {
        if (_vm.Busy) return ToolResult.Stay;
        _dialogs.Notices.Clear();
        var folder = Path.Combine(_app.User.Folder, "calibration");
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(data);
        var ext = GrtLoadFile.ExtensionOf(data);   // .grtload or .gmpload, as dropped
        var dest = Path.Combine(folder, name + ext);
        for (var i = 2; File.Exists(dest) && !File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(data)); i++)
            dest = Path.Combine(folder, $"{name} ({i}){ext}");
        var copied = !File.Exists(dest);
        if (copied) File.Copy(data, dest);
        await _vm.AddFilesAsync([dest]);
        // GMP logs a file it can't read (no measurements) and leaves it out: no copy of it is kept either
        if (copied && !_vm.Powders.SelectMany(n => n.Files).Any(f => string.Equals(Path.GetFullPath(f.Path), dest, RecentFiles.PathComparison)))
            try { File.Delete(dest); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Notices(ToolResult.Stay);
    }

    async Task<ToolResult> RunAsync(string action, string? data = null)
    {
        var vm = _vm;
        _dialogs.Notices.Clear();
        // the answers to a question only count while it is asked (a stale page must not apply or save unasked)
        if (_question == null && (action.StartsWith("switch:", StringComparison.Ordinal) || action.EndsWith("-yes", StringComparison.Ordinal)
            || action is "save-update" or "save-copy" or "no")) return ToolResult.Stay;
        if (action.StartsWith("switch:", StringComparison.Ordinal))
        {
            _question = null;
            if (int.TryParse(action[7..], NumberStyles.Integer, Inv, out var i) && i >= 0 && i < vm.Powders.Count)
                await Confirmed(() => vm.SelectPowderAsync(vm.Powders[i]));
            return Notices(ToolResult.Stay);
        }
        switch (action)
        {
            case "no":
                if (_saveAsk != null) return await SaveAnswer(CalibrationSaveChoice.Cancel);   // GMP's Cancel: Gordon's not saved, Kolbe's goes on
                _question = null;
                return ToolResult.Stay;
            case "fit":
            {
                // GMP's Fit runs in the background with the progress bar and Abort: the command starts here and its
                // continuations run under the tool's gate like GMP's UI thread; the page polls the dialog while Busy
                var run = LoadSession.StartUnder(_context, () => vm.FitCommand.ExecuteAsync(null));
                if (run.IsCompleted) await run;
                else Background.Watch("powder calibration fit", run);
                return Notices(ToolResult.Stay);
            }
            case "abort":
                vm.AbortCommand.Execute(null);
                return ToolResult.Stay;
            case "reset":
                vm.ResetCommand.Execute(null);
                return Notices(ToolResult.Stay);
            case "ba-only":
                if (!vm.Busy) vm.BaOnlyCommand.Execute(null);   // GMP's BaOnlyCommand: the lock boxes, not the model
                return ToolResult.Stay;
            case "save":   // Gordon's "update or copy?" is asked when GMP's Save asks it (CalibrationAsk)
                return await SaveAsync();
            case "save-update":
            case "save-copy":
                return await SaveAnswer(action == "save-update" ? CalibrationSaveChoice.Update : CalibrationSaveChoice.Copy);
            case "line-ok":
            case "line-cancel":
                {
                    if (_text is not { } waiting) return ToolResult.Stay;
                    _text = null;
                    _asked = new TaskCompletionSource();
                    waiting.TrySetResult(action == "line-ok" ? data : null);
                    if (_save == null) return ToolResult.Stay;
                    await Task.WhenAny(_save, _asked.Task);
                    if (_textAsk is { } ask) { _textAsk = null; return new ToolResult(Ask: ask); }
                    if (_editor != null) return Notices(new ToolResult(Open: "entry-editor"));
                    await _save;
                    _save = null;
                    return Notices(ToolResult.Stay);
                }
            case "apply":
                {
                    var files = vm.SelectedPowder?.Files.Where(f => f.IsChecked).Select(f => Path.GetFileName(f.Path)).ToList() ?? [];
                    if (files.Count == 0) throw new ToolError("Tick the load files the powder goes into first.");
                    _question = (Strings.Format("Calibration_ApplyConfirm", string.Join("\n", files)), [new("apply-yes", S("Calibration_Apply"), true, Default: true)]);
                    return ToolResult.Stay;
                }
            case "apply-yes":
                _question = null;
                await Confirmed(() => vm.ApplyToFilesCommand.ExecuteAsync(null));
                return Notices(new ToolResult(Reload: true));
            case "undo":
                // GMP asks nothing; open loads it puts back are reloaded by GMP's code, so the load screen re-reads too
                if (!vm.UndoWriteCommand.CanExecute(null)) return ToolResult.Stay;
                await vm.UndoWriteCommand.ExecuteAsync(null);
                return Notices(new ToolResult(Reload: true));
            case "add-open":
                await vm.AddOpenLoadsCommand.ExecuteAsync(null);
                return Notices(ToolResult.Stay);
            case "add-files":
                _picking = !_picking;
                return ToolResult.Stay;
            case "remove":   // also the list's Delete key: only while GMP's command can run (OnTreeKey)
                if (vm.RemoveCommand.CanExecute(null)) vm.RemoveCommand.Execute(null);
                return Notices(ToolResult.Stay);
            case "clear":
                _question = (S("Calibration_ClearConfirm"), [new("clear-yes", S("Calibration_Clear"), true, Default: true)]);
                return ToolResult.Stay;
            case "clear-yes":
                _question = null;
                await Confirmed(() => vm.ClearCommand.ExecuteAsync(null));
                return Notices(ToolResult.Stay);
            case "close":
                if (!vm.HasUnsavedFit) return ToolResult.Cancel;
                _question = (S("Calibration_CloseUnsaved"), [new("close-yes", S("Calibration_CloseAnyway"), true, Default: true)]);
                return ToolResult.Stay;
            case "close-yes":
                return ToolResult.Cancel;
            default:
                throw new ToolError("Unknown action.");
        }
    }

    /// <summary>Runs a command whose ConfirmAsync the page already answered yes to: GMP asks before its first await, so the
    /// yes is reset as the command returns its task, never kept across the await.</summary>
    async Task Confirmed(Func<Task> run)
    {
        Task t;
        _dialogs.Yes = true;
        try { t = run(); }
        finally { _dialogs.Yes = false; }
        await t;
    }

    ToolResult Notices(ToolResult r)
    {
        if (_dialogs.Notices.Count == 0) return r;
        var text = string.Join("\n", _dialogs.Notices);
        _dialogs.Notices.Clear();
        return r with { Message = r.Message == null ? text : r.Message + "\n" + text };
    }

    public void Close()
    {
        lock (_gate)
        {
            if (_text is { } t) { _text = null; t.TrySetResult(null); }
            if (_saveAsk is { } q) { _saveAsk = null; _question = null; q.TrySetResult(CalibrationSaveChoice.Cancel); }
            if (_editorAnswer is { } a) { _editor = null; _editorAnswer = null; a.TrySetResult(false); }   // the copy stays as saved
            _vm.Cancel();
        }
    }
}
