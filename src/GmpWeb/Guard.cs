// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace GmpWeb;

/// <summary>The server's guards against other web pages and shared files: the Host check (DNS rebinding), the
/// cross-site POST check, the response headers, the request size limits and the datasheet download's address check.</summary>
public static class Guard
{
    /// <summary>The body limit of a request that is not an upload, and of an upload not listed in <see cref="Limit"/>.</summary>
    public const long BodyLimit = 8L << 20;
    /// <summary>The largest upload: the gallery's pictures, a chronograph import, a tool's folder pick.</summary>
    public const long UploadLimit = 256L << 20;
    /// <summary>A picture: a dialog's PNG the page drew (/api/tool/*/picture), a shot group's target photo.</summary>
    public const long PictureLimit = 64L << 20;
    /// <summary>A dialog's action as JSON (its pictures go as files now, so text only).</summary>
    const long ActionLimit = 16L << 20;
    /// <summary>A .grtload from the browser's computer: /api/upload takes files up to 5 MB, the form around it a little more.</summary>
    const long LoadLimit = 6L << 20;
    /// <summary>At most this many large bodies (over <see cref="BodyLimit"/>, or of unknown length) are read at once,
    /// so a few parallel uploads can't take the memory of many.</summary>
    static readonly SemaphoreSlim LargeBodies = new(2);

    const string Csp = "frame-ancestors 'self'; object-src 'none'; base-uri 'self'";

    public static void Use(WebApplication app, bool lan, string? proxy)
    {
        var names = lan ? LanNames() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (proxy != null) names.Add(proxy);
        app.Use(async (ctx, next) =>
        {
            Headers(ctx.Response);
            if (!HostAllowed(ctx.Request.Host, names, ctx.Connection.RemoteIpAddress)) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
            if (CrossSite(ctx.Request, proxy)) { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            var limit = Limit(ctx.Request);
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = limit;
            if (limit <= BodyLimit || ctx.Request.ContentLength is <= BodyLimit) { await next(); return; }
            try { await LargeBodies.WaitAsync(ctx.RequestAborted); }
            catch (OperationCanceledException) { return; }   // the browser gave up while it waited
            try { await next(); }
            finally { LargeBodies.Release(); }
        });
    }

    /// <summary>A page on another site can't frame the app or sniff a file into a script; a handler's own policy stays.</summary>
    static void Headers(HttpResponse response) => response.OnStarting(() =>
    {
        var h = response.Headers;
        h.TryAdd("X-Content-Type-Options", "nosniff");
        h.TryAdd("X-Frame-Options", "SAMEORIGIN");
        h.TryAdd("Referrer-Policy", "same-origin");
        h.TryAdd("Cross-Origin-Resource-Policy", "same-origin");
        // a PDF keeps the browser's viewer (Chrome's viewer is an object the policy would block)
        if (response.ContentType?.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase) != true)
            h.TryAdd("Content-Security-Policy", Csp);
        return Task.CompletedTask;
    });

    /// <summary>An IP address or localhost, with --lan the machine's own name and with --host the proxy's name: a
    /// rebinding page's domain name is refused. A request with no Host at all (HTTP/1.0) only from this computer.</summary>
    internal static bool HostAllowed(HostString host, HashSet<string> names, IPAddress? remote)
    {
        if (!host.HasValue) return remote != null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
        var h = host.Host.TrimEnd('.');
        return IPAddress.TryParse(h.Trim('[', ']'), out _) || h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || names.Contains(h);
    }

