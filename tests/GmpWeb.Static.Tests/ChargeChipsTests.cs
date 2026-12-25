// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json.Nodes;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>The charge row's "Shots" and "Summary" chips: GMP's "Show shots" / "Show summary", each on its own.</summary>
public class ChargeChipsTests
{
    [Fact]
    public async Task ShotsAndSummaryHideOnTheirOwn()
    {
        var id = await Open(Loads[0]);
        try
        {
            var e = "/api/s/" + Uri.EscapeDataString(id) + "/tab";
            async Task<JsonNode> Do(string json)
            {
                var r = await Send("POST", e, json);
                Assert.Equal(200, r.Status);
                return r.Json()["tabs"]!["tab"]!;
            }
            var added = await Send("POST", e, "{\"action\":\"add\",\"kind\":\"measurement\"}");
            var list = added.Json()["tabs"]!["list"]!.AsArray();
            var tabId = (long)list.Last(t => (string)t!["kind"]! == "measurement")!["id"]!;

            JsonNode Charge(JsonNode tab) => tab["rows"]!.AsArray().First(r => (string)r!["kind"]! == "Charge")!;
            int Count(JsonNode tab, string kind) => tab["rows"]!.AsArray().Count(r => (string)r!["kind"]! == kind);
            var t = await Do($"{{\"action\":\"addcharge\",\"tab\":{tabId}}}");
            var i = (int)Charge(t)["i"]!;
            t = await Do($"{{\"action\":\"addshot\",\"tab\":{tabId},\"row\":{i}}}");
            var shot = (int)t["rows"]!.AsArray().First(r => (string)r!["kind"]! == "Shot")!["i"]!;
            t = await Do($"{{\"action\":\"cell\",\"tab\":{tabId},\"row\":{shot},\"field\":\"Value\",\"text\":\"800\"}}");
            var stats = Count(t, "Stat");
            Assert.True(Count(t, "Shot") == 1 && stats > 0);

            async Task Check(string action, bool shots, bool summary)
            {
                t = await Do($"{{\"action\":\"{action}\",\"tab\":{tabId},\"row\":{i}}}");
                var chips = Charge(t)["chips"]!;
                Assert.Equal((shots, summary), ((bool)chips["shots"]!, (bool)chips["summary"]!));
                Assert.Equal((shots ? 1 : 0, summary ? stats : 0), (Count(t, "Shot"), Count(t, "Stat")));
            }
            await Check("showshots", false, true);
            await Check("showshots", true, true);
            await Check("showsummary", true, false);
            await Check("showshots", false, false);
            await Check("showsummary", false, true);
            // collapsed to its name line: no chips
            t = await Do($"{{\"action\":\"toggle\",\"tab\":{tabId},\"row\":{i}}}");
            Assert.Null(Charge(t)["chips"]);
        }
        finally { await Close(id); }
    }
}
