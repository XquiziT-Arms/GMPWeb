// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json.Nodes;
using Grt.App.ViewModels;
using static GmpWeb.Golden.Tests.Golden;

namespace GmpWeb.Golden.Tests;

/// <summary>The Primer Impulse Jump on a case that isn't straight-walled. GMP's Unlock asks
/// Field_Gjump_AnyCase_Ask first; yes saves gjumpAnyCase, then a saved jump opens at once and an unsaved one still waits
/// for the Info - Primer Impulse Jump window. GMP Web's page asks the question itself and sends anyCase, then the window
/// is a second unlock. After each answer GMP Web's load screen must be GMP's after the same answer.</summary>
public sealed class UnlockTests
{
    const string Bottleneck = "000 6.5 CM 144 H4350";   // a bottleneck case, jump 0 saved

    [Fact]
    public async Task UnsavedJump_AnyCaseThenInfoWindow()
    {
        using var gmp = await Gmp.OpenAsync(Path.Combine(Loads, Bottleneck + ".grtload"));
        var id = (string)(await Post("/api/open", new { file = Bottleneck + ".grtload" }))["id"]!;
        try
        {
            Assert.False(DocumentViewModel.JumpAvailable(gmp.Doc.Document));
            var jump = Jump(await Get($"/api/s/{id}"));
            Assert.True((bool)jump["locked"]! && (bool)jump["muted"]! && (bool)jump["canUnlock"]!);
            Assert.NotNull(jump["unlockAsk"]);
            LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{Bottleneck}, opened");

            // yes to the question, no to the window: usable now, still locked
            gmp.Doc.Document.Set("gun", "gjumpAnyCase", "true", type: "boolean");
            await gmp.WaitAsync();
            await Post($"/api/s/{id}/unlock", new { key = "gun.gjump", anyCase = true });
            var state = await Get($"/api/s/{id}");
            jump = Jump(state);
            Assert.True((bool)jump["locked"]! && !(bool)jump["muted"]! && jump["unlockAsk"] is null);
            LoadTests.Check(LoadTests.Expect(gmp.Doc), state, $"{Bottleneck}, any case");

            // the window's yes
            gmp.Doc.Document.Set("gun", "gjumpUnlock", "true", type: "boolean");
            await gmp.WaitAsync();
            await Post($"/api/s/{id}/unlock", new { key = "gun.gjump" });
            state = await Get($"/api/s/{id}");
            Assert.False((bool)Jump(state)["locked"]!);
            LoadTests.Check(LoadTests.Expect(gmp.Doc), state, $"{Bottleneck}, unlocked");
        }
        finally { await Delete($"/api/s/{id}"); }
    }

    [Fact]
    public async Task SavedJump_AnyCaseOpensAtOnce()
    {
        const string name = Bottleneck + " jump";
        var file = Path.Combine(Loads, name + ".grtload");
        var text = File.ReadAllText(Path.Combine(Loads, Bottleneck + ".grtload"));
        const string zero = "name=\"gjump\" value=\"0\"";
        Assert.Contains(zero, text);
        File.WriteAllText(file, text.Replace(zero, "name=\"gjump\" value=\"0.5\""));
        try
        {
            using var gmp = await Gmp.OpenAsync(file);
            var id = (string)(await Post("/api/open", new { file = name + ".grtload" }))["id"]!;
            try
            {
                var jump = Jump(await Get($"/api/s/{id}"));
                Assert.True((bool)jump["locked"]! && (bool)jump["muted"]!);
                Assert.NotNull(jump["unlockAsk"]);
                LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{name}, opened");

                gmp.Doc.Document.Set("gun", "gjumpAnyCase", "true", type: "boolean");
                await gmp.WaitAsync();
                await Post($"/api/s/{id}/unlock", new { key = "gun.gjump", anyCase = true });
                var state = await Get($"/api/s/{id}");
                jump = Jump(state);
                Assert.False((bool)jump["locked"]! || (bool)jump["muted"]!);
                LoadTests.Check(LoadTests.Expect(gmp.Doc), state, $"{name}, any case");
            }
            finally { await Delete($"/api/s/{id}"); }
        }
        finally { File.Delete(file); }
    }

    /// <summary>The jump's row in the web's grids (the first: a grid may show it twice).</summary>
    static JsonNode Jump(JsonNode state) =>
        state["grids"]!.AsObject().SelectMany(g => g.Value!.AsArray()).First(r => (string?)r!["type"] == "field" && (string?)r["key"] == "gun.gjump")!;
}
