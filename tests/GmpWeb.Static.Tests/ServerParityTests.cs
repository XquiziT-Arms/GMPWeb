// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>The real GmpWeb server, built from the same GMP copy as these tests into dist/static-tests/
/// (GmpWeb's own obj/bin and the copy's stay as they are), run with a scratch HOME and a scratch loads folder on the
/// first free port of 5171-5179. Stopped when the tests are done.</summary>
public sealed class RealServer : IDisposable
{
    readonly Process _server;
    readonly string _scratch;
    public HttpClient Http { get; }

    public RealServer()
    {
        var artifacts = Path.Combine(WebRoot, "dist", "static-tests", "server");
        Run(Dotnet(), ["build", Path.Combine(WebRoot, "src", "GmpWeb", "GmpWeb.csproj"), "-p:GmpRoot=" + GmpRoot,
            "--artifacts-path", artifacts, "-nologo", "-v", "q"]);
        var dll = Path.Combine(artifacts, "bin", "GmpWeb", "debug", "GmpWeb.dll");
        _scratch = Directory.CreateTempSubdirectory("gmpweb-static-server-").FullName;
        Directory.CreateDirectory(Path.Combine(_scratch, "home"));
        var loads = CopyLoads(Path.Combine(_scratch, "loads"));
        var port = Enumerable.Range(5171, 9).First(Free);
        var psi = Start(Dotnet(), [dll, "--port", port.ToString(), "--loads", loads, "--db", Db]);
        psi.Environment["HOME"] = Path.Combine(_scratch, "home");
        psi.Environment.Remove("XDG_CONFIG_HOME");
        _server = Process.Start(psi)!;
        _server.OutputDataReceived += (_, _) => { };
        _server.ErrorDataReceived += (_, _) => { };
        _server.BeginOutputReadLine();
        _server.BeginErrorReadLine();
        Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        for (var i = 0; ; i++)
        {
            try { if (Http.GetAsync("/api/loads").Result.IsSuccessStatusCode) break; }
            catch (AggregateException) { }
            if (i > 240 || _server.HasExited) throw new InvalidOperationException("GmpWeb didn't answer in 60 s");
            Thread.Sleep(250);
        }
    }

    static bool Free(int port)
    {
        try { using var l = new TcpListener(IPAddress.Loopback, port); l.Start(); return true; }
        catch (SocketException) { return false; }
    }

