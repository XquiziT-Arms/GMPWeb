// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>Help ▸ Check for new version/update.. and the Help links like GMP's (MainWindowViewModel's update and
/// Help commands on GMP's UpdateCheck). The server reads GMP Web's own update.info (<see cref="FeedUrl"/>), not GMP's,
/// so it only offers GMP Web versions; the page shows GMP's boxes (the error alert,
/// "up to date" with Show Info, the update window with Download / Discord / Close) and the toolbar's "New version … is
/// available!" button. The start-up question (automatic checks in the future) is asked once per server start until
/// answered Yes or "Do not show this anymore", then the check runs at most once a day: a newer version opens the update
/// window once per version (GMP 1.0.0), an error shows nothing; the answers and the version shown are kept in
/// gmp-web-prefs.json as GMP keeps them in its session file.</summary>
public static class Updates
{
    public record StartRequest(bool? Yes, bool? DontAsk);

    /// <summary>GMP Web's update.info, in GMP's format: the sync writes sync/update.info for each GMP version it merges
    /// (GMP Web's version is the GMP version it is built from). While the repo is private every check
    /// fails as GMP's does while its file is unshared: the manual check shows GMP's error, the start-up check stays silent.</summary>
    public const string FeedUrl = "https://raw.githubusercontent.com/XquiziT-Arms/GMPWeb/master/sync/update.info";
    /// <summary>Where the update window's Download goes: GMP Web's releases, not GMP's Drive folder.</summary>
    public const string DownloadsUrl = "https://github.com/XquiziT-Arms/GMPWeb/releases";

