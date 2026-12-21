// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using GmpWeb;

// GMP Web: GMP in a browser, owned by XquiziT Arms. Serves this computer only by default, the home network with --lan.
//   --port 5080   --lan   --loads <folder of .grtload files>   --db <GordonsReloadingTool.db>   --open   --host <proxy's name>
//   --token <password> (or GMPWEB_TOKEN): a login for every request
//   --selftest [--db, --userdb, --loads, one load]: GMP's self test of this build, exit 0 ok, 1 failed, 2 usage
//   --userdb <folder>: GMP's user database folder (default GMP's own); any other word is a load or project to open (GMP's AppArgs)
// GMP's --selftest: checks the build and exits, no server
if (SelfTest.TryGetArgs(args, out var selfTestArgs)) Environment.Exit(SelfTest.Run(selfTestArgs, Console.Out));
var opts = Options.Parse(args);
var token = Login.TokenFrom(args);
if (token is { Length: < Login.MinLength })
{
    Console.Error.WriteLine($"The password (GMPWEB_TOKEN or --token) needs at least {Login.MinLength} characters.");
    Environment.Exit(2);
}
if (token == null && (opts.Lan || opts.Host != null))
    Console.WriteLine("No password set: anyone who can reach this port can use GMP Web. See README.md, Privacy (GMPWEB_TOKEN).");
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
Directory.CreateDirectory(opts.Loads);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls($"http://{(opts.Lan ? "0.0.0.0" : "localhost")}:{opts.Port}");
// 8 MB a request; the uploads (chronograph imports, gallery pictures and files) may be large: Guard gives a multipart
// form 256 MB
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = Guard.BodyLimit);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = Guard.UploadLimit);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling =
    System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals);   // NaN in a curve
// The page's files and the state answers (most of them JSON, one load's state is a few hundred kB) go out
// compressed when the browser asks for it; the fastest levels, since a state is made for each change
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;   // nothing here is a secret reflected beside the sender's own input (no tokens in bodies)
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    o.MimeTypes = [.. Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes, "image/svg+xml", "image/x-icon"];
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
// the console shows the start line and problems only, not a line per request (the start scripts keep it open)
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
var app = builder.Build();

var st = new AppState(opts);
st.StartUp();   // GMP's session: the last open loads come back, the recovery notice
app.Lifetime.ApplicationStopping.Register(st.Dispose);
if (opts.Open)   // the start scripts: the page opens in the default browser once the server listens
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://localhost:{opts.Port}/") { UseShellExecute = true }); }
        catch (Exception) { Console.WriteLine($"Open http://localhost:{opts.Port}/ in your browser."); }
    });

// index.html is served with a build stamp in every "?v=" of its script, stylesheet and picture links (app.js puts it on
// the toolbar icons): a rebuild changes the URLs, so a browser that cached the old app.js or stylesheet cannot keep
// using them beside the new page. The stamp is a hash of the files' contents, so a file stamped once is never
// another file under the same URL, and a stamped URL is cached for good (no revalidation round per file); the page
// itself and anything asked for without a stamp revalidate on every load.
var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
var stamp = ContentStamp(wwwroot);
var page = File.ReadAllText(Path.Combine(wwwroot, "index.html")).Replace("?v=0", "?v=" + stamp);
app.UseResponseCompression();
Guard.Use(app, opts.Lan, opts.Host);   // the Host and cross-site checks, the security headers, the body limits
if (token != null) Login.Use(app, token);   // only when a password is set; never printed
app.Use(async (ctx, next) =>   // Past the open-loads cap a new load is refused with the reason
{
    try { await next(); }
    catch (SessionStore.FullException e) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await ctx.Response.WriteAsJsonAsync(new { error = e.Message });
    }
});
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path == "/" || ctx.Request.Path == "/index.html")
    {
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync(page);
        return;
    }
    await next();
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl =
        ctx.Context.Request.Query["v"] == stamp ? "public, max-age=31536000, immutable" : "no-cache",
});

var api = app.MapGroup("/api");
ApiMap.MapAll(api, st);   // every /api route (ApiMap.cs; the static build maps the same)

app.Run();

// Every file's path and contents, hashed: 16 hex digits.
static string ContentStamp(string root)
{
    using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(root, f) + "\0"));
        hash.AppendData(File.ReadAllBytes(f));
    }
    return Convert.ToHexString(hash.GetHashAndReset(), 0, 8).ToLowerInvariant();
}

/// <summary>The server's entry point, public so tests/GmpWeb.Golden.Tests can host it in-process (WebApplicationFactory).</summary>
public partial class Program;
