// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using CommunityToolkit.Mvvm.Input;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb.Features;

/// <summary>Extras ▸ Caliber / Projectile / Propellant database..: GMP's database window (DbWindow on DbPickerViewModel,
/// standalone) with the user database's New / Copy / Edit / Delete / Import / Export and "Use in the load", and GMP's entry
/// editor (EntryEditorWindow on EntryEditorViewModel) as a dialog stacked over it. GMP's commands run unchanged: when one
/// asks for the editor (IDialogs.EditEntryAsync) the window answers "open the entry-editor dialog over me" and the command
/// waits on that dialog's Save / Cancel; a duplicate key brings the editor back with GMP's message; GMP's yes / no questions
/// (ConfirmAsync: delete an entry or a group, a vanished entry) are a bar in the window. A caliber is edited in the Cartridge
/// Designer's DB mode, as GMP's window does; the projectile editor's ★ tail assistant and ✎ UBCS chart are GMP's own view
/// models in a third dialog.</summary>
public static class UserDbWindow
{
    public static void Map(AppState st)
    {
        // opened over a dialog that picks (the gun editor's caliber row, GMP's PickAsync) the window is GMP's picker: Choose hands
        // the entry to that dialog instead of the load
        st.Tools.Register("user-db", c => new UserDbTool(c.App, c.Session, c.Arg("table") ?? "caliber", c.Arg("theme"), c.TextScale,
            c.App.Tools.Find(c.Arg("tool") ?? "") as IPickHost));
        st.Tools.Register("entry-editor", c => new EntryEditorTool(Parent<IEntryEditorHost>(c)));
        st.Tools.Register("import-bullet-list", c => ImportBulletListTool.Open(c.App.Tools.Find(c.Arg("tool") ?? "") as UserDbTool));   // GMP 1.1.27
        st.Tools.Register("entry-tail", c => Parent<EntryEditorTool>(c).TakeTail());
        st.Tools.Register("entry-ubcs", c => Parent<EntryEditorTool>(c).TakeUbcs());
        st.Tools.Register("entry-picture", c => Parent<EntryEditorTool>(c).TakePictureSelect());
    }

    /// <summary>The dialog this one was opened over (the page passes its id as the argument "tool").</summary>
    static T Parent<T>(ToolContext c) where T : class =>
        c.App.Tools.Find(c.Arg("tool") ?? "") as T ?? throw new ToolError("The database window is closed; open it again.");

    internal static string S(string key) => Strings.Plain(key);
}

/// <summary>GMP's DbWindow: the GRT Database / User Database tabs, the search box, the sortable list (makers fold like GMP's
/// tree), the details of the selected entry, and GMP's buttons.</summary>
/// <summary>A dialog GMP's entry editor opens over (EditEntryAsync: the database window's New / Copy / Edit, the load's Add to
/// DB): hands the editor to the entry-editor dialog as it opens and takes its answer.</summary>
interface IEntryEditorHost
{
    EntryEditorViewModel TakeEditor();
    /// <summary>True = saved: GMP checks the key and either finishes or asks for the editor again; the next editor comes back,
    /// or null with the command's messages when it finished.</summary>
    Task<(EntryEditorViewModel? Next, string? Message)> AnswerAsync(bool saved);
    AppState App { get; }
    /// <summary>The dialogs GMP's editor talks through (its picture, tail and UBCS windows): the load's, or the host window's own.</summary>
    WebDialogs Dialogs { get; }
}

/// <summary>A dialog GMP opens the DB picker for (IDialogs.PickAsync: the gun editor's caliber row): Choose hands it the entry
/// (with the stored-value tick) and the picker closes, as GMP's modal DbWindow returns the item.</summary>
interface IPickHost
{
    Task<ToolResult> PickedAsync(DbItem item, bool stored);
    /// <summary>GMP's picker closes without a pick when a caliber goes to the Cartridge Designer (DbWindow.OnDesignRequested)
    /// and the designer opens over the host: the host keeps the entry for the designer's open.</summary>
    void Design((DbItem? Item, bool Chamber, bool Gordons) design);
}

/// <summary>The dialog the Cartridge Designer's DB mode was opened over: the DB window, or a pick host after GMP's picker closed.</summary>
interface IDesignHost
{
    (DbItem? Item, bool Chamber, bool Gordons) TakeDesign();
}

sealed class UserDbTool : ITool, IEntryEditorHost, IDesignHost
{
    static readonly string[] Tables = ["caliber", "projectile", "propellant"];
    static readonly string[] CaliberColumns = ["name", "org", "type", "origin", "created", "changed"];
    static readonly string[] ProjectileColumns = ["maker", "name", "caliber", "dia", "grain", "g1", "g7", "ubcs", "lot", "created", "changed"];
    static readonly string[] PropellantColumns = ["maker", "name", "lot"];

    readonly AppState _app;
    readonly WebDialogs _d;    // the load's dialog slots, or the window's own when no load is open (GMP: "needs no load")
    readonly string _table;
    readonly string? _theme;   // the page's light / dark choice for the vivacity chart's preset
    readonly double _text;     // View ▸ Size of text and toolbar.. Diagram: GMP's drawing control paints its texts at it (MeasureScaled)
    // the details picture: GMP's control fills the details column (MinHeight 200; 420 × 240 at GMP's 1100 × 620 window), so
    // the page sends its box's width and the picture is drawn at it with that aspect
    double _picW = 420;
    double PicW => _picW;
    double PicH => Math.Round(_picW * 240 / 420);
    readonly DbPickerViewModel _vm;
    readonly IPickHost? _host;   // GMP's picker mode (IsPicker): the dialog Choose answers; null = the standalone database window
    // the load's dialog slots as they were and as this window filled them: Close puts them back while they are still this
    // window's (the Gun Database window under a picker keeps its own); once closed, these forward to the ones before
    readonly Func<EntryEditorViewModel, Task<bool>>? _prevEditor, _myEditor;
    readonly Func<string, string, Task<bool>>? _prevConfirm, _myConfirm;
    readonly Func<string, string, string?>? _prevSavePath, _mySavePath;
    readonly Func<string, string, Task<string?>>? _prevText, _myText;
    readonly Func<ImportBulletListViewModel, Task<bool>>? _prevBullets, _myBullets;
    bool _closed;
    // GMP 1.1.27's tick list of a QuickLOAD bullet list (Import… on the projectiles) and the answer its command waits on
    ImportBulletListViewModel? _bulletList;
    TaskCompletionSource<bool>? _bulletAnswer;
    // Where a Shift selection starts, and the row the last click or key was on (GMP's ListBox keeps both
    // itself); a row of a list since rebuilt counts as none, then the selected row stands for it
    PickerRow? _anchor, _lead;
    bool _stored = true;                     // GMP's "use the stored case volume / projectile length?" answer for Use in the load
    // GMP's ConfirmAsync question while the page answers it, and the answer it waits on
    string? _question;
    string _questionYes = "";
    TaskCompletionSource<bool>? _confirm;
    // GMP's AskTextAsync question (the datasheet link for all listed), the text it starts with and the answer it waits on
    (string Title, string Suggested) _textAsk;
    TaskCompletionSource<string?>? _typed;
    // the GMP command running (it waits on the editor or the question) and the editor it asked for, with the answer it waits on
    Task? _run;
    TaskCompletionSource _asked = new();
    EntryEditorViewModel? _editor;
    TaskCompletionSource<bool>? _answer;
    (DbItem? Item, bool Chamber, bool Gordons)? _design;   // New / Edit on a caliber: the designer's entry (null: a new one) and its tab
    string? _exportDir;

