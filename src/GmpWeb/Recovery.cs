// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;

namespace GmpWeb;

/// <summary>GMP's CrashRecovery for the server: when the process dies of an unhandled exception, or is stopped while
/// loads have unsaved changes (the browser can't be asked like GMP's quit does), each changed load is written to a
/// recovery copy by GMP's own <see cref="CrashRecovery.Write"/> ("&lt;name&gt;.recovered.grtload", next to its file, or in the
/// loads folder's Recovered folder for a load never saved; never over an existing file), listed in GMP's notice the next
/// start shows once (GMP's App_Recovered). What is GMP Web's own: the sessions (each under its gate, with the file in the
/// loads folder it came from) and the folder.</summary>
public static class Recovery
{
    static int _installed;

    public static string Folder(string loads) => Path.Combine(loads, CrashRecovery.FolderName);

    /// <summary>Writes the recovery copies when the process dies of an unhandled exception (once per process).</summary>
    public static void Install(Func<IReadOnlyList<LoadSession>> sessions, string folder)
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            // off this thread with a time limit: a load locked by the crashed thread must not hang the exit
            try { Task.Run(() => Save(sessions(), folder)).Wait(TimeSpan.FromSeconds(10)); }
            catch { }   // the process is ending: a failed or timed-out save has no one left to tell
        };
        // a lost task's fault is logged before it is set aside: it no longer vanishes without a trace
        TaskScheduler.UnobservedTaskException += (_, e) => { Background.Log("a background task", e.Exception); e.SetObserved(); };
    }

    /// <summary>Writes every changed load's copy and adds them to the notice. Never throws; returns the copies.</summary>
    public static IReadOnlyList<string> Save(IReadOnlyList<LoadSession> sessions, string folder)
    {
        var copies = new List<CrashRecovery.Copy>();
        try
        {
            foreach (var s in sessions)
                try { if (Take(s) is { } copy) copies.Add(copy); }
                catch { }   // the next load still gets its copy
            // never written over: any open load's own file
            return CrashRecovery.Write(copies, folder, sessions.Where(s => s.LoadsFile != null).Select(s => s.LoadsFile!));
        }
        catch { return []; }
    }

    /// <summary>The copy of <paramref name="s"/>, or null when it has no unsaved changes: the load's XML, its file in the loads
    /// folder (the one it was opened from or saved to: an uploaded load's document names the temporary copy it was read from,
    /// which is gone) and its caption for a load never saved.</summary>
    public static CrashRecovery.Copy? Take(LoadSession s)
    {
        var doc = s.Document;
        lock (s.Gate) return doc.Changed ? new CrashRecovery.Copy(doc.Snapshot(), s.LoadsFile, doc.Caption) : null;
    }

    /// <summary>GMP's notice: the copies listed since the last start that still exist; the notice is removed. Never throws.</summary>
    public static IReadOnlyList<string> TakeNotice(string folder) => CrashRecovery.TakeNotice(folder);
}
