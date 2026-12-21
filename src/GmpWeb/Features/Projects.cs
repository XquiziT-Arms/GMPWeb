// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>GMP's projects (MainWindowViewModel.Projects.cs): a .grtproject lists a window's
/// saved loads and the active one; it holds no load data. The page is GMP's one window, so the project is every open load
/// with a file, in tab order. The files live in the loads folder and are read and written with GMP's ProjectFile, so GRT and
/// GMP share them. Opening a project opens its loads into the page (one already open is kept); a load that can't be opened
/// is left out with GMP's error as a notice, and the project then counts as changed.</summary>
public static class Projects
{
    /// <summary>The open project: its file, the paths last saved or read and the window rectangle read from the file
    /// (written back unchanged, GMP's window has no counterpart here).</summary>
    public sealed record Link(string Path, IReadOnlyList<string> Items, WindowRect? Window);

    public const string Extension = ProjectFile.Extension;

    static readonly StringComparer PathComparer = StringComparer.FromComparison(RecentFiles.PathComparison);

    /// <summary>GMP's OpenProjectFileAsync for the project file <paramref name="path"/>: its loads open in order (only those in
    /// the loads folder; one already open is used as it is) and it becomes the open project. The active load's id and the
    /// notices of the loads left out. Told = the load that has GMP's one "user verified" note for them all (GMP's
    /// TellOpenedAsync): the last one opened now with a value not verified yet, the active one counting as the last.</summary>
    public static (string? Active, List<string> Notices, LoadSession? Told) Open(AppState st, string path, ProjectFile file)
    {
        var notices = new List<string>();
        var opened = new List<LoadSession>();
        string? active = null;
        var free = st.Sessions.All.ToList();   // each open load stands in for one item (a file listed twice opens twice)
        for (var i = 0; i < file.Items.Count; i++)
        {
            var item = AppShell.FullPath(file.Items[i]);
            // only loads in the loads folder open: a shared project can't reach other files on the server
            if (Guard.InLoads(st, item) is not { } name)
            {
                notices.Add($"No load named {Path.GetFileName(item)}.");
                continue;
            }
            var s = free.FirstOrDefault(x => x.LoadsFile is { } f && PathComparer.Equals(AppShell.FullPath(f), item));
            if (s != null) free.Remove(s);
            else
            {
                try { opened.Add(s = LoadApi.TellRestored(st.Start(GrtLoadFile.Open(item), item))); }
                catch (Exception e) { notices.Add(Strings.Format("Error_OpenFailed", name, Guard.Scrub(e.Message, item, name))); continue; }
            }
            if (i == file.ActiveIdx) active = s.Id;
        }
        st.Project = new Link(path, file.Items, file.Window);
        st.Remember(path);   // Recently used projects
        var told = opened.OrderBy(s => s.Id == active).LastOrDefault(s => { lock (s.Gate) return s.Vm.MeasureNote != null; });
        told?.TellOpened();
        return (active, notices, told);
    }

    /// <summary>The note of an opened project for the page: in the answer, so it shows at once on a tab behind too.</summary>
    static object? VerifyNote(LoadSession? told)
    {
        if (told == null) return null;
        lock (told.Gate) return told.TakeVerifyNote();
    }

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // the loads folder's project files, as "subfolder/name.grtproject"
        api.MapGet("/projects", () => Directory.EnumerateFiles(st.Opts.Loads, "*" + Extension, SearchOption.AllDirectories)
            .Select(st.LoadsName).Order(StringComparer.OrdinalIgnoreCase));

        api.MapGet("/project", () => State(st));

        // File ▸ Open Project.. (GMP's OpenProjectFileAsync): the project's loads open in order, the active one is told to the
        // page; a load already open is used as it is.
        api.MapPost("/project/open", (ProjectOpenRequest r) =>
        {
            if (st.LoadsPath(r.File) is not { } path || !File.Exists(path)) return Results.NotFound(new { error = $"No project named {r.File}." });
            ProjectFile file;
            try { file = ProjectFile.Read(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
            {
                return Api.Bad($"Could not open {r.File}: {e.Message}");
            }
            var (active, notices, told) = Open(st, path, file);
            return Results.Ok(new { project = State(st), active, sessions = LoadApi.Sessions(st), notices, verifyNote = VerifyNote(told) });
        });

        // File ▸ Save Project changes / Save this window as Project.. (GMP's SaveProjectAsync): every open load with a file,
        // in tab order, and the page's active tab. A name saves as; an existing other file asks first (409).
        api.MapPost("/project/save", (ProjectSaveRequest r) =>
        {
            var path = st.Project?.Path;
            var name = r.Name?.Trim();
            if (!string.IsNullOrEmpty(name))
            {
                if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) name += Extension;
                if (st.LoadsPath(name) is not { } p) return Api.Bad("Use a file name, with a subfolder of the loads folder at most.");
                if (File.Exists(p) && !PathComparer.Equals(p, path) && !r.Overwrite)
                    return Results.Conflict(new { error = $"{name} is already in the loads folder. Replace it?" });
                path = p;
            }
            else if (path == null) return Api.Bad(Strings.Format("Web_NoProjectUse", Strings.Plain("Cmd_SaveAsProject")));
            var saved = st.Sessions.All.Where(s => s.LoadsFile != null).ToList();
            var items = saved.Select(s => s.LoadsFile!).ToList();
            var file = new ProjectFile(items, Math.Max(0, saved.FindIndex(s => s.Id == r.Active)), st.Project?.Window);
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); file.Write(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Api.Bad($"Could not save {st.LoadsName(path)}: {e.Message}. The file on disk is unchanged.");
            }
            st.Project = new Link(path, items, file.Window);
            st.Remember(path);   // A saved project goes on Recently used projects
            return Results.Ok(State(st));
        });

