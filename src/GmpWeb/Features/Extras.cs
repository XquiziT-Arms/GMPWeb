// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Text;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Core.Report;

namespace GmpWeb.Features;

/// <summary>GMP's Extras menu in the tool-dialog framework (Tools.cs): the unit converter, the burn rate chart, the
/// black powder calculator, "Choose which results are shown", the parametric powder search, OBT
/// and the ballistic calculator. Each wraps the view model GMP's own window binds to, so the numbers are GMP's.</summary>
public static class Extras
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        st.Tools.Register("unit-converter", c => new UnitConverterTool(c.App));
        st.Tools.Register("black-powder", c => new BlackPowderTool(c.App, c.Session));
        st.Tools.Register("black-powder-graphs", c => new BlackPowderGraphsTool(c));
        st.Tools.Register("burn-rate", c => new BurnRateTool(c.App, c.Session, c.Arg("theme")));
        st.Tools.Register("result-values", c => new ResultValuesTool(c.App));
        st.Tools.Register("powder-search", c => new PowderSearchTool(c.App, c.Load));
        st.Tools.Register("obt", c => new ObtTool(c.App, c.Load));
        ObtAutoFitTool.Map(st);
        st.Tools.Register("ballistic", c => new BallisticTool(c.App, c.Load));
        BcTruingTool.Map(st);
    }

    internal static string S(string key) => Strings.Plain(key);
    internal static string Trim(string s) => s.TrimEnd('.', ':', ' ');

    /// <summary>The notices GMP's dialogs raised while a tool ran, as the message of the result (or a ToolError).</summary>
    internal static ToolResult WithNotices(LoadSession s, ToolResult r, bool error = false) => WithNotices(s.Dialogs, r, error);

    internal static ToolResult WithNotices(WebDialogs d, ToolResult r, bool error = false)
    {
        var taken = d.TakeNotices();
        if (taken.Count == 0) return r;
        var text = string.Join("\n", taken);
        if (error) throw new ToolError(text);
        return r with { Message = r.Message == null ? text : r.Message + "\n" + text };
    }

    internal static ToolAction Close(string key = "UnitConv_Close") => new("close", S(key));
}

/// <summary>Extras → Unit converter.</summary>
sealed class UnitConverterTool(AppState app) : ITool
{
    readonly UnitConverterViewModel _vm = new(app.Prefs.UnitConverter);
    List<string> AllUnits => _vm.Families.SelectMany(f => f).ToList();

    public string Title => Extras.S("UnitConv_Title");
    public string? Help => "doku:unitcalculator";

    public IReadOnlyList<ToolRow> Rows()
    {
        var all = AllUnits;
        var to = _vm.ToUnits;
        return
        [
            ToolRow.Note(Extras.S("UnitConv_Descr"), "dim"),
            ToolRow.Select("from", Extras.S("UnitConv_From"), all.Select(UnitConverter.Label).ToList(), all.IndexOf(_vm.From)),
            ToolRow.Input("fromValue", _vm.FromLabel, _vm.FromValue, _vm.From),
            ToolRow.Select("to", Extras.S("UnitConv_To"), to.Select(u => u.Label).ToList(), to.ToList().FindIndex(u => u.Unit == _vm.To)),
            ToolRow.Input("toValue", _vm.ToLabel, _vm.ToValue, _vm.To),
            ToolRow.Select("decimals", Extras.S("UnitConv_Decimals"), _vm.DecimalChoices.Select(d => d.ToString(CultureInfo.InvariantCulture)).ToList(),
                _vm.DecimalChoices.ToList().IndexOf(_vm.Decimals)),
        ];
    }

    public IReadOnlyList<ToolAction> Actions() => [Extras.Close("UnitConv_Close")];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "from" when input.Choice is { } i && i >= 0 && i < AllUnits.Count: _vm.SetFromCommand.Execute(AllUnits[i]); break;
            case "to" when input.Choice is { } i && i >= 0 && i < _vm.ToUnits.Count: if (_vm.ToUnits[i].Enabled) _vm.SetToCommand.Execute(_vm.ToUnits[i].Unit); break;
            case "fromValue": _vm.FromValue = input.Text ?? ""; break;
            case "toValue": _vm.ToValue = input.Text ?? ""; break;
            case "decimals" when input.Choice is { } i && i >= 0 && i < _vm.DecimalChoices.Count: _vm.SetDecimalsCommand.Execute(_vm.DecimalChoices[i]); break;
        }
    }

    public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);

    public void Close()
    {
        app.Prefs.UnitConverter = _vm.State;
        app.Prefs.Save();
    }
}

/// <summary>Extras → Black Powder Calculator. Graphs opens Kolbe's run in its own window (GMP's BlackPowderGraphsWindow), enabled
/// while the calculator has one; the axes follow the load's View ▸ Metric / Imperial.</summary>
sealed class BlackPowderTool : ITool
{
    readonly AppState app;
    readonly BlackPowderViewModel _vm;

    public BlackPowderTool(AppState app, LoadSession? s)
    {
        this.app = app;
        _vm = new(app.Prefs.BlackPowder);
        if (s != null) _vm.Units = () => s.Workspace.Units;
    }

    internal BlackPowderViewModel Vm => _vm;

    public string Title => Extras.S("BlackPowder_Title");
    public string? Help => "doku:bpcalculator";

    /// <summary>The Kolbe estimate is debounced: the rows show it settled (awaited by the host).</summary>
    public async Task SettleAsync()
    {
        try { await _vm.KolbeTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
    }

    public IReadOnlyList<ToolRow> Rows()
    {
        string inch = Extras.S("BlackPowder_Inch"), grain = Extras.S("BlackPowder_Grain");
        return
        [
            ToolRow.Note(Extras.S("BlackPowder_Descr"), "dim"),
            ToolRow.Select("formula", Extras.S("BlackPowder_Formula"), _vm.Formulas, _vm.FormulaIndex),
            ToolRow.Select("powder", Extras.S("BlackPowder_PowderType"), ["-", .. _vm.Powders], _vm.PowderIndex + 1),
            ToolRow.Select("bullet", Extras.S("BlackPowder_BulletType"), ["-", .. _vm.BulletTypes], _vm.BulletTypeIndex + 1),
            ToolRow.Input("barrel", Extras.S("BlackPowder_BarrelLength"), _vm.BarrelLengthText, inch, Bad(_vm.BarrelLengthValid)),
            ToolRow.Input("weight", Extras.S("BlackPowder_BulletWeight"), _vm.BulletWeightText, grain, Bad(_vm.BulletWeightValid)),
            ToolRow.Input("charge", Extras.S("BlackPowder_PowderCharge"), _vm.PowderChargeText, grain, Bad(_vm.PowderChargeValid)),
            ToolRow.Input("bore", Extras.S("BlackPowder_BoreDiameter"), _vm.BoreDiameterText, inch, Bad(_vm.BoreDiameterValid)),
            ToolRow.Heading(Extras.S("BlackPowder_Result")),
            ToolRow.Note(_vm.ResultText.Length > 0 ? _vm.ResultText : "-"),
            ToolRow.Note(_vm.KolbeText, "dim"),
            // BlackPowderWindow's KolbeHint, shown while there is no bore diameter (NeedsBore)
            .. (_vm.NeedsBore ? [ToolRow.Note(Extras.S("BlackPowder_KolbeHint"), "dim")] : Array.Empty<ToolRow>()),
        ];
    }

    static string? Bad(bool valid) => valid ? null : "Check this value.";

    public IReadOnlyList<ToolAction> Actions() =>
        [new("graphs", Extras.S("BlackPowder_Graphs"), Enabled: _vm.HasKolbe), Extras.Close("BlackPowder_Close")];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "formula" when input.Choice is { } i: _vm.FormulaIndex = i; break;
            case "powder" when input.Choice is { } i: _vm.PowderIndex = i - 1; break;
            case "bullet" when input.Choice is { } i: _vm.BulletTypeIndex = i - 1; break;
            case "barrel": _vm.BarrelLengthText = input.Text ?? ""; break;
            case "weight": _vm.BulletWeightText = input.Text ?? ""; break;
            case "charge": _vm.PowderChargeText = input.Text ?? ""; break;
            case "bore": _vm.BoreDiameterText = input.Text ?? ""; break;
        }
    }

    public Task<ToolResult> DoAsync(string action) =>
        Task.FromResult(action == "graphs" ? _vm.HasKolbe ? new ToolResult(Open: "black-powder-graphs") : ToolResult.Stay : ToolResult.Cancel);

    public void Close()
    {
        app.Prefs.BlackPowder = _vm.State;
        app.Prefs.Save();
    }
}

