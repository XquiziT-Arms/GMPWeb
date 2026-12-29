// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Collections.Concurrent;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb;

/// <summary>One load open in a browser tab: GMP's own document screen (<see cref="DocumentViewModel"/>) run without a
/// window, so its inputs, linked values, warnings, results and chart data are GMP's. Every change and every read
/// happens under <see cref="Gate"/>; GMP's background compute posts its results under it too.</summary>
public sealed class LoadSession : IDisposable
{
    readonly Workspace _ws;
    long _applied;   // the newest compute whose results the view model has taken
    bool _disposed;
    /// <summary>Completed (and replaced) each time <see cref="_applied"/> moves or the load closes: what
    /// <see cref="WaitComputedAsync"/> waits on (instead of a 15 ms poll). Read and replaced under the gate.</summary>
    TaskCompletionSource _appliedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LoadSession(string id, LoadDocument doc, ReloadingDb db, UserDb user, Settings settings, MeasurementClipboard? clipboard = null,
        Func<DbEditMode?>? dbEdit = null, DbFilterPrefs? dbFilters = null, ShotGroupPrefs? shotGroups = null)
    {
        Id = id;
        Gate = new object();
        // WebCompute.Run is Workspace.Default with the engine's answers kept per engine key: the load and its ladder (outcome-cache) and the speed caution's runs per charge (perf-lag)
        _ws = new Workspace(settings, TimeSpan.FromMilliseconds(30), WebCompute.Run);
        (DialogsProxy, Dialogs) = WebDialogs.New();
        _ws.Add(doc);
        Document = doc;
        // The load's pickers read the app's Edit database switch, as MainWindowViewModel.AddTab sets it
        Vm = new DocumentViewModel(_ws, doc, db, user, DialogsProxy, a => { lock (Gate) a(); }, clipboard, shotGroups: shotGroups) { DbEditSource = dbEdit, DbFilters = dbFilters, OpenKolbeList = _ => _kolbeList = true,
            NewLoadPicked = () => { TellNewLoad(); return Task.CompletedTask; } };
        _awaitsPicks = doc.Path == null && !HasComponents;   // as the view model's own: a new load, not a file or a copy
        _ws.Computed += d =>   // after the view model's own handler, so its results are in
        {
            if (d != doc || _ws.StateOf(d) is not { } s) return;
            lock (Gate)
            {
                _applied = Math.Max(_applied, s.Generation);
                Signal();
            }
        };
        // the first compute may have finished before the line above; the view model's constructor showed it
        if (_ws.StateOf(doc) is { } first) _applied = first.Generation;
        Touch();
    }

    public string Id { get; }
    public object Gate { get; }
    public LoadDocument Document { get; }
    public DocumentViewModel Vm { get; }
    /// <summary>GMP's OpenKolbeList (the pane's title, the "Use ..." button when the powder has several lines) asked
    /// for the Kolbe powders list: the next state tells the page, which opens it (once).</summary>
    bool _kolbeList;
    public bool TakeKolbeList() { var was = _kolbeList; _kolbeList = false; return was; }
    /// <summary>The Shot group tab clicked a distance's unit (GMP 1.1.2): the app writes its prefs.</summary>
    public Action? ShotGroupUnitsChanged { get; init; }

    /// <summary>Whether GMP's "user verified" note is on (the app's VerifyNotice).</summary>
    public Func<bool>? VerifyNotice { get; init; }
    /// <summary>The first paragraph of the note this load still has to show; null = none.</summary>
    string? _verifyIntro;
    /// <summary>A new load whose components aren't all picked yet (GMP's DocumentViewModel._awaitsPicks). Kept here too, as the
    /// Gun DB's Apply can't reach the view model's own: the note comes once, whichever pick was the last.</summary>
    bool _awaitsPicks;
    bool HasComponents => new[] { "caliber", "projectile", "propellant" }
        .All(t => DbEntry.NameInput(t) is { } name && !string.IsNullOrWhiteSpace(Document.Get(t, name)));

