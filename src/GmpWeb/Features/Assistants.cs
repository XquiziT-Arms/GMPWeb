// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb.Features;

/// <summary>GMP's ★ assistants, ⓘ info windows and ✎ editors on a load's fields, as tool dialogs (Tools.cs) over
/// GMP's own view models: the page shows the rows, the view model does the arithmetic and writes the load.</summary>
public static class Assistants
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        var t = st.Tools;
        t.Register("powder-mass", c => new PowderMassTool(c.Load));
        t.Register("initial-pressure", c => new InitialPressureTool(c.Load));
        t.Register("tail", c => new TailTool(c.Load));
        t.Register("ladder-steps", c => new LadderStepsTool(c.Load));
        t.Register("aeff", c => new AeffTool(c.Load));
        t.Register("pt", c => new PtTool(c.Load));
        t.Register("pcd", c => new PcdTool(c.Load));
        t.Register("leakage", c => new LeakageTool(c.Load));
        t.Register("ubcs", c => new UbcsTool(c.App, c.Load));
        t.Register("info-friction", _ => new TextTool(Strings.Plain("InfoFriction_Title"), Strings.Plain("InfoFriction_Descr")));
        t.Register("info-material", _ => new InfoMaterialTool());
    }

    internal static FieldViewModel Field(LoadSession s, string section, string name) =>
        s.Vm.Groups.SelectMany(g => g.Fields).Single(f => f.Def.Section == section && f.Def.Name == name);

    internal static string S(string key) => Strings.Plain(key);
    internal static string Html(string? s) => WebUtility.HtmlEncode(s ?? "");
    internal static string N(double v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);
    /// <summary>GMP's **bold** spans as HTML.</summary>
    internal static string Rich(string text) => Regex.Replace(Html(text), @"\*\*(.+?)\*\*", "<b>$1</b>").Replace("\n", "<br>");
    /// <summary>GMP's **bold** marks dropped (a plain note).</summary>
    internal static string Plain(string text) => text.Replace("**", "");
}

/// <summary>An OK / Cancel dialog over one of GMP's assistant view models: OK applies and reloads the load; a
/// refusal (red box, locked load) keeps the dialog open with the reason.</summary>
abstract class AssistTool : ITool
{
    public abstract string Title { get; }
    public virtual bool Wide => false;
    /// <summary>GMP's Help.Topic of the assistant's window (F1); null = the start page.</summary>
    public virtual string? Help => null;
    public abstract IReadOnlyList<ToolRow> Rows();
    protected virtual bool CanOk => true;
    protected virtual string OkLabel => Strings.Plain("Ok");
    public virtual IReadOnlyList<ToolAction> Actions() => [new("ok", OkLabel, true, CanOk, Default: true), new("cancel", Strings.Plain("Cancel"))];
    public virtual void Set(string key, ToolInput input) { }
    public virtual Task<ToolResult> DoAsync(string action) => Task.FromResult(action == "ok" ? Ok() : ToolResult.Cancel);
    /// <summary>The OK button: Done when the load was written; a ToolError keeps the dialog open.</summary>
    protected virtual ToolResult Ok() => ToolResult.Cancel;

    protected static string Text(ToolInput i) => i.Text ?? "";
    protected static int Choice(ToolInput i) => i.Choice ?? -1;
    protected static ToolResult Applied(bool ok, string? error) =>
        ok ? ToolResult.Done : throw new ToolError(error ?? "Check the red boxes.");
    /// <summary>The mark on a red box.</summary>
    protected static string? Bad(bool valid) => valid ? null : "Check this value.";
    /// <summary>The mark on a red box, but not on one still empty.</summary>
    protected static string? Bad(bool valid, string text) => valid || text.Length == 0 ? null : "Check this value.";
}

/// <summary>★ on Powder mass: GMP's Assist - Propellant Mass (a charge search for the targets).</summary>
sealed class PowderMassTool : AssistTool
{
    readonly PowderMassViewModel _vm;

    public PowderMassTool(LoadSession s) =>
        _vm = new PowderMassViewModel(Assistants.Field(s, "propellant", "mc"), s.Document, s.Vm.ModelSettings, s.Vm.Outcome)
        { SettingsSource = () => s.Vm.ModelSettings };   // The load's own model when it has one

    public override string Title => Strings.Plain("Assist_Mc_Title");
    public override string? Help => "doku:assist-powdermass";

    public override IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.S("Assist_Mc_Intro")),
            ToolRow.Note(Assistants.S("Assist_Mc_Warning"), "warn"),
            ToolRow.Note(Assistants.S("Assist_Mc_Method"), "dim"),
        };
        for (int i = 0; i < _vm.Rows.Count; i++)
        {
            var r = _vm.Rows[i];
            rows.Add(ToolRow.Input($"t{i}", r.IsReached ? r.Label + " ✓" : r.Label, r.Text, r.Unit, r.IsInvalid ? "Not a number." : null,
                r.IsReached ? "This target was reached." : null));
            rows.Add(ToolRow.Button(Assistants.S("Assist_Mc_TakeCurrent"), $"take{i}", $"r{i}"));
            rows.Add(ToolRow.Button(Assistants.S("Assist_Mc_Clear"), $"clear{i}", $"r{i}"));
        }
        if (_vm.PmaxMinus15Command.CanExecute(null))
        {
            rows.Add(ToolRow.Button(Assistants.S("Assist_Mc_Pmax15"), "pmax15", "pmax"));
            rows.Add(ToolRow.Button(Assistants.S("Assist_Mc_Pmax25"), "pmax25", "pmax"));
        }
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel, "dim"));
        rows.Add(ToolRow.Info(Assistants.S("Assist_Mc_Result"), _vm.ResultText ?? ""));
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    public override IReadOnlyList<ToolAction> Actions() =>
    [
        new("calculate", Assistants.S("Assist_Mc_Calculate"), false, _vm.CalculateCommand.CanExecute(null)),
        new("apply", Assistants.S("Assist_Mc_Apply"), true, _vm.HasResult, Default: true),
        new("cancel", Strings.Plain("Cancel")),
    ];

    public override void Set(string key, ToolInput input)
    {
        if (key.StartsWith('t') && int.TryParse(key[1..], out int i) && i < _vm.Rows.Count) _vm.Rows[i].Text = Text(input);
    }

    public override async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "calculate":
                if (!_vm.CalculateCommand.CanExecute(null)) throw new ToolError(Assistants.S("Assist_Mc_NoTarget"));
                await _vm.CalculateCommand.ExecuteAsync(null);
                return ToolResult.Stay;
            case "apply": return Applied(_vm.Apply(), _vm.Error);
            case "pmax15": _vm.PmaxMinus15Command.Execute(null); return ToolResult.Stay;
            case "pmax25": _vm.PmaxMinus25Command.Execute(null); return ToolResult.Stay;
            case var a when a.StartsWith("take") && int.TryParse(a[4..], out int i): _vm.Rows[i].TakeCurrentCommand.Execute(null); return ToolResult.Stay;
            case var a when a.StartsWith("clear") && int.TryParse(a[5..], out int i): _vm.Rows[i].ClearCommand.Execute(null); return ToolResult.Stay;
            default: return ToolResult.Cancel;
        }
    }
}

