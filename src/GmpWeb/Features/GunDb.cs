// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>Extras ▸ Gun database..: GMP's Gun Database window (GunDbViewModel) and its gun editor (GunEditorViewModel) as
/// two stacked tool dialogs. GMP's commands run unchanged: when one asks for the editor (IDialogs.EditGunAsync) the window's
/// dialog answers with "open the gun-editor dialog over me" and the command waits on that dialog's OK / Cancel; a taken name
/// brings the editor back with the edits, as GMP's loop does. The editor's caliber picker is GMP's DB picker window (the
/// user-db tool in picker mode, with New / Edit through the Cartridge Designer) and its gas leakage Edit.. GMP's leakage
/// editor over the gun's scratch load, each a third dialog.</summary>
public static class GunDb
{
    public static void Map(AppState st)
    {
        st.Tools.Register("gun-db", c => new GunDbTool(c.App, c.Session));   // no load = GMP's stand-alone window
        st.Tools.Register("gun-editor", c => new GunEditorTool(c.App, Parent<GunDbTool>(c)));
        st.Tools.Register("gun-leakage", c =>
        {
            var editor = Parent<GunEditorTool>(c);
            return new LeakageTool(editor.Dialogs, editor.TakeLeakage());
        });
    }

    /// <summary>The dialog this one was opened over (the page passes its id as the argument "tool").</summary>
    static T Parent<T>(ToolContext c) where T : class =>
        c.App.Tools.Find(c.Arg("tool") ?? "") as T ?? throw new ToolError("The Gun Database window is closed; open it again.");

    internal static string S(string key) => Strings.Plain(key);
}

/// <summary>GMP's GunDbWindow: the list of guns under GMP's File menu (New.. / New from a copy.. / Save changes / Edit.. / Import.. /
/// Export.. / Close) and Edit menu (Edit.. / Delete), the list's context menu, Cancel and "Use in the load" like GMP's footer;
/// opened without a load (Extras ▸ Gun database.., the toolbar, Ctrl+F4 with no load open) it stands alone with
/// Close only and dialog slots of its own, like the database windows. Opened like GMP's GunDbAsync: when no gun
/// matches the load's, GMP's no-match question comes first (Add to DB / Select from DB when guns are saved / Cancel) as the
/// dialog's content; Add to DB runs GMP's ImportFromLoadAsync = the editor over this dialog, and when it is saved the gun goes
/// onto the load (ApplyAsync) and the list shows it, a cancelled editor closes the window.</summary>
sealed class GunDbTool : ITool
{
    readonly AppState _app;
    readonly LoadSession? _s;
    readonly WebDialogs _d;                  // the load's dialog slots, or the window's own without a load
    readonly IDialogs _proxy;
    readonly GunDbViewModel _vm;
    bool _importing;                         // Add to DB's editor is open: its end applies the gun or closes the window
    ToolResult? _pending;                    // what the page gets on its re-read after the editor closed
    // the GMP command running (it waits on the editor) and the editor it asked for, with the answer it waits on
    Task? _run;
    TaskCompletionSource _asked = new();
    GunEditorViewModel? _editor;
    TaskCompletionSource<bool>? _answer;
    string? _exportDir;
    // the load's slots as they were and as this window filled them (as Add to DB keeps them)
    readonly Func<GunEditorViewModel, Task<bool>>? _prevEditor, _myEditor;
    readonly Func<string, string, string?>? _prevSavePath, _mySavePath;
    bool _closed;

