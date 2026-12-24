// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Grt.Core;
using Grt.Engine;

namespace GmpWeb;

/// <summary>GMP Web's compute for its Workspace (LoadSession): GMP's <see cref="Workspace.Default"/> (the load and its
/// ladder, then the speed caution from the measured strings), with the engine's answers kept for the engine's inputs, so a
/// change the engine can't see (a Measurement tab closed or added, a chrono value, Undo back to a load seen before) runs
/// nothing again.
/// <para>What the engine reads (<see cref="EngineKey"/>): the load without its appendix (the reader looks at no part of
/// it), the settings and, in BNP1 mode, the powder the store resolves for the load (a value record). Two parts are kept for
/// that key: LadderDriver.Compute's outcome (the load and its ladder, outcome-cache; the last
/// <see cref="OutcomesKept"/> keys) and the speed caution's row for each measured charge (perf-lag; the charge
/// itself, its name, mass and shots, is part of that row's key, since it gives the row's measured side). A row is
/// ChronoVsSim.Compute's own for that charge, and the caution is ChronoVsSim.Ahead over the rows in Compute's order, so
/// outcome and caution are the ones Workspace.Default gives (WebComputeTests holds them to it).</para>
/// <para>In BNP1 mode the run is made with that resolved powder (the store's resolver replaced by one giving it), so what
/// is kept is what the key says even if the store changes during the run; Interior.Run asks the resolver for the same
/// load on every run, so the numbers are the same. A kept outcome is shared, never copied: its Steps are a read-only
/// list, and nothing in GMP or GMP Web writes to a Result after the engine made it (GMP's own Workspace redraws one
/// outcome many times; checked, and WebComputeTests compares a kept outcome with a fresh one after the view
/// model showed it). A canceled or failed run keeps nothing.</para></summary>
public static class WebCompute
{
    /// <summary>How many engine keys keep their outcome: a load's main run and ladder steps (with Compare with GRT,
    /// twice), each Result ~2000 points.</summary>
    internal const int OutcomesKept = 6;
    static readonly Outcomes Kept = new(OutcomesKept);

    /// <summary>Workspace.Default's steps with the engine's answers kept; see the class.</summary>
    public static ComputeOutcome Run(XDocument load, Settings settings, CancellationToken ct) =>
        Run(load, settings, ct, Kept, out _);

    /// <summary><see cref="Run(XDocument, Settings, CancellationToken)"/> with <paramref name="kept"/> for the outcomes
    /// (tests); <paramref name="hit"/>: the outcome was a kept one.</summary>
    internal static ComputeOutcome Run(XDocument load, Settings settings, CancellationToken ct, Outcomes kept, out bool hit)
    {
        var engine = EngineOf(load, settings);
        hit = false;
        ComputeOutcome o;
        if (engine is { } e && kept.TryGet(e.Key, out var got)) { o = got; hit = true; }
        else
        {
            o = LadderDriver.Compute(load, engine?.Run ?? settings, null, ct);
            o = o with { Steps = new ReadOnlyCollection<LadderStep>([.. o.Steps]) };   // shared once kept: nobody adds a step
            if (engine is { } k) kept.Put(k.Key, o);   // only a finished run: a cancel threw above
        }
        try { return o with { Ahead = Ahead(load, settings, o.MainChargeKg, ct, engine) }; }
        catch (Exception x) when (x is not OperationCanceledException) { return o; }
    }

    /// <summary>ChronoVsSim.Ahead(load, settings, chargeKg, ct) with each charge's row kept.</summary>
    public static SpeedAhead? Ahead(XDocument load, Settings settings, double chargeKg, CancellationToken ct = default) =>
        Ahead(load, settings, chargeKg, ct, EngineOf(load, settings));

