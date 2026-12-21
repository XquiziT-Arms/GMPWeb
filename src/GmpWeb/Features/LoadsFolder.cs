// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.Core;

namespace GmpWeb;

/// <summary>File ▸ Loads folder…: the loads folder GMP Web starts with, remembered in a file outside every loads folder
/// (the user's settings folder, "GMP Web/loads-folder.txt"). --loads on the command line still wins. Only on this
/// computer: with --lan, behind the --host proxy or in the browser build the page never sees or sets a server path.
/// The folder is used from the next start (the open loads, the session and the recovery copies stay where they are).</summary>
public static class LoadsFolder
{
    /// <summary>Where the chosen folder is remembered: %APPDATA% on Windows, ~/Library/Application Support on a Mac, ~/.config on Linux.</summary>
    public static string SettingFile() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GMP Web", "loads-folder.txt");

    /// <summary>The remembered folder while it is a full path to a folder that is there (an unplugged drive: the default).</summary>
    public static string? Remembered(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var path = File.ReadAllText(file).Trim();
            return Path.IsPathFullyQualified(path) && Directory.Exists(path) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether the page may show and set the folder: GMP Web on this computer only.</summary>
    public static bool Allowed(AppState st) => Allowed(st.Opts);

    public static bool Allowed(Options o) => !OperatingSystem.IsBrowser() && !o.Lan && o.Host == null;

    /// <summary>Remembers the folder for the next start; an empty one forgets it (back to Documents/GMP Web loads). The
    /// folder has to be there. Its own settings (gmp-web-prefs.json: units, language, colours…) come from the current
    /// folder when it has none yet, so the next start looks the same. Returns the folder the next start uses.</summary>
    public static string Remember(string? folder, string currentLoads, string file, string home)
    {
        folder = folder?.Trim().Trim('"');
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (string.IsNullOrEmpty(folder))
        {
            File.Delete(file);
            return Options.DefaultLoads(home);
        }
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("Type the folder's full path, for example D:\\Reloading\\Loads or /Users/me/Loads.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(full)) throw new ArgumentException($"There is no folder {full}. Make it first, then choose it here.");
        string prefs = Path.Combine(currentLoads, WebPrefs.FileName), copy = Path.Combine(full, WebPrefs.FileName);
        if (File.Exists(prefs) && !File.Exists(copy)) File.Copy(prefs, copy);
        File.WriteAllText(file, full + Environment.NewLine);
        return full;
    }

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        IResult NotHere() => Api.Bad(Strings.Plain("Web_LoadsFolderHere"));

        api.MapGet("/loads-folder", () => !Allowed(st) ? NotHere() : Results.Ok(new
        {
            current = st.Opts.Loads,
            next = st.Opts.LoadsGiven ? st.Opts.Loads : Remembered(SettingFile()) ?? Options.DefaultLoads(home),
            remembered = Remembered(SettingFile()),
            defaultFolder = Options.DefaultLoads(home),
            given = st.Opts.LoadsGiven,   // --loads: the start script's folder wins over the remembered one
        }));

        api.MapPost("/loads-folder", (LoadsFolderRequest r) =>
        {
            if (!Allowed(st)) return NotHere();
            try
            {
                var next = Remember(r.Folder, st.Opts.Loads, SettingFile(), home);
                return Results.Ok(new { next, now = string.Equals(next, st.Opts.Loads, RecentFiles.PathComparison) });
            }
            catch (ArgumentException e) { return Api.Bad(e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Api.Bad($"Could not remember the folder: {e.Message}"); }
        });

        // GMP's Show the file in its folder (the tab menu, MainWindowViewModel.ShowOnDisk) and File ▸ Show project on disk..
        // (ShowProjectOnDisk): the system's file manager on this computer opens on the file, through GMP's LoadFolder.Show
        // (SystemOpener's ShowFile). The path stays on the server; only on this computer, as the loads folder.
        IResult NotHereShow() => Api.Bad(Strings.Plain("Web_ShowOnDiskHere"));
        api.MapPost("/s/{id}/show-on-disk", (string id) =>
        {
            if (!Allowed(st)) return NotHereShow();
            if (st.Sessions.Find(id) is not { } s) return Results.NotFound();
            if (s.LoadsFile is not { } path) return Api.Bad(Strings.Plain("Web_LoadNoFile"));
            ShowFile(path);
            return Results.Ok();
        });
        api.MapPost("/project/show-on-disk", () =>
        {
            if (!Allowed(st)) return NotHereShow();
            if (st.Project is not { } p) return Api.Bad(Strings.Plain("Web_NoProject"));
            ShowFile(p.Path);
            return Results.Ok();
        });
    }

    /// <summary>GMP's LoadFolder.Show; a Debug build's tests write the path to GMPWEB_TEST_SHOW instead of opening a window.</summary>
    static void ShowFile(string path)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("GMPWEB_TEST_SHOW") is { Length: > 0 } log)
        {
            File.AppendAllText(log, path + Environment.NewLine);
            return;
        }
#endif
        Grt.App.Services.LoadFolder.Show(path);
    }
}

public sealed record LoadsFolderRequest(string? Folder);