    /// <summary>The load was opened from a file: the next state explains its values not user verified yet (GMP's
    /// TellOpenedAsync).</summary>
    public void TellOpened() { lock (Gate) _verifyIntro = Strings.Format("Verify_Open", Document.Caption); }

    /// <summary>A new load got a component: once it has its cartridge, projectile and powder the next state says that their
    /// values are defaults to verify (GMP's TellNewLoadAsync).</summary>
    public void TellNewLoad()
    {
        lock (Gate)
        {
            if (!_awaitsPicks || !HasComponents) return;
            _awaitsPicks = false;
            _verifyIntro = Strings.Get("Verify_New");
        }
    }

    /// <summary>GMP's TellUnverifiedAsync: the note for the page (app.js askTool's form), handed out once; null when there is
    /// none, it is switched off or every value is verified. Call it under <see cref="Gate"/>.</summary>
    public object? TakeVerifyNote()
    {
        var intro = _verifyIntro;
        _verifyIntro = null;
        if (intro == null || VerifyNotice?.Invoke() != true || Vm.MeasureNote is not { } left) return null;
        return new
        {
            title = Strings.Get("Verify_Title"),
            text = string.Join("\n\n", intro, Strings.Get("Field_Measure_Legend"), Strings.Get("Verify_How"), Strings.Get("Verify_Why"), left),
            check = Strings.Plain("Arrangement_DontShow"),
            buttons = new[] { new { name = "ok", label = Strings.Plain("Ok") } },
        };
    }
    public WebDialogs Dialogs { get; }
    /// <summary>The same dialogs, as GMP calls them.</summary>
    public IDialogs DialogsProxy { get; }
    /// <summary>The page's last database list (its table and the entries in the order shown), for a pick by index, and
    /// the search's number: a pick that names an older search is refused (another list is shown by now).</summary>
    public (string Table, List<DbItem> Items, int Token)? LastPick { get; set; }
    /// <summary>The page's database window's picker (LoadApi's /db: made by the window's first search, searched again by
    /// its later ones) and what it was made for: its table, diameter filter (-1: none), database and user-entry changes.</summary>
    public ((string Table, double Diameter, ReloadingDb Db, int UserChanges) Key, DbPickerViewModel Picker)? Picker { get; set; }
    public Workspace Workspace => _ws;
    /// <summary>The load screen's results diagram on the page: its pixel size and View ▸ Diagram text factor, as the page
    /// last asked (GET /s/{id}/chart); the state's chart layout is made at it.</summary>
    public ChartSize ChartSize { get; set; } = ChartSize.Default;
    /// <summary>The file in the loads folder this load was opened from or last saved to; null for a new or uploaded load.</summary>
    public string? LoadsFile { get; set; }
    /// <summary>A load from the browser's computer (/upload, a QuickLOAD load too): its content as it was opened, which
    /// the session keeps for the next start in place of a file (<see cref="AppState.StartUpload"/>); null for any other load.</summary>
    public string? Uploaded { get; internal set; }

    /// <summary>Set by the app: a loads-folder file as the page names it ("sub/name.grtload").</summary>
    public Func<string, string> LoadsName { get; set; } = Path.GetFileName!;
    public DateTime LastUsed { get; private set; }
    /// <summary>GMP's BNP1 powder store, for the propellant grid's BNP1 panel.</summary>
    public Bnp1PowderStore? Bnp1Store { get => Vm.Bnp1Store; init => Vm.Bnp1Store = value; }
    /// <summary>View ▸ BNP1 model: shows the BNP1 panel (the engine setting is the workspace's).</summary>
    public bool Bnp1Mode { get => Vm.Bnp1Mode; init => Vm.Bnp1Mode = value; }
    /// <summary>The page's tab order: when the load was opened.</summary>
    public DateTime Opened { get; } = DateTime.UtcNow;

    public void Touch() => LastUsed = DateTime.UtcNow;

