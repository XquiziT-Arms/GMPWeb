// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>GMP's Kolbe powders list: Extras ▸ Kolbe Ba of every powder… and the Model panel's "Kolbe
/// powders…" open GMP's Bnp1PowdersViewModel (MainWindowViewModel.OpenBnp1Powders) as a wide tool dialog without a load gate.
/// GMP's Bnp1PowdersWindow: the filter (live) and Only mine over the list (Maker / Powder / Ba / Starting Ba / Base / Source /
/// Changed, own rows bold), Remove old seeded entries (only while the file has any), Back to starting value and Close. GMP's
/// multi-select ListBox is the table's ticks (the selection; none ticked = the clicked row), and GMP's Ba box in each row is
/// one Ba box under the list for the clicked row (the same BaText binding: a typed Ba is saved as yours, empty drops yours).
/// GMP's question before Back to starting value is the page's question over the dialog. GMP's view model drops the own Ba of
/// the open loads with those powders itself; here that runs per load under its gate after the action, so the view model gets
/// no documents. The Kolbe defaults tick, the Base from column, a Base select for the clicked row (GMP's
/// per-row combobox), Export defaults… as a CSV download and Import… as an upload whose change list is the
/// page's question with a scrolling list (ToolAsk.List). The Note column and a Note box for the clicked
/// row (typed on a Kolbe default while Edit database is on), Delete propellant… for the user's own propellants (its list
/// question over the dialog, "delete-yes"), Import… for everyone (GMP's overwrite warning in its question).
/// Every powder has its Kolbe default row and any number of named User lines (the Line column; a User line's name
/// is typed in the Line box for the clicked row). Add User line… asks the line's name, then its Ba, over the dialog (ToolAsk.Input
/// answers GMP's AskTextAsync); Delete User line… asks as GMP does ("delete-lines-yes"); Use in the load (Choose) puts the clicked
/// row into the load the list was opened from (arg "load", run under that load's gate), and closes the list. A load's own Ba is
/// never dropped by an edit or a delete: the view model is given no documents. The list opens at a powder (args "maker" and
/// "name": GMP's GoTo, the propellant pane's Kolbe title). Export User lines… (a CSV download), and Import… takes
/// either file; a User lines file opens GMP's tick list as a dialog over this one ("import-user-lines"), which the waiting
/// ImportCommand gets its answer from. The Note box is open on a User line too, with or without Edit
/// database, and both files carry the note.</summary>
public sealed class Bnp1PowdersTool : ITool
{
    readonly AppState _app;
    readonly Bnp1PowdersViewModel _vm;
    readonly WebDialogs _state;
    readonly object _lock = new();   // the tool's own: the store's Changed reloads from a worker (GMP's post to the UI thread)
    readonly HashSet<string> _ticked = new(StringComparer.Ordinal);
    string? _picked;
    ToolAsk? _ask;
    readonly LoadSession? _s;   // the load Use in the load changes (the page's load on top when the list was opened)
    Bnp1PowderRowViewModel? _seenAt;   // GMP's At (the row the window scrolls to): taken as the clicked row once
    TaskCompletionSource<string?>? _text;   // the text question GMP asked, waiting for the page's answer
    TaskCompletionSource _asked = new();
    string _confirmYes = "reset-yes";

    public static void Map(AppState st) => st.Tools.Register("bnp1-powders", c => new Bnp1PowdersTool(c));

