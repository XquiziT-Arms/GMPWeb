// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Windows.Input;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>A results diagram's pixel size on the page and its View ▸ Diagram text factor.</summary>
public sealed record ChartSize(int W, int H, double Text)
{
    /// <summary>The load screen's chart until the page says its size (the narrow layout's 640 wide box).</summary>
    public static readonly ChartSize Default = new(640, 330, 1);
    /// <summary>A tool dialog's chart row (the powder search's results diagram), as app.js draws it.</summary>
    public static readonly ChartSize Dialog = new(600, 330, 1);

    /// <summary>A size the page asked for, clamped like the other pictures (the text factor like GMP's ViewSizes).</summary>
    public static ChartSize Of(double? w, double? h, double? text) =>
        new((int)Math.Round(Math.Clamp(w ?? Default.W, 120, 4000)), (int)Math.Round(Math.Clamp(h ?? Default.H, 80, 4000)),
            ViewSizes.ClampText(text is > 0 ? text.Value : 1));
}

/// <summary>What the page draws for one load: GMP's three input grids, its results and its chart, as plain data.
/// Call under the session's gate.</summary>
public static class StateJson
{
    /// <param name="pending">The wait for the results timed out: the results shown are older than the inputs,
    /// and the page asks again.</param>
    public static object Of(LoadSession s, bool pending = false)
    {
        var vm = s.Vm;
        var notices = s.Dialogs.TakeNotices();
        return new
        {
            id = s.Id,
            pending,
            header = vm.Header,
            changed = vm.Changed,
            loadsFile = s.LoadsFile is { } f ? s.LoadsName(f) : null,
            // Load Data ▸ Show caliber datasheet; off in the browser, whose fetch can't read the datasheets' sites (CORS)
            datasheet = !OperatingSystem.IsBrowser() && Grt.App.Services.DatasheetViewer.Has(s.Document.GetVar("caliberfile", "cippdf")),
            canUndo = s.Document.CanUndo,
            canRedo = s.Document.CanRedo,
            units = UnitsName(vm.Units),
            unitsTip = vm.UnitsTip,   // the toolbar units button's tip: "Units: Metric (click to change)"
            bnp1 = vm.Bnp1Mode,
            kolbeList = s.TakeKolbeList() ? true : (bool?)null,   // The page opens the Kolbe powders list (js/extras.js)
            verifyNote = s.TakeVerifyNote(),   // The "user verified" note of an opened or new load, once (app.js tellVerify)
            // The load's own model while "Model applies to: This tab only" is on (the Model panel and
            // button show the selected tab's), null otherwise; the tab's "Kolbe" tag (DocumentViewModel.ModelTag)
            model = s.Workspace.ModelOf(s.Document) is { } own
                ? new { bnp1 = own.Model == Grt.Engine.InteriorModel.Bnp1, compareGrt = own.CompareGrt, bnp1HeatLoss = own.Bnp1HeatLoss, bnp1Covolume = own.Bnp1Covolume }
                : null,
            modelTag = vm.ModelTag,
            measureNote = vm.MeasureNote,   // GMP's info line with no help shown: the inputs still to measure
            grids = new
            {
                left = Rows("left", vm.LeftRows, vm.KolbeListCommand),
                projectile = Rows("projectile", vm.ProjectileShownRows, vm.KolbeListCommand),   // Without Initial pressure / Bullet resistance while BNP1 runs alone
                propellant = Rows("propellant", vm.PropellantShownRows, vm.KolbeListCommand),   // GMP's shown lists: the BNP1 rows after Ba / the powder's 🔍 while BNP1 mode is on
                compact = Rows("compact", vm.CompactShownRows, vm.KolbeListCommand),   // GMP's compact list: a panel of its own (View ▸ Show property fields ▸ Compact)
            },
            results = new
            {
                computing = vm.IsComputing,
                stale = vm.ResultsStale,
                error = vm.Error,
                model = vm.ModelLabel,
                title = vm.ResultTitle,
                projectile = vm.ResultProjectile,
                line1 = vm.ResultLine1.Select(Part),
                line2 = vm.ResultLine2.Select(Part),
                heading = vm.SummaryHeading.Select(l => new
                {
                    rule = l.Rule,
                    spans = l.Spans.Select(sp => new { text = sp.Text, size = sp.Size, bold = sp.Bold, italic = sp.Italic, underline = sp.Underline, highlight = sp.Highlight }),
                }),
                // GMP's big line above the lists: peak pressure and muzzle velocity of the shown run
                // (GMP 1.1.77: each with its ruler, unit as in summary below)
                headline = vm.Headline.Select(r => new { label = r.Label, value = r.Value, kind = r.Kind.ToString(), unit = r.Unit?.ToString() }),
                // GMP 1.1.77: an exported picture shows the big line too when the lists leave its values out (the default lists do)
                headlineInPicture = vm.HeadlineInPicture,
                // unit: the result quantity a click on the value or its ruler cycles (GMP's SummaryList ChangeUnit)
                summary = vm.Summary.Select(r => new { label = r.Label, value = r.Value, kind = r.Kind.ToString(), column = r.Column, unit = r.Unit?.ToString() }),
                messages = vm.Messages,
                // the warning block's icon: the hazard diamond over the maximum, the orange triangle near it, else a plain warning
                pressureLevel = vm.PressureLevel.ToString(),
                // the trace strip: the overlaid file's name and its Avg / All / 1..n picker
                trace = vm.Trace is { } tf ? new { name = tf.Name, choices = vm.TraceChoices, focus = vm.TraceFocus } : null,
                hasAnyTrace = vm.HasAnyTrace,
                traceHermite = vm.TraceHermite,
                traceCalibrate = vm.TraceCalibrate,
                ladder = vm.LadderRows.Select(r => new
                {
                    step = r.Step, charge = r.Charge, loadRatio = r.LoadRatio, maxPressure = r.MaxPressure,
                    muzzleVelocity = r.MuzzleVelocity, muzzleEnergy = r.MuzzleEnergy, burnt = r.Burnt,
                    caution = r.Caution, hazard = r.Hazard, isLoad = r.IsLoad, run = r.Run,
                    selected = vm.SelectedLadderRow?.Run == r.Run, tip = r.Tip,
                }),
                ladderDescending = vm.LadderDescending,
            },
            chart = Chart(vm, s.ChartSize),
            tabs = Features.Drawing.Tabs(s),
            notices,
        };
    }

