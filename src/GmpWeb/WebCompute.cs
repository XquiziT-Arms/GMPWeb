// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb;

/// <summary>GMP Web's compute for its Workspace (LoadSession): GMP's <see cref="Workspace.Default"/> (the load and its
/// ladder, then the speed caution from the measured strings), with the caution's engine runs kept (perf-lag).
/// The caution runs the load once at each measured charge (ChronoVsSim.Compute: LadderDriver.RunAt), so every change to a
/// Measurement tab (a tab closed or added, a chrono value, Undo) ran all of them again, ~60 ms for 20 strings in the browser.
/// Here each charge's row is kept for the engine's inputs it was run with: the load without its appendix (the engine
/// reads no part of it), the settings and the charge itself (its name, mass and shots, which give the row's measured
/// side). A row is ChronoVsSim.Compute's own for that charge, and the caution is ChronoVsSim.Ahead over the rows in
/// Compute's order, so the caution is the one Workspace.Default gives (WebComputeTests holds them to it).</summary>
public static class WebCompute
{
    /// <summary>Workspace.Default's steps with the rows kept; see the class.</summary>
    public static ComputeOutcome Run(XDocument load, Settings settings, CancellationToken ct)
    {
        var o = LadderDriver.Compute(load, settings, null, ct);
        try { return o with { Ahead = Ahead(load, settings, o.MainChargeKg, ct) }; }
        catch (Exception e) when (e is not OperationCanceledException) { return o; }
    }

    /// <summary>ChronoVsSim.Ahead(load, settings, chargeKg, ct) with each charge's row kept.</summary>
    public static SpeedAhead? Ahead(XDocument load, Settings settings, double chargeKg, CancellationToken ct = default)
    {
        var charges = ChronoVsSim.Charges(load);
        if (!(ChronoVsSim.Usable(charges) && chargeKg > 0)) return null;
        if (EngineKey(load, settings) is not { } key) return ChronoVsSim.Ahead(load, settings, chargeKg, ct);
        var rows = new List<ChronoVsSimRow>();
        foreach (var c in charges)
        {
            ct.ThrowIfCancellationRequested();
            var ck = JsonSerializer.Serialize(c, ChargeJson);
            if (!Rows.TryGet(key, ck, out var got))
                Rows.Put(key, ck, got = [.. ChronoVsSim.Compute(load, settings, [c], ct).Rows]);
            rows.AddRange(got);
        }
        return ChronoVsSim.Ahead(new ChronoVsSimResult(rows, null, 0, null), chargeKg);
    }

    // the charge as its row sees it: every public value (name, mass, shots, a LabRadar series' column), doubles exactly
    static readonly JsonSerializerOptions ChargeJson = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = false,
    };

    /// <summary>The engine's view of the load: its text without the appendix, and the settings; null (nothing kept) in
    /// BNP1 mode, whose powder comes from a store that can change under the same settings (Gordon's model, Interior.Run's
    /// other branch, reads only the load and the settings' numbers), and when the appendix is not where GMP keeps it or
    /// holds anything the load's reader looks for (an input, ladder steps).</summary>
    internal static (string Load, Settings Settings)? EngineKey(XDocument load, Settings settings)
    {
        if (settings.Model != InteriorModel.Grt) return null;
        if (load.Root is not { } root) return null;
        var input = root.Element("InnerBallistikInput");
        foreach (var a in load.Descendants("appendix"))
        {
            if (a.Parent != input) return null;
            foreach (var e in a.Descendants())
                if (e.Name.LocalName.Equals("input", StringComparison.OrdinalIgnoreCase)
                    || e.Name.LocalName.Contains("ladder", StringComparison.OrdinalIgnoreCase)) return null;
        }
        var copy = new XElement(root);
        copy.Element("InnerBallistikInput")?.Elements("appendix").Remove();
        return (copy.ToString(SaveOptions.DisableFormatting), settings);
    }

    /// <summary>The kept rows: for the last few engine keys (loads and their settings), each charge's.</summary>
    static class Rows
    {
        const int Loads = 4, ChargesPerLoad = 512;
        static readonly LinkedList<((string Load, Settings Settings) Key, Dictionary<string, ChronoVsSimRow[]> Charges)> Kept = new();
        static readonly object Gate = new();

        public static bool TryGet((string, Settings) key, string charge, out ChronoVsSimRow[] rows)
        {
            lock (Gate)
                for (var n = Kept.First; n != null; n = n.Next)
                    if (n.Value.Key.Equals(key))
                    {
                        Kept.Remove(n);
                        Kept.AddFirst(n);
                        return n.Value.Charges.TryGetValue(charge, out rows!);
                    }
            rows = [];
            return false;
        }

        public static void Put((string, Settings) key, string charge, ChronoVsSimRow[] rows)
        {
            lock (Gate)
            {
                var n = Kept.First;
                while (n != null && !n.Value.Key.Equals(key)) n = n.Next;
                if (n == null)
                {
                    Kept.AddFirst((key, new()));
                    while (Kept.Count > Loads) Kept.RemoveLast();
                    n = Kept.First!;
                }
                if (n.Value.Charges.Count >= ChargesPerLoad) n.Value.Charges.Clear();
                n.Value.Charges[charge] = rows;
            }
        }
    }
}
