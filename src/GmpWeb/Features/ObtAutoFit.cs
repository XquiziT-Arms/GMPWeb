// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>The OBT window's Auto Fit as GMP's ObtAutoFitWindow: GMP's ObtViewModel.AutoFitAsync builds
/// the ObtAutoFitViewModel and asks the dialog proxy to show it; the OBT tool answers by opening this dialog over itself
/// and the command waits until it closes. GMP's three steps: 1 = the strings with the Use ticks over GMP's check of the
/// original powder (the chart as the Chrono vs Sim window paints it, the suggestion, the stats, the warning; Cancel / Fit),
/// 2 = the fit's progress (Stop), 3 = the verdict, the charge range, what changed and the name it saves under (Back /
/// Don't use / Use); since GMP 1.1.20 the table has the predicted peak pressure before / after and step 3 the top ticked
/// charge's speed and pressure, with a cautioned verdict when the fit's pressures can't be trusted. GMP's check and fit run on the pool and post their results under the load's gate; the page re-reads
/// the dialog while they run (Busy).</summary>
sealed class ObtAutoFitTool : ITool
{
    readonly ObtTool _parent;
    readonly LoadSession _s;
    readonly ObtAutoFitViewModel _vm;
    readonly PresetColours _k;
    readonly double _text;
    double _chartW = 780;
    double MinChartW => Math.Round(480 * _text);
    readonly RenderedSvg<(object, string, string, double)> _chart = new();

    public static void Map(AppState st) => st.Tools.Register("obt-auto-fit", c =>
    {
        var colours = c.App.Colours(c.Arg("theme"));
        if (c.App.Tools.Find(c.Arg("tool") ?? "") is ObtTool { AutoFit: { } asked } parent)
            return new ObtAutoFitTool(parent, c.Load, asked, colours, c.TextScale);
        // Opened on its own (not from the OBT window's button): run GMP's OBT ▸ Auto Fit over a fresh OBT view model of the
        // load, as the button would; GMP asks for the window before its first await, so the answer is known here.
        var obt = new ObtTool(c.App, c.Load);
        c.Load.Dialogs.Notices.Clear();
        var run = obt.BeginAutoFit();
        if (obt.AutoFit is { } vm) return new ObtAutoFitTool(obt, c.Load, vm, colours, c.TextScale);
        var why = c.Load.Dialogs.Notices.ToList();
        c.Load.Dialogs.Notices.Clear();
        return new Message(run.IsCompleted && why.Count > 0 ? why : [Strings.Plain("Obt_AutoFitTip")]);
    });