    static object Part(ResultPart p) => new { label = p.Label, value = p.Value, tail = p.Tail };

    /// <summary>GMP's ChartView data as the page's chart JSON (app.js chart): the load screen's diagram and the chart rows
    /// of the tool dialogs (the powder search's results diagram) draw from the same shape. <paramref name="size"/> is the
    /// diagram's pixel size and text factor on the page: the layout is GMP's ResultsChartLayout there,
    /// with the frame ScottPlot's render gives it (data area, ticks), so the page paints what ChartPainter draws.</summary>
    // the JSON is kept while the chart is the same: ChartPainter.Measure's render is ~300 ms in the browser (perf-lag)
    public static object Chart(IChartSource vm, ChartSize size) => ChartCache.Of(vm, size, l => Chart(vm, l));

    internal static object Chart(IChartSource vm, Grt.App.Views.ResultsChartLayout l)
    {
        var curves = vm.Curves;
        // the samples each curve sends (ChartThinning: what the drawn lines and the readout need, not all ~2000)
        var keep = new int[curves.Count][];
        for (int i = 0; i < curves.Count; i++)
            keep[i] = ChartThinning.Keep(l, i, curves[i], i == l.EnergySquaresCurve ? l.EnergySquares : null);
        return new
        {
            axis = vm.Axis.ToString(),
            xLabel = vm.XLabel,
            pressureLabel = vm.PressureLabel,
            velocityLabel = vm.VelocityLabel,
            energyLabel = vm.EnergyLabel,
            // The curves are most of a state (2 × 2000 points × 6 arrays was 440 kB of 500): each value is sent with
            // 7 significant digits, more where the readout's last digit could tip (see Compact), and x is left out when
            // it is the time or travel array itself (xFrom names which; the page takes that one)
            curves = curves.Select((c, i) => new
            {
                label = c.Label, isMain = c.IsMain, isCompare = c.IsCompare,
                x = ReferenceEquals(c.X, c.Time) || ReferenceEquals(c.X, c.Travel) ? null : Compact(Pick(c.X, keep[i]), 3),
                xFrom = ReferenceEquals(c.X, c.Time) ? "t" : ReferenceEquals(c.X, c.Travel) ? "s" : null,
                p = Compact(Pick(c.Pressure, keep[i]), 0), v = Compact(Pick(c.Velocity, keep[i]), 1), e = Compact(Pick(c.Energy, keep[i]), 0),
                t = Compact(Pick(c.Time, keep[i]), 3), s = Compact(Pick(c.Travel, keep[i]), 2),
            }).ToList(),
            // the pointer readout's unit symbols (ChartSeries.ReadoutAt: v, p, e, t, x)
            units = new { v = vm.Units.Result(Quantity.Velocity).Symbol, p = vm.Units.Result(Quantity.Pressure).Symbol, e = vm.Units.Result(Quantity.Energy).Symbol, x = vm.Units.Result(Quantity.Length).Symbol },
            // kind (GMP 1.1.61): z1, z2 and 95 % have their own line colours (ChartPainter.Palette.MarkerColor), the rest none
            markers = vm.Markers.Select(m => new { label = m.Label, x = m.X, value = m.Value, kind = MarkKind(m.Kind) }).ToList(),
            bands = vm.Bands.Select(b => new { label = b.Label, p = b.Pressure }).ToList(),
            layout = Layout(l, l.EnergySquaresCurve >= 0 && l.EnergySquaresCurve < keep.Length ? keep[l.EnergySquaresCurve] : null),
        };
    }