    public UserDbTool(AppState app, LoadSession? s, string table, string? theme, double text = 1, IPickHost? host = null)
    {
        if (!Tables.Contains(table)) throw new ToolError($"No database \"{table}\".");
        _app = app;
        var (proxy, d) = s is { } ls ? (ls.DialogsProxy, ls.Dialogs) : WebDialogs.New();
        _d = d;
        _table = table;
        _theme = theme;
        _text = text;
        _host = host;
        _prevEditor = d.EntryEditor;
        _prevConfirm = d.Confirm;
        _prevSavePath = d.UserFileSavePath;
        _prevText = d.Text;
        _prevBullets = d.ImportBulletList;
        lock (app.DbGate)
            // Every picker and database window keeps its filters in the app's DbFilterPrefs (per table)
            _vm = new DbPickerViewModel(app.Db, app.User, table, proxy, s is { } su ? () => su.Workspace.Units : () => UnitSet.Metric,
                app.DbFilters)
            {
                IsStandalone = host == null,   // GMP's DbWindow: the database window, or the picker with Choose / Cancel
                DesignCaliber = table == "caliber" ? _ => { } : null,   // calibers go to the designer: DesignRequested says which
                Edit = host == null ? app.DbEdit : null,   // Extras ▸ Edit database… (GMP's OpenDb passes it; a picker never edits)
                // The vivacity chart follows the model in use (the open load's, as GMP's current tab). A store
                // change can come from a compute's worker, so it is posted and takes the window's lock.
                Kolbe = table != "propellant" ? null : new KolbeCurve(() => s?.Bnp1Mode ?? app.Bnp1Model, () => app.Bnp1,
                    post: a => Background.Run("database window's Kolbe values", () => { lock (app.DbGate) if (!_closed) a(); })),
            };
        // With Edit database on, the first tab's designer changes Gordon's own entry (DbPickerViewModel.Create's
        // OnGrtTab, private there); a picker's and the user tab's make a copy
        _vm.DesignRequested += item => _design = (item, _vm.DrawingIndex == 1, item is { User: null } && _vm.IsEditing && _vm.Tab == 0);
        d.EntryEditor = _myEditor = editor =>
        {
            if (_closed) return _prevEditor?.Invoke(editor) ?? Task.FromResult(false);
            _editor = editor;
            _answer = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _answer.Task;
        };
        d.Confirm = _myConfirm = (message, yes) =>
        {
            if (_closed) return _prevConfirm?.Invoke(message, yes) ?? Task.FromResult(false);
            _question = message;
            _questionYes = yes;
            _confirm = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _confirm.Task;
        };
        d.Text = _myText = (title, suggested) =>
        {
            if (_closed) return _prevText?.Invoke(title, suggested) ?? Task.FromResult<string?>(null);
            _textAsk = (title, suggested);
            _typed = new TaskCompletionSource<string?>();
            _asked.TrySetResult();
            return _typed.Task;
        };
        // GMP 1.1.27: a .bul file among Import…'s files shows its bullets in the "import-bullet-list" dialog over
        // this window; GMP's command waits on its Import / Cancel
        d.ImportBulletList = _myBullets = vm =>
        {
            if (_closed) return _prevBullets?.Invoke(vm) ?? Task.FromResult(false);
            _bulletList = vm;
            _bulletAnswer = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _bulletAnswer.Task;
        };
        d.UserFileSavePath = _mySavePath = (t, name) =>
        {
            if (_closed) return _prevSavePath?.Invoke(t, name);
            _exportDir = Path.Combine(Path.GetTempPath(), "gmpweb-udb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_exportDir);
            var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
            // GMP's Dialogs.UserFileName: the table's extension once, also after a name with a period.
            var file = safe.Length > 0 ? safe : t;
            return Path.Combine(_exportDir, file.EndsWith("." + t, StringComparison.OrdinalIgnoreCase) ? file : file + "." + t);
        };
    }

    static string S(string key) => UserDbWindow.S(key);

    public string Title => _vm.Title;

    public IReadOnlyCollection<string> Uploads => ["import"];
    public IReadOnlyCollection<string> MultiUploads => ["import"];
    public string? Help => "doku:db" + _table;   // GMP's Help.Topic for DbWindow
    public bool Wide => true;

    string[] Columns => _vm.IsCaliber ? CaliberColumns : _vm.IsProjectile ? ProjectileColumns : PropellantColumns;

    public IReadOnlyList<ToolRow> Rows()
    {
        lock (_app.DbGate)
        {
            var rows = new List<ToolRow>
            {
                ToolRow.Tabs("tab", [_vm.GrtTabText, S("Picker_Tab_User")], _vm.Tab),   // "(editing)" while Edit database is on
                ToolRow.Input("search", "🔍", _vm.SearchText, tip: S("Picker_Search"), tone: "tsearch", live: true),   // filters per key like GMP's OnSearchTyped
            };
            if (_vm.UserError is { } err) rows.Add(ToolRow.Note(err, "err"));
            rows.Add(ToolRow.Note(_vm.CountText, "dim"));
            if (_vm.HasColumnFilters) rows.Add(ToolRow.FilterBar("filter", ToolFilter.Of(_vm), _vm.ListedText));   // GMP's FilterBar; projectiles, propellants
            // GMP's RememberFilters tick after the filters: one for every database's filters
            if (_vm.HasRememberFilters) rows.Add(ToolRow.Check("remember", S("Db_FilterRemember"), _vm.FilterPrefs!.Remember));
            var cols = Columns;
            var list = _vm.Rows;
            var bold = list.Select((r, i) => (r, i)).Where(x => x.r.IsMaker).Select(x => x.i).ToList();
            int sel = RowIndex(_vm.SelectedRow), lead = RowIndex(_lead);
            if (lead < 0) lead = sel;
            var picked = new HashSet<PickerRow>(SelectedRows(), ReferenceEqualityComparer.Instance);
            var selected = list.Select((r, i) => (r, i)).Where(x => picked.Contains(x.r)).Select(x => x.i).ToList();
            // GMP's list: a double-click opens the entry (DbWindow.OnChoose), the right-click menu has GMP's items, the arrow keys walk
            // the rows and Enter / Space / Right / Left open or close a maker (OnListKeyDown)
            rows.Add(ToolRow.Table("rows", cols.Select(c => _vm.Headers[c]).ToList(), list.Select(r => Cells(r, cols)).ToList(), true,
                sel >= 0 ? sel : null, bold, sort: cols, action: "open", menu: ListMenu(), tree: true,
                widths: _vm.IsCaliber ? "caliber" : _vm.IsProjectile ? "projectile" : "propellant",   // GMP's DbColumnPrefs tables
                selectedRows: selected, lead: lead >= 0 ? lead : null));
            if (!_vm.IsPropellant && _host != null)   // asked at a pick (GMP's DbPickerViewModel); the database window picks nothing
                rows.Add(ToolRow.Check("stored", S(_vm.IsCaliber ? "Db_AskCaseVolume" : "Db_AskProjectileLength"), _stored));
            // GMP's DbWindow: the list column 3* beside the details column 2* (.tgroup.cdb), the picture at the column's width
            var panels = new List<ToolRow> { ToolRow.Panel(rows, "g:db"), ToolRow.Panel(Details().ToList(), "g:db") };
            // GMP's DbEditBanner: the main window's red bar over the tabs while this window can change Gordon's side
            if (_vm.IsEditing) panels.Insert(0, ToolRow.Note(S("DbEdit_Banner"), "dbedit"));
            // GMP's GordonsButtons row under the list and details while Edit database is on
            if (_vm.IsEditing) panels.Add(ToolRow.ButtonRow(GordonsActions()));
            return panels;
        }
    }

    /// <summary>A row's place in the list as it is now; -1 for none, or for a row of a list since rebuilt.</summary>
    int RowIndex(PickerRow? row)
    {
        if (row != null)
            for (int i = 0; i < _vm.Rows.Count; i++)
                if (ReferenceEquals(_vm.Rows[i], row)) return i;
        return -1;
    }

    /// <summary>The rows selected in the list: GMP's several, the one, or none.</summary>
    IReadOnlyList<PickerRow> SelectedRows() => _vm.IsMulti ? _vm.SelectedRows : _vm.SelectedRow is { } one ? [one] : [];

    /// <summary>GMP's list selection (DbWindow's ListBox with SelectionMode="Multiple"): "select" this row
    /// alone, "add" it to the selected ones or take it out (Ctrl / Cmd+click), "range" every row from the last single pick to it
    /// (Shift+click, Shift+Up / Down), "all" (Ctrl / Cmd+A). The details stay on the row they show while it is still selected,
    /// else they go to the topmost selected one.</summary>
    void Select(PickerRow row, string how = "select")
    {
        var shown = _vm.SelectedRow;
        IReadOnlyList<PickerRow> rows;
        switch (how)
        {
            case "add":
                var was = SelectedRows();
                rows = was.Any(r => ReferenceEquals(r, row)) ? was.Where(r => !ReferenceEquals(r, row)).ToList() : [.. was, row];
                _anchor = _lead = row;
                break;
            case "range":
                if (RowIndex(_anchor) < 0) _anchor = RowIndex(shown) >= 0 ? shown : row;
                int from = RowIndex(_anchor), to = RowIndex(row);
                rows = _vm.Rows.Skip(Math.Min(from, to)).Take(Math.Abs(from - to) + 1).ToList();
                _lead = row;
                break;
            case "all":
                rows = _vm.Rows;
                break;
            default:
                rows = [row];
                _anchor = _lead = row;
                break;
        }
        _vm.SelectedRows = rows;
        _vm.SelectedRow = rows.Any(r => ReferenceEquals(r, shown)) ? shown : rows.MinBy(RowIndex);
    }

    /// <summary>One list row's cells: a maker / caliber group row GMP's ▸ / ▾ glyph and "Maker (n)" indented by its level
    /// in the first column, an entry its values under the table's columns.</summary>
    static IReadOnlyList<string> Cells(PickerRow r, string[] cols)
    {
        var cells = new string[cols.Length];
        Array.Fill(cells, "");
        if (r.IsMaker)
        {
            cells[0] = new string(' ', r.Level * 3) + r.Glyph + " " + r.MakerText;
            return cells;
        }
        var i = r.Item!;
        for (int c = 0; c < cols.Length; c++)
            cells[c] = cols[c] switch
            {
                "maker" => new string(' ', r.Level * 3) + i.Maker,
                "name" => i.Info?.Label ?? i.Name,
                "caliber" => i.Caliber,
                "dia" => i.Bullet?.DiameterText ?? "",
                "grain" => i.Bullet?.GrainText ?? "",
                "g1" => i.Bullet?.G1Text ?? "",
                "g7" => i.Bullet?.G7Text ?? "",
                "ubcs" => i.Bullet?.Ubcs ?? "",
                "lot" => i.LotId,
                "created" => i.Bullet?.Created ?? i.Info?.Date ?? "",
                "changed" => i.Bullet?.Changed ?? i.Info?.Changed ?? "",
                "org" => i.Info?.Org ?? "",
                "type" => i.Info?.Type ?? "",
                "origin" => i.Info?.Origin ?? "",
                _ => "",
            };
        return cells;
    }

    /// <summary>GMP's details pane beside the list: a caliber's Cartridge / Chamber tabs over GRT's drawing (a click on a
    /// dimension selects its value row, the selected one is framed), a propellant's Vivacity / Picture / Detail Picture tabs over
    /// the chart or the photo, the entry's values as GRT's input fields with their units, the description.</summary>
    IEnumerable<ToolRow> Details()
    {
        if (_vm.Selected == null || _vm.Details == null) yield break;
        if (_vm.IsCaliber)
        {
            yield return ToolRow.Tabs("detail", [S("Cd_TabCartridge"), S("Cd_TabChamber")], _vm.DrawingIndex);
            if (_vm.Drawing is { } drawing)
                yield return ToolRow.Svg("<div class=\"tpic\">" + Drawing.DetailSvg(drawing, _vm.DrawingKind, PicW, PicH, _vm.Units, _vm.SelectedColumn, _text) + "</div>", "drawing", fit: "picsize");
        }
        if (_vm.IsPropellant && _vm.Details.Photos is { } photos)
        {
            yield return ToolRow.Tabs("ptab", [S("Db_TabVivacity"), S("Db_TabPicture"), S("Db_TabDetailPicture")], _vm.PropellantTab);
            yield return _vm.ShowsChart ? ToolRow.Svg("<div class=\"tpic\">" + Vivacity() + "</div>", fit: "picsize") : Picture(photos.Shown, ShowName(photos));
        }
        // GMP's DetailList: a click selects the row (SelectedDetail) and the drawing frames its dimension; a muted row (a flatbase
        // bullet's tail sizes) is greyed
        var rows = _vm.DetailRows.Select((d, i) => d.IsGroup ? ToolRow.Heading(d.Label)
            : ToolRow.Info(d.Label, d.Value, tone: (d == _vm.SelectedDetail, d.IsMuted) switch
            {
                (true, true) => "sel dim", (true, false) => "sel", (false, true) => "dim", _ => null,
            }, key: "drow:" + i)).ToList();
        foreach (var r in rows) yield return r;   // GMP's DetailList: one label | value row per line down the column
        if (_vm.Description.Length > 0) yield return ToolRow.Note(_vm.Description, "dim");
    }

    /// <summary>GMP's vivacity chart of the selected propellant (PropellantChartView on the entry's document) in the active
    /// preset's colours. While Kolbe's model is in use it is Kolbe's curve with the powder's Kolbe Ba, and a powder without
    /// one has GMP's note over the empty chart.</summary>
    string Vivacity()
    {
        var doc = _vm.Details!.Document;
        var kolbe = _vm.ChartPowder;
        Func<string, string?> column = n => doc.Get("propellant", n);
        if (kolbe != null) column = PropellantChart.Bnp1Column(column, kolbe.ChartBa);
        var texts = new ChartTexts(S("PropChart_AxisZ"), S(kolbe != null ? "PropChart_Bnp1Model" : "PropChart_Model"), S("PropChart_TempDeviation"));
        var p = PropellantChart.Layout(column, PicW, PicH, CartridgeDrawing.EstimateText, texts, null, kolbe != null ? Bnp1Model.FormFunction : null);
        var note = _vm.ShowsNoKolbeBa ? "<div class=\"tpicnote\">" + System.Net.WebUtility.HtmlEncode(S("Bnp1_NoEntryYet")) + "</div>" : "";
        return ResultsPane.Svg(p, PicW, PicH, _app.Colours(_theme)) + note;
    }

    /// <summary>A propellant's JPEG as an image row (GMP's PropellantPhotosViewModel.Shown: a photo from Gordon's database
    /// carries GMP's mark and the steel rule's inch numbers, RulerScale); a dim dash without one. With
    /// <paramref name="show"/> (a file name) a click opens these bytes in a new tab under that name, as GMP's ShowCommand
    /// (the image's Tapped) opens them in the system viewer; the page does it, so the server's viewer is never run.</summary>
    internal static ToolRow Picture(byte[]? data, string? show = null) => data is { Length: > 0 }
        ? ToolRow.Svg($"<img class=\"tphoto{(show != null ? " tshow" : "")}\" alt=\"\"{(show != null ? $" data-show=\"{System.Net.WebUtility.HtmlEncode(show)}\"" : "")} src=\"data:image/jpeg;base64,{Convert.ToBase64String(data)}\">")
        : ToolRow.Note("–", "dim");

    // GMP's ShowCommand names the opened file by its private Name() (the nested picture's own name, else the propellant's
    // maker and name and S or D): read here, as Translate.cs reads its _loaded. Should GMP rename it, the tab's file is
    // named by the picture's tag.
    static readonly System.Reflection.MethodInfo? PhotoName = typeof(PropellantPhotosViewModel).GetMethod("Name",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, Type.EmptyTypes);

    /// <summary>The name GMP's Show opens the current tab's picture under; null while its ShowCommand can't run (no picture).</summary>
    internal static string? ShowName(PropellantPhotosViewModel photos) => !photos.ShowCommand.CanExecute(null) ? null
        : PhotoName?.Invoke(photos, null) as string ?? photos.Tag + ".jpg";

    /// <summary>GMP's list ContextMenu: New / Copy / Edit (or Edit in the Cartridge Designer) / Delete / Export selected.</summary>
    IReadOnlyList<ToolAction> ListMenu() =>
    [
        new("new", S("Picker_New"), Enabled: _vm.NewCommand.CanExecute(null)),
        new("copy", S("Picker_Copy"), Enabled: _vm.CopyCommand.CanExecute(null)),
        EditAction(),
        new("delete", S("Picker_Delete"), Enabled: _vm.DeleteCommand.CanExecute(null)),
        new("exportsel", S("Picker_ExportSelected"), Enabled: _vm.ExportSelectedCommand.CanExecute(null)),
        // The Gordon's side items after a separator while Edit database is on (DbWindow's ContextMenu)
        .. (_vm.IsEditing ? [ToolAction.Separator, .. GordonsActions(menu: true)] : Array.Empty<ToolAction>()),
        .. (_vm.IsCaliber ? [ToolAction.Separator, .. ListedActions()] : Array.Empty<ToolAction>()),
    ];

    /// <summary>GMP's two commands on every caliber listed (after the search and the filters): Set datasheet link for
    /// all listed… and Remove (SAAMI) from all listed names…; GMP asks before each.</summary>
    IReadOnlyList<ToolAction> ListedActions() =>
    [
        new("setlink", S("Db_SetLink"), Enabled: _vm.SetLinkCommand.CanExecute(null)),
        new("rmsuffix", S("Db_RemoveSuffix"), Enabled: _vm.RemoveSuffixCommand.CanExecute(null)),
    ];

    /// <summary>GMP's Move to / Copy to Gordon's side, Edit Gordon's entry, Delete from Gordon's side, enabled as
    /// GMP's commands are; GMP's Undo last change on Gordon's side (any table, GMP asks first) last. The
    /// menu also has GMP's Move all listed to Gordon's side…, which GMP's button row lacks.</summary>
    IReadOnlyList<ToolAction> GordonsActions(bool menu = false) =>
    [
        new("g-move", S("DbEdit_Move"), Enabled: _vm.MoveToGordonsCommand.CanExecute(null)),
        .. (menu ? [MoveListedAction()] : Array.Empty<ToolAction>()),
        new("g-copy", S("DbEdit_Copy"), Enabled: _vm.CopyToGordonsCommand.CanExecute(null)),
        new("g-edit", S("DbEdit_Edit"), Enabled: _vm.EditGordonsCommand.CanExecute(null)),
        new("g-delete", S("DbEdit_Delete"), Enabled: _vm.DeleteGordonsCommand.CanExecute(null)),
        new("g-undo", S("DbEdit_Undo"), Enabled: _vm.UndoGordonsCommand.CanExecute(null)),
    ];

    ToolAction MoveListedAction() => new("g-movelisted", S("DbEdit_MoveListed"), Enabled: _vm.MoveListedToGordonsCommand.CanExecute(null));

    ToolAction EditAction() => _vm.HasEdit
        ? new("edit", S("Picker_Edit"), Enabled: _vm.EditCommand.CanExecute(null), Key: "Ctrl+Shift+E")
        : new("edit", S("Picker_EditInDesigner"), Enabled: _vm.CanDesign);

    public IReadOnlyList<ToolAction> Actions() =>
        [
            new("new", S("Picker_New"), Enabled: _vm.NewCommand.CanExecute(null), Key: "Ctrl+N"),
            new("copy", S("Picker_Copy"), Enabled: _vm.CopyCommand.CanExecute(null), Key: "Ctrl+Shift+N"),
            EditAction(),
            new("delete", S("Picker_Delete"), Enabled: _vm.DeleteCommand.CanExecute(null)),
            // In DbWindow's File menu (this footer) while Edit database is on, not in its button row
            .. (_vm.IsEditing ? [MoveListedAction()] : Array.Empty<ToolAction>()),
            .. (_vm.IsCaliber ? ListedActions() : []),   // before Import in GMP's File menu
            // GMP 1.1.27: the projectiles' Import… also takes QuickLOAD bullet lists (Dialogs.UserFilesOrBulletLists),
            // 1.1.29 the calibers' QuickLOAD caliber lists (UserFilesOrCaliberLists)
            new("import", S("Picker_Import"), Enabled: _vm.ImportCommand.CanExecute(null),
                Upload: ".xml,." + _table + (_vm.IsProjectile ? ",.bul" : _vm.IsCaliber ? ",.vol" : ""),
                Key: "Ctrl+I", Multiple: true),
            new("exportall", S("Picker_ExportAll"), Enabled: _vm.ExportAllCommand.CanExecute(null)),
            new("exportsel", S("Picker_ExportSelected"), Enabled: _vm.ExportSelectedCommand.CanExecute(null), Key: "Ctrl+E"),
            // Export all of Gordon's side… after Export selected in DbWindow's File menu, shown while Edit database is on
            .. (_vm.IsEditing ? [new ToolAction("g-exportall", S("DbEdit_ExportAll"), Enabled: _vm.ExportGordonsCommand.CanExecute(null))] : Array.Empty<ToolAction>()),
            new("close", S(_host == null ? "GunDb_Close" : "Cancel")),   // GMP's CloseButton / the picker's CancelButton
            .. (_host == null ? [] : new ToolAction[] { new("choose", S("Picker_Choose"), true, _vm.CanChoose, Default: true) }),
        ];

    public void Set(string key, ToolInput input)
    {
        lock (_app.DbGate)
            switch (key)
            {
                case "tab": if (input.Choice is { } t) _vm.Tab = t; break;
                case "search": _vm.SearchText = input.Text ?? ""; break;
                case "remember": if (input.Checked is { } keep && _vm.FilterPrefs is { } fp) fp.Remember = keep; break;
                case "filter":   // a tick in a column filter: one group's, or All without a group
                    if (input.Choice is { } fi && fi >= 0 && fi < _vm.ColumnFilters.Count && input.Checked is { } tick)
                    {
                        var filter = _vm.ColumnFilters[fi];
                        if (input.Text is not { } group) filter.All = tick;
                        else if (filter.Choices.FirstOrDefault(c => c.Key == group) is { } choice) choice.IsOn = tick;
                    }
                    break;
                case "rows":
                    if (input.Text is "select" or "add" or "range" or "all" or "toggle" or "open" or "close" && input.Choice is { } k && k >= 0 && k < _vm.Rows.Count)
                    {   // the list's keys: the arrows select a row, a maker too, without opening it (GMP's ListBox selection);
                        // on a maker Enter / Space toggle it, Right opens it, Left closes it (DbWindow.OnListKeyDown)
                        var row = _vm.Rows[k];
                        if (input.Text is "select" or "add" or "range" or "all") Select(row, input.Text);
                        else if (row.IsMaker && (input.Text == "toggle" || row.IsExpanded != (input.Text == "open"))) _vm.Toggle(row);
                    }
                    else if (input.Text is { } col) _vm.SortCommand.Execute(col);   // a header click
                    else if (input.Choice is { } i && i >= 0 && i < _vm.Rows.Count)
                    {
                        var row = _vm.Rows[i];
                        if (row.IsMaker) _vm.Toggle(row);
                        else Select(row);
                    }
                    break;
                case "detail": if (input.Choice is { } d) _vm.DrawingIndex = d; break;
                case "drawing": if (input.Text is { } dim) _vm.SelectColumn(dim); break;   // GMP's DimensionClicked
                case var dk when dk.StartsWith("drow:"):   // GMP's DetailList selection
                    if (int.TryParse(dk[5..], out var di) && di >= 0 && di < _vm.DetailRows.Count) _vm.SelectedDetail = _vm.DetailRows[di];
                    break;
                case "ptab": if (input.Choice is { } p) _vm.PropellantTab = p; break;
                case "stored": if (input.Checked is { } on) _stored = on; break;
                case "picsize":   // the page's box width for the details picture (GMP's control fills its column)
                    if (double.TryParse(input.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pw)) _picW = Math.Clamp(Math.Round(pw), 240, 1600);
                    break;
            }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        // while GMP's command waits on the editor or on its question, only the question's answers go on
        if (_run != null && (_confirm == null || action is not ("q-yes" or "q-no")) && (_typed == null || action is not ("text-yes" or "text-no"))) throw new ToolError("Finish the entry editor first.");
        switch (action)
        {
            case "choose":   // GMP's Choose: only the picker has it (DbWindow's ApplyButton), the entry goes to the dialog that asked
                if (_vm is not { CanChoose: true, Selected: { } item } || _host == null) return ToolResult.Stay;
                return await _host.PickedAsync(item, _stored);
            case "new": return await RunAsync(() => _vm.NewCommand.ExecuteAsync(null));
            case "copy": return await RunAsync(() => _vm.CopyCommand.ExecuteAsync(null));
            case "edit":
                if (_vm.HasEdit) return await RunAsync(() => _vm.EditCommand.ExecuteAsync(null));
                return await RunAsync(() => { _vm.DesignCommand.Execute(null); return Task.CompletedTask; });
            case "open":   // a double-click on a row: GMP's DbWindow.OnChoose = DbPickerViewModel.Open (Edit, else the designer; a maker: nothing)
            {
                if (int.TryParse(data, out var i) && i >= 0 && i < _vm.Rows.Count && !_vm.Rows[i].IsMaker)
                    lock (_app.DbGate) Select(_vm.Rows[i]);
                if (_vm.EditCommand.CanExecute(null)) return await RunAsync(() => _vm.EditCommand.ExecuteAsync(null));
                if (_vm.CanDesign) return await RunAsync(() => { _vm.DesignCommand.Execute(null); return Task.CompletedTask; });
                return ToolResult.Stay;
            }
            case "delete": return await RunAsync(() => _vm.DeleteCommand.ExecuteAsync(null));   // GMP asks first (ConfirmAsync)
            // Gordon's side (Edit database on); Edit opens the entry editor, Delete asks GMP's question, as the user's
            case "g-move": return await RunAsync(() => _vm.MoveToGordonsCommand.ExecuteAsync(null));
            case "g-movelisted": return await RunAsync(() => _vm.MoveListedToGordonsCommand.ExecuteAsync(null));   // GMP asks first, with the counts
            case "g-copy": return await RunAsync(() => _vm.CopyToGordonsCommand.ExecuteAsync(null));
            case "g-edit": return await RunAsync(() => _vm.EditGordonsCommand.ExecuteAsync(null));
            case "g-delete": return await RunAsync(() => _vm.DeleteGordonsCommand.ExecuteAsync(null));
            case "g-undo": return await RunAsync(() => _vm.UndoGordonsCommand.ExecuteAsync(null));   // GMP's DbEdit_UndoAsk question first
            case "q-yes":
            case "q-no":
                return await AnswerConfirmAsync(action == "q-yes");
            // On every caliber listed; the link is asked for first, then GMP's question
            case "setlink": return await RunAsync(() => _vm.SetLinkCommand.ExecuteAsync(null));
            case "rmsuffix": return await RunAsync(() => _vm.RemoveSuffixCommand.ExecuteAsync(null));
            case "text-yes":
            case "text-no":
                return await AnswerTextAsync(action == "text-yes" ? data ?? "" : null);
            case "import":
                if (data == null) throw new ToolError("Choose a file.");
                _d.NextUserFilePaths = data.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return await RunAsync(() => _vm.ImportCommand.ExecuteAsync(null));
            case "exportall":
            case "exportsel":
            case "g-exportall":   // GMP's ExportGordonsCommand: every entry of Gordon's side to a user file (a download here)
            {
                var r = await RunAsync(() => action switch
                {
                    "exportall" => _vm.ExportAllCommand.ExecuteAsync(null),
                    "exportsel" => _vm.ExportSelectedCommand.ExecuteAsync(null),
                    _ => _vm.ExportGordonsCommand.ExecuteAsync(null),
                });
                if (_exportDir == null) return r;
                try
                {
                    var file = Directory.EnumerateFiles(_exportDir).FirstOrDefault();
                    return file == null ? r : r with { Download = new ToolFile(Path.GetFileName(file), File.ReadAllText(file), "application/xml") };
                }
                finally { DropExport(); }
            }
            default: return ToolResult.Cancel;
        }
    }

    void DropExport()
    {
        if (_exportDir == null) return;
        try { Directory.Delete(_exportDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _exportDir = null;
    }

    /// <summary>Runs a GMP command: when it asks for the entry editor the answer opens the entry-editor dialog over this
    /// one, a question shows as the bar, a caliber's design request opens the Cartridge Designer; otherwise its messages
    /// come back with the list re-read.</summary>
    async Task<ToolResult> RunAsync(Func<Task> command)
    {
        _asked = new TaskCompletionSource();
        _design = null;
        Task run;
        lock (_app.DbGate) run = command();
        _run = run;
        return await WaitAsync();
    }

    async Task<ToolResult> WaitAsync()
    {
        await Task.WhenAny(_run!, _asked.Task);
        if (_editor != null) return new ToolResult(Open: "entry-editor");
        // GMP 1.1.27's tick list of a .bul (1.1.29: or .vol) file. GMP 1.1.29 shows its note on checking imported values
        // (QlImport_Title) before the first list, so what GMP said so far comes with the list (the page shows it first)
        if (_bulletList != null) return Extras.WithNotices(_d, new ToolResult(Open: "import-bullet-list"));
        if (_confirm != null) return ToolResult.Stay with { Ask = ToolAsk.Confirm(_question!, _questionYes, "q-yes", "q-no") };   // GMP's PromptWindow
        if (_typed != null)   // GMP's AskTextAsync, as the Kolbe list's (Bnp1Powders)
            return ToolResult.Stay with { Ask = new ToolAsk(_textAsk.Title, "", [new("text-yes", Strings.Plain("Ok")), new("text-no", Strings.Plain("Cancel"))], Input: _textAsk.Suggested) };
        var r = Finished();
        if (_design == null) return r;
        if (_host == null) return r with { Open = "designer" };
        // GMP's modal picker closes without a pick and the designer opens over the window that asked (DbWindow.OnDesignRequested)
        _host.Design(_design.Value);
        _design = null;
        return ToolResult.Cancel with { Message = r.Message };
    }

    ToolResult Finished()
    {
        var run = _run!;
        _run = null;
        if (run.IsFaulted) throw new ToolError(run.Exception!.InnerException?.Message ?? run.Exception.Message);
        return Extras.WithNotices(_d, ToolResult.Stay);
    }

    /// <summary>The question bar's answer: GMP's command goes on (it may finish, or ask for the editor).</summary>
    async Task<ToolResult> AnswerConfirmAsync(bool yes)
    {
        if (_confirm is not { } confirm) return ToolResult.Stay;
        _confirm = null;
        _question = null;
        _asked = new TaskCompletionSource();
        lock (_app.DbGate) confirm.TrySetResult(yes);
        return await WaitAsync();
    }

    /// <summary>The typed text (null: Cancel): GMP's command goes on, under the database's lock as after a question.</summary>
    async Task<ToolResult> AnswerTextAsync(string? text)
    {
        if (_typed is not { } typed) return ToolResult.Stay;
        _typed = null;
        _asked = new TaskCompletionSource();
        lock (_app.DbGate) typed.TrySetResult(text);
        return await WaitAsync();
    }

    /// <summary>The bullet list GMP asked to show, taken by the import-bullet-list dialog as it opens.</summary>
    public bool HasBulletList => _bulletList != null;
    public ImportBulletListViewModel TakeBulletList() => _bulletList ?? throw new ToolError("GMP asked for no bullet list.");

    /// <summary>The import-bullet-list dialog's answer (true = Import): GMP's command adds the ticked bullets and goes on with
    /// the next .bul file, whose list comes back, or finishes (null, with its messages). Cancel ends the import.</summary>
    public async Task<(ImportBulletListViewModel? Next, string? Message)> AnswerBulletListAsync(bool import)
    {
        if (_bulletAnswer is not { } answer) return (null, null);
        _bulletList = null;
        _bulletAnswer = null;
        _asked = new TaskCompletionSource();
        var run = _run!;
        lock (_app.DbGate) answer.TrySetResult(import);
        await Task.WhenAny(run, _asked.Task);
        if (_bulletList != null)
        {
            var taken = _d.TakeNotices();
            return (_bulletList, taken.Count > 0 ? string.Join("\n", taken) : null);
        }
        return (null, Finished().Message);
    }

    /// <summary>The editor GMP asked for, taken by the entry-editor dialog as it opens.</summary>
    public EntryEditorViewModel TakeEditor() => _editor ?? throw new ToolError("GMP asked for no entry editor.");
    public AppState App => _app;
    public WebDialogs Dialogs => _d;

    /// <summary>The caliber GMP's New / Edit sent to the designer (null: a new one), whether the Chamber tab was showing and
    /// whether Save changes the entry on Gordon's side; taken by the designer dialog as it opens.</summary>
    public (DbItem? Item, bool Chamber, bool Gordons) TakeDesign()
    {
        var d = _design ?? throw new ToolError("Press New or Change in the Cartridge Designer.. first.");
        _design = null;
        return d;
    }

    /// <summary>The entry-editor dialog's answer. True = saved: GMP checks the key and either finishes or asks for the editor
    /// again (the same entry, "duplicate" as the message); the next editor comes back, or null with the command's messages
    /// when it finished (or asked a question, which the window shows).</summary>
    public async Task<(EntryEditorViewModel? Next, string? Message)> AnswerAsync(bool saved)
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
            var taken = _d.TakeNotices();
            var message = taken.Count > 0 ? string.Join("\n", taken) : null;
            return (_editor, message);
        }
        if (_confirm != null) return (null, null);
        var r = Finished();
        return (null, r.Message);
    }

    public void Close()
    {
        lock (_app.DbGate)
        {
            if (_answer is { } a) { _editor = null; _answer = null; a.TrySetResult(false); }
            if (_confirm is { } c) { _confirm = null; _question = null; c.TrySetResult(false); }
            if (_typed is { } x) { _typed = null; x.TrySetResult(null); }
            if (_bulletAnswer is { } b) { _bulletList = null; _bulletAnswer = null; b.TrySetResult(false); }
        }
        _closed = true;
        if (ReferenceEquals(_d.ImportBulletList, _myBullets)) _d.ImportBulletList = _prevBullets;
        if (ReferenceEquals(_d.EntryEditor, _myEditor)) _d.EntryEditor = _prevEditor;
        if (ReferenceEquals(_d.Confirm, _myConfirm)) _d.Confirm = _prevConfirm;
        if (ReferenceEquals(_d.UserFileSavePath, _mySavePath)) _d.UserFileSavePath = _prevSavePath;
        if (ReferenceEquals(_d.Text, _myText)) _d.Text = _prevText;
        _vm.Detach();
        DropExport();
    }
}