/// <summary>Extras → Burn rate chart of powders like GMP's BurnRateChartWindow: three full-width sort buttons with the
/// chosen one lit, a search and a maker filter, and one of two views. The ranked list has a line per
/// powder, fastest first, with every powder's difference to the selected one and the open load's powder marked. Table by
/// maker is GMP's drawn table (BurnRateChartView) as HTML in the active preset's colours: the value column
/// shaded fast to slow by BurnRateChart.Shades, the listbox's alternating backgrounds behind the makers, the name bold over
/// its lot, a dotted line down an empty cell, the header on the title background with a border per column, rows 2.5 lines
/// tall. GMP's "Important Note" shows on the first open until "Do not show this note again" is ticked (BurnRatePrefs.HideNote
/// and ByMaker are in GMP's session; server prefs here).</summary>
sealed class BurnRateTool : ITool
{
    readonly AppState _app;
    readonly BurnRateChartViewModel _vm;
    readonly PresetColours _k;
    /// <summary>GMP's ScrollRequested, counted: the page brings the selected line to the middle when it changes (data-middle).</summary>
    int _middle = 1;
    ToolResult? _pending;

    public BurnRateTool(AppState app, LoadSession? s, string? theme)
    {
        _app = app;
        _k = app.Colours(theme);
        IReadOnlyList<PowderRow> powders;
        lock (app.DbGate) powders = PowderSearch.Load(app.Db, app.User);
        // the dialog is modal, so the load's powder is read once, as it opens
        (PowderName, string)? load = null;
        if (s != null)
        {
            var p = PowderSearch.OfLoad(s.Document);
            load = (new PowderName(p.Maker, p.Name), p.LotId);
        }
        lock (app.DbGate) _vm = new BurnRateChartViewModel(powders, new BurnRatePrefs { HideNote = app.Prefs.BurnRateHideNote == true, ByMaker = app.Prefs.BurnRateByMaker == true },
            WebDialogs.New().Dialogs, () => load, app.DbFilters);   // The maker filter as left (MainWindowViewModel passes DbFilters)
        _vm.ScrollRequested += () => _middle++;
        // GMP's ShowNoteAsync as the window opens: the PromptWindow with the note, the "Do not show this note again" box and OK
        // (BurnRateChartViewModel.ShowNoteAsync); the page asks it over the chart and OK, ✕ or Escape answer with the box's state
        if (app.Prefs.BurnRateHideNote != true)
            _pending = new ToolResult(Ask: new ToolAsk(Extras.S("BurnRate_NoteTitle"), Extras.S("BurnRate_Note"), [new("note-ok", Extras.S("Ok"))], Extras.S("BurnRate_NoteCheck")));
    }

    public ToolResult? TakePending() { var r = _pending; _pending = null; return r; }

    public string Title => Extras.S("BurnRate_Title");
    public string? Help => "doku:burnratechart";
    public bool Wide => true;

    static readonly string[] SortKeys = ["BurnRate_Combined", "BurnRate_Progressivity", "BurnRate_Brisance"];

    const string ToolsGroup = "burn:brt";   // the page's .tgroup.cbrt: GMP's line of tools between the sort buttons and the view

    public IReadOnlyList<ToolRow> Rows()
    {
        var search = Extras.S("BurnRate_Search");
        return
        [
            ToolRow.Svg(Buttons("burnchart", "sort", "burn-sort", SortKeys, (int)_vm.Sort), "sort"),
            ToolRow.Svg(Buttons("burnview", "views", "burn-view", ViewKeys, _vm.IsList ? 0 : 1), "view", ToolsGroup),
            new ToolRow { Kind = "text", Key = "search", Label = search, Text = _vm.Search, Placeholder = search, Tone = "tsearch", Live = true, Group = ToolsGroup },
            new ToolRow { Kind = "filters", Key = "filter", Filters = [ToolFilter.Of(_vm.MakerFilter)], Text = _vm.ListedText, Group = ToolsGroup },
            .. (_vm.HasLoad ? [ToolRow.ButtonRow([new ToolAction("load", _vm.LoadText)], ToolsGroup)] : Array.Empty<ToolRow>()),
            _vm.IsEmpty ? ToolRow.Svg("<div class=\"burnempty\">" + E(Extras.S("Bnp1List_Empty")) + "</div>", "empty")
                : _vm.IsList ? ToolRow.Svg(List(), "list") : ToolRow.Svg(Markup(_vm.Table), "chart"),
        ];
    }

    static readonly string[] ViewKeys = ["BurnRate_List", "BurnRate_ByMaker"];

    static string E(string s) => System.Net.WebUtility.HtmlEncode(s);

    /// <summary>A row of buttons with the chosen one lit: the sorts, the two views.</summary>
    static string Buttons(string outer, string inner, string key, string[] texts, int on)
    {
        var b = new StringBuilder();
        b.Append("<div class=\"").Append(outer).Append("\"><div class=\"").Append(inner).Append("\" role=\"group\">");
        for (int i = 0; i < texts.Length; i++)
            b.Append("<button type=\"button\" data-pick=\"").Append(i).Append("\" data-key=\"").Append(key).Append(':').Append(i)
             .Append(i == on ? "\" aria-pressed=\"true\" class=\"on\">" : "\" aria-pressed=\"false\">").Append(E(Extras.S(texts[i]))).Append("</button>");
        return b.Append("</div></div>").ToString();
    }

    IReadOnlyList<string> Shades(int rows) =>
        BurnRateChart.Shades(rows, _k.Hex("color_burnchart_fast"), _k.Hex("color_burnchart_mid"), _k.Hex("color_burnchart_slow"));

    /// <summary>BurnRateChartWindow's ranked list: place, the load's dot, the user file's orange flag, powder, maker, lot, the
    /// value on its shade, the difference to the selected powder and BurnRatePosition's dot between slower and faster, with
    /// the selected powder's upright line. A line's data-pick is its place in the whole list, so a search answered
    /// meanwhile can't move the click to another powder.</summary>
    string List()
    {
        static string At(double p) => "calc(4px + (100% - 8px) * " + p.ToString("0.####", CultureInfo.InvariantCulture) + ")";
        static string Id(BurnRateLineViewModel l, int listed) => "br-" + l.Index.ToString(CultureInfo.InvariantCulture) + "-" + listed.ToString(CultureInfo.InvariantCulture);
        var lines = _vm.Listed;
        var shades = Shades(lines[0].Count);
        var inLoad = E(Extras.S("BurnRate_InLoad"));
        var b = new StringBuilder();
        b.Append("<div class=\"ttable brlist\" tabindex=\"0\" role=\"grid\" data-key=\"burn-rate-list\" data-middle=\"").Append(_middle)
         .Append("\" aria-label=\"").Append(E(Extras.S("BurnRate_List"))).Append('"');
        if (_vm.Selected is { } at) b.Append(" aria-activedescendant=\"").Append(Id(at, lines.Count)).Append('"');
        b.Append(" style=\"--bc-text:").Append(_k.Hex("color_burnchart_text")).Append("\"><table role=\"presentation\"><colgroup>")
         .Append("<col class=\"n\"><col class=\"l\"><col class=\"u\"><col class=\"name\"><col class=\"maker\"><col class=\"lot\"><col class=\"v\"><col class=\"d\"><col class=\"pos\">")
         .Append("</colgroup><thead role=\"rowgroup\"><tr role=\"row\">");
        void Th(string cls, string html, string? tip = null)
        {
            b.Append("<th role=\"columnheader\" class=\"").Append(cls).Append('"');
            if (tip != null) b.Append(" title=\"").Append(E(tip)).Append('"');
            b.Append('>').Append(html).Append("</th>");
        }
        Th("n", "#", Extras.S("BurnRate_PlaceTip"));
        Th("l", "");
        Th("u", "");
        Th("name", E(Extras.S("BringBack_Powder")));
        Th("maker", E(Extras.S("Bnp1List_Maker")));
        Th("lot", E(Extras.S("BurnRate_Lot")));
        Th("v", E(_vm.ValueHeader));
        Th("d", E(_vm.DifferenceHeader), _vm.DifferenceHeader);
        Th("pos", "<div><span>" + E(Extras.S("BurnRate_Slower")) + "</span><span>" + E(Extras.S("BurnRate_Faster")) + "</span></div>");
        b.Append("</tr></thead><tbody role=\"rowgroup\">");
        void Td(string cls, string text) =>
            b.Append("<td role=\"gridcell\" class=\"").Append(cls).Append("\" title=\"").Append(E(text)).Append("\">").Append(E(text)).Append("</td>");
        foreach (var l in lines)
        {
            var selected = ReferenceEquals(l, _vm.Selected);
            b.Append("<tr role=\"row\" id=\"").Append(Id(l, lines.Count)).Append("\" data-pick=\"").Append(l.Index).Append("\" class=\"pick")
             .Append(selected ? " selected" : "").Append(l.IsInLoad ? " bold" : "").Append("\" aria-selected=\"").Append(selected ? "true" : "false")
             .Append("\" aria-label=\"").Append(E(l.AccessibleName)).Append("\">");
            b.Append("<td role=\"gridcell\" class=\"n\">").Append(E(l.Place)).Append("</td><td role=\"gridcell\" class=\"l\"");
            b.Append(l.IsInLoad ? " title=\"" + inLoad + "\"><i></i></td>" : "></td>");
            b.Append("<td role=\"gridcell\" class=\"u\">").Append(l.IsOwn ? "<i></i>" : "").Append("</td>");
            Td("name", l.Name);
            Td("maker", l.Maker);
            Td("lot", l.Lot);
            b.Append("<td role=\"gridcell\" class=\"v\" style=\"background-color:").Append(l.Index < shades.Count ? shades[l.Index] : _k.Hex("color_listbox_bg")).Append("\">")
             .Append(E(l.ValueText)).Append("</td><td role=\"gridcell\" class=\"d\">").Append(E(l.Difference)).Append("</td><td role=\"gridcell\" class=\"pos\"><div>");
            if (l.Reference is { } r) b.Append("<i class=\"ref\" style=\"left:").Append(At(r)).Append("\"></i>");
            b.Append("<i class=\"dot\" style=\"left:").Append(At(l.Position)).Append("\"></i></div></td></tr>");
        }
        return b.Append("</tbody></table></div>").ToString();
    }

