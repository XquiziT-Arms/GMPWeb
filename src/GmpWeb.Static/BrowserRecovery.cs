// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json;
using System.Xml.Linq;
using Grt.App;
using Grt.Core;

namespace GmpWeb.Static;

/// <summary>GMP's CrashRecovery in the browser. The server writes its recovery copies when its process dies or stops
/// (Recovery); a browser tab gets no such moment (a reload, a closed tab, a killed worker). So after every change the
/// changed loads are kept in <paramref name="file"/> (in HOME, stored in IndexedDB with the rest before the change is
/// answered), and the next start writes them as GMP's CrashRecovery copies, with its notice, before GMP's start-up reads it.</summary>
public sealed class BrowserRecovery(string file)
{
    /// <summary>The kept loads' file in HOME.</summary>
    public const string FileName = "gmp-web-recovery.json";

    sealed record Entry(string Xml, string? LoadsFile, string Caption);

    readonly object _gate = new();
    string _kept = "";

    /// <summary>After a change: the changed loads as they are now, or the file removed when none is. Never throws.</summary>
    public void Keep(IReadOnlyList<LoadSession> sessions)
    {
        lock (_gate)
            try
            {
                var entries = new List<Entry>();
                foreach (var s in sessions)
                    try { if (Recovery.Take(s) is { } c) entries.Add(new Entry(c.Xml.ToString(SaveOptions.DisableFormatting), c.LoadFile, c.Caption)); }
                    catch { }   // the next load is still kept
                var json = entries.Count == 0 ? "" : JsonSerializer.Serialize(entries);
                if (json == _kept) return;
                if (json.Length == 0) File.Delete(file);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file + ".tmp", json);
                    File.Move(file + ".tmp", file, overwrite: true);
                }
                _kept = json;
            }
            catch { }   // never throws (it runs after every change): the next change tries again
    }

    /// <summary>At start, before GMP's start-up (AppState.StartUp takes the notice): the loads kept by the last run, as
    /// Recovery's copies in <paramref name="folder"/> or next to their files; the kept file is removed. Never throws;
    /// returns the copies.</summary>
    public static IReadOnlyList<string> Recover(string file, string folder)
    {
        try
        {
            if (!File.Exists(file)) return [];
            var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file)) ?? [];
            var copies = new List<CrashRecovery.Copy>();
            foreach (var e in entries)
                try { copies.Add(new CrashRecovery.Copy(GrtXml.Parse(e.Xml, LoadOptions.PreserveWhitespace), e.LoadsFile, e.Caption)); }
                catch { }
            var written = CrashRecovery.Write(copies, folder, copies.Where(c => c.LoadFile != null).Select(c => c.LoadFile!));
            File.Delete(file);
            return written;
        }
        catch { return []; }
    }
}