/// <summary>GMP's EntryEditorWindow: the entry's values as GRT's input fields (a projectile's tail ★ and UBCS ✎ open GMP's
/// assistants), a propellant's Picture / Detail Picture with Set picture.. / Delete picture, the notes, Save / Cancel.</summary>
sealed class EntryEditorTool : ITool
{
    const string PictureTypes = ".jpg,.jpeg,.png,.gif,.bmp,.webp,.tif,.tiff";
    readonly WebDialogs _dialogs;
    readonly IEntryEditorHost _parent;
    EntryEditorViewModel _vm;
    bool _answered;
    TailViewModel? _tail;
    UbcsViewModel? _ubcs;
    TaskCompletionSource<bool>? _ubcsAnswer;
    Task? _ubcsRun;
    PictureSelectViewModel? _picture;
    TaskCompletionSource<string?>? _pictureAnswer;
    Task? _pictureRun;

    public EntryEditorTool(IEntryEditorHost parent)
    {
        _dialogs = parent.Dialogs;
        _parent = parent;
        _vm = parent.TakeEditor();
    }

    static string S(string key) => UserDbWindow.S(key);

    public string Title => _vm.Title;

    public IReadOnlyCollection<string> Uploads => ["photo-set"];
    public string? Help => "doku:inputfields-" + _vm.Table;   // GMP's Help.Topic for EntryEditorWindow
    public bool Wide => _vm.HasPhotos || _vm.HasNotes;

