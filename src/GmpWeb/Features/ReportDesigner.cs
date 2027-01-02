// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core.Report;

namespace GmpWeb.Features;

/// <summary>Load Data ▸ Report Designer.. and the report window's button: GMP's Report Designer window
/// (ReportDesignerViewModel) as a wide tool dialog. GMP's three columns: the saved reports with New / Duplicate / Delete,
/// the open design (name and Rename, the sections over their settings, the selected section's items over the item's
/// label and decimals), and the picker of values to add with its search box. The view model's commands run unchanged;
/// GMP's Save / Don't save / Cancel question (another design, New, Duplicate, Show, Close with unsaved edits) and the
/// Delete question are a bar in the dialog whose answer runs the interrupted action again. Show hands the design to the
/// page's report window (ToolResult.Open "report:&lt;name&gt;"); a load is optional, as in GMP (Show needs one).</summary>
public sealed class ReportDesignerTool : ITool
{
    readonly LoadSession? _s;
    readonly ReportDesignerViewModel _vm;
    readonly WebDialogs _d;
    (string Text, IReadOnlyList<ToolAction> Choices)? _question;
    string? _pending, _pendingData;
    SaveChoice? _answer;
    bool _confirmed;
    string? _show;
    // GMP's Changed / Moved callbacks (MainWindow.OpenReportDesigner wires them to the report window's RefreshDesigns /
    // DesignMoved): collected while an action runs and handed to the page with the answer (ToolResult.Notify)
    bool _changed;
    (string From, string? To)? _moved;

    public static void Map(AppState st) => st.Tools.Register("report-designer", c => new ReportDesignerTool(c));

    ReportDesignerTool(ToolContext c)
    {
        _s = c.Session;
        var (proxy, state) = WebDialogs.New();
        _d = state;
        var s = _s;
        _vm = new ReportDesignerViewModel(ReportDesigns.Default(Strings.Get), proxy, () => s?.Document, c.Arg("design"));
        _vm.ShowReport = name => _show = name;
        _vm.Changed = () => _changed = true;
        _vm.Moved = (from, to) => _moved = (from, to);
        // GMP's "Save your changes to <design>?": without an answer the question goes to the page and the command is
        // cancelled; the answer runs the same action again and is used once
        _d.PageChanged = name =>
        {
            if (_answer is { } a) { _answer = null; return a; }
            _question = (Strings.Format("PageEdit_SaveChanges", name), [new("q-save", S("Prompt_Save"), true, Default: true), new("q-discard", S("Prompt_DontSave"))]);
            return SaveChoice.Cancel;
        };
        // GMP's "Delete the report <design>?" with its Delete button, the same way
        _d.Confirm = (text, title) =>
        {
            if (_confirmed) { _confirmed = false; return Task.FromResult(true); }
            _question = (text, [new("q-yes", title, true, Default: true)]);
            return Task.FromResult(false);
        };
    }

    static string S(string key) => Strings.Plain(key);

