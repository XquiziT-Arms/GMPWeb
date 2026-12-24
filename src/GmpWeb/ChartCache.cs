// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Runtime.InteropServices;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core;

namespace GmpWeb;

/// <summary>The results diagram's JSON (StateJson.Chart) kept for the chart it was made from (perf-lag).
/// Its layout is ChartPainter.Measure's, a ScottPlot render for the frame (~300 ms in the browser), and every state
/// carries the chart, while most changes (a Measurement tab closed or added, a chrono value, Undo of one, a tab selected)
/// give the same curves again: those reuse the JSON instead of measuring and thinning it anew. The key is everything
/// Measure reads (ResultsChartLayout.Of and ChartPainter.Draw: the curves' arrays and flags, markers, bands, traces, note,
/// axis, labels, pixel size, text factor) and what StateJson.Chart adds (the readout's unit symbols, which array x is),
/// copied, the numbers compared bit for bit, so a hit is the JSON a new StateJson.Chart would give.</summary>
static class ChartCache
{
    const int Size = 6;   // a few open loads and the tool dialogs' charts (a 10-step ladder's key is about 1 MB)
    static readonly LinkedList<(Key Key, object Json)> Kept = new();
    static readonly object Gate = new();

    /// <summary>The chart's JSON: kept, or <paramref name="build"/>'s from Measure's layout.</summary>
    public static object Of(IChartSource vm, ChartSize size, Func<ResultsChartLayout, object> build)
    {
        var key = new Key(vm, size);
        lock (Gate)
            for (var n = Kept.First; n != null; n = n.Next)
                if (n.Value.Key.SameAs(key))
                {
                    Kept.Remove(n);
                    Kept.AddFirst(n);
                    return n.Value.Json;
                }
        var l = ChartPainter.Measure(vm, size.W, size.H, size.Text) ?? ResultsChartLayout.Of(vm, size.W, size.H, size.Text);
        var json = build(l);
        lock (Gate)
        {
            Kept.AddFirst((key, json));
            while (Kept.Count > Size) Kept.RemoveLast();
        }
        return json;
    }

    sealed class Key
    {
        readonly ChartSize _size;
        readonly string _text;   // axis, labels, note and unit symbols, joined with a separator no label holds
        readonly (string Label, bool IsMain, bool IsCompare, bool XIsTime, bool XIsTravel, double[][] Arrays)[] _curves;
        readonly Grt.App.ViewModels.ChartMarker[] _markers;
        readonly Grt.App.ViewModels.ChartBand[] _bands;
        readonly (double[] X, double[] Pressure, bool Focused, string? Color, bool Smooth)[] _traces;

        public Key(IChartSource s, ChartSize size)
        {
            _size = size;
            _text = string.Join("\u0001", s.Axis.ToString(), s.XLabel, s.PressureLabel, s.VelocityLabel, s.EnergyLabel, s.ChartNote ?? "\u0002",
                s.Units.Result(Quantity.Velocity).Symbol, s.Units.Result(Quantity.Pressure).Symbol, s.Units.Result(Quantity.Energy).Symbol,
                s.Units.Result(Quantity.Length).Symbol);
            _curves = [.. s.Curves.Select(c => (c.Label, c.IsMain, c.IsCompare, ReferenceEquals(c.X, c.Time), ReferenceEquals(c.X, c.Travel),
                new[] { Copy(c.X), Copy(c.Pressure), Copy(c.Velocity), Copy(c.Energy), Copy(c.Time), Copy(c.Travel) }))];
            _markers = [.. s.Markers];   // records of strings and numbers (immutable)
            _bands = [.. s.Bands];
            _traces = [.. s.Traces.Select(t => (Copy(t.X), Copy(t.Pressure), t.Focused, t.Color, t.Smooth))];
        }

        static double[] Copy(double[] a) => a.Length == 0 ? [] : (double[])a.Clone();

        static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

        static bool Same(double[] a, double[] b) =>
            a.Length == b.Length && MemoryMarshal.Cast<double, long>(a.AsSpan()).SequenceEqual(MemoryMarshal.Cast<double, long>(b.AsSpan()));

        public bool SameAs(Key o)
        {
            if (_size != o._size || _text != o._text || _curves.Length != o._curves.Length || _markers.Length != o._markers.Length
                || _bands.Length != o._bands.Length || _traces.Length != o._traces.Length) return false;
            for (int i = 0; i < _markers.Length; i++)
            {
                var (a, b) = (_markers[i], o._markers[i]);
                if (a.Label != b.Label || a.Value != b.Value || !Same(a.X, b.X)) return false;
            }
            for (int i = 0; i < _bands.Length; i++)
                if (_bands[i].Label != o._bands[i].Label || !Same(_bands[i].Pressure, o._bands[i].Pressure)) return false;
            for (int i = 0; i < _curves.Length; i++)
            {
                var (a, b) = (_curves[i], o._curves[i]);
                if (a.Label != b.Label || a.IsMain != b.IsMain || a.IsCompare != b.IsCompare || a.XIsTime != b.XIsTime
                    || a.XIsTravel != b.XIsTravel) return false;
                for (int k = 0; k < a.Arrays.Length; k++) if (!Same(a.Arrays[k], b.Arrays[k])) return false;
            }
            for (int i = 0; i < _traces.Length; i++)
            {
                var (a, b) = (_traces[i], o._traces[i]);
                if (a.Focused != b.Focused || a.Color != b.Color || a.Smooth != b.Smooth || !Same(a.X, b.X) || !Same(a.Pressure, b.Pressure)) return false;
            }
            return true;
        }
    }
}