    public IReadOnlyList<ToolRow> Rows()
    {
        var fields = _vm.Fields.Select(Row).ToList();
        var right = new List<ToolRow>();
        if (_vm.Photos is { } photos)
        {
            right.Add(ToolRow.Tabs("photo", [S("Db_TabPicture"), S("Db_TabDetailPicture")], photos.Index));
            right.Add(UserDbTool.Picture(photos.Shown, UserDbTool.ShowName(photos)));   // GMP's shown picture: a photo of Gordon's with the mark and ruler numbers; a click shows it
            if (photos.DeleteCommand.CanExecute(null)) right.Add(ToolRow.Button(S("Photo_Delete"), "photo-delete"));
        }
        if (_vm.HasNotes) right.Add(ToolRow.TextArea("notes", S("GunDb_Description"), _vm.Notes));
        var rows = new List<ToolRow>();
        if (right.Count == 0) rows.AddRange(fields);
        else
        {
            rows.Add(ToolRow.Panel(fields, "g:2"));
            rows.Add(ToolRow.Panel(right, "g:2"));
        }
        if (_vm.SaveTip is { } tip) rows.Add(ToolRow.Note(tip, "warn"));
        return rows;
    }

    static ToolRow Row(FieldViewModel f) => f switch
    {
        { IsFlag: true } => ToolRow.Check(Key(f), f.Label, f.IsChecked, readOnly: f.IsMuted || f.IsLocked),
        { Choices: not null } => ToolRow.Select(Key(f), f.Label, f.Choices, f.ChoiceIndex, readOnly: f.IsMuted || f.IsLocked,
            action: f.HasAssist ? "assist:" + Key(f) : null),
        _ => ToolRow.Input(Key(f), f.Label, f.Text, f.UnitText, f.IsInvalid ? "Check this value." : null, f.Tip, readOnly: f.IsMuted || f.IsLocked,
            action: f.HasAssist ? "assist:" + Key(f) : null, edit: f.HasEdit ? "assist:" + Key(f) : null,
            info: f.HasInfoWindow ? "info:" + Key(f) : null),   // GMP's PropertyGrid: ★ assistant, ✎ editor, ◇ info window
    };

