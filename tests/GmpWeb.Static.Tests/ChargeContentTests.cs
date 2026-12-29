// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json.Nodes;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>The charge row's content button (GMP's CycleContent), the only shots/summary control, as in GMP:
/// Both → Shots only → Summary only → Both; no chips.</summary>
public class ChargeContentTests
{
    [Fact]
    public async Task ContentButtonCyclesShotsAndSummary()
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
            Assert.Equal("Both", (string)Charge(t)["content"]!);
            Assert.Null(Charge(t)["chips"]);
            Assert.False(string.IsNullOrEmpty((string?)Charge(t)["contentTip"]));

            async Task Click(string content, bool shots, bool summary)
            {
                t = await Do($"{{\"action\":\"content\",\"tab\":{tabId},\"row\":{i}}}");
                Assert.Equal(content, (string)Charge(t)["content"]!);
                Assert.Equal((shots ? 1 : 0, summary ? stats : 0), (Count(t, "Shot"), Count(t, "Stat")));
            }
            await Click("ShotsOnly", true, false);
            await Click("SummaryOnly", false, true);
            await Click("Both", true, true);

            // the chips' old actions are gone with them
            var old = await Send("POST", e, $"{{\"action\":\"showshots\",\"tab\":{tabId},\"row\":{i}}}");
            Assert.NotEqual(200, old.Status);
        }
        finally { await Close(id); }
    }
}