    public GunDbTool(AppState app, LoadSession? s)
    {
        _app = app;
        _s = s;
        (_proxy, _d) = s is { } ls ? (ls.DialogsProxy, ls.Dialogs) : WebDialogs.New();
        // GMP's OpenGunDbAsync: with a load its GunDbCommand (the load's units), without one the window over the app's units
        lock (app.DbGate) _vm = new GunDbViewModel(s?.Document, app.Db, app.User, _proxy, s is { } su ? () => su.Workspace.Units : () => app.Units)
            { DbFilters = app.DbFilters };   // The gun editor's caliber picker starts with the kept filters
        // GMP's GunDbAsync: no saved gun matches the load's = AskGunNoMatchAsync's PromptWindow under the app title with Add to DB /
        // Select from DB (only when guns are saved) / Cancel; the page asks it over the window as it opens, ✕ / Escape = Cancel.
        // The stand-alone window asks nothing (GMP shows it at once).
        if (s != null && !_vm.SelectMatch() && _vm.UserError == null)
        {
            var gunName = s.Document.Get("gun", "GunName");
            var message = string.IsNullOrWhiteSpace(gunName) ? GunDb.S("GunDb_NoMatchUnnamed") : Strings.Format("GunDb_NoMatch", gunName);
            var cancel = new ToolAction("nm-cancel", GunDb.S("Cancel"));
            _pending = new ToolResult(Ask: new ToolAsk(GunDb.S("AppTitle"), message, _vm.Rows.Count > 0
                ? [new("nm-add", GunDb.S("Cmd_AddToDb")), new("nm-select", GunDb.S("GunDb_SelectFromDb")), cancel]
                : [new("nm-add", GunDb.S("Cmd_AddToDb")), cancel]));
        }
        _prevEditor = _d.GunEditor;
        _prevSavePath = _d.UserFileSavePath;
        _d.GunEditor = _myEditor = editor =>
        {
            if (_closed) return _prevEditor?.Invoke(editor) ?? Task.FromResult(false);
            _editor = editor;
            _answer = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _answer.Task;
        };
        _d.UserFileSavePath = _mySavePath = (table, name) =>
        {
            if (_closed) return _prevSavePath?.Invoke(table, name);
            _exportDir = Path.Combine(Path.GetTempPath(), "gmpweb-gun-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_exportDir);
            var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
            // GMP's Dialogs.UserFileName: the table's extension once, also after a name with a period.
            var file = safe.Length > 0 ? safe : table;
            return Path.Combine(_exportDir, file.EndsWith("." + table, StringComparison.OrdinalIgnoreCase) ? file : file + "." + table);
        };
    }

    public string Title => GunDb.S("GunDb_Title");

    /// <summary>The dialog slots the gun editor and its leakage window talk through.</summary>
    public WebDialogs Dialogs => _d;
    public IDialogs DialogsProxy => _proxy;

    public IReadOnlyCollection<string> Uploads => ["import"];
    public IReadOnlyCollection<string> MultiUploads => ["import"];

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>();
        if (_vm.UserError != null) rows.Add(ToolRow.Note(_vm.UserError, "err"));
        if (_vm.IsEmpty) rows.Add(ToolRow.Note(GunDb.S("GunDb_Empty"), "dim"));
        else rows.Add(ToolRow.Table("guns", [GunDb.S("GunDb_Name"), GunDb.S("GunDb_Date")],
            _vm.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Date]).ToList(), true, _vm.Rows.ToList().IndexOf(_vm.Selected!) is var i && i >= 0 ? i : null,
            action: "edit", menu: ListMenu()));   // GMP's list: a double-click edits (OnEdit), the right-click menu has GMP's items
        if (_vm.ApplyTip != null) rows.Add(ToolRow.Note(_vm.ApplyTip, "warn"));
        return rows;
    }

    /// <summary>GMP's list ContextMenu: New / New from a copy / Edit / Export / Delete.</summary>
    IReadOnlyList<ToolAction> ListMenu() =>
    [
        new("new", GunDb.S("GunDb_New"), Enabled: _vm.NewCommand.CanExecute(null)),
        new("copy", GunDb.S("GunDb_Copy"), Enabled: _vm.CopyCommand.CanExecute(null)),
        new("edit", GunDb.S("GunDb_Edit"), Enabled: _vm.EditCommand.CanExecute(null)),
        new("export", GunDb.S("GunDb_Export"), Enabled: _vm.ExportCommand.CanExecute(null)),
        new("delete", GunDb.S("GunDb_Delete"), Enabled: _vm.DeleteCommand.CanExecute(null)),
    ];

    /// <summary>GMP's footer: Close alone for the stand-alone window, else Use in the load (IsDefault, GMP's ApplyTip
    /// while the load is locked), then Cancel, ordered as in GMP, like the database windows.</summary>
    public IReadOnlyList<ToolAction> Actions() => _vm.IsStandalone
        ? [new("close", GunDb.S("GunDb_Close"))]
        : [new("apply", GunDb.S("GunDb_Apply"), true, _vm.CanApply, Default: true, Tip: _vm.ApplyTip), new("cancel", GunDb.S("Cancel"))];

    /// <summary>GMP's menu bar (GunDbWindow.axaml) in its order with its gestures: File = New.. / New from a copy.. / Save
    /// changes / Edit.. / Import.. / Export.. / Close with GMP's separators, Edit = Edit.. / Delete.</summary>
    public IReadOnlyList<ToolMenu>? Menus =>
    [
        new(GunDb.S("GunDb_File").Replace("_", ""),
        [
            new("new", GunDb.S("GunDb_New"), Enabled: _vm.NewCommand.CanExecute(null), Key: "Ctrl+N"),
            new("copy", GunDb.S("GunDb_Copy"), Enabled: _vm.CopyCommand.CanExecute(null), Key: "Ctrl+Shift+N"),
            ToolAction.Separator,
            new("save", GunDb.S("GunDb_Save"), Enabled: _vm.SaveCommand.CanExecute(null), Key: "Ctrl+S"),
            ToolAction.Separator,
            new("edit", GunDb.S("GunDb_Edit"), Enabled: _vm.EditCommand.CanExecute(null), Key: "Ctrl+Shift+E"),
            ToolAction.Separator,
            new("import", GunDb.S("GunDb_Import"), Enabled: _vm.ImportCommand.CanExecute(null), Upload: ".gun,.xml", Key: "Ctrl+I", Multiple: true),
            new("export", GunDb.S("GunDb_Export"), Enabled: _vm.ExportCommand.CanExecute(null), Key: "Ctrl+E"),
            ToolAction.Separator,
            new("close", GunDb.S("GunDb_Close")),
        ]),
        new(GunDb.S("Menu_Edit").Replace("_", ""),
        [
            new("edit", GunDb.S("GunDb_Edit"), Enabled: _vm.EditCommand.CanExecute(null)),
            new("delete", GunDb.S("GunDb_Delete"), Enabled: _vm.DeleteCommand.CanExecute(null)),
        ]),
    ];

    public void Set(string key, ToolInput input)
    {
        if (key == "guns" && input.Choice is { } i && i >= 0 && i < _vm.Rows.Count) _vm.Selected = _vm.Rows[i];
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (_run != null) throw new ToolError("Finish the gun editor first.");
        switch (action)
        {
            case "nm-cancel": return ToolResult.Cancel;
            case "nm-select": return ToolResult.Stay;   // the list stays, unselected
            case "nm-add":   // GMP's Add to DB: the load's gun in the editor; saved = on the load and selected, cancelled = nothing opens
            {
                _importing = true;
                var imported = await RunAsync(() => _vm.ImportFromLoadAsync());
                return imported.Open != null ? imported : await AfterImportAsync(imported);
            }
            case "save":   // GMP's Save changes: every change is in gun.xml already, the list is re-read
                lock (_app.DbGate) _vm.SaveCommand.Execute(null);
                return Extras.WithNotices(_d, ToolResult.Stay);
            case "apply":
                if (_s == null) return ToolResult.Stay;
                bool ok = await _vm.ApplyAsync();
                if (ok) _s.TellNewLoad();   // The end of its GunDbAsync
                return Extras.WithNotices(_d, ok ? ToolResult.Done : ToolResult.Stay, error: !ok);
            case "new": return await RunAsync(() => _vm.NewCommand.ExecuteAsync(null));
            case "copy": return await RunAsync(() => _vm.CopyCommand.ExecuteAsync(null));
            case "edit":   // the button, or a double-click on a row (GMP's OnEdit) with the row's index
                if (int.TryParse(data, out var at) && at >= 0 && at < _vm.Rows.Count) _vm.Selected = _vm.Rows[at];
                return await RunAsync(() => _vm.EditCommand.ExecuteAsync(null));
            case "delete":   // GMP's ConfirmAsync: the question goes to the page first, its Delete runs the command with Yes
                if (_vm.Selected is not { } row) return ToolResult.Stay;
                return ToolResult.Stay with { Ask = ToolAsk.Confirm(Strings.Format("UserDb_ConfirmDelete", row.Name), GunDb.S("GunDb_Delete"), "q-yes") };
            case "q-yes":   // the Yes answers only this command's question: GMP asks it before its first await
                return await RunAsync(() =>
                {
                    _d.Yes = true;
                    try { return _vm.DeleteCommand.ExecuteAsync(null); }
                    finally { _d.Yes = false; }
                });
            case "import":
                if (data == null) throw new ToolError("Choose a file.");
                _d.NextUserFilePaths = data.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return await RunAsync(() => _vm.ImportCommand.ExecuteAsync(null));
            case "export":
                var r = await RunAsync(() => _vm.ExportCommand.ExecuteAsync(null));
                if (_exportDir == null) return r;
                try
                {
                    var file = Directory.EnumerateFiles(_exportDir).FirstOrDefault();
                    return file == null ? r : r with { Download = new ToolFile(Path.GetFileName(file), File.ReadAllText(file), "application/xml") };
                }
                finally { try { Directory.Delete(_exportDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } _exportDir = null; }
            default: return ToolResult.Cancel;
        }
    }

    /// <summary>Runs a GMP command: when it asks for the gun editor the answer opens the gun-editor dialog over this one and
    /// the command keeps waiting; otherwise its messages come back with the list re-read.</summary>
    async Task<ToolResult> RunAsync(Func<Task> command)
    {
        _asked = new TaskCompletionSource();
        Task run;
        lock (_app.DbGate) run = command();
        _run = run;
        await Task.WhenAny(run, _asked.Task);
        if (_editor != null) return new ToolResult(Open: "gun-editor");
        return Finished();
    }

    ToolResult Finished()
    {
        var run = _run!;
        _run = null;
        if (run.IsFaulted) throw new ToolError(run.Exception!.InnerException?.Message ?? run.Exception.Message);
        return Extras.WithNotices(_d, ToolResult.Stay);
    }

    /// <summary>The editor GMP asked for, taken by the gun-editor dialog as it opens.</summary>
    public GunEditorViewModel TakeEditor() => _editor ?? throw new ToolError("GMP asked for no gun editor.");

    /// <summary>The gun-editor dialog's answer. True = saved: GMP checks the name and either finishes or asks for the editor
    /// again (the same gun, "name taken" as the message); the next editor comes back, or null with the command's messages when
    /// it finished.</summary>
    public async Task<(GunEditorViewModel? Next, string? Message)> AnswerAsync(bool saved)
    {
        if (_answer is not { } answer) return (null, null);
        _editor = null;
        _answer = null;
        _asked = new TaskCompletionSource();
        var run = _run!;
        lock (_app.DbGate) answer.TrySetResult(saved);
        await Task.WhenAny(run, _asked.Task);
        if (_editor != null)
        {
            var message = _d.TakeNotices() is { Count: > 0 } taken ? string.Join("\n", taken) : null;
            return (_editor, message);
        }
        ToolResult r;
        try { r = Finished(); }
        catch (ToolError) { _importing = false; throw; }
        if (_importing) _pending = await AfterImportAsync(r);
        return (null, r.Message);
    }

    /// <summary>The end of Add to DB's import, like GMP's GunDbAsync: no gun saved = the window doesn't open (closes here),
    /// a saved gun goes onto the load and the window shows it.</summary>
    async Task<ToolResult> AfterImportAsync(ToolResult r)
    {
        _importing = false;
        if (_vm.Selected == null) return _vm.UserError == null ? ToolResult.Cancel with { Message = r.Message } : r;
        if (_s == null) return r;
        Task<bool> apply;
        lock (_s.Gate) apply = _vm.ApplyAsync();
        bool ok = await apply;
        if (ok) _s.TellNewLoad();
        return Extras.WithNotices(_d, r with { Reload = ok });
    }

    public ToolResult? TakePending()
    {
        var r = _pending;
        _pending = null;
        return r;
    }

    public void Close()
    {
        if (_answer is { } a) { _editor = null; _answer = null; a.TrySetResult(false); }
        _closed = true;
        if (ReferenceEquals(_d.GunEditor, _myEditor)) _d.GunEditor = _prevEditor;
        if (ReferenceEquals(_d.UserFileSavePath, _mySavePath)) _d.UserFileSavePath = _prevSavePath;
    }
}