    /// <summary>A marker's colour name for the page's CSS variable (--mark-z1, --mark-z2, --mark-95), null for the gray ones.</summary>
    static string? MarkKind(Grt.App.ViewModels.ChartMarkerKind k) => k switch
    {
        Grt.App.ViewModels.ChartMarkerKind.Z1 => "z1",
        Grt.App.ViewModels.ChartMarkerKind.Z2 => "z2",
        Grt.App.ViewModels.ChartMarkerKind.Burned95 => "95",
        _ => null,
    };

    /// <summary>The kept samples of one of a curve's arrays (all of an array of another length, such as no energy).</summary>
    static double[] Pick(double[] a, int[] keep) => a.Length == 0 || keep.Length == a.Length ? a : [.. keep.Select(j => j < a.Length ? a[j] : double.NaN)];

    /// <summary>ResultsChartLayout as the page paints it: the lines in drawing order (a curve's by its index and quantity,
    /// the curves' arrays sent once above; a trace's thinned points with it), the energy squares, the band and marker label
    /// places, the axes' ranges and ScottPlot's frame; null fields are left out of the JSON.</summary>
    static string AreaVar(Grt.App.Views.ResultsChartRole r) => r switch
    {
        Grt.App.Views.ResultsChartRole.AreaPmax => "area-pmax",
        Grt.App.Views.ResultsChartRole.AreaPmax15 => "area-pmax15",
        _ => "area-pmax25",
    };

    static object Layout(Grt.App.Views.ResultsChartLayout l, int[]? squaresKeep)
    {
        static double[]? R(Grt.App.Views.ResultsChartRange? r) => r is { } v ? [v.Min, v.Max] : null;
        static object[] T(IReadOnlyList<Grt.App.Views.ResultsChartTick> ticks) => [.. ticks.Select(t => new object[] { t.Value, t.Label })];
        var f = l.Frame;
        return new
        {
            w = l.Width, h = l.Height, text = l.TextScale,
            lines = l.Lines.Select(k => new
            {
                q = k.Quantity, i = k.Curve, a = k.Alpha, w = k.Width,
                d = k.Dashed ? true : (bool?)null, s = k.Smooth ? true : (bool?)null, c = k.Hex, legend = k.Legend,
                x = k.Quantity == "trace" ? Compact(k.X, 3) : null, y = k.Quantity == "trace" ? Compact(k.Y, 0) : null,
            }).ToList(),
            squares = ChartThinning.Renumber(l.EnergySquares, squaresKeep), squaresCurve = l.EnergySquaresCurve,
            bands = l.Bands.Select(b => new { a = b.Alpha, d = b.Dashed, below = b.Below }).ToList(),
            // the pressure zones under the Pmax lines (ChartPainter's area fill): from, to (null = the plot's top) and the
            // preset color's CSS variable
            areas = l.Areas.Select(a => new { from = a.From, to = a.To, c = AreaVar(a.Role) }).ToList(),
            rows = l.Markers.Select(m => m.Row).ToList(),
            top = l.TopMargin, legend = l.ShowLegend, note = l.Note,
            x = R(l.X), p = R(l.Pressure), v = R(l.Velocity), e = R(l.Energy),
            frame = f == null ? null : new
            {
                l = f.Left, t = f.Top, r = f.Right, b = f.Bottom,
                xt = T(f.XTicks), pt = T(f.PressureTicks), vt = T(f.VelocityTicks), et = T(f.EnergyTicks),
                lw = f.LeftWidth, rw = f.RightWidth, ew = f.EnergyWidth, bh = f.BottomHeight,
                tick = f.TickFont, axis = f.AxisFont, mark = f.MarkerFont,
            },
        };
    }

