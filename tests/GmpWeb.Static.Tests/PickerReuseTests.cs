// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json.Nodes;
using GmpWeb;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>A database window's later searches (set=true) search the picker its first search made: the lists, counts and
/// filters are the ones a new picker gives for each search.</summary>
public class PickerReuseTests
{
    [Theory, InlineData("projectile"), InlineData("caliber"), InlineData("propellant")]
    public async Task KeptPickerListsAsNewOne(string group)
    {
        await Searches(group, reuse: false);   // the kept filters (DbFilterPrefs) as both runs leave them
        var kept = await Searches(group, reuse: true);
        var fresh = await Searches(group, reuse: false);
        Assert.Equal(fresh.Count, kept.Count);
        for (var i = 0; i < fresh.Count; i++) Assert.True(fresh[i] == kept[i], $"search {i} differs.\n--- new picker\n{fresh[i]}\n--- kept picker\n{kept[i]}");
    }

    /// <summary>A window's searches as the page sends them: its first (at the load's entry), then the typed text and the
    /// filters, a group unticked and ticked again.</summary>
    static async Task<List<string>> Searches(string group, bool reuse)
    {
        var id = await Open(Loads[2]);
        var was = LoadApi.ReusePickers;
        LoadApi.ReusePickers = reuse;
        try
        {
            var path = $"/api/s/{Uri.EscapeDataString(id)}/db/{group}";
            var answers = new List<string>();
            async Task<JsonObject> Get(string query)
            {
                var r = await Send("GET", path + query);
                Assert.Equal(200, r.Status);
                var json = r.Json().AsObject();
                json.Remove("token");
                answers.Add(json.ToJsonString());
                return json;
            }
            var first = await Get("?q=&all=false&current=true");
            var key = (string?)first["filters"]?[0]?["choices"]?[0]?["key"];
            var off = key == null ? "" : Uri.EscapeDataString($"0\t{key}");
            await Get("?q=a&all=false&current=false&set=true&off=");
            await Get("?q=ab&all=false&current=false&set=true&off=");
            await Get($"?q=ab&all=false&current=false&set=true&off={off}");
            await Get($"?q=&all=false&current=false&set=true&off={off}");
            await Get("?q=&all=false&current=false&set=true&off=");
            await Get("?q=&all=true&current=false&set=true&off=");   // All diameters: another picker
            await Get("?q=b&all=true&current=false&set=true&off=");
            return answers;
        }
        finally
        {
            LoadApi.ReusePickers = was;
            await Close(id);
        }
    }
}