/// <summary>★ on Initial pressure: GMP's Assist - Initial Pressure (projectile start pressure + primer).</summary>
sealed class InitialPressureTool(LoadSession s) : AssistTool
{
    readonly InitialPressureViewModel _vm = new(Assistants.Field(s, "caliber", "ps"), Assistants.Field(s, "projectile", "gpressure"), s.Document);

    public override string Title => Strings.Plain("Assist_Ps_Title");
    public override string? Help => "doku:assist-initialpressure";

    static IReadOnlyList<string> Opt(IEnumerable<string> list) => [Assistants.S("Assist_Ps_Select"), .. list];

    public override IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.Plain(Assistants.S("Assist_Ps_Descr"))),
            ToolRow.Info(Assistants.S("Assist_Ps_BaseValue"), _vm.BaseValueText, _vm.Unit),
            ToolRow.Select("caliber", Assistants.S("Assist_Ps_CaliberType"), Opt(_vm.Calibers), _vm.CaliberIndex + 1),
            ToolRow.Select("projectile", Assistants.S("Assist_Ps_ProjectileType"), Opt(_vm.Projectiles), _vm.ProjectileIndex + 1, "p"),
            ToolRow.Input("projectileText", "", _vm.ProjectileText, _vm.Unit, group: "p"),
            ToolRow.Select("primer", Assistants.S("Assist_Ps_PrimerType"), Opt(_vm.Primers), _vm.PrimerIndex + 1, "q"),
            ToolRow.Input("primerText", "", _vm.PrimerText, _vm.Unit, group: "q"),
            ToolRow.Input("result", Assistants.S("Assist_Ps_Result"), _vm.ResultText, _vm.Unit, Bad(_vm.CanApply, _vm.ResultText)),
        };
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    protected override bool CanOk => _vm.CanApply;

    public override void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "caliber": _vm.CaliberIndex = Choice(input) - 1; break;
            case "projectile": _vm.ProjectileIndex = Choice(input) - 1; break;
            case "primer": _vm.PrimerIndex = Choice(input) - 1; break;
            case "projectileText": _vm.ProjectileText = Text(input); break;
            case "primerText": _vm.PrimerText = Text(input); break;
            case "result": _vm.ResultText = Text(input); break;
        }
    }

    protected override ToolResult Ok() => Applied(_vm.Apply(), _vm.Error);
}

/// <summary>★ on Tail type: GMP's Assist - Projectile tail (flat, hollow, round hollow, boat tail).</summary>
sealed class TailTool : AssistTool
{
    readonly TailViewModel _vm;
    readonly string _typeLabel;

    public TailTool(LoadSession s) : this(new TailViewModel(Assistants.Field(s, "projectile", "gTailType"), Assistants.Field(s, "projectile", "gtailh"),
        Assistants.Field(s, "projectile", "gTailDiaA"), Assistants.Field(s, "projectile", "gTailDiaB")), Assistants.Field(s, "projectile", "gTailType").Label) { }

    /// <summary>GMP's own assistant (ShowTailAsync from the database entry editor's ★), over that editor's fields.</summary>
    public TailTool(TailViewModel vm, string typeLabel)
    {
        _vm = vm;
        _typeLabel = typeLabel;
    }

    static readonly string[] Cards = ["Flatbase", "Hollowbase", "HollowbaseRound", "Boattail"];

    public override string Title => Strings.Plain("Assist_Tail_Title");
    public override string? Help => "doku:assist-projectile-tail";