    static SpeedAhead? Ahead(XDocument load, Settings settings, double chargeKg, CancellationToken ct, Engine? engine)
    {
        var charges = ChronoVsSim.Charges(load);
        if (!(ChronoVsSim.Usable(charges) && chargeKg > 0)) return null;
        if (engine is not { } e) return ChronoVsSim.Ahead(load, settings, chargeKg, ct);
        var rows = new List<ChronoVsSimRow>();
        foreach (var c in charges)
        {
            ct.ThrowIfCancellationRequested();
            var ck = JsonSerializer.Serialize(c, ChargeJson);
            if (!Rows.TryGet(e.Key, ck, out var got))
                Rows.Put(e.Key, ck, got = [.. ChronoVsSim.Compute(load, e.Run, [c], ct).Rows]);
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

    /// <summary>What the engine reads: the load's text without the appendix, the settings without the BNP1 resolver, and
    /// the powder it resolved (null in Gordon's model, whose run reads only the load and the settings' numbers).</summary>
    internal sealed record Key(string Load, Settings Settings, Bnp1Powder? Powder);

    /// <summary>The key, and the settings to run with (in BNP1 mode the resolver gives the key's powder).</summary>
    internal sealed record Engine(Key Key, Settings Run);

    /// <summary>The engine's view of the load (<see cref="Engine"/>); null (nothing kept) when the appendix is not where
    /// GMP keeps it or holds anything the load's reader looks for (an input, ladder steps), and in BNP1 mode when there is no
    /// resolver or it gives no powder or fails (then the run goes as GMP's, which finds the same).</summary>
    internal static Engine? EngineOf(XDocument load, Settings settings)
    {
        if (load.Root is not { } root) return null;
        var input = root.Element("InnerBallistikInput");
        foreach (var a in load.Descendants("appendix"))
        {
            if (a.Parent != input) return null;
            foreach (var e in a.Descendants())
                if (e.Name.LocalName.Equals("input", StringComparison.OrdinalIgnoreCase)
                    || e.Name.LocalName.Contains("ladder", StringComparison.OrdinalIgnoreCase)) return null;
        }
        Bnp1Powder? powder = null;
        var run = settings;
        if (settings.Model != InteriorModel.Grt)
        {
            if (settings.Model != InteriorModel.Bnp1 || settings.Bnp1Powder is not { } resolve) return null;
            try { powder = resolve(load); }   // Interior.Run's call, on the same load
            catch (Exception e) when (e is not OperationCanceledException) { return null; }
            if (powder is null) return null;
            var used = powder;
            run = settings with { Bnp1Powder = _ => used };
        }
        // the load without its appendix (built without copying it: a load's pictures live there) and without the load's own
        // model (gmp* inputs, which the engine never reads: they come in through the settings, which are in the key;
        // GMP writes them quietly after the first run of a load, so an Undo back to the opened load would miss with them)
        var text = new XElement(root.Name, root.Attributes(), root.Nodes().Select(n => n != input ? n
            : new XElement(input.Name, input.Attributes(), input.Nodes()
                .Where(c => c is not XElement { Name.LocalName: "appendix" })
                .Select(c => c is XElement e && e.Name.LocalName.Equals(LoadModel.Section, StringComparison.OrdinalIgnoreCase)
                    ? new XElement(e.Name, e.Attributes(), e.Nodes().Where(i => !IsLoadModel(i)))
                    : c))))
            .ToString(SaveOptions.DisableFormatting);
        return new(new(text, settings with { Bnp1Powder = null }, powder), run);
    }

    static readonly HashSet<string> LoadModelInputs = new(StringComparer.OrdinalIgnoreCase)
        { LoadModel.ModelName, LoadModel.CompareName, LoadModel.HeatLossName, LoadModel.CovolumeName };

    static bool IsLoadModel(XNode n) =>
        n is XElement { Name.LocalName: "input" } i && (string?)i.Attribute("name") is { } name && LoadModelInputs.Contains(name);

    /// <summary>The key alone (<see cref="EngineOf"/>), null when nothing is kept.</summary>
    internal static Key? EngineKey(XDocument load, Settings settings) => EngineOf(load, settings)?.Key;

    /// <summary>The kept outcomes: the last <c>size</c> engine keys', most recent first.</summary>
    internal sealed class Outcomes(int size)
    {
        readonly LinkedList<(Key Key, ComputeOutcome Outcome)> kept = new();

        public bool TryGet(Key key, out ComputeOutcome outcome)
        {
            lock (kept)
                for (var n = kept.First; n != null; n = n.Next)
                    if (n.Value.Key.Equals(key))
                    {
                        kept.Remove(n);
                        kept.AddFirst(n);
                        outcome = n.Value.Outcome;
                        return true;
                    }
            outcome = null!;
            return false;
        }

        public void Put(Key key, ComputeOutcome outcome)
        {
            lock (kept)
            {
                for (var n = kept.First; n != null; n = n.Next)
                    if (n.Value.Key.Equals(key)) { kept.Remove(n); break; }
                kept.AddFirst((key, outcome));
                while (kept.Count > size) kept.RemoveLast();
            }
        }

        public int Count { get { lock (kept) return kept.Count; } }
    }

    /// <summary>The kept rows: for the last few engine keys, each charge's.</summary>
    static class Rows
    {
        const int Loads = 4, ChargesPerLoad = 512;
        static readonly LinkedList<(Key Key, Dictionary<string, ChronoVsSimRow[]> Charges)> Kept = new();
        static readonly object Gate = new();

        public static bool TryGet(Key key, string charge, out ChronoVsSimRow[] rows)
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

        public static void Put(Key key, string charge, ChronoVsSimRow[] rows)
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