    public string Title => _vm.Title;
    public bool Wide => true;
    /// <summary>✕ / Escape = GMP's ReportDesignerWindow.OnClosing: the Close with its Save / Don't save / Cancel question.</summary>
    public string? CloseAction => _question != null ? "q-cancel" : "close";

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>();
        if (_question is { } q) rows.Add(ToolRow.Note(q.Text, "warn"));
        var ro = _vm.IsReadOnly;
        // left: GMP's report list with New / Duplicate / Delete under it
        var names = _vm.Names;
        int picked = _vm.SelectedName is { } sel ? names.ToList().FindIndex(n => string.Equals(n, sel, StringComparison.OrdinalIgnoreCase)) : -1;
        var left = new List<ToolRow>
        {
            ToolRow.Heading(S("Rd_Reports")),
            // GMP 1.1.43: the reports as buttons, the built-ins blue and your own orange, the open one framed
            ToolRow.Table("designs", null, names.Select(n => (IReadOnlyList<string>)[n]).ToList(), pick: true, selected: picked < 0 ? null : picked,
                rowButtons: names.Select(n => (string?)(ReportDesigns.IsBuiltInName(n) ? "blue" : "orange")).ToList()),
            ToolRow.Button(S("Rd_New"), "new", "lb:lb"),
            ToolRow.Button(S("Rd_Duplicate"), "duplicate", "lb:lb"),
            ToolRow.Button(S("Rd_Delete"), ro ? "" : "delete", "lb:lb"),
        };
        // middle: the open design
        var mid = new List<ToolRow>
        {
            // GMP's name row: the Rename button docked right of the name box, enabled by IsEditable
            ToolRow.Input("name", S("Rd_Name"), _vm.NameText, readOnly: ro, button: S("Rd_Rename"), buttonAction: ro ? null : "rename"),
        };
        if (ro) mid.Add(ToolRow.Note(S("Rd_BuiltIn"), "dim"));
        var sections = _vm.Sections;
        int si = _vm.SelectedSection is { } ss ? sections.IndexOf(ss) : -1;
        mid.Add(ToolRow.Table("sections", null, sections.Select(x => (IReadOnlyList<string>)[x.Shown]).ToList(), pick: true, selected: si < 0 ? null : si));
        if (_vm.SelectedSection is { } sec)
        {
            var choices = ReportSectionViewModel.ColumnChoices;
            mid.Add(ToolRow.Input("heading", S("Rd_Heading"), sec.Heading, readOnly: ro));
            mid.Add(ToolRow.Select("columns", S("Rd_Columns"), choices.Select(x => x.ToString()).ToList(), Math.Max(0, choices.ToList().IndexOf(sec.Columns)), readOnly: ro));
            mid.Add(ToolRow.Input("labelWidth", S("Rd_LabelWidth"), sec.LabelWidth, error: sec.LabelWidthInvalid ? S("Rd_WidthTip") : null, tip: S("Rd_Auto"), readOnly: ro));
            mid.Add(ToolRow.Input("valueWidth", S("Rd_ValueWidth"), sec.ValueWidth, error: sec.ValueWidthInvalid ? S("Rd_WidthTip") : null, tip: S("Rd_Auto"), readOnly: ro));
            // GMP 1.1.60's NewPageBox: the section starts a new printed (PDF) page
            mid.Add(ToolRow.Check("newPage", S("Rd_NewPage"), sec.NewPage, readOnly: ro, tip: S("Rd_NewPageTip")));
        }
        mid.Add(ToolRow.Button(S("Rd_AddSection"), ro ? "" : "add-section", "mb:mb"));
        mid.Add(ToolRow.Button(S("Rd_RemoveSection"), ro || si < 0 ? "" : "remove-section", "mb:mb"));
        mid.Add(ToolRow.Button(S("Rd_Up"), ro || si < 1 ? "" : "section-up", "mb:mb"));
        mid.Add(ToolRow.Button(S("Rd_Down"), ro || si < 0 || si >= sections.Count - 1 ? "" : "section-down", "mb:mb"));
        if (_vm.SelectedSection is { } s2)
        {
            int ii = _vm.SelectedItem is { } it ? s2.Items.IndexOf(it) : -1;
            mid.Add(ToolRow.Table("items", null, s2.Items.Select(x => (IReadOnlyList<string>)[x.Shown]).ToList(), pick: true, selected: ii < 0 ? null : ii,
                dim: s2.Items.Select((x, i) => (x, i)).Where(p => !p.x.IsKnown).Select(p => p.i).ToList()));
            if (_vm.SelectedItem is { } item)
            {
                mid.Add(ToolRow.Info(item.Name, item.Group.Length > 0 ? item.Group : null));
                mid.Add(ToolRow.Input("label", S("Rd_Label"), item.Label, tip: item.Name, readOnly: ro));
                // GMP 1.1.43's text line: its text box under the label in place of the decimals
                if (item.IsText) mid.Add(ToolRow.Input("text", S("Rd_GroupText"), item.Text, tip: S("Rd_TextTip"), readOnly: ro));
                else mid.Add(ToolRow.Input("decimals", S("Rd_Decimals"), item.Decimals, error: item.DecimalsInvalid ? S("Rd_Decimals") : null, readOnly: ro || !item.HasDecimals, maxLength: 1));   // GMP's DecimalsBox MaxLength 1
                // GMP 1.1.78's ItemNewPageBox: a new printed (PDF) page starts at this item
                mid.Add(ToolRow.Check("itemNewPage", S("Rd_NewPage"), item.NewPage, readOnly: ro, tip: S("Rd_ItemNewPageTip")));
                // GMP 1.1.80's EachTabNewPageBox: under the item's tick, only for the marked tabs
                if (item.IsMarkedTabs)
                    mid.Add(ToolRow.Check("eachTabNewPage", S("Rd_EachTabNewPage"), item.EachTabNewPage, readOnly: ro, tip: S("Rd_EachTabNewPageTip")));
            }
            mid.Add(ToolRow.Button(S("Rd_Up"), ro || ii < 1 ? "" : "item-up", "ib:ib"));
            mid.Add(ToolRow.Button(S("Rd_Down"), ro || ii < 0 || ii >= s2.Items.Count - 1 ? "" : "item-down", "ib:ib"));
            mid.Add(ToolRow.Button(S("Rd_Remove"), ro || ii < 0 ? "" : "remove-item", "ib:ib"));
        }
        // right: the values to add; a group heading is bold and not something to print (a double-click adds a value)
        var picker = _vm.Picker;
        int pi = _vm.SelectedPick is { } pk ? picker.ToList().IndexOf(pk) : -1;
        var right = new List<ToolRow>
        {
            ToolRow.Input("search", S("Rd_Search"), _vm.Search),
            ToolRow.Table("picker", null, picker.Select(r => (IReadOnlyList<string>)[r.IsGroup ? r.Text : "    " + r.Text]).ToList(), pick: true, selected: pi < 0 ? null : pi,
                bold: picker.Select((r, i) => (r, i)).Where(p => p.r.IsGroup).Select(p => p.i).ToList(), action: ro ? null : "add"),
            ToolRow.Button(S("Rd_Add"), ro || pi < 0 ? "" : "add"),
        };
        rows.Add(ToolRow.Panel(left, "rd:rd"));
        rows.Add(ToolRow.Panel(mid, "rd:rd"));
        rows.Add(ToolRow.Panel(right, "rd:rd"));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions()
    {
        if (_question is { } q) return [.. q.Choices, new("q-cancel", S("Cancel"))];
        return
        [
            new("show", S("Rd_Show")),
            new("save", S("Editor_Save"), Primary: true, Enabled: _vm.IsDirty),
            new("close", S("Rv_Close")),
        ];
    }