    const int Digits = 7;
    static readonly double[] Pow10 = [.. Enumerable.Range(0, 23).Select(i => Math.Pow(10, i))];   // exact up to 1e22

    /// <summary>The chart's values for the page, each rounded to <see cref="Digits"/> significant digits (the
    /// drawn paths are the same to a tenth of a pixel). The pointer readout shows a value with
    /// <paramref name="shown"/> decimals (ChartSeries.ReadoutAt's masks: v 0.0, p 0, e 0, t 0.###, x 0.##); a value
    /// so near the middle between two shown numbers that the rounding could move it across keeps more digits, so the
    /// readout's text stays GMP's.</summary>
    public static double[] Compact(double[] values, int shown)
    {
        var a = new double[values.Length];
        for (int i = 0; i < a.Length; i++) a[i] = Compact(values[i], shown);
        return a;
    }

    static double Compact(double v, int shown)
    {
        for (int digits = Digits; digits <= Digits + 4; digits += 2)
            if (Round(v, digits, shown) is { } r) return r;
        return v;
    }

    /// <summary><paramref name="v"/> to <paramref name="digits"/> significant digits, or null when that could change
    /// its text with <paramref name="shown"/> decimals.</summary>
    static double? Round(double v, int digits, int shown)
    {
        if (!double.IsFinite(v) || v == 0) return v;
        var a = Math.Abs(v);
        int d = digits - 1 - (int)Math.Floor(Math.Log10(a));
        if (d >= Pow10.Length || -d >= Pow10.Length) return v;   // far outside any chart's values
        double r = d >= 0 ? Math.Round(a * Pow10[d], MidpointRounding.AwayFromZero) / Pow10[d]
                          : Math.Round(a / Pow10[-d], MidpointRounding.AwayFromZero) * Pow10[-d];
        double step = d >= 0 ? 1 / Pow10[d] : Pow10[-d], q = a * Pow10[shown];
        // the distance to the nearest half of the shown last digit, against what the rounding can move (twice, to spare)
        if (Math.Abs(q - Math.Floor(q) - 0.5) / Pow10[shown] <= 2 * step) return null;
        return Math.CopySign(r, v);
    }

    public static string UnitsName(UnitSet u) =>
        u.Is(UnitSet.Metric) ? "metric" : u.Is(UnitSet.Imperial) ? "imperial" : u.Is(UnitSet.Default) ? "default" : "custom";

    /// <summary>A grid's rows; a field's folded rows follow it when the grid doesn't list them itself.</summary>
    static List<object> Rows(string grid, IReadOnlyList<object> rows, ICommand kolbeList)
    {
        var listed = rows.OfType<FieldViewModel>().ToHashSet();
        var list = new List<object>();
        for (int i = 0; i < rows.Count; i++)
        {
            switch (rows[i])
            {
                case SectionRow r:
                    list.Add(new { type = "section", title = r.Title });
                    break;
                case SearchRow r:
                    // With Kolbe's model the propellant row's click opens the Kolbe powders list (its Pick is the document's
                    // KolbeListCommand), its parentheses name the value the load uses; the page opens the list instead of the picker
                    list.Add(new { type = "search", group = r.Group.Def.Section, table = r.Group.Def.DbTable, text = r.Text, reason = r.Reason, kolbe = ReferenceEquals(r.Pick, kolbeList) ? true : (bool?)null });
                    break;
                case InfoRow r:
                    list.Add(new { type = "info", id = $"{grid}/{i}", label = r.Label, text = r.Text, unit = r.Unit, info = r.Info, ruler = r.HasRuler, span = r.UnitInText, tool = r.HasAssist || r.HasEdit ? "leakage" : null, warn = r.IsWarn ? true : (bool?)null });   // the only info row with a button is the gas-leakage row
                    break;
                case Bnp1PowderViewModel b when b.IsVisible:   // GMP's two BNP1 rows: the base choice and the Ba box with its source note
                    list.Add(new { type = "bnp1", name = "base", label = b.BaseLabel, choices = b.BaseChoices, choice = b.BaseIndex, tip = b.BaseProblem });
                    list.Add(new { type = "bnp1", name = "ba", label = b.BaLabel, text = b.BaText, tip = b.Tip, invalid = b.IsInvalid, note = b.SourceNote });
                    // The read-only "Kolbe γ / n" row = the gas values Kolbe's model runs with, its tip GMP's GasTip
                    list.Add(new { type = "bnp1", name = "gas", label = b.GasLabel, text = b.GasText, tip = b.GasTip });
                    // The force Kolbe's model runs with and the Qex that goes with it (read-only, kJ/kg; their tips: the other base's value)
                    list.Add(new { type = "bnp1", name = "force", label = b.ForceLabel, text = b.ForceText, tip = b.ForceTip, unit = "kJ/kg" });
                    list.Add(new { type = "bnp1", name = "qex", label = b.QexLabel, text = b.QexText, tip = b.QexTip, unit = "kJ/kg" });
                    if (b.HasDiffers)   // The load keeps its own Ba and your powders hold another one: the note and its "Use …" button
                        list.Add(new { type = "bnp1", name = "differs", text = b.DiffersNote, button = b.UseStoreText });
                    // A User line calibrated with another heat loss or covolume than GMP is set to now
                    if (b.HasSettingsNote) list.Add(new { type = "bnp1", name = "settings", text = b.SettingsNote });
                    break;
                case FieldViewModel f:
                    list.Add(Field(f));
                    foreach (var c in f.Children)
                        if (!listed.Contains(c)) list.Add(Field(c));
                    break;
            }
        }
        return list;
    }