    string Markup(BurnRateTable t)
    {
        var shades = Shades(t.Rows.Count);
        var b = new StringBuilder();
        b.Append("<div class=\"burnchart\" style=\"")
         .Append("--bc-text:").Append(_k.Hex("color_burnchart_text")).Append(";--bc-line:").Append(_k.Hex("color_burnchart_line"))
         .Append(";--bc-bg:").Append(_k.Hex("color_listbox_bg")).Append(";--bc-alt:").Append(_k.Hex("color_listbox_bg_alt"))
         .Append(";--bc-title:").Append(_k.Hex("color_listbox_title_bg")).Append(";--bc-title-text:").Append(_k.Hex("color_listbox_text"))
         .Append(";--bc-border:").Append(_k.Hex("color_listbox_title_border")).Append("\">");
        // GRT's equal maker columns while every name fits its share, a column as wide as its widest
        // name or lot where one doesn't (the browser's auto table layout never cuts a no-wrap cell), sideways scroll past
        // the window's width with the value column kept at the left (app.css)
        b.Append("<div class=\"scroll\"><table><colgroup><col class=\"v\">");
        var share = t.Makers.Count > 0 ? (100.0 / t.Makers.Count).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "0";
        foreach (var _ in t.Makers) b.Append("<col style=\"width:").Append(share).Append("%\">");
        b.Append("</colgroup><thead><tr><th>").Append(E(t.Header)).Append("</th>");
        foreach (var m in t.Makers) b.Append("<th>").Append(E(m)).Append("</th>");
        b.Append("</tr></thead><tbody>");
        for (int r = 0; r < t.Rows.Count; r++)
        {
            var row = t.Rows[r];
            b.Append(r % 2 == 0 ? "<tr>" : "<tr class=\"alt\">");
            b.Append("<td class=\"v\" style=\"background-color:").Append(r < shades.Count ? shades[r] : _k.Hex("color_listbox_bg")).Append("\">").Append(E(row.Value)).Append("</td>");
            foreach (var c in row.Cells)
                if (c == null) b.Append("<td class=\"e\"></td>");
                else b.Append("<td title=\"").Append(E(c.Name + " " + c.Lot).Trim()).Append("\"><b>").Append(E(c.Name)).Append("</b><span>").Append(E(c.Lot)).Append("</span></td>");
            b.Append("</tr>");
        }
        b.Append("</tbody></table></div></div>");
        return b.ToString();
    }

    public IReadOnlyList<ToolAction> Actions() => [Extras.Close()];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "sort" when input.Choice is >= 0 and < 3: _vm.Sort = (BurnRateSort)input.Choice.Value; break;
            case "view" when input.Choice is 0 or 1:
                (input.Choice == 0 ? _vm.ShowListCommand : _vm.ShowByMakerCommand).Execute(null);
                KeepView();
                break;
            case "search": _vm.Search = input.Text ?? ""; break;
            case "filter" when input.Choice == 0 && input.Checked is { } tick:   // one maker's tick, or All without a maker
                lock (_app.DbGate)   // The change goes into the app's DbFilterPrefs, which every picker shares
                {
                    if (input.Text is not { } maker) _vm.MakerFilter.All = tick;
                    else if (_vm.MakerFilter.Choices.FirstOrDefault(c => c.Key == maker) is { } choice) choice.IsOn = tick;
                }
                break;
            case "list" when input.Choice is { } i:
                if (_vm.Listed.FirstOrDefault(l => l.Index == i) is { } line) _vm.Selected = line;
                break;
        }
    }

    /// <summary>The view chosen last opens next time (GMP's BurnRatePrefs.ByMaker).</summary>
    void KeepView()
    {
        if ((_app.Prefs.BurnRateByMaker == true) == _vm.ByMaker) return;
        _app.Prefs.BurnRateByMaker = _vm.ByMaker;
        _app.Prefs.Save();
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action == "load")   // GMP's "Your load: H4350" button
        {
            _vm.GoToLoadCommand.Execute(null);
            KeepView();
            return Task.FromResult(ToolResult.Stay);
        }
        if (action != "note-ok") return Task.FromResult(ToolResult.Cancel);
        if (data == "true") { _app.Prefs.BurnRateHideNote = true; _app.Prefs.Save(); }   // the box was ticked
        return Task.FromResult(ToolResult.Stay);
    }
}

/// <summary>View → Choose which results are shown: the summary markup and the result lists, for every open load.</summary>
sealed class ResultValuesTool : ITool
{
    readonly ResultValuesViewModel _vm;

    public ResultValuesTool(AppState app)
    {
        _vm = new ResultValuesViewModel(app.Prefs.ResultsSummary, app.Prefs.ResultsLists, app.UseResultValues);
    }

    public string Title => Extras.S("Rv_Title");
    public string? Help => "doku:report-pragmas";
    public bool Wide => true;

    static readonly IReadOnlyList<string> SummaryAdds =
        SummaryMarkup.AddMenu.SelectMany(m => m.Names.Select(n => $"{m.Source}.{n}")).ToList();

    public IReadOnlyList<ToolRow> Rows() =>
    [
        ToolRow.Heading(Extras.S("Rv_TabSummary")),
        ToolRow.Note(Extras.S("Rv_DescrSummary"), "dim"),
        ToolRow.TextArea("summary", "", _vm.SummaryText),
        ToolRow.Select("addSummary", Extras.S("Rv_Add"), [Extras.S("Rv_Add") + "…", .. SummaryAdds.Select(a => (_vm.SummaryUses(a.Split('.')[0], a.Split('.')[1]) ? "✓ " : "") + a)], 0),
        ToolRow.Heading(Extras.S("Rv_TabLists")),
        ToolRow.Note(Extras.S("Rv_DescrLists"), "dim"),
        ToolRow.TextArea("lists", "", _vm.ListsText),
        ToolRow.Select("addList", Extras.S("Rv_Add"), [Extras.S("Rv_Add") + "…", .. ResultValueLists.Names.Select(n => (_vm.ListsUses(n) ? "✓ " : "") + n)], 0),
    ];

    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("apply", Extras.S("Rv_Apply"), true, Default: true),
        new("reset-summary", Extras.S("Rv_Reset") + " – " + Extras.S("Rv_TabSummary")),
        new("reset-lists", Extras.S("Rv_Reset") + " – " + Extras.S("Rv_TabLists")),
        Extras.Close("Rv_Close"),
    ];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "summary": _vm.SummaryText = input.Text ?? ""; _vm.SummaryCaret = _vm.SummaryText.Length; break;
            case "lists": _vm.ListsText = input.Text ?? ""; _vm.ListsCaret = _vm.ListsText.Length; break;
            case "addSummary" when input.Choice is > 0 and var i && i <= SummaryAdds.Count:
                var parts = SummaryAdds[i - 1].Split('.');
                _vm.SummaryCaret = _vm.SummaryText.Length;
                _vm.AddSummary(parts[0], parts[1]);
                break;
            case "addList" when input.Choice is > 0 and var i && i <= ResultValueLists.Names.Count:
                _vm.ListsCaret = _vm.ListsText.Length;
                _vm.AddList(ResultValueLists.Names[i - 1]);
                break;
        }
    }

    public Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "apply": _vm.ApplyCommand.Execute(null); return Task.FromResult(ToolResult.Done);
            case "reset-summary": _vm.ResetSummaryCommand.Execute(null); return Task.FromResult(ToolResult.Stay);
            case "reset-lists": _vm.ResetListsCommand.Execute(null); return Task.FromResult(ToolResult.Stay);
            default: return Task.FromResult(ToolResult.Cancel);
        }
    }
}

/// <summary>Extras → Optimal Barrel Time (OBT): the inputs page, then the results page with the nodes.</summary>
sealed class ObtTool : ITool
{
    readonly AppState _app;
    readonly LoadSession _s;
    readonly ObtViewModel _vm;

    public ObtTool(AppState app, LoadSession s)
    {
        (_app, _s) = (app, s);
        _vm = s.Vm.NewObt(app.Prefs.Obt);
    }