    /// <summary>The dotnet that runs these tests (the SDK's host), else the one on the PATH.</summary>
    static string Dotnet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h) ? h
        : Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } r && File.Exists(Path.Combine(r, "dotnet")) ? Path.Combine(r, "dotnet")
        : "dotnet";

    static ProcessStartInfo Start(string exe, string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = WebRoot, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // the test host's MSBuild settings would point a nested build at the outer one's SDK
        foreach (var v in new[] { "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly" })
            psi.Environment.Remove(v);
        return psi;
    }

    static void Run(string exe, string[] args)
    {
        using var p = Process.Start(Start(exe, args))!;
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{string.Join(' ', args.Take(2))} failed:\n{output.Result}\n{errors.Result}");
    }

    public void Dispose()
    {
        Http.Dispose();
        try { _server.Kill(true); _server.WaitForExit(10_000); } catch (InvalidOperationException) { }
        _server.Dispose();
        try { Directory.Delete(_scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>The same requests to the router and to the real server give the same answers: the guard that keeps the
/// static build in step with the server after each sync.</summary>
public class ServerParityTests(RealServer server) : IClassFixture<RealServer>
{
    sealed record Answer(int Status, string ContentType, byte[] Body);

    async Task<Answer> Server(string method, string path, string? json)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (json != null) req.Content = new StringContent(json, new MediaTypeHeaderValue("application/json"));
        using var r = await server.Http.SendAsync(req);
        return new((int)r.StatusCode, r.Content.Headers.ContentType?.ToString() ?? "", await r.Content.ReadAsByteArrayAsync());
    }

    static async Task<Answer> Router(string method, string path, string? json)
    {
        var r = await Send(method, path, json);
        return new(r.Status, r.ContentType, r.Body);
    }

    /// <summary>Drops what differs by process: session ids (the open one's, the start-up one's on top) and the database
    /// search counter.</summary>
    static readonly HashSet<string> Stamps = ["id", "onTop", "token"];
    static JsonNode? Normal(JsonNode? n, string? id)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var k in o.Select(p => p.Key).Where(Stamps.Contains).ToList()) o.Remove(k);
                foreach (var p in o.ToList()) o[p.Key] = Normal(p.Value?.DeepClone(), id);
                return o;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) a[i] = Normal(a[i]?.DeepClone(), id);
                return a;
            case JsonValue v when id != null && v.TryGetValue<string>(out var s) && s.Contains(id, StringComparison.Ordinal):
                return JsonValue.Create(s.Replace(id, "<id>", StringComparison.Ordinal));
            default:
                return n;
        }
    }

    static string Shown(Answer a, string? id)
    {
        var text = Encoding.UTF8.GetString(a.Body);
        var json = a.ContentType.StartsWith("application/json", StringComparison.Ordinal) && text.Length > 0
            ? Normal(JsonNode.Parse(text), id)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null"
            : id != null ? text.Replace(id, "<id>", StringComparison.Ordinal) : text;
        return $"{a.Status} {a.ContentType}\n{json}";
    }

    [Fact]
    public async Task SameAnswersAsServer()
    {
        // the first /info takes GMP's start notices; both sides start from there
        await Server("GET", "/api/info", null);
        await Router("GET", "/api/info", null);

        string? serverId = null, routerId = null;
        var steps = new List<(string what, string server, string router)>();
        async Task<(Answer s, Answer r)> Both(string method, string path, Func<string, string?>? json = null)
        {
            string P(string? id) => id == null ? path : path.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal);
            var s = await Server(method, P(serverId), json?.Invoke("s"));
            var r = await Router(method, P(routerId), json?.Invoke("r"));
            steps.Add(($"{method} {path}", Shown(s, serverId), Shown(r, routerId)));
            return (s, r);
        }
        static string? Id(Answer a) => a.Status == 200 ? (string?)JsonNode.Parse(a.Body)?["id"] : null;

        try
        {
            await Both("GET", "/api/info");
            var (so, ro) = await Both("POST", "/api/open", _ => JsonSerializer.Serialize(new { file = Loads[0] + ".grtload" }));
            (serverId, routerId) = (Id(so), Id(ro));
            Assert.NotNull(serverId);
            Assert.NotNull(routerId);
            steps.RemoveAt(steps.Count - 1);   // the open again, now that the ids are known
            steps.Add(("POST /api/open", Shown(so, serverId), Shown(ro, routerId)));

            await Both("POST", "/api/s/{id}/field", _ => """{"key":"propellant.mc","text":"2.700"}""");
            var (sd, rd) = await Both("GET", "/api/s/{id}/db/propellant?q=Varget");
            var tokens = new Dictionary<string, int?>
            {
                ["s"] = (int?)JsonNode.Parse(sd.Body)?["token"], ["r"] = (int?)JsonNode.Parse(rd.Body)?["token"],
            };
            await Both("POST", "/api/s/{id}/pick", side => JsonSerializer.Serialize(new { index = 0, useStored = false, token = tokens[side] }));
            await Both("POST", "/api/s/{id}/undo");
            await Both("POST", "/api/s/{id}/save", _ => """{"name":"parity copy.grtload","overwrite":true}""");
            await Both("GET", "/api/s/{id}/download");
            await Both("GET", "/api/loads");
        }
        finally
        {
            if (serverId != null) await Server("DELETE", "/api/s/" + Uri.EscapeDataString(serverId), null);
            if (routerId != null) await Close(routerId);
        }

        foreach (var (what, s, r) in steps) Assert.True(s == r, $"{what} differs.\n--- server\n{s}\n--- router\n{r}");
    }

    /// <summary>A gallery picture from the real server: its URL with the card's stamp is kept for
    /// good, any other is asked again; never sniffed, sandboxed when opened on its own.</summary>
    [Fact]
    public async Task PictureHeaders()
    {
        async Task<JsonNode> Json(HttpResponseMessage r) { Assert.True(r.IsSuccessStatusCode); return JsonNode.Parse(await r.Content.ReadAsStringAsync())!; }
        var open = await Json(await server.Http.PostAsync("/api/open", new StringContent(JsonSerializer.Serialize(new { file = Loads[2] + ".grtload" }), new MediaTypeHeaderValue("application/json"))));
        var id = Uri.EscapeDataString((string)open["id"]!);
        try
        {
            var tab = (long)open["tabs"]!["list"]!.AsArray().First(t => (string)t!["kind"]! == "gallery")!["id"]!;
            var state = await Json(await server.Http.PostAsync($"/api/s/{id}/tab", new StringContent($"{{\"action\":\"select\",\"tab\":{tab}}}", new MediaTypeHeaderValue("application/json"))));
            var v = (string)state["tabs"]!["tab"]!["cards"]![0]!["v"]!;
            using var kept = await server.Http.GetAsync($"/api/s/{id}/gallery/{tab}/0?v={v}");
            Assert.Equal("image/jpeg", kept.Content.Headers.ContentType?.MediaType);
            Assert.Contains("immutable", kept.Headers.CacheControl?.ToString());
            Assert.Equal("nosniff", kept.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("sandbox", kept.Headers.GetValues("Content-Security-Policy").Single());
            using var plain = await server.Http.GetAsync($"/api/s/{id}/gallery/{tab}/0");
            Assert.True(plain.Headers.CacheControl?.NoCache);
            using var old = await server.Http.GetAsync($"/api/s/{id}/gallery/{tab}/0?v=0123456789abcdef");
            Assert.True(old.Headers.CacheControl?.NoCache);
        }
        finally { await server.Http.DeleteAsync("/api/s/" + id); }
    }
}