    /// <summary>The session that took this one's place under the same id (Restart), once this one is disposed.</summary>
    public LoadSession? ReplacedBy { get; internal set; }
    /// <summary>The session that serves this id now: this one, or the one a restart put in its place.</summary>
    public LoadSession Current { get { var s = this; while (s.ReplacedBy is { } next) s = next; return s; } }
    /// <summary>Closed or replaced; read under <see cref="Gate"/>.</summary>
    public bool IsDisposed => _disposed;

    SynchronizationContext? _context;

    /// <summary>Starts a GMP command whose work goes on after the request that started it (the powder search's StartAsync):
    /// the continuations after its awaits run under <see cref="Gate"/> the way GMP's run on the UI thread, so the view
    /// model's changes and the dialog's reads are serialized; the work itself (GMP's Task.Run) stays off the gate. The
    /// returned task is the command's own: complete at once when the command stopped before its run.</summary>
    public Task StartUnderGate(Func<Task> start) => StartUnder(_context ??= new GateContext(Gate), start);

    /// <summary>As <see cref="StartUnderGate"/> for a command that reads the database: its continuations run under
    /// the gate and then <paramref name="db"/> (AppState.DbGate), the order every request takes them in.</summary>
    public Task StartUnderGates(object db, Func<Task> start) => StartUnder(_dbContext ??= new GateContext(Gate, db), start);
    SynchronizationContext? _dbContext;

    /// <summary>GMP's command started with the context as its UI thread: it runs here up to its first real await, its
    /// continuations are posted to the context (a tool without a load session gives it a gate of its own).</summary>
    public static Task StartUnder(SynchronizationContext context, Func<Task> start)
    {
        var was = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try { return start(); }
        finally { SynchronizationContext.SetSynchronizationContext(was); }
    }

    /// <summary>GMP's UI thread for a web session: a posted continuation runs on the pool under the gate, with this context
    /// current so the command's next await posts here again.</summary>
    internal sealed class GateContext(object gate, object? inner = null) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ThreadPool.QueueUserWorkItem(_ =>
        {
            var was = Current;
            SetSynchronizationContext(this);
            try { Send(d, state); }
            finally { SetSynchronizationContext(was); }
        });
        public override void Send(SendOrPostCallback d, object? state)
        {
            lock (gate)
            {
                if (inner == null) d(state);
                else lock (inner) d(state);
            }
        }
        public override SynchronizationContext CreateCopy() => this;
    }

    /// <summary>Waits (without the gate) until the results of the load as it is now are shown, or the time is up: false
    /// when it is up (the page is told the results are still coming and asks again).</summary>
    public async Task<bool> WaitComputedAsync(TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            Task signal;
            lock (Gate)
            {
                if (_disposed) return true;
                // taken before the check: a compute that lands after it completes this one
                signal = _appliedSignal.Task;
            }
            if (_ws.CurrentStateOf(Document) is { } s)
                lock (Gate)
                    if (s.Generation <= _applied) return true;
            var left = end - Environment.TickCount64;
            if (left <= 0) return false;
            // woken by the compute that lands (a stale one ends without a Computed, the newest one brings it); at least
            // once a second the state is looked at again anyway
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(left, 1000))); }
            catch (TimeoutException) { }
        }
    }

    /// <summary>Wakes the waiters (under the gate).</summary>
    void Signal()
    {
        var done = _appliedSignal;
        _appliedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        done.TrySetResult();
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            Signal();
            Vm.Dispose();
            _ws.Close(Document);
            _ws.Dispose();
        }
    }
}

/// <summary>The open loads, by id; one left alone for <see cref="IdleLimit"/> is closed.</summary>
public sealed class SessionStore : IDisposable
{
    static readonly TimeSpan IdleLimit = TimeSpan.FromHours(8);
    /// <summary>A changed load left alone this long is written as its recovery copy and closed (see <see cref="Abandon"/>).</summary>
    static readonly TimeSpan AbandonLimit = TimeSpan.FromDays(7);
    /// <summary>At most this many loads are open at once; each one has its own view model and compute loop.</summary>
    public const int MaxOpen = 50;
    readonly ConcurrentDictionary<string, LoadSession> _sessions = new();
    /// <summary>The tab order: opening order until a tab is dragged (GMP's Tabs collection).</summary>
    readonly List<string> _order = [];
    readonly Timer _sweep;