    public string Title => Extras.S("Obt_Title");
    public string? Help => "doku:obtconcept";

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>();
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel, "dim"));
        if (!_vm.IsResults)
        {
            rows.Add(ToolRow.Note(Extras.S("Obt_Descr"), "dim"));
            rows.Add(ToolRow.Info(Extras.S("Obt_File"), _vm.FileName));
            rows.Add(ToolRow.Info(Extras.S("Obt_BarrelLength"), _vm.BarrelLengthText, _vm.BarrelLengthUnit));
            rows.Add(ToolRow.Info(Extras.S("Obt_Blt"), _vm.BltText));
            rows.Add(ToolRow.Input("velocity", _vm.VelocityLabel, _vm.VelocityText, _vm.VelocityUnit, Bad(_vm.VelocityValid, _vm.VelocityText)));
            rows.Add(ToolRow.Input("chrono", Extras.S("Obt_ChronoDistance"), _vm.ChronoText, _vm.ChronoUnit, Bad(_vm.ChronoValid, _vm.ChronoText)));
            rows.Add(ToolRow.Input("bc", Extras.S("Obt_Bc"), _vm.BcText, null, Bad(_vm.BcValid, _vm.BcText)));
            rows.Add(ToolRow.Input("g7", Extras.S("Obt_BcG7"), _vm.G7Text, null, Bad(_vm.G7Valid, _vm.G7Text)));
            rows.Add(ToolRow.Info(Extras.S("Obt_MuzzleVelocity"), _vm.MuzzleVelocityText, _vm.VelocityUnit));
            rows.Add(ToolRow.Check("halfNodes", Extras.S("Obt_HalfNodes"), _vm.HalfNodes));
            // GMP 1.1.56: after Auto Fit's Use this powder, a bold line under page 1 says where the node list is
            if (_vm.HasFittedNote) rows.Add(ToolRow.Note(_vm.FittedNote, "strong"));
            return rows;
        }
        foreach (var m in _vm.Messages) rows.Add(ToolRow.Note(m.Text, m.IsError ? "err" : "dim"));
        if (_vm.Summary.Count > 0)
            rows.Add(ToolRow.Table("summary", [Extras.S("Obt_Group"), ""], _vm.Summary.Select(r => (IReadOnlyList<string>)[r.Label, r.Value]).ToList()));
        rows.Add(ToolRow.Heading(Extras.S("Obt_NodeAdjustment")));
        rows.Add(ToolRow.Check("halfNodes", Extras.S("Obt_HalfNodes"), _vm.HalfNodes));
        rows.Add(ToolRow.Info(Extras.S("Obt_CurrentBlt"), _vm.CurrentBltText));
        rows.Add(ToolRow.Table("nodes", null, _vm.Nodes.Select(n => (IReadOnlyList<string>)[(n.IsUnreliable ? "✘ " : n.IsDoubtful ? "? " : "") + n.Text]).ToList(),
            true, _vm.SelectedNode is { } sel ? _vm.Nodes.IndexOf(sel) : null));
        if (_vm.SelectedNode is { IsDoubtful: true } or { IsUnreliable: true }) rows.Add(ToolRow.Note(Extras.S("Obt_DoubtfulNode"), "warn"));
        rows.Add(ToolRow.Info(Extras.S("Obt_TargetObt"), _vm.TargetObtText));
        rows.Add(ToolRow.Info(Extras.S("Obt_Charge"), _vm.ChargeText));
        return rows;
    }

    static string? Bad(bool valid, string text) => valid || text.Length == 0 ? null : "Check this value.";

    public IReadOnlyList<ToolAction> Actions() => _vm.IsResults
        ?
        [
            new("compute-charge", Extras.S("Obt_ComputeCharge"), true, _vm.ComputeChargeCommand.CanExecute(null)),
            new("create-copy", Extras.S("Obt_CreateCopy"), false, _vm.CreateCopyCommand.CanExecute(null)),
            new("back", Extras.S("Obt_Back")),
            Extras.Close("Obt_Close"),
        ]
        : _vm.HasAutoFit
            ?
            [
                new("compute", Extras.S("Obt_Compute"), true, _vm.ComputeCommand.CanExecute(null)),
                new("auto-fit", Extras.S("Obt_AutoFit"), Enabled: _vm.AutoFitCommand.CanExecute(null), Tip: Extras.S("Obt_AutoFitTip")),
                Extras.Close("Obt_Close"),
            ]
            : [new("compute", Extras.S("Obt_Compute"), true, _vm.ComputeCommand.CanExecute(null)), Extras.Close("Obt_Close")];

    // GMP's Auto Fit: AutoFitCommand asks the dialog proxy for ObtAutoFitWindow; the answer opens the "obt-auto-fit"
    // dialog over this one and the command waits on it (UseFitted after it when a powder was used)
    ObtAutoFitViewModel? _autoFit;
    TaskCompletionSource? _autoFitDone;
    Task? _autoFitRun;
    bool? _halfNodes;   // a half-node choice not yet handed to the other open loads

    /// <summary>The Auto Fit view model GMP asked to show, taken by the obt-auto-fit dialog as it opens.</summary>
    internal ObtAutoFitViewModel? AutoFit => _autoFit;

    /// <summary>The obt-auto-fit dialog closed: GMP's ShowObtAutoFitAsync returns and AutoFitAsync goes on under the load's gate.</summary>
    internal void AutoFitClosed(ObtAutoFitViewModel vm)
    {
        if (!ReferenceEquals(vm, _autoFit)) return;
        _autoFit = null;
        _autoFitDone?.TrySetResult();
    }

    /// <summary>The OBT window's re-read after the Auto Fit dialog closed shows what GMP's command did after it.</summary>
    public async Task SettleAsync()
    {
        if (_halfNodes is { } on)
        {
            _halfNodes = null;
            _app.UseHalfNodes(on);   // Every open load's optimal barrel time, as GMP's one workspace
            _app.Prefs.Save();
        }
        if (_autoFit != null || _autoFitRun is not { } run) return;
        _autoFitRun = null;
        try { await run; }
        catch (InvalidOperationException) { }   // a fault was GMP's; the window shows the values it has
    }

    /// <summary>Starts GMP's AutoFitCommand (call it under the load's gate). GMP builds the window's view model and asks for the
    /// window before its first await, so <see cref="AutoFit"/> is set when this returns if GMP opened it; the command's task.</summary>
    internal Task BeginAutoFit()
    {
        var keep = _s.Dialogs.ObtAutoFit;
        _s.Dialogs.ObtAutoFit = vm =>
        {
            _autoFit = vm;
            _autoFitDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _autoFitDone.Task;
        };
        Task run;
        try { run = _vm.AutoFitCommand.ExecuteAsync(null); }
        finally { _s.Dialogs.ObtAutoFit = keep; }
        if (_autoFit != null) _autoFitRun = run;
        return run;
    }

    async Task<ToolResult> AutoFitAsync()
    {
        var run = BeginAutoFit();
        if (_autoFit != null) return new ToolResult(Open: "obt-auto-fit");
        await run;   // GMP's AutoFit_NoStrings box comes back as a notice
        return Extras.WithNotices(_s, ToolResult.Stay);
    }

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "velocity": _vm.VelocityText = input.Text ?? ""; break;
            case "chrono": _vm.ChronoText = input.Text ?? ""; break;
            case "bc": _vm.BcText = input.Text ?? ""; break;
            case "g7": _vm.G7Text = input.Text ?? ""; break;
            case "halfNodes" when input.Checked is { } on:
                _vm.HalfNodes = on;   // GMP's HalfNodesApplied sets this load's engine settings
                _halfNodes = on;      // the other loads follow in SettleAsync, outside this load's gate
                break;
            case "nodes" when input.Choice is { } i && i >= 0 && i < _vm.Nodes.Count: _vm.SelectedNode = _vm.Nodes[i]; break;
        }
    }

    public async Task<ToolResult> DoAsync(string action)
    {
        _s.Dialogs.Notices.Clear();
        switch (action)
        {
            case "compute":
                await _vm.ComputeCommand.ExecuteAsync(null);
                return Extras.WithNotices(_s, ToolResult.Stay);
            case "compute-charge":
                await _vm.ComputeChargeCommand.ExecuteAsync(null);
                return Extras.WithNotices(_s, ToolResult.Stay);
            case "create-copy":
                // next to the original when it is in the loads folder (or a subfolder), else at the top of the folder; GMP's save
                // dialog would ask before replacing a file, here a name that is taken gets a number: the copy replaces nothing
                var name = Grt.Core.ObtTool.CopyName(_s.LoadsFile ?? _s.Document.Path ?? _vm.FileName);
                var path = (_s.LoadsFile is { } own ? _app.LoadsPath(_app.LoadsName(Path.Combine(Path.GetDirectoryName(own)!, name))) : null)
                    ?? _app.LoadsPath(name) ?? throw new ToolError("The load has no file name to copy from.");
                var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
                for (var i = 2; File.Exists(path); i++) path = $"{stem} ({i}){Path.GetExtension(name)}";
                _s.Dialogs.NextSavePath = path;
                try { await _vm.CreateCopyCommand.ExecuteAsync(null); }
                finally { _s.Dialogs.NextSavePath = null; }
                return Extras.WithNotices(_s, new ToolResult(Message: File.Exists(path) ? $"Saved {Path.GetFileName(path)} to the loads folder; open it from the list." : null));
            case "back":
                _vm.BackCommand.Execute(null);
                return ToolResult.Stay;
            case "auto-fit":
                return await AutoFitAsync();
            default:
                _vm.Cancel();
                return ToolResult.Cancel;
        }
    }

    public void Close()
    {
        _app.Prefs.Save();   // ObtPrefs (chrono distance, half nodes) are updated by the view model
        if (_autoFit is { } open) { open.Cancel(); AutoFitClosed(open); }   // an Auto Fit dialog over it goes with it
    }
}