    public static string Key(FieldViewModel f) => $"{f.Def.Section}.{f.Def.Name}";

    static object Field(FieldViewModel f) => new
    {
        type = "field",
        key = Key(f),
        label = f.Label,
        kind = f.Def.Kind.ToString(),
        text = f.Text,
        unit = f.UnitText,
        ruler = f.HasRuler,
        choices = f.Choices,
        choice = f.Choices != null ? f.ChoiceIndex : (int?)null,
        isChecked = f.IsFlag ? f.IsChecked : (bool?)null,
        locked = f.IsLocked,
        canUnlock = f.IsLocked && f.Unlock != null,
        unlockTip = f.IsLocked && f.Unlock != null ? f.UnlockTip : null,   // GMP's Unlock button tip
        // The Unlock of a grayed jump (a case that isn't straight-walled) asks GMP's question first
        unlockAsk = f.IsMuted && f.IsLocked && f.Unlock != null
            ? new { text = Grt.App.Strings.Plain("Field_Gjump_AnyCase_Ask"), yes = Grt.App.Strings.Plain("Field_Gjump_AnyCase_Yes") } : null,
        muted = f.IsMuted,
        flagged = f.IsFlagged,
        tip = f.Tip,
        placeholder = f.Placeholder,
        tone = f.Def.Tone.ToString(),
        warn = f.Warning != null ? true : (bool?)null,   // GMP 1.1.73: a red label with its reason as the tip (a running jump)
        child = f.IsChild,
        shown = f.IsShown,
        hasChildren = f.HasChildren,
        expanded = f.IsExpanded,
        info = f.Info,
        measure = f.CanMeasure ? f.MeasureState.ToString() : null,   // GMP's red / orange / green with the ✓
        assist = f.HasAssist,          // GMP's ★: an assistant dialog (Features/Assistants.cs opens it by key)
        infoWindow = f.HasInfoWindow,  // GMP's ⓘ: an info window
        edit = f.HasEdit,              // GMP's ✎: an editor (the UBCS code)
        canStandard = f.CanUseStandard,   // GMP's small "Default" button before the unit: back to the standard value (tcc / tch)
        standIn = f.StandIn,           // A word in place of the value ("Custom" ladder steps), a button opening the ★
    };

    /// <summary>Every field of the three grids by <see cref="Key"/>, folded rows included.</summary>
    public static Dictionary<string, FieldViewModel> Fields(DocumentViewModel vm)
    {
        var map = new Dictionary<string, FieldViewModel>();
        void Add(FieldViewModel f)
        {
            map.TryAdd(Key(f), f);
            foreach (var c in f.Children) Add(c);
        }
        foreach (var f in vm.LeftRows.Concat(vm.ProjectileRows).Concat(vm.PropellantRows).OfType<FieldViewModel>()) Add(f);
        return map;
    }

    /// <summary>The info row a page id ("left/12") names, or null.</summary>
    public static InfoRow? Info(DocumentViewModel vm, string id)
    {
        var parts = id.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var i)) return null;
        IReadOnlyList<object>? rows = parts[0] switch
        {
            "left" => vm.LeftRows, "projectile" => vm.ProjectileShownRows, "propellant" => vm.PropellantShownRows, "compact" => vm.CompactShownRows, _ => null,
        };
        return rows != null && i >= 0 && i < rows.Count ? rows[i] as InfoRow : null;
    }
}
