// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>Projectile Database ▸ Import… of a QuickLOAD bullet list (.bul) as GMP 1.1.27's ImportBulletListWindow: the
/// file's bullets with the values GMP will use, each with a tick (new ones ticked), Tick all / Tick none / Cancel / Import.
/// GMP's ImportCommand asks the dialog proxy for the window; the database window answers by opening this dialog over itself,
/// and the command waits until Import or Cancel. With several .bul files the next one's list comes into this dialog.
/// GMP 1.1.29: the same window over the Caliber Database for a QuickLOAD caliber list (.vol), with its own title and headers.</summary>
sealed class ImportBulletListTool : ITool
{
    readonly UserDbTool _parent;
    ImportBulletListViewModel _vm;
    bool _answered;

    /// <summary>Over the Projectile Database whose Import… asked for it; opened on its own (or after the list was answered)
    /// there is no file to show, so the window's description says what it is for, as the Kolbe list's import does.</summary>
    public static ITool Open(UserDbTool? parent) =>
        parent?.HasBulletList == true ? new ImportBulletListTool(parent) : new NoFile();

    sealed class NoFile : ITool
    {
        public string Title => S("BulletList_Title");
        public IReadOnlyList<ToolRow> Rows() => [ToolRow.Note(S("BulletList_Descr"))];
        public IReadOnlyList<ToolAction> Actions() => [new("close", S("Obt_Close"), Default: true)];
        public void Set(string key, ToolInput input) { }
        public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);
    }

    ImportBulletListTool(UserDbTool parent)
    {
        _parent = parent;
        _vm = parent.TakeBulletList();
    }

    static string S(string key) => Strings.Plain(key);

    public string Title => _vm.Title;   // GMP 1.1.29: the bullet or the caliber list's (Caliber Database ▸ Import… of a .vol)
    public bool Wide => true;   // GMP's 980 px window
    /// <summary>✕ / Escape run Cancel, as GMP's IsCancel button (Cancel ends the import of the remaining lists).</summary>
    public string? CloseAction => "close";

    public IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow> { ToolRow.Heading(_vm.From), ToolRow.Note(_vm.Descr) };
        if (_vm.HasLeftOut) rows.Add(ToolRow.Note(_vm.LeftOut));
        rows.Add(ToolRow.Table("rows", [S("BringBack_Name"), _vm.CaliberHeader, _vm.ValuesHeader, S("BringBack_Change")],
            _vm.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Caliber, r.Values, r.Status]).ToList(),
            checks: _vm.Rows.Select(r => (bool?)r.Bring).ToList()));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("all", S("BringBack_All")), new("none", S("BringBack_None")),
        new("close", S("Cancel")), new("import", S("Meas_Import"), true, _vm.CanImport, Default: true),
    ];

    public void Set(string key, ToolInput input)
    {
        if (key == "rows" && input.Choice is int i && i >= 0 && i < _vm.Rows.Count && input.Checked is bool on)
            _vm.Rows[i].Bring = on;
    }

    public async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "all":
                _vm.AllCommand.Execute(null);
                return ToolResult.Stay;
            case "none":
                _vm.NoneCommand.Execute(null);
                return ToolResult.Stay;
            case "import":
            case "close":   // Cancel / ✕ / Escape: nothing comes in, the rest of the import stops
            {
                if (action == "import" && !_vm.CanImport) return ToolResult.Stay;
                _answered = true;
                var (next, message) = await _parent.AnswerBulletListAsync(action == "import");
                if (next == null) return ToolResult.Cancel with { Message = message };
                _vm = next;   // the next .bul file's list
                _answered = false;
                return ToolResult.Stay with { Message = message };
            }
            default:
                return ToolResult.Stay;
        }
    }

    /// <summary>Closed without an answer (the window under it closed, the page went away): GMP's list cancelled. A failure of
    /// GMP's command after it goes into the window's notices.</summary>
    public void Close()
    {
        if (_answered) return;
        _answered = true;
        _parent.AnswerBulletListAsync(false).ContinueWith(t =>
        {
            _parent.Dialogs.Notice(t.Exception!.InnerException?.Message ?? t.Exception.Message);
        }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