    public SessionStore() => _sweep = new Timer(_ => Sweep(), null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));

    /// <summary>Thrown by <see cref="Add"/> when <see cref="MaxOpen"/> loads are open; the server answers 429 with its message.</summary>
    public sealed class FullException() : InvalidOperationException($"{MaxOpen} loads are open. Close one before opening another.");

    public LoadSession Add(Func<string, LoadSession> create)
    {
        if (_sessions.Count >= MaxOpen) throw new FullException();
        var id = Guid.NewGuid().ToString("N");
        var s = create(id);
        _sessions[id] = s;
        lock (_order) _order.Add(id);
        Changed?.Invoke();
        return s;
    }

    /// <summary>GMP's MainWindow.TabDrag → MainWindowViewModel.MoveTab: the dragged load's tab takes the place of tab
    /// <paramref name="taken"/>; the session file follows. False when either id is unknown.</summary>
    public bool Move(string id, string taken)
    {
        lock (_order)
        {
            int from = _order.IndexOf(id), to = _order.IndexOf(taken);
            if (from < 0 || to < 0) return false;
            if (to == from) return true;
            _order.RemoveAt(from);
            _order.Insert(to, id);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>After a load opened or closed (GMP's SessionChanged): the app writes its session file.</summary>
    public Action? Changed { get; set; }

    public IReadOnlyList<LoadSession> All
    {
        get
        {
            lock (_order) return _order.Select(id => _sessions.GetValueOrDefault(id)).Where(s => s != null).ToList()!;
        }
    }

    /// <summary>A new session under an open id (the database was reopened): the page's tab keeps its id, the old
    /// session is disposed once the new one is in. Built and swapped under the old one's gate, so no change runs on the
    /// document meanwhile; a request that waited for that gate finds <see cref="LoadSession.ReplacedBy"/>. A session
    /// closed meanwhile stays closed.</summary>
    public void Replace(string id, Func<string, LoadSession> create)
    {
        if (!_sessions.TryGetValue(id, out var old)) return;
        lock (old.Gate)
        {
            if (old.IsDisposed) return;
            var s = create(id);
            if (!_sessions.TryUpdate(id, s, old)) { s.Dispose(); return; }
            old.ReplacedBy = s;
            old.Dispose();
        }
    }

    public LoadSession? Find(string id)
    {
        if (!_sessions.TryGetValue(id, out var s)) return null;
        s.Touch();
        return s;
    }

    public void Close(string id)
    {
        if (!_sessions.TryRemove(id, out var s)) return;
        lock (_order) _order.Remove(id);
        s.Dispose();
        Changed?.Invoke();
    }

    /// <summary>Writes a changed load's recovery copy; true when it was written (AppState: <see cref="Recovery"/>).</summary>
    public Func<LoadSession, bool>? Abandon { get; set; }

    /// <summary>Closes the loads left alone for <paramref name="idle"/>; a load with unsaved changes stays open (the
    /// browser can't be asked GMP's close question, and its tab can still come back to it) until it has been left alone
    /// for <paramref name="abandon"/>: then it is closed once its recovery copy is written, which the next start
    /// lists like a crash's copies.</summary>
    internal void Sweep(TimeSpan idle, TimeSpan? abandon = null)
    {
        var now = DateTime.UtcNow;
        foreach (var (id, s) in _sessions)
        {
            if (s.LastUsed >= now - idle) continue;
            bool changed;
            lock (s.Gate) changed = s.Document.Changed;
            if (!changed || (abandon is { } a && s.LastUsed < now - a && Abandon?.Invoke(s) == true)) Close(id);
        }
    }

    void Sweep()
    {
        try { Sweep(IdleLimit, AbandonLimit); }
        catch (Exception e) { Background.Log("closing idle loads", e); }
    }

    public void Dispose()
    {
        _sweep.Dispose();
        foreach (var id in _sessions.Keys) Close(id);
    }
}