        // File ▸ Recently used projects..: the projects opened or saved, newest first, labelled like
        // Last opened (GMP's Fill = AppShell.RecentLabel); the page gets a loads-folder name or a hash, never a server path.
        api.MapGet("/recent-projects", () =>
        {
            var list = st.RecentProjects;
            return Results.Json(list.Select(p =>
            {
                var label = AppShell.RecentLabel(list, p);
                return new { path = Guard.RecentKey(st, p), label, name = Guard.InLoads(st, p) ?? label };
            }));
        });

        // GMP's OpenRecentProjectAsync: only a listed project opens, as Open Project.. does; one that is gone shows GMP's
        // open error and leaves the list.
        api.MapPost("/recent-projects/open", (RecentRequest r) =>
        {
            if (st.RecentProjects.FirstOrDefault(p => Guard.RecentKey(st, p) == r.Path) is not { } path)
                return Results.NotFound(new { error = "That project is not in the Recently used projects list." });
            ProjectFile file;
            try { file = ProjectFile.Read(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
            {
                if (!File.Exists(path)) st.Forget(path);
                var name = Guard.Shown(st, path);
                return Api.Bad(Strings.Format("Error_OpenFailed", name, Guard.Scrub(e.Message, path, name)));
            }
            var (active, notices, told) = Open(st, path, file);
            return Results.Ok(new { project = State(st), active, sessions = LoadApi.Sessions(st), notices, verifyNote = VerifyNote(told) });
        });

        // File ▸ Close Project (GMP's CloseProjectAsync): a changed project asks GMP's Save / Don't save / Cancel question
        // first (409; the page asks and saves or confirms); the loads stay open.
        api.MapPost("/project/close", (ProjectCloseRequest r) =>
        {
            if (st.Project is not { } p) return Api.Bad(Strings.Plain("Web_NoProject"));
            if (Changed(st, p) && !r.Confirm) return Results.Conflict(new { error = $"Save the changes to \"{Path.GetFileName(p.Path)}\"?" });
            st.Project = null;
            return Results.Ok(State(st));
        });
    }

    /// <summary>What the page shows: the project's name in the loads folder (the file name when it lies outside), GMP's Changed
    /// flag and the preset's project tab colours for the light and dark looks.</summary>
    public static object State(AppState st)
    {
        var p = st.Project;
        return new
        {
            open = p != null,
            name = p != null ? Name(st, p.Path) : null,
            path = p != null ? Name(st, p.Path) : null,   // the tab's tooltip: no server path to the page
            changed = p != null && Changed(st, p),
            colours = new { light = TabColours(st.Colours("light")), dark = TabColours(st.Colours("dark")) },
        };
    }

    /// <summary>GMP paints the tabs with the preset's project colours and the theme's text; the page picks white text on
    /// a dark tab (the shipped presets' project blue is dark in both looks).</summary>
    static object TabColours(Grt.App.ViewModels.PresetColours c)
    {
        var bg = c.Hex("color_tabpanel_project_bg");
        return new
        {
            bg,
            inactive = c.Hex("color_tabpanel_project_bg_inactive"),
            border = c.Hex("color_tabpanel_project_border_selected"),
            text = Luma(bg) < 0.5 ? "#ffffff" : null,
        };
    }

    static double Luma(string hex)
    {
        if (hex.Length < 7) return 1;
        var (r, g, b) = (Convert.ToInt32(hex[1..3], 16), Convert.ToInt32(hex[3..5], 16), Convert.ToInt32(hex[5..7], 16));
        return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
    }

    static string Name(AppState st, string path)
    {
        var name = st.LoadsName(path);
        return name.StartsWith("..") || Path.IsPathRooted(name) ? Path.GetFileName(path) : name;
    }

    /// <summary>GMP's ProjectChanged: the open loads with a file, in order, are no longer the project's list.</summary>
    static bool Changed(AppState st, Link p) => AppShell.ProjectChanged(st.Sessions.All.Select(s => s.LoadsFile).OfType<string>(), p.Items);
}

public record ProjectOpenRequest(string File);
public record ProjectSaveRequest(string? Name, bool Overwrite, string? Active);
public record ProjectCloseRequest(bool Confirm);
