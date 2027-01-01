// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Text.Json.Nodes;
using Grt.App;
using Grt.App.ViewModels;
using static GmpWeb.Golden.Tests.Golden;

namespace GmpWeb.Golden.Tests;

/// <summary>The tools, opened on a validation load in GMP (its own command, which hands the window GMP's view model; the
/// test keeps that view model) and in GMP Web (/api/tool), then the same inputs and buttons on both. After each step the
/// dialog's numbers and texts must be GMP's, and after OK / Apply the load screen must be GMP's too.</summary>
public sealed class ToolTests
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Every validation load (the assistants write only the load, so each load is a fresh start).</summary>
    public static IEnumerable<object[]> AllLoads() => LoadTests.ValidationLoads();

    /// <summary>A spread of loads for the tools whose settings GMP Web keeps between dialogs (its prefs, as GMP's session).</summary>
    public static IEnumerable<object[]> SomeLoads() => LoadTests.ValidationLoads().Where((_, i) => i % 15 == 0);

    const string OneLoad = "021 284 Shehane Lapua";
    /// <summary>A load with measured charges (mass and velocity), for Powder Calibration.</summary>
    const string MeasuredLoad = "004 Brux-1 284 Shehane 180 RL16-Lapua 9T";

    // ---- the assistants (★ on a load's row) ----

    [Theory]
    [MemberData(nameof(AllLoads))]
    public async Task PowderMass(string load) => await On(load, async (gmp, id) =>
    {
        await gmp.Doc.PowderMassCommand.ExecuteAsync(null);
        var vm = gmp.Window<PowderMassViewModel>();
        await using var web = await WebTool.Open("powder-mass", id);
        Same(Mass(vm), MassWeb(web), $"{load}, powder mass opened");

        int i = vm.Rows.ToList().IndexOf(vm.MuzzleVelocity);
        vm.Rows[i].TakeCurrentCommand.Execute(null);
        await web.Do($"take{i}");
        Same(Mass(vm), MassWeb(web), $"{load}, powder mass take current");
        if (!double.TryParse(vm.Rows[i].Text, NumberStyles.Float, Inv, out var v) || v <= 0) return;

        var target = Math.Round(v * 0.98).ToString("0", Inv);
        vm.Rows[i].Text = target;
        await web.Set($"t{i}", target);
        if (vm.CalculateCommand.CanExecute(null)) await vm.CalculateCommand.ExecuteAsync(null);
        await web.Do("calculate");
        Same(Mass(vm), MassWeb(web), $"{load}, powder mass calculate {target}");

        if (!vm.HasResult) return;
        var ok = vm.Apply();
        await gmp.WaitAsync();
        await web.Do("apply");
        Assert.Equal(ok, web.Error == null);
        LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, powder mass applied");
    });

    static JsonNode Mass(PowderMassViewModel vm) => Node(new
    {
        rows = vm.Rows.Select(r => new { label = r.Label, text = r.Text, unit = r.Unit, reached = r.IsReached, invalid = r.IsInvalid }),
        model = vm.HasModelLabel ? vm.ModelLabel : null,
        result = vm.ResultText ?? "",
        error = vm.Error,
        canApply = vm.HasResult,
    });

    static JsonNode MassWeb(WebTool w) => Node(new
    {
        rows = w.Rows.Where(r => w.Key(r)?.StartsWith('t') == true && (string?)r["kind"] == "text").Select(r => new
        {
            label = ((string)r["label"]!).Replace(" ✓", ""), text = (string?)r["text"], unit = (string?)r["unit"],
            reached = ((string)r["label"]!).EndsWith(" ✓", StringComparison.Ordinal), invalid = r["error"] != null,
        }),
        model = w.Notes("dim").LastOrDefault(n => n != Strings.Get("Assist_Mc_Method")),
        result = w.Info(Strings.Get("Assist_Mc_Result")),
        error = w.Notes("err").FirstOrDefault() ?? w.Error,
        canApply = w.Enabled("apply"),
    });

    [Theory]
    [MemberData(nameof(AllLoads))]
    public async Task LadderSteps(string load) => await On(load, async (gmp, id) =>
    {
        await gmp.Doc.LadderStepsCommand.ExecuteAsync(null);
        var vm = gmp.Window<LadderStepsViewModel>();
        await using var web = await WebTool.Open("ladder-steps", id);
        Same(Ladder(vm), LadderWeb(web), $"{load}, ladder steps opened");

        vm.IsCustom = true;
        await web.Set("mode", choice: 1);
        Same(Ladder(vm), LadderWeb(web), $"{load}, ladder steps custom");

        if (vm.Steps.Count > 1 && double.TryParse(vm.Steps[1].GapText, NumberStyles.Float, Inv, out var gap))
        {
            var text = (gap + 0.1).ToString("0.##", Inv);
            vm.Steps[1].GapText = text;
            await web.Set("gap1", text);
            Same(Ladder(vm), LadderWeb(web), $"{load}, ladder steps gap {text}");
        }

        var ok = vm.Apply();
        await gmp.WaitAsync();
        await web.Do("ok");
        Assert.Equal(ok, web.Error == null);
        LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, ladder steps applied");
    });

    static JsonNode Ladder(LadderStepsViewModel vm) => Node(new
    {
        custom = vm.IsCustom,
        main = new { label = "1. " + vm.Main.Label, text = vm.Main.ChargeText, unit = vm.Unit },
        steps = vm.IsCustom
            ? vm.Steps.Select(s => new { label = $"{s.Number}. {s.Label}", gap = s.GapText, charge = s.ChargeText, unit = vm.Unit }).ToArray()
            : [],
        error = vm.Error,
    });

    static JsonNode LadderWeb(WebTool w)
    {
        var info = w.Rows.First(r => (string?)r["kind"] == "info");
        var steps = new List<object>();
        for (int i = 0; w.Row($"gap{i}") is { } g; i++)
            steps.Add(new { label = (string?)g["label"], gap = (string?)g["text"], charge = (string?)w.Row($"charge{i}")!["text"], unit = (string?)g["unit"] });
        return Node(new
        {
            custom = (int?)w.Row("mode")!["choice"] == 1,
            main = new { label = (string?)info["label"], text = (string?)info["text"], unit = (string?)info["unit"] },
            steps,
            error = w.Notes("err").FirstOrDefault() ?? w.Error,
        });
    }

    [Theory]
    [MemberData(nameof(AllLoads))]
    public async Task PowderTemperature(string load) => await On(load, async (gmp, id) =>
    {
        await gmp.Doc.PtCommand.ExecuteAsync(null);
        var vm = gmp.Window<PtViewModel>();
        await using var web = await WebTool.Open("pt", id);
        Same(Pt(vm), PtWeb(web), $"{load}, Pt opened");

        foreach (var (key, text, set) in new (string, string, Action<string>)[]
        {
            ("coldT", "-10", t => vm.ColdTempText = t), ("coldV", "800", t => vm.ColdVText = t), ("normalV", "820", t => vm.NormalVText = t),
            ("hotT", "40", t => vm.HotTempText = t), ("hotV", "835", t => vm.HotVText = t),
        })
        {
            set(text);
            await web.Set(key, text);
        }
        Same(Pt(vm), PtWeb(web), $"{load}, Pt typed");
        var can = vm.CalculateCommand.CanExecute(null);
        if (can) await vm.CalculateCommand.ExecuteAsync(null);
        await web.Do("calc");
        Assert.Equal(can ? null : vm.CalcHint, web.Error);   // the web answers a Calculate GMP greys out with GMP's hint
        Same(Pt(vm), PtWeb(web), $"{load}, Pt calculated");

        if (!vm.CanApply) return;
        var ok = vm.Apply();
        await gmp.WaitAsync();
        await web.Do("ok");
        Assert.Equal(ok, web.Error == null);
        LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, Pt applied");
    });

    static JsonNode Pt(PtViewModel vm) => Node(new
    {
        normal = vm.NormalTempText, tempUnit = vm.TempUnit, velocityUnit = vm.VelocityUnit,
        values = new[] { vm.ColdTempText, vm.ColdVText, vm.NormalVText, vm.HotTempText, vm.HotVText },
        valid = new[] { vm.ColdTempValid || vm.ColdTempText.Length == 0, vm.ColdVValid || vm.ColdVText.Length == 0, vm.NormalVValid || vm.NormalVText.Length == 0,
            vm.HotTempValid || vm.HotTempText.Length == 0, vm.HotVValid || vm.HotVText.Length == 0 },
        notes = new[] { vm.CalcHint, vm.HasModelLabel ? vm.ModelLabel : "" }.Where(n => n != ""),
        tcc = vm.TccText, tch = vm.TchText,
        canApply = vm.CanApply,
        error = vm.Error,
    });

    static JsonNode PtWeb(WebTool w)
    {
        string[] keys = ["coldT", "coldV", "normalV", "hotT", "hotV"];
        return Node(new
        {
            normal = (string?)w.Rows.First(r => (string?)r["kind"] == "info")["text"],
            tempUnit = (string?)w.Row("coldT")!["unit"], velocityUnit = (string?)w.Row("coldV")!["unit"],
            values = keys.Select(k => (string?)w.Row(k)!["text"]).ToArray(),
            valid = keys.Select(k => w.Row(k)!["error"] == null).ToArray(),
            notes = w.Rows.SkipWhile(r => (string?)r["kind"] != "button").Skip(1)
                .TakeWhile(r => (string?)r["kind"] == "note" && (string?)r["tone"] == "dim").Select(r => (string?)r["text"]),
            tcc = (string?)w.Row("tcc")!["text"], tch = (string?)w.Row("tch")!["text"],
            canApply = w.Enabled("ok"),
            error = w.Notes("err").FirstOrDefault(),
        });
    }

    [Theory]
    [MemberData(nameof(AllLoads))]
    public async Task BulkDensity(string load) => await On(load, async (gmp, id) =>
    {
        await gmp.Doc.PcdCommand.ExecuteAsync(null);
        var vm = gmp.Window<PcdViewModel>();
        await using var web = await WebTool.Open("pcd", id);
        Same(Pcd(vm), PcdWeb(web, vm.Cases.Count), $"{load}, Pcd opened");

        string[][] cases = [["12.0", "15.3", "16.0"], ["12.1", "15.5", "16.2"], ["11.9", "15.1", "x"]];
        for (int i = 0; i < cases.Length && i < vm.Cases.Count; i++)
        {
            (vm.Cases[i].EmptyText, vm.Cases[i].PowderFilledText, vm.Cases[i].WaterFilledText) = (cases[i][0], cases[i][1], cases[i][2]);
            await web.Set($"e{i}", cases[i][0]);
            await web.Set($"p{i}", cases[i][1]);
            await web.Set($"w{i}", cases[i][2]);
        }
        Same(Pcd(vm), PcdWeb(web, vm.Cases.Count), $"{load}, Pcd weighed");

        if (vm.CanApplyCaseVolume)
        {
            vm.ApplyCaseVolume = true;
            await web.Set("applyVol", @checked: true);
            Same(Pcd(vm), PcdWeb(web, vm.Cases.Count), $"{load}, Pcd case volume ticked");
        }
        if (!vm.CanApply) return;
        var ok = vm.Apply();
        await gmp.WaitAsync();
        await web.Do("ok");
        Assert.Equal(ok, web.Error == null);
        LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, Pcd applied");
    });

    static JsonNode Pcd(PcdViewModel vm) => Node(new
    {
        cases = vm.Cases.Select(c => new
        {
            empty = c.EmptyText, powder = c.PowderFilledText, water = c.WaterFilledText,
            valid = new[] { c.EmptyValid, c.PowderValid, c.WaterValid }, powderNet = c.PowderNetText, waterNet = c.WaterNetText,
        }),
        count = vm.CountText, powder = vm.PowderText, water = vm.WaterText, units = vm.UnitsText,
        applyPcd = vm.ApplyPcd, result = vm.ResultText, densityUnit = vm.DensityUnit, current = vm.CurrentText ?? "",
        applyVol = vm.ApplyCaseVolume, volLocked = !vm.CanApplyCaseVolume, caseVolume = vm.CaseVolumeText, volumeUnit = vm.VolumeUnit,
        currentVol = vm.CurrentCaseVolumeText ?? "",
        canApply = vm.CanApply, error = vm.Error,
    });

    static JsonNode PcdWeb(WebTool w, int n)
    {
        string Net(int i, string what) => (string?)w.Rows.First(r => (string?)r["kind"] == "info" && (string?)r["label"] == $"{i + 1} {Strings.Get(what)}")["text"] ?? "";
        var res = w.Rows.Where(r => (string?)r["group"] == "pcdres:3").ToList();
        var sums = w.Rows.Where(r => (string?)r["group"] == "pcd:6").TakeLast(3).ToList();
        return Node(new
        {
            cases = Enumerable.Range(0, n).Select(i => new
            {
                empty = (string?)w.Row($"e{i}")!["text"], powder = (string?)w.Row($"p{i}")!["text"], water = (string?)w.Row($"w{i}")!["text"],
                valid = new[] { w.Row($"e{i}")!["error"] == null, w.Row($"p{i}")!["error"] == null, w.Row($"w{i}")!["error"] == null },
                powderNet = Net(i, "Assist_Pcd_Powder"), waterNet = Net(i, "Assist_Pcd_Water"),
            }),
            count = (string?)sums[0]["text"], powder = (string?)sums[1]["text"], water = (string?)sums[2]["text"],
            units = w.Notes("dim").First(),
            applyPcd = (bool?)w.Row("applyPcd")!["checked"], result = (string?)res[1]["text"], densityUnit = (string?)res[1]["unit"], current = (string?)res[2]["text"],
            applyVol = (bool?)w.Row("applyVol")!["checked"], volLocked = (bool?)w.Row("applyVol")!["readOnly"] == true,
            caseVolume = (string?)res[4]["text"], volumeUnit = (string?)res[4]["unit"], currentVol = (string?)res[5]["text"],
            canApply = w.Enabled("ok"), error = w.Notes("err").FirstOrDefault() ?? w.Error,
        });
    }

    // ---- the Extras tools ----

    [Fact]
    public async Task BlackPowder() => await On(OneLoad, async (gmp, id) =>
    {
        gmp.Main.OpenBlackPowderCommand.Execute(null);
        var vm = gmp.Window<BlackPowderViewModel>();
        await using var web = await WebTool.Open("black-powder", id);
        Same(await Bp(vm), BpWeb(web), "black powder opened");

        vm.FormulaIndex = 1; await web.Set("formula", choice: 1);
        vm.PowderIndex = 1; await web.Set("powder", choice: 2);
        vm.BulletTypeIndex = 0; await web.Set("bullet", choice: 1);
        foreach (var (key, text, set) in new (string, string, Action<string>)[]
        {
            ("barrel", "30", t => vm.BarrelLengthText = t), ("weight", "500", t => vm.BulletWeightText = t),
            ("charge", "70", t => vm.PowderChargeText = t), ("bore", "0.45", t => vm.BoreDiameterText = t),
        })
        {
            set(text);
            await web.Set(key, text);
        }
        await web.Refresh();   // the Kolbe estimate is debounced: the GET waits for it (SettleAsync)
        Same(await Bp(vm), BpWeb(web), "black powder typed");

        vm.FormulaIndex = 0; await web.Set("formula", choice: 0);
        vm.BoreDiameterText = ""; await web.Set("bore", "");
        await web.Refresh();
        Same(await Bp(vm), BpWeb(web), "black powder, no bore");
    });

    static async Task<JsonNode> Bp(BlackPowderViewModel vm)
    {
        try { await vm.KolbeTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        return Node(new
        {
            formulas = vm.Formulas, formula = vm.FormulaIndex, powders = vm.Powders, powder = vm.PowderIndex, bullets = vm.BulletTypes, bullet = vm.BulletTypeIndex,
            values = new[] { vm.BarrelLengthText, vm.BulletWeightText, vm.PowderChargeText, vm.BoreDiameterText },
            valid = new[] { vm.BarrelLengthValid, vm.BulletWeightValid, vm.PowderChargeValid, vm.BoreDiameterValid },
            result = vm.ResultText.Length > 0 ? vm.ResultText : "-", kolbe = vm.KolbeText, needsBore = vm.NeedsBore, graphs = vm.HasKolbe,
        });
    }

    static JsonNode BpWeb(WebTool w)
    {
        string[] keys = ["barrel", "weight", "charge", "bore"];
        var notes = w.Rows.Where(r => (string?)r["kind"] == "note").ToList();
        var after = w.Rows.SkipWhile(r => (string?)r["kind"] != "heading").Skip(1).ToList();
        return Node(new
        {
            formulas = w.Row("formula")!["choices"], formula = (int?)w.Row("formula")!["choice"],
            powders = w.Row("powder")!["choices"]!.AsArray().Skip(1).Select(x => (string?)x), powder = (int?)w.Row("powder")!["choice"] - 1,
            bullets = w.Row("bullet")!["choices"]!.AsArray().Skip(1).Select(x => (string?)x), bullet = (int?)w.Row("bullet")!["choice"] - 1,
            values = keys.Select(k => (string?)w.Row(k)!["text"]).ToArray(),
            valid = keys.Select(k => w.Row(k)!["error"] == null).ToArray(),
            result = (string?)after[0]["text"], kolbe = (string?)after[1]["text"] ?? "",
            needsBore = notes.Any(r => (string?)r["text"] == Strings.Get("BlackPowder_KolbeHint")), graphs = w.Enabled("graphs"),
        });
    }

    [Theory]
    [MemberData(nameof(SomeLoads))]
    public async Task OptimalBarrelTime(string load) => await On(load, async (gmp, id) =>
    {
        await using var web = await WebTool.Open("obt", id);
        // GMP Web keeps the chronograph distance in its prefs, GMP in its session (ObtPrefs): GMP is given the web's, as
        // if this GMP had run the earlier loads' OBT too
        if (double.TryParse((string?)web.Row("chrono")?["text"], NumberStyles.Float, Inv, out var metres)) gmp.Main.Obt.ChronoDistance = metres;
        gmp.Main.OpenObtCommand.Execute(null);
        var vm = gmp.Window<ObtViewModel>();
        try
        {
            Same(Obt(vm), ObtWeb(web), $"{load}, OBT opened");
            // the loads keep no chronograph reading: one typed in, as a user would (a BC too where the load has none)
            if (vm.BcText.Length == 0) { vm.BcText = "0.5"; await web.Set("bc", "0.5"); }
            vm.VelocityText = "850"; await web.Set("velocity", "850");
            vm.ChronoText = "3"; await web.Set("chrono", "3");
            Same(Obt(vm), ObtWeb(web), $"{load}, OBT chronograph typed");
            Assert.True(vm.ComputeCommand.CanExecute(null), $"{load}: GMP's OBT cannot compute");
            await vm.ComputeCommand.ExecuteAsync(null);
            await web.Do("compute");
            Same(Obt(vm), ObtWeb(web), $"{load}, OBT computed");
            Assert.True(vm.IsResults, $"{load}: GMP's OBT showed no results");
            if (vm.Nodes.Count == 0) return;
            vm.SelectedNode = vm.Nodes[0];
            await web.Set("nodes", choice: 0);
            if (!vm.ComputeChargeCommand.CanExecute(null)) return;
            await vm.ComputeChargeCommand.ExecuteAsync(null);
            await web.Do("compute-charge");
            Same(Obt(vm), ObtWeb(web), $"{load}, OBT charge for node 1");
        }
        finally { vm.Cancel(); }
    });

    static JsonNode Obt(ObtViewModel vm) => vm.IsResults
        ? Node(new
        {
            results = true,
            notes = (vm.HasModelLabel ? [vm.ModelLabel] : Array.Empty<string>()).Concat(vm.Messages.Select(m => (m.IsError ? "err: " : "") + m.Text)), summary = vm.Summary.Select(r => new[] { r.Label, r.Value }),
            halfNodes = vm.HalfNodes, currentBlt = vm.CurrentBltText,
            nodes = vm.Nodes.Select(n => (n.IsUnreliable ? "✘ " : n.IsDoubtful ? "? " : "") + n.Text),
            selected = vm.SelectedNode is { } s ? vm.Nodes.IndexOf(s) : (int?)null,
            targetObt = vm.TargetObtText, charge = vm.ChargeText,
        })
        : Node(new
        {
            results = false,
            notes = (vm.HasModelLabel ? [vm.ModelLabel] : Array.Empty<string>()).Append(Strings.Get("Obt_Descr")),
            file = vm.FileName, barrel = vm.BarrelLengthText, barrelUnit = vm.BarrelLengthUnit, blt = vm.BltText,
            velocityLabel = vm.VelocityLabel, velocity = vm.VelocityText, velocityUnit = vm.VelocityUnit,
            chrono = vm.ChronoText, chronoUnit = vm.ChronoUnit, bc = vm.BcText, g7 = vm.G7Text,
            muzzle = vm.MuzzleVelocityText, halfNodes = vm.HalfNodes,
        });

    static JsonNode ObtWeb(WebTool w)
    {
        string? Info(string key) => w.Info(Strings.Get(key));
        // the leading notes: the model label, then the description (input page) or GRT's messages (results)
        var notes = w.Rows.TakeWhile(r => (string?)r["kind"] == "note").Select(r => ((string?)r["tone"] == "err" ? "err: " : "") + (string?)r["text"]).ToList();
        if (w.Row("velocity") is { } v)
            return Node(new
            {
                results = false, notes,
                file = Info("Obt_File"), barrel = Info("Obt_BarrelLength"), barrelUnit = (string?)w.InfoRow(Strings.Get("Obt_BarrelLength"))?["unit"], blt = Info("Obt_Blt"),
                velocityLabel = (string?)v["label"], velocity = (string?)v["text"], velocityUnit = (string?)v["unit"],
                chrono = (string?)w.Row("chrono")!["text"], chronoUnit = (string?)w.Row("chrono")!["unit"],
                bc = (string?)w.Row("bc")!["text"], g7 = (string?)w.Row("g7")!["text"],
                muzzle = Info("Obt_MuzzleVelocity"), halfNodes = (bool?)w.Row("halfNodes")!["checked"],
            });
        var nodes = w.Row("nodes");
        return Node(new
        {
            results = true, notes,
            summary = w.Row("summary")?["cells"]?.AsArray().Select(c => c!.AsArray().Select(x => (string?)x).ToArray()) ?? [],
            halfNodes = (bool?)w.Row("halfNodes")!["checked"], currentBlt = Info("Obt_CurrentBlt"),
            nodes = nodes!["cells"]!.AsArray().Select(c => (string?)c![0]),
            selected = (int?)nodes["choice"],
            targetObt = Info("Obt_TargetObt"), charge = Info("Obt_Charge"),
        });
    }

    [Theory]
    [MemberData(nameof(SomeLoads))]
    public async Task BallisticCalculator(string load) => await On(load, async (gmp, id) =>
    {
        gmp.Main.OpenBallisticCalculatorCommand.Execute(null);
        var vm = gmp.Window<BallisticViewModel>();
        await using var web = await WebTool.Open("ballistic", id);
        Same(Ballistic(vm), BallisticWeb(web), $"{load}, ballistic opened");
        if (load != OneLoad && load != LoadTests.ValidationLoads().First()[0] as string) return;

        // a few inputs changed and set back: GMP Web keeps the calculator's inputs in its prefs (GMP: in the session)
        var before = (vm.Zero.Text, vm.WindSpeed.Text, vm.Coriolis, vm.UseG7);
        try
        {
            vm.Zero.Text = "200"; await web.Set("zero", "200");
            vm.WindSpeed.Text = "4"; await web.Set("windSpeed", "4");
            vm.Coriolis = !vm.Coriolis; await web.Set("coriolis", @checked: vm.Coriolis);
            vm.UseG7 = !vm.UseG7; await web.Set("drag", choice: vm.UseG7 ? 1 : 0);
            Same(Ballistic(vm), BallisticWeb(web), $"{load}, ballistic changed");
            vm.Zero.Text = "x"; await web.Set("zero", "x");
            Same(Ballistic(vm), BallisticWeb(web), $"{load}, ballistic bad zero");
        }
        finally
        {
            await web.Set("zero", before.Item1);
            await web.Set("windSpeed", before.Item2);
            await web.Set("coriolis", @checked: before.Item3);
            await web.Set("drag", choice: before.Item4 ? 1 : 0);
        }
    });

    /// <summary>Copy table and Export as CSV… (BallisticWindow's CopyButton / ExportButton): the same captions and enabled state,
    /// the web's copy text is what GMP's CopyTableCommand hands its CopyText, and the web's download is the file GMP's
    /// ExportCsvCommand writes (byte for byte) under the name GMP's save dialog suggests; with no table both are off.</summary>
    [Theory]
    [MemberData(nameof(SomeLoads))]
    public async Task BallisticCopyAndCsv(string load) => await On(load, async (gmp, id) =>
    {
        gmp.Main.OpenBallisticCalculatorCommand.Execute(null);
        var vm = gmp.Window<BallisticViewModel>();
        await using var web = await WebTool.Open("ballistic", id);
        var actions = web.View["tool"]!["actions"]!.AsArray().Select(a => (string?)a!["label"]).ToArray();
        Assert.Equal(new[] { "Ballistic_Columns", "Ballistic_CopyTable", "Ballistic_ExportCsv", "Obt_Close" }.Select(Strings.Plain), actions);
        Assert.Equal(vm.CopyTableCommand.CanExecute(null), web.Enabled("copy-table"));
        Assert.Equal(vm.ExportCsvCommand.CanExecute(null), web.Enabled("export-csv"));
        Assert.True(vm.Rows.Count > 0, $"{load}: GMP has no ballistic table ({vm.Message})");

        string? copied = null;
        vm.CopyText = t => { copied = t; return Task.CompletedTask; };
        await vm.CopyTableCommand.ExecuteAsync(null);
        await web.Do("copy-table");
        Assert.Null(web.Error);
        Assert.NotNull(copied);
        Assert.Equal(copied, (string?)web.View["copy"]);

        var dir = Directory.CreateTempSubdirectory("gmpweb-golden-csv-").FullName;
        try
        {
            string? suggested = null, path = null;
            gmp.Answer = (m, a) => m == nameof(Grt.App.Services.IDialogs.SaveExportAsync)
                ? Task.FromResult<string?>(path = Path.Combine(dir, suggested = (string)a[0]!)) : null;
            await vm.ExportCsvCommand.ExecuteAsync(null);
            gmp.Answer = null;
            Assert.Empty(gmp.Shown);
            Assert.True(path != null && File.Exists(path), $"{load}: GMP wrote no CSV");
            await web.Do("export-csv");
            Assert.Null(web.Error);
            var file = web.View["download"];
            Assert.NotNull(file);
            Assert.Equal(suggested, (string?)file!["name"]);
            Assert.Equal("text/csv", (string?)file["type"]);
            Assert.Equal(File.ReadAllBytes(path!), System.Text.Encoding.UTF8.GetBytes((string)file["text"]!));
        }
        finally { Directory.Delete(dir, true); }

        // no table (a zero GMP refuses): both buttons off, as GMP's CanExecute
        var zero = vm.Zero.Text;
        try
        {
            vm.Zero.Text = "x"; await web.Set("zero", "x");
            Assert.False(vm.CopyTableCommand.CanExecute(null));
            Assert.Equal(vm.CopyTableCommand.CanExecute(null), web.Enabled("copy-table"));
            Assert.Equal(vm.ExportCsvCommand.CanExecute(null), web.Enabled("export-csv"));
        }
        finally { await web.Set("zero", zero); }
    });

    static readonly string[] BallisticKeys = ["velocity", "g1", "g7", "weight", "diameter", "length", "twist", "powderTemp", "sightHeight", "zero",
        "rangeStart", "rangeStep", "rangeMax", "temperature", "pressure", "altitude", "humidity", "windSpeed", "windDirection", "inclination", "latitude", "azimuth"];

    static BallisticInput Input(BallisticViewModel vm, string key) => key switch
    {
        "velocity" => vm.Velocity, "g1" => vm.G1, "g7" => vm.G7, "weight" => vm.Weight, "diameter" => vm.Diameter, "length" => vm.Length,
        "twist" => vm.Twist, "powderTemp" => vm.PowderTemp, "sightHeight" => vm.SightHeight, "zero" => vm.Zero, "rangeStart" => vm.RangeStart,
        "rangeStep" => vm.RangeStep, "rangeMax" => vm.RangeMax, "temperature" => vm.Temperature, "pressure" => vm.Pressure, "altitude" => vm.Altitude,
        "humidity" => vm.Humidity, "windSpeed" => vm.WindSpeed, "windDirection" => vm.WindDirection, "inclination" => vm.Inclination,
        "latitude" => vm.Latitude, "azimuth" => vm.Azimuth, _ => throw new ArgumentException(key),
    };

    /// <summary>The inputs GMP's window shows: the drag model's BC, pressure or altitude, latitude and azimuth with Coriolis.</summary>
    static bool Shown(BallisticViewModel vm, string key) => key switch
    {
        "g1" => !vm.UseG7, "g7" => vm.UseG7, "pressure" => !vm.UseAltitude, "altitude" => vm.UseAltitude,
        "latitude" or "azimuth" => vm.Coriolis, _ => true,
    };

    static JsonNode Ballistic(BallisticViewModel vm) => Node(new
    {
        header = vm.LoadHeader,
        model = vm.HasModelLabel ? vm.ModelLabel : null, file = vm.FileName,
        sources = vm.Sources.Select(s => s.Text), source = vm.Sources.ToList().IndexOf(vm.SelectedSource),
        useG7 = vm.UseG7, useAltitude = vm.UseAltitude,
        inputs = BallisticKeys.Where(k => Shown(vm, k)).ToDictionary(k => k, k => (object)new
        {
            text = Input(vm, k).Text, unit = Input(vm, k).Unit, valid = Input(vm, k).Valid,
        }),
        checks = new[] { vm.TwistRightHand, vm.PowderTempCorrection, vm.WindClock, vm.Coriolis, vm.SpinDrift, vm.AeroJump },
        message = vm.Message, summary = vm.Summary,
        headers = vm.Rows.Count > 0 ? vm.Headers : null,
        rows = vm.Rows.Select(r => new[] { r.Range, r.Drop, r.ElevationMil, r.ElevationMoa, r.Wind, r.WindageMil, r.WindageMoa, r.Velocity, r.Energy, r.Time, r.Mach }),
        subsonic = vm.Rows.Select(r => r.Subsonic),
    });

    static JsonNode BallisticWeb(WebTool w)
    {
        var all = w.Rows.Where(r => (string?)r["kind"] == "note").ToList();
        var header = all.FirstOrDefault(r => (string?)r["tone"] == "strong");   // GMP's load header, above the model and file
        var notes = all.Where(r => r != header).ToList();
        var model = notes.Count > 1 && (string?)notes[0]["tone"] == "dim" && (string?)notes[1]["tone"] == "dim" ? (string?)notes[0]["text"] : null;
        var cells = w.Row("table")?["cells"]?.AsArray().Select(c => c!.AsArray().Select(x => (string)x!).ToArray()).ToList() ?? [];
        return Node(new
        {
            header = (string?)header?["text"],
            model, file = (string?)notes[model != null ? 1 : 0]["text"],
            sources = w.Row("source")!["choices"], source = (int?)w.Row("source")!["choice"],
            useG7 = (int?)w.Row("drag")!["choice"] == 1, useAltitude = (int?)w.Row("airMode")!["choice"] == 1,
            inputs = BallisticKeys.Where(k => w.Row(k) != null).ToDictionary(k => k, k => (object)new
            {
                text = (string?)w.Row(k)!["text"], unit = (string?)w.Row(k)!["unit"], valid = w.Row(k)!["error"] == null,
            }),
            checks = new[] { "twistRightHand", "powderTempCorrection", "windClock", "coriolis", "spinDrift", "aeroJump" }.Select(k => (bool?)w.Row(k)!["checked"]),
            message = notes.FirstOrDefault(r => (string?)r["tone"] == "warn")?["text"]?.GetValue<string>() ?? "",
            summary = notes.LastOrDefault(r => r["tone"] == null && (string?)r["text"] != "")?["text"]?.GetValue<string>() ?? "",
            headers = w.Row("table")?["cols"],
            rows = cells.Select(c => c.Select((x, i) => i == 7 ? x.Replace(" ▽", "") : x).ToArray()),
            subsonic = cells.Select(c => c[7].EndsWith(" ▽", StringComparison.Ordinal)),
        });
    }

    [Fact]
    public async Task PowderSearch() => await On(OneLoad, async (gmp, id) =>
    {
        gmp.Main.OpenPowderSearchCommand.Execute(null);
        var vm = gmp.Window<PowderSynthesisViewModel>();
        await using var web = await WebTool.Open("powder-search", id);
        try
        {
            Same(Synth(vm), SynthWeb(web), "powder search opened");
            vm.ToleranceText = "50"; await web.Set("tolerance", "50");   // ‰ around the load powder's factor
            vm.FindCommand.Execute(null);
            await web.Do("find");
            Same(Synth(vm), SynthWeb(web), "powder search found");
            for (int i = 0; i < Math.Min(3, vm.Found.Count); i++)
            {
                vm.SelectedFound = vm.Found[i];
                vm.AddCommand.Execute(null);
                await web.Set("found", choice: i);
                await web.Do("add");
            }
            Same(Synth(vm), SynthWeb(web), "powder search, three powders added");
            Assert.True(vm.Powders.Count > 0, "GMP found no powder to search with");

            // a fresh session has no target (GMP: Synth_NoTarget): a muzzle velocity of 850 m/s within 800 to 900
            vm.V.Enabled = true; await web.Set("v.on", @checked: true);
            foreach (var (k, t) in new[] { ("target", "850"), ("min", "800"), ("max", "900") })
            {
                if (k == "target") vm.V.TargetText = t; else if (k == "min") vm.V.MinText = t; else vm.V.MaxText = t;
                await web.Set("v." + k, t);
            }
            Same(Synth(vm), SynthWeb(web), "powder search, velocity target ticked");
            await vm.StartCommand.ExecuteAsync(null);
            for (var end = Environment.TickCount64 + 120_000; vm.Busy; await Task.Delay(50))
                Assert.True(Environment.TickCount64 < end, "GMP's powder search did not finish");
            await web.Do("start");
            for (var end = Environment.TickCount64 + 120_000; web.Busy; await web.Refresh())
            {
                Assert.True(Environment.TickCount64 < end, "GMP Web's powder search did not finish");
                await Task.Delay(100);
            }
            Same(Synth(vm), SynthWeb(web), "powder search ran");
            Assert.True(vm.Results.Count > 0, "GMP's powder search gave no results");
            if (vm.Results.Count > 1)
            {
                vm.SelectedResult = vm.Results[1];
                await web.Set("results", choice: 1);
                Same(Synth(vm), SynthWeb(web), "powder search, second result");
            }
        }
        finally { vm.Cancel(); }
    });

    static JsonNode Synth(PowderSynthesisViewModel vm) => Node(new
    {
        factor = vm.FactorIndex, loadFactor = vm.LoadFactorText, range = vm.RangeIndex, source = vm.SourceIndex, tolerance = vm.ToleranceText,
        findStatus = vm.FindStatus, found = vm.Found.Select(f => f.Text), powders = vm.Powders.Select(f => f.Text),
        targets = new[] { vm.P, vm.V, vm.Bt, vm.Blt }.Select(r => new { on = r.Enabled, target = r.Enabled ? r.TargetText : null, min = r.Enabled ? r.MinText : null, max = r.Enabled ? r.MaxText : null }),
        lv = new { on = vm.LvEnabled, min = vm.LvEnabled ? vm.LvMinText : null, max = vm.LvEnabled ? vm.LvMaxText : null },
        z = new { on = vm.ZEnabled, min = vm.ZEnabled ? vm.ZMinText : null },
        filters = vm.Filters.Select(f => new { label = f.Label, on = f.Enabled, min = f.Enabled ? f.Min : (bool?)null, max = f.Enabled && f.HasMax ? f.Max : (bool?)null }),
        progress = vm.ProgressText,
        results = vm.Results.Select(r => new { title = r.Name, cells = r.Cells.Select(c => new { text = c.Text, bold = c.Bold, tone = c.Tone }), mark = r.Hazard ? "hazard" : r.WarnOnly ? "warn" : null }),
        selected = vm.SelectedResult is { } sr ? vm.Results.IndexOf(sr) : (int?)null,
        chartTitle = vm.Chart.Title.Length > 0 ? vm.Chart.Title : " ",
        values = vm.Chart.Values.Select(v => new { label = v.Label, text = v.Text }),
    });

    static JsonNode SynthWeb(WebTool w)
    {
        string? T(string k) => (string?)w.Row(k)?["text"];
        bool? C(string k) => (bool?)w.Row(k)?["checked"];
        var data = w.Rows.Where(r => (string?)r["group"] == "data").ToList();
        var list = w.Row("results");
        var right = w.Rows.Where(r => (string?)r["kind"] == "panel").Skip(1).FirstOrDefault()?["rows"]?.AsArray().ToList() ?? [];
        var findBtn = data.FindIndex(r => (string?)r["kind"] == "button");
        return Node(new
        {
            factor = (int?)w.Row("factor")!["choice"], loadFactor = w.Info(Strings.Get("Synth_LoadFactor")), range = (int?)w.Row("range")!["choice"],
            source = (int?)w.Row("source")!["choice"], tolerance = T("tolerance"),
            findStatus = findBtn + 1 < data.Count && (string?)data[findBtn + 1]["kind"] == "note" ? (string?)data[findBtn + 1]["text"] : "",
            found = w.Row("found")?["cells"]?.AsArray().Select(c => (string?)c![0]) ?? [],
            powders = w.Row("powders")?["cells"]?.AsArray().Select(c => (string?)c![0]) ?? [],
            targets = new[] { "p", "v", "bt", "blt" }.Select(k => new { on = C(k + ".on"), target = T(k + ".target"), min = T(k + ".min"), max = T(k + ".max") }),
            lv = new { on = C("lv.on"), min = T("lv.min"), max = T("lv.max") },
            z = new { on = C("z.on"), min = T("z.min") },
            filters = Enumerable.Range(0, 100).TakeWhile(i => w.Row($"f{i}.on") != null)
                .Select(i => new { label = (string?)w.Row($"f{i}.on")!["label"], on = C($"f{i}.on"), min = C($"f{i}.min"), max = C($"f{i}.max") }),
            progress = Progress(w),
            results = list?["items"]?.AsArray().Select(i => new
            {
                title = (string?)i!["title"],
                cells = i["cells"]!.AsArray().Select(c => new { text = (string?)c!["text"], bold = (bool?)c["bold"] ?? false, tone = (int?)c["tone"] ?? -1 }),
                mark = (string?)i["mark"],
            }).ToArray() ?? [],
            selected = (int?)list?["choice"],
            chartTitle = right.Count > 0 ? (string?)right[0]!["label"] : null,
            values = right.Where(r => (string?)r!["kind"] == "info").Select(r => new { label = (string?)r!["label"], text = (string?)r["text"] }),
        });
    }

    /// <summary>GMP's ProgressText: the note right over the Results heading ("" when there is none).</summary>
    static string Progress(WebTool w)
    {
        var rows = w.Rows;
        var i = rows.FindIndex(r => (string?)r["kind"] == "heading" && (string?)r["label"] == Strings.Get("Synth_TabResults"));
        return i > 0 && (string?)rows[i - 1]["kind"] == "note" && rows[i - 1]["group"] == null ? (string?)rows[i - 1]["text"] ?? "" : "";
    }

    [Fact]
    public async Task PowderCalibration() => await On(MeasuredLoad, async (gmp, id) =>
    {
        gmp.Main.OpenPowderCalibrationCommand.Execute(null);
        var vm = gmp.Window<PowderCalibrationViewModel>();
        await using var web = await WebTool.Open("powder-calibration", null, new { load = id });
        try
        {
            await Settle(vm);
            Same(Calibration(vm), CalibrationWeb(web), "powder calibration opened");
            await vm.AddOpenLoadsCommand.ExecuteAsync(null);
            await Settle(vm);
            await web.Do("add-open");
            await web.Refresh();
            Same(Calibration(vm), CalibrationWeb(web), "powder calibration, open loads added");
            Assert.True(vm.Powders.Count > 0, "GMP's powder calibration took no powder from the open loads");
        }
        finally
        {
            if (vm.ClearCommand.CanExecute(null)) await vm.ClearCommand.ExecuteAsync(null);
            await web.Do("clear");
            await web.Do("clear-yes");   // the web keeps the list in its prefs (GMP: in the session)
        }
    });

    static async Task Settle(PowderCalibrationViewModel vm)
    {
        try { await vm.Ready.WaitAsync(TimeSpan.FromSeconds(90)); } catch (Exception) { }
        try { await Task.WhenAll(vm.Computing, vm.Bnp1SeedTask).WaitAsync(TimeSpan.FromSeconds(90)); } catch (Exception) { }
    }

    static JsonNode Calibration(PowderCalibrationViewModel vm) => Node(new
    {
        files = vm.Powders.SelectMany(p => new[] { p.Name }.Concat(p.Files.Select(f => "    " + f.Name))),
        checks = vm.Powders.SelectMany(p => new[] { p.IsChecked }.Concat(p.Files.Select(f => f.IsChecked))),
        parameters = vm.Parameters.Select(p => new { name = p.Name, text = p.Text, unit = p.ShowsUnitText ? p.Unit : null }),
        locks = vm.ShowKolbe ? [] : vm.Parameters.Where(p => p.Lockable).Select(p => p.IsLocked).ToArray(),
        fitGordons = (bool?)vm.FitGordons, fitKolbe = (bool?)vm.KolbeTicked, show = vm.CanShowBoth ? (int?)(vm.ShowKolbe ? 1 : 0) : null, weight = vm.PressureWeight.ToString("0.00", Inv),
        warnings = vm.HasWarnings ? vm.Warnings.Select(x => $"{x.Label}: {x.Text}").Prepend(vm.WarningsHeading).ToArray() : [],
        log = vm.Log.TakeLast(8),
    });

    static JsonNode CalibrationWeb(WebTool w)
    {
        var files = w.Row("files")!;
        var warn = w.Rows.SkipWhile(r => w.Key(r) != "offsets").Skip(1).TakeWhile(r => (string?)r["kind"] is "heading" or "note" && (string?)r["text"] != "Log" && (string?)r["label"] != "Log").ToList();
        var log = w.Rows.SkipWhile(r => (string?)r["label"] != "Log").Skip(1).Where(r => (string?)r["kind"] == "note").Select(r => (string?)r["text"]);
        return Node(new
        {
            files = files["cells"]!.AsArray().Select(c => ((string?)c![0])?.Replace('\u00A0', ' ')),   // the page indents with no-break spaces
            checks = files["checks"]!.AsArray().Select(c => (bool?)c),
            parameters = w.Rows.Where(r => w.Key(r)?.StartsWith("p:", StringComparison.Ordinal) == true)
                .Select(r => new { name = (string?)r["label"], text = (string?)r["text"], unit = (string?)r["unit"] }),
            locks = w.Rows.Where(r => w.Key(r)?.StartsWith("lock:", StringComparison.Ordinal) == true).Select(r => (bool?)r["checked"]),
            fitGordons = (bool?)w.Row("fit-gordons")!["checked"], fitKolbe = (bool?)w.Row("fit-kolbe")!["checked"],
            show = (int?)w.Row("show")?["choice"], weight = (string?)w.Row("weight")!["text"],
            warnings = warn.Select(r => (string?)(r["label"] ?? r["text"])).ToArray(),
            log,
        });
    }

    // ---- both sides ----

    /// <summary>The load opened on both sides (metric, the web's default), the steps, then the web's session closed.</summary>
    static async Task On(string load, Func<Gmp, string, Task> steps)
    {
        using var gmp = await Gmp.OpenAsync(Path.Combine(Loads, load + ".grtload"));
        var id = (string)(await Post("/api/open", new { file = load + ".grtload" }))["id"]!;
        try
        {
            await Post($"/api/s/{id}/units", new { key = "metric" });
            await steps(gmp, id);
        }
        finally { await Delete($"/api/s/{id}"); }
    }

    /// <summary>A GMP Web dialog over /api/tool: its last answer (the view), its inputs and buttons.</summary>
    sealed class WebTool : IAsyncDisposable
    {
        public string Id { get; }
        public JsonNode View { get; private set; }

        WebTool(string id, JsonNode view) { Id = id; View = view; }

        public static async Task<WebTool> Open(string name, string? session, object? args = null)
        {
            var v = await Post($"/api/tool/{name}", new { session, args = args ?? new { } });
            Assert.True(v["tool"] != null, $"{name} opened no dialog: {v.ToJsonString()}");
            return new WebTool((string)v["id"]!, v);
        }

        void Take(JsonNode v)
        {
            Assert.True(v["tool"] != null || (bool?)v["close"] == true, $"no dialog in {v.ToJsonString()}");
            if (v["tool"] != null) View = v;
            Error = (string?)v["error"];
        }

        public string? Error { get; private set; }
        public async Task Set(string key, string? text = null, int? choice = null, bool? @checked = null) =>
            Take(await Post($"/api/tool/{Id}/set", new { key, text, choice, @checked }));
        public async Task Do(string action, string? data = null) => Take(await Post($"/api/tool/{Id}/do", new { action, data }));
        public async Task Refresh() => Take(await Get($"/api/tool/{Id}"));

        public List<JsonNode> Rows
        {
            get
            {
                var all = new List<JsonNode>();
                void Add(JsonArray? rows)
                {
                    foreach (var r in rows ?? [])
                    {
                        all.Add(r!);
                        if ((string?)r!["kind"] == "panel") Add(r["rows"]?.AsArray());
                    }
                }
                Add(View["tool"]!["rows"]!.AsArray());
                return all;
            }
        }

        public string? Key(JsonNode r) => (string?)r["key"];
        public JsonNode? Row(string key) => Rows.FirstOrDefault(r => Key(r) == key);
        public JsonNode? InfoRow(string label) => Rows.FirstOrDefault(r => (string?)r["kind"] == "info" && (string?)r["label"] == label);
        public string? Info(string label) => (string?)InfoRow(label)?["text"];
        public List<string> Notes(string tone) =>
            Rows.Where(r => (string?)r["kind"] == "note" && (string?)r["tone"] == tone).Select(r => (string?)r["text"] ?? "").ToList();
        public bool Enabled(string action) =>
            View["tool"]!["actions"]!.AsArray().FirstOrDefault(a => (string?)a!["name"] == action) is { } a && (bool?)a["enabled"] != false;
        public bool Busy => (bool?)View["tool"]?["busy"] == true;

        public async ValueTask DisposeAsync() => await Delete($"/api/tool/{Id}");
    }
}