    public override IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.S("Assist_Tail_Descr")),
            ToolRow.Select("card", _typeLabel, Cards.Select(c => Assistants.S("Assist_Tail_" + c)).ToList(), _vm.CardIndex),
            ToolRow.Svg(Picture()),
        };
        if (_vm.UsesL) rows.Add(ToolRow.Input("l", Assistants.S("Assist_Tail_L"), _vm.LText, _vm.Unit, Bad(_vm.LValid)));
        if (_vm.UsesA) rows.Add(ToolRow.Input("a", Assistants.S("Assist_Tail_A"), _vm.AText, _vm.Unit, Bad(_vm.AValid)));
        if (_vm.UsesB) rows.Add(ToolRow.Input("b", Assistants.S("Assist_Tail_B"), _vm.BText, _vm.Unit, Bad(_vm.BValid)));
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    /// <summary>A schematic of the chosen tail: the bullet's base at the bottom, L the tail's length, A and B the diameters.</summary>
    string Picture()
    {
        var sb = new StringBuilder("<svg viewBox=\"0 0 200 120\" width=\"200\" height=\"120\" font-size=\"11\" fill=\"none\" stroke=\"currentColor\">");
        // body: the lower part of a bullet, 100 wide, from y=10 to y=80; the tail below to y=110
        switch (_vm.Card)
        {
            case TailCard.Flatbase:
                sb.Append("<path d=\"M50 10 V110 H150 V10\"/>");
                break;
            case TailCard.Hollowbase:
                sb.Append("<path d=\"M50 10 V110 H75 V75 H125 V110 H150 V10\"/>");
                sb.Append("<path d=\"M75 92 H125\" marker-start=\"url(#a)\" stroke-dasharray=\"2 2\"/><text x=\"100\" y=\"88\" text-anchor=\"middle\" fill=\"currentColor\" stroke=\"none\">A</text>");
                sb.Append("<path d=\"M160 75 V110\" stroke-dasharray=\"2 2\"/><text x=\"165\" y=\"95\" fill=\"currentColor\" stroke=\"none\">L</text>");
                break;
            case TailCard.HollowbaseRound:
                sb.Append("<path d=\"M50 10 V110 H75 A25 25 0 0 1 125 110 H150 V10\"/>");
                sb.Append("<path d=\"M75 92 H125\" stroke-dasharray=\"2 2\"/><text x=\"100\" y=\"88\" text-anchor=\"middle\" fill=\"currentColor\" stroke=\"none\">A</text>");
                sb.Append("<path d=\"M160 85 V110\" stroke-dasharray=\"2 2\"/><text x=\"165\" y=\"100\" fill=\"currentColor\" stroke=\"none\">L</text>");
                break;
            default:
                sb.Append("<path d=\"M50 10 V80 L65 110 H135 L150 80 V10\"/>");
                sb.Append("<path d=\"M50 72 H150\" stroke-dasharray=\"2 2\"/><text x=\"100\" y=\"68\" text-anchor=\"middle\" fill=\"currentColor\" stroke=\"none\">A</text>");
                sb.Append("<path d=\"M65 118 H135\" stroke-dasharray=\"2 2\"/><text x=\"100\" y=\"116\" text-anchor=\"middle\" fill=\"currentColor\" stroke=\"none\">B</text>");
                sb.Append("<path d=\"M160 80 V110\" stroke-dasharray=\"2 2\"/><text x=\"165\" y=\"98\" fill=\"currentColor\" stroke=\"none\">L</text>");
                break;
        }
        return sb.Append("</svg>").ToString();
    }

    protected override bool CanOk => _vm.CanApply;

    public override void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "card": _vm.CardIndex = Choice(input); break;
            case "l": _vm.LText = Text(input); break;
            case "a": _vm.AText = Text(input); break;
            case "b": _vm.BText = Text(input); break;
        }
    }

    protected override ToolResult Ok() => Applied(_vm.Apply(), _vm.Error);
}

/// <summary>★ on the ladder gap: GMP's Loading ladder steps (even steps, or a custom list of charges).</summary>
sealed class LadderStepsTool(LoadSession s) : AssistTool
{
    readonly LadderStepsViewModel _vm = new(s.Document, Assistants.Field(s, "propellant", "mc"), Assistants.Field(s, "propellant", "laddermc"));

    public override string Title => Strings.Plain("LadderSteps_Title");

    public override IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Select("mode", Assistants.S("LadderSteps_Gradation"), [Assistants.S("LadderSteps_Automatically"), Assistants.S("LadderSteps_Custom")], _vm.IsCustom ? 1 : 0),
            ToolRow.Info("1. " + _vm.Main.Label, _vm.Main.ChargeText, _vm.Unit),
        };
        if (_vm.IsCustom)
            for (int i = 0; i < _vm.Steps.Count; i++)
            {
                var r = _vm.Steps[i];
                rows.Add(ToolRow.Input($"gap{i}", $"{r.Number}. {r.Label}", r.GapText, _vm.Unit, group: $"s{i}"));
                rows.Add(ToolRow.Input($"charge{i}", Assistants.S("LadderSteps_Charge"), r.ChargeText, _vm.Unit, group: $"s{i}"));
            }
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    public override void Set(string key, ToolInput input)
    {
        if (key == "mode") _vm.IsCustom = Choice(input) == 1;
        else if (key.StartsWith("gap") && int.TryParse(key[3..], out int g) && g < _vm.Steps.Count) _vm.Steps[g].GapText = Text(input);
        else if (key.StartsWith("charge") && int.TryParse(key[6..], out int c) && c < _vm.Steps.Count) _vm.Steps[c].ChargeText = Text(input);
    }

    protected override ToolResult Ok() => Applied(_vm.Apply(), _vm.Error);
}

/// <summary>★ on Aeff and Extras ▸ Calculator for the eff. cross section: GMP's Assist - eff. cross section.</summary>
sealed class AeffTool(LoadSession s) : AssistTool
{
    readonly AeffViewModel _vm = new(s.Document, Assistants.Field(s, "caliber", "Aeff"), Assistants.Field(s, "caliber", "Dz"));

    public override string Title => Strings.Plain("Assist_Aeff_Title");
    public override string? Help => "doku:assist-aeffcalculator";