    static string Key(FieldViewModel f) => $"{f.Def.Section}.{f.Def.Name}";

    FieldViewModel? Field(string key) => _vm.Fields.FirstOrDefault(f => Key(f) == key);

    public IReadOnlyList<ToolAction> Actions()
    {
        var actions = new List<ToolAction>();
        if (_vm.HasPhotos)
        {
            actions.Add(new("photo-set", S("Photo_Set"), Upload: PictureTypes));
            actions.Add(new("photo-select", S("Photo_SelectButton")));
        }
        actions.Add(new("save", S("Editor_Save"), true, _vm.CanSave, Default: true));
        actions.Add(new("cancel", S("Cancel")));
        return actions;
    }

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "notes": _vm.Notes = input.Text ?? ""; break;
            case "photo": if (_vm.Photos is { } p && input.Choice is { } i) p.Index = i; break;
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
            case "save":
            case "cancel":
            {
                if (action == "save" && !_vm.CanSave) throw new ToolError(S("Editor_FixFields"));
                _answered = true;
                var (next, message) = await _parent.AnswerAsync(action == "save");
                if (next == null) return ToolResult.Cancel with { Message = message };
                _vm = next;   // the key is taken: GMP's editor again, with the edits
                _answered = false;
                return ToolResult.Stay with { Message = message };
            }
            case "photo-set":   // GMP's Set picture..: the upload stands in for its file dialog
                if (data == null) throw new ToolError("Choose a picture.");
                if (_vm.Photos is not { } photos) return ToolResult.Stay;
                _dialogs.NextPicturePath = data;
                try { await photos.SetCommand.ExecuteAsync(null); }
                finally { _dialogs.NextPicturePath = null; }
                return Extras.WithNotices(_dialogs, ToolResult.Stay);
            case "photo-delete":
                _vm.Photos?.DeleteCommand.Execute(null);
                return ToolResult.Stay;
            case "photo-select":   // GMP's Select picture..: its command waits on the entry-picture dialog's answer
                if (_vm.Photos is not { } ph) return ToolResult.Stay;
                _dialogs.SelectPicture = vm => { _picture = vm; _pictureAnswer = new TaskCompletionSource<string?>(); return _pictureAnswer.Task; };
                try { _pictureRun = ph.SelectCommand.ExecuteAsync(null); }
                finally { _dialogs.SelectPicture = null; }
                return _picture == null ? ToolResult.Stay : new ToolResult(Open: "entry-picture");
            default:
                // GMP's ◇ on Construction / Material: EntryEditorViewModel wires ShowInfoMaterialAsync(new InfoMaterialViewModel()) = the page's info-material window
                if (action.StartsWith("info:")) return Field(action[5..]) is { HasInfoWindow: true } ? new ToolResult(Open: "info-material") : ToolResult.Stay;
                if (!action.StartsWith("assist:") || Field(action[7..]) is not { } f) return ToolResult.Stay;
                if (f.HasAssist)   // GMP's ShowTailAsync: the entry-tail dialog over this one
                {
                    _dialogs.Tail = vm => { _tail = vm; return Task.CompletedTask; };
                    try { await ((IAsyncRelayCommand)f.Assist!).ExecuteAsync(null); }
                    finally { _dialogs.Tail = null; }
                    return _tail == null ? ToolResult.Stay : new ToolResult(Open: "entry-tail");
                }
                if (f.HasEdit)     // GMP's UBCS command: it waits on the entry-ubcs dialog's answer
                {
                    _dialogs.Ubcs = vm => { _ubcs = vm; _ubcsAnswer = new TaskCompletionSource<bool>(); return _ubcsAnswer.Task; };
                    try { _ubcsRun = ((IAsyncRelayCommand)f.Edit!).ExecuteAsync(null); }
                    finally { _dialogs.Ubcs = null; }
                    return _ubcs == null ? ToolResult.Stay : new ToolResult(Open: "entry-ubcs");
                }
                return ToolResult.Stay;
        }
    }

    public TailTool TakeTail()
    {
        var vm = _tail ?? throw new ToolError("Press the tail type's ★ first.");
        _tail = null;
        return new TailTool(vm, _vm.Fields.FirstOrDefault(f => f.Def.Name == "gTailType")?.Label ?? "");
    }

    public UbcsTool TakeUbcs()
    {
        var vm = _ubcs ?? throw new ToolError("Press the UBCS ✎ first.");
        var answer = _ubcsAnswer!;
        var run = _ubcsRun;
        _ubcs = null;
        _ubcsAnswer = null;
        _ubcsRun = null;
        return new UbcsTool(vm, async ok =>
        {
            answer.TrySetResult(ok);
            if (run != null) await run;
        });
    }

    public PictureSelectTool TakePictureSelect()
    {
        var vm = _picture ?? throw new ToolError("Press Select picture.. first.");
        var answer = _pictureAnswer!;
        var run = _pictureRun;
        _picture = null;
        _pictureAnswer = null;
        _pictureRun = null;
        return new PictureSelectTool(vm, _parent.App, async uuid =>
        {
            answer.TrySetResult(uuid);
            if (run != null) await run;   // GMP writes the picture into the entry; the editor is re-read when this dialog closes
        });
    }

    /// <summary>Closed by ✕ or Escape: GMP's editor cancelled. Nobody waits on the answer, so a failure of GMP's command
    /// after it goes into the host's notices and shows with the host's next answer.</summary>
    public void Close()
    {
        if (_answered) return;
        _answered = true;
        _parent.AnswerAsync(false).ContinueWith(t =>
        {
            _parent.Dialogs.Notice(t.Exception!.InnerException?.Message ?? t.Exception.Message);
        }, TaskContinuationOptions.OnlyOnFaulted);
    }
}

