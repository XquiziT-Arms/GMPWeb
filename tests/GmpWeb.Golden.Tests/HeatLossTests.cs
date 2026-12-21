// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using static GmpWeb.Golden.Tests.Golden;

namespace GmpWeb.Golden.Tests;

/// <summary>GMP's View ▸ BNP1 heat loss ▸ 100 % … 0 % (UseBnp1HeatLossCommand: AppShell.Bnp1HeatLoss, every open
/// load recomputed). GMP Web's POST /api/model {bnp1HeatLoss} sets the same AppShell value. In BNP1 mode, after each
/// choice GMP Web's load screen must be GMP's after the same choice. The model changes are made for the open load (its id,
/// as app.js sends the page's selected load): since GMP "Model applies to" starts as This tab only, so GMP's
/// toggle switches its current tab, and a change without a load would switch none.</summary>
public sealed class HeatLossTests
{
    const string Load = "000 6.5 CM 144 H4350";   // H4350: a powder of the book (Bnp1Book), so no seed is run

    [Fact]
    public async Task Bnp1HeatLoss_EachChoiceSameScreen()
    {
        using var gmp = await Gmp.OpenAsync(Path.Combine(Loads, Load + ".grtload"));
        var id = (string)(await Post("/api/open", new { file = Load + ".grtload" }))["id"]!;
        try
        {
            await Post($"/api/s/{id}/units", new { key = "metric" });
            Assert.Equal(1, gmp.Main.Bnp1HeatLoss);   // GMP's default: P-Max's full heat loss
            Assert.Equal(1, (double)(await Get("/api/info"))["bnp1HeatLoss"]!);

            gmp.Main.ToggleBnp1ModelCommand.Execute(null);
            await gmp.WaitAsync();
            var model = await Post("/api/model", new { id, bnp1 = true });
            Assert.True((bool)model["bnp1"]!);
            Assert.Equal(1, (double)model["bnp1HeatLoss"]!);
            LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{Load}, BNP1, heat loss 1");
            var full = LoadTests.Expect(gmp.Doc).ToJsonString();

            string? none = null;
            foreach (var choice in new[] { "0.75", "0.5", "0.25", "0", "1" })
            {
                var f = double.Parse(choice, CultureInfo.InvariantCulture);
                gmp.Main.UseBnp1HeatLossCommand.Execute(choice);   // GMP's menu item, its parameter as the model gives it
                await gmp.WaitAsync();
                Assert.Equal(f, gmp.Main.Bnp1HeatLoss);
                model = await Post("/api/model", new { id, bnp1HeatLoss = f });
                Assert.Equal(f, (double)model["bnp1HeatLoss"]!);
                Assert.True((bool)model["bnp1"]!);
                Assert.Equal(f, (double)(await Get("/api/info"))["bnp1HeatLoss"]!);
                LoadTests.Check(LoadTests.Expect(gmp.Doc), await Get($"/api/s/{id}"), $"{Load}, BNP1, heat loss {choice}");
                if (choice == "0") none = LoadTests.Expect(gmp.Doc).ToJsonString();
                if (choice == "1") Assert.Equal(full, LoadTests.Expect(gmp.Doc).ToJsonString());
            }
            Assert.NotEqual(full, none);   // the choice changes BNP1's results

            // GMP's OnBnp1HeatLossChanging: only 0 to 1; the web refuses the rest and keeps its value
            var bad = await Web.PostAsJsonAsync("/api/model", new { id, bnp1HeatLoss = 1.5 });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.Equal(1, (double)(await Get("/api/info"))["bnp1HeatLoss"]!);
        }
        finally
        {
            // the app's model and heat loss are shared: the next test starts as GMP does (GRT mode, full heat loss)
            gmp.Main.Bnp1HeatLoss = 1;
            gmp.Main.Bnp1Model = false;
            await Post("/api/model", new { id, bnp1 = false, bnp1HeatLoss = 1.0 });
            await Delete($"/api/s/{id}");
        }
    }
}
