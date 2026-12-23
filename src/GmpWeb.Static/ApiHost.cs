// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grt.App;
using Grt.Core;
using Grt.DbCodec;
using GmpWeb.Features;

namespace GmpWeb.Static;

/// <summary>The browser host: what gmp-worker.js calls. Start is GMP Web's Program.cs for the browser (no Kestrel: the
/// page's /api requests come through the service worker and the page to <see cref="Dispatch"/>). GMP's database opens
/// through <see cref="BrowserDb"/>, its pages decrypted by the worker's WebCrypto (gmp-worker.js gmpDecrypt).</summary>
public static partial class ApiHost
{
    // the runtime thread the [JSExport]s arrive on: JS calls (the decryption) are made there
    static SynchronizationContext? _js;
    static AppState? _st;
    static BrowserRecovery? _recovery;

    /// <summary>Where gmp-worker.js puts the tables an earlier start made of the shipped Database folder's files (kept in
    /// IndexedDB by the files' SHA-256 and <see cref="DbCacheTag"/>), and finds the ones a start made
    /// (BrowserDb.OpenFolder, NewCache).</summary>
    const string DbCache = "/gmpcache/Database.sqlite";

    /// <summary>This build of GMP's database code and GMP Web's (their module ids, which change with their code): kept
    /// tables made by another build are not used. A Task: the multithreaded runtime refuses synchronous calls from
    /// JavaScript.</summary>
    [JSExport]
    public static Task<string> DbCacheTag() => Task.FromResult(
        $"{typeof(ReloadingDb).Assembly.ManifestModule.ModuleVersionId}/{typeof(ApiHost).Assembly.ManifestModule.ModuleVersionId}");

    /// <summary>GMP Web's start in the worker's file system: <paramref name="home"/> is HOME (GMP's user folder lives
    /// under it), <paramref name="loads"/> the loads folder, <paramref name="db"/> where a GordonsReloadingTool.db picked
    /// or imported (Extras ▸ Import from your DB..) before GMP is kept. The database is a tester's Database folder
    /// the site ships (gmp-worker.js puts it at /Database, beside the program as GMP's AppArgs.ShippedDbPath looks for
    /// it); a kept .db moves aside once when that folder is there, as GMP's OldImport moves an old import
    /// (AppState.MoveStoredDb, GMP's App_OldImportMoved at the start), and is the database only on a site without one.
    /// Returns /api/info's JSON as it is before the start-up (no start notices, no onTop) plus dbWarning (GMP's
    /// AppArgs.DbWarning, null when the database opened) and importMoved (true when an old import was moved aside); or
    /// {"error": ...}.</summary>
    [JSExport]
    public static async Task<string> Start(string loads, string home, string db)
    {
        try
        {
            _js = SynchronizationContext.Current ?? throw new InvalidOperationException("no JavaScript thread to decrypt on");
            var key = GrtKey.Derive(GrtKey.DefaultPassphrase);
            SetKey(key);   // to the worker's WebCrypto, in memory only
            Array.Clear(key);
            return await Task.Run(async () =>
            {
                // before GMP reads them (UserDb.DefaultFolder and the rest)
                Environment.SetEnvironmentVariable("HOME", home);
                Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
                // as Program.cs: GMP formats for en-US
                CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("en-US");
                var shipped = Path.GetFullPath(AppArgs.ShippedDbPath(AppContext.BaseDirectory));
                AppState.OpenDb = path => Directory.Exists(path) && Path.GetFullPath(path) == shipped
                    ? BrowserDb.OpenFolder(path, DbCache) : BrowserDb.Open(path, Decrypt);
                Updates.SiteFetch = SiteVersion;
                // the last run's unsaved loads (a reload, a closed tab, a killed worker) as recovery copies, before the
                // start-up's notice lists them (GMP's App_Recovered)
                var kept = Path.Combine(home, BrowserRecovery.FileName);
                BrowserRecovery.Recover(kept, Recovery.Folder(loads));
                var st = new AppState(new Options(Port: 0, Lan: false, Loads: loads, Db: db, DbGiven: File.Exists(db), Open: false, Host: null, DbStored: true));
                ApiRouter.Map(st);
                // before the start-up: /api/info hands its notices out once, and they are the page's first /api/info's
                var r = await ApiRouter.DispatchAsync(new ApiRequest("GET", "/api/info", "", null, []));
                if (r.Status != 200) throw new InvalidOperationException($"/api/info answered {r.Status}");
                st.StartUp();
                (_st, _recovery) = (st, new BrowserRecovery(kept));
                var info = JsonNode.Parse(r.Body)!.AsObject();
                info["dbWarning"] = AppArgs.DbWarning(st.Db);
                info["importMoved"] = st.OldImportMoved != null;
                return info.ToJsonString();
            });
        }
        catch (Exception e)
        {
            return new JsonObject { ["error"] = Strings.Format("App_StartFailed", e.Message) }.ToJsonString();
        }
    }