    static readonly Lazy<HttpClient> Http = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };   // GMP's UpdateCheck limits
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GMPWeb");
        return http;
    });

    /// <summary>The static build's reader (the browser host sets it): the site's own version.json, not the feed, since a
    /// newer version there is a reload away. Null on the server.</summary>
    public static Func<CancellationToken, Task<UpdateInfo>>? SiteFetch { get; set; }

    /// <summary>GMP's UpdateCheck reading GMP Web's feed (the site's version in the browser); prefs as GMP keeps them.</summary>
    public static UpdateCheck NewCheck(bool auto, bool dontAsk, long? lastCheck, string? shown = null) => new()
    {
        Fetch = SiteFetch ?? (ct => UpdateInfo.FetchAsync(Http.Value, new Uri(FeedUrl), ct)),
        Auto = auto, DontAsk = dontAsk, LastCheck = lastCheck, Shown = shown,
    };

    /// <summary>What the page needs for the Help menu: GMP's links, and whether Documentation (PDF)… shows (the folder
    /// doku/pdf beside the program exists, GMP's HasManualFolder) and is enabled (a manual PDF is there).</summary>
    public static object Info(AppState st) => new
    {
        discord = MainWindowViewModel.DiscordUrl,
        memorial = MainWindowViewModel.GordonMemorialUrl,
        downloads = OperatingSystem.IsBrowser() ? null : DownloadsUrl,   // the browser's new version is the site's: Restart now
        manualFolder = Directory.Exists(st.ManualFolder),
        manual = Manual(st) != null,
    };

    /// <summary>GMP's Manual(): the manual in the GUI language, English otherwise.</summary>
    static string? Manual(AppState st) =>
        MainWindowViewModel.FindManual(st.ManualFolder, (st.Languages.Chosen ?? "en").Split('-', '_')[0]);

    /// <summary>GMP's UpdateErrorText: no connection or a timeout (the exception wraps the network error) says so; an
    /// HTTP error or a file that isn't an update file names what went wrong.</summary>
    static string ErrorText(UpdateCheckException ex) =>
        ex.InnerException is null ? Strings.Format("Update_ErrorServer", ex.Message) : Strings.Plain("Update_Error");

    static object Buttons() => new
    {
        ok = Strings.Plain("Ok"), showInfo = Strings.Plain("Update_ShowInfo"), download = Strings.Plain("Update_Download"),
        discord = Strings.Plain("Update_Discord"), close = Strings.Plain("Update_Close"), yes = Strings.Plain("Db_Yes"), no = Strings.Plain("Db_No"),
        // the update window's first button in the browser: the page starts again on the site's new version
        restart = OperatingSystem.IsBrowser() ? Strings.Plain("Cmd_RestartNow") : null,
    };

    /// <summary>The toolbar's state: GMP's Updates.IsAvailable / Caption, with the newer version's text for ShowUpdate;
    /// <paramref name="show"/>: the start-up check opens the update window (GMP 1.0.0, once per newer version).</summary>
    static object State(AppState st, bool show) => new
    {
        show,
        available = st.Updates.IsAvailable,
        caption = st.Updates.Caption,
        text = st.Updates.Available?.Text,
        title = Strings.Plain("Update_Title"),
        buttons = Buttons(),
    };

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // the toolbar button's state and, once per server start, GMP's start-up question (UpdateCheckAtStartAsync)
        api.MapGet("/update", () =>
        {
            var ask = st.TakeUpdateQuestion();
            return Results.Json(new
            {
                available = st.Updates.IsAvailable, caption = st.Updates.Caption, text = st.Updates.Available?.Text,
                title = Strings.Plain("Update_Title"), buttons = Buttons(),
                ask = ask ? new { text = Strings.Plain("Update_Ask"), dontAsk = Strings.Plain("Update_DontAsk") } : null,
            });
        });

        // GMP's UpdateCheckAtStartAsync: the question's answer (when it was asked), then the silent daily check
        api.MapPost("/update/start", async (StartRequest r) =>
        {
            if (r.Yes is { } yes)
            {
                st.Updates.Auto = yes;
                st.Updates.DontAsk = r.DontAsk == true;
                st.SaveUpdatePrefs();
            }
            var show = false;
            if (AppShell.UpdateDue(st.Updates))
            {
                try
                {
                    await st.Updates.CheckAsync();
                    // GMP 1.0.0: a newer version opens the update window once per version, then only the toolbar button shows it
                    lock (st.Updates)
                    {
                        if (st.Updates.Available is { } newer && newer.Version != st.Updates.Shown)
                        {
                            st.Updates.Shown = newer.Version;
                            show = true;
                        }
                    }
                }
                catch (UpdateCheckException) { }   // silent, like GMP's
                st.SaveUpdatePrefs();
            }
            return Results.Json(State(st, show));
        });

        // Help ▸ Check for new version/update.. (GMP's CheckForUpdateAsync): the error alert's text, or the update window's
        // heading and text with whether a newer version was read (the page shows "up to date" with Show Info otherwise)
        api.MapPost("/update/check", async () =>
        {
            UpdateInfo info;
            try { info = await st.Updates.CheckAsync(); }
            catch (UpdateCheckException ex)
            {
                st.SaveUpdatePrefs();
                return Results.Json(new { title = Strings.Plain("Update_Title"), failed = ErrorText(ex), buttons = Buttons() });
            }
            st.SaveUpdatePrefs();
            var available = st.Updates.IsAvailable;
            return Results.Json(new
            {
                title = Strings.Plain("Update_Title"),
                available,
                caption = st.Updates.Caption,
                heading = available ? st.Updates.Caption : Strings.Format("Update_Newest", info.Version),
                text = info.Text,
                upToDate = Strings.Format("Update_Newest", info.Version) + "\n\n" + Strings.Plain("Update_UpToDate"),
                buttons = Buttons(),
            });
        });

        // Help ▸ Documentation (PDF)…, Shift+F1 (GMP's OpenManualCommand): the manual inline in a new tab
        api.MapGet("/manual", () => Manual(st) is { } pdf
            ? Results.File(pdf, "application/pdf", enableRangeProcessing: true)
            : Results.NotFound(new { error = "No manual PDF in " + st.ManualFolder }));
    }
}
