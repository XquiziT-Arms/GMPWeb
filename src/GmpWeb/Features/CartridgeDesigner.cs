// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's Cartridge Designer (Extras ▸ Cartridge Designer.., the toolbar's draft button) as a tool dialog on
/// GMP's CartridgeDesignerViewModel: the open load's caliber (Tab mode: Save puts it into the load as one undo step),
/// or a new caliber when no load is shown (File mode). Left the drawing picker and GMP's CAD sheet, right the General /
/// Cartridge / Chamber tabs with their grouped rows, the issue marks and the selected row's message. A clicked
/// dimension selects its row; an edited row is the selected one. File mode's Open.. is a browser upload and Save /
/// Save as.. a download of the written .caliber (the file lives in a temporary folder while the dialog is open).
/// GMP's Save / Don't save / Cancel question (New, Open.., Close with changes) is asked in the dialog.</summary>
public sealed class CartridgeDesignerTool : ITool
{
    public static void Map(AppState st) => st.Tools.Register("designer", c => new CartridgeDesignerTool(c));

    readonly LoadSession? _s;
    readonly AppState _app;
    readonly CartridgeDesignerViewModel _vm;
    readonly WebDialogs _d;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "gmpweb-designer-" + Guid.NewGuid().ToString("N"));
    readonly List<string> _columns = [];   // the drawing's dimension columns by data-pick index, filled by the last SheetSvg
    readonly double _text;   // View ▸ Size of text and toolbar.. Diagram: GMP's RenderSheet measures and paints the sheet's texts at it
    (string Text, IReadOnlyList<ToolAction> Choices)? _question;
    string? _pending;        // the action the question interrupts: "new", "open", "close"
    string? _pendingData;
    SaveChoice? _answer;     // the question's answer while the action runs again
    bool _confirmed;         // Yes to a save's own question (IDialogs.ConfirmAsync) while the action runs again
    string? _file;           // File mode: the .caliber in _tmp (an upload moved in, or the last save)
    bool _loadChanged;       // Tab mode saved into the load: the page re-reads it when the dialog closes

    CartridgeDesignerTool(ToolContext c)
    {
        _s = c.Session;
        _app = c.App;
        _text = c.TextScale;
        var (dialogs, d) = WebDialogs.New();
        _d = d;
        // GMP's _ws.Units and _ws.SetUnits (a row's ruler sets the app's unit for that key): the load's workspace (its
        // change goes to every load through AppState), else the app's unit table
        var app = c.App;
        Func<UnitSet> units = _s is { } su ? () => su.Workspace.Units : () => app.Units;
        Action<UnitSet> setUnits = _s is { } sv ? u => sv.Workspace.SetUnits(u) : app.SetUnits;
        if (c.App.Tools.Find(c.Arg("tool") ?? "") is IDesignHost picker)
        {
            // GMP's DbWindow New / "Change in the Cartridge Designer..": the entry (or a new one) in the designer's DB mode (over
            // the database window, or over the gun editor after its modal picker closed)
            var (item, chamber, gordons) = picker.TakeDesign();
            lock (app.DbGate)
                _vm = item == null ? CartridgeDesignerViewModel.ForNewDb(app.Db, app.User, dialogs, units, setUnits)
                    // One of Gordon's with Edit database on is changed in place, no copy
                    : gordons ? CartridgeDesignerViewModel.ForGordons(item, app.Db, app.User, dialogs, units, app.DbEdit, setUnits)
                    : CartridgeDesignerViewModel.ForDb(item, app.Db, app.User, dialogs, units, setUnits);
            if (chamber) _vm.OpenOnChamber();
        }
        else
            _vm = _s is { } s
                ? CartridgeDesignerViewModel.ForLoad(s.Vm, dialogs, units, c.App.User, c.App.Db, setUnits)
                : CartridgeDesignerViewModel.New(dialogs, units, c.App.User, c.App.Db, setUnits);
        // GMP's Save / Don't save / Cancel (New, Open.., Close with changes): without an answer the question goes to the
        // page and the command is cancelled; the answer runs the same action again and is used once
        d.CaliberChanged = name =>
        {
            if (_answer is { } a)
            {
                _answer = null;
                if (a == SaveChoice.Save && _vm.Mode == CaliberDesignMode.Tab) _loadChanged = true;
                return a;
            }
            _question = (Strings.Format("Prompt_SaveChanges", name), [new("q-save", S("Prompt_Save"), true, Default: true), new("q-discard", S("Prompt_DontSave"))]);
            return SaveChoice.Cancel;
        };
        // GMP's yes / no question inside a save (Gordon's entry changed since it was opened, GMP; a user entry gone
        // meanwhile): asked the same way, Yes runs the action again
        d.Confirm = (message, yes) =>
        {
            if (_confirmed) { _confirmed = false; return Task.FromResult(true); }
            _question = (message, [new("q-yes", yes, true, Default: true)]);
            return Task.FromResult(false);
        };
        d.CaliberSavePath = name =>
        {
            Directory.CreateDirectory(_tmp);
            var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
            return _file = Path.Combine(_tmp, (safe.Length > 0 ? safe : "Noname") + ".caliber");
        };
    }

    static string S(string key) => Strings.Plain(key);

    public string? Help => "doku:cartridgedesigner";
    public IReadOnlyCollection<string> Uploads => ["open"];

    public string Title
    {
        get
        {
            var status = _vm.Status;
            if (_vm.Mode == CaliberDesignMode.File && _file != null && status == _file) status = Path.GetFileName(_file);
            return S("Cd_Title") + " - " + status + (_vm.Changed ? "*" : "");
        }
    }

    public bool Wide => true;
    /// <summary>✕ / Escape = GMP's CartridgeDesignerWindow.OnClosing: the Close with its Save / Don't save / Cancel question.</summary>
    public string? CloseAction => _question != null ? "no" : "close";

    public IReadOnlyList<ToolRow> Rows()
    {
        if (_question is { } q) return [ToolRow.Note(q.Text, "warn")];
        var rows = new List<ToolRow>();
        const string g = "designer:cad";   // the page: the sheet beside a 460 px list like GMP's window (app.css .tgroup.ccad)
        // the drawing: GMP's picker (counts on the General tab) over the CAD sheet, drawn at the room GMP's window gives it
        _columns.Clear();
        var svg = Drawing.SheetSvg(_vm.Document, _vm.Drawing, 815, 744, _vm.Units, _vm.SelectedColumn, _columns, _text);
        rows.Add(ToolRow.Panel([
            ToolRow.Select("drawing", S("Cd_Drawing"), [S("Cd_TabCartridge"), S("Cd_TabChamber"), S("Cd_DrawingBoth")], _vm.DrawingIndex, readOnly: !_vm.CanPickDrawing),
            ToolRow.Svg(svg, "svg"),
            ToolRow.Note(_vm.Info, "dim"),
        ], g));
        // the tab's rows: group heads, values with GMP's marks; the selected row carries the bar
        var list = new List<ToolRow> { ToolRow.Tabs("tab", [S("Cd_TabGeneral"), S("Cd_TabCartridge"), S("Cd_TabChamber")], _vm.TabIndex) };
        foreach (var r in TabRows(_vm.TabIndex))
        {
            if (r.Field is not { } f) { list.Add(ToolRow.Heading(r.Label)); continue; }
            // GMP's "…" (CaliberRowViewModel.HasEditor → EditTextCommand = EditTextAsync in a larger window) on the datasheet link and the description
            if (f.Column == "descr") { list.Add(ToolRow.TextArea(f.Column, r.Label, r.Text, editor: S("Cd_EditText"))); continue; }
            list.Add(ToolRow.Input(f.Column, r.Label, r.Text, r.Unit, r.Issue, r.Detail.Length > 0 ? r.Detail : null,
                strong: r.Important, tone: r.IsSelected ? "sel" : null, editor: r.HasEditor ? S("Cd_EditText") : null,
                fieldKeys: true,   // GMP's FieldKeys.EnterCommits / SelectOnClick on the value boxes
                ruler: r.HasRuler ? ("unit:" + f.Column, S("Field_ChangeUnit")) : null));   // GMP's ruler: ChangeUnitCommand
        }
        if (_vm.Message.Length > 0) list.Add(ToolRow.Note(_vm.Message, "err"));
        rows.Add(ToolRow.Panel(list, g));
        return rows;
    }

    IReadOnlyList<CaliberRowViewModel> TabRows(int tab) => tab switch { 1 => _vm.CartridgeRows, 2 => _vm.ChamberRows, _ => _vm.GeneralRows };

    public IReadOnlyList<ToolAction> Actions()
    {
        if (_question is { } q) return [.. q.Choices, new("no", S("Cancel"))];
        return
        [
            new("new", S("Cmd_New")),
            // GMP's window KeyBindings: Ctrl+Z / S / O / Shift+E (Cmd on a Mac)
            new("open", S("Cmd_Open"), Upload: ".caliber,.xml", Key: "Ctrl+O"),
            new("save", S("Cmd_Save"), Primary: true, Key: "Ctrl+S"),
            new("saveas", S("Cmd_SaveAs")),
            new("export", S("ExpDrw_ExportAs"), Key: "Ctrl+Shift+E"),   // opens GMP's drawing export window over this one (Features/Exports.cs)
            new("undo", S("Cmd_Undo"), Enabled: _vm.UndoCommand.CanExecute(null), Key: "Ctrl+Z"),
            new("close", S("Cd_Close")),
        ];
    }

    public void Set(string key, ToolInput input)
    {
        if (_question != null) return;
        switch (key)
        {
            case "tab": if (input.Choice is { } t) _vm.TabIndex = Math.Clamp(t, 0, 2); return;
            case "drawing": if (input.Choice is { } k && _vm.CanPickDrawing) _vm.DrawingIndex = Math.Clamp(k, 0, 2); return;
            case "svg": if (input.Choice is { } i && i >= 0 && i < _columns.Count) _vm.SelectColumn(_columns[i]); return;
        }
        var row = _vm.GeneralRows.Concat(_vm.CartridgeRows).Concat(_vm.ChamberRows).FirstOrDefault(r => r.Field?.Column == key)
            ?? throw new ToolError($"No field {key}.");
        _vm.SelectedRow = row;
        if (input.Text is { } text) row.Text = text;
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (_question != null)
        {
            // the answer to GMP's Save / Don't save / Cancel: the interrupted action runs again with it
            _question = null;
            var (pending, pendingData) = (_pending, _pendingData);
            _pending = _pendingData = null;
            switch (action)
            {
                case "q-save": _answer = SaveChoice.Save; break;
                case "q-discard": _answer = SaveChoice.Discard; break;
                case "q-yes":   // asked by a save: Save itself, or the Save chosen before New, Open.. or Close
                    _confirmed = true;
                    if (pending != "save") _answer = SaveChoice.Save;
                    break;
                default:   // Cancel: a kept upload that was never opened goes
                    if (pending == "open" && pendingData != null && pendingData != _file) { try { File.Delete(pendingData); } catch (IOException) { } }
                    return ToolResult.Stay;
            }
            if (pending == null) return ToolResult.Stay;
            try { return await RunAsync(pending, pendingData); }
            finally { _confirmed = false; }   // the save may not have asked again
        }
        if (action == "export") return new ToolResult(Open: "exportdrawing");
        if (action.StartsWith("unit:", StringComparison.Ordinal))
        {
            // a row's ruler: GMP's CaliberRowViewModel.ChangeUnitCommand = that field's unit to the next of its quantity
            var col = action[5..];
            var row = _vm.GeneralRows.Concat(_vm.CartridgeRows).Concat(_vm.ChamberRows).FirstOrDefault(r => r.Field?.Column == col && r.HasRuler)
                ?? throw new ToolError($"No unit on {col}.");
            row.ChangeUnitCommand.Execute(null);
            return new ToolResult(Reload: _s != null);   // the load screen shows the app's new unit
        }
        return await RunAsync(action, data);
    }

    /// <summary>The caliber being edited and its units, for the export window opened over this one.</summary>
    internal LoadDocument Document => _vm.Document;
    internal UnitSet Units => _vm.Units;

    async Task<ToolResult> RunAsync(string action, string? data)
    {
        var before = _file != null && File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : DateTime.MinValue;
        var wasFile = _file;
        string? uploaded = null;
        bool close = false;
        switch (action)
        {
            case "new":
                Pending(action, data);
                await Start(() => _vm.NewCommand.ExecuteAsync(null));   // asks CanClose itself
                if (_question != null) return ToolResult.Stay;
                if (_file != null && _vm.Status != _file) _file = null;
                break;
            case "open":
                if (data == null) return ToolResult.Stay;
                // the host deletes its upload after this call: the file is kept in the dialog's own folder (the
                // question's re-run gets that copy)
                Directory.CreateDirectory(_tmp);
                var kept = Path.GetDirectoryName(data) == _tmp ? data : Path.Combine(_tmp, Path.GetFileName(data));
                if (kept != data) File.Copy(data, kept, true);
                uploaded = kept;
                Pending(action, kept);
                _d.NextCaliberPath = kept;
                await Start(() => _vm.OpenCommand.ExecuteAsync(null));   // asks CanClose itself, then takes the file
                _d.NextCaliberPath = null;
                if (_question != null) return ToolResult.Stay;
                if (_vm.Mode == CaliberDesignMode.File && _vm.Status == kept) _file = kept;
                else { try { File.Delete(kept); } catch (IOException) { } }
                break;
            case "save":
                Pending(action, data);
                if (await Start(_vm.SaveAsync) && _vm.Mode == CaliberDesignMode.Tab) _loadChanged = true;
                if (_question != null) return ToolResult.Stay;
                break;
            case "saveas":
                await _vm.SaveAsCommand.ExecuteAsync(null);
                break;
            case "undo":
                if (_vm.UndoCommand.CanExecute(null)) _vm.UndoCommand.Execute(null);
                break;
            case "close":
                Pending(action, data);
                close = await Start(_vm.CanCloseAsync);
                if (_question != null) return ToolResult.Stay;
                break;   // a save that failed: the dialog stays, with GMP's message
            default:
                throw new ToolError($"Unknown action {action}.");
        }
        _pending = _pendingData = null;
        _answer = null;
        // a save wrote a .caliber into the temporary folder (the file of before, newer now, or a new one that is not the
        // upload just opened): the page gets it as a download
        ToolFile? download = null;
        var wrote = wasFile != null && File.Exists(wasFile) && File.GetLastWriteTimeUtc(wasFile) > before ? wasFile
            : _file != null && _file != wasFile && _file != uploaded && File.Exists(_file) ? _file : null;
        if (wrote != null) download = new ToolFile(Path.GetFileName(wrote), await File.ReadAllTextAsync(wrote), "application/xml");
        var message = _d.TakeNotices() is { Count: > 0 } taken ? string.Join("\n", taken) : null;
        if (close) return new ToolResult(Close: true, Reload: _loadChanged, Message: message, Download: download);
        return new ToolResult(Reload: action == "save" && _loadChanged && _vm.Mode == CaliberDesignMode.Tab, Message: message, Download: download);
    }

    /// <summary>Starts a GMP command that may save: in DB mode under the database's lock (the save reads and writes the DB,
    /// and the database windows re-read their lists inside it). Every question answers at once, so it runs to its end here.</summary>
    T Start<T>(Func<T> command) where T : Task
    {
        if (_vm.Mode != CaliberDesignMode.Db) return command();
        lock (_app.DbGate) return command();
    }

    /// <summary>Remembers the action GMP's question may interrupt, so that the answer runs it again.</summary>
    void Pending(string action, string? data)
    {
        _pending = action;
        _pendingData = data;
    }

    public void Close()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