    public override IReadOnlyList<ToolRow> Rows()
    {
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.S("Assist_Aeff_Descr")),
            ToolRow.Select("shape", Assistants.S("Assist_Aeff_Shape"), _vm.Shapes, _vm.ShapeIndex),
            ToolRow.Input("z", Assistants.S("Assist_Aeff_Z"), _vm.ZText, _vm.LengthUnit, Bad(_vm.ZValid)),
            ToolRow.Input("f", Assistants.S("Assist_Aeff_F"), _vm.FText, _vm.LengthUnit, Bad(_vm.FValid)),
            ToolRow.Input("b", Assistants.S("Assist_Aeff_B"), _vm.BText, _vm.LengthUnit, Bad(_vm.BValid)),
            ToolRow.Input("n", Assistants.S("Assist_Aeff_N"), _vm.NText, null, Bad(_vm.NValid)),
            ToolRow.Info(Assistants.S("Assist_Aeff_Angle"), _vm.AngleText),
            ToolRow.Info(Assistants.S("Assist_Aeff_LandWidth"), _vm.LandWidthText, _vm.LengthUnit),
            ToolRow.Info(Assistants.S("Assist_Aeff_LandHeight"), _vm.LandHeightText, _vm.LengthUnit),
            ToolRow.Input("result", Assistants.S("Assist_Aeff_Result"), _vm.ResultText, _vm.AreaUnit, Bad(_vm.ResultValid)),
        };
        if (_vm.HasSpec) rows.Add(ToolRow.Note(_vm.SpecText!, "dim"));
        if (_vm.Picture is { } p) rows.Add(ToolRow.Svg(BoreSvg(p)));
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    /// <summary>The bore's cross section as GMP's BoreShapeView draws it: steel around, the hole dark with an orange edge.</summary>
    static string BoreSvg(BorePicture p)
    {
        var sb = new StringBuilder("<svg viewBox=\"-110 -110 220 220\" width=\"220\" height=\"220\"><rect x=\"-110\" y=\"-110\" width=\"220\" height=\"220\" fill=\"#7D7D7D\"/><path d=\"");
        for (int i = 0; i <= 360; i++)
        {
            double th = i * Math.PI / 180, r = 100 * BoreShapeView.Radius(p, th);
            sb.Append(i == 0 ? 'M' : 'L').Append(Assistants.N(r * Math.Cos(th))).Append(' ').Append(Assistants.N(-r * Math.Sin(th)));
        }
        return sb.Append("Z\" fill=\"#3A3A3A\" stroke=\"#F0962E\" stroke-width=\"2\"/></svg>").ToString();
    }

    protected override bool CanOk => _vm.CanApply;

    public override void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "shape": _vm.ShapeIndex = Choice(input); break;
            case "z": _vm.ZText = Text(input); break;
            case "f": _vm.FText = Text(input); break;
            case "b": _vm.BText = Text(input); break;
            case "n": _vm.NText = Text(input); break;
            case "result": _vm.ResultText = Text(input); break;
        }
    }

    protected override ToolResult Ok() => Applied(_vm.Apply(), _vm.Error);
}

/// <summary>★ on Pt: GMP's Propellant Temperature Coefficients (tcc / tch from three measured velocities).</summary>
sealed class PtTool : AssistTool
{
    readonly PtViewModel _vm;

    public PtTool(LoadSession s) =>
        _vm = new PtViewModel(Assistants.Field(s, "propellant", "tcc"), Assistants.Field(s, "propellant", "tch"), s.Document, s.Vm.ModelSettings, s.Vm.Outcome)
        { SettingsSource = () => s.Vm.ModelSettings };

    public override string Title => Strings.Plain("Assist_Pt_Title");
    public override string? Help => "doku:assist-powdertempcoeff";

    public override IReadOnlyList<ToolRow> Rows()
    {
        string T = Assistants.S("Assist_Pt_Temperature"), V = Assistants.S("Assist_Pt_Velocity");
        string cold = Assistants.S("Assist_Pt_Cold"), normal = Assistants.S("Assist_Pt_Normal"), hot = Assistants.S("Assist_Pt_Hot");
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.S("Assist_Pt_Descr")),
            ToolRow.Input("coldT", $"{cold} {T}", _vm.ColdTempText, _vm.TempUnit, Bad(_vm.ColdTempValid, _vm.ColdTempText), group: "cold"),
            ToolRow.Input("coldV", $"{cold} {V}", _vm.ColdVText, _vm.VelocityUnit, Bad(_vm.ColdVValid, _vm.ColdVText), group: "cold"),
            ToolRow.Info($"{normal} {T}", _vm.NormalTempText, _vm.TempUnit, "normal"),
            ToolRow.Input("normalV", $"{normal} {V}", _vm.NormalVText, _vm.VelocityUnit, Bad(_vm.NormalVValid, _vm.NormalVText), group: "normal"),
            ToolRow.Input("hotT", $"{hot} {T}", _vm.HotTempText, _vm.TempUnit, Bad(_vm.HotTempValid, _vm.HotTempText), group: "hot"),
            ToolRow.Input("hotV", $"{hot} {V}", _vm.HotVText, _vm.VelocityUnit, Bad(_vm.HotVValid, _vm.HotVText), group: "hot"),
            ToolRow.Button(Assistants.S("Assist_Pt_Calculate"), "calc"),
        };
        if (_vm.CalcHint != "") rows.Add(ToolRow.Note(_vm.CalcHint, "dim"));
        if (_vm.HasModelLabel) rows.Add(ToolRow.Note(_vm.ModelLabel, "dim"));
        rows.Add(ToolRow.Heading(Assistants.S("Assist_Pt_New")));
        rows.Add(ToolRow.Input("tcc", Assistants.S("Assist_Pt_Tcc"), _vm.TccText, null, Bad(_vm.TccValid, _vm.TccText)));
        rows.Add(ToolRow.Input("tch", Assistants.S("Assist_Pt_Tch"), _vm.TchText, null, Bad(_vm.TchValid, _vm.TchText)));
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    protected override bool CanOk => _vm.CanApply;

    public override void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "coldT": _vm.ColdTempText = Text(input); break;
            case "coldV": _vm.ColdVText = Text(input); break;
            case "normalV": _vm.NormalVText = Text(input); break;
            case "hotT": _vm.HotTempText = Text(input); break;
            case "hotV": _vm.HotVText = Text(input); break;
            case "tcc": _vm.TccText = Text(input); break;
            case "tch": _vm.TchText = Text(input); break;
        }
    }

    public override async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "calc":
                if (!_vm.CalculateCommand.CanExecute(null)) throw new ToolError(_vm.CalcHint);
                await _vm.CalculateCommand.ExecuteAsync(null);
                return ToolResult.Stay;
            case "ok": return Applied(_vm.Apply(), _vm.Error);
            default: return ToolResult.Cancel;
        }
    }
}

