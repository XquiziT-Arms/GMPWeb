// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>smoke.mjs's check through the router: the headline against Gordon's Reloading Tool's own result.</summary>
public class ValidationTests
{
    // "3948 bar", "57,260 psi", "834.0 m/s", "2736 fps" → the value in bar or m/s (smoke.mjs's tables)
    static readonly Dictionary<string, double> ToBar = new() { ["bar"] = 1, ["psi"] = 0.0689475729, ["MPa"] = 10, ["kPa"] = 0.01, ["kg/cm²"] = 0.980665, ["atm"] = 1.01325 };
    static readonly Dictionary<string, double> ToMs = new() { ["m/s"] = 1, ["fps"] = 0.3048, ["ft/s"] = 0.3048 };

    static double Value(string? text, Dictionary<string, double> table)
    {
        var m = Regex.Match(text ?? "", @"^\s*(-?[\d,]*\.?\d+)\s*(\S+)");
        return m.Success && table.TryGetValue(m.Groups[2].Value, out var f)
            ? double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture) * f : double.NaN;
    }

    static void Within1Percent(string what, double got, double want)
    {
        var off = Math.Abs(got - want) / want;
        Assert.True(double.IsFinite(off) && off <= 0.01, $"{what}: {got} against {want}");
    }

    public static TheoryData<string> SmokeLoads => new(Loads);

    [Theory, MemberData(nameof(SmokeLoads))]
    public async Task ValidationMatchesGordons(string load)
    {
        var refs = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Validation, "ref", load + ".json")))!["summary"]!;
        var id = await Open(load);
        try
        {
            var r = await Send("GET", "/api/s/" + Uri.EscapeDataString(id));
            Assert.Equal(200, r.Status);
            var head = r.Json()["results"]?["headline"]?.AsArray() ?? [];
            string? Head(string kind) => (string?)head.FirstOrDefault(h => (string?)h?["kind"] == kind)?["value"];
            Within1Percent($"{load}: maximum pressure (bar)", Value(Head("Pressure"), ToBar), Value((string?)refs["MaxPressure"], ToBar));
            Within1Percent($"{load}: muzzle velocity (m/s)", Value(Head("Velocity"), ToMs), Value((string?)refs["MuzzleVelocity"], ToMs));
        }
        finally { await Close(id); }
    }
}
