// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;

namespace GmpWeb;

/// <summary>Kolbe powders ▸ Import… of a User lines file as GMP's ImportUserLinesWindow: the lines that are new or
/// differ, each with a tick, Tick all / Tick none / Cancel / Import. GMP's ImportCommand asks the dialog proxy for the window;
/// the Kolbe powders list answers by opening this dialog over itself, and the command waits until it closes.</summary>
public sealed class ImportUserLinesTool : ITool
{
    readonly Bnp1PowdersTool _parent;
    readonly ImportUserLinesViewModel _vm;
    bool _import;

    public static void Map(AppState st) => st.Tools.Register("import-user-lines", c =>
        c.App.Tools.Find(c.Arg("tool") ?? "") is Bnp1PowdersTool { ImportList: { } vm } parent
            ? new ImportUserLinesTool(parent, vm)
            : new NoFile());

    /// <summary>Opened on its own, not from Kolbe powders ▸ Import… (or after its list closed): there is no file to show, so
    /// GMP's Import… tip says what it takes, as Auto Fit's message does.</summary>
    sealed class NoFile : ITool
    {
        public string Title => S("Bnp1List_ImportUserTitle");
        public IReadOnlyList<ToolRow> Rows() => [ToolRow.Note(S("Bnp1List_ImportTip"))];
        public IReadOnlyList<ToolAction> Actions() => [new("close", S("Obt_Close"), Default: true)];
        public void Set(string key, ToolInput input) { }
        public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);
    }

    ImportUserLinesTool(Bnp1PowdersTool parent, ImportUserLinesViewModel vm) => (_parent, _vm) = (parent, vm);

    static string S(string key) => Strings.Plain(key);

    public string Title => S("Bnp1List_ImportUserTitle");
    public bool Wide => true;
    /// <summary>✕ / Escape run Cancel, so the list under this dialog is read again only once its command has the answer.</summary>
    public string? CloseAction => "close";

    public IReadOnlyList<ToolRow> Rows() =>
    [
        ToolRow.Heading(_vm.From),
        ToolRow.Note(S("Bnp1List_ImportUserDescr")),
        ToolRow.Table("rows", [S("BringBack_Powder"), S("BringBack_Name"), "Ba", S("BringBack_Change")],
            _vm.Rows.Select(r => (IReadOnlyList<string>)[r.Powder, r.Name, r.Value, r.Change]).ToList(),
            checks: _vm.Rows.Select(r => (bool?)r.Bring).ToList()),
    ];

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

    public Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "all":
                _vm.AllCommand.Execute(null);
                return Task.FromResult(ToolResult.Stay);
            case "none":
                _vm.NoneCommand.Execute(null);
                return Task.FromResult(ToolResult.Stay);
            case "import":
                if (!_vm.CanImport) return Task.FromResult(ToolResult.Stay);
                _import = true;
                return Task.FromResult(ToolResult.Cancel);   // closes; the list's command writes the ticked lines
            default:   // Cancel / ✕ / Escape: nothing comes in
                return Task.FromResult(ToolResult.Cancel);
        }
    }

    public void Close() => _parent.ImportListClosed(_vm, _import);
}