/// <summary>★ on Bulk density (Pcd), GMP: GMP's Assist - Bulk density (Pcd) from weighed cases (PcdWindow). Up to ten
/// cases weighed empty, with powder, then with water (GMP's column order: no powder in a wet case); the averages give Pcd and
/// the case volume, and Apply writes the ticked ones, verified, in one Undo step. The case table is a six-column group
/// ("pcd:6", app.css .tgroup.c6) like GMP's ScaledGrid 40,110,110,110,110,110.</summary>
sealed class PcdTool : AssistTool
{
    readonly PcdViewModel _vm;

    public PcdTool(LoadSession s) =>
        _vm = new PcdViewModel(Assistants.Field(s, "propellant", "pcd"), Assistants.Field(s, "propellant", "mc"), Assistants.Field(s, "caliber", "casevol"));

    public override string Title => Strings.Plain("Assist_Pcd_Title");
    public override bool Wide => true;   // GMP's window is 760 wide
    protected override string OkLabel => Strings.Plain("Assist_Mc_Apply");
    protected override bool CanOk => _vm.CanApply;

    public override IReadOnlyList<ToolRow> Rows()
    {
        const string g = "pcd:6", res = "pcdres:3";
        string empty = Assistants.S("Assist_Pcd_Empty"), powderFilled = Assistants.S("Assist_Pcd_PowderFilled"),
            waterFilled = Assistants.S("Assist_Pcd_WaterFilled"), powder = Assistants.S("Assist_Pcd_Powder"), water = Assistants.S("Assist_Pcd_Water");
        var rows = new List<ToolRow>
        {
            ToolRow.Note(Assistants.S("Assist_Pcd_Descr")),
            ToolRow.Note("#", "pcdhead", g), ToolRow.Note(empty, "pcdhead", g), ToolRow.Note(powderFilled, "pcdhead", g),
            ToolRow.Note(waterFilled, "pcdhead", g), ToolRow.Note(powder, "pcdhead", g), ToolRow.Note(water, "pcdhead", g),
        };
        for (int i = 0; i < _vm.Cases.Count; i++)
        {
            var c = _vm.Cases[i];
            string n = c.Number.ToString(CultureInfo.InvariantCulture);
            rows.Add(ToolRow.Note(n, "pcdnum", g));
            rows.Add(ToolRow.Input($"e{i}", $"{n} {empty}", c.EmptyText, error: Bad(c.EmptyValid), group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Input($"p{i}", $"{n} {powderFilled}", c.PowderFilledText, error: Bad(c.PowderValid), group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Input($"w{i}", $"{n} {waterFilled}", c.WaterFilledText, error: Bad(c.WaterValid), group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Info($"{n} {powder}", c.PowderNetText, group: g, tone: "pcdcell"));
            rows.Add(ToolRow.Info($"{n} {water}", c.WaterNetText, group: g, tone: "pcdcell"));
        }
        // GMP's sum row: the count across the first four columns, the averages under the net columns
        rows.Add(ToolRow.Note("", null, g));
        rows.Add(ToolRow.Note("", null, g));
        rows.Add(ToolRow.Note("", null, g));
        rows.Add(ToolRow.Note(_vm.CountText, "pcdnum", g));
        rows.Add(ToolRow.Info(powder, _vm.PowderText, group: g, tone: "pcdcell"));
        rows.Add(ToolRow.Info(water, _vm.WaterText, group: g, tone: "pcdcell"));
        rows.Add(ToolRow.Note(_vm.UnitsText, "dim"));
        // the results; the ticked ones are what Apply writes
        rows.Add(ToolRow.Check("applyPcd", Assistants.S("Assist_Pcd_Result"), _vm.ApplyPcd, res));
        rows.Add(ToolRow.Info(Assistants.S("Assist_Pcd_Result"), _vm.ResultText, _vm.DensityUnit, res, "pcdbig"));
        rows.Add(ToolRow.Note(_vm.CurrentText ?? "", "dim", res));
        // greyed out and kept off while the load's Case volume is verified
        rows.Add(ToolRow.Check("applyVol", Assistants.S("Field_caliber_casevol"), _vm.ApplyCaseVolume, res, readOnly: !_vm.CanApplyCaseVolume));
        rows.Add(ToolRow.Info(Assistants.S("Field_caliber_casevol"), _vm.CaseVolumeText, _vm.VolumeUnit, res, "pcdbig"));
        rows.Add(ToolRow.Note(_vm.CurrentCaseVolumeText ?? "", "dim", res));
        if (_vm.Error != null) rows.Add(ToolRow.Note(_vm.Error, "err"));
        return rows;
    }

    public override void Set(string key, ToolInput input)
    {
        switch (key)
        {
            case "applyPcd": _vm.ApplyPcd = input.Checked == true; return;
            case "applyVol": _vm.ApplyCaseVolume = input.Checked == true; return;
        }
        if (key.Length < 2 || !int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int i) || i >= _vm.Cases.Count) return;
        var c = _vm.Cases[i];
        switch (key[0])
        {
            case 'e': c.EmptyText = Text(input); break;
            case 'p': c.PowderFilledText = Text(input); break;
            case 'w': c.WaterFilledText = Text(input); break;
        }
    }

    protected override ToolResult Ok() => Applied(_vm.Apply(), _vm.Error);
}

/// <summary>Load Data ▸ Gas-Leakage Edit.. and the ★ on the gas-leaks row: GMP's gas leakage editor. Page 0 is
/// GMP's notes (Next needs "Read &amp; understood"), page 1 the list, the selected leak's boxes and the barrel picture.</summary>
sealed class LeakageTool : AssistTool
{
    readonly WebDialogs d;   // the slots the view model asks through (its Delete question's Yes)
    readonly LeakageViewModel _vm;

    public LeakageTool(LoadSession s)
        : this(s.Dialogs, new LeakageViewModel(s.Document, Assistants.Field(s, "gun", "xe").DisplayUnit!, Assistants.Field(s, "caliber", "Aeff").DisplayUnit!, s.DialogsProxy)) { }

    /// <summary>The same editor over another load (the gun editor's scratch load, Features/GunDb.cs) with that window's dialogs.</summary>
    public LeakageTool(WebDialogs d, LeakageViewModel vm) { this.d = d; _vm = vm; }

    static readonly int[] Types = [Leak.Gap, Leak.HoleRound, Leak.HoleSquare, Leak.Slot];

    public override string Title => Strings.Plain("Cmd_GasLeakageEdit").TrimEnd('.');
    public override bool Wide => true;

    public override IReadOnlyList<ToolRow> Rows()
    {
        if (_vm.Page == 0)
            return [ToolRow.Note(Assistants.Plain(Assistants.S("Leak_Notes"))), ToolRow.Check("understood", Assistants.S("Leak_Understood"), _vm.Understood)];
        var rows = new List<ToolRow>();
        var cols = new[] { "Leak_Row_Name", "Leak_Row_Position", "Leak_Row_Width", "Leak_Row_Height", "Leak_Row_Area" }.Select(Assistants.S).ToList();
        cols.Insert(1, "Type");
        var cells = _vm.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.TypeName, i.PositionText, i.WidthText, i.HeightText, i.AreaText + (i.HasError ? " ⚠" : "")]).ToList();
        int selected = _vm.Selected is { } sel ? _vm.Items.IndexOf(sel) : -1;
        rows.Add(ToolRow.Table("sel", cols, cells, pick: true, selected: selected < 0 ? null : selected));
        foreach (var t in Types) rows.Add(ToolRow.Button($"{Assistants.S("Leak_Add")}: {LeakText.Long(t)}", $"add{t}", "add"));
        if (_vm.Selected is { } it)
        {
            rows.Add(ToolRow.Heading($"{it.Name} – {it.TypeName}"));
            rows.Add(ToolRow.Input("name", Assistants.S("Leak_Row_Name"), it.Name, group: "id"));
            rows.Add(ToolRow.Input("descr", Assistants.S("Leak_Row_Descr"), it.Descr, group: "id"));
            rows.Add(ToolRow.Input("position", Assistants.S("Leak_Row_Position"), it.PositionText, it.LengthUnit, Bad(!it.PositionInvalid), group: "size"));
            rows.Add(ToolRow.Input("width", Assistants.S("Leak_Row_Width"), it.WidthText, it.LengthUnit, Bad(!it.WidthInvalid), group: "size"));
            rows.Add(ToolRow.Input("height", Assistants.S("Leak_Row_Height"), it.HeightText, it.LengthUnit, Bad(!it.HeightInvalid), group: "size"));
            rows.Add(ToolRow.Info(Assistants.S("Leak_Row_Area"), it.AreaText, it.AreaUnit, "size"));
            if (it.HasError) rows.Add(ToolRow.Note(it.ErrorText, "err"));
            rows.Add(ToolRow.Select("changeto", Assistants.S("Leak_ChangeTo"), Types.Select(LeakText.Long).ToList(), Array.IndexOf(Types, it.Leak.Type), "edit"));
            rows.Add(ToolRow.Button(Assistants.S("Leak_Delete"), "delete", "edit"));
        }
        if (_vm.ErrorNote != "") rows.Add(ToolRow.Note(_vm.ErrorNote, "warn"));
        if (_vm.Picture is { } p) rows.Add(ToolRow.Svg(Svg(p), "sel"));
        return rows;
    }