    Bnp1PowdersTool(ToolContext c)
    {
        var app = c.App;
        _app = app;
        _s = c.Arg("load") is { Length: > 0 } loadId ? app.Sessions.Find(loadId) : null;
        (var dialogs, _state) = WebDialogs.New();
        _context = new LoadSession.GateContext(_lock, app.DbGate);
        // GMP's ConfirmAsync (Back to starting value, Delete User line… of one line): asked by the page over the dialog,
        // "reset-yes" / "delete-lines-yes" runs the command again
        _state.Confirm = (text, yes) =>
        {
            _ask = ToolAsk.Confirm(text, Strings.WithoutAccessKey(yes), _confirmYes);
            return Task.FromResult(false);
        };
        // GMP's AskTextAsync (Add User line…: the name, then the Ba): a box over the dialog; the command waits for the
        // page's answer ("text-yes" with the text, "text-no" = cancelled)
        _state.Text = (title, suggested) =>
        {
            var tcs = _text = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var parts = title.Split('\n', 2);
            _ask = new ToolAsk(parts[0], parts.Length > 1 ? parts[1] : "", [new("text-yes", Strings.WithoutAccessKey(Strings.Plain("Ok"))),
                new("text-no", Strings.WithoutAccessKey(Strings.Plain("Cancel")))], Input: suggested);
            _asked.TrySetResult();
            return tcs.Task;
        };
        // GMP's tick list of a User lines file: the "import-user-lines" dialog opens over this one and answers
        _state.ImportUserLines = vm =>
        {
            ImportList = vm;
            _importAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _asked.TrySetResult();
            return _importAnswer.Task;
        };
        // GMP's Import…: the change list is asked over the dialog, "import-yes" applies it
        // GMP's Delete propellant… asks its list the same way: _listYes names the action that answers it
        _state.ConfirmList = (text, list, yes) =>
        {
            _ask = ToolAsk.ConfirmList(text, list, Strings.WithoutAccessKey(yes), _listYes);
            return Task.FromResult(false);
        };
        // The view model's Reload reads the user's propellants: every action that can reload holds the DB gate
        // inside the tool's lock (the order everywhere here: _lock, then DbGate)
        lock (app.DbGate)   // the powders are read once, in the constructor's first Reload
            // The list holds the database's powders only; the user's own come in through their Kolbe lines
            _vm = new Bnp1PowdersViewModel(() => { lock (app.DbGate) return Bnp1PowderList.Powders(app.Db); }, app.Bnp1, dialogs,
                post: a => Background.Run("Kolbe powders list", () => { lock (_lock) lock (app.DbGate) a(); }))
            {
                // Use in the load goes into the load the list was opened from (its Used closes the list)
                Load = () => _s is { IsDisposed: false } s ? s.Vm : null,
                // GMP (MainWindowViewModel.OpenBnp1Powders): the database's own powders (Kolbe defaults, the check
                // file's rows; read once, again for an export) and Extras ▸ Edit database… (the server's one switch)
                DbPowders = () => { lock (app.DbGate) return Bnp1PowderList.Powders(app.Db); },
                Edit = app.DbEdit,
                User = app.User,   // Delete propellant… removes the user's own propellants
            };
        _vm.Used += () => _used = true;
        // GMP's GoTo: the propellant pane's Kolbe title opens the list at its powder (the line the load uses, else the default)
        // GMP's OpenBnp1Powders(at): the Model panel's button and the propellant pane's Kolbe title open the list at the powder of
        // the load on top (the line it uses, else the default); a powder the list does not have shows the top
        PowderName? at = c.Arg("name") is { Length: > 0 } name ? new PowderName(c.Arg("maker") ?? "", name) : null;
        if (_s != null)
            lock (_s.Gate)
            {
                at ??= _s.Vm.Bnp1Panel.Powder;
                if (at is { } here) lock (app.DbGate) _vm.GoTo(here);   // (GoTo reads the load on top)
            }
        else if (at is { } there) lock (app.DbGate) _vm.GoTo(there);
    }

    bool _used;

    /// <summary>The uploaded check file kept while its question shows (the upload's folder goes with its request).</summary>
    string? _importFile;

    /// <summary>The action that answers the next ConfirmListAsync: "import-yes" or "delete-yes".</summary>
    string _listYes = "import-yes";

    static string S(string key) => Strings.Plain(key);

    public string Title => _vm.Title;
    public bool Wide => true;

    Bnp1PowderRowViewModel? Picked => _picked != null ? _vm.Rows.FirstOrDefault(r => r.RowKey == _picked) : null;