    static HashSet<string> LanNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var name = Dns.GetHostName().TrimEnd('.');
            if (name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) name = name[..^6];
            if (name.Length > 0) { set.Add(name); set.Add(name + ".local"); }
        }
        catch (SocketException) { }
        return set;
    }

    /// <summary>A POST (or other change) another site's page sent: the browser says so in Sec-Fetch-Site, an older one
    /// only by an Origin that isn't this host. A request without either (curl, the smoke test) is not a browser's.
    /// The one GET that does something (the datasheet download into the cache) is refused from another site too;
    /// the app's own window.open of it comes as same-origin, a typed or bookmarked link as none.</summary>
    static bool CrossSite(HttpRequest r, string? proxy)
    {
        var site = r.Headers["Sec-Fetch-Site"].ToString();
        if (HttpMethods.IsGet(r.Method) || HttpMethods.IsHead(r.Method) || HttpMethods.IsOptions(r.Method))
            return site is "cross-site" or "same-site" && r.Path.Value?.EndsWith("/datasheet", StringComparison.OrdinalIgnoreCase) == true;
        if (site.Length > 0) return site is not ("same-origin" or "none");
        var origin = r.Headers.Origin.ToString();
        if (origin.Length == 0) return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return true;   // "null": a sandboxed or file page
        var host = r.Host.Host.Trim('[', ']');
        if (!string.Equals(u.Host.Trim('[', ']'), host, StringComparison.OrdinalIgnoreCase)) return true;
        // behind the proxy the page is https on 443 and this server plain http: the name is the check
        if (proxy != null && string.Equals(host, proxy, StringComparison.OrdinalIgnoreCase)) return false;
        return u.Port != (r.Host.Port ?? (r.IsHttps ? 443 : 80));
    }

    /// <summary>Each upload route gets the limit of what it takes; any other request <see cref="BodyLimit"/>.</summary>
    internal static long Limit(HttpRequest r)
    {
        var parts = r.Path.Value?.ToLowerInvariant().Split('/') ?? [];
        if (r.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            return parts is ["", "api", "tool", _, "do"] ? ActionLimit : BodyLimit;
        return parts switch
        {
            ["", "api", "upload"] => LoadLimit,
            ["", "api", "tool", _, "upload"] => UploadLimit,                          // a folder pick, a database import
            ["", "api", "s", _, "import"] => UploadLimit,                             // the chronograph import (Imports.MaxUploadBytes)
            ["", "api", "s", _, "gallery", _, "add"] => UploadLimit,                  // pictures
            ["", "api", "tool", _, "picture"] => PictureLimit,                        // a dialog's PNG
            ["", "api", "s", _, "shotgroup", _, "openimage" or "savepic"] => PictureLimit,
            ["", "api", "s", _, "trace", "upload"] => PictureLimit,                   // a trace file (BoundedFile.MaxBytes, 64 MB)
            _ => BodyLimit,                                                           // a .locale (4 MB), a theme (1 MB), the login form
        };
    }

    /// <summary>The datasheet download's connections: only to public addresses (a shared load's link can't reach this
    /// machine, the home network or a cloud VM's metadata service). A refused address fails like any connection error.</summary>
    public static HttpMessageHandler PublicHttp() => new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseProxy = false,   // the check sees the real address
        ConnectCallback = async (ctx, ct) =>
        {
            var host = ctx.DnsEndPoint.Host.Trim('[', ']');
            var addresses = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0 || addresses.Any(a => !Public(a))) throw new SocketException((int)SocketError.AccessDenied);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    internal static bool Public(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetwork)
            return !(b[0] is 0 or 10 or 127 or >= 224
                || (b[0] == 100 && b[1] >= 64 && b[1] < 128)     // carrier-grade NAT
                || (b[0] == 169 && b[1] == 254)                  // link-local, cloud metadata
                || (b[0] == 172 && b[1] >= 16 && b[1] < 32)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)       // IETF protocol assignments, documentation
                || (b[0] == 198 && b[1] is 18 or 19)                 // benchmarking
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)        // documentation
                || (b[0] == 203 && b[1] == 0 && b[2] == 113));       // documentation
        if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0)   // NAT64
            return Public(new IPAddress(b.AsSpan(12)));
        if (b[0] == 0x20 && b[1] == 0x02) return Public(new IPAddress(b.AsSpan(2, 4)));   // 6to4: the IPv4 address it carries
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0) return false;         // Teredo: a tunnel to anywhere
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false;   // documentation (2001:db8::/32)
        return !(IPAddress.IsLoopback(a) || a.Equals(IPAddress.IPv6None) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal
            || a.IsIPv6UniqueLocal || a.IsIPv6Multicast || b.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0);   // ::, ::1, IPv4-compatible
    }

    /// <summary>The page's handle for a Last opened entry: the loads-folder name, or for a file outside the folder a
    /// short hash (its path stays on the server).</summary>
    public static string RecentKey(AppState st, string path) =>
        InLoads(st, path) is { } name ? name : "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16].ToLowerInvariant();

    /// <summary>The loads-folder name ("sub/name.grtload") of a file inside the loads folder, else null.</summary>
    public static string? InLoads(AppState st, string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        var name = st.LoadsName(full);
        return st.LoadsPath(name) is { } back && string.Equals(back, full, StringComparison.Ordinal) ? name : null;
    }

    /// <summary>A file as the page names it: its loads-folder name, or only its file name when it is outside the folder
    /// (the server's folders stay on the server).</summary>
    public static string Shown(AppState st, string path) => InLoads(st, path) ?? Path.GetFileName(path);

    /// <summary>An error message with a file's full path shortened to its name for the page.</summary>
    public static string Scrub(string message, string path, string name) =>
        path.Length > 0 ? message.Replace(path, name, StringComparison.Ordinal) : message;

    /// <summary>A message naming one of the server's folders (GMP's datasheet cache, where the user can put a file): shown as
    /// it is on this computer or the network, with the folder as <paramref name="name"/> past the proxy (--host).</summary>
    public static string Proxied(Options o, string message, string folder, string name) =>
        o.Host != null ? Scrub(message, folder, name) : message;
}
