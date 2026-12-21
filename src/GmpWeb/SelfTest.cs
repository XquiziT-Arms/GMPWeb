// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using Grt.App;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core;
using Grt.Core.Report;
using Grt.Engine;
using GmpWeb.Features;

namespace GmpWeb;

/// <summary>GMP's <c>--selftest</c> (Grt.App/SelfTest.cs) for the server: <c>GmpWeb --selftest [--db file] [--userdb folder]
/// [--loads folder] [file.grtload]</c> computes the load (a new empty one when no file is given), opens the DB, reads the user
/// database, lays out the default report and its PDF, and checks the page's files, without starting the server or writing
/// anything, so a packaged build can be checked over SSH. Exit 0 ok, 1 failed, 2 usage. It prints counts, never the DB's
/// contents.</summary>
public static class SelfTest
{
    public const string Flag = "--selftest";

    /// <summary>True when <see cref="Flag"/> is anywhere in args; rest is args without it.</summary>
    public static bool TryGetArgs(string[] args, out string[] rest)
    {
        int i = Array.IndexOf(args, Flag);
        rest = i < 0 ? args : [.. args[..i], .. args[(i + 1)..]];
        return i >= 0;
    }

    public static int Run(string[] args, TextWriter output, string? baseDir = null)
    {
        baseDir ??= AppContext.BaseDirectory;
        var o = Options.Parse(args);
        output.WriteLine($"GMP Web {typeof(DocumentViewModel).Assembly.GetName().Version?.ToString(3)} selftest");
        if (o.Files is { Count: > 1 })
        {
            output.WriteLine("usage: GmpWeb --selftest [--db file] [--userdb folder] [--loads folder] [file.grtload]");
            return 2;
        }
        try
        {
            // No file: the new empty load the server opens on its first start. It only has to compute, so an engine verdict
            // of "invalid" (nothing entered yet) is not a failure for it.
            bool empty = o.Files is not { Count: 1 };
            var doc = empty ? LoadDocument.CreateNew() : GrtLoadFile.Open(o.Files![0]);
            if (empty) output.WriteLine("load: new empty load");
            var outcome = LadderDriver.Compute(doc.Snapshot(), new Settings());
            var r = outcome.Main;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"pmax {r.MaxPressure:F2} bar"));
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"v0 {r.MuzzleVelocity:F1} m/s"));
            bool ok = empty || !(r.invalidData || r.invalidPressure || r.invalidPropellant);
            if (!ok) output.WriteLine("error: the engine marked the result invalid");
            var userFolder = o.UserDb ?? UserDb.DefaultFolder();
            var dbPath = AppState.DatabasePath(o, userFolder);
            using (var db = AppState.OpenDb(dbPath))
            {
                if (db.Available)
                    output.WriteLine($"db ok: {db.SearchPropellants("", int.MaxValue).Count} propellants");
                // no Database folder beside the program (a build that isn't packaged) and nothing imported: none yet is
                // reported, not a failure. A --db that is missing, or a DB that can't be read, still fails.
                else if (!o.DbGiven && dbPath == o.Db && !File.Exists(dbPath))
                    output.WriteLine("db: none yet (the Database folder that comes with GMP Web goes beside GmpWeb; or start with --db <file or folder>)");
                else
                {
                    output.WriteLine($"error: {db.Reason}");
                    ok = false;
                }
            }
            // The user's own entries: an unreadable file is reported, not a failure (GMP or GRT may be writing it).
            var user = new UserDb(userFolder);
            output.WriteLine("userdb: " + string.Join(", ", UserDb.Tables.Select(t =>
                user.Error(t) is { } err ? $"{t} unreadable ({err})" : $"{t} {user.Entries(t).Count}")));
            output.WriteLine(Directory.Exists(o.Loads)
                ? $"loads: {Directory.EnumerateFiles(o.Loads, "*.*", SearchOption.AllDirectories).Count(GrtLoadFile.IsLoadPath)} in {o.Loads}"
                : $"loads: {o.Loads} (made on the first start)");
            // the page: without its files the server only answers 404s
            var www = Path.Combine(baseDir, "wwwroot");
            var missing = new[] { "index.html", "app.js", "app.css" }.Where(f => !File.Exists(Path.Combine(www, f))).ToList();
            if (missing.Count == 0) output.WriteLine("page ok");
            else
            {
                output.WriteLine($"error: the page's {string.Join(", ", missing)} missing in {www}");
                ok = false;
            }
            // GRT's report pages next to the program: reported, not a failure (a dev build may run without them).
            try
            {
                var pages = new ReportPages(Path.Combine(baseDir, "doku"), "en");
                if (pages.Read("report:default-full") is { } page)
                {
                    var blocks = DokuParser.Parse(new ReportValues(doc, outcome, UnitSet.Metric).Expand(page));
                    output.WriteLine($"report ok: default-full {blocks.Count} blocks");
                    // The PDF in memory, without pictures (they need a load's drawings), on GMP's headless UI thread.
                    using var ms = new MemoryStream();
                    var count = HeadlessUi.RunAsync(() => HeadlessUi.Pump(ReportPdf.WriteAsync(ms, blocks, ReportPageSetup.For(true, DateTime.Now))))
                        .GetAwaiter().GetResult();
                    output.WriteLine($"pdf ok: {count} pages");
                }
                else output.WriteLine("report: no pages");
            }
            catch (Exception e) { output.WriteLine($"report: failed ({e.GetType().Name}: {e.Message})"); }
            output.WriteLine(ok ? "selftest ok" : "selftest FAILED");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"error: {e.GetType().Name}: {e.Message}");
            output.WriteLine("selftest FAILED");
            return 1;
        }
    }
}
