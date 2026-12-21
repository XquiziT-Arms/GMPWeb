// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Engine;
using Microsoft.AspNetCore.Mvc.Testing;

// one server and one scratch HOME for every test: tests run one at a time
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace GmpWeb.Golden.Tests;

/// <summary>The two sides of every golden test. GMP: its own MainWindowViewModel and the tools' view models,
/// made as GMP's App makes them, with no window. GMP Web: Program.cs hosted in-process (WebApplicationFactory), talked to
/// over its HTTP API only. Both run under a scratch HOME (GMP's user database, session and the web's prefs are never the
/// real ones) with the validation loads in the web's default loads folder, on the shipped database (the Database folder GMP
/// ships): opened by GMP's side as GMP opens it, and beside the web's program, where Program.cs finds it.</summary>
public static class Golden
{
    static string Meta(string key) => typeof(Golden).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
    public static string GmpRoot => Meta("GmpRoot");
    public static string Validation => Path.Combine(GmpRoot, "validation");
    /// <summary>A tester's database: GMP_DATABASE, else GMP's git-ignored bundled-database in its checkout (the folder
    /// GRT beside this project's or beside a folder above it), as GMP's package.sh ships it.</summary>
    static string CharliesDb => Environment.GetEnvironmentVariable("GMP_DATABASE") is { Length: > 0 } db ? db : CheckoutDatabase();

