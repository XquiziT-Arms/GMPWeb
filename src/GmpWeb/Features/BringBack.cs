// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>Extras ▸ Bring back changes… (GMP's MainWindowViewModel.BringBackAsync and BringBackWindow): the other
/// copy's folder (GMP's GRTMultiPlatform folder on a USB stick, or its UserData folder) is a browser folder pick standing in
/// for GMP's folder dialog; the page sends its UserData and Loads files with their write times (js/extras.js leaves the
/// program and Gordon's database at home), kept in a temporary folder while the dialog is open. GMP's BringBack.Plan lists
/// what that copy added or changed with GMP's ticks, Bring back runs GMP's BringBack.Apply into this server's user folder,
/// BNP1 store and loads folder, and GMP's done / failed text is the dialog's last content. GMP's alerts (not found, nothing
/// to bring back, unreadable) are the dialog's error under the pick button.</summary>
public sealed class BringBackTool(AppState app) : ITool
{
    string? _dir;                 // the uploaded copy (deleted when the dialog closes)
    BringBackViewModel? _vm;
    string? _done;

    public static void Map(AppState st) => st.Tools.Register("bring-back", c => new BringBackTool(c.App));

    /// <summary>POST /api/bring-back/reads: of a folder pick's relative paths ("picked/…"), the indexes of the files GMP's
    /// BringBack reads (BringBack.Reads); js/extras.js uploads only those, so the program and Gordon's database stay home.</summary>
    public static void MapReads(RouteGroupBuilder api) =>
        api.MapPost("/bring-back/reads", (BringBackReadsRequest r) => Results.Json(new { keep = BringBack.Reads(r.Paths ?? []) }));

    static string S(string key) => Strings.Plain(key);

    public string Title => S("BringBack_Title");
    public bool Wide => _vm != null && _done == null;
    public IReadOnlyCollection<string> Uploads => ["pick"];
    public IReadOnlyCollection<string> FolderUploads => ["pick"];

    public IReadOnlyList<ToolRow> Rows()
    {
        if (_done != null) return [ToolRow.Note(_done)];
        if (_vm == null) return [ToolRow.Note(S("BringBack_Pick"))];
        return
        [
            ToolRow.Heading(_vm.From),
            ToolRow.Note(S("BringBack_Descr")),
            ToolRow.Table("rows", [S("BringBack_What"), S("BringBack_Name"), S("BringBack_Change")],
                _vm.Rows.Select(r => (IReadOnlyList<string>)[r.What, r.Name, r.Change]).ToList(),
                checks: _vm.Rows.Select(r => (bool?)r.Bring).ToList()),
        ];
    }

    public IReadOnlyList<ToolAction> Actions() => _done != null
        ? [new("close", S("Ok"), true, Default: true)]
        : _vm == null
            ? [new("pick", S("Cmd_BringBack"), true, Upload: "", Folder: true), new("close", S("Cancel"))]
            : [new("all", S("BringBack_All")), new("none", S("BringBack_None")),
               new("close", S("Cancel")), new("bring", S("BringBack_Bring"), true, _vm.CanBring, Default: true)];

    public void Set(string key, ToolInput input)
    {
        if (key == "rows" && _vm != null && _done == null && input.Choice is int i && i >= 0 && i < _vm.Rows.Count && input.Checked is bool on)
            _vm.Rows[i].Bring = on;
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public Task<ToolResult> DoAsync(string action, string? data)
    {
        switch (action)
        {
            case "pick" when data != null && _vm == null:
                Pick(data);
                return Task.FromResult(ToolResult.Stay);
            case "all" when _vm != null:
                _vm.AllCommand.Execute(null);
                return Task.FromResult(ToolResult.Stay);
            case "none" when _vm != null:
                _vm.NoneCommand.Execute(null);
                return Task.FromResult(ToolResult.Stay);
            case "bring" when _vm is { CanBring: true } && _done == null:
                Bring(_vm);
                return Task.FromResult(ToolResult.Stay);
            default:
                return Task.FromResult(ToolResult.Cancel);
        }
    }

    /// <summary>GMP's BringBackAsync up to the window: Find, Plan, and its alerts as the dialog's error (the pick stays).</summary>
    void Pick(string uploaded)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(uploaded));
        var dir = Path.Combine(Path.GetTempPath(), "gmpweb-bringback-" + Guid.NewGuid().ToString("N"));
        Directory.Move(uploaded, dir);   // the upload's folder goes when the request ends
        var keep = false;
        try
        {
            var from = BringBack.Find(dir);
            // the upload is a copy, so GMP's BringBack_Same (this copy's own folder) can't happen here
            if (from == null) throw new ToolError(Strings.Format("BringBack_NotFound", name));
            IReadOnlyList<BringBackItem> items;
            try { items = BringBack.Plan(from, app.User, app.Opts.Loads, app.Bnp1); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            { throw new ToolError(Strings.Format("BringBack_Unreadable", e.Message)); }
            if (items.Count == 0) throw new ToolError(Strings.Format("BringBack_Nothing", name));
            _vm = new BringBackViewModel(name, items);
            _dir = dir;
            keep = true;
        }
        finally { if (!keep) Drop(dir); }
    }

    /// <summary>GMP's BringBack.Apply and its done alert, with the failed lines.</summary>
    void Bring(BringBackViewModel vm)
    {
        var result = BringBack.Apply(vm.Chosen, app.User, app.Bnp1);
        var done = Strings.Format("BringBack_Done", result.Entries, result.Files);
        if (result.Failed.Count > 0) done += "\n\n" + Strings.Format("BringBack_Failed", string.Join("\n", result.Failed));
        _done = done;
        Close();
    }

    public void Close()
    {
        if (_dir != null) Drop(_dir);
        _dir = null;
    }

    static void Drop(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public record BringBackReadsRequest(IReadOnlyList<string>? Paths);