/// <summary>GMP's GunEditorWindow: the name, GMP's left grid (the caliber picker row, the caliber's values, the barrel) and
/// right grid (optional values, the gas leakage Edit..) over the gun's scratch load, the description, Cancel / OK.</summary>
sealed class GunEditorTool : ITool, IPickHost, IDesignHost
{
    readonly AppState _app;
    readonly WebDialogs _d;                  // the Gun Database window's dialog slots (the load's, or its own without a load)
    readonly IDialogs _proxy;
    readonly GunDbTool _parent;
    GunEditorViewModel _vm;
    LeakageViewModel? _leakage;
    (DbItem? Item, bool Chamber, bool Gordons)? _design;   // the caliber the picker sent to the Cartridge Designer, opened on the re-read
    bool _answered;

    public GunEditorTool(AppState app, GunDbTool parent)
    {
        _app = app;
        _d = parent.Dialogs;
        _proxy = parent.DialogsProxy;
        _parent = parent;
        _vm = parent.TakeEditor();
    }

    public string Title => _vm.Title;
    public bool Wide => true;
    public WebDialogs Dialogs => _d;

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Note(GunDb.S("GunDb_Info"), "dim"),
            ToolRow.Input("name", GunDb.S("GunDb_Name"), _vm.Name, error: _vm.Name.Trim().Length == 0 ? GunDb.S("Editor_FixFields") : null),
        };
        var right = _vm.RightRows.Select(Row).ToList();
        right.Add(ToolRow.TextArea("descr", GunDb.S("GunDb_Description"), _vm.Description));
        rows.Add(ToolRow.Panel(_vm.LeftRows.Select(Row).ToList(), "g:2"));
        rows.Add(ToolRow.Panel(right, "g:2"));
        return rows;
    }

    /// <summary>One of GMP's grid rows as a tool row: the 🔍 row a button with the caliber's name, a field its box, an info row
    /// its value (the leakage row GMP's "Edit.." button), a section row a heading.</summary>
    static ToolRow Row(object row) => row switch
    {
        SearchRow s => ToolRow.Button(s.Text, "pickcal"),
        SectionRow s => ToolRow.Heading(s.Title),
        InfoRow i when i.HasEdit => ToolRow.Button(i.Text, "leakage", text: i.Label),
        InfoRow i => ToolRow.Info(i.Label, i.Text, i.Unit),
        FieldViewModel f when f.IsFlag => ToolRow.Check(Key(f), f.Label, f.IsChecked, readOnly: f.IsMuted || f.IsLocked),
        FieldViewModel f when f.Choices != null => ToolRow.Select(Key(f), f.Label, f.Choices, f.ChoiceIndex, readOnly: f.IsMuted || f.IsLocked),
        FieldViewModel f => ToolRow.Input(Key(f), f.Label, f.Text, f.UnitText, f.IsInvalid ? "Check this value." : null, f.Tip, readOnly: f.IsMuted || f.IsLocked),
        _ => ToolRow.Note(row.ToString() ?? "", "dim"),
    };

    static string Key(FieldViewModel f) => $"{f.Def.Section}.{f.Def.Name}";

    FieldViewModel? Field(string key) =>
        _vm.LeftRows.Concat(_vm.RightRows).OfType<FieldViewModel>().FirstOrDefault(f => Key(f) == key);

    public IReadOnlyList<ToolAction> Actions() =>
        [new("ok", GunDb.S("Ok"), true, _vm.CanSave, Default: true), new("cancel", GunDb.S("Cancel"))];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "name": _vm.Name = input.Text ?? ""; break;
            case "descr": _vm.Description = input.Text ?? ""; break;
            default:
                if (Field(key) is not { } f) break;
                if (input.Text != null) f.Text = input.Text;
                else if (input.Choice is { } c) f.ChoiceIndex = c;
                else if (input.Checked is { } on) f.IsChecked = on;
                break;
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        switch (action)
        {
            case "ok":
            case "cancel":
                if (action == "ok" && !_vm.CanSave) throw new ToolError(GunDb.S("Editor_FixFields"));
                _answered = true;
                var (next, message) = await _parent.AnswerAsync(action == "ok");
                if (next == null) return ToolResult.Cancel with { Message = message };
                _vm = next;   // the name was taken: GMP's editor again, with the edits
                _answered = false;
                return ToolResult.Stay with { Message = message };
            case "pickcal":   // GMP's PickCaliberAsync = PickAsync(DbPickerViewModel): the DB picker window over this dialog
                return new ToolResult(Open: "user-db");
            case "leakage":   // GMP's ShowLeakageAsync over the scratch load: the gun-leakage dialog over this one
                _d.Leakage = vm => { _leakage = vm; return Task.CompletedTask; };
                try { await _vm.LeakageCommand.ExecuteAsync(null); }
                finally { _d.Leakage = null; }
                return _leakage == null ? ToolResult.Stay : new ToolResult(Open: "gun-leakage");
            default: return ToolResult.Stay;
        }
    }

    public LeakageViewModel TakeLeakage() => _leakage ?? throw new ToolError("Press Edit.. on the gas leakage row first.");

    /// <summary>The picker's Choose: GMP's ApplyAsync puts the caliber's inputs and file onto the scratch load (the stored case
    /// volume as ticked); the picker closes and this dialog is re-read with the new values.</summary>
    public async Task<ToolResult> PickedAsync(DbItem item, bool stored)
    {
        _d.UseStored = stored;
        Task<bool> apply;
        try
        {
            lock (_app.DbGate) apply = DbPickerViewModel.ApplyAsync(_app.Db, _proxy, "caliber", item, _vm.Scratch);
            await apply;
        }
        finally { _d.UseStored = false; }
        return Extras.WithNotices(_d, ToolResult.Cancel);
    }

    public void Design((DbItem? Item, bool Chamber, bool Gordons) design) => _design = design;

    /// <summary>The re-read after the picker closed: a caliber sent to the designer opens it over this dialog (GMP's
    /// OnDesignRequested posts the designer after the modal picker closed).</summary>
    public ToolResult? TakePending() => _design != null ? new ToolResult(Open: "designer") : null;

    public (DbItem? Item, bool Chamber, bool Gordons) TakeDesign()
    {
        var d = _design ?? throw new ToolError("Press New or Change in the Cartridge Designer.. in the caliber picker first.");
        _design = null;
        return d;
    }

    /// <summary>Closed by ✕ or Escape: GMP's editor cancelled. Nobody waits on the answer, so a failure of GMP's command
    /// after it goes into the load's notices and shows with the Gun Database window's next answer.</summary>
    public void Close()
    {
        if (_answered) return;
        _answered = true;
        _parent.AnswerAsync(false).ContinueWith(t =>
        {
            _d.Notice(t.Exception!.InnerException?.Message ?? t.Exception.Message);
        }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