    static string CheckoutDatabase()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Path.Combine(d.FullName, "GRT", "bundled-database") is var db && File.Exists(Path.Combine(db, "propellant.xml"))) return db;
        throw new FileNotFoundException("Charlie's database (bundled-database) not found in a GRT folder beside GMP Web; set GMP_DATABASE to its folder.");
    }

    /// <summary>A copy of <paramref name="from"/>'s database files (its .xml files and pictures) at <paramref name="to"/>, made anew.</summary>
    static void CopyDatabase(string from, string to)
    {
        if (Directory.Exists(to)) Directory.Delete(to, true);
        Directory.CreateDirectory(Path.Combine(to, "pictures"));
        foreach (var f in Directory.EnumerateFiles(from, "*.xml")) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        var pictures = Path.Combine(from, "pictures");
        if (Directory.Exists(pictures))
            foreach (var f in Directory.EnumerateFiles(pictures, "*.jpg")) File.Copy(f, Path.Combine(to, "pictures", Path.GetFileName(f)));
    }

    public static string Scratch { get; }
    /// <summary>The web's loads folder (Options.DefaultLoads under the scratch HOME), holding every validation load.</summary>
    public static string Loads { get; }
    public static HttpClient Web { get; }
    public static ReloadingDb Db { get; }
    public static UserDb User { get; }
    static readonly WebApplicationFactory<global::Program> Factory;

    /// <summary>JSON as GMP Web writes it (Program.cs: the web defaults, NaN allowed).</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    static Golden()
    {
        Scratch = Directory.CreateTempSubdirectory("gmpweb-golden-").FullName;
        var home = Path.Combine(Scratch, "home");
        Environment.SetEnvironmentVariable("HOME", home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
        Environment.SetEnvironmentVariable("GMPWEB_TOKEN", null);
        // Program.cs's DB when no --db is given: the Database folder beside the program (AppArgs.ShippedDbPath), as in
        // the package; a fresh copy each run (bin/ is git-ignored)
        var shipped = AppArgs.ShippedDbPath(AppContext.BaseDirectory);
        CopyDatabase(CharliesDb, shipped);
        Loads = Directory.CreateDirectory(Path.Combine(home, "Documents", "GMP Web loads")).FullName;
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Validation, "loads"), "*.grtload"))
            File.Copy(f, Path.Combine(Loads, Path.GetFileName(f)));
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        // Program.cs reads its page from AppContext.BaseDirectory, not the content root the factory looks for
        Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_GMPWEB", AppContext.BaseDirectory);
        Factory = new WebApplicationFactory<global::Program>();
        Web = Factory.CreateClient();
        Db = ReloadingDb.Open(shipped);
        // a database that doesn't open would leave both sides on none and the tools' searches would find nothing
        if (!Db.Available)
            throw new InvalidOperationException($"Charlie's database didn't open ({Db.Reason}): {shipped}");
        User = new UserDb(UserDb.DefaultFolder());
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Factory.Dispose();
            Db.Dispose();
            try { Directory.Delete(Scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }

    // ---- GMP Web: its HTTP API ----

    public static async Task<JsonNode> Call(HttpMethod method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body != null) req.Content = JsonContent.Create(body, options: Json);
        using var r = await Web.SendAsync(req);
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{method} {path}: {(int)r.StatusCode} {text}");
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
    }

    public static Task<JsonNode> Get(string path) => Call(HttpMethod.Get, path);
    public static Task<JsonNode> Post(string path, object? body = null) => Call(HttpMethod.Post, path, body ?? new { });
    public static Task<JsonNode> Delete(string path) => Call(HttpMethod.Delete, path);

    // ---- GMP: its own view models ----

    /// <summary>GMP's main window's view model, started and then given one load, as App.axaml.cs makes it (Bnp1Startup's settings, the
    /// user database, a dialogs stand-in that answers nothing), and a wait for its computes.</summary>
    public sealed class Gmp : IDisposable
    {
        readonly Workspace _ws;
        readonly object _gate = new();
        long _applied;
        public MainWindowViewModel Main { get; }
        public DocumentViewModel Doc => Main.Selected!;
        public List<string> Shown { get; } = [];
        /// <summary>Every IDialogs call GMP made: a window it opened gets its view model (or the Func that makes it).</summary>
        public List<(string Method, object?[] Args)> Calls { get; } = [];
        /// <summary>An answer to an IDialogs call instead of its default (null: the default), e.g. a path for a save dialog.</summary>
        public Func<string, object?[], object?>? Answer { get; set; }

        /// <summary>The view model GMP's last command handed its window: the argument itself, or what its Func makes
        /// (ShowObt / ShowBallistic / ShowPowderCalibration take a maker, as the window makes its own).</summary>
        public T Window<T>() where T : class
        {
            foreach (var (_, args) in Enumerable.Reverse(Calls))
                foreach (var a in args)
                    switch (a)
                    {
                        case T vm: return vm;
                        case Func<T> make: return make();
                    }
            throw new Xunit.Sdk.XunitException($"GMP opened no {typeof(T).Name}");
        }

        Gmp(Workspace ws, MainWindowViewModel main) { _ws = ws; Main = main; }

        public static async Task<Gmp> OpenAsync(string file)
        {
            var bnp1 = Bnp1PowderStore.Load(Bnp1PowderStore.DefaultFile());
            var settings = Bnp1Startup.Settings(LastOpen.Read(LastOpen.DefaultFile()), bnp1);
            var ws = new Workspace(settings, TimeSpan.FromMilliseconds(30));
            Gmp? g = null;
            var dialogs = NullDialogs.New(m => g?.Shown.Add(m), (m, a) => g?.Calls.Add((m, a)), (m, a) => g?.Answer?.Invoke(m, a));
            object gate = new();
            // GMP's App gives the main window the BNP1 store (its shell's model switches resolve BNP1 powders with it)
            var main = new MainWindowViewModel(ws, Db, User, dialogs, a => { lock (gate) a(); }) { Bnp1Store = bnp1 };
            g = new Gmp(ws, main);
            ws.SetUnits(UnitSet.Metric);   // GMP Web's units when its prefs have none
            // GMP started with no file (its new empty load, as GMP Web's first start: AppState's StartAsync), then the load opened
            await main.StartAsync(null, []);
            main.VerifyNotice = false;   // GMP's "User verified values" note on every opened load: no test here is about it, and Shown must stay empty
            Assert.NotNull(await main.OpenPathAsync(file));
            // Workspace raises Computed to its handlers in turn on the compute's thread: subscribed after the load's
            // DocumentViewModel, this one runs once the view model has taken the results (its ApplyState). The open's first
            // compute may have been before it, so every load is computed once more (UseSettings, the same settings).
            ws.Computed += d =>
            {
                if (ws.StateOf(d) is { } s) lock (g._gate) g._applied = Math.Max(g._applied, s.Generation);
            };
            ws.UseSettings(settings);
            Assert.Empty(g.Shown);
            await g.WaitAsync();
            return g;
        }

        public Workspace Workspace => _ws;

        /// <summary>The newest compute's results are in the view model.</summary>
        public async Task WaitAsync()
        {
            var doc = Doc.Document;
            var end = Environment.TickCount64 + 30_000;
            while (true)
            {
                if (_ws.CurrentStateOf(doc) is { } s)
                    lock (_gate)
                        if (s.Generation <= _applied && !Doc.IsComputing) return;
                Assert.True(Environment.TickCount64 < end, "GMP's compute did not finish");
                await Task.Delay(10);
            }
        }

        public void Dispose() { Main.Dispose(); _ws.Dispose(); }
    }

    // ---- the comparison ----

    public static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value, Json)!;

    /// <summary>Every place where <paramref name="actual"/> differs from <paramref name="expected"/>: objects by the
    /// expected's members (the web may send more), arrays by length and index, numbers to 1e-6 relative (the web sends
    /// curves with 7 significant digits), texts and the rest exactly.</summary>
    public static void Diff(JsonNode? expected, JsonNode? actual, string path, List<string> diffs)
    {
        switch (expected)
        {
            case null:
                if (actual != null && actual.GetValueKind() != JsonValueKind.Null) diffs.Add($"{path}: expected null, got {Show(actual)}");
                return;
            case JsonObject eo:
                if (actual is not JsonObject ao) { diffs.Add($"{path}: expected an object, got {Show(actual)}"); return; }
                foreach (var (k, v) in eo) Diff(v, ao[k], path + "." + k, diffs);
                return;
            case JsonArray ea:
                if (actual is not JsonArray aa) { diffs.Add($"{path}: expected an array, got {Show(actual)}"); return; }
                if (ea.Count != aa.Count) diffs.Add($"{path}: {ea.Count} items expected, got {aa.Count}");
                for (int i = 0; i < Math.Min(ea.Count, aa.Count); i++) Diff(ea[i], aa[i], $"{path}[{i}]", diffs);
                return;
            case JsonValue ev when ev.GetValueKind() == JsonValueKind.Number && actual is JsonValue av && av.GetValueKind() == JsonValueKind.Number:
                double e = ev.GetValue<double>(), a = av.GetValue<double>();
                if (Math.Abs(e - a) > 1e-9 + 1e-6 * Math.Abs(e)) diffs.Add($"{path}: expected {e.ToString("R", CultureInfo.InvariantCulture)}, got {a.ToString("R", CultureInfo.InvariantCulture)}");
                return;
            default:
                if (!JsonNode.DeepEquals(expected, actual)) diffs.Add($"{path}: expected {Show(expected)}, got {Show(actual)}");
                return;
        }
    }

    static string Show(JsonNode? n) => n == null ? "null" : n.ToJsonString().Length > 120 ? n.ToJsonString()[..120] + "…" : n.ToJsonString();

    public static void Same(JsonNode expected, JsonNode actual, string what)
    {
        var diffs = new List<string>();
        Diff(expected, actual, "", diffs);
        Assert.True(diffs.Count == 0, $"{what}: GMP Web differs from GMP in {diffs.Count} place(s):\n  " + string.Join("\n  ", diffs.Take(40)));
    }
}

