// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core.Report;

namespace GmpWeb.Features;

/// <summary>The report window's "Edit this Page": GMP's PageEditWindow (GRT's DokuTextEditWin) as a tool dialog on GMP's
/// PageEditViewModel over a report view of the open load. One monospace box with the page's DokuWiki text; Restore
/// original (drops the user's copy of a shipped page after GMP's question; the template note has none), Save (the
/// user's copy, or the load's template note = one undo step and the load reloads) and Cancel, which asks GMP's Save /
/// Don't save / Cancel when the text changed; ✕ / Escape are Cancel like GMP's window Closing. GMP's questions are a bar
/// in the dialog like the Report Designer's, GMP's error boxes come back as notices and the editor stays open, as in GMP.
/// </summary>
public sealed class PageEditTool : ITool
{
    readonly LoadSession _s;
    readonly ReportViewModel _report;
    readonly PageEditViewModel _vm;
    (string Text, IReadOnlyList<ToolAction> Choices)? _question;
    string? _pending;
    SaveChoice? _answer;
    bool _confirmed;

    public static void Map(AppState st) => st.Tools.Register("page-edit", c => new PageEditTool(c));

    PageEditTool(ToolContext c)
    {
        _s = c.Session ?? throw new ToolError("The page editor needs an open load.");
        var pages = ReportPages.Default();
        _report = new ReportViewModel(_s.Vm, pages);
        _report.CurrentId = pages.Normalize(c.Arg("page") ?? "");
        _report.Refresh();
        _vm = new PageEditViewModel(_report);
    }

    static string S(string key) => Strings.Plain(key);

    public string Title => _vm.Title;
    public bool Wide => true;   // GMP's 820 px window
    /// <summary>✕ / Escape = GMP's PageEditWindow.OnClosing: Cancel with its unsaved question; while that shows, its Cancel.</summary>
    public string? CloseAction => _question != null ? "q-cancel" : "cancel";

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>();
        if (_question is { } q) rows.Add(ToolRow.Note(q.Text, "warn"));
        rows.Add(ToolRow.TextArea("text", "", _vm.Text, "edit:pedit"));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions()
    {
        if (_question is { } q) return [.. q.Choices, new("q-cancel", S("Cancel"))];
        var list = new List<ToolAction>();
        if (_vm.ShowRestore) list.Add(new("restore", S("PageEdit_Restore"), Enabled: _vm.CanRestore));
        list.Add(new("save", S("Editor_Save"), true));
        list.Add(new("cancel", S("Cancel")));
        return list;
    }

    public void Set(string key, ToolInput input)
    {
        if (key == "text") _vm.Text = input.Text ?? "";
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (_question != null)
        {
            // the answer to GMP's question: the interrupted action runs again with it
            _question = null;
            var pending = _pending;
            _pending = null;
            switch (action)
            {
                case "q-save": _answer = SaveChoice.Save; break;
                case "q-discard": _answer = SaveChoice.Discard; break;
                case "q-yes": _confirmed = true; break;
                default: return ToolResult.Stay;
            }
            return pending == null ? ToolResult.Stay : await RunAsync(pending);
        }
        return await RunAsync(action);
    }

    async Task<ToolResult> RunAsync(string action)
    {
        var dirty = _vm.IsDirty;
        bool close;
        switch (action)
        {
            case "save": close = await _vm.SaveAsync(); break;
            case "restore": _pending = action; close = await WithQuestions(_vm.RestoreAsync); break;
            case "cancel": _pending = action; close = await WithQuestions(_vm.CanCloseAsync); break;
            default: throw new ToolError($"Unknown action {action}.");
        }
        if (_question != null) return ToolResult.Stay;
        _pending = null;
        _answer = null;
        _confirmed = false;
        // a saved template note is the load's own change (GMP's SetNoteText): the load screen follows it
        var saved = dirty && !_vm.IsDirty;
        var r = close ? new ToolResult(Close: true, Reload: saved && _report.IsTemplatePage) : ToolResult.Stay;
        return Extras.WithNotices(_s, r);
    }

    /// <summary>Runs a view-model call whose questions (GMP's AskSavePageAsync / ConfirmAsync on the load's dialogs) become
    /// the dialog's bar: without an answer the question is kept and the call cancelled; the answer runs the call again
    /// and is used once. The slots are the session's, so they are set for the call only.</summary>
    async Task<bool> WithQuestions(Func<Task<bool>> run)
    {
        var d = _s.Dialogs;
        var (page, confirm) = (d.PageChanged, d.Confirm);
        d.PageChanged = name =>
        {
            if (_answer is { } a) { _answer = null; return a; }
            _question = (Strings.Format("PageEdit_SaveChanges", name), [new("q-save", S("Prompt_Save"), true, Default: true), new("q-discard", S("Prompt_DontSave"))]);
            return SaveChoice.Cancel;
        };
        d.Confirm = (text, title) =>
        {
            if (_confirmed) { _confirmed = false; return Task.FromResult(true); }
            _question = (text, [new("q-yes", title, true, Default: true)]);
            return Task.FromResult(false);
        };
        try { return await run(); }
        finally { d.PageChanged = page; d.Confirm = confirm; }
    }

    public void Close() => _report.Detach();
}