    /// <summary>GMP's Selected (the ListBox's selection): the ticked rows shown, else the clicked one.</summary>
    void Select()
    {
        // GMP's At (GoTo, a line just added): the window selects and scrolls to that row, once
        if (_vm.At is { } at && !ReferenceEquals(at, _seenAt)) { _seenAt = at; _picked = at.RowKey; _ticked.Clear(); }
        var ticked = _vm.Rows.Where(r => _ticked.Contains(r.RowKey)).ToList();
        _vm.Selected = ticked.Count > 0 ? ticked : Picked is { } p ? [p] : [];
    }

    public IReadOnlyList<ToolRow> Rows()
    {
        lock (_lock)
        {
            Select();
            var rows = new List<ToolRow>
            {
                ToolRow.Input("filter", S("Bnp1List_Filter"), _vm.Filter, live: true),
                ToolRow.Check("mine", S("Bnp1List_OnlyMine"), _vm.OnlyMine),
                ToolRow.Check("defaults", S("Bnp1List_KolbeDefaults"), _vm.KolbeDefaults),   // The two exclude each other
            };
            if (_vm.IsEmpty) rows.Add(ToolRow.Note(S("Bnp1List_Empty"), "dim"));
            else
            {
                var shown = _vm.Rows.ToList();
                var picked = shown.FindIndex(r => r.RowKey == _picked);
                // The Line column (a User line's name, "Kolbe default" for the default) after Powder
                rows.Add(ToolRow.Table("rows",
                    [S("Bnp1List_Maker"), S("BringBack_Powder"), S("Bnp1List_Line"), "Ba", S("Bnp1List_StartingBa"), S("Bnp1List_Base"), S("Bnp1List_BaseFrom"), S("Bnp1List_Note"), S("Bnp1List_Source"), S("Db_Col_Changed")],
                    shown.Select(r => (IReadOnlyList<string>)[r.Maker, r.Name, r.LineText, r.BaText.Length > 0 ? r.BaText : "—", r.StartingText, r.BaseText, r.BaseFromText, r.NoteText, r.SourceText, r.ChangedText]).ToList(),
                    pick: true, selected: picked >= 0 ? picked : null,
                    bold: shown.Select((r, i) => (r, i)).Where(x => x.r.IsOwn).Select(x => x.i).ToList(),
                    checks: shown.Select(r => (bool?)_ticked.Contains(r.RowKey)).ToList(),
                    action: "use",   // GMP's double-click / Enter on a row: Use in the load
                    delete: "delete-lines"));   // GMP's Delete key: Delete User line…
            }
            if (Picked is { } p)
            {
                // A User line's name (typed in place); a Kolbe default reads as text
                if (p.IsOwn) rows.Add(ToolRow.Input("line", S("Bnp1List_Line"), p.LineText, tone: "twide", fieldKeys: true));
                else if (p.LineText.Length > 0) rows.Add(ToolRow.Note(S("Bnp1List_Line") + ": " + p.LineText, "dim"));
                // GMP's row Ba box (greyed on a locked Kolbe default) and its base box, for the clicked row
                rows.Add(ToolRow.Input("ba", "Ba: " + p.Row.Powder, p.BaText, error: p.IsInvalid ? p.Problem : null, tip: p.BaBoxTip,
                    readOnly: !p.CanEditBa, fieldKeys: true));
                rows.Add(ToolRow.Select("base", S("Bnp1List_Base"), [S("Label_Bnp1Single"), S("Label_Bnp1Double")], p.BaseIndex, readOnly: !p.CanEditBase));
                // the note (Enter / leaving saves): typed on a User line, and on a Kolbe default while Edit
                // database is on; its tip is the whole note, as GMP's box has
                rows.Add(ToolRow.Input("note", S("Bnp1List_Note"), p.NoteText, tip: p.NoteText, readOnly: !p.CanEditNote, tone: "twide", fieldKeys: true));
                rows.Add(ToolRow.Note(p.BaseTip, "dim"));
                // GMP's tip on the Source column, for the clicked row: what the Ba was fitted to and, that the
                // powder is not in Kolbe's book
                foreach (var line in (p.SourceTip ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)) rows.Add(ToolRow.Note(line, "dim"));
            }
            else rows.Add(ToolRow.Note(S("Bnp1List_BaTip"), "dim"));
            if (_vm.Error is { } error) rows.Add(ToolRow.Note(error, "err"));
            return rows;
        }
    }