    /// <summary>GMP didn't open the window (no chronograph distance or BC on the load, GMP's AutoFit_NoStrings box): its text.</summary>
    sealed class Message(IReadOnlyList<string> lines) : ITool
    {
        public string Title => Strings.Plain("AutoFit_Title");
        public IReadOnlyList<ToolRow> Rows() => lines.Select(l => ToolRow.Note(l)).ToList();
        public IReadOnlyList<ToolAction> Actions() => [new("close", Strings.Plain("Obt_Close"), Default: true)];
        public void Set(string key, ToolInput input) { }
        public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);
    }

    ObtAutoFitTool(ObtTool parent, LoadSession s, ObtAutoFitViewModel vm, PresetColours k, double text)
    {
        (_parent, _s, _vm, _k, _text) = (parent, s, vm, k, text);
        _chartW = Math.Max(_chartW, MinChartW);
    }

    public string Title => Strings.Plain("AutoFit_Title");
    public bool Wide => true;
    public bool Busy => _vm.Checking || _vm.IsFitting;

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow> { ToolRow.Heading(_vm.StepTitle), ToolRow.Note(_vm.StepHelp) };
        if (!_vm.IsResult) rows.Add(ToolRow.Note(_vm.OriginText, "dim"));
        // Which models to fit (both ticked at first; changeable in step 1, Kolbe's only with a Kolbe Ba to start
        // from) and, when both can be shown, which one the table, chart and verdict show (GMP's radio buttons as a choice)
        rows.Add(ToolRow.Note(Strings.Plain("AutoFit_FitWith")));
        rows.Add(ToolRow.Check("fit-gordons", Strings.Plain("AutoFit_ModelGordons"), _vm.FitGordons, readOnly: !_vm.IsPick));
        rows.Add(ToolRow.Check("fit-kolbe", Strings.Plain("AutoFit_ModelKolbe"), _vm.FitKolbe, readOnly: !_vm.IsPick || !_vm.KolbeAvailable));
        if (_vm.CanShowBoth)
            rows.Add(ToolRow.Select("show", Strings.Plain("AutoFit_Show"),
                [Strings.Plain("AutoFit_ModelGordons"), Strings.Plain("AutoFit_ModelKolbe")], _vm.ShowKolbe ? 1 : 0));
        if (_vm.KolbeNote.Length > 0) rows.Add(ToolRow.Note(_vm.KolbeNote, "dim"));
        rows.Add(ToolRow.Svg(_chart.Get((_vm.Points, _vm.ChargeUnit, _vm.VelocityUnit, _chartW),
            () => new ChronoVsSimPainter(_k, _text, _vm.ChargeUnit, _vm.VelocityUnit).Chart(_vm.Points, _chartW, 0, 0, MinChartW)), fit: "chartsize"));
        // GMP 1.1.20: the predicted peak pressure before the fit (every step) and after it (step 3)
        List<string> cols = [Strings.Plain("ChronoVsSim_Name"), _vm.ChargeHeader, _vm.MuzzleHeader, _vm.SimHeader, Strings.Plain("AutoFit_Gap"), _vm.PeakHeader];
        if (_vm.IsResult) cols.AddRange([_vm.SimAfterHeader, Strings.Plain("AutoFit_GapAfter"), _vm.PeakAfterHeader]);
        rows.Add(new ToolRow
        {
            Kind = "table", Key = "rows", Label = Strings.Plain("AutoFit_Use_Column"), Cols = cols,
            Cells = _vm.Rows.Select(r => (IReadOnlyList<string>)(_vm.IsResult
                ? [r.Name, r.Charge, r.Muzzle, r.Sim, r.Gap, r.Peak, r.SimAfter, r.GapAfter, r.PeakAfter]
                : [r.Name, r.Charge, r.Muzzle, r.Sim, r.Gap, r.Peak])).ToList(),
            Checks = _vm.Rows.Select(r => (bool?)r.IsTicked).ToList(),
            Dim = _vm.IsPick ? null : _vm.Rows.Select((r, i) => (r, i)).Where(x => !x.r.IsTicked).Select(x => x.i).ToList(),
        });
        if (_vm.IsPick)
        {
            if (_vm.Checking) rows.Add(ToolRow.Note(Strings.Plain("AutoFit_Checking"), "dim"));
            if (_vm.SuggestionText.Length > 0) rows.Add(ToolRow.Note(_vm.SuggestionText));
            if (_vm.PickText.Length > 0) rows.Add(ToolRow.Note(_vm.PickText));
            if (_vm.HasWarning) rows.Add(ToolRow.Note(_vm.Warning, "warn"));
        }
        else if (_vm.IsFitting)
        {
            rows.Add(ToolRow.Note(_vm.ProgressText));
            rows.Add(ToolRow.Progress(_vm.Progress));
        }
        else
        {
            // GMP 1.1.20: a cautioned fit's verdict has a line per reason; then speed and peak pressure at the top ticked charge
            foreach (var line in _vm.Verdict.Split('\n')) rows.Add(ToolRow.Note(line, _vm.VerdictGood ? "good verdict" : "err verdict"));
            if (_vm.PressureText.Length > 0) rows.Add(ToolRow.Note(_vm.PressureText));
            rows.Add(ToolRow.Note(_vm.RangeText));
            rows.Add(ToolRow.Note(Strings.Plain("AutoFit_Changes")));
            foreach (var change in _vm.Changes) rows.Add(ToolRow.Note(change));
            foreach (var line in _vm.SaveText.Split('\n')) rows.Add(ToolRow.Note(line));   // one line per fitted model
        }
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions() => _vm.Step switch
    {
        1 => [new("cancel", Strings.Plain("Cancel")), new("fit", Strings.Plain("AutoFit_Fit"), true, _vm.FitCommand.CanExecute(null), Default: true)],
        2 => [new("stop", Strings.Plain("AutoFit_Stop"))],
        _ => [new("back", Strings.Plain("AutoFit_Back")), new("dont-use", Strings.Plain("AutoFit_DontUse")),
              new("use", Strings.Plain("AutoFit_Use"), true, _vm.CanUse)],
    };

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "chartsize" when double.TryParse(input.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w):
                _chartW = Math.Clamp(Math.Round(w), MinChartW, 1600);
                break;
            case "rows" when input.Choice is { } i && i >= 0 && i < _vm.Rows.Count && input.Checked is { } on:
                if (!_vm.IsPick || !_vm.Rows[i].CanTick) throw new ToolError("The ticks can be changed in the first step only.");
                _vm.Rows[i].IsTicked = on;
                break;
            case "fit-gordons" when input.Checked is { } on:
                if (!_vm.IsPick) throw new ToolError("The models can be changed in the first step only.");
                _vm.FitGordons = on;
                break;
            case "fit-kolbe" when input.Checked is { } on:
                if (!_vm.IsPick || !_vm.KolbeAvailable) throw new ToolError("Kolbe's model can't be ticked now.");
                _vm.FitKolbe = on;
                break;
            case "show" when input.Choice is { } i && i is 0 or 1:
                if (!_vm.CanShowBoth) throw new ToolError("Only one model can be shown.");
                _vm.ShowKolbe = i == 1;
                break;
        }
    }

    public async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "fit":
                // GMP's fit runs on the pool; its progress and result post under the load's gate and the page polls (Busy)
                _ = _vm.FitCommand.ExecuteAsync(null);
                return ToolResult.Stay;
            case "stop":
                _vm.StopCommand.Execute(null);
                return ToolResult.Stay;
            case "back":
                _vm.BackCommand.Execute(null);
                return ToolResult.Stay;
            case "use":
                _s.Dialogs.Notices.Clear();
                await _vm.UseCommand.ExecuteAsync(null);   // GMP's accept saves the fitted powder in the user's own database
                // the load takes the powder and/or Kolbe's Ba (either can be used alone)
                return Extras.WithNotices(_s, _vm.Used != null || _vm.UsedKolbe != null ? ToolResult.Done : ToolResult.Stay);
            default:   // Cancel / Don't use / ✕: nothing is changed
                _vm.CloseCommand.Execute(null);
                return ToolResult.Cancel;
        }
    }

    /// <summary>GMP's window Closing: a running check or fit stops, and the OBT window's command goes on (UseFitted when Used).</summary>
    public void Close()
    {
        _vm.Cancel();
        _parent.AutoFitClosed(_vm);
    }
}
