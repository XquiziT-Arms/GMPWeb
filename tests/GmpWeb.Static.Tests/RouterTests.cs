// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>The router binds the handlers' parameters as minimal APIs did on the server.</summary>
public class RouterTests
{
    [Fact]
    public async Task RouteParamBinds()
    {
        var id = await Open(Loads[0]);
        try
        {
            var r = await Send("GET", "/api/s/" + Uri.EscapeDataString(id));
            Assert.Equal(200, r.Status);
            Assert.Contains("\"id\"", r.Text());
            Assert.Equal(id, (string)r.Json()["id"]!);
        }
        finally { await Close(id); }
    }

    [Fact]
    public async Task QueryParamBinds()
    {
        var id = await Open(Loads[0]);
        try
        {
            var r = await Send("GET", $"/api/s/{Uri.EscapeDataString(id)}/propellant?w=300&h=200&theme=dark");
            Assert.Equal(200, r.Status);
            Assert.StartsWith("image/svg+xml", r.ContentType);
            Assert.Contains("<svg", r.Text());
        }
        finally { await Close(id); }
    }

    [Fact]
    public async Task JsonBodyBinds()
    {
        var r = await Send("POST", "/api/open", "{\"file\":\"000 6.5 CM 144 H4350.grtload\"}");
        Assert.Equal(200, r.Status);
        var id = (string)r.Json()["id"]!;
        await Close(id);
        Assert.Equal(404, (await Send("POST", "/api/open", "{\"file\":\"no such load.grtload\"}")).Status);
    }

    [Fact]
    public async Task FormFileBinds()
    {
        var file = await File.ReadAllBytesAsync(Path.Combine(Validation, "loads", Loads[1] + ".grtload"));
        const string boundary = "----gmpweb-test-boundary";
        var body = new MemoryStream();
        void Put(string s) => body.Write(Encoding.UTF8.GetBytes(s));
        Put($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{Loads[1]}.grtload\"\r\n" +
            "Content-Type: application/octet-stream\r\n\r\n");
        body.Write(file);
        Put($"\r\n--{boundary}--\r\n");
        var r = await Send("POST", "/api/upload", "multipart/form-data; boundary=" + boundary, body.ToArray());
        Assert.Equal(200, r.Status);
        var state = r.Json();
        Assert.Equal(Loads[1], (string)state["header"]!);
        await Close((string)state["id"]!);
    }

    [Fact]
    public async Task UnknownRoute404() => Assert.Equal(404, (await Send("GET", "/api/no/such/route")).Status);

    [Fact]
    public async Task WrongMethod405() => Assert.Equal(405, (await Send("GET", "/api/open")).Status);

    [Fact]
    public async Task BadJson400() => Assert.Equal(400, (await Send("POST", "/api/open", "{\"file\": ")).Status);
}