/// <summary>GMP's IDialogs with nobody to answer: every question gets its default (no, cancel, nothing picked); the texts
/// of the boxes GMP shows are recorded, so a test sees an error GMP would have shown.</summary>
public class NullDialogs : DispatchProxy
{
    Action<string>? _shown;
    Action<string, object?[]>? _called;
    Func<string, object?[], object?>? _answer;

    /// <summary><paramref name="answer"/>: what a call returns instead of its default, when it gives anything.</summary>
    public static IDialogs New(Action<string> shown, Action<string, object?[]>? called = null, Func<string, object?[], object?>? answer = null)
    {
        var d = Create<IDialogs, NullDialogs>();
        ((NullDialogs)(object)d)._shown = shown;
        ((NullDialogs)(object)d)._called = called;
        ((NullDialogs)(object)d)._answer = answer;
        return d;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        _called?.Invoke(method!.Name, args ?? []);
        if (_answer?.Invoke(method!.Name, args ?? []) is { } answer) return answer;
        if (method!.Name.StartsWith("Show", StringComparison.Ordinal) && args?.FirstOrDefault() is string text) _shown?.Invoke($"{method.Name}: {text}");
        var t = method.ReturnType;
        if (t == typeof(void)) return null;
        if (t == typeof(Task)) return Task.CompletedTask;
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var r = t.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(r).Invoke(null, [r.IsValueType ? Activator.CreateInstance(r) : null]);
        }
        return t.IsValueType ? Activator.CreateInstance(t) : null;
    }
}