    public IReadOnlyList<ToolAction> Actions()
    {
        lock (_lock)
        {
            var actions = new List<ToolAction>
            {
                // The defaults to check (download); your User lines (download); either file back (upload;
                // For everyone)
                new("export", S("Bnp1List_Export"), Tip: S("Bnp1List_ExportTip")),
                new("export-user", S("Bnp1List_ExportUser"), Enabled: _vm.ExportUserCommand.CanExecute(null), Tip: S("Bnp1List_ExportUserTip")),
                new("import", S("Bnp1List_Import"), Enabled: _vm.ImportCommand.CanExecute(null), Upload: ".csv,text/csv", Tip: S("Bnp1List_ImportTip")),
            };
            // The User lines' buttons before Delete propellant…, then Back to starting value and Choose
            actions.Add(new("add-line", S("Bnp1List_AddLine"), Enabled: _vm.AddLineCommand.CanExecute(null), Tip: S("Bnp1List_AddLineTip")));
            actions.Add(new("delete-lines", S("Bnp1List_DeleteLines"), Enabled: _vm.DeleteLinesCommand.CanExecute(null), Tip: S("Bnp1List_DeleteLinesTip")));
            if (_vm.HasOldSeeded) actions.Add(new("remove-seeded", _vm.RemoveSeededText, Tip: S("Bnp1List_RemoveSeededTip")));
            // Delete propellant… before Back to starting value, as in GMP's button row
            actions.Add(new("delete", S("Bnp1List_Delete"), Enabled: _vm.DeletePropellantCommand.CanExecute(null), Tip: S("Bnp1List_DeleteTip")));
            actions.Add(new("reset", S("Bnp1List_Reset"), Enabled: _vm.BackToStartingCommand.CanExecute(null), Tip: S("Bnp1List_ResetTip")));
            // GMP's Choose (Picker_Choose, "Use in the load"): the clicked row into the load the list was opened from
            actions.Add(new("use", S("Picker_Choose"), Primary: true, Enabled: _vm.UseInLoadCommand.CanExecute(null), Tip: S("Bnp1List_UseTip")));
            actions.Add(new("close", S("GunDb_Close")));
            return actions;
        }
    }