    /// <summary>The barrel from the side with the openings, as GMP's LeakageDrawing: a click on an opening or its label selects the leak.</summary>
    static string Svg(LeakagePicture p)
    {
        const double W = 640;
        var l = LeakageLayout.Of(p, new Avalonia.Size(W, 200));
        if (l.IsEmpty) return $"<p class=\"tnote dim\">{Assistants.Html(Assistants.S("Leak_NoCaliber"))}</p>";
        var sb = new StringBuilder();
        sb.Append($"<svg viewBox=\"0 0 {Assistants.N(W)} {Assistants.N(l.Height)}\" width=\"{Assistants.N(W)}\" height=\"{Assistants.N(l.Height)}\" style=\"width:100%;height:auto\" font-size=\"12\">");
        sb.Append(Rect(l.Barrel, "#3A3A3A", "#7D7D7D", null));
        sb.Append(Rect(l.Chamber, "#555555", null, null));
        foreach (var o in l.DrawOrder)
        {
            var leak = p.Leaks[o.Index];
            bool chosen = o.Index == p.Selected;
            sb.Append(Rect(o.Shape, leak.HasError ? "#8A8A8A" : "#F0962E", chosen ? "#6b9cf0" : null, o.Index));
            sb.Append($"<text x=\"{Assistants.N(o.Label.X)}\" y=\"{Assistants.N(o.Label.Y + 13)}\" fill=\"{(chosen ? "#6b9cf0" : "currentColor")}\" data-pick=\"{o.Index}\">{Assistants.Html(o.Text)}</text>");
        }
        return sb.Append("</svg>").ToString();
    }

    static string Rect(Avalonia.Rect r, string fill, string? stroke, int? pick) =>
        $"<rect x=\"{Assistants.N(r.X)}\" y=\"{Assistants.N(r.Y)}\" width=\"{Assistants.N(r.Width)}\" height=\"{Assistants.N(r.Height)}\" fill=\"{fill}\""
        + (stroke != null ? $" stroke=\"{stroke}\" stroke-width=\"2\"" : "") + (pick is { } i ? $" data-pick=\"{i}\"" : "") + "/>";

    public override IReadOnlyList<ToolAction> Actions() => _vm.Page == 0
        ? [new("next", Assistants.S("Leak_Next"), true, _vm.Understood), new("cancel", Strings.Plain("Cancel"))]
        : [new("apply", Assistants.S("Leak_Apply"), true), new("info", Assistants.S("Leak_ShowInfo")), new("cancel", Strings.Plain("Cancel"))];

    public override void Set(string key, ToolInput input)
    {
        var it = _vm.Selected;
        switch (key)
        {
            case "understood": _vm.Understood = input.Checked ?? false; break;
            case "sel": _vm.Select(Choice(input)); break;
            case "name": if (it != null) it.Name = Text(input); break;
            case "descr": if (it != null) it.Descr = Text(input); break;
            case "position": if (it != null) it.PositionText = Text(input); break;
            case "width": if (it != null) it.WidthText = Text(input); break;
            case "height": if (it != null) it.HeightText = Text(input); break;
            case "changeto": if (Choice(input) is >= 0 and < 4) _vm.ChangeTypeCommand.Execute(Types[Choice(input)]); break;
        }
    }

    public override async Task<ToolResult> DoAsync(string action)
    {
        switch (action)
        {
            case "next": if (_vm.Understood) _vm.Page = 1; return ToolResult.Stay;
            case "info": _vm.Page = 0; return ToolResult.Stay;
            case "apply": _vm.Apply(); return ToolResult.Done;
            case "delete":   // GMP's "delete X?" goes to the page first; its Delete runs the command with that answer
                if (_vm.Selected is not { } item) return ToolResult.Stay;
                return ToolResult.Stay with { Ask = ToolAsk.Confirm(Strings.Format("Leak_DeleteConfirm", item.Name), Strings.Plain("Leak_DeleteYes"), "delete-yes") };
            case "delete-yes":   // the Yes answers only this command's question: GMP asks it before its first await
                Task del;
                d.Yes = true;
                try { del = _vm.DeleteCommand.ExecuteAsync(null); }
                finally { d.Yes = false; }
                await del;
                return ToolResult.Stay;
            case var a when a.StartsWith("add") && int.TryParse(a[3..], out int t) && Types.Contains(t): _vm.AddCommand.Execute(t); return ToolResult.Stay;
            default: return ToolResult.Cancel;
        }
    }
}

/// <summary>✎ on Construction / Material: GMP's UBCS chart. On a load it runs GMP's own Field.Edit command
/// (UbcsViewModel.Command with DocumentViewModel's UbcsToDbAsync): OK with a changed code first asks GMP's "Save to the
/// database?" in this dialog (Yes writes the user's entry or adds "… Copy1" and the load takes that name, No writes the load
/// only, Back shows the chart again with the picks kept), then the code goes into the field as one undo step.</summary>
sealed class UbcsTool : AssistTool, ITool   // ITool again: its Close() answers GMP's command
{
    readonly LoadSession? _s;
    readonly AppState? _app;
    UbcsViewModel _vm = null!;
    readonly Func<bool, Task>? _answer;
    bool _answered;
    // the load's command: its run, the chart's pending answer, the DB question's pending answer, a signal for either being asked
    Task? _run;
    FieldViewModel? _field;
    string? _start;
    TaskCompletionSource<bool>? _shown;
    TaskCompletionSource<UbcsDbChoice>? _asked;
    TaskCompletionSource _signal = new();

