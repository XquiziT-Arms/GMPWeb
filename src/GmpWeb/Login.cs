// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace GmpWeb;

/// <summary>The optional password of a server others can reach (--lan, --host). Set with GMPWEB_TOKEN (or
/// --token); without one nothing here runs and the server is as before. With one, every request needs the login
/// cookie, which /login sets once the password is typed: HttpOnly, SameSite=Strict, Secure over https, 30 days. The
/// cookie holds a value derived from the password, never the password, so a new password logs everyone out.
/// Server only (the static build has no server to log in to).</summary>
public static class Login
{
    const string Cookie = "gmpweb-login";
    /// <summary>A shorter password is refused at the start: the login is all that stands between the network and the loads.</summary>
    public const int MinLength = 12;

    /// <summary>The password: --token, else GMPWEB_TOKEN (an environment variable stays out of the process list); null for none.
    /// Kept out of <see cref="Options"/>, so it is never printed with the options.</summary>
    public static string? TokenFrom(string[] args)
    {
        int i = Array.IndexOf(args, "--token");
        var token = i >= 0 && i + 1 < args.Length ? args[i + 1] : Environment.GetEnvironmentVariable("GMPWEB_TOKEN");
        return string.IsNullOrEmpty(token) ? null : token;
    }

    public static void Use(WebApplication app, string token)
    {
        var key = Encoding.UTF8.GetBytes(token);
        var expected = HMACSHA256.HashData(key, "gmpweb-login-v1"u8);
        var typed = SHA256.HashData(key);
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.Equals("/login", StringComparison.OrdinalIgnoreCase))
            {
                await Page(ctx, expected, typed);
                return;
            }
            if (path.Equals("/logout", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Cookies.Delete(Cookie, Options(ctx));
                ctx.Response.Redirect("/login", false);
                return;
            }
            if (LoggedIn(ctx, expected)) { await next(); return; }
            ctx.Response.Headers.CacheControl = "no-store";
            if (path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsJsonAsync(new { error = "Log in first.", login = true });
            }
            else ctx.Response.Redirect("/login", false);
        });
    }

    static bool LoggedIn(HttpContext ctx, byte[] expected)
    {
        if (ctx.Request.Cookies[Cookie] is not { Length: > 0 } value) return false;
        byte[] got;
        try { got = Convert.FromBase64String(value); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(got, expected);
    }

    /// <summary>The login form (GET), or the password it sent (POST): right sets the cookie and goes to the app, wrong
    /// waits a second and shows the form again.</summary>
    static async Task Page(HttpContext ctx, byte[] expected, byte[] typed)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        string? error = null;
        if (HttpMethods.IsPost(ctx.Request.Method))
        {
            var sent = ctx.Request.HasFormContentType ? (await ctx.Request.ReadFormAsync()).TryGetValue("password", out var v) ? v.ToString() : "" : "";
            // both sides hashed first: the compare takes the same time whatever the length typed
            if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(sent)), typed))
            {
                ctx.Response.Cookies.Append(Cookie, Convert.ToBase64String(expected), Options(ctx));
                ctx.Response.Redirect("/", false);
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1));   // slows guessing
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            error = "Wrong password.";
        }
        else if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
        {
            ctx.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync($$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>GMP Web: log in</title>
            <style>
              :root { color-scheme: light dark; }
              body { font: 15px system-ui, sans-serif; display: grid; place-items: center; min-height: 90vh; margin: 0 16px; }
              form { display: grid; gap: 10px; width: min(320px, 100%); }
              input, button { font: inherit; padding: 8px; }
              .error { color: #c62828; }
            </style></head>
            <body><form method="post" action="/login">
              <h1 style="font-size: 20px; margin: 0">GMP Web</h1>
              <label for="password">Password</label>
              <input id="password" name="password" type="password" autocomplete="current-password" autofocus required>
              {{(error == null ? "" : $"<p class=\"error\" role=\"alert\">{WebUtility.HtmlEncode(error)}</p>")}}
              <button type="submit">Log in</button>
            </form></body></html>
            """);
    }

    /// <summary>The cookie's flags: Secure when the browser is on https (here, or before a proxy that says so).</summary>
    static CookieOptions Options(HttpContext ctx) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase),
        Path = "/",
        MaxAge = TimeSpan.FromDays(30),
        IsEssential = true,
    };
}