    public void Set(string key, ToolInput input)
    {
        lock (_lock)
        {
            switch (key)
            {
                case "filter": _vm.Filter = input.Text ?? ""; return;
                case "mine": _vm.OnlyMine = input.Checked == true; return;
                case "defaults": _vm.KolbeDefaults = input.Checked == true; return;
                case "base" when Picked is { } pb && input.Choice is int b:   // GMP's CommitBase: yours, or the base table with Edit database
                    if (pb.CanEditBase) lock (_app.DbGate) pb.BaseIndex = b;
                    return;
                case "note" when Picked is { } pn:   // GMP's CommitNote: the User line's own, or the base table's row with Edit database on
                    if (pn.CanEditNote) lock (_app.DbGate) pn.NoteText = input.Text ?? "";
                    return;
                case "rows" when input.Choice is int i && i >= 0 && i < _vm.Rows.Count:
                    var row = _vm.Rows[i];
                    if (input.Checked is bool on) { if (on) _ticked.Add(row.RowKey); else _ticked.Remove(row.RowKey); }
                    else _picked = row.RowKey;
                    return;
                case "line" when Picked is { IsOwn: true } pl:   // GMP's LineText: a User line's name, typed in place
                    lock (_app.DbGate) pl.LineText = input.Text ?? "";
                    return;
                case "ba" when Picked is { } p:   // a typed Ba is the list's (a User line's); no load's own Ba changes
                    lock (_app.DbGate) p.BaText = input.Text ?? "";
                    return;
                default: return;
            }
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action == "use") return await UseAsync(data);
        if (action is "text-yes" or "text-no") return await AnswerTextAsync(action == "text-yes" ? data ?? "" : null);
        Task run;
        Task<ToolResult>? export = null;
        lock (_lock)
        lock (_app.DbGate)   // the commands' Reload reads the user's propellants
        {
            Select();
            _ask = null;
            _listYes = "import-yes";
            _confirmYes = "reset-yes";
            switch (action)
            {
                case "add-line":   // GMP's Add User line…: its name question and its Ba question are asked over the dialog
                    if (!_vm.AddLineCommand.CanExecute(null)) return ToolResult.Stay;
                    _asked = new TaskCompletionSource();
                    _addLine = LoadSession.StartUnder(_context, () => _vm.AddLineCommand.ExecuteAsync(null));   // its continuations keep the locks
                    run = Task.WhenAny(_addLine, _asked.Task);
                    break;
                case "delete-lines":   // GMP's Delete User line…: one line asks a yes / no, several a list
                    if (!_vm.DeleteLinesCommand.CanExecute(null)) return ToolResult.Stay;
                    _confirmYes = _listYes = "delete-lines-yes";
                    run = _vm.DeleteLinesCommand.ExecuteAsync(null);
                    break;
                case "delete-lines-yes":
                    if (!_vm.DeleteLinesCommand.CanExecute(null)) return ToolResult.Stay;
                    _state.Yes = true;
                    try { run = _vm.DeleteLinesCommand.ExecuteAsync(null); }
                    finally { _state.Yes = false; }
                    break;
                case "delete":   // GMP's Delete propellant…: its list question is asked over the dialog
                    if (!_vm.DeletePropellantCommand.CanExecute(null)) return ToolResult.Stay;
                    _listYes = "delete-yes";
                    run = _vm.DeletePropellantCommand.ExecuteAsync(null);
                    break;
                case "delete-yes":
                    if (!_vm.DeletePropellantCommand.CanExecute(null)) return ToolResult.Stay;
                    _state.Yes = true;
                    try { run = _vm.DeletePropellantCommand.ExecuteAsync(null); }
                    finally { _state.Yes = false; }
                    break;
                case "reset":
                    if (!_vm.BackToStartingCommand.CanExecute(null)) return ToolResult.Stay;
                    run = _vm.BackToStartingCommand.ExecuteAsync(null);   // GMP asks first: answered by Confirm above
                    break;
                case "reset-yes":
                    if (!_vm.BackToStartingCommand.CanExecute(null)) return ToolResult.Stay;
                    _state.Yes = true;
                    try { run = _vm.BackToStartingCommand.ExecuteAsync(null); }
                    finally { _state.Yes = false; }
                    break;
                case "remove-seeded":
                    _vm.RemoveOldSeededCommand.Execute(null);
                    return ToolResult.Stay;
                case "export":   // GMP's Export defaults…: SaveExportAsync's path is a temporary file, downloaded with its BOM
                    export = Export(_vm.ExportCommand);   // GMP's command runs synchronously here (the dialog slot answers at once)
                    run = export;
                    break;
                case "export-user":   // GMP's Export User lines…, the same way
                    if (!_vm.ExportUserCommand.CanExecute(null)) return ToolResult.Stay;
                    export = Export(_vm.ExportUserCommand);
                    run = export;
                    break;
                case "import":   // GMP's Import… over the upload; a check file's change list is asked over the dialog, a User
                                 // lines file's tick list is a dialog of its own that the command waits on
                    if (data == null || !_vm.ImportCommand.CanExecute(null)) return ToolResult.Stay;
                    DropImportFile();
                    // kept under its own name: GMP's texts name the file
                    var dir = Path.Combine(Path.GetTempPath(), "gmpweb-kolbe-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    _importFile = Path.Combine(dir, Path.GetFileName(data));
                    File.Copy(data, _importFile);
                    _asked = new TaskCompletionSource();
                    _importRun = LoadSession.StartUnder(_context, () => Import(yes: false));   // it goes on under the locks
                    run = Task.WhenAny(_importRun, _asked.Task);
                    break;
                case "import-yes":
                    if (_importFile == null || !_vm.ImportCommand.CanExecute(null)) return ToolResult.Stay;
                    run = Import(yes: true);
                    break;
                default:
                    return ToolResult.Cancel;
            }
        }
        await run;
        if (export != null) return await export;
        if (action == "import") await SettleAsync();   // a command that ended without the tick list: a fault reaches the page
        lock (_lock)
        {
            if (action == "import" && ImportList != null)
            {
                DropImportFile();   // GMP has read it; the ticked lines come from the tick list
                return new ToolResult(Open: "import-user-lines");
            }
            if (_ask is { } ask) { _ask = null; return new ToolResult(Ask: ask); }
            if (action is "import" or "import-yes")
            {
                // GMP's ImportBad / ImportNone boxes as the dialog's message; a base change recomputes the open loads
                // through the store's Changed, so the load screen re-reads
                DropImportFile();
                var notices = _state.TakeNotices();   // (the static build has no Extras.WithNotices)
                return new ToolResult(Reload: action == "import-yes", Message: notices.Count > 0 ? string.Join("\n", notices) : null);
            }
            // Open loads that use a deleted propellant keep their values (GMP drops no load's own Ba here), and no edit or
            // delete of a line changes a load: the loads are never touched from here
            if (action == "delete") return ToolResult.Stay;
            if (action == "delete-yes") return new ToolResult(Reload: true);
            return Notices(ToolResult.Stay);
        }
    }

    /// <summary>GMP's boxes (a line's Ba that is no number, a file that could not be written) as the dialog's message.</summary>
    ToolResult Notices(ToolResult r)
    {
        var notices = _state.TakeNotices();
        return notices.Count > 0 ? r with { Message = string.Join("\n", notices) } : r;
    }

    Task? _addLine;
    SynchronizationContext _context = null!;

    /// <summary>The page's answer to GMP's text question (null = cancelled): the waiting command goes on, up to its next
    /// question or its end.</summary>
    async Task<ToolResult> AnswerTextAsync(string? text)
    {
        TaskCompletionSource<string?>? answer;
        Task? add;
        lock (_lock)
        {
            answer = _text;
            _text = null;
            _ask = null;
            _asked = new TaskCompletionSource();
            add = _addLine;
        }
        if (answer == null || add == null) return ToolResult.Stay;
        answer.TrySetResult(text);
        await Task.WhenAny(add, _asked.Task);
        lock (_lock)
        {
            if (_ask is { } ask) { _ask = null; return new ToolResult(Ask: ask); }
            return Notices(ToolResult.Stay);
        }
    }

    /// <summary>GMP's Use in the load (Choose, double-click, Enter): the clicked row goes into the load the list was
    /// opened from, under that load's gate (the view model's command, DocumentViewModel.UseKolbeAsync); the list closes after
    /// it, as GMP's window does (Used). A powder other than the load's is put in from the database first.</summary>
    async Task<ToolResult> UseAsync(string? data)
    {
        var s = _s is { IsDisposed: false } open ? open : null;
        Task run;
        object? gate = s?.Gate;
        lock (_lock)
        {
            if (data != null && int.TryParse(data, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i)
                && i < _vm.Rows.Count) _picked = _vm.Rows[i].RowKey;
        }
        lock (_lock)
        lock (gate ?? _lock)
        lock (_app.DbGate)
        {
            Select();
            _ask = null;
            _used = false;
            if (!_vm.UseInLoadCommand.CanExecute(null)) return ToolResult.Stay;
            run = s != null ? s.StartUnderGates(_app.DbGate, () => _vm.UseInLoadCommand.ExecuteAsync(null)) : _vm.UseInLoadCommand.ExecuteAsync(null);
        }
        await run;
        if (s != null) _app.ApplyBnp1(s);   // Kolbe's model recomputes for the new Ba, and the pane reads it again
        lock (_lock)
        {
            var notices = _state.TakeNotices();
            if (s != null) notices.AddRange(s.Dialogs.TakeNotices());
            var message = notices.Count > 0 ? string.Join("\n", notices) : null;
            return _used ? new ToolResult(Close: true, Reload: true, Message: message) : new ToolResult(Message: message);
        }
    }

    public IReadOnlyCollection<string> Uploads => ["import"];

    /// <summary>Runs GMP's ImportCommand over the kept file; <paramref name="yes"/> answers its change list's question.</summary>
    Task Import(bool yes)
    {
        _state.ImportFiles = [_importFile!];
        _state.Yes = yes;
        try { return _vm.ImportCommand.ExecuteAsync(null); }
        finally { _state.Yes = false; _state.ImportFiles = []; }
    }

    TaskCompletionSource<bool>? _importAnswer;   // GMP's ShowImportUserLinesAsync, waiting for the tick list's dialog
    Task? _importRun;                            // the ImportCommand that goes on after it
    bool _linesImported;

    /// <summary>The tick list GMP asked to show, taken by the import-user-lines dialog as it opens.</summary>
    internal ImportUserLinesViewModel? ImportList { get; private set; }

    /// <summary>The import-user-lines dialog closed (<paramref name="import"/>: by Import): GMP's command goes on and writes
    /// the ticked lines.</summary>
    internal void ImportListClosed(ImportUserLinesViewModel vm, bool import)
    {
        TaskCompletionSource<bool>? answer;
        lock (_lock)
        {
            if (!ReferenceEquals(vm, ImportList)) return;
            answer = _importAnswer;
            (ImportList, _importAnswer) = (null, null);
            _linesImported = import;
        }
        answer?.TrySetResult(import);
    }

    /// <summary>The list's re-read after the tick list closed shows what GMP's command wrote.</summary>
    public async Task SettleAsync()
    {
        Task? run;
        lock (_lock) run = ImportList == null ? _importRun : null;
        if (run == null) return;
        try { await run; }
        finally { lock (_lock) if (ReferenceEquals(run, _importRun)) _importRun = null; }
    }

    /// <summary>Imported lines can change what a load's Kolbe pane shows: the load screen re-reads, as after a check file.</summary>
    public ToolResult? TakePending()
    {
        lock (_lock)
        {
            if (!_linesImported) return null;
            _linesImported = false;
            return Notices(new ToolResult(Reload: true));
        }
    }

    /// <summary>GMP's ExportCommand / ExportUserCommand into a temporary folder; the file (UTF-8 with GMP's BOM) is the download.</summary>
    async Task<ToolResult> Export(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gmpweb-kolbe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string? saved = null;
            _state.ExportSavePath = (name, ext) => saved = Path.Combine(dir, Path.GetFileName(name) + "." + ext);
            await command.ExecuteAsync(null);
            return saved != null && File.Exists(saved)
                ? ToolResult.Stay with { Download = new ToolFile(Path.GetFileName(saved), Convert.ToBase64String(File.ReadAllBytes(saved)), "text/csv", Base64: true) }
                : ToolResult.Stay;
        }
        finally
        {
            _state.ExportSavePath = null;
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes the kept upload with the folder made for it.</summary>
    void DropImportFile()
    {
        if (_importFile == null) return;
        try { Directory.Delete(Path.GetDirectoryName(_importFile)!, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // a folder of its own
        _importFile = null;
    }

    public void Close()
    {
        _vm.Detach();
        TaskCompletionSource<string?>? waiting;
        lock (_lock) { DropImportFile(); waiting = _text; _text = null; }
        waiting?.TrySetResult(null);   // GMP's text question left unanswered: cancelled
        if (ImportList is { } list) ImportListClosed(list, false);   // and its tick list
    }
}
