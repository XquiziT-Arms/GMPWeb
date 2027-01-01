// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;
using Grt.PluginHost;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace GmpWeb;

/// <summary>What every request shares: GMP's database, the user database, the open loads, the engine settings and
/// the tool dialogs. One instance for the whole server.</summary>
public sealed class AppState : IDisposable
{
    public AppState(Options opts)
    {
        Opts = opts;
        Prefs = WebPrefs.Load(Path.Combine(opts.Loads, WebPrefs.FileName));
        _units = Prefs.Units is { } units ? UnitSet.Parse(units) : UnitSet.Metric;
        // View ▸ Change GUI language..: GMP's locales beside the program and the user's, the saved choice applied before
        // anything shows a text (App.axaml.cs does the same from its session file)
        Languages = new GuiLanguages(GuiLanguages.DefaultFolder(), Prefs.GuiLanguage, GuiLanguages.DefaultUserFolder(), Strings.English());
        Strings.Translation = Languages.Start();
        LoadDocument.NoName = Strings.Plain("App_NoName");
        // GMP's own user database on this Mac (your powders, bullets, …); --userdb picks another folder (GMP's AppArgs.UserFolder)
        User = new UserDb(opts.UserDb ?? UserDb.DefaultFolder());
        // GMP (AppArgs.MoveOldImport): an old Import from your DB copy moves aside once, so the shipped database
        // opens (never with --db); StartUp tells the user. The browser's stored .db (DbStored) is such an import too: it
        // moves into the same folder name, and the plain files are then looked at as GMP looks at them.
        var shipped = AppArgs.ShippedDbPath(AppContext.BaseDirectory);
        if (opts.DbStored && opts.DbGiven && MoveStoredDb(opts.Db, User.Folder, shipped) is { } movedDb)
        {
            OldImportMoved = movedDb;
            Opts = opts = opts with { DbGiven = false };
        }
        OldImportMoved ??= OldImport.MoveAside(User.Folder, opts.DbGiven ? null : shipped);
        Db = OpenDb(DatabasePath());   // decrypted here, in memory; never sent to the browser
        // GMP (App.axaml.cs): Kolbe's single / double base table, the user's checked copy over the shipped one
        Bnp1BaseTable.Current = Bnp1BaseTable.Load(Bnp1BaseTable.DefaultFile());
        Bnp1 = Bnp1PowderStore.Load(Bnp1PowderStore.DefaultFile());
        // GMP's Bnp1Startup.Settings: the heat loss and covolume kept in the prefs (GMP's session Bnp1HeatLoss /
        // Bnp1Covolume), Gordon's model with Compare off at every start; it sets the store's seeding settings too
        Settings = Bnp1Startup.Settings(ShellSession(Prefs), Bnp1);
        Bnp1.Changed += OnBnp1StoreChanged;
        Sessions = new SessionStore { Changed = SessionChanged };
        // GMP's main-window values (AppShell), read from the prefs as GMP reads them from its session file
        _shellHost = new WebShellHost(this);
        Shell = new AppShell(_shellHost) { Bnp1Store = Bnp1 };
        Shell.Load(ShellSession(Prefs));
        _shellHost.Take();   // no load is open yet
        Shell.PropertyChanged += (_, e) => KeepShell(e.PropertyName);
        Recovery.Install(() => Sessions.All, Recovery.Folder(Opts.Loads));   // a crash keeps changed loads as recovery copies
        Sessions.Abandon = s => Recovery.Save([s], Recovery.Folder(Opts.Loads)).Count > 0;   // a changed load left for a week
        Tools = new ToolHost(this);
        Presets.SetUser(UserColorPresets.Load(Prefs.ColorPresetsUser));
        Presets.Select(Presets.All.FirstOrDefault(p => p.Name == Prefs.ColorPresetActiveName)?.Id ?? ViewLook.StandardPreset);
        Presets.ListChanged += SavePresets;
        Presets.Changed += _ => { Look++; SavePresets(); };
        Updates = Features.Updates.NewCheck(Prefs.UpdateAuto ?? false, Prefs.UpdateDontAsk ?? false, Prefs.UpdateLastCheck, Prefs.UpdateShown);
        // Edit database starts off at every server start like GMP after a quit (GMP keeps it on only
        // through its restart, which here is in-process: AppState.Restart / ReopenDb keep this object)
        DbEdit = new DbEditMode();
        // The database filters, kept for the server's run (an in-place restart keeps this object, as
        // GMP's restart keeps them); with "Remember my settings" in the prefs for the next start too
        DbFilters.Load(Prefs.DbFiltersRemember, Prefs.DbFilters?.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value));
        DbFilters.Changed += SaveDbFilters;
    }

    /// <summary>GMP's DbFilterPrefs (MainWindowViewModel.DbFilters): one for the server, shared by every picker, database
    /// window and the burn rate chart's maker filter. Changed under <see cref="DbGate"/>.</summary>
    public DbFilterPrefs DbFilters { get; } = new();

    /// <summary>GMP's session DbFiltersRemember / DbFilters: the tick, and the filters only while it is ticked.</summary>
    void SaveDbFilters()
    {
        lock (Prefs)
        {
            Prefs.DbFiltersRemember = DbFilters.Remember ? true : null;
            Prefs.DbFilters = DbFilters.Saved(DbFilters.Remember)?.ToDictionary(p => p.Key, p => p.Value.ToList());
        }
        Prefs.Save();
    }

    /// <summary>Extras ▸ Edit database… (GMP's MainWindowViewModel.DbEdit): one for the server, in memory only (GMP keeps it only through a restart; a server stop turns it
    /// off). Changed under <see cref="DbGate"/> (the database windows' view models listen to it).</summary>
    public DbEditMode DbEdit { get; }

    /// <summary>GMP's ToggleDbEditAsync: on → off with GMP's DbEdit_Off box (<c>Info</c>); off → on after the password, asked
    /// every time like GMP (null = ask for it). When the
    /// server runs from Gordon's Reloading Tool's encrypted .db, the switch-on after the password is GMP's
    /// DbEdit_MakeCopy question (<c>MakeCopy</c> = the page asks it, <paramref name="copy"/> = its Ok): the .db becomes the
    /// plain files in the user folder (marked as an Edit database copy), the mode goes on and the database is reopened in place
    /// (<c>Restart</c> = the page starts again, GMP's restart). With no database at all (<see cref="NoDatabase"/>)
    /// that question is GMP's DbEdit_StartEmpty and its Ok starts an empty one in the user folder. The error text GMP shows in its box, or null.</summary>
    public async Task<DbEditAnswer> ToggleDbEditAsync(string? password, bool copy = false)
    {
        bool canEdit, startEmpty;
        string? source, sourceName = null;
        lock (DbGate)
        {
            if (DbEdit.KolbeOn)   // On with either password
            {
                DbEdit.TurnOff();
                return new(Info: Strings.Plain("DbEdit_Off"));
            }
            canEdit = GordonsSide.CanEdit(Db, User.Folder);
            startEmpty = !canEdit && !OperatingSystem.IsBrowser() && !Db.Available && NoDatabase();
            // a database that can't be read, or one that isn't a file to copy from (the static build has no plain files)
            source = !canEdit && !OperatingSystem.IsBrowser() && AppShell.CanCopyForEdit(Db) ? Db.Source : null;
            // The shipped database (a folder, which CanCopyForEdit now allows) is named by its folder, the .db by its file name
            if (source != null) sourceName = Db.Folder ?? Path.GetFileName(source);
            if (!canEdit && !startEmpty && source == null) return new(Strings.Plain("DbEdit_NeedPlain"));
            if (password == null) return new(Ask: true);
        }
        var check = DbEdit.Check;
        if (!await Task.Run(() => check(password)))
        {
            // BNP1's password unlocks only the Kolbe powders window (no copy of the database needed)
            var kolbe = DbEdit.KolbeCheck;
            if (!await Task.Run(() => kolbe(password))) return new(Strings.Plain("DbEdit_Wrong"));
            lock (DbGate) DbEdit.KolbeOnly = true;
            return new(Info: Strings.Plain("DbEdit_KolbeOn"));
        }
        if (startEmpty)   // The same question and restart, with empty plain files instead of a copy
        {
            if (!copy) return new(MakeCopy: Strings.Get("DbEdit_StartEmpty"));
            try
            {
                var empty = ReloadingDb.PlainFolder(User.Folder);
                ReloadingDb.StartEmpty(empty);
                GordonsSide.MarkEdited(empty, DateTime.Now);   // Never moved aside at a start (OldImport)
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(Strings.Format("UserDb_Failed", e.Message)); }
            lock (DbGate) DbEdit.On = true;
            ReopenDb();
            return new(Restart: true);
        }
        if (!canEdit)
        {
            if (!copy) return new(MakeCopy: Strings.Format("DbEdit_MakeCopy", sourceName!));
            var plain = ReloadingDb.PlainFolder(User.Folder);
            var keep = GordonsSide.WasEdited(plain);
            string? reason = null;
            PlainDbCounts? counts = null;
            try
            {
                await Task.Run(() =>
                {
                    using var db = OpenDb(source!);
                    if (!db.Available) { reason = db.Reason; return; }
                    if (keep) GordonsSide.KeepCopy(plain, DateTime.Now);
                    counts = db.SavePlainFiles(plain);
                    // A tester's own copy, never moved aside at a start as an old import (OldImport)
                    GordonsSide.MarkEdited(plain, DateTime.Now);
                    // GMP's SavePlainAsync: the datasheet folder beside the .db goes into the datasheet cache too
                    Datasheet.ImportFolder(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source!))!, "datasheet"),
                        Datasheet.DefaultCacheRoot());
                });
            }
            catch (Exception e) when (e is not OperationCanceledException) { reason = e.Message; }
            if (counts == null) return new(Strings.Format("ImportDb_Failed", reason ?? ""));
            // the reopened database is the plain files (DatabasePath), unless --db names the .db (then the database
            // windows turn the mode off again, as GMP's do after its restart)
            lock (DbGate) DbEdit.On = true;
            ReopenDb();
            return new(Restart: true);
        }
        lock (DbGate) DbEdit.On = true;
        return new();
    }

    /// <summary>Help ▸ Check for new version/update..'s state (GMP's MainWindowViewModel.Updates): one for the server, so
    /// every page's toolbar shows the same button; the prefs stand in for GMP's session entries.</summary>
    public UpdateCheck Updates { get; }

    /// <summary>GMP's UpdateCheck.Load in reverse: the three session values into the prefs after every check or answer.</summary>
    public void SaveUpdatePrefs()
    {
        lock (Prefs)
        {
            Prefs.UpdateAuto = Updates.Auto ? true : null;
            Prefs.UpdateDontAsk = Updates.DontAsk ? true : null;
            Prefs.UpdateLastCheck = Updates.LastCheck;
            Prefs.UpdateShown = Updates.Shown;
        }
        Prefs.Save();
    }

    bool _updateAsked;
    /// <summary>GMP's UpdateCheckAtStartAsync asks once per program start whether to check automatically, until the
    /// answer is Yes or "Do not show this anymore": true for the first page that loads after the start while neither is set.</summary>
    public bool TakeUpdateQuestion()
    {
        lock (Updates)
        {
            if (_updateAsked || !AppShell.AsksUpdateAtStart(Updates)) return false;
            return _updateAsked = true;
        }
    }

    /// <summary>Where GMP looks for GRT's manual PDFs: doku/pdf beside the program (here the server's folder).</summary>
    public string ManualFolder { get; } = Path.Combine(AppContext.BaseDirectory, "doku", "pdf");

    /// <summary>Counts the changes of the colours in use (another preset applied, the applied one edited): the page
    /// fetches its pictures again when it sees a new value.</summary>
    public int Look { get; private set; }

    /// <summary>GMP's colour presets (View ▸ Colors, Appearance..): the two shipped ones and the user's own, kept in the
    /// prefs as GMP keeps them in its session file. The user's edits are saved as they happen.</summary>
    public ColorPresets Presets { get; } = ColorPresets.Default();

    /// <summary>GMP's SelectPreset: the preset the windows paint with from now on.</summary>
    public void SelectPreset(int id)
    {
        if (Presets.Find(id) == null) return;
        Presets.Select(id);   // Changed, when it is another one
    }

    void SavePresets()
    {
        var user = UserColorPresets.Save(Presets)?.ToList();
        lock (Prefs)
        {
            Prefs.ColorPresetsUser = user;
            Prefs.ColorPresetActiveName = Presets.Current.Name;
        }
        Prefs.Save();
    }

    /// <summary>The colours the server's pictures paint with: the active preset's own (a user preset or one of GMP 1.1.47's
    /// extra shipped themes, Gordon's Classic and Amber Dark, as GMP's PresetColours.Of), or for Default / DefaultDark the
    /// page's own light / dark choice (<paramref name="theme"/> is "dark" or anything else).</summary>
    public PresetColours Colours(string? theme)
    {
        var p = Presets.Current;
        if (!FollowsPageTheme(p)) return PresetColours.Of(p);
        return theme == "dark" ? PresetColours.DefaultDark : PresetColours.Default;
    }

    /// <summary>Default and DefaultDark: the shipped pair the page's own light / dark switch chooses between. Every other
    /// preset (the user's, the extra shipped themes) brings its own colours and lightness.</summary>
    public bool FollowsPageTheme(ColorPreset p) =>
        Presets.IsShipped(p.Id) && (p.Name == PresetColours.DefaultName || p.Name == PresetColours.DefaultDarkName);

    /// <summary>What GMP keeps in its session file: the Extras tools' last inputs and the chosen result values.</summary>
    public WebPrefs Prefs { get; }

    public Options Opts { get; }
    public ReloadingDb Db { get; private set; }

    /// <summary>How GMP's database is opened: ReloadingDb.Open on the server; the static build sets its own (BrowserDb,
    /// which decrypts with the browser's WebCrypto).</summary>
    public static Func<string, ReloadingDb> OpenDb { get; set; } = path => ReloadingDb.Open(path);

    /// <summary>GMP's AppArgs.DatabasePath: an explicit --db wins; else Edit database's copy in the user folder's Database
    /// folder, when there is one (an old import was moved aside at the start); else the database that ships beside
    /// the program (AppArgs.ShippedDbPath: a Database folder of plain files); else the default GordonsReloadingTool.db.</summary>
    public string DatabasePath() => DatabasePath(Opts, User.Folder);

    /// <summary>The browser's side of GMP's OldImport.MoveAside: the static build keeps a database picked or
    /// imported by an older version as one encrypted .db (<paramref name="db"/>), which would come before the shipped
    /// database. When <paramref name="shippedFolder"/> holds plain files, the .db moves (never deleted) into a folder named
    /// as GMP's (OldImport.AsideName, " 2", " 3"… when taken) in <paramref name="userFolder"/>, which the browser stores
    /// as it stores the user folder. Returns that folder, or null when nothing moved; a move that fails leaves the .db
    /// where it was. A .db is never Edit database's copy (that is plain files, which OldImport looks at).</summary>
    public static string? MoveStoredDb(string db, string userFolder, string shippedFolder)
    {
        if (!File.Exists(db) || !ReloadingDb.HasPlainFiles(shippedFolder)) return null;
        var parent = Path.GetFullPath(userFolder);
        var target = Path.Combine(parent, OldImport.AsideName);
        for (var n = 2; Directory.Exists(target) || File.Exists(target); n++)
            target = Path.Combine(parent, $"{OldImport.AsideName} {n}");
        try
        {
            Directory.CreateDirectory(target);
            File.Move(db, Path.Combine(target, Path.GetFileName(db)));
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { Directory.Delete(target); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    /// <summary><see cref="DatabasePath()"/> for the options <paramref name="o"/> and the user folder <paramref name="userFolder"/>
    /// (the self test's, before there is an AppState).</summary>
    public static string DatabasePath(Options o, string userFolder)
    {
        if (o.DbGiven) return o.Db;
        var plain = ReloadingDb.PlainFolder(userFolder);
        if (ReloadingDb.HasPlainFiles(plain)) return plain;
        var shipped = AppArgs.ShippedDbPath(AppContext.BaseDirectory);
        return ReloadingDb.HasPlainFiles(shipped) ? shipped : o.Db;
    }

    /// <summary>GMP's AppArgs.NoDatabase: none given with --db, no plain files and nothing at the default place. Only then
    /// does Edit database offer an empty one (a database that is there but can't be read is never passed over).</summary>
    bool NoDatabase() => !Opts.DbGiven && DatabasePath() == Opts.Db && !File.Exists(Opts.Db) && !Directory.Exists(Opts.Db);

    /// <summary>GMP's restart after Edit database's copy (DbEdit_MakeCopy / DbEdit_StartEmpty), done in place: the database is opened again by
    /// <see cref="DatabasePath"/>, every open load is rebuilt over the same document (its values, its file and its undo
    /// history stay) and the open tool dialogs close, as GMP's windows do when it restarts.</summary>
    public void ReopenDb()
    {
        lock (DbGate)
        {
            var old = Db;
            Db = OpenDb(DatabasePath());
            lock (_restartGate) _retiredDbs.Add(old);   // disposed once no load uses it (the end of the restart)
        }
        Restart();
    }

    readonly object _restartGate = new();
    bool _restarting, _restartAgain;
    readonly List<ReloadingDb> _retiredDbs = [];

    /// <summary>GMP's View ▸ Change GUI language..: one list for every window; the choice is kept in the prefs.</summary>
    public GuiLanguages Languages { get; }

    /// <summary>GMP's ChooseLanguageAsync up to its question: saves the choice; false when the language file can't be
    /// read (GMP's Alert_ChangeLanguageFailed, the choice stays).</summary>
    public bool ChooseLanguage(string? code)
    {
        if (!AppShell.ChooseLanguage(Languages, code)) return false;
        lock (Prefs) Prefs.GuiLanguage = Languages.Chosen;
        Prefs.Save();
        return true;
    }

    /// <summary>GMP's restart in place (a new GUI language, an imported database): the open tool dialogs close, the
    /// chosen language starts and every open load is rebuilt over its document (values, file, undo and the tab id kept).</summary>
    /// One restart runs at a time: a restart asked for while one runs makes it go round once more (no lock is held
    /// while the loads' gates are taken, so a restart started under a load's gate can't deadlock with another).
    public void Restart()
    {
        lock (_restartGate)
        {
            if (_restarting) { _restartAgain = true; return; }
            _restarting = true;
        }
        while (true)
        {
            try { RestartOnce(); }
            catch { lock (_restartGate) _restarting = _restartAgain = false; throw; }
            List<ReloadingDb> retired;
            lock (_restartGate)
            {
                if (_restartAgain) { _restartAgain = false; continue; }
                _restarting = false;
                retired = [.. _retiredDbs];
                _retiredDbs.Clear();
            }
            lock (DbGate) foreach (var db in retired) db.Dispose();
            return;
        }
    }

    void RestartOnce()
    {
        Tools.CloseAll();
        lock (Prefs) _arrangementAsked = false;   // GMP's restart is a program start: the arrangement question comes again
        Strings.Translation = Languages.Start();
        LoadDocument.NoName = Strings.Plain("App_NoName");
        foreach (var s in Sessions.All)
            Sessions.Replace(s.Id, id => Build(id, s.Document, s.LoadsFile));
    }
    public UserDb User { get; }
    /// <summary>One SQLite connection for every load: hold this around every database use.</summary>
    public object DbGate { get; } = new();
    public Bnp1PowderStore Bnp1 { get; }
    /// <summary>GMP's Measurement tabs' Cut / Copy store, one for every open load like MainWindowViewModel's: a charge or shot
    /// cut in one load pastes into another.</summary>
    public MeasurementClipboard MeasurementClipboard { get; } = new();
    public Settings Settings { get; private set; }
    public SessionStore Sessions { get; }
    /// <summary>The open project (File ▸ Open Project.. / Save .. as Project..), null for an ordinary window; see Projects.</summary>
    public Projects.Link? Project { get => _project; set { _project = value; SessionChanged(); } }
    Projects.Link? _project;
    public ToolHost Tools { get; }

    /// <summary>GMP's main-window values (View menu, results menu, the model switch) and how they reach every load, the same
    /// class GMP's MainWindowViewModel stands on. Changed through <see cref="UseShell"/>; read freely.</summary>
    public AppShell Shell { get; }
    readonly WebShellHost _shellHost;
    /// <summary>Held while the shell changes and its values go into the prefs, and never while a load's gate is taken: a
    /// load's gate may be held when it is taken, so it comes last, before the prefs' own lock.</summary>
    readonly object _shellGate = new();
    bool _shellKept;

    /// <summary>Changes the shell's values: the change is made and kept in the prefs under the shell's lock, then every open
    /// load follows under its own gate, one at a time (GMP's MainWindowViewModel sets its tabs on the UI thread).</summary>
    public void UseShell(Action<AppShell> change)
    {
        List<Action<DocumentViewModel>> tabs;
        Settings? settings;
        bool kept;
        lock (_shellGate)
        {
            change(Shell);
            (tabs, settings) = _shellHost.Take();
            kept = _shellKept;
            _shellKept = false;
        }
        ApplyShell(tabs, settings, kept);
    }

    /// <summary>A shell change made for one load, the page's selected tab (GMP's CurrentTab =
    /// MainWindowViewModel.Selected): with "Model applies to: This tab only" the shell first shows that load's model (GMP's
    /// OnSelectedChanged → ShowTab), and a model change then goes to that load alone. Takes the load's gate, then the shell's
    /// (the order Build takes them in); the other loads follow after both are let go, as in <see cref="UseShell"/>.</summary>
    public void UseShellFor(LoadSession s, Action<AppShell> change)
    {
        List<Action<DocumentViewModel>> tabs;
        Settings? settings;
        bool kept;
        lock (s.Gate)
        {
            if (s.IsDisposed) return;   // closed meanwhile
            lock (_shellGate)
            {
                _shellHost.Current = s.Vm;
                try
                {
                    Shell.ShowTab(s.Vm);
                    change(Shell);
                }
                finally { _shellHost.Current = null; }
                (tabs, settings) = _shellHost.Take();
                kept = _shellKept;
                _shellKept = false;
            }
        }
        ApplyShell(tabs, settings, kept);
    }

    void ApplyShell(List<Action<DocumentViewModel>> tabs, Settings? settings, bool kept)
    {
        if (kept) Prefs.Save();
        if (tabs.Count == 0 && settings == null) return;
        foreach (var s in Sessions.All)
            lock (s.Gate)
            {
                if (s.IsDisposed) continue;   // closed meanwhile
                foreach (var apply in tabs) apply(s.Vm);
                if (settings != null) s.Workspace.UseSettings(settings);
            }
    }

    /// <summary>The Model panel's "Model applies to" (GMP's ModelPerTab): false = All load tabs, true = This
    /// tab only.</summary>
    public bool ModelPerTab => Shell.ModelPerTab;

    /// <summary>The load's own model while This tab only is on (GMP's Workspace.ModelOf), else null.</summary>
    public ModelChoice? ModelOf(LoadSession s) => Shell.ModelPerTab ? s.Workspace.ModelOf(s.Document) : null;

    /// <summary>GMP Web's side of the shell: what the shell does to every tab and the engine settings it makes are noted
    /// here under the shell's lock and handed to the loads after it (<see cref="UseShell"/>).</summary>
    sealed class WebShellHost(AppState app) : IAppShellHost
    {
        readonly List<Action<DocumentViewModel>> _tabs = [];
        Settings? _settings;
        /// <summary>Each load's own workspace (GMP has one for every tab; here each load has its own), found by its view model.</summary>
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocumentViewModel, Workspace> _workspaces = new();

        public void ForEachTab(Action<DocumentViewModel> apply) => _tabs.Add(apply);

        public Settings Settings => app.Settings;

        public void UseSettings(Settings settings) => app.Settings = _settings = settings;

        /// <summary>The load a shell change is made for (<see cref="UseShellFor"/>); null otherwise.</summary>
        public DocumentViewModel? Current { get; set; }

        public DocumentViewModel? CurrentTab => Current;

        public void Register(DocumentViewModel vm, Workspace ws) => _workspaces.AddOrUpdate(vm, ws);

        public ModelChoice? ModelOf(DocumentViewModel tab) => _workspaces.TryGetValue(tab, out var ws) ? ws.ModelOf(tab.Document) : null;

        public void SetModel(DocumentViewModel tab, ModelChoice? model)
        {
            if (_workspaces.TryGetValue(tab, out var ws)) ws.SetModel(tab.Document, model);
        }

        public (List<Action<DocumentViewModel>> Tabs, Settings? Settings) Take()
        {
            var taken = (_tabs.ToList(), _settings);
            _tabs.Clear();
            _settings = null;
            return taken;
        }
    }

    /// <summary>The prefs' shell values as GMP's session file holds them (missing = GMP's default).</summary>
    static LastOpen ShellSession(WebPrefs p) => new([], 0, Dimensioning: p.Dimensioning, ValuesTable: p.ValuesTable,
        PropellantGraph: p.PropellantGraph, MonoIcons: p.MonoIcons == true, DiagramMode: p.DiagramMode,
        ResultsSummary: p.ResultsSummary, ResultsLists: p.ResultsLists, ExpertMode: p.ExpertMode,
        ArrangementAtStartup: p.ArrangementAtStartup, Effect3D: p.Effect3D, Glow: p.Glow, LadderDescending: p.LadderDescending,
        Bnp1Model: p.Bnp1Model, CompareGrt: p.CompareGrt, Bnp1HeatLoss: p.Bnp1HeatLoss, Bnp1Covolume: p.Bnp1Covolume, ModelPerTab: p.ModelPerTab, Inspector: p.Inspector,
        VerifyNotice: p.VerifyNotice,
        ObtHalfNodes: p.Obt is { HalfNodes: false } ? false : null);   // The engine's HalfNodes from OBT's box

    /// <summary>A shell value changed: into the prefs as they keep it (an off 3D effect, Glow, Mono icons, ladder order,
    /// a full BNP1 heat loss and an on covolume, is left out, as GMP's session does). The trace options are not
    /// kept, as before.</summary>
    void KeepShell(string? name)
    {
        lock (Prefs)
        {
            switch (name)
            {
                case nameof(AppShell.Dimensioning): Prefs.Dimensioning = Shell.Dimensioning; break;
                case nameof(AppShell.ValuesTable): Prefs.ValuesTable = Shell.ValuesTable; break;
                case nameof(AppShell.PropellantGraph): Prefs.PropellantGraph = Shell.PropellantGraph; break;
                case nameof(AppShell.Effect3D): Prefs.Effect3D = Shell.Effect3D ? true : null; break;
                case nameof(AppShell.Glow): Prefs.Glow = Shell.Glow ? true : null; break;
                case nameof(AppShell.MonoIcons): Prefs.MonoIcons = Shell.MonoIcons ? true : null; break;
                case nameof(AppShell.DiagramMode): Prefs.DiagramMode = Shell.DiagramMode == ChartAxis.Time ? 1 : 0; break;
                case nameof(AppShell.LadderDescending): Prefs.LadderDescending = Shell.LadderDescending ? true : null; break;
                case nameof(AppShell.ExpertMode): Prefs.ExpertMode = Shell.ExpertMode; break;
                case nameof(AppShell.Inspector): Prefs.Inspector = Shell.Inspector; break;
                case nameof(AppShell.ArrangementAtStartup): Prefs.ArrangementAtStartup = Shell.ArrangementAtStartup; break;
                case nameof(AppShell.VerifyNotice): Prefs.VerifyNotice = Shell.VerifyNotice ? null : false; break;
                // Every start is Gordon's model with Compare off, so neither is kept (GMP's ToSession)
                case nameof(AppShell.Bnp1Model): Prefs.Bnp1Model = null; break;
                case nameof(AppShell.CompareGrt): Prefs.CompareGrt = null; break;
                case nameof(AppShell.Bnp1HeatLoss): Prefs.Bnp1HeatLoss = Shell.Bnp1HeatLoss == 1 ? null : Shell.Bnp1HeatLoss; break;
                case nameof(AppShell.Bnp1Covolume): Prefs.Bnp1Covolume = Shell.Bnp1Covolume ? null : false; break;
                case nameof(AppShell.ModelPerTab): Prefs.ModelPerTab = Shell.ModelPerTab ? null : false; break;   // Missing = This tab only
                case nameof(AppShell.ResultsSummary): Prefs.ResultsSummary = Shell.ResultsSummary; break;
                case nameof(AppShell.ResultsLists): Prefs.ResultsLists = Shell.ResultsLists; break;
                default: return;
            }
            _shellKept = true;
        }
    }

    /// <summary>View ▸ BNP1 model (GMP's Bnp1Model, shown while Bnp1Startup.Available): the BNP1 engine for every open load.</summary>
    public bool Bnp1Model => Shell.Bnp1Model;
    /// <summary>View ▸ Compare with GRT (GMP's CompareGrt): in BNP1 mode the GRT run's curve beside BNP1's. Kept while
    /// BNP1 is off (GMP's item is only disabled then).</summary>
    public bool CompareGrt => Shell.CompareGrt;
    /// <summary>View ▸ BNP1 heat loss (GMP's Bnp1HeatLoss): BNP1's heat loss, 0 to 1 (1 = P-Max's full heat loss, GMP's
    /// default). Kept while BNP1 is off (GMP's sub-menu is only disabled then).</summary>
    public double Bnp1HeatLoss => Shell.Bnp1HeatLoss;
    /// <summary>Extras ▸ BNP1 covolume (GMP's Bnp1Covolume): on (the default) = P-Max's Noble-Abel covolume, off = the
    /// ideal-gas baseline. Kept while BNP1 is off (GMP's item is only disabled then).</summary>
    public bool Bnp1Covolume => Shell.Bnp1Covolume;

    /// <summary>GMP's OnBnp1ModelChanged / OnCompareGrtChanged: the same engine settings for every open load, saved. Call it
    /// outside any load's gate (it takes each in turn).</summary>
    public void UseModel(bool bnp1, bool compare) => UseShell(shell =>
    {
        shell.Bnp1Model = bnp1 && Bnp1Startup.Available;
        shell.CompareGrt = compare && Bnp1Startup.Available;
    });

    /// <summary>GMP's UseBnp1HeatLoss (View ▸ BNP1 heat loss ▸ 100 % … 0 %): AppShell's OnBnp1HeatLossChanged gives every
    /// open load the new engine settings (recomputed), saved. 0 to 1, else ArgumentOutOfRangeException (GMP's
    /// OnBnp1HeatLossChanging). Call it outside any load's gate.</summary>
    public void UseBnp1HeatLoss(double factor) => UseShell(shell => shell.Bnp1HeatLoss = factor);

    /// <summary>The value GMP's ToggleBnp1CovolumeCommand flips (Extras ▸ BNP1 covolume): AppShell's
    /// OnBnp1CovolumeChanged gives every open load the new engine settings (recomputed), saved. Call it outside any load's gate.</summary>
    public void UseBnp1Covolume(bool on) => UseShell(shell => shell.Bnp1Covolume = on);

    /// <summary>The Model panel and Extras' model items in one change (POST /api/model; null keeps a value): GMP's
    /// UseModelScope ("Model applies to") first, then the model, Compare, the heat loss (0 to 1) and the covolume (only
    /// in Kolbe's model, as GMP's ToggleBnp1CovolumeCommand). Made for <paramref name="s"/>, the page's selected load, when
    /// there is one: with This tab only the change is that load's alone (GMP's CurrentTab), and turning This tab only off gives
    /// every load that load's model, as GMP's panel shows the selected tab's. Call it outside any load's gate.</summary>
    public void UseModelChoice(LoadSession? s, bool? perTab, bool? bnp1, bool? compare, double? heatLoss, bool? covolume)
    {
        void Change(AppShell shell)
        {
            if (perTab is { } p) shell.ModelPerTab = p;
            if (bnp1 is { } b) shell.Bnp1Model = b && Bnp1Startup.Available;
            if (compare is { } c) shell.CompareGrt = c && Bnp1Startup.Available;
            if (heatLoss is { } h) shell.Bnp1HeatLoss = h;
            if (covolume is { } v && shell.Bnp1Model) shell.Bnp1Covolume = v;
        }
        if (s != null) UseShellFor(s, Change); else UseShell(Change);
    }

    /// <summary>GMP's DocumentViewModel.UseHalfNodes: OBT's "Include half-nodes" is GRT's one OBTHalfNodes
    /// setting, so the results header's optimal barrel time of every open load follows it (GMP's one workspace; here each
    /// load has its own, so each is set in turn), and new loads take it. The prefs keep it in ObtPrefs. Call it outside any
    /// load's gate.</summary>
    public void UseHalfNodes(bool on)
    {
        lock (_shellGate)
        {
            if (Settings.HalfNodes == on) return;
            Settings = Settings with { HalfNodes = on };
        }
        foreach (var s in Sessions.All)
            lock (s.Gate)
            {
                if (s.IsDisposed || s.Workspace.Settings.HalfNodes == on) continue;
                s.Workspace.UseSettings(s.Workspace.Settings with { HalfNodes = on });
            }
    }

    /// <summary>View ▸ Results &amp; diagram ▸ p/l or p/t (GMP's DiagramMode): the diagram's axis of every open load; a load's
    /// axis switch sets it for all, as GMP's tab Axis change does.</summary>
    public ChartAxis DiagramMode => Shell.DiagramMode;

    public void UseDiagramMode(ChartAxis axis) => UseShell(shell => shell.DiagramMode = axis);

    /// <summary>The ladder strip's order (GMP's LadderDescending): every open load's, set from any.</summary>
    public bool LadderDescending => Shell.LadderDescending;

    public void UseLadderDescending(bool on) => UseShell(shell => shell.LadderDescending = on);

    /// <summary>View ▸ Dimensioning, Values table, 3D effect, Glow/Shadow effect, Propellant graph and Mono icons (GMP's
    /// main-window flags). The page draws with them.</summary>
    public ViewFlags View
    {
        get
        {
            lock (_shellGate)
                return new(Shell.Dimensioning, Shell.ValuesTable, Shell.Effect3D, Shell.Glow, Shell.PropellantGraph, Shell.MonoIcons);
        }
    }

    /// <summary>Sets the flags given (null keeps one) and saves them, as GMP's session does at its next save.</summary>
    public ViewFlags UseView(bool? dimensioning = null, bool? valuesTable = null, bool? effect3D = null, bool? glow = null,
        bool? propellantGraph = null, bool? monoIcons = null)
    {
        UseShell(shell =>
        {
            if (dimensioning is { } d) shell.Dimensioning = d;
            if (valuesTable is { } t) shell.ValuesTable = t;
            if (effect3D is { } e) shell.Effect3D = e;
            if (glow is { } g) shell.Glow = g;
            if (propellantGraph is { } p) shell.PropellantGraph = p;
            if (monoIcons is { } m) shell.MonoIcons = m;
        });
        return View;
    }

    /// <summary>View ▸ Expert mode (GMP's ViewExpertMode): off shows GRT's compact list instead of the three input lists.</summary>
    public bool ExpertMode => Shell.ExpertMode;

    public void UseExpertMode(bool on) => UseShell(shell => shell.ExpertMode = on);

    /// <summary>View ▸ Inspector / Tool Tips (GMP's Inspector): the info line above the panels with the help of the
    /// property row under the mouse; off hides the line and gives its room to the panels.</summary>
    public bool Inspector => Shell.Inspector;

    public void UseInspector(bool on) => UseShell(shell => shell.Inspector = on);

    /// <summary>View ▸ Choose the window arrangement at start-up (GMP's ArrangementAtStartup): the page asks for compact or
    /// expert when it starts.</summary>
    public bool ArrangementAtStartup => Shell.ArrangementAtStartup;

    public void UseArrangementAtStartup(bool on) => UseShell(shell => shell.ArrangementAtStartup = on);

    /// <summary>GMP's VerifyNotice (View ▸ Explain the "user verified" boxes): opening a load, or picking a new load's
    /// components, explains the values not user verified yet (<see cref="LoadSession.TakeVerifyNote"/>).</summary>
    public bool VerifyNotice => Shell.VerifyNotice;

    public void UseVerifyNotice(bool on) => UseShell(shell => shell.VerifyNotice = on);

    bool _arrangementAsked;
    /// <summary>GMP asks for the arrangement once per program start (MainWindow's StartAsync): true for the first page that
    /// asks after a start (or an in-place restart) while the pref is on, false afterwards.</summary>
    public bool TakeArrangementAsk()
    {
        lock (Prefs)
        {
            if (!ArrangementAtStartup || _arrangementAsked) return false;
            _arrangementAsked = true;
            return true;
        }
    }

    /// <summary>GMP's MainWindowViewModel.OnBnp1StoreChanged: a powder was saved (a BNP1 row's edit, or a compute's seed), so in
    /// BNP1 mode every open load recomputes and the rows re-read the store. Changed can come from a compute's worker.</summary>
    void OnBnp1StoreChanged() => Background.Run("BNP1 store change", () =>   // posted like GMP's: never under the caller's locks
    {
        foreach (var s in Sessions.All) ApplyBnp1(s);
    });

    /// <summary>One load after a store change: recompute in BNP1 mode and re-read the rows. The editing request calls it
    /// itself so its answer carries the new result.</summary>
    public void ApplyBnp1(LoadSession s)
    {
        lock (s.Gate)
        {
            if (s.IsDisposed) return;   // closed meanwhile
            // The load's own model counts (Workspace.SettingsOf)
            if (s.Workspace.SettingsOf(s.Document).Model == InteriorModel.Bnp1) s.Workspace.UseSettings(Settings);
            s.Vm.Bnp1Panel.Refresh();
        }
    }

    public LoadSession Start(LoadDocument doc, string? loadsFile) => Sessions.Add(id => Build(id, doc, loadsFile));

    /// <summary>A load from the browser's computer (/upload): it has no file in the loads folder for the session to open
    /// again, so the session keeps its content as opened (<see cref="UploadsFile"/>) and the next start opens it under
    /// the same name, as GMP opens its session's files. Unsaved changes come back as recovery copies, as a file's do.
    /// Saved to the loads folder, it is an ordinary file of the session.</summary>
    public LoadSession StartUpload(LoadDocument doc) => StartUpload(doc, doc.Snapshot().ToString(SaveOptions.DisableFormatting));

    LoadSession StartUpload(LoadDocument doc, string xml) => Sessions.Add(id =>
    {
        var s = Build(id, doc, null);
        s.Uploaded = xml;   // before Add's SessionChanged writes the session
        return s;
    });

    readonly object _openGate = new();

    /// <summary>GMP's Workspace.Open: a file that is open already is not read again, its tab is the answer (GRT's
    /// Load_File: "if the file is already loaded, only the tab is activated"). Throws as GrtLoadFile.Open does.</summary>
    public LoadSession OpenFile(string path)
    {
        lock (_openGate)
        {
            if (FindFile(path) is { } open) return Sessions.Find(open.Id) ?? open;
            var s = LoadApi.TellRestored(Start(GrtLoadFile.Open(path), path));
            s.TellOpened();   // Only a load opened now, not one that has its tab already
            return s;
        }
    }

    /// <summary>The Open list's Delete (a way to delete the Recovered copies): removes the load
    /// file at <paramref name="path"/> (already checked to be a load inside the loads folder) unless it is open in a tab,
    /// and takes it off Last opened. Under the open gate, so the file can't be opened between the check and the delete.
    /// True when deleted, false when a tab has it open (nothing changes then).</summary>
    public bool DeleteLoad(string path)
    {
        lock (_openGate)
        {
            if (FindFile(path) != null) return false;
            File.Delete(path);
        }
        if (Recent.Any(p => string.Equals(p, Path.GetFullPath(path), RecentFiles.PathComparison))) Forget(path);
        return true;
    }

    /// <summary>GMP's Workspace.FindPath: the open load saved at <paramref name="path"/> (other than <paramref name="except"/>), if any.</summary>
    public LoadSession? FindFile(string path, LoadSession? except = null)
    {
        var full = Path.GetFullPath(path);
        return Sessions.All.FirstOrDefault(s => s != except && s.LoadsFile is { } f && string.Equals(Path.GetFullPath(f), full, RecentFiles.PathComparison));
    }

    LoadSession Build(string id, LoadDocument doc, string? loadsFile)
    {
        var s = new LoadSession(id, doc, Db, User, Settings, MeasurementClipboard, () => DbEdit, DbFilters, Prefs.ShotGroups) { ShotGroupUnitsChanged = Prefs.Save, LoadsFile = loadsFile, LoadsName = LoadsName, Bnp1Store = Bnp1, Bnp1Mode = Bnp1Model, VerifyNotice = () => VerifyNotice };
        // GMP's new tab: the app-wide values (MainWindowViewModel.AddTab → AppShell.Configure); with "Model applies to: This
        // tab only" the load takes the model it remembers, else the shell's
        _shellHost.Register(s.Vm, s.Workspace);
        lock (s.Gate) lock (_shellGate)
        {
            Shell.Configure(s.Vm);
            _shellHost.Take();   // a new load changes no other: anything noted meanwhile is dropped
        }
        UnitSet units;
        lock (_unitsGate) units = _units;
        lock (s.Gate) s.Workspace.SetUnits(units);
        s.Workspace.UnitsChanged += () => OnUnitsChanged(s);
        return s;
    }

    /// <summary>GMP's one unit table for every tab (its single Workspace's Units), kept in the prefs as GMP keeps it in
    /// its session (App.axaml.cs: ws.SetUnits(session.UnitTable())). Each load has a workspace of its own here, so a
    /// change in one goes to the others.</summary>
    UnitSet _units;
    readonly object _unitsGate = new();

    /// <summary>A load's units changed (the toolbar button, a unit click, the results menu): kept, saved, and sent to
    /// every other load, off the changing load's gate (the last change wins). A load taking the spread table raises this
    /// too; it finds the table it has is the app's and stops there (a field read under the lock, not a flag of
    /// the spreading thread).</summary>
    void OnUnitsChanged(LoadSession from)
    {
        var cfg = from.Workspace.Units.ToCfg();
        lock (_unitsGate)
        {
            if (cfg == _units.ToCfg()) return;
            _units = from.Workspace.Units;
            lock (Prefs) Prefs.Units = cfg;
        }
        SpreadUnits();   // saves too: the disk is not written under the changing load's gate
    }

    /// <summary>The app's unit table (GMP's Workspace.Units), the one every load follows.</summary>
    public UnitSet Units { get { lock (_unitsGate) return _units; } }

    /// <summary>A unit picked outside a load (the calibration window's pc / pcd picker, GMP's _ws.SetUnits): kept,
    /// saved and sent to every open load, as a load's own change is.</summary>
    public void SetUnits(UnitSet units)
    {
        lock (_unitsGate)
        {
            _units = units;
            lock (Prefs) Prefs.Units = _units.ToCfg();
        }
        SpreadUnits();
    }

    void SpreadUnits()
    {
        Background.Run("units change", () =>
        {
            Prefs.Save();
            foreach (var s in Sessions.All)
                lock (s.Gate)
                {
                    if (s.IsDisposed) continue;
                    UnitSet units;
                    lock (_unitsGate) units = _units;
                    s.Workspace.SetUnits(units);
                }
        });
    }

    /// <summary>GMP's "Choose which results are shown": the chosen summary and lists go to every open load.</summary>
    public void UseResultValues(string? summary, string? lists) => UseShell(shell =>
    {
        shell.ResultsSummary = summary;
        shell.ResultsLists = lists;
    });

    /// <summary>The results menu's Hermite filter and rise-time calibration: GMP's main window keeps them for every tab.</summary>
    public bool TraceHermite => Shell.TraceHermite;
    public bool TraceCalibrate => Shell.TraceCalibrate;

    public void UseTraceOptions(bool? hermite = null, bool? calibrate = null) => UseShell(shell =>
    {
        if (hermite is { } h) shell.TraceHermite = h;
        if (calibrate is { } c) shell.TraceCalibrate = c;
    });

    /// <summary>The full path of a load named relative to the loads folder ("sub/name.grtload"), or null when the
    /// name is empty, rooted, or would leave the folder, also through a symbolic link in it (a link that stays
    /// inside the folder is fine, as is a loads folder that is itself a link).</summary>
    public string? LoadsPath(string name)
    {
        if (name.Length == 0 || Path.IsPathRooted(name) || name.Split('/', '\\').Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return null;
        var root = Path.GetFullPath(Opts.Loads);
        var full = Path.GetFullPath(Path.Combine(root, name));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
        var hops = 0;
        return Real(root, ref hops) is { } realRoot && Real(full, ref hops) is { } real
            && real.StartsWith(realRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    /// <summary>The path with every symbolic link in it followed (what the file system opens), null past 40 links (a loop).
    /// Parts that don't exist yet stay as written.</summary>
    internal static string? Real(string path, ref int hops)
    {
        var cur = Path.GetPathRoot(path)!;
        foreach (var part in path[cur.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(cur, part);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (info.LinkTarget is { } target)
            {
                if (++hops > 40 || Real(Path.GetFullPath(target, cur), ref hops) is not { } resolved) return null;
                next = resolved;
            }
            cur = next;
        }
        return cur;
    }

    /// <summary>The name the page uses for a file in the loads folder: its path relative to the folder, with slashes.</summary>
    public string LoadsName(string path) => Path.GetRelativePath(Opts.Loads, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>GMP's File ▸ Last opened..: the files opened or saved, newest first, ten at most and each once
    /// (RecentFiles); kept in the prefs as GMP keeps its Recent list in the session file.</summary>
    public IReadOnlyList<string> Recent => Prefs.Recent;

    /// <summary>GMP's File ▸ Recently used projects..: the projects opened or saved, newest first, ten at most.</summary>
    public IReadOnlyList<string> RecentProjects => Prefs.RecentProjects;

    /// <summary>GMP's IsProject: a .grtproject file.</summary>
    public static bool IsProject(string path) => path.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>GMP's Remember: after a file or project opened or was saved; a file goes to Last opened, a project to
    /// Recently used projects.</summary>
    public void Remember(string path)
    {
        lock (Prefs)
        {
            if (IsProject(path)) Prefs.RecentProjects = RecentFiles.Add(Prefs.RecentProjects, path).ToList();
            else Prefs.Recent = RecentFiles.Add(Prefs.Recent, path).ToList();
        }
        Prefs.Save();
    }

    /// <summary>GMP's OpenRecentAsync / OpenRecentProjectAsync when the file is gone: it leaves its list.</summary>
    public void Forget(string path)
    {
        lock (Prefs)
        {
            if (IsProject(path)) Prefs.RecentProjects = RecentFiles.Remove(Prefs.RecentProjects, path).ToList();
            else Prefs.Recent = RecentFiles.Remove(Prefs.Recent, path).ToList();
        }
        Prefs.Save();
    }

    /// <summary>GMP's session (LastOpen in session.json): the open loads that have a file, the one used last on top,
    /// the project; written when a load opens, closes or is saved and when the server stops, read at the next start.</summary>
    string SessionFile => Path.Combine(Opts.Loads, "gmp-web-session.json");
    /// <summary>The session's uploaded loads (<see cref="StartUpload"/>), in tab order, written with the session file.</summary>
    internal string UploadsFile => Path.Combine(Opts.Loads, "gmp-web-uploads.json");

    sealed record UploadEntry(string Xml, string Caption, bool OnTop);
    /// <summary>A larger <see cref="UploadsFile"/> is not read. Above what <see cref="SessionStore.MaxOpen"/> uploads of the
    /// upload's size limit take with JSON's escapes in ordinary loads.</summary>
    internal long UploadsLimit { get; set; } = 512L * 1024 * 1024;
    /// <summary>What <see cref="UploadsFile"/> holds, once written: the same uploads are not written again.</summary>
    List<UploadEntry>? _uploadsWritten;
    bool _started;
    readonly List<string> _startNotices = [];
    /// <summary>The folder an old import was moved to at this start (AppArgs.MoveOldImport, or
    /// <see cref="MoveStoredDb"/> in the browser), told once by StartUp; null when nothing moved.</summary>
    public string? OldImportMoved { get; }

    /// <summary>GMP's start-up (App.axaml.cs StartUpAsync + StartAsync): the recovery notice, then the last session's
    /// loads come back in order, a missing file is listed in one message (Session_Missing), one that fails to open
    /// shows its error, the project is linked again when its file is still there; nothing open = a new empty load. Files
    /// are named as the page names them (loads-folder names), never by the server's paths.</summary>
    public void StartUp()
    {
        if (Recovery.TakeNotice(Recovery.Folder(Opts.Loads)) is { Count: > 0 } recovered)
            _startNotices.Add(Strings.Format("App_Recovered", string.Join(Environment.NewLine, recovered.Select(p => Guard.Shown(this, p)))));
        // After the recovery notice, as GMP's StartUpAsync (it names only the folder, in the user folder)
        if (OldImportMoved != null) _startNotices.Add(AppArgs.OldImportNotice(OldImportMoved));
        var session = LastOpen.Read(SessionFile).WindowList()[0];
        var missing = new List<string>();
        for (var i = 0; i < session.Paths.Count; i++)
        {
            var path = session.Paths[i];
            if (!File.Exists(path)) { missing.Add(path); continue; }
            try
            {
                var s = LoadApi.TellRestored(Start(GrtLoadFile.Open(path), path));
                if (i == session.OnTop) OnTopId = s.Id;
            }
            catch (Exception e)
            {
                var name = Guard.Shown(this, path);
                _startNotices.Add(Strings.Format("Error_OpenFailed", name, Guard.Scrub(e.Message, path, name)));
            }
        }
        // the uploaded loads after the files, under the names they had; one that can't be read is left out
        foreach (var u in ReadUploads())
            try
            {
                var s = StartUpload(new LoadDocument(GrtXml.Parse(u.Xml, LoadOptions.PreserveWhitespace)) { Name = u.Caption }, u.Xml);
                if (u.OnTop) OnTopId = s.Id;
            }
            catch (SessionStore.FullException) { break; }
            catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException or FormatException or InvalidOperationException or ArgumentException) { }
        if (session.Project is { } project && File.Exists(project))
            try
            {
                var file = ProjectFile.Read(project);
                _project = new Projects.Link(project, file.Items, file.Window);
                // a project from an older session joins the list; the list's order stays as it is
                if (!RecentProjects.Any(r => string.Equals(r, Path.GetFullPath(project), RecentFiles.PathComparison))) Remember(project);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException) { }
        if (missing.Count > 0) _startNotices.Add(Strings.Format("Session_Missing", string.Join(Environment.NewLine, missing.Select(p => Guard.Shown(this, p)))));
        OpenArguments();
        // GMP's StartAsync: window 1 is never left without a load, so the first start (and a session whose loads are all gone)
        // gets a new empty load; the page then shows it instead of the loads folder list
        if (Sessions.All.Count == 0 && _project == null) OnTopId = Start(LoadDocument.CreateNew(), null).Id;
        _started = true;
        WriteSession();
    }

    /// <summary>GMP's StartAsync <c>foreach (var f in files) await OpenPathAsync(f)</c>: the files given when the server was
    /// started open after the session (a load already open keeps its tab) and go on the recent list; a project opens its
    /// loads (Projects.Open). The last one is on top. A file that can't be opened is a start notice, as GMP's error.</summary>
    void OpenArguments()
    {
        foreach (var path in Opts.Files ?? [])
        {
            var name = Guard.Shown(this, path);
            try
            {
                if (path.EndsWith(Projects.Extension, StringComparison.OrdinalIgnoreCase))
                {
                    // the "user verified" note waits on its load, for the page's first look at that tab
                    var (active, notices, _) = Projects.Open(this, path, ProjectFile.Read(path));
                    _startNotices.AddRange(notices);
                    if (active != null) OnTopId = active;
                }
                else OnTopId = OpenFile(path).Id;
                Remember(path);
            }
            catch (System.Xml.XmlException) { _startNotices.Add(Strings.Format("Error_NotALoad", name)); }
            catch (Exception e) { _startNotices.Add(Strings.Format("Error_OpenFailed", name, Guard.Scrub(e.Message, path, name))); }
        }
    }

    /// <summary>The tab the last session had on top, for the page's first pick; null after that.</summary>
    public string? OnTopId { get; private set; }

    /// <summary>The start-up's messages, handed out once (GMP shows them as boxes before its windows are used).</summary>
    public IReadOnlyList<string> TakeStartNotices()
    {
        lock (_startNotices)
        {
            var list = _startNotices.ToList();
            _startNotices.Clear();
            return list;
        }
    }

    /// <summary>After a load opened, closed or was saved, or the project changed: the session file, once start-up is done.</summary>
    public void SessionChanged()
    {
        if (_started) WriteSession();
    }

    readonly object _sessionWrite = new();

    /// <summary>One writer at a time, each with the loads as they are when it writes, so the last file written is the newest.</summary>
    void WriteSession()
    {
        lock (_sessionWrite)
            try
            {
                var saved = Sessions.All.Where(s => s.LoadsFile != null).ToList();
                var onTop = saved.Count == 0 ? 0 : saved.IndexOf(saved.MaxBy(s => s.LastUsed)!);
                var paths = saved.Select(s => s.LoadsFile!).ToList();
                LastOpen.Write(SessionFile, new LastOpen(paths, onTop, Windows: [new WindowSession(paths, onTop, _project?.Path)]));
                WriteUploads();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The open uploaded loads (never saved to the loads folder) in <see cref="UploadsFile"/>, the one used
    /// last marked; the file is removed when none is open. Called under the session lock.</summary>
    void WriteUploads()
    {
        var all = Sessions.All;
        var last = all.Count == 0 ? null : all.MaxBy(s => s.LastUsed);
        var uploads = all.Where(s => s.LoadsFile == null && s.Uploaded != null)
            .Select(s => new UploadEntry(s.Uploaded!, s.Document.Caption, s == last)).ToList();
        if (uploads.Count == 0) { File.Delete(UploadsFile); _uploadsWritten = null; return; }
        if (_uploadsWritten != null && uploads.SequenceEqual(_uploadsWritten) && File.Exists(UploadsFile)) return;
        Directory.CreateDirectory(Opts.Loads);
        File.WriteAllText(UploadsFile + ".tmp", JsonSerializer.Serialize(uploads));
        File.Move(UploadsFile + ".tmp", UploadsFile, overwrite: true);
        _uploadsWritten = uploads;
    }

    /// <summary>The last session's uploaded loads; none when the file is missing or can't be read.</summary>
    List<UploadEntry> ReadUploads()
    {
        try { return File.Exists(UploadsFile) && new FileInfo(UploadsFile).Length <= UploadsLimit ? JsonSerializer.Deserialize<List<UploadEntry>>(File.ReadAllText(UploadsFile)) ?? [] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public void Dispose()
    {
        // a stop with unsaved changes: the copies GMP writes on a crash, since nobody can be asked (its quit asks)
        Recovery.Save(Sessions.All, Recovery.Folder(Opts.Loads));
        if (_started) WriteSession();
        _started = false;   // the closes below must not write an empty session over it
        Sessions.Dispose();
        Tools.Dispose();
        Db.Dispose();
    }
}

/// <summary>The Extras tools' remembered inputs, kept as JSON next to the loads. Nothing from the database.</summary>
/// <summary>Work posted off the caller's thread and locks: a fault is written to the console instead of being lost
/// with the task.</summary>
public static class Background
{
    public static void Run(string what, Action work) => Watch(what, Task.Run(work));

    /// <summary>Lets the task run on without the caller and logs its fault when it has one.</summary>
    public static void Watch(string what, Task task) =>
        task.ContinueWith(t => Log(what, t.Exception), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    public static void Log(string what, Exception? e) =>
        Console.Error.WriteLine($"warn: {what} failed: {(e is AggregateException a ? a.GetBaseException() : e)}");
}

/// <summary>GMP's View menu drawing and look flags (<see cref="AppState.View"/>).</summary>
public sealed record ViewFlags(bool Dimensioning, bool ValuesTable, bool Effect3D, bool Glow, bool PropellantGraph, bool MonoIcons);

public sealed class WebPrefs
{
    public const string FileName = "gmp-web-prefs.json";
    static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { WriteIndented = true, IncludeFields = false };
    string _file = "";

    public string? ResultsSummary { get; set; }
    public string? ResultsLists { get; set; }
    /// <summary>View ▸ Expert mode (GMP's ViewExpertMode); missing = on.</summary>
    public bool? ExpertMode { get; set; }
    /// <summary>View ▸ Choose the window arrangement at start-up (GMP's ArrangementAtStartup); missing = on.</summary>
    public bool? ArrangementAtStartup { get; set; }
    /// <summary>The "user verified" note on opened and new loads (GMP's session VerifyNotice): false = off; missing = on.</summary>
    public bool? VerifyNotice { get; set; }
    /// <summary>View ▸ Inspector / Tool Tips (GMP's Inspector); missing = on.</summary>
    public bool? Inspector { get; set; }
    /// <summary>View ▸ Dimensioning / Values table / Propellant graph (GMP's session entries); missing = on.</summary>
    public bool? Dimensioning { get; set; }
    public bool? ValuesTable { get; set; }
    public bool? PropellantGraph { get; set; }
    /// <summary>View ▸ 3D effect / Glow/Shadow effect / Mono icons (GMP's session Effect3D, Glow, MonoIcons); missing = off.</summary>
    public bool? Effect3D { get; set; }
    public bool? Glow { get; set; }
    public bool? MonoIcons { get; set; }
    /// <summary>View ▸ Results &amp; diagram ▸ p/l or p/t (GMP's session DiagramMode: 0 = over the bullet path, 1 = over time).</summary>
    public int? DiagramMode { get; set; }
    /// <summary>The ladder strip's order (GMP's session LadderDescending); missing = ascending.</summary>
    public bool? LadderDescending { get; set; }
    /// <summary>View ▸ BNP1 model / Compare with GRT (GMP's session Bnp1Model / CompareGrt); missing = off. Since GMP
    /// no longer kept or read: every start is Gordon's model with Compare off; an old prefs file's values are ignored.</summary>
    public bool? Bnp1Model { get; set; }
    public bool? CompareGrt { get; set; }
    /// <summary>View ▸ BNP1 heat loss (GMP's session Bnp1HeatLoss): 0 to 1; missing (or bad) = 1, the full heat loss.</summary>
    public double? Bnp1HeatLoss { get; set; }
    /// <summary>Extras ▸ BNP1 covolume (GMP's session Bnp1Covolume): false = off; missing = on, P-Max's model.</summary>
    public bool? Bnp1Covolume { get; set; }
    /// <summary>The Model panel's "Model applies to" (GMP's session ModelPerTab): false = All load tabs;
    /// missing (or an older prefs file's true) = This tab only, the default.</summary>
    public bool? ModelPerTab { get; set; }
    /// <summary>The burn rate chart's "Do not show this note again" (GMP's BurnRatePrefs.HideNote).</summary>
    public bool? BurnRateHideNote { get; set; }
    /// <summary>The burn rate chart's view (GMP's BurnRatePrefs.ByMaker): true = Gordon's table by maker;
    /// missing = the ranked list.</summary>
    public bool? BurnRateByMaker { get; set; }
    /// <summary>The database windows' "Remember my settings" (GMP's session DbFiltersRemember): true = ticked; missing = off.</summary>
    public bool? DbFiltersRemember { get; set; }
    /// <summary>The database filters' unticked groups per "table.header" (GMP's session DbFilters), only while
    /// <see cref="DbFiltersRemember"/> is ticked; missing = every filter at All.</summary>
    public Dictionary<string, List<string>>? DbFilters { get; set; }
    /// <summary>File ▸ Last opened.. (GMP's session Recent): full paths, newest first.</summary>
    public List<string> Recent { get; set; } = [];
    /// <summary>File ▸ Recently used projects.. (GMP's session RecentProjects): full paths, newest first.</summary>
    public List<string> RecentProjects { get; set; } = [];
    /// <summary>View ▸ Change GUI language.. (GMP's session GuiLanguage): the code, missing = English.</summary>
    public string? GuiLanguage { get; set; }
    /// <summary>Help ▸ Check for new version/update.. (GMP's session UpdateAuto / UpdateDontAsk / UpdateLastCheck).</summary>
    public bool? UpdateAuto { get; set; }
    public bool? UpdateDontAsk { get; set; }
    public long? UpdateLastCheck { get; set; }
    /// <summary>GMP 1.0.0's session UpdateShown: the newest version the start-up check has opened the update window for.</summary>
    public string? UpdateShown { get; set; }
    /// <summary>The display units of every load (GMP's session UnitTable, UnitSet.ToCfg); missing = metric.</summary>
    public string? Units { get; set; }
    /// <summary>The print preview's text size and zoom (GMP's session PrinterTextSize / PrinterZoom).</summary>
    public int? PrintTextSize { get; set; }
    public int? PrintZoom { get; set; }
    public UnitConverterState? UnitConverter { get; set; }
    public BlackPowderState? BlackPowder { get; set; }
    public ObtPrefs Obt { get; set; } = new();
    public BallisticPrefs Ballistic { get; set; } = new();
    /// <summary>GMP 1.1.0's session BallisticUnits / BallisticHiddenColumns: the ballistic boxes clicked to another unit and the
    /// columns unticked under Columns…. BallisticPrefs.Units / HiddenColumns have no setter (the file would write them and never
    /// read them back), so they are written here and put back into <see cref="Ballistic"/> by <see cref="Load"/>.</summary>
    public Dictionary<string, string>? BallisticUnits
    {
        get => _ballisticUnits ?? (Ballistic.Units.Count > 0 ? new Dictionary<string, string>(Ballistic.Units) : null);
        set => _ballisticUnits = value;
    }
    public List<string>? BallisticHiddenColumns
    {
        get => _ballisticHidden ?? (Ballistic.HiddenColumns.Count > 0 ? [.. Ballistic.HiddenColumns.Order(StringComparer.Ordinal)] : null);
        set => _ballisticHidden = value;
    }
    Dictionary<string, string>? _ballisticUnits;   // read from the file, until Load hands them to Ballistic
    List<string>? _ballisticHidden;
    /// <summary>GMP 1.1.2's ShotGroupPrefs, shared by Extras ▸ Calculate shot groups and every load's Shot group
    /// tab as MainWindowViewModel.ShotGroups is. Only its two units are kept (GMP's session ShotGroupDistanceImperial /
    /// ShotGroupLengthImperial: true yards / inches, false metres / mm, missing = the app's length unit); its Folder and
    /// PanelWidth are the desktop's and stay out of the file.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ShotGroupPrefs ShotGroups { get; } = new();
    public bool? ShotGroupDistanceImperial { get => ShotGroups.DistanceImperial; set => ShotGroups.DistanceImperial = value; }
    public bool? ShotGroupLengthImperial { get => ShotGroups.LengthImperial; set => ShotGroups.LengthImperial = value; }
    public PowderSynthesisPrefs Synth { get; set; } = new();
    /// <summary>Powder Calibration's load files, as GMP remembers its list between sessions.</summary>
    public List<string> CalibrationFiles { get; set; } = [];
    /// <summary>GMP 1.1.41's Powder Calibration "Remember my settings" (session CalibrationRemember / Calibration): the lock
    /// boxes, Fit with and pressure weight the window opens with while it is ticked; null / missing when it is not.</summary>
    public bool? CalibrationRemember { get; set; }
    public CalibrationSettings? Calibration { get; set; }
    /// <summary>Find/Replace's texts and switches (GMP's FindText … FindDoReplace session entries).</summary>
    public Grt.App.ViewModels.FindPrefs Find { get; set; } = new();
    /// <summary>The translation editor's languages, item and search texts (GMP's session entries).</summary>
    public Grt.App.ViewModels.TranslatePrefs Translate { get; set; } = new();
    /// <summary>The user's colour presets as GMP's session keeps them (cfg lines) and the active preset's name.</summary>
    public List<string>? ColorPresetsUser { get; set; }
    public string? ColorPresetActiveName { get; set; }
    /// <summary>The export windows' settings as GMP keeps them between sessions (ExportResults / ExportDiagram /
    /// ExportDrawing; each Export drawing dialog seeds its own ExportDrawingPrefs from it).</summary>
    public ExportResultsConfig? ExportResults { get; set; }
    public ExportDiagramPrefs ExportDiagram { get; set; } = new();
    public ExportDrawingConfig? ExportDrawing { get; set; }

    public static WebPrefs Load(string file)
    {
        WebPrefs? p = null;
        try { if (File.Exists(file)) p = System.Text.Json.JsonSerializer.Deserialize<WebPrefs>(File.ReadAllText(file), JsonOptions); }
        catch (Exception)
        {
            // an unreadable file starts over (the tools have defaults); it is kept beside as .bak, not written over
            p = null;
            try { File.Copy(file, file + ".bak", overwrite: true); } catch (Exception) { }   // best effort: the prefs start over either way
        }
        p ??= new WebPrefs();
        // GMP 1.1.0's session load of BallisticUnits / BallisticHiddenColumns (MainWindowViewModel): blank entries and unknown
        // columns (Range always shows) are dropped
        p.Ballistic ??= new();
        foreach (var (key, symbol) in p._ballisticUnits ?? new Dictionary<string, string>())
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(symbol)) p.Ballistic.Units[key] = symbol;
        foreach (var key in p._ballisticHidden ?? [])
            if (BallisticViewModel.ColumnKeys.Skip(1).Contains(key)) p.Ballistic.HiddenColumns.Add(key);
        (p._ballisticUnits, p._ballisticHidden) = (null, null);
        p.Recent ??= [];
        p.RecentProjects ??= [];
        // GMP's LoadRecent: projects still in the files list (older prefs) move to the projects list,
        // after the ones already there
        if (p.Recent.Any(AppState.IsProject))
        {
            p.RecentProjects = p.RecentProjects.Concat(p.Recent.Where(AppState.IsProject))
                .Distinct(StringComparer.FromComparison(RecentFiles.PathComparison)).Take(RecentFiles.Max).ToList();
            p.Recent = p.Recent.Where(x => !AppState.IsProject(x)).ToList();
        }
        p._file = file;
        return p;
    }

    readonly object _writeGate = new();
    long _taken, _written;   // the newest snapshot taken / written (under the locks)
    bool _failing;           // the last write failed (logged once until a write works again)

    /// <summary>Writes the prefs whole (a temp file, then a rename). The snapshot is taken under this object's lock, which
    /// the app holds while it changes the prefs; the file is written outside it, one write at a time, and a
    /// snapshot older than the one already written is dropped.</summary>
    public void Save()
    {
        string json;
        long taken;
        try
        {
            lock (this)
            {
                // a GMP view model may be changing one of its prefs objects meanwhile; the next try reads it whole
                try { json = System.Text.Json.JsonSerializer.Serialize(this, JsonOptions); }
                catch (InvalidOperationException) { json = System.Text.Json.JsonSerializer.Serialize(this, JsonOptions); }
                taken = ++_taken;
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"warn: the prefs could not be saved: {e.Message}"); return; }
        lock (_writeGate)
        {
            if (taken <= _written) return;
            try
            {
                AtomicFile.WriteAllText(_file, json, new System.Text.UTF8Encoding(false));
                _written = taken;
                _failing = false;
            }
            catch (Exception e)
            {
                // a read-only loads folder only loses the remembered inputs
                if (!_failing) Console.Error.WriteLine($"warn: the prefs could not be saved to {_file}: {e.Message}");
                _failing = true;
            }
        }
    }
}

/// <param name="DbGiven">--db was on the command line (GMP's AppArgs.DbGiven): then the imported plain files are not used).</param>
/// <param name="Open">--open: the browser opens the page once the server is listening (the start scripts pass it).</param>
/// <param name="Host">--host: the one domain name a reverse proxy in front sends as the Host.</param>
/// <param name="DbStored">The static build only: <paramref name="Db"/> is the .db the browser kept from a pick or an Import from
/// your DB before GMP, not a --db; it moves aside at the start once a shipped database is there (AppState.MoveStoredDb).</param>
/// <param name="LoadsGiven">--loads was on the command line: it wins over File ▸ Loads folder…'s remembered folder.</param>
public sealed record Options(int Port, bool Lan, string Loads, string Db, bool DbGiven, bool Open, string? Host, bool LoadsGiven = false,
    string? UserDb = null, IReadOnlyList<string>? Files = null, bool DbStored = false)
{
    /// <summary>The options followed by a value; every other word that isn't an option is a file to open (GMP's AppArgs).</summary>
    static readonly string[] WithValue = ["--port", "--loads", "--db", "--host", "--token", "--userdb"];

    /// <summary>GMP's AppArgs files: the words that are neither an option nor an option's value, as full paths.</summary>
    static List<string> FilesOf(string[] args)
    {
        var files = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (WithValue.Contains(args[i])) { i++; continue; }
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) files.Add(Path.GetFullPath(args[i]));
        }
        return files;
    }

    /// <summary>The loads folder: --loads, else the one File ▸ Loads folder… remembered (in <paramref name="remembered"/>,
    /// default LoadsFolder.SettingFile), else Documents/GMP Web loads.</summary>
    public static Options Parse(string[] args, string? remembered = null)
    {
        string? Value(string flag) { int i = Array.IndexOf(args, flag); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new(
            int.TryParse(Value("--port"), out var p) ? p : 5080,
            args.Contains("--lan"),
            // no trailing slash: LoadsPath compares against Loads + separator
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Value("--loads") ?? LoadsFolder.Remembered(remembered ?? LoadsFolder.SettingFile()) ?? DefaultLoads(home))),
            Path.GetFullPath(Value("--db") ?? DefaultDb(home)),
            Value("--db") != null,
            args.Contains("--open"),
            Value("--host")?.Trim().TrimEnd('.') is { Length: > 0 } h ? h : null,
            Value("--loads") != null,
            Value("--userdb") is { Length: > 0 } u ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(u)) : null,
            FilesOf(args));
    }

    /// <summary>Documents/GMP Web loads; the folder from before the rename (Documents/GRT-Web-UI loads) while it is
    /// there and the new one isn't, so nobody's loads go missing.</summary>
    public static string DefaultLoads(string home)
    {
        var docs = Path.Combine(home, "Documents");
        string now = Path.Combine(docs, "GMP Web loads"), before = Path.Combine(docs, "GRT-Web-UI loads");
        return !Directory.Exists(now) && Directory.Exists(before) ? before : now;
    }

    /// <summary>GMP's place for the DB, beside the program (AppArgs.DefaultDbPath), when a copy is there; else the GMP
    /// checkout's copy in ~/Projects/GRT.</summary>
    static string DefaultDb(string home)
    {
        var beside = AppArgs.DefaultDbPath(AppContext.BaseDirectory);
        return File.Exists(beside) ? beside : Path.Combine(home, "Projects", "GRT", AppArgs.DbFileName);
    }
}

/// <summary>Request helpers shared by every endpoint file.</summary>
public static class Api
{
    /// <summary>Program.cs's JSON options for the answers (ConfigureHttpJsonOptions: the web defaults, NaN allowed).</summary>
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    /// <summary>A value as an answer writes it (the options above).</summary>
    internal static byte[] ToJson(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    /// <summary>The load as it is once its results are in. Written to JSON under the gate: the state's lists are GMP's
    /// live collections, which another request or the compute may change once the gate is free.</summary>
    public static async Task<IResult> Show(LoadSession s)
    {
        s = s.Current;
        var computed = await s.WaitComputedAsync(TimeSpan.FromSeconds(20));
        s = s.Current;
        byte[] json;
        lock (s.Gate)
        {
            if (s.IsDisposed) return Gone();
            json = JsonSerializer.SerializeToUtf8Bytes(StateJson.Of(s, pending: !computed), Json);
        }
        return Results.Bytes(json, "application/json; charset=utf-8");
    }

    /// <summary>Runs a change under the session's gate, then answers with the load as it is once its results are in.
    /// The change returns a refusal (an error result) or null. A session a restart replaced meanwhile hands the change
    /// to its successor; a closed one answers <see cref="Gone"/>.</summary>
    public static async Task<IResult> Change(AppState st, string id, Func<LoadSession, IResult?> change)
    {
        if (st.Sessions.Find(id) is not { } s) return Gone();
        IResult? refused;
        while (true)
        {
            lock (s.Gate)
                if (s.ReplacedBy == null)
                {
                    if (s.IsDisposed) return Gone();
                    refused = change(s);
                    break;
                }
            s = s.Current;
        }
        return refused ?? await Show(s);
    }

    public static IResult Gone() => Results.NotFound(new { error = "This load is no longer open; open it again." });
    public static IResult Bad(string message) => Results.BadRequest(new { error = message });
}
