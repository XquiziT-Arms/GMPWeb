// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Text.Json.Nodes;
using Grt.App.ViewModels;
using static GmpWeb.Golden.Tests.Golden;

namespace GmpWeb.Golden.Tests;

/// <summary>Every validation load, opened in GMP's main window view model and in GMP Web, then the same steps on both:
/// the units button, a smaller charge, the next ladder row. After each, the load screen's numbers and texts must be
/// GMP's: the inputs (label, text, unit, locked), the results (title, model, headline, summary, warnings, ladder) and the
/// diagram (axis labels, markers, bands, each curve's peak pressure and muzzle velocity).</summary>
public sealed class LoadTests
{
    public static IEnumerable<object[]> ValidationLoads() =>
        Directory.EnumerateFiles(Path.Combine(Validation, "loads"), "*.grtload").Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal).Select(n => new object[] { n! });

    [Theory]
    [MemberData(nameof(ValidationLoads))]
    public async Task ValidationLoad_SameStepsSameScreen(string load)
    {
        using var gmp = await Gmp.OpenAsync(Path.Combine(Loads, load + ".grtload"));
        var id = (string)(await Post("/api/open", new { file = load + ".grtload" }))["id"]!;
        try
        {
            await Post($"/api/s/{id}/units", new { key = "metric" });
            Check(Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, opened");

            gmp.Doc.CycleUnitsCommand.Execute(null);
            await gmp.WaitAsync();
            await Post($"/api/s/{id}/units", new { key = "cycle" });
            Check(Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, units button");

            var mc = gmp.Doc.Groups.SelectMany(g => g.Fields).Single(f => f.Def.Section == "propellant" && f.Def.Name == "mc");
            if (!mc.IsLocked && !mc.IsMuted && !mc.HasStandIn
                && double.TryParse(mc.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var charge) && charge > 0)
            {
                var text = Math.Round(charge * 0.97, 2).ToString("0.##", CultureInfo.InvariantCulture);
                mc.Text = text;
                await gmp.WaitAsync();
                await Post($"/api/s/{id}/field", new { key = "propellant.mc", text });
                Check(Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, charge {text}");
            }

            if (gmp.Doc.HasLadder)
            {
                gmp.Doc.NextLadderRow();
                await gmp.WaitAsync();
                await Post($"/api/s/{id}/ladder", new { next = true });
                Check(Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{load}, next ladder row");
            }
        }
        finally
        {
            await Post($"/api/s/{id}/units", new { key = "metric" });   // the web's units are the app's: the next test starts metric
            await Delete($"/api/s/{id}");
        }
    }

    /// <summary>What the load screen shows in GMP, in GMP Web's state names (StateJson.Of).</summary>
    internal static JsonNode Expect(DocumentViewModel vm) => Node(new
    {
        grids = new
        {
            left = Fields(vm.LeftRows),
            projectile = Fields(vm.ProjectileShownRows),   // GMP's DocumentView binds the shown list (BNP1 alone: no Initial pressure / Bullet resistance)
            propellant = Fields(vm.PropellantShownRows),
        },
        results = new
        {
            error = vm.Error,
            model = vm.ModelLabel,
            title = vm.ResultTitle,
            projectile = vm.ResultProjectile,
            line1 = vm.ResultLine1.Select(p => new { label = p.Label, value = p.Value, tail = p.Tail }),
            line2 = vm.ResultLine2.Select(p => new { label = p.Label, value = p.Value, tail = p.Tail }),
            headline = vm.Headline.Select(r => new { label = r.Label, value = r.Value, kind = r.Kind.ToString() }),
            summary = vm.Summary.Select(r => new { label = r.Label, value = r.Value, kind = r.Kind.ToString(), column = r.Column }),
            messages = vm.Messages,
            pressureLevel = vm.PressureLevel.ToString(),
            ladder = vm.LadderRows.Select(r => new
            {
                step = r.Step, charge = r.Charge, loadRatio = r.LoadRatio, maxPressure = r.MaxPressure,
                muzzleVelocity = r.MuzzleVelocity, muzzleEnergy = r.MuzzleEnergy, burnt = r.Burnt,
                caution = r.Caution, hazard = r.Hazard, isLoad = r.IsLoad, run = r.Run,
                selected = vm.SelectedLadderRow?.Run == r.Run,
            }),
        },
        chart = new
        {
            axis = vm.Axis.ToString(),
            xLabel = vm.XLabel,
            pressureLabel = vm.PressureLabel,
            velocityLabel = vm.VelocityLabel,
            energyLabel = vm.EnergyLabel,
            curves = vm.Curves.Select(c => new { label = c.Label, isMain = c.IsMain, isCompare = c.IsCompare, peak = Peak(c.Pressure), muzzle = Last(c.Velocity) }),
            markers = vm.Markers.Select(m => new { label = m.Label, x = m.X, value = m.Value }),
            bands = vm.Bands.Select(b => new { label = b.Label, p = b.Pressure }),
        },
    });

    /// <summary>The input rows by key (the web's grids also carry sections, searches and notes between them).</summary>
    static Dictionary<string, object> Fields(IReadOnlyList<object> rows) =>
        rows.OfType<FieldViewModel>().ToDictionary(f => $"{f.Def.Section}.{f.Def.Name}", f => (object)new
        {
            label = f.Label, text = f.Text, unit = f.UnitText, locked = f.IsLocked, muted = f.IsMuted,
            choice = f.Choices != null ? f.ChoiceIndex : (int?)null, isChecked = f.IsFlag ? f.IsChecked : (bool?)null,
        });

    static double? Peak(double[]? p) => p is { Length: > 0 } ? p.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max() : null;
    static double? Last(double[]? v) => v is { Length: > 0 } ? v[^1] : null;

    /// <summary>The web's state reshaped where it is sent another way: grid rows by key, each curve's peak and muzzle
    /// value from its arrays.</summary>
    static JsonNode Actual(JsonNode state)
    {
        var grids = new JsonObject();
        foreach (var (name, rows) in state["grids"]!.AsObject())
        {
            var byKey = new JsonObject();
            foreach (var r in rows!.AsArray())
                if ((string?)r!["type"] == "field") byKey[(string)r["key"]!] = r.DeepClone();
            grids[name] = byKey;
        }
        var chart = state["chart"]!.DeepClone().AsObject();
        foreach (var c in chart["curves"]!.AsArray())
        {
            var p = c!["p"]?.AsArray().Select(x => x?.GetValue<double>() ?? double.NaN).ToArray();
            var v = c["v"]?.AsArray().Select(x => x?.GetValue<double>() ?? double.NaN).ToArray();
            c["peak"] = Peak(p);
            c["muzzle"] = Last(v);
        }
        return new JsonObject { ["grids"] = grids, ["results"] = state["results"]!.DeepClone(), ["chart"] = chart };
    }

    internal static void Check(JsonNode expected, JsonNode state, string what) => Same(expected, Actual(state), what);
}