    public UbcsTool(AppState app, LoadSession s)
    {
        _app = app;
        _s = s;
        var field = _field = Assistants.Field(s, "projectile", "gUBCS");
        _start = field.Text;
        if (field.Edit is not IAsyncRelayCommand cmd) throw new ToolError("This field has no editor.");
        s.Dialogs.Ubcs = vm => { _vm = vm; _shown = new(); _signal.TrySetResult(); return _shown.Task; };
        s.Dialogs.UbcsToDb = () => { _asked = new(); _signal.TrySetResult(); return _asked.Task; };
        lock (app.DbGate) _run = cmd.ExecuteAsync(null);   // runs up to the chart's await; the DB question reads the DB
        if (_vm == null) { Release(); throw new ToolError("The UBCS chart did not open."); }
    }

    /// <summary>GMP's own UBCS command (ShowUbcsAsync from the database entry editor's ✎): the answer true = OK, and
    /// GMP's loop writes the code into its field when a box changed; the task is that command's run.</summary>
    public UbcsTool(UbcsViewModel vm, Func<bool, Task> answer)
    {
        _vm = vm;
        _answer = answer;
    }

    bool Asking => _asked is { Task.IsCompleted: false };

    public override string Title => Strings.Plain(Asking ? "Ubcs_DbTitle" : "Ubcs_Title");
    public override bool Wide => true;

    public override IReadOnlyList<ToolRow> Rows()
    {
        if (Asking) return [ToolRow.Note(Assistants.S("Ubcs_DbQuestion"))];
        var rows = new List<ToolRow>();
        if (_vm.Name.Length > 0) rows.Add(ToolRow.Heading(_vm.Name));
        rows.Add(ToolRow.Info(Assistants.S("Ubcs_Chart"), _vm.Code.Length > 0 ? _vm.Code : "?????-?????"));
        foreach (var a in _vm.Attributes)
        {
            var picked = a.Choices.ToList().FindIndex(c => c.IsPicked);
            rows.Add(ToolRow.Select($"a{a.Position}", $"{a.Position}. {a.Name}",
                [Ubcs.Unset.ToString(), .. a.Choices.Select(c => $"{c.CodeText} – {c.Name}")], picked + 1, "attr"));
        }
        rows.Add(ToolRow.Button(Assistants.S("Ubcs_Clear"), "clear"));
        return rows;
    }

