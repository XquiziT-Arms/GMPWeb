// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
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
}
