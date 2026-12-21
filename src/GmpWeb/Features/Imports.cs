// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core.Import;

namespace GmpWeb.Features;

/// <summary>The chronograph imports on the appendix "+" menu (Caldwell, LabRadar file and folder, MagnetoSpeed, ProChrono,
/// Garmin Xero, FX Chronograph, Athlon Rangecraft, GRTrace, PressureTrace II) for the browser: the page's file picker
/// stands in for GMP's file dialog, the files come as one multipart upload into a temporary folder, and GMP's
/// Add…TabCommand reads them through WebDialogs (DocumentViewModel.AddImportTabAsync: a new Measurement tab with every
/// charge as one undo step, the problems in one message). GMP's two questions after the pick (ProChrono's units, a
/// Garmin file labelled FPS) go back to the page with a token for the uploaded files; the page asks and posts the
/// answer with the token.</summary>
public static class Imports
{
    const long MaxFileBytes = 64L << 20;    // a PressureTrace II export or a LabRadar track set is a few MB
    const long MaxUploadBytes = 256L << 20;
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);

    // Gallery: a file of the load's gallery instead of an upload; Dir is "" then (nothing to drop)
    sealed record Pending(string Dir, string? Folder, List<string> Files, DateTime When, GalleryImport? Gallery = null);
    static readonly Dictionary<string, Pending> pending = [];
    const string TempPrefix = "gmp-web-import-";
    // the uploads of a question nobody answered, and the ones an earlier run left, go without waiting for another import
    static Timer? purge;

    /// <summary>One entry of GMP's "+" menu (DocumentViewModel.AddMenuItems) as the page draws it: kind = an empty tab
    /// (the tab route's "add"), device = an import (Browse… = the page's picker, gallery = that file's index in GMP's
    /// GalleryImportFiles), items = a submenu (a device's Browse… / Open a file from the gallery ▸).</summary>
    sealed record AddEntry(string Label, bool Enabled, string? Kind = null, string? Device = null, int? Gallery = null,
        List<AddEntry?>? Items = null);

    static readonly ImportDevice[] Devices = Enum.GetValues<ImportDevice>();

    static ICommand DeviceCommand(DocumentViewModel vm, ImportDevice device) => device switch
    {
        ImportDevice.Caldwell => vm.AddCaldwellTabCommand, ImportDevice.LabradarFile => vm.AddLabradarFileTabCommand,
        ImportDevice.LabradarFolder => vm.AddLabradarFolderTabCommand, ImportDevice.MagnetoSpeed => vm.AddMagnetoSpeedTabCommand,
        ImportDevice.ProChrono => vm.AddProChronoTabCommand, ImportDevice.GarminXero => vm.AddGarminXeroTabCommand,
        ImportDevice.FxConnect => vm.AddFxConnectTabCommand, ImportDevice.Athlon => vm.AddAthlonTabCommand,
        ImportDevice.GRTrace => vm.AddGRTraceTabCommand, ImportDevice.PressureTrace => vm.AddPressureTraceTabCommand,
        _ => throw new ArgumentOutOfRangeException(nameof(device)),
    };

    // GMP's menu items mapped onto the page's actions by their command, as ResultsView.AddMenu binds them
    static List<AddEntry?> AddMenu(DocumentViewModel vm, IReadOnlyList<TabMenuItem?> items) =>
    [
        .. items.Select((i, n) =>
        {
            if (i == null) return null;
            // a gallery file's name shows as it is (no access key), as ResultsView's TextBlock header
            var label = i.Parameter is GalleryImport ? i.Header : Strings.WithoutAccessKey(i.Header);
            if (i.Children is { } c) return new AddEntry(label, i.IsEnabled, Items: AddMenu(vm, c));
            // the gallery submenu holds GalleryImportFiles(device) in its order, so the place is the file's index
            if (i.Parameter is GalleryImport g) return new AddEntry(label, i.IsEnabled, Device: g.Device.ToString(), Gallery: n);
            string? kind = i.Command switch
            {
                var x when x == vm.AddNoteTabCommand => "note", var x when x == vm.AddReportTabCommand => "report",
                var x when x == vm.AddPicturesTabCommand => "pictures", var x when x == vm.AddShotGroupTabCommand => "shotgroup",
                var x when x == vm.AddMeasurementTabCommand => "measurement", _ => null,
            };
            if (kind != null) return new AddEntry(label, i.IsEnabled, Kind: kind);
            var device = Devices.Cast<ImportDevice?>().FirstOrDefault(d => i.Command == DeviceCommand(vm, d!.Value));
            return device is { } d ? new AddEntry(label, i.IsEnabled, Device: d.ToString()) : new AddEntry(label, false);
        }),
    ];

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        purge ??= new Timer(_ => Purge(), null, TimeSpan.Zero, Keep);
        // GMP's "+" menu as it opens (ResultsView.FillAddMenu reads AddMenuItems on every open): the gallery files change
        api.MapGet("/s/{id}/addmenu", (string id) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate) return Results.Json(AddMenu(s.Vm, s.Vm.AddMenuItems()));
        });
        api.MapPost("/s/{id}/import", async (string id, HttpRequest req) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var form = await req.ReadFormAsync();
            if (!Enum.TryParse<ImportDevice>(form["device"], out var device)) return Api.Bad("Unknown import device.");
            var token = form["token"].ToString();
            Pending? p = null;
            PurgePending();
            lock (pending)
                if (token.Length > 0 && !pending.Remove(token, out p)) return Api.Bad("The uploaded files are no longer kept; choose them again.");
            if (p != null) Touch(p.Dir);
            if (form["cancel"] == "1") { if (p != null) Drop(p); return await Api.Show(s); }
            // a folder pick the page found no LabRadar report in: GMP's message for a folder without measurements
            if (p == null && form.Files.Count == 0 && form["folder"].ToString() is { Length: > 0 } picked)
                return Api.Bad(Strings.Format("Import_NothingFound", picked));
            // a device's Open a file from the gallery ▸: the file by its index in GMP's list, checked by its name
            if (p == null && int.TryParse(form["gallery"], out var gi))
            {
                lock (s.Gate)
                {
                    var files = s.Vm.GalleryImportFiles(device);
                    if (gi < 0 || gi >= files.Count || files[gi].Name != form["name"].ToString())
                        return Api.Bad("The gallery has changed; open the menu again.");
                    p = new Pending("", null, [], DateTime.UtcNow, new GalleryImport(device, files[gi]));
                }
            }
            p ??= await Store(form.Files, device);
            if (p == null) return Api.Bad(form.Files.Count == 0 ? "Choose a file." : "The upload is too large.");

            bool? Answer(string key) => form[key].ToString() switch { "1" => true, "0" => false, _ => null };
            Task? run = null;
            lock (s.Gate)
            {
                if (s.Document.Locked) { Drop(p); return Api.Bad("The load is locked."); }
                var vm = s.Vm;
                ICommand cmd;
                object? arg = p.Gallery;   // the "+" menu's Add…TabCommand takes no parameter, its gallery command the pick
                // a Measurement tab's row menu Import ▸: the charges go below the tab's own
                if (long.TryParse(form["tab"], out var tabId))
                {
                    if (vm.AppendixTabs.FirstOrDefault(t => t.Id == tabId) is not MeasurementTabViewModel m || !m.CanEdit)
                    { Drop(p); return Api.Bad("The measurement tab is gone or can't be edited."); }
                    cmd = p.Gallery != null ? m.ImportFromGalleryCommand : m.ImportCommand;
                    arg ??= device;   // ImportCommand takes the device
                }
                else cmd = p.Gallery != null ? vm.AddImportFromGalleryCommand : DeviceCommand(vm, device);
                var d = s.Dialogs;
                d.ImportFiles = p.Files;
                d.ImportFolder = p.Folder;
                d.ImportUnits = Answer("units");
                d.GarminMs = Answer("garmin");
                d.ImportAsked = null;
                run = cmd is IAsyncRelayCommand a ? a.ExecuteAsync(arg) : Task.Run(() => cmd.Execute(arg));
            }
            await run;
            string? asked;
            lock (s.Gate)
            {
                var d = s.Dialogs;
                asked = d.ImportAsked;
                d.ImportFiles = [];
                d.ImportFolder = null;
                d.ImportAsked = null;
                // GMP's messages name the files by their path; here the temporary folder's part says nothing
                var prefix = p.Dir + Path.DirectorySeparatorChar;
                if (p.Dir.Length > 0)
                    for (var i = 0; i < d.Notices.Count; i++) d.Notices[i] = d.Notices[i].Replace(prefix, "");
            }
            if (asked == null) { Drop(p); return await Api.Show(s); }
            // GMP's question after the pick: the page asks and posts the answer with the files' token
            var t = Guid.NewGuid().ToString("N");
            Touch(p.Dir);
            lock (pending) pending[t] = p with { When = DateTime.UtcNow };
            return asked == "units"
                ? Results.Json(new { question = asked, token = t, title = Strings.Plain("Import_UnitsTitle"), text = Strings.Plain("Import_UnitsQuestion"),
                    options = new[] { Strings.Plain("Import_Metric"), Strings.Plain("Import_Imperial") } })
                : Results.Json(new { question = asked, token = t, title = Strings.Plain("Import_GarminXero"), text = Strings.Plain("Import_GarminUnitsQuestion"),
                    options = new[] { Strings.Plain("Import_GarminMs"), Strings.Plain("Import_GarminAsFile") } });
        }).DisableAntiforgery();
    }

    /// <summary>Writes the upload into a temporary folder, keeping the relative paths a folder pick sends (a LabRadar
    /// report's TRK files sit beside it) with every segment reduced to a file name. The LabRadar folder is the picked
    /// folder itself (the first path segment the files share) so GMP's FindReports looks where GMP would.</summary>
    static async Task<Pending?> Store(IFormFileCollection files, ImportDevice device)
    {
        if (files.Count == 0 || files.Sum(f => f.Length) > MaxUploadBytes || files.Any(f => f.Length > MaxFileBytes)) return null;
        var dir = Directory.CreateTempSubdirectory(TempPrefix).FullName;
        var list = new List<string>();
        string? top = null;
        var oneTop = true;
        foreach (var f in files)
        {
            var parts = f.FileName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => Path.GetFileName(x) ?? "").Where(x => x is not ("" or "." or "..")).ToArray();
            if (parts.Length == 0) continue;
            if (parts.Length > 1) { var first = parts[0]!; top ??= first; oneTop &= first == top; }
            else oneTop = false;
            var path = Path.Combine([dir, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var fs = File.Create(path);
            await f.CopyToAsync(fs);
            list.Add(path);
        }
        if (list.Count == 0) { Drop(dir); return null; }
        var folder = device == ImportDevice.LabradarFolder ? (oneTop && top != null ? Path.Combine(dir, top) : dir) : null;
        return new Pending(dir, folder, list, DateTime.UtcNow);
    }

    static void PurgePending()
    {
        lock (pending)
            foreach (var (k, v) in pending.Where(kv => DateTime.UtcNow - kv.Value.When > Keep).ToList()) { Drop(v); pending.Remove(k); }
    }

    /// <summary>The expired questions' uploads, and every upload folder not used for twice as long: left by an earlier run
    /// (a restart, a crash) or by another server on this machine, whose own questions are long expired by then. A folder
    /// in use is touched whenever its question is asked or answered.</summary>
    internal static void Purge()
    {
        PurgePending();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), TempPrefix + "*"))
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > 2 * Keep) Drop(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void Touch(string dir)
    {
        if (dir.Length == 0) return;   // a gallery import holds no upload
        try { Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static void Drop(Pending p) => Drop(p.Dir);
    static void Drop(string dir) { if (dir.Length == 0) return; try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