/// <summary>Extras → Ballistic calculator: GMP's exterior ballistics table from the load's muzzle velocity. Copy table and
/// Export as CSV… are GMP's own commands: Copy's CopyText hands the text to the answer (the page puts it on the browser's
/// clipboard), Export's save dialog is answered with a temporary path and the file GMP wrote comes back as a download under
/// GMP's suggested name.</summary>
sealed class BallisticTool : ITool
{
    readonly AppState _app;
    readonly LoadSession _s;
    readonly BallisticViewModel _vm;
    readonly Dictionary<string, (string Label, BallisticInput Input)> _inputs;
    string? _copied;   // what GMP's CopyTableCommand put on its "clipboard" (CopyText) during the copy action

    public BallisticTool(AppState app, LoadSession s)
    {
        (_app, _s) = (app, s);
        _vm = s.Vm.NewBallistic(app.Prefs.Ballistic);
        _vm.CopyText = text => { _copied = text; return Task.CompletedTask; };   // GMP's BallisticWindow: the system clipboard
        _inputs = new()
        {
            ["velocity"] = ("Ballistic_MvValue", _vm.Velocity), ["g1"] = ("Ballistic_G1", _vm.G1), ["g7"] = ("Ballistic_G7", _vm.G7),
            ["weight"] = ("Ballistic_Weight", _vm.Weight), ["diameter"] = ("Ballistic_Diameter", _vm.Diameter), ["length"] = ("Ballistic_Length", _vm.Length),
            ["twist"] = ("Ballistic_Twist", _vm.Twist), ["powderTemp"] = ("Ballistic_PowderTemp", _vm.PowderTemp),
            ["sightHeight"] = ("Ballistic_SightHeight", _vm.SightHeight), ["zero"] = ("Ballistic_Zero", _vm.Zero),
            ["rangeStart"] = ("Ballistic_RangeStart", _vm.RangeStart), ["rangeStep"] = ("Ballistic_RangeStep", _vm.RangeStep), ["rangeMax"] = ("Ballistic_RangeMax", _vm.RangeMax),
            ["temperature"] = ("Ballistic_Temperature", _vm.Temperature), ["pressure"] = ("Ballistic_UsePressure", _vm.Pressure), ["altitude"] = ("Ballistic_UseAltitude", _vm.Altitude),
            ["humidity"] = ("Ballistic_Humidity", _vm.Humidity), ["windSpeed"] = ("Ballistic_WindSpeed", _vm.WindSpeed), ["windDirection"] = ("Ballistic_WindDirection", _vm.WindDirection),
            ["inclination"] = ("Ballistic_Inclination", _vm.Inclination), ["latitude"] = ("Ballistic_Latitude", _vm.Latitude), ["azimuth"] = ("Ballistic_Azimuth", _vm.Azimuth),
        };
    }

    public string Title => Extras.S("Ballistic_Title");
    public bool Wide => true;

    ToolRow In(string key, string? group = null)
    {
        var (label, input) = _inputs[key];
        return ToolRow.Input(key, Extras.Trim(Extras.S(label)), input.Text, input.Unit, input.Valid ? null : input.Hint ?? "Check this value.",
            tip: input.Hint, group: group,   // The box's Hint ("Type a number from -60 to 80.") is its tip and its red reason
            ruler: input.HasUnitSwitch ? ("unit:" + key, Extras.S("Field_ChangeUnit")) : null);   // GMP 1.1.0: the unit button with the ruler, this box only
    }