    /// <summary>GMP's PromptWindow buttons Yes / No / Back while the DB question shows, else OK / Cancel.</summary>
    public override IReadOnlyList<ToolAction> Actions() => Asking
        ? [new("yes", Strings.Plain("Db_Yes"), true, Default: true), new("no", Strings.Plain("Db_No")), new("back", Strings.Plain("Win_CloseBack"))]
        : base.Actions();

    public override void Set(string key, ToolInput input)
    {
        if (Asking || !key.StartsWith('a') || !int.TryParse(key[1..], out int pos)) return;
        var a = _vm.Attributes.FirstOrDefault(x => x.Position == pos);
        if (a == null) return;
        int c = Choice(input);
        _vm.Pick(pos, c >= 1 && c <= a.Choices.Count ? a.Choices[c - 1].Code : Ubcs.Unset);
    }

    public override async Task<ToolResult> DoAsync(string action)
    {
        if (action == "clear") { if (!Asking) _vm.ClearCommand.Execute(null); return ToolResult.Stay; }
        if (_answer != null)
        {
            if (action is not ("ok" or "cancel")) return ToolResult.Stay;
            _answered = true;
            await _answer(action == "ok");
            return ToolResult.Cancel;
        }
        if (_run == null || _run.IsCompleted) return ToolResult.Cancel;
        switch (action)
        {
            case "ok" or "cancel" when _shown is { Task.IsCompleted: false } shown:
                Answer(() => shown.TrySetResult(action == "ok"));
                break;
            case "yes" or "no" or "back" when Asking:
                var asked = _asked!;
                Answer(() => asked.TrySetResult(action == "yes" ? UbcsDbChoice.Yes : action == "no" ? UbcsDbChoice.No : UbcsDbChoice.Back));
                break;
            default:
                return ToolResult.Stay;
        }
        await Task.WhenAny(_run, _signal.Task);
        if (!_run.IsCompleted) return ToolResult.Stay;   // the chart again (Back) or the DB question: the rows show it
        Release();
        var r = _run.IsFaulted ? ToolResult.Cancel with { Message = (_run.Exception?.InnerException ?? _run.Exception)?.Message }
            : _field!.Text != _start || _s!.Dialogs.Notices.Count > 0 ? ToolResult.Done : ToolResult.Cancel;   // written, or the DB changed
        return Extras.WithNotices(_s!, r);   // GMP's "was added" / "failed" boxes
    }

    /// <summary>Answers GMP's waiting dialog call: the command goes on inline, under the load's and the database's gates.</summary>
    void Answer(Action set)
    {
        _signal = new();
        lock (_s!.Gate) lock (_app!.DbGate) set();
    }

    void Release()
    {
        if (_s == null) return;
        _s.Dialogs.Ubcs = null;
        _s.Dialogs.UbcsToDb = null;
    }

    /// <summary>Closed by ✕ or Escape: GMP's window cancelled. On a load the command's loop ends without writing (a pending
    /// DB question goes Back to a chart that answers Cancel).</summary>
    public void Close()
    {
        if (_answer != null)
        {
            if (_answered) return;
            _answered = true;
            Background.Watch("assistant cancel", _answer(false));
            return;
        }
        if (_run == null || _run.IsCompleted) return;
        Release();
        if (_asked is { Task.IsCompleted: false } asked) Answer(() => asked.TrySetResult(UbcsDbChoice.Back));
        if (_shown is { Task.IsCompleted: false } shown) Answer(() => shown.TrySetResult(false));
    }
}

/// <summary>An information window with one text (ⓘ on Friction).</summary>
sealed class TextTool(string title, string text) : ITool
{
    public string Title => title;
    public IReadOnlyList<ToolRow> Rows() => [ToolRow.Note(text)];
    public IReadOnlyList<ToolAction> Actions() => [new("close", Strings.Plain("Ok"), true, Default: true)];
    public void Set(string key, ToolInput input) { }
    public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);
}

/// <summary>ⓘ on Construction / Material: GMP's Info - Projectile construction / material (bullet pictures).</summary>
sealed class InfoMaterialTool : ITool
{
    readonly InfoMaterialViewModel _vm = new();

    public string Title => Strings.Plain("InfoMaterial_Title");
    public bool Wide => true;

    public IReadOnlyList<ToolRow> Rows()
    {
        var sel = _vm.Selected;
        var names = _vm.Types.Select((t, i) => $"{i + 1}. {t.Name}").ToList();
        return
        [
            ToolRow.Note(Assistants.S("InfoMaterial_Descr"), "dim"),
            ToolRow.Select("type", "Type", names, _vm.SelectedIndex),
            ToolRow.Svg($"<div style=\"display:flex;gap:1em;align-items:flex-start\"><img src=\"/img/bullets/{Uri.EscapeDataString(sel.Image)}.png\" alt=\"\" style=\"width:160px\">"
                + $"<p><b>{Assistants.Html(sel.Name)}</b><br>{Assistants.Rich(sel.Description)}</p></div>"),
        ];
    }

    public IReadOnlyList<ToolAction> Actions() => [new("close", Strings.Plain("Ok"), true, Default: true)];
    public void Set(string key, ToolInput input) { if (key == "type" && input.Choice is { } c) _vm.SelectedIndex = c; }
    public Task<ToolResult> DoAsync(string action) => Task.FromResult(ToolResult.Cancel);
}
