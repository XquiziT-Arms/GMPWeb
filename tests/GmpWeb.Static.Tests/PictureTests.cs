// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;
using System.Text.Json.Nodes;
using GmpWeb.Features;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>A load's pictures as the browser gets them: the type from the bytes, never from the
/// file's own type attribute, and a URL that changes when the picture at an index changes.</summary>
public class PictureTests
{
    const string Png1x1 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    static readonly string Svg = Convert.ToBase64String(Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>parent.alert(1)</script></svg>"));
    const string Crafted = "picture types";
    static string CraftedPath => Path.Combine(Scratch, "loads", Crafted + ".grtload");

    /// <summary>Load 003 with a shot group tab whose picture is an SVG typed "svg+xml", and a gallery holding a PNG and
    /// an SVG that says it is a PNG; removed again after (other tests list the loads folder).</summary>
    static string WriteCrafted()
    {
        var text = File.ReadAllText(Path.Combine(Validation, "loads", Loads[2] + ".grtload"));
        var tabs =
            $"<gallery index=\"8\" hasfocus=\"false\" showinreport=\"false\" title=\"Two\">" +
            $"<picture name=\"dot.png\" type=\"png\" width=\"1\" height=\"1\" data=\"{Png1x1}\"/>" +
            $"<picture name=\"fake.png\" type=\"png\" width=\"10\" height=\"10\" data=\"{Svg}\"/></gallery>" +
            $"<shotgroup index=\"9\" hasfocus=\"false\" showinreport=\"false\" title=\"Target\">" +
            $"<picture name=\"x.svg\" type=\"svg+xml\" width=\"10\" height=\"10\" data=\"{Svg}\"/></shotgroup>";
        var at = text.LastIndexOf("</appendix>", StringComparison.Ordinal);
        Assert.True(at > 0);
        File.WriteAllText(CraftedPath, text[..at] + tabs + text[at..]);
        return Crafted;
    }

    /// <summary>The tab's id and its JSON once selected.</summary>
    static async Task<(long Id, JsonNode Tab)> Select(string id, string kind, string title)
    {
        var state = (await Send("GET", "/api/s/" + Uri.EscapeDataString(id))).Json();
        var tab = state["tabs"]!["list"]!.AsArray().First(t => (string)t!["kind"]! == kind && (string)t["title"]! == title)!;
        var r = await Send("POST", $"/api/s/{Uri.EscapeDataString(id)}/tab", $"{{\"action\":\"select\",\"tab\":{(long)tab["id"]!}}}");
        Assert.Equal(200, r.Status);
        return ((long)tab["id"]!, r.Json()["tabs"]!["tab"]!);
    }

    [Fact]
    public void RasterTypeComesFromTheBytes()
    {
        Assert.Equal("image/png", PictureBytes.RasterMime(Convert.FromBase64String(Png1x1)));
        Assert.Equal("image/jpeg", PictureBytes.RasterMime([0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10]));
        Assert.Equal("image/gif", PictureBytes.RasterMime("GIF89a\x01\0\x01\0"u8));
        Assert.Equal("image/webp", PictureBytes.RasterMime("RIFF\x10\0\0\0WEBPVP8 "u8));
        Assert.Null(PictureBytes.RasterMime(Convert.FromBase64String(Svg)));
        Assert.Null(PictureBytes.RasterMime("<html><script>1</script></html>"u8));
        Assert.Null(PictureBytes.RasterMime([]));
    }

    [Fact]
    public async Task PictureOfAnotherTypeIsADownload()
    {
        var id = await Open(WriteCrafted());
        try
        {
            var e = Uri.EscapeDataString(id);
            var (sg, _) = await Select(id, "shotgroup", "Target");
            var pic = await Send("GET", $"/api/s/{e}/shotgroup/{sg}/picture");
            Assert.Equal(200, pic.Status);
            Assert.Equal("application/octet-stream", pic.ContentType);
            Assert.NotNull(pic.FileName);

            var (gid, _) = await Select(id, "gallery", "Two");
            var png = await Send("GET", $"/api/s/{e}/gallery/{gid}/0");
            Assert.Equal("image/png", png.ContentType);
            Assert.Null(png.FileName);
            var fake = await Send("GET", $"/api/s/{e}/gallery/{gid}/1");
            Assert.Equal("application/octet-stream", fake.ContentType);
            Assert.Equal("fake.png", fake.FileName);
            var shown = await Send("GET", $"/api/s/{e}/gallery/{gid}/1?show=1");
            Assert.Equal("application/octet-stream", shown.ContentType);
        }
        finally { await Close(id); File.Delete(CraftedPath); }
    }

    [Fact]
    public async Task GalleryCardUrlFollowsItsPicture()
    {
        var id = await Open(WriteCrafted());
        try
        {
            var (gid, g) = await Select(id, "gallery", "Two");
            var before = g["cards"]!.AsArray().Select(c => (string?)c!["v"]).ToList();
            Assert.Equal(2, before.Count);
            Assert.All(before, v => Assert.False(string.IsNullOrEmpty(v)));
            Assert.NotEqual(before[0], before[1]);

            // Delete the first: the second picture is now at index 0, so index 0's URL is another one
            var r = await Send("POST", $"/api/s/{Uri.EscapeDataString(id)}/tab", $"{{\"action\":\"gmenu\",\"tab\":{gid},\"row\":0,\"field\":\"delete\"}}");
            Assert.Equal(200, r.Status);
            var after = r.Json()["tabs"]!["tab"]!["cards"]!.AsArray().Select(c => (string?)c!["v"]).ToList();
            Assert.Equal([before[1]], after);
        }
        finally { await Close(id); File.Delete(CraftedPath); }
    }
}