/// <summary>GMP's PictureSelectWindow (Select picture.. in the propellant editor): GRT's pictures by name with the filter
/// box over the list, the selected one shown beside it with GMP's watermark; Select (or a double-click) answers the uuid,
/// Cancel / ✕ / Escape answers null.</summary>
sealed class PictureSelectTool(PictureSelectViewModel vm, AppState app, Func<string?, Task> answer) : ITool
{
    bool _answered;

    static string S(string key) => UserDbWindow.S(key);

    public string Title => S("Photo_SelectTitle");
    public bool Wide => true;

    public IReadOnlyList<ToolRow> Rows()
    {
        var items = vm.Items;
        var selected = vm.Selected == null ? -1 : items.ToList().FindIndex(i => i.Uuid == vm.Selected.Uuid);
        var left = new List<ToolRow>
        {
            ToolRow.Input("filter", S("Photo_Filter"), vm.Filter, live: true),   // GMP's TextBox binding filters per key
            ToolRow.Table("list", null, items.Select(i => (IReadOnlyList<string>)[i.Name]).ToList(), pick: true,
                selected: selected < 0 ? null : selected, action: "select"),
        };
        byte[]? data = null;
        if (vm.Selected != null)
            lock (app.DbGate) data = app.Db.Image(vm.Selected.Uuid);
        var right = new List<ToolRow> { UserDbTool.Picture(data is { Length: > 0 } ? PowderWatermark.Mark(data) : null) };
        return [ToolRow.Panel(left, "g:2"), ToolRow.Panel(right, "g:2")];
    }

    public IReadOnlyList<ToolAction> Actions() => [new("select", S("Photo_Select"), true, vm.CanSelect, Default: true), new("cancel", S("Cancel"))];

    public void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "filter": vm.Filter = input.Text ?? ""; if (vm.Selected != null && !vm.Items.Contains(vm.Selected)) vm.Selected = null; break;
            case "list": vm.Selected = input.Choice is { } i && i >= 0 && i < vm.Items.Count ? vm.Items[i] : null; break;
        }
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (action == "select" && data != null && int.TryParse(data, out int i) && i >= 0 && i < vm.Items.Count) vm.Selected = vm.Items[i];   // a double-click
        if (action == "select" && !vm.CanSelect) return ToolResult.Stay;
        _answered = true;
        await answer(action == "select" ? vm.Selected!.Uuid : null);
        return ToolResult.Cancel;
    }

    /// <summary>Closed by ✕ or Escape: GMP's window cancelled.</summary>
    public void Close()
    {
        if (_answered) return;
        _answered = true;
        Background.Watch("user DB dialog cancel", answer(null));
    }
}