    public IReadOnlyList<ToolRow> Rows()
    {
        const string bullet = "bullet", rifle = "rifle", cond = "cond", corr = "corr";
        var rows = new List<ToolRow>();
        // GMP 1.1.55: which load this is for (name: cartridge · bullet · powder (lot) charge), SemiBold at the top;
        // Copy table and Export CSV put it above the table through GMP's own TableText
        rows.Add(ToolRow.Note(_vm.LoadHeader, "strong"));
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel, "dim"));
        rows.Add(ToolRow.Note(_vm.FileName, "dim"));
        rows.Add(ToolRow.Heading(Extras.S("Ballistic_Bullet")));
        rows.Add(ToolRow.Select("source", Extras.S("Ballistic_MvSource"), _vm.Sources.Select(x => x.Text).ToList(), _vm.Sources.ToList().IndexOf(_vm.SelectedSource), bullet));
        rows.Add(In("velocity", bullet));
        rows.Add(ToolRow.Select("drag", Extras.S("Ballistic_DragModel"), [Extras.S("Ballistic_G1"), Extras.S("Ballistic_G7")], _vm.UseG7 ? 1 : 0, bullet));
        rows.Add(In(_vm.UseG7 ? "g7" : "g1", bullet));
        // GMP 1.1.79: under the BC box, the load's trued BC (which, how, when, in use or not), True the BC… and, with a
        // trued BC, Use database BC / Use trued BC
        if (_vm.HasTrued) rows.Add(ToolRow.Note(_vm.TruedNote, "dim", bullet));
        rows.Add(ToolRow.ButtonRow(_vm.HasTrued
            ? [new("true-bc", Extras.S("Ballistic_TrueBc"), Tip: Extras.S("Ballistic_TrueBcTip")), new("switch-bc", _vm.SwitchBcText)]
            : [new("true-bc", Extras.S("Ballistic_TrueBc"), Tip: Extras.S("Ballistic_TrueBcTip"))], bullet));
        rows.Add(In("weight", bullet)); rows.Add(In("diameter", bullet)); rows.Add(In("length", bullet)); rows.Add(In("twist", bullet));
        rows.Add(ToolRow.Check("twistRightHand", Extras.S("Ballistic_RightHand"), _vm.TwistRightHand, bullet));
        rows.Add(In("powderTemp", bullet));
        rows.Add(ToolRow.Check("powderTempCorrection", Extras.S("Ballistic_PowderTempCorrection"), _vm.PowderTempCorrection, bullet));
        rows.Add(ToolRow.Heading(Extras.S("Ballistic_Rifle")));
        foreach (var k in new[] { "sightHeight", "zero", "rangeStart", "rangeStep", "rangeMax" }) rows.Add(In(k, rifle));
        rows.Add(ToolRow.Heading(Extras.S("Ballistic_Conditions")));
        rows.Add(In("temperature", cond));
        rows.Add(ToolRow.Select("airMode", Extras.S("Ballistic_UsePressure") + " / " + Extras.S("Ballistic_UseAltitude"),
            [Extras.S("Ballistic_UsePressure"), Extras.S("Ballistic_UseAltitude")], _vm.UseAltitude ? 1 : 0, cond));
        rows.Add(In(_vm.UseAltitude ? "altitude" : "pressure", cond));
        rows.Add(In("humidity", cond)); rows.Add(In("windSpeed", cond)); rows.Add(In("windDirection", cond));
        rows.Add(ToolRow.Check("windClock", Extras.S("Ballistic_WindClock"), _vm.WindClock, cond));
        rows.Add(In("inclination", cond));
        rows.Add(ToolRow.Heading(Extras.S("Ballistic_Corrections")));
        rows.Add(ToolRow.Check("coriolis", Extras.S("Ballistic_Coriolis"), _vm.Coriolis, corr));
        if (_vm.Coriolis) { rows.Add(In("latitude", corr)); rows.Add(In("azimuth", corr)); }
        rows.Add(ToolRow.Check("spinDrift", Extras.S("Ballistic_SpinDrift"), _vm.SpinDrift, corr));
        rows.Add(ToolRow.Check("aeroJump", Extras.S("Ballistic_AeroJump"), _vm.AeroJump, corr));
        if (_vm.Message.Length > 0) rows.Add(ToolRow.Note(_vm.Message, "warn"));
        if (_vm.Summary.Length > 0) rows.Add(ToolRow.Note(_vm.Summary));
        if (_vm.Rows.Count > 0)
        {
            // GMP 1.1.0's Columns…: an unticked column is left out of the table (GMP's 0-wide grid column)
            var shown = Enumerable.Range(0, _vm.Columns.Count).Where(i => _vm.Columns[i].IsShown).ToArray();
            IReadOnlyList<string> Pick(IReadOnlyList<string> cells) => shown.Select(i => cells[i]).ToList();
            rows.Add(ToolRow.Table("table", Pick(_vm.Headers), _vm.Rows.Select(r => Pick(
                [r.Range, r.Drop, r.ElevationMil, r.ElevationMoa, r.Wind, r.WindageMil, r.WindageMoa, r.Velocity + (r.Subsonic ? " ▽" : ""), r.Energy, r.Time, r.Mach])).ToList()));
        }
        // GMP 1.1.1: the note under the table, in GrtDerived, while spin drift or Coriolis is on
        if (_vm.WindNoteShown) rows.Add(ToolRow.Note(Extras.S("Ballistic_WindNote"), "dim"));
        return rows;
    }

    /// <summary>GMP's footer: Columns… (GMP 1.1.0: its flyout of ticks, every column but Range), Copy table, Export as CSV…,
    /// Close; Copy and Export only while there is a table (their CanExecute).</summary>
    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("columns", Extras.S("Ballistic_Columns"), Tip: Extras.S("Ballistic_ColumnsTip"),
            Menu: _vm.ColumnChoices.Select(c => new ToolAction("col:" + c.Key, c.Name, Check: c.IsShown)).ToList()),
        new("copy-table", Extras.S("Ballistic_CopyTable"), Enabled: _vm.CopyTableCommand.CanExecute(null), Copy: true),
        new("export-csv", Extras.S("Ballistic_ExportCsv"), Enabled: _vm.ExportCsvCommand.CanExecute(null)),
        Extras.Close("Obt_Close"),
    ];

    public void Set(string key, ToolInput input)
    {
        if (_inputs.TryGetValue(key, out var inp)) { inp.Input.Text = input.Text ?? ""; return; }
        switch (key)
        {
            case "source" when input.Choice is { } i && i >= 0 && i < _vm.Sources.Count: _vm.SelectedSource = _vm.Sources[i]; break;
            case "drag" when input.Choice is { } i: _vm.UseG7 = i == 1; break;
            case "airMode" when input.Choice is { } i: _vm.UseAltitude = i == 1; break;
            case "twistRightHand" when input.Checked is { } b: _vm.TwistRightHand = b; break;
            case "powderTempCorrection" when input.Checked is { } b: _vm.PowderTempCorrection = b; break;
            case "windClock" when input.Checked is { } b: _vm.WindClock = b; break;
            case "coriolis" when input.Checked is { } b: _vm.Coriolis = b; break;
            case "spinDrift" when input.Checked is { } b: _vm.SpinDrift = b; break;
            case "aeroJump" when input.Checked is { } b: _vm.AeroJump = b; break;
        }
    }

    public async Task<ToolResult> DoAsync(string action)
    {
        _s.Dialogs.Notices.Clear();
        // GMP 1.1.0: a click on a box's unit (BallisticInput.ChangeUnit, that box only) and a tick under Columns… (BallisticColumn.IsShown);
        // both are kept in BallisticPrefs (Units / HiddenColumns), written when the window closes like its State
        if (action.StartsWith("unit:", StringComparison.Ordinal))
        {
            if (_inputs.TryGetValue(action[5..], out var box)) box.Input.ChangeUnit?.Execute(null);
            return ToolResult.Stay;
        }
        if (action.StartsWith("col:", StringComparison.Ordinal))
        {
            if (_vm.ColumnChoices.FirstOrDefault(c => c.Key == action[4..]) is { } col) col.IsShown = !col.IsShown;
            return ToolResult.Stay;
        }
        switch (action)
        {
            case "true-bc":
                return await TrueBcAsync();
            case "switch-bc":   // GMP 1.1.79: back to the database BC, or to the trued one
                _vm.SwitchBcCommand.Execute(null);
                return ToolResult.Stay;
            case "copy-table":   // GMP's CopyTableAsync: TableText('\t') through CopyText
                _copied = null;
                if (_vm.CopyTableCommand.CanExecute(null)) await _vm.CopyTableCommand.ExecuteAsync(null);
                return ToolResult.Stay with { Copy = _copied };
            case "export-csv":   // GMP's ExportCsvAsync: SaveExportAsync("<load> ballistics.csv", "csv"), then TableText(',') written there
            {
                if (!_vm.ExportCsvCommand.CanExecute(null)) return ToolResult.Stay;
                var dir = Path.Combine(Path.GetTempPath(), "gmpweb-ballistic-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string? saved = null;
                    _s.Dialogs.ExportSavePath = (name, _) => saved = Path.Combine(dir, Path.GetFileName(name));
                    await _vm.ExportCsvCommand.ExecuteAsync(null);
                    var r = Extras.WithNotices(_s, ToolResult.Stay, error: true);
                    return saved != null && File.Exists(saved)
                        ? r with { Download = new ToolFile(Path.GetFileName(saved), File.ReadAllText(saved), "text/csv") } : r;
                }
                finally
                {
                    _s.Dialogs.ExportSavePath = null;
                    try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            default:
                return ToolResult.Cancel;
        }
    }

    // GMP 1.1.79's True the BC…: TrueBcCommand asks the dialog proxy for BcTruingWindow; the answer opens the "bc-truing"
    // dialog over this one and the command waits on it. Keep in load goes on in GMP's command: SaveTrued keeps the BC in the
    // load (and may add the bullet to the user's projectiles, whose taken names are looked up in the database: DbGate), then
    // the calculator flies it
    BcTruingViewModel? _truing;
    TaskCompletionSource<bool>? _truingDone;
    Task? _truingRun;

    public string? Help => "doku:ballisticcalculator";   // GMP 1.1.79's Help.Topic for BallisticWindow and BcTruingWindow

    /// <summary>The truing view model GMP asked to show, taken by the bc-truing dialog as it opens.</summary>
    internal BcTruingViewModel? Truing => _truing;

    /// <summary>The bc-truing dialog closed (<paramref name="keep"/>: Keep in load): GMP's ShowBcTruingAsync returns.</summary>
    internal void TruingClosed(BcTruingViewModel vm, bool keep)
    {
        if (!ReferenceEquals(vm, _truing)) return;
        _truing = null;
        _truingDone?.TrySetResult(keep);
    }

    /// <summary>GMP's TrueBcCommand after its dialog closed (Keep in load's save): done when it is.</summary>
    internal async Task TruingRunAsync()
    {
        if (_truing != null || _truingRun is not { } run) return;
        _truingRun = null;
        try { await run; }
        catch (InvalidOperationException) { }   // a fault was GMP's; the window shows the values it has
    }

    public Task SettleAsync() => TruingRunAsync();

    /// <summary>Starts GMP's TrueBcCommand (call it under the load's gate): GMP asks for the window before its first await, so
    /// <see cref="Truing"/> is set when this returns; the command's task.</summary>
    internal Task BeginTruing()
    {
        var keep = _s.Dialogs.BcTruing;
        _s.Dialogs.BcTruing = vm =>
        {
            _truing = vm;
            _truingDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _truingDone.Task;
        };
        Task run;
        try { lock (_app.DbGate) run = _s.StartUnderGates(_app.DbGate, () => _vm.TrueBcCommand.ExecuteAsync(null)); }
        finally { _s.Dialogs.BcTruing = keep; }
        if (_truing != null) _truingRun = run;
        return run;
    }

    async Task<ToolResult> TrueBcAsync()
    {
        if (_truing != null) return new ToolResult(Open: "bc-truing");   // already open (a second click)
        var run = BeginTruing();
        if (_truing != null) return new ToolResult(Open: "bc-truing");
        await run;
        return Extras.WithNotices(_s, ToolResult.Stay);
    }

    public void Close()
    {
        _app.Prefs.Save();   // BallisticPrefs.State is kept current by the view model
        if (_truing is { } open) TruingClosed(open, false);   // a truing dialog over it goes with it, keeping nothing
    }
}

/// <summary>Extras → Parametric powder search (GMP's powder synthesis): pick powders, set the targets, run. GMP's File ▸ Open
/// configuration.. / Save configuration as.. are footer buttons on GMP's own commands: Open is a browser upload of the XML
/// (GMP's Synth_ConfigError for a bad file), Save a download named after the load like GMP's suggested name.</summary>
sealed class PowderSearchTool : ITool
{
    readonly AppState _app;
    readonly LoadSession _s;
    readonly PowderSynthesisViewModel _vm;

    public PowderSearchTool(AppState app, LoadSession s)
    {
        (_app, _s) = (app, s);
        IReadOnlyList<PowderRow> rows;
        lock (app.DbGate) rows = PowderSearch.Load(app.Db, app.User);
        _vm = s.Vm.NewPowderSynthesis(rows, app.Prefs.Synth);
    }

    public string Title => Extras.S("Synth_Title");

    public IReadOnlyCollection<string> Uploads => ["open-config"];
    public string? Help => "doku:ppsearch";
    public bool Wide => true;
    /// <summary>GMP's Busy: the search runs (the page re-reads the dialog while it does).</summary>
    public bool Busy => _vm.Busy;

    static readonly string[] SortKeys = ["Synth_SortBy", "Synth_SortPUp", "Synth_SortPDown", "Synth_SortVUp", "Synth_SortVDown",
        "Synth_SortBtUp", "Synth_SortBtDown", "Synth_SortBltUp", "Synth_SortBltDown"];

    static void Band(List<ToolRow> rows, string key, SynthRowViewModel r, string group)
    {
        rows.Add(ToolRow.Check(key + ".on", r.Label + (r.Unit.Length > 0 ? $" ({r.Unit})" : ""), r.Enabled, group));
        if (!r.Enabled) { Pad(rows, group, 3); return; }
        // GMP 1.1.14: the boxes have FieldKeys.EnterCommits / SelectOnClick, as the main window's
        rows.Add(ToolRow.Input(key + ".target", Extras.S("Synth_Target"), r.TargetText, r.Unit, group: group, fieldKeys: true));
        rows.Add(ToolRow.Input(key + ".min", Extras.S("Synth_Min"), r.MinText, r.Unit, group: group, fieldKeys: true));
        rows.Add(ToolRow.Input(key + ".max", Extras.S("Synth_Max"), r.MaxText, r.Unit, group: group, fieldKeys: true));
    }

    /// <summary>Empty cells so every target or filter keeps its own line of the grid (the group name ends in the column count).</summary>
    static void Pad(List<ToolRow> rows, string group, int n)
    {
        for (int i = 0; i < n; i++) rows.Add(ToolRow.Note("", group: group));
    }

    public IReadOnlyList<ToolRow> Rows()
    {
        const string data = "data", target = "target:4", filters = "filters:3";
        var rows = new List<ToolRow>();
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel, "dim"));
        rows.Add(ToolRow.Note(_vm.FileName, "dim"));
        rows.Add(ToolRow.Heading(Extras.S("Synth_TabData")));
        rows.Add(ToolRow.Select("factor", Extras.S("Synth_Factor"), [Extras.S("Synth_FactorBrp"), Extras.S("Synth_FactorBp"), Extras.S("Synth_FactorBr")], _vm.FactorIndex, data));
        rows.Add(ToolRow.Info(Extras.S("Synth_LoadFactor"), _vm.LoadFactorText, null, data));
        rows.Add(ToolRow.Select("range", Extras.S("Synth_Range"), [Extras.S("Synth_RangeBoth"), Extras.S("Synth_RangeAbove"), Extras.S("Synth_RangeBelow")], _vm.RangeIndex, data));
        rows.Add(ToolRow.Select("source", Extras.S("Synth_Source"), [Extras.S("Synth_SourceAll"), Extras.S("Synth_SourceDb"), Extras.S("Synth_SourceUser")], _vm.SourceIndex, data));
        rows.Add(ToolRow.Input("tolerance", Extras.S("Synth_Tolerance"), _vm.ToleranceText, null, _vm.FindCommand.CanExecute(null) ? null : "Check this value.", group: data, fieldKeys: true));
        rows.Add(ToolRow.Button(Extras.S("Synth_Find"), "find", data));
        // GMP 1.1.16: Find searches only the makers ticked in the Propellant Database's Manufacturer filter (the shared
        // DbFilters, passed by NewPowderSynthesis); this line says how many while some are left out
        if (_vm.HasMakersText) rows.Add(ToolRow.Note(_vm.MakersText, "dim", data));
        if (_vm.FindStatus.Length > 0) rows.Add(ToolRow.Note(_vm.FindStatus, "dim", data));
        if (_vm.Found.Count > 0)
        {
            rows.Add(ToolRow.Table("found", null, _vm.Found.Select(f => (IReadOnlyList<string>)[f.Text]).ToList(), true, _vm.SelectedFound is { } sf ? _vm.Found.IndexOf(sf) : null));
            rows.Add(ToolRow.Button(Extras.S("Synth_Add"), "add", data));
        }
        rows.Add(ToolRow.Heading(Extras.S("Synth_Powders")));
        if (_vm.Powders.Count == 0) rows.Add(ToolRow.Note("No powders chosen yet: find some above and add them.", "dim"));
        else
        {
            rows.Add(ToolRow.Table("powders", null, _vm.Powders.Select(f => (IReadOnlyList<string>)[f.Text]).ToList(), true, _vm.SelectedPowder is { } sp ? _vm.Powders.IndexOf(sp) : null,
                menu: [new("delete", Extras.S("Synth_Delete"), Enabled: _vm.DeleteCommand.CanExecute(null))], delete: "delete"));   // GMP's PowderList ContextMenu
            rows.Add(ToolRow.Button(Extras.S("Synth_Delete"), "delete"));
        }
        rows.Add(ToolRow.Heading(Extras.S("Synth_Target")));
        Band(rows, "p", _vm.P, target); Band(rows, "v", _vm.V, target); Band(rows, "bt", _vm.Bt, target); Band(rows, "blt", _vm.Blt, target);
        rows.Add(ToolRow.Check("lv.on", Extras.S("Synth_Lv"), _vm.LvEnabled, target));
        if (_vm.LvEnabled)
        {
            rows.Add(ToolRow.Input("lv.min", Extras.S("Synth_Min"), _vm.LvMinText, "%", group: target, fieldKeys: true));
            rows.Add(ToolRow.Input("lv.max", Extras.S("Synth_Max"), _vm.LvMaxText, "%", group: target, fieldKeys: true));
        }
        Pad(rows, target, _vm.LvEnabled ? 1 : 3);
        rows.Add(ToolRow.Check("z.on", Extras.S("Synth_Z"), _vm.ZEnabled, target));
        if (_vm.ZEnabled) rows.Add(ToolRow.Input("z.min", Extras.S("Synth_Min"), _vm.ZMinText, "%", group: target, fieldKeys: true));
        Pad(rows, target, _vm.ZEnabled ? 2 : 3);
        rows.Add(ToolRow.Heading(Extras.S("Synth_FilterMin") + " / " + Extras.S("Synth_FilterMax")));
        for (int i = 0; i < _vm.Filters.Count; i++)
        {
            var f = _vm.Filters[i];
            rows.Add(ToolRow.Check($"f{i}.on", f.Label, f.Enabled, filters));
            if (!f.Enabled) { Pad(rows, filters, 2); continue; }
            rows.Add(ToolRow.Check($"f{i}.min", Extras.S("Synth_FilterMin"), f.Min, filters));
            if (f.HasMax) rows.Add(ToolRow.Check($"f{i}.max", Extras.S("Synth_FilterMax"), f.Max, filters));
            else Pad(rows, filters, 1);
        }
        if (_vm.ProgressText.Length > 0) rows.Add(ToolRow.Note(_vm.ProgressText, _vm.Busy ? "warn" : null));
        rows.Add(ToolRow.Heading(Extras.S("Synth_TabResults")));
        // GMP's row over the results (PowderSynthesisWindow's StackPanel): the Sort by button with its MenuFlyout of the eight
        // orders (SortCommand), Results: Text / Results: HTML = ShowResultsText / ShowResultsHtml
        rows.Add(ToolRow.ButtonRow([
            new("sort", Extras.S("Synth_SortBy"), Menu: SortKeys.Skip(1).Select((k, i) => new ToolAction($"sort{i + 1}", Extras.S(k))).ToList()),
            new("show-text", Extras.S("Synth_ResultsText")),
            new("show-html", Extras.S("Synth_ResultsHtml")),
        ]));
        // GMP's results row: the result list left (2*) beside the selected result's diagram (3*, GRT's synth_ResultsDiagram)
        // with its title over it and its nine values under it; the list sorted by GMP's menu
        var left = new List<ToolRow>();
        if (_vm.Results.Count == 0) left.Add(ToolRow.Note("No results yet: choose powders and targets, then Start.", "dim"));
        else
        {
            // GMP's ResultList template: the name bold over a wrap of the cells in SynthTones (✔ / ✘ by GRT), the hazard /
            // caution pressure mark at the right, Delete entry on the list's context menu
            left.Add(ToolRow.List("results",
                _vm.Results.Select(r => new ToolItem(r.Name, r.Cells.Select(c => new ToolCell(c.Text, c.Bold, c.Tone)).ToList(), r.Hazard ? "hazard" : r.WarnOnly ? "warn" : null)).ToList(),
                _vm.SelectedResult is { } sr ? _vm.Results.IndexOf(sr) : null,
                menu: [new("delete-result", Extras.S("Synth_Delete"), Enabled: _vm.SelectedResult != null)], delete: "delete-result"));
        }
        var chart = _vm.Chart;
        var right = new List<ToolRow> { ToolRow.Heading(chart.Title.Length > 0 ? chart.Title : " ") };
        right.Add(ToolRow.Tabs("axis", ["p/x", "p/t"], (int)chart.Axis));   // ChartView's axis toggle
        right.Add(ToolRow.Chart(StateJson.Chart(chart, ChartSize.Dialog with { Text = _s.ChartSize.Text }), "chart"));   // app.js draws it 600 × 330
        const string values = "synthval:3";
        foreach (var v in chart.Values) right.Add(ToolRow.Info(v.Label, v.Text, group: values));
        rows.Add(ToolRow.Panel(left, "res:synth"));
        rows.Add(ToolRow.Panel(right, "res:synth"));
        // GMP's File menu items for the results beyond the row's Show buttons: the list saved as text / HTML (a download), the
        // selected result's diagram as GMP's 1400×1000 PNG
        const string files = "synthfile:3";
        rows.Add(ToolRow.Button(Extras.S("Synth_ShowDiagramMenu"), _vm.SelectedResult != null ? "show-diagram" : "", files));
        rows.Add(ToolRow.Button(Extras.S("Synth_ExportText"), "export-text", files));
        rows.Add(ToolRow.Button(Extras.S("Synth_ExportHtml"), "export-html", files));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("open-config", Extras.S("Synth_OpenConfig"), Enabled: !_vm.Busy, Upload: ".xml"),
        new("save-config", Extras.S("Synth_SaveConfig"), Enabled: !_vm.Busy),
        // GMP's Live diagram box beside Start (pref FindPropellantLiveDia): the diagram follows every charge the search tries
        new("live", Extras.S("Synth_LiveDiagram"), Check: _vm.LiveDiagram),
        new("start", _vm.StartCaption, true, _vm.Powders.Count > 0 || _vm.Busy, Default: true),
        Extras.Close(),
    ];

    public void Set(string key, ToolInput input)
    {
        var text = input.Text ?? "";
        bool on = input.Checked ?? false;
        switch (key)
        {
            case "factor" when input.Choice is { } i: _vm.FactorIndex = i; break;
            case "range" when input.Choice is { } i: _vm.RangeIndex = i; break;
            case "source" when input.Choice is { } i: _vm.SourceIndex = i; break;
            case "tolerance": _vm.ToleranceText = text; _vm.FindCommand.NotifyCanExecuteChanged(); break;
            case "found" when input.Choice is { } i && i >= 0 && i < _vm.Found.Count: _vm.SelectedFound = _vm.Found[i]; _vm.AddCommand.NotifyCanExecuteChanged(); break;
            case "powders" when input.Choice is { } i && i >= 0 && i < _vm.Powders.Count: _vm.SelectedPowder = _vm.Powders[i]; _vm.DeleteCommand.NotifyCanExecuteChanged(); break;
            case "p.on": _vm.P.Enabled = on; break;
            case "p.target": _vm.P.TargetText = text; break;
            case "p.min": _vm.P.MinText = text; break;
            case "p.max": _vm.P.MaxText = text; break;
            case "v.on": _vm.V.Enabled = on; break;
            case "v.target": _vm.V.TargetText = text; break;
            case "v.min": _vm.V.MinText = text; break;
            case "v.max": _vm.V.MaxText = text; break;
            case "bt.on": _vm.Bt.Enabled = on; break;
            case "bt.target": _vm.Bt.TargetText = text; break;
            case "bt.min": _vm.Bt.MinText = text; break;
            case "bt.max": _vm.Bt.MaxText = text; break;
            case "blt.on": _vm.Blt.Enabled = on; break;
            case "blt.target": _vm.Blt.TargetText = text; break;
            case "blt.min": _vm.Blt.MinText = text; break;
            case "blt.max": _vm.Blt.MaxText = text; break;
            case "lv.on": _vm.LvEnabled = on; break;
            case "lv.min": _vm.LvMinText = text; break;
            case "lv.max": _vm.LvMaxText = text; break;
            case "z.on": _vm.ZEnabled = on; break;
            case "z.min": _vm.ZMinText = text; break;
            case "live": _vm.LiveDiagram = on; break;
            case "axis" when input.Choice is (0 or 1) and var ax: _vm.Chart.Axis = (ChartAxis)ax; break;
            case "results" when input.Choice is { } i && i >= 0 && i < _vm.Results.Count: _vm.SelectedResult = _vm.Results[i]; break;
            default:
                if (key.StartsWith('f') && key.IndexOf('.') is > 1 and var dot && int.TryParse(key.AsSpan(1, dot - 1), out int fi) && fi >= 0 && fi < _vm.Filters.Count)
                {
                    var f = _vm.Filters[fi];
                    switch (key[(dot + 1)..]) { case "on": f.Enabled = on; break; case "min": f.Min = on; break; case "max": f.Max = on; break; }
                }
                break;
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        _s.Dialogs.Notices.Clear();
        switch (action)
        {
            case "open-config":   // GMP's OpenConfigAsync over the uploaded file: its errors are GMP's Synth_ConfigError
                if (data == null) throw new ToolError("Choose a configuration file.");
                _s.Dialogs.NextSearchConfigPath = data;
                try { await _vm.OpenConfigCommand.ExecuteAsync(null); }
                finally { _s.Dialogs.NextSearchConfigPath = null; }
                return Extras.WithNotices(_s, ToolResult.Stay, error: true);
            case "save-config":   // GMP's SaveConfigAsync into a temporary file, downloaded under GMP's suggested name
                return await DownloadAsync("application/xml", async dir =>
                {
                    string? saved = null;
                    _s.Dialogs.SearchConfigSavePath = name => saved = Path.Combine(dir, name + ".xml");
                    await _vm.SaveConfigCommand.ExecuteAsync(null);
                    return saved;
                });
            case "show-text":     // GMP's ShowResults: the report written as GMP names it, opened by the page in a new tab
            case "show-html":
            {
                bool html = action == "show-html";
                var report = _vm.Report();
                return ToolResult.Stay with { Download = new ToolFile(report.Title + (html ? ".html" : ".txt"), html ? report.ToHtml() : report.ToText(),
                    html ? "text/html" : "text/plain", Show: true, Download: false) };
            }
            case "export-text":   // GMP's ExportResults: its save dialog answered with a temporary path, the file downloaded
            case "export-html":
            {
                bool html = action == "export-html";
                return await DownloadAsync(html ? "text/html" : "text/plain", async dir =>
                {
                    string? saved = null;
                    _s.Dialogs.ResultsSavePath = (name, h) => saved = Path.Combine(dir, name + (h ? ".html" : ".txt"));
                    await (html ? _vm.ExportResultsHtmlCommand : _vm.ExportResultsTextCommand).ExecuteAsync(null);
                    return saved;
                });
            }
            case "show-diagram":  // GMP's ShowDiagram: the selected result's 1400×1000 PNG, named like GMP's file
            {
                if (_vm.SelectedResult is not { } item) return ToolResult.Stay;
                var png = _vm.Report().Picture!(item, 1400, 1000);
                return ToolResult.Stay with { Download = new ToolFile(Datasheet.Safe(item.Name) + " - " + Extras.S("Synth_DiagramName") + ".png",
                    Convert.ToBase64String(png), "image/png", Base64: true, Show: true, Download: false) };
            }
            case "find":
                if (!_vm.FindCommand.CanExecute(null)) throw new ToolError(Extras.S("Synth_Invalid"));
                _vm.FindCommand.Execute(null);
                return Extras.WithNotices(_s, ToolResult.Stay);
            case "add":
                if (_vm.AddCommand.CanExecute(null)) _vm.AddCommand.Execute(null);
                return ToolResult.Stay;
            case "delete":
                if (_vm.DeleteCommand.CanExecute(null)) _vm.DeleteCommand.Execute(null);
                return ToolResult.Stay;
            case "delete-result":
                _vm.DeleteResultCommand.Execute(null);
                return ToolResult.Stay;
            // the Sort by flyout's items: GMP's SortCommand with the order (1..8 = SynthSort past None)
            case var sort when sort.StartsWith("sort") && int.TryParse(sort.AsSpan(4), out int si) && si >= 1 && si < SortKeys.Length:
                _vm.SortCommand.Execute((SynthSort)si);
                return ToolResult.Stay;
            case "start":
                // GMP's StartAsync: a press while it runs cancels (StartCaption = Synth_Cancel). The run goes on after this
                // request like GMP's on its UI thread (its continuations post under the session's gate), the page re-reads the
                // dialog while Busy; the checks before the run (shotshell, no target, "more than 20 powders?") answer at once
                if (_vm.Busy) { _vm.Cancel(); return ToolResult.Stay; }
                // GMP's "more than 20 powders, continue?" (Synth_Many / Synth_Continue in a PromptWindow under the app title with
                // Cancel): answered no here and handed to the page as a question; its Yes sends "start" again with "yes"
                var outer = _s.Dialogs.Confirm;
                (string Text, string Yes)? asked = null;
                if (data == "yes") _s.Dialogs.Yes = true;
                else _s.Dialogs.Confirm = (text, yes) => { asked = (text, yes); return Task.FromResult(false); };
                Task run;
                try { run = _s.StartUnderGate(() => _vm.StartCommand.ExecuteAsync(null)); }
                finally { _s.Dialogs.Yes = false; _s.Dialogs.Confirm = outer; }
                if (run.IsCompleted) await run;
                else Background.Watch("powder search", run);
                if (asked is { } q) return new ToolResult(Ask: ToolAsk.Confirm(q.Text, q.Yes, "start"));
                return Extras.WithNotices(_s, ToolResult.Stay);
            default:
                _vm.Cancel();
                return ToolResult.Cancel;
        }
    }

    /// <summary>A GMP save command whose file dialog is answered with a path in a temporary folder: the written file
    /// comes back as a download under GMP's suggested name, the folder goes afterwards.</summary>
    async Task<ToolResult> DownloadAsync(string type, Func<string, Task<string?>> save)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gmpweb-synth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var saved = await save(dir);
            var r = Extras.WithNotices(_s, ToolResult.Stay, error: true);
            return saved != null && File.Exists(saved) ? r with { Download = new ToolFile(Path.GetFileName(saved), File.ReadAllText(saved), type) } : r;
        }
        finally
        {
            _s.Dialogs.SearchConfigSavePath = null;
            _s.Dialogs.ResultsSavePath = null;
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public void Close()
    {
        _vm.Cancel();   // a run still going stops with the window, as GMP's does
        _app.Prefs.Save();   // the config is remembered by the view model (without the powders, as GMP)
    }
}
