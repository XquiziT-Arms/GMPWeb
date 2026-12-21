// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// one AppState for every test, as the browser has one: tests run one at a time and close what they open
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace GmpWeb.Static.Tests;

/// <summary>The in-process GMP Web every test talks to: a scratch HOME (GMP's user database, session and recent files
/// are never the real ones), a scratch loads folder with smoke.sh's validation loads, a tester's database (the Database folder GMP ships)
/// from $GMP_DATABASE or GMP's checkout.</summary>
public static class Fixture
{
    public static readonly string[] Loads =
        ["000 6.5 CM 144 H4350", "001 30-06_m2_ball_imr4166_3.330_oal_2x2_1", "003 Brux-01 284 Shehane 180 RL16-Lapua 8.5T"];

    static string Meta(string key) => typeof(Fixture).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
    public static string GmpRoot => Meta("GmpRoot");
    public static string WebRoot => Meta("WebRoot");
    public static string Validation => Path.Combine(GmpRoot, "validation");
    public static string Db => Environment.GetEnvironmentVariable("GMP_DATABASE") is { Length: > 0 } db ? db
        : CheckoutDatabase();

    /// <summary>GMP's git-ignored bundled-database (what its package.sh ships as Database) in its checkout: the folder
    /// GRT beside this project's or beside a folder above it.</summary>
    static string CheckoutDatabase()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Path.Combine(d.FullName, "GRT", "bundled-database") is var db && File.Exists(Path.Combine(db, "propellant.xml"))) return db;
        throw new FileNotFoundException("Charlie's database (bundled-database) not found in a GRT folder beside GMP Web; set GMP_DATABASE to its folder.");
    }

    public static string Scratch { get; }
    public static AppState St { get; }

    static Fixture()
    {
        Scratch = Directory.CreateTempSubdirectory("gmpweb-static-tests-").FullName;
        Directory.CreateDirectory(Path.Combine(Scratch, "home"));
        Environment.SetEnvironmentVariable("HOME", Path.Combine(Scratch, "home"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
        var loads = CopyLoads(Path.Combine(Scratch, "loads"));
        // as Program.cs: GMP formats for en-US whatever the machine's culture
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        St = new AppState(Options.Parse(["--loads", loads, "--db", Db]));
        St.StartUp();
        ApiRouter.Map(St);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            St.Dispose();
            try { Directory.Delete(Scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }

    /// <summary>A loads folder holding the validation loads.</summary>
    public static string CopyLoads(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var l in Loads) File.Copy(Path.Combine(Validation, "loads", l + ".grtload"), Path.Combine(dir, l + ".grtload"), true);
        return dir;
    }

    public static Task<ApiResponse> Send(string method, string pathAndQuery, string? json = null) =>
        Send(method, pathAndQuery, json == null ? null : "application/json", json == null ? [] : Encoding.UTF8.GetBytes(json));

    public static Task<ApiResponse> Send(string method, string pathAndQuery, string? contentType, byte[] body)
    {
        _ = St;
        var q = pathAndQuery.IndexOf('?');
        return ApiRouter.DispatchAsync(new ApiRequest(method, q < 0 ? pathAndQuery : pathAndQuery[..q],
            q < 0 ? "" : pathAndQuery[q..], contentType, body));
    }

    public static string Text(this ApiResponse r) => Encoding.UTF8.GetString(r.Body);
    public static JsonNode Json(this ApiResponse r) => JsonNode.Parse(r.Body) ?? throw new InvalidOperationException("empty answer");

    public static async Task<string> Open(string load)
    {
        var r = await Send("POST", "/api/open", JsonSerializer.Serialize(new { file = load + ".grtload" }));
        Assert.Equal(200, r.Status);
        return (string)r.Json()["id"]!;
    }

    public static Task Close(string id) => Send("DELETE", "/api/s/" + Uri.EscapeDataString(id));
}