    /// <summary>One /api request (path from "/api/" on, query with its "?"): status, content type, download name and the
    /// body in base64 (a [JSExport] Task can't return bytes).</summary>
    [JSExport]
    public static async Task<string> Dispatch(string method, string path, string query, string? contentType,
        [JSMarshalAs<JSType.Array<JSType.Number>>] byte[] body)
    {
        var r = await ApiRouter.DispatchAsync(new ApiRequest(method, path, query, contentType, body));
        // a change: the changed loads kept for the next start, stored with the change (gmp-worker.js flushes HOME after it)
        if (method is not ("GET" or "HEAD") && _st != null) _recovery?.Keep(_st.Sessions.All);
        return JsonSerializer.Serialize(new { status = r.Status, type = r.ContentType, file = r.FileName, body = Convert.ToBase64String(r.Body) });
    }

    /// <summary>BrowserDb's decryption: the worker's WebCrypto over the image in wasm memory. Called on a pool thread
    /// (ReloadingDb opens there), it hands the call to the runtime thread and waits.</summary>
    static void Decrypt(IntPtr image, long size) =>
        OnJs(async () => { await DecryptPages((int)image, size); return true; }).GetAwaiter().GetResult();

    /// <summary><paramref name="call"/> (a JS call) on the runtime thread, from any thread: its result, or its exception.</summary>
    static Task<T> OnJs<T>(Func<Task<T>> call)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _js!.Post(async _ =>
        {
            try { done.SetResult(await call()); }
            catch (Exception e) { done.SetException(e); }
        }, null);
        return done.Task;
    }

    /// <summary>Help ▸ Check for new version/update.. in the browser: the site's version.json ({"version": "0.1.282",
    /// "build": the site's stamp, unread here; written by tools/pages/build.sh), read by the worker (gmpSiteVersion), as
    /// GMP's UpdateInfo. Fails as UpdateInfo.FetchAsync does: no connection or a timeout with the error inside, an HTTP
    /// error or a file that isn't one by what went wrong.</summary>
    static async Task<UpdateInfo> SiteVersion(CancellationToken ct)
    {
        string answer;
        try { answer = await OnJs(FetchSiteVersion).WaitAsync(TimeSpan.FromSeconds(10), ct); }   // GMP's UpdateCheck limit
        catch (Exception e) when (e is JSException or TimeoutException) { throw new UpdateCheckException(e.Message, e); }
        var r = JsonNode.Parse(answer)!;
        if (r["status"]!.GetValue<int>() is var status and not (>= 200 and < 300)) throw new UpdateCheckException($"HTTP {status}");
        var text = r["text"]!.GetValue<string>();
        if (Encoding.UTF8.GetByteCount(text) > UpdateInfo.MaxBytes) throw new UpdateCheckException("the update file is too big");
        string? version = null;
        try { version = JsonNode.Parse(text)?["version"]?.GetValue<string>(); } catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        // a version as GMP reads one from its update file
        return version != null && UpdateInfo.Parse(UserDb.AppName + " " + version) is { } info && info.Version == version
            ? info : throw new UpdateCheckException("not an update file");
    }

    [JSImport("globalThis.gmpSiteVersion")]
    internal static partial Task<string> FetchSiteVersion();

    [JSImport("globalThis.gmpKey")]
    internal static partial void SetKey([JSMarshalAs<JSType.Array<JSType.Number>>] byte[] key);

    [JSImport("globalThis.gmpDecrypt")]
    internal static partial Task DecryptPages(int image, [JSMarshalAs<JSType.Number>] long size);
}
