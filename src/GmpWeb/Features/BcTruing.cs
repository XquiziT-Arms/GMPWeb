// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using Grt.App;
using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>The Ballistic calculator's True the BC… as GMP 1.1.79's BcTruingWindow: GMP's BallisticViewModel.TrueBcAsync
/// builds the BcTruingViewModel on the calculator's shot and asks the dialog proxy to show it; the calculator tool answers by
/// opening this dialog over itself and the command waits until it closes. GMP's window: the bullet, the intro, speeds or drops
/// (radio buttons, here a choice), G1 or G7, the drops' unit, the hint, six lines of distance / measured value / calculated,
/// Calculate (IsDefault), the found BC with the load's own BC and the average miss, why none was found, "also add a copy to my
/// projectiles", then Cancel / Keep in load. Keep in load hands the BC back to GMP's command, which keeps it in the load (and
/// adds the copy) and flies it in the calculator; the page reloads the load.</summary>
sealed class BcTruingTool : ITool
{
    readonly BallisticTool _parent;
    readonly LoadSession _s;
    readonly BcTruingViewModel _vm;

    public static void Map(AppState st) => st.Tools.Register("bc-truing", c =>
    {
        if (c.App.Tools.Find(c.Arg("tool") ?? "") is BallisticTool { Truing: { } asked } parent)
            return new BcTruingTool(parent, c.Load, asked);
        // Opened on its own (not from the calculator's button): GMP's True the BC… over a fresh calculator of the load, as the
        // button would; GMP asks for the window before its first await, so the answer is known here
        var ballistic = new BallisticTool(c.App, c.Load);
        c.Load.Dialogs.Notices.Clear();
        ballistic.BeginTruing();
        if (ballistic.Truing is { } vm) return new BcTruingTool(ballistic, c.Load, vm);
        throw new ToolError(Strings.Plain("BcTruing_ShotInvalid"));
    });

    BcTruingTool(BallisticTool parent, LoadSession s, BcTruingViewModel vm) => (_parent, _s, _vm) = (parent, s, vm);

    public string Title => Strings.Plain("BcTruing_Title");
    public bool Wide => true;
    public bool Busy => _vm.Busy;
    public string? Help => "doku:ballisticcalculator";   // GMP's Help.Topic: BallisticWindow or BcTruingWindow

    static string S(string key) => Strings.Plain(key);

    public IReadOnlyList<ToolRow> Rows()
    {
        // GMP's ScaledGrid 40,150,150,150: the line number, the two boxes and the calculated value (app.css .tgroup.cbct)
        const string g = "bct:bct";
        var rows = new List<ToolRow>();
        if (_vm.Bullet.Length > 0) rows.Add(ToolRow.Note(_vm.Bullet, "strong"));
        rows.Add(ToolRow.Note(S("BcTruing_Intro")));
        rows.Add(ToolRow.Select("method", S("BcTruing_Speeds") + " / " + S("BcTruing_Drops"),
            [S("BcTruing_Speeds"), S("BcTruing_Drops")], _vm.UseSpeeds ? 0 : 1, readOnly: _vm.Busy));
        rows.Add(ToolRow.Select("model", Extras.Trim(S("Ballistic_DragModel")), [S("Ballistic_G1"), S("Ballistic_G7")], _vm.UseG7 ? 1 : 0,
            readOnly: _vm.Busy));
        if (_vm.UseDrops)
            rows.Add(ToolRow.Select("dropUnit", S("BcTruing_DropUnit"), _vm.DropUnits.Select(u => u.Text).ToList(),
                _vm.DropUnits.ToList().IndexOf(_vm.DropUnit), readOnly: _vm.Busy));
        rows.Add(ToolRow.Note(_vm.Hint, "dim"));
        string distance = S("BcTruing_DistanceName"), value = S("BcTruing_ValueName"), calculated = S("BcTruing_Calculated");
        rows.AddRange([ToolRow.Note("#", "pcdhead", g), ToolRow.Note(_vm.RangeHeader, "pcdhead", g),
            ToolRow.Note(_vm.ValueHeader, "pcdhead", g), ToolRow.Note(calculated, "pcdhead", g)]);
        for (int i = 0; i < _vm.Lines.Count; i++)
        {
            var l = _vm.Lines[i];
            string n = (i + 1).ToString(CultureInfo.InvariantCulture);
            rows.Add(ToolRow.Note(n, "pcdnum", g));
            rows.Add(ToolRow.Input($"r{i}", $"{n} {distance}", l.Range, readOnly: _vm.Busy, group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Input($"v{i}", $"{n} {value}", l.Value, readOnly: _vm.Busy, group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Info($"{n} {calculated}", l.Calculated, group: g, tone: "pcdcell"));
        }
        if (_vm.ResultText.Length > 0)
            foreach (var line in _vm.ResultText.Split('\n')) rows.Add(ToolRow.Note(line, "strong"));
        if (_vm.Message.Length > 0) rows.Add(ToolRow.Note(_vm.Message, "err"));
        if (_vm.CanAddToUserDb) rows.Add(ToolRow.Check("addUser", S("BcTruing_AddUser"), _vm.AddToUserDb, readOnly: _vm.Busy));
        return rows;
    }

    /// <summary>GMP's Calculate (in the window, its IsDefault button) and its footer's Cancel / Keep in load (CanKeep).</summary>
    public IReadOnlyList<ToolAction> Actions() =>
    [
        new("cancel", S("Cancel")),
        new("calculate", S("BcTruing_Calculate"), Enabled: !_vm.Busy && _vm.CalculateCommand.CanExecute(null), Default: true),
        new("keep", S("BcTruing_Keep"), true, _vm.CanKeep),
    ];

    public void Set(string key, ToolInput input)
    {
        if (_vm.Busy) throw new ToolError("Wait for the calculation to finish.");
        if (key.Length > 1 && key[0] is 'r' or 'v'
            && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < _vm.Lines.Count)
        {
            if (key[0] == 'r') _vm.Lines[i].Range = input.Text ?? "";
            else _vm.Lines[i].Value = input.Text ?? "";
            return;
        }
        switch (key)
        {
            case "method" when input.Choice is { } m && m is 0 or 1: _vm.UseSpeeds = m == 0; break;
            case "model" when input.Choice is { } m && m is 0 or 1: _vm.UseG7 = m == 1; break;
            case "dropUnit" when input.Choice is { } u && u >= 0 && u < _vm.DropUnits.Count: _vm.DropUnit = _vm.DropUnits[u]; break;
            case "addUser" when input.Checked is { } on: _vm.AddToUserDb = on; break;
        }
    }

    public async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "calculate":
                // GMP's fit runs on the pool (Task.Run); its result comes back under the load's gate
                if (!_vm.Busy) await _vm.CalculateCommand.ExecuteAsync(null);
                return ToolResult.Stay;
            case "keep":
                if (!_vm.CanKeep) return ToolResult.Stay;
                _parent.TruingClosed(_vm, true);
                await _parent.TruingRunAsync();   // GMP's SaveTrued: the load keeps the BC (the user DB copy's note comes as a notice)
                return Extras.WithNotices(_s, ToolResult.Done);
            default:   // Cancel / ✕: nothing is kept
                _parent.TruingClosed(_vm, false);
                return ToolResult.Cancel;
        }
    }

    /// <summary>GMP's window closing any way: the calculator's command goes on, keeping nothing unless Keep in load was pressed.</summary>
    public void Close() => _parent.TruingClosed(_vm, false);
}
