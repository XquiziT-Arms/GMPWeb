// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb.Static.Tests;

/// <summary>perf-lag: GMP Web's compute (WebCompute.Run, the speed caution's runs kept per charge) and its
/// kept chart JSON give what GMP's own give: the same outcome, caution and chart, after edits and on kept answers.</summary>
public class WebComputeTests
{
    static IEnumerable<string> MeasuredLoads() =>
        Directory.GetFiles(Path.Combine(Fixture.Validation, "loads"), "*.grtload").Order(StringComparer.Ordinal)
            .Where(f => ChronoVsSim.Usable(ChronoVsSim.Charges(XDocument.Load(f))));

    static void Same(XDocument load, Settings settings, string what)
    {
        var gmp = Workspace.Default(load, settings, CancellationToken.None);
        for (int i = 0; i < 2; i++)   // the second time from the kept rows
        {
            var web = WebCompute.Run(load, settings, CancellationToken.None);
            Assert.True(Equals(gmp.Ahead, web.Ahead), $"{what}: caution {gmp.Ahead} vs {web.Ahead}");
            Assert.Equal(gmp.MainChargeKg, web.MainChargeKg);
            Assert.Equal(gmp.Note, web.Note);
            Assert.Equal(gmp.Steps.Count, web.Steps.Count);
            Assert.Equal(gmp.Main.MuzzleVelocity, web.Main.MuzzleVelocity);
            Assert.Equal(gmp.Main.MaxPressure, web.Main.MaxPressure);
        }
    }

    static XElement Appendix(XDocument d) => d.Root!.Element("InnerBallistikInput")!.Element("appendix")!;
    static IEnumerable<XElement> Shots(XDocument d) => Appendix(d).Descendants("shot");

    [Fact]
    public void Caution_is_GMPs_on_every_measured_load_and_after_edits()
    {
        var loads = MeasuredLoads().ToList();
        Assert.True(loads.Count >= 5, $"only {loads.Count} measured validation loads");
        var settings = new Settings();
        int compared = 0;
        foreach (var f in loads)
        {
            var name = Path.GetFileName(f);
            var d = XDocument.Load(f);
            Same(d, settings, name);
            Same(d, settings with { MAirEnabled = true }, name + " (other settings)");

            // a shot's speed changed, then left out of the stats
            if (Shots(d).FirstOrDefault(s => s.Attribute("velocity") != null) is { } shot)
            {
                var v = double.Parse(shot.Attribute("velocity")!.Value, CultureInfo.InvariantCulture);
                shot.SetAttributeValue("velocity", (v + 7.5).ToString("R", CultureInfo.InvariantCulture));
                Same(d, settings, name + " (a speed changed)");
                shot.SetAttributeValue("excludefromsummary", "true");
                Same(d, settings, name + " (a shot left out)");
            }
            // a charge's mass changed
            if (Appendix(d).Descendants("charge").FirstOrDefault(c => c.Attribute("value") != null) is { } charge)
            {
                var m = double.Parse(charge.Attribute("value")!.Value, CultureInfo.InvariantCulture);
                charge.SetAttributeValue("value", (m * 1.01).ToString("R", CultureInfo.InvariantCulture));
                Same(d, settings, name + " (a charge's mass changed)");
            }
            // a load field outside the appendix (the engine's inputs: every row runs again)
            if (d.Descendants("input").FirstOrDefault(i => (string?)i.Attribute("name") == "oal") is { } oal)
            {
                var o = double.Parse(oal.Attribute("value")!.Value, CultureInfo.InvariantCulture);
                oal.SetAttributeValue("value", (o - 0.5).ToString("R", CultureInfo.InvariantCulture));
                Same(d, settings, name + " (OAL changed)");
            }
            // the Measurement tabs closed one by one
            while (Appendix(d).Elements("measurement").FirstOrDefault() is { } tab)
            {
                tab.Remove();
                Same(d, settings, name + " (a tab closed)");
            }
            compared++;
        }
        Assert.Equal(loads.Count, compared);
    }

