// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>GMP's "Add to DB" on a load section's database row (PropertyGrid's SearchRow context menu, DocumentViewModel.AddToDbAsync):
/// the section's values become a user database entry through GMP's entry editor; when the key is taken GMP asks
/// "… is already in the database" with Add / Show similar / Cancel first (AskDuplicateAsync), Show similar opens the picker
/// searching the name; the saved entry's name goes onto the load and GMP's "was added" note comes back. GMP's command runs
/// unchanged: this dialog holds its question, the entry editor opens over it (IEntryEditorHost), and it closes when the
/// command ends.</summary>
public static class AddToDb
{
    public static void Map(AppState st) =>
        st.Tools.Register("addtodb", c => new AddToDbTool(c.App, c.Load, c.Arg("table") ?? ""));
}

sealed class AddToDbTool : ITool, IEntryEditorHost
{
    readonly AppState _app;
    readonly LoadSession _s;
    readonly string _table;
    readonly Task _run;
    TaskCompletionSource _asked = new();
    EntryEditorViewModel? _editor;
    TaskCompletionSource<bool>? _answer;
    string? _question, _name;
    TaskCompletionSource<DuplicateChoice>? _choice;
    ToolResult? _pending;
    bool _finished;
    // the load's slots as they were and as this window filled them: Close puts them back while they are still this window's;
    // once closed, a window opened later that kept these as its own "before" reaches the ones before through them
    readonly Func<EntryEditorViewModel, Task<bool>>? _prevEditor, _myEditor;
    readonly Func<string, Task<DuplicateChoice>>? _prevDuplicate, _myDuplicate;
    bool _closed;

    public AddToDbTool(AppState app, LoadSession s, string table)
    {
        _app = app;
        _s = s;
        _table = table;
        var group = s.Vm.Groups.FirstOrDefault(g => g.Def.DbTable == table) ?? throw new ToolError($"No database \"{table}\".");
        if (!s.Vm.AddToDbCommand.CanExecute(group)) throw new ToolError("This section has no database.");
        _prevEditor = s.Dialogs.EntryEditor;
        _prevDuplicate = s.Dialogs.Duplicate;
        s.Dialogs.EntryEditor = _myEditor = editor =>
        {
            if (_closed) return _prevEditor?.Invoke(editor) ?? Task.FromResult(false);
            _editor = editor;
            _answer = new TaskCompletionSource<bool>();
            _asked.TrySetResult();
            return _answer.Task;
        };
        s.Dialogs.Duplicate = _myDuplicate = name =>
        {
            if (_closed) return _prevDuplicate?.Invoke(name) ?? Task.FromResult(DuplicateChoice.Cancel);
            _name = name;
            _question = Strings.Format("UserDb_Duplicate", name);
            _choice = new TaskCompletionSource<DuplicateChoice>();
            _asked.TrySetResult();
            return _choice.Task;
        };
        // GMP's command as its menu item starts it: under the load's gate (the open holds it) and the database gate; it asks for
        // the question or the editor before its first await, or ends at once
        lock (app.DbGate) _run = s.Vm.AddToDbCommand.ExecuteAsync(group);
        _pending = Status();
    }

    public string Title => Strings.Plain("Cmd_AddToDb");

    public IReadOnlyList<ToolRow> Rows() => [ToolRow.Note("…", "dim")];

    public IReadOnlyList<ToolAction> Actions() => [];

    /// <summary>GMP's AskDuplicateAsync PromptWindow under the app title: Add / Show similar / Cancel (✕ and Escape = Cancel).</summary>
    ToolResult Question() => new(Ask: new ToolAsk(Strings.Plain("AppTitle"), _question!,
        [new("add", Strings.Plain("Duplicate_Add")), new("similar", Strings.Plain("Duplicate_ShowSimilar")), new("cancel", Strings.Plain("Cancel"))]));

    public void Set(string key, ToolInput input) { }

    public async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "add": return await ChooseAsync(DuplicateChoice.Add);
            case "cancel": return await ChooseAsync(DuplicateChoice.Cancel);
            case "similar":
            {
                // GMP's PickAsync(group, name) would open its picker searching the name (SearchSimilar); the page's own picker for the
                // load does that after this dialog closes, so GMP's pick here is answered "cancelled" (NextPick is null)
                var name = _name ?? "";
                var r = await ChooseAsync(DuplicateChoice.ShowSimilar);
                return r with { Close = true, Open = "load-db:" + _table, Data = name };
            }
            default: throw new ToolError($"Unknown action {action}.");
        }
    }

    async Task<ToolResult> ChooseAsync(DuplicateChoice choice)
    {
        if (_choice is not { } ask) return ToolResult.Stay;
        _choice = null;
        _question = null;
        _asked = new TaskCompletionSource();
        lock (_s.Gate) lock (_app.DbGate) ask.TrySetResult(choice);   // GMP's command goes on inline, under both gates
        await Task.WhenAny(_run, _asked.Task);
        return Status() ?? ToolResult.Stay;
    }

    /// <summary>Where GMP's command stands: it asked for the editor (open it over this dialog), it asked the question (the page
    /// asks it over this dialog), or it ended (close, reload the load, its notes as the message).</summary>
    ToolResult? Status()
    {
        if (_editor != null) return new ToolResult(Open: "entry-editor");
        if (_choice != null) return Question();
        if (!_run.IsCompleted) return null;
        if (_finished) return null;
        _finished = true;
        if (_run.IsFaulted) return ToolResult.Cancel with { Message = _run.Exception!.InnerException?.Message ?? _run.Exception.Message };
        return Extras.WithNotices(_s, ToolResult.Cancel with { Reload = true });
    }

    public ToolResult? TakePending()
    {
        var r = _pending ?? Status();
        _pending = null;
        return r;
    }

    public AppState App => _app;
    public WebDialogs Dialogs => _s.Dialogs;

    public EntryEditorViewModel TakeEditor() => _editor ?? throw new ToolError("GMP asked for no entry editor.");

    public async Task<(EntryEditorViewModel? Next, string? Message)> AnswerAsync(bool saved)
    {
        if (_answer is not { } answer) return (null, null);
        _editor = null;
        _answer = null;
        _asked = new TaskCompletionSource();
        lock (_s.Gate) lock (_app.DbGate) answer.TrySetResult(saved);
        await Task.WhenAny(_run, _asked.Task);
        if (_editor != null)   // the key is taken: GMP's editor again, "duplicate" as the message
        {
            var message = _s.Dialogs.TakeNotices() is { Count: > 0 } taken ? string.Join("\n", taken) : null;
            return (_editor, message);
        }
        _pending = Status();   // the page re-reads this dialog when the editor closes: it closes and reloads the load
        return (null, null);
    }

    public void Close()
    {
        lock (_s.Gate) lock (_app.DbGate)
        {
            if (_answer is { } a) { _editor = null; _answer = null; a.TrySetResult(false); }
            if (_choice is { } c) { _choice = null; _question = null; c.TrySetResult(DuplicateChoice.Cancel); }
        }
        _closed = true;
        if (ReferenceEquals(_s.Dialogs.EntryEditor, _myEditor)) _s.Dialogs.EntryEditor = _prevEditor;
        if (ReferenceEquals(_s.Dialogs.Duplicate, _myDuplicate)) _s.Dialogs.Duplicate = _prevDuplicate;
    }
}