    public void Set(string key, ToolInput input)
    {
        var text = input.Text ?? "";
        switch (key)
        {
            case "designs":
                // another design: GMP's SelectAsync asks about unsaved edits first; the page gets the question and the
                // answer picks the design again
                if (input.Choice is { } di && di >= 0 && di < _vm.Names.Count)
                {
                    var name = _vm.Names[di];
                    Pending("select", name);
                    _vm.SelectAsync(name).GetAwaiter().GetResult();
                    if (_question == null) _pending = _pendingData = null;
                }
                break;
            case "sections":
                if (input.Choice is { } sci && sci >= 0 && sci < _vm.Sections.Count) _vm.SelectedSection = _vm.Sections[sci];
                break;
            case "items":
                if (_vm.SelectedSection is { } s && input.Choice is { } ii && ii >= 0 && ii < s.Items.Count) _vm.SelectedItem = s.Items[ii];
                break;
            case "picker":
                if (input.Choice is { } pi && pi >= 0 && pi < _vm.Picker.Count) _vm.SelectedPick = _vm.Picker[pi];
                break;
            case "name": if (input.Text != null) _vm.NameText = text; break;
            case "search": if (input.Text != null) _vm.Search = text; break;
            case "heading": if (_vm.SelectedSection is { } h && input.Text != null) h.Heading = text; break;
            case "columns":
                if (_vm.SelectedSection is { } c && input.Choice is { } ci && ci >= 0 && ci < ReportSectionViewModel.ColumnChoices.Count)
                    c.Columns = ReportSectionViewModel.ColumnChoices[ci];
                break;
            case "labelWidth": if (_vm.SelectedSection is { } lw && input.Text != null) lw.LabelWidth = text; break;
            case "valueWidth": if (_vm.SelectedSection is { } vw && input.Text != null) vw.ValueWidth = text; break;
            case "newPage": if (_vm.SelectedSection is { } np && input.Checked is { } on) np.NewPage = on; break;
            case "itemNewPage": if (_vm.SelectedItem is { } inp && input.Checked is { } ion) inp.NewPage = ion; break;
            case "eachTabNewPage": if (_vm.SelectedItem is { IsMarkedTabs: true } etn && input.Checked is { } eon) etn.EachTabNewPage = eon; break;
            case "label": if (_vm.SelectedItem is { } l && input.Text != null) l.Label = text; break;
            case "decimals": if (_vm.SelectedItem is { } d && input.Text != null) d.Decimals = text; break;
            case "text": if (_vm.SelectedItem is { IsText: true } t && input.Text != null) t.Text = text; break;
            default: throw new ToolError($"Unknown field {key}.");
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (_question != null)
        {
            // the answer to GMP's question: the interrupted action runs again with it
            _question = null;
            var (pending, pendingData) = (_pending, _pendingData);
            _pending = _pendingData = null;
            switch (action)
            {
                case "q-save": _answer = SaveChoice.Save; break;
                case "q-discard": _answer = SaveChoice.Discard; break;
                case "q-yes": _confirmed = true; break;
                default: return ToolResult.Stay;
            }
            if (pending == null) return ToolResult.Stay;
            return await RunAsync(pending, pendingData);
        }
        return await RunAsync(action, data);
    }

    async Task<ToolResult> RunAsync(string action, string? data)
    {
        bool close = false;
        switch (action)
        {
            case "": return ToolResult.Stay;   // a button GMP disables
            case "select":
                if (data != null) { Pending(action, data); await _vm.SelectAsync(data); }
                break;
            case "new": Pending(action, data); await _vm.NewCommand.ExecuteAsync(null); break;
            case "duplicate": Pending(action, data); await _vm.DuplicateCommand.ExecuteAsync(null); break;
            case "delete": Pending(action, data); await _vm.DeleteCommand.ExecuteAsync(null); break;
            case "rename": await _vm.RenameCommand.ExecuteAsync(null); break;
            case "save": await _vm.SaveAsync(); break;
            case "show": Pending(action, data); await _vm.ShowCommand.ExecuteAsync(null); break;
            case "add-section": _vm.AddSectionCommand.Execute(null); break;
            case "remove-section": _vm.RemoveSectionCommand.Execute(null); break;
            case "section-up": _vm.SectionUpCommand.Execute(null); break;
            case "section-down": _vm.SectionDownCommand.Execute(null); break;
            case "item-up": _vm.ItemUpCommand.Execute(null); break;
            case "item-down": _vm.ItemDownCommand.Execute(null); break;
            case "remove-item": _vm.RemoveItemCommand.Execute(null); break;
            case "add":
                // the Add button adds the picked value; a double-click on the list the row it hit
                _vm.Add(int.TryParse(data, out var i) && i >= 0 && i < _vm.Picker.Count ? _vm.Picker[i] : null);
                break;
            case "close":
                Pending(action, data);
                close = await _vm.CanCloseAsync();
                break;
            default: throw new ToolError($"Unknown action {action}.");
        }
        if (_question != null) return ToolResult.Stay;
        _pending = _pendingData = null;
        _answer = null;
        _confirmed = false;
        var message = _d.TakeNotices() is { Count: > 0 } taken ? string.Join("\n", taken) : null;
        var notify = TakeNotify();
        if (close) return new ToolResult(Close: true, Message: message, Data: _vm.Current, Notify: notify);
        var show = _show;
        _show = null;
        return new ToolResult(Message: message, Open: show != null ? "report:" + show : null, Notify: notify);
    }

    /// <summary>The collected callbacks as JSON for the report window: {"changed":true} after a save / new / duplicate /
    /// rename / delete (GMP's Relist), "moved":[from, to] after a rename, [from, null] after a delete.</summary>
    string? TakeNotify()
    {
        if (!_changed && _moved == null) return null;
        var n = System.Text.Json.JsonSerializer.Serialize(new { changed = _changed, moved = _moved is { } m ? new[] { m.From, m.To } : null });
        _changed = false;
        _moved = null;
        return n;
    }

    /// <summary>Remembers the action GMP's question may interrupt, so that the answer runs it again.</summary>
    void Pending(string action, string? data)
    {
        _pending = action;
        _pendingData = data;
    }

    public void Close() { }
}