    [Fact]
    public void Appendix_out_of_place_or_with_engine_names_is_not_kept()
    {
        var d = XDocument.Load(MeasuredLoads().First());
        Assert.NotNull(WebCompute.EngineKey(d, new Settings()));
        Assert.Null(WebCompute.EngineKey(d, new Settings { Model = InteriorModel.Bnp1 }));
        var withInput = new XDocument(d);
        Appendix(withInput).Add(new XElement("input", new XAttribute("name", "oal"), new XAttribute("value", "1")));
        Assert.Null(WebCompute.EngineKey(withInput, new Settings()));
        var withLadder = new XDocument(d);
        Appendix(withLadder).Add(new XElement("laddersteps"));
        Assert.Null(WebCompute.EngineKey(withLadder, new Settings()));
        var elsewhere = new XDocument(d);
        elsewhere.Root!.Add(new XElement("appendix"));
        Assert.Null(WebCompute.EngineKey(elsewhere, new Settings()));
    }

    /// <summary>WebCompute.Run copies Workspace.Default's steps: a GMP sync that changes them fails here, so the copy is
    /// looked at again.</summary>
    [Fact]
    public void Workspace_Default_is_still_what_WebCompute_copies()
    {
        var src = File.ReadAllText(Path.Combine(Fixture.GmpRoot, "src", "Grt.Core", "Workspace.cs"));
        var start = src.IndexOf("public static ComputeOutcome Default(XDocument load, Settings settings, CancellationToken ct)", StringComparison.Ordinal);
        Assert.True(start >= 0, "Workspace.Default not found");
        var body = src[start..src.IndexOf("\n    }", start, StringComparison.Ordinal)];
        static string Flat(string s) => string.Join(" ", s.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(Flat("""
            public static ComputeOutcome Default(XDocument load, Settings settings, CancellationToken ct)
            {
                var o = LadderDriver.Compute(load, settings, null, ct);
                try { return o with { Ahead = ChronoVsSim.Ahead(load, settings, o.MainChargeKg, ct) }; }
                catch (Exception e) when (e is not OperationCanceledException) { return o; }
            """), Flat(body));
        var ahead = File.ReadAllText(Path.Combine(Fixture.GmpRoot, "src", "Grt.Core", "ChronoVsSim.cs"));
        Assert.Contains("Usable(charges) && chargeKg > 0 ? Ahead(Compute(load, settings, charges, ct), chargeKg) : null", Flat(ahead));
    }

    /// <summary>The chart JSON a state carries, kept or not, is the one a new ChartPainter.Measure gives: on opening,
    /// after a load field changed (new curves) and after Undo (the first chart again, from what was kept).</summary>
    [Fact]
    public async Task Kept_chart_is_the_measured_one()
    {
        var id = await Fixture.Open(Fixture.Loads[2]);
        try
        {
            var s = Fixture.St.Sessions.All.Single(x => x.Id == id);
            var size = new ChartSize(1013, 577, 1.0);   // a size no other test uses
            async Task<string> Check(string what)
            {
                Assert.True(await s.WaitComputedAsync(TimeSpan.FromSeconds(60)), what);
                lock (s.Gate)
                {
                    var l = Grt.App.Views.ChartPainter.Measure(s.Vm, size.W, size.H, size.Text)
                        ?? Grt.App.Views.ResultsChartLayout.Of(s.Vm, size.W, size.H, size.Text);
                    var fresh = JsonSerializer.Serialize(StateJson.Chart(s.Vm, l));
                    Assert.True(fresh == JsonSerializer.Serialize(StateJson.Chart(s.Vm, size)), what + ": first");
                    Assert.True(fresh == JsonSerializer.Serialize(StateJson.Chart(s.Vm, size)), what + ": kept");
                    return fresh;
                }
            }
            var opened = await Check("opened");
            Assert.Equal(200, (await Fixture.Send("POST", $"/api/s/{id}/field", """{"key":"propellant.mc","text":"2.700"}""")).Status);
            Assert.NotEqual(opened, await Check("charge changed"));
            Assert.Equal(200, (await Fixture.Send("POST", $"/api/s/{id}/undo")).Status);
            Assert.Equal(opened, await Check("undone"));
        }
        finally { await Fixture.Close(id); }
    }

    // ---- outcome-cache: the load and its ladder kept per engine key ----

    static readonly JsonSerializerOptions DeepJson = new()
    {
        IncludeFields = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    /// <summary>Every value of an outcome but the caution (results with all their points, steps, compare, note).</summary>
    static string Deep(ComputeOutcome o) => JsonSerializer.Serialize(o with { Ahead = null }, DeepJson);

    static string Load035 => Path.Combine(Fixture.Validation, "loads",
        "035 6.5 CM Hybrid 130 ELD-M VV N550 39.5 to 45.5 gr 2.800 COAL 10 Step Ladder (Chrono vs Sim.grtload");

    /// <summary>BNP1 settings whose resolver gives <paramref name="powder"/>'s current value (a box, so a test can change
    /// the powder under the same settings, as the store can).</summary>
    static Settings Bnp1(StrongBox<Bnp1Powder?> powder, bool compare = false) =>
        new() { Model = InteriorModel.Bnp1, CompareGrt = compare, Bnp1Powder = _ => powder.Value };

    /// <summary>The powder GMP Web's BNP1 store resolves for load 035 (a real one, so the runs have numbers).</summary>
    static Bnp1Powder StorePowder() => Fixture.St.Bnp1.Resolve(XDocument.Load(Load035)) ?? throw new InvalidOperationException("no BNP1 powder for 035");

    static void SetOal(XDocument d, double delta)
    {
        var oal = d.Descendants("input").First(i => (string?)i.Attribute("name") == "oal");
        var o = double.Parse(oal.Attribute("value")!.Value, CultureInfo.InvariantCulture);
        oal.SetAttributeValue("value", (o + delta).ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>A kept outcome is the fresh one, bit for bit, on Gordon's model, BNP1 (with and without Compare with GRT)
    /// and BNP1 through GMP Web's own powder store; an appendix-only change (each Measurement tab closed, a chrono value)
    /// is a hit, and the caution after it is Workspace.Default's.</summary>
    [Fact]
    public void Kept_outcome_is_the_fresh_one_and_appendix_changes_hit()
    {
        var powder = new StrongBox<Bnp1Powder?>(StorePowder());
        var store = Fixture.St.Settings with { Model = InteriorModel.Bnp1 };
        Assert.NotNull(store.Bnp1Powder);
        var cases = new (string Name, Settings Settings)[]
        {
            ("Gordon's", new Settings()),
            ("BNP1", Bnp1(powder)),
            ("BNP1 + Compare", Bnp1(powder, compare: true)),
            ("BNP1 store", store),
        };
        var files = new[] { Load035 }.Concat(MeasuredLoads().Where(f => f != Load035).Take(2)).ToList();
        int hits = 0;
        foreach (var f in files)
            foreach (var (name, settings) in cases)
            {
                var what = $"{Path.GetFileName(f)} {name}";
                var kept = new WebCompute.Outcomes(WebCompute.OutcomesKept);
                var d = XDocument.Load(f);
                var fresh = Deep(LadderDriver.Compute(d, settings, null, CancellationToken.None));
                var first = WebCompute.Run(d, settings, CancellationToken.None, kept, out var hit);
                Assert.False(hit, what + ": first run");
                Assert.True(fresh == Deep(first), what + ": first run is LadderDriver's");
                Assert.NotNull(WebCompute.EngineKey(d, settings));   // kept (the store resolves a powder for the load)

                // a chrono value changed, then each Measurement tab closed: the engine sees nothing new
                if (Shots(d).FirstOrDefault(s => s.Attribute("velocity") != null) is { } shot)
                {
                    var v = double.Parse(shot.Attribute("velocity")!.Value, CultureInfo.InvariantCulture);
                    shot.SetAttributeValue("velocity", (v + 7.5).ToString("R", CultureInfo.InvariantCulture));
                }
                while (true)
                {
                    var web = WebCompute.Run(d, settings, CancellationToken.None, kept, out hit);
                    Assert.True(hit, what + ": appendix-only change kept");
                    hits++;
                    Assert.True(fresh == Deep(web), what + ": kept is fresh");
                    Assert.Same(first.Main, web.Main);
                    Assert.True(Equals(Workspace.Default(d, settings, CancellationToken.None).Ahead, web.Ahead), what + ": caution");
                    if (Appendix(d).Elements().FirstOrDefault(e => e.Name.LocalName.Equals("measurement", StringComparison.OrdinalIgnoreCase)) is not { } tab) break;
                    tab.Remove();
                }
                Assert.Equal(1, kept.Count);
            }
        Assert.True(hits >= files.Count * cases.Length * 2, $"only {hits} hits");
    }

    /// <summary>A load field, a setting and the BNP1 powder (changed in the store under the same settings) each run the
    /// engine again, and Undo back to a load seen before is kept; the answers are the fresh ones every time.</summary>
    [Fact]
    public void Engine_input_changes_miss_and_Undo_hits()
    {
        var real = StorePowder();
        var powder = new StrongBox<Bnp1Powder?>(real);
        foreach (var settings in new[] { new Settings(), Bnp1(powder) })
        {
            var what = settings.Model.ToString();
            var kept = new WebCompute.Outcomes(WebCompute.OutcomesKept);
            var d = XDocument.Load(Load035);
            void Expect(bool hit, Settings s, string step)
            {
                var fresh = Deep(LadderDriver.Compute(d, s, null, CancellationToken.None));
                var web = WebCompute.Run(d, s, CancellationToken.None, kept, out var got);
                Assert.True(hit == got, $"{what} {step}: {(hit ? "kept" : "run")} expected");
                Assert.True(fresh == Deep(web), $"{what} {step}: fresh");
            }
            Expect(false, settings, "open");
            var opened = WebCompute.Run(d, settings, CancellationToken.None, kept, out _);
            SetOal(d, -0.5);
            Expect(false, settings, "OAL changed");
            SetOal(d, +0.5);
            Expect(true, settings, "OAL undone");
            var mc = d.Root!.Element("InnerBallistikInput")!.Element("propellant")!.Elements("input").First(i => (string?)i.Attribute("name") == "mc");
            var charge = mc.Attribute("value")!.Value;
            mc.SetAttributeValue("value", (double.Parse(charge, CultureInfo.InvariantCulture) * 1.02).ToString("R", CultureInfo.InvariantCulture));
            Expect(false, settings, "charge changed");
            Assert.NotEqual(Deep(opened), Deep(WebCompute.Run(d, settings, CancellationToken.None, kept, out _)));   // the engine saw it
            mc.SetAttributeValue("value", charge);
            Expect(true, settings, "charge undone");
            Expect(false, settings with { MAirEnabled = true }, "a setting changed");
            Expect(true, settings, "the setting back");
            // the load's own model, written quietly after its first run: the settings carry it, the engine never reads it
            var own = new XElement("input", new XAttribute("name", LoadModel.ModelName), new XAttribute("value", "grt"),
                new XAttribute("unit", ""), new XAttribute("type", "string"), new XAttribute("descr", ""));
            d.Root!.Element("InnerBallistikInput")!.Element("propellant")!.Add(own);
            Expect(true, settings, "the load's own model written");
            own.Remove();
            if (settings.Model == InteriorModel.Bnp1)
            {
                Expect(false, settings with { Bnp1HeatLoss = 0.5 }, "heat loss changed");
                powder.Value = real with { Ba = real.Ba * 1.1 };   // the store's powder changed, the settings did not
                Expect(false, settings, "powder changed");
                Assert.NotEqual(Deep(opened), Deep(WebCompute.Run(d, settings, CancellationToken.None, kept, out _)));   // the engine saw it
                powder.Value = real with { Base = real.Base == Bnp1Base.Single ? Bnp1Base.Double : Bnp1Base.Single };
                Expect(false, settings, "powder base changed");
                powder.Value = real with { Seeded = !real.Seeded };
                Expect(false, settings, "powder seeded flag changed");
                powder.Value = real with { };
                Expect(true, settings, "powder back (an equal value)");
                powder.Value = null;   // no powder: never kept (GMP's own run, an invalid result)
                Expect(false, settings, "no powder");
                Expect(false, settings, "no powder again");
                powder.Value = real;
            }
        }
    }

    /// <summary>A canceled run keeps nothing; a store that throws is not kept either (GMP's run then gives its invalid
    /// result); the LRU drops the oldest key.</summary>
    [Fact]
    public void Canceled_and_failed_runs_are_not_kept_and_the_oldest_goes()
    {
        var d = XDocument.Load(Load035);
        var kept = new WebCompute.Outcomes(2);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => WebCompute.Run(d, new Settings(), cts.Token, kept, out _));
        }
        Assert.Equal(0, kept.Count);
        WebCompute.Run(d, new Settings(), CancellationToken.None, kept, out var hit);
        Assert.False(hit);

        var throwing = new Settings { Model = InteriorModel.Bnp1, Bnp1Powder = _ => throw new IOException("store") };
        Assert.Null(WebCompute.EngineKey(d, throwing));
        var bad = WebCompute.Run(d, throwing, CancellationToken.None, kept, out hit);
        Assert.False(hit);
        Assert.True(bad.Main.invalidPropellant);
        Assert.Equal(1, kept.Count);

        WebCompute.Run(d, new Settings { MAirEnabled = true }, CancellationToken.None, kept, out _);
        WebCompute.Run(d, new Settings { MPsEnabled = true }, CancellationToken.None, kept, out _);
        Assert.Equal(2, kept.Count);
        WebCompute.Run(d, new Settings(), CancellationToken.None, kept, out hit);
        Assert.False(hit);   // the first key went when the third came
        WebCompute.Run(d, new Settings { MPsEnabled = true }, CancellationToken.None, kept, out hit);
        Assert.True(hit);
    }

    /// <summary>No mutation leak: the outcome the view model was shown, through a load field change and Undo back (the
    /// second time from the kept one), is still bit for bit a fresh run of the same load, and the outcome kept for it is
    /// the one shown.</summary>
    [Fact]
    public async Task Kept_outcome_is_unchanged_after_the_view_model_showed_it()
    {
        var id = await Fixture.Open(Fixture.Loads[0]);
        try
        {
            var s = Fixture.St.Sessions.All.Single(x => x.Id == id);
            (ComputeOutcome O, XDocument Load, Settings Settings) Shown()
            {
                lock (s.Gate)
                    return (s.Vm.Outcome!, s.Vm.Document.Snapshot(), Fixture.St.Settings);
            }
            Assert.True(await s.WaitComputedAsync(TimeSpan.FromSeconds(60)), "opened");
            var opened = Shown();
            Assert.Equal(200, (await Fixture.Send("POST", $"/api/s/{id}/field", """{"key":"propellant.mc","text":"2.700"}""")).Status);
            Assert.True(await s.WaitComputedAsync(TimeSpan.FromSeconds(60)), "changed");
            Assert.NotSame(opened.O.Main, Shown().O.Main);
            Assert.Equal(200, (await Fixture.Send("POST", $"/api/s/{id}/undo")).Status);
            Assert.True(await s.WaitComputedAsync(TimeSpan.FromSeconds(60)), "undone");
            var undone = Shown();
            Assert.Same(opened.O.Main, undone.O.Main);   // the kept one
            var fresh = Deep(LadderDriver.Compute(undone.Load, undone.Settings, null, CancellationToken.None));
            Assert.True(fresh == Deep(undone.O), "kept outcome changed after it was shown");
        }
        finally { await Fixture.Close(id); }
    }
}
