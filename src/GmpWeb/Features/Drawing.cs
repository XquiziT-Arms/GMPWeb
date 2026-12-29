// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Core.Import;

namespace GmpWeb.Features;

/// <summary>GMP's cartridge drawing pane and its appendix tabs (notes, measurements, pictures, shot groups) for the
/// browser. The drawing is laid out by GMP (CartridgeDrawing / ChamberPanel / ChamberDrawing) and painted here as SVG
/// in GMP's preset colours; the appendix tabs go through the same view models as GMP's tab pages.</summary>
public static class Drawing
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        api.MapGet("/drawing/colours", () => new { light = Colours(st.Colours("light")), dark = Colours(st.Colours("dark")) });

        // GMP's row menu as it opens (MeasurementTabView.OnMenuOpening = MenuFor at that moment): a Paste enabled by a Cut in
        // another load shows so without a redraw of this one; row = the row's index, none = empty space (MenuFor(null))
        api.MapGet("/s/{id}/tabs/{tab}/menu", (string id, long tab, int? row) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                if (s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) is not MeasurementTabViewModel m) return Api.Bad("Not a measurement tab.");
                var r = row is { } i && i >= 0 && i < m.Rows.Count ? m.Rows[i] : null;
                return Results.Json(Menu(m.MenuFor(r), m));
            }
        });

        // the drawing laid out for the page's size: kind cartridge | chamber (the pane) | chamberlarge (the zoom window)
        // View ▸ Dimensioning / Values table / 3D-effect / Glow (effect3d, glow); export = the export icon left of the
        // zoom icon; theme light | dark picks the preset the 3D marks are shaded from (the flat parts use CSS variables)
        api.MapGet("/s/{id}/drawing", (string id, string? kind, double? w, double? h, bool? dims, bool? table, bool? title, bool? zoom,
            bool? effect3d, bool? glow, bool? export, string? theme, double? text, string? have) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            double width = Math.Clamp(w ?? 360, 40, 4000), height = Math.Clamp(h ?? 300, 40, 4000);
            var textScale = ViewSizes.ClampText(text ?? 1);   // View ▸ Size of text and toolbar.., the diagram text
            (double Width, double Height) Measure(string t, double size) => Drawing.Measure(t, size * textScale);
            lock (s.Gate)
            {
                var doc = s.Document;
                string? Var(string n) => doc.GetVar("caliberfile", n);
                var units = s.Vm.Units;
                var opts = new DrawingOptions(dims ?? true, table ?? true, zoom ?? false, title ?? true, units,
                    Effect3D: effect3d ?? false, Glow: glow ?? false, ExportIcon: export ?? false);
                DrawingKind k = kind switch { "chamber" => DrawingKind.ChamberPanel, "chamberlarge" => DrawingKind.Chamber, _ => DrawingKind.Cartridge };
                var p = k switch
                {
                    DrawingKind.Chamber => ChamberDrawing.Layout(Var, width, height, opts with { ValuesTable = false, ZoomIcon = false, ExportIcon = false }, Measure),
                    DrawingKind.ChamberPanel => ChamberPanel.Layout(Var, width, height, opts, Measure),
                    _ => CartridgeDrawing.Layout(Var, width, height, opts, Measure),
                };
                var standard = Grt.App.Views.CartridgeDrawingView.TitleLine2(k, p.Standard, units);
                bool chamber = k != DrawingKind.Cartridge, noChamber = chamber && !p.NoCaliber && p.Geometry is null;
                // GMP paints the 3D/Glow picture only for the cartridge (CartridgeDrawingView.Render)
                var effects = opts.Effect3D && !chamber && !p.NoCaliber ? Effects(p, opts.Glow, width, st.Colours(theme)) : [];
                var svg = Svg(p, width, height, standard, chamber, effects, textScale);
                // the pane asks again after every change of the load; a picture it has (have = its tag) is not sent again
                var tag = Tag(svg);
                if (have == tag) return Results.Json(new { same = true, tag });
                return Results.Json(new
                {
                    svg,
                    tag,
                    name = p.Name,
                    noCaliber = p.NoCaliber,
                    noChamber,
                    columns = p.Dimensions.Select(d => d.Column).Where(c => c.Length > 0).Distinct(),
                });
            }
        });

        static string Tag(string svg) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(svg)), 0, 12);

        // GMP's large drawing window (CartridgeDrawingWindow / CartridgeDrawingView.RenderSheet): GRT's CAD sheet of the
        // cartridge or chamber laid out at the view's size × zoom (up to DrawingZoom.MaxPixels), so frame, title block,
        // drawing and tables zoom together; the page shifts it by the scroll and paints GRT's navigator. The 3D / Glow
        // marks follow the View menu like GMP's bindings; the title is GMP's with the caliber's cipname; text = the Diagram
        // factor of View ▸ Size of text and toolbar.. (GMP measures and paints the sheet's texts at PresetBrushes.TextScale).
        api.MapGet("/s/{id}/drawing/sheet", (string id, string? kind, double? w, double? h, bool? effect3d, bool? glow, string? theme, double? text) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            double max = Grt.App.Views.DrawingZoom.MaxPixels;
            double width = Math.Clamp(w ?? 600, 40, max), height = Math.Clamp(h ?? 800, 40, max);
            var textScale = ViewSizes.ClampText(text ?? 1);   // View ▸ Size of text and toolbar.., the diagram text (GMP's MeasureScaled)
            (double Width, double Height) Measure(string t, double size) => Drawing.Measure(t, size * textScale);
            lock (s.Gate)
            {
                var doc = s.Document;
                string? Var(string n) => doc.GetVar("caliberfile", n);
                bool chamber = kind == "chamber";
                var sheet = CadSheet.Layout(Var, chamber ? DrawingKind.Chamber : DrawingKind.Cartridge, width, height, s.Vm.Units, CadWord, Measure);
                var effects = effect3d == true && !chamber && sheet.Drawing.Parts.Count > 0
                    ? Effects(sheet.Drawing, glow ?? false, sheet.Area.W / sheet.A12, st.Colours(theme)) : null;
                return Results.Json(new
                {
                    svg = Sheet(sheet, width, height, 1, null, false, effects, null, null, textScale),
                    title = Strings.Format(chamber ? "Drawing_ChamberWindowTitle" : "Drawing_WindowTitle", Var("cipname") ?? ""),
                    noCaliber = sheet.NoCaliber,
                    noChamber = sheet.NoChamber,
                });
            }
        });

        api.MapPost("/s/{id}/tab", async (string id, TabRequest r) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            IResult? refused;
            Task<IResult?>? pending = null;
            lock (s.Gate) refused = Tab(s, r, out pending);
            if (pending != null) refused ??= await pending;
            return refused ?? await Api.Show(s);
        });
    }

    public sealed record TabRequest(string Action, long? Tab, string? Kind, string? Text, int? Row, string? Field, int? Item, bool? On, string? Column, long? To = null);

    /// <summary>One appendix action under the gate; a command that runs on (a dialog answered here) is handed back.</summary>
    static IResult? Tab(LoadSession s, TabRequest r, out Task<IResult?>? pending)
    {
        pending = null;
        var vm = s.Vm;
        var tab = r.Tab is { } id ? vm.AppendixTabs.FirstOrDefault(t => t.Id == id) : null;
        switch (r.Action)
        {
            case "select":
                vm.SelectedTab = tab == null ? 0 : vm.AppendixTabs.IndexOf(tab) + 1;
                return null;
            case "move":   // a tab dragged along the strip takes the place of tab To (GMP's TabSlideDrag → MoveAppendixTab, one undo step)
                if (tab == null || vm.AppendixTabs.FirstOrDefault(t => t.Id == r.To) is not { } taken) return Api.Bad("Unknown tab.");
                vm.MoveAppendixTab(tab, taken);
                vm.SelectedTab = vm.AppendixTabs.IndexOf(tab) + 1;   // GMP's press selected the tab before the drag
                return null;
            case "add":
                ICommand? add = r.Kind switch
                {
                    "note" => vm.AddNoteTabCommand, "report" => vm.AddReportTabCommand, "pictures" => vm.AddPicturesTabCommand,
                    "shotgroup" => vm.AddShotGroupTabCommand, "measurement" => vm.AddMeasurementTabCommand, _ => null,
                };
                if (add == null) return Api.Bad("Unknown tab kind.");
                add.Execute(null);
                return null;
            case "close":
                if (tab == null) return Api.Bad("No such tab.");
                s.Dialogs.Yes = true;   // the page asked "Close tab?" already
                pending = Done(Run(vm.CloseTabCommand, tab, s));
                return null;
            case "title":
                if (tab == null) return Api.Bad("No such tab.");
                tab.CommitTitle(r.Text ?? "");
                return null;
            case "report":
                if (tab == null) return Api.Bad("No such tab.");
                tab.ShowInReport = r.On ?? !tab.ShowInReport;
                return null;
            case "note":
                if (tab is not NoteTabViewModel n) return Api.Bad("Not a note tab.");
                n.CommitText(r.Text ?? "");
                return null;
        }
        if (tab is GalleryTabViewModel g) { var res = Gallery.Tab(s, g, r, out var run); pending = run == null ? null : Done(run); return res; }
        if (tab is ShotGroupTabViewModel sg) { var res = ShotGroupTab.Tab(s, sg, r, out var run); pending = run == null ? null : Done(run); return res; }
        if (tab is not MeasurementTabViewModel m) return Api.Bad("Not a measurement tab.");
        var row = r.Row is { } i && i >= 0 && i < m.Rows.Count ? m.Rows[i] : null;
        var field = Enum.TryParse<MeasurementField>(r.Field, true, out var f) ? f : MeasurementField.Value;
        switch (r.Action)
        {
            case "cell":
                if (row == null) return Api.Bad("No such row.");
                return m.Commit(row, field, r.Text ?? "") ? null : Api.Bad(Strings.Plain("Error_NotANumber"));
            case "toggle":
                m.ToggleCommand.Execute(row);
                return null;
            case "showshots":   // GMP's "Show shots" / "Show summary" of the row menu, behind the charge row's two chips
                m.ToggleShotsCommand.Execute(row);
                return null;
            case "showsummary":
                m.ToggleSummaryCommand.Execute(row);
                return null;
            case "content":   // GMP 1.1.62: the button left of a charge's name, Both → Shots only → Summary only → Both
                m.CycleContentCommand.Execute(row);
                return null;
            case "pick":   // Ctrl/Cmd+click = CellEditor's ToggleInSelection (On true); a plain click = SelectOnly
                if (row == null) { m.SelectOnly(null); return null; }
                // GMP 1.1.30: Shift+click (Kind "range") = SelectRange; without a line of its kind clicked before, a plain click
                // To: the line a plain click opened without telling the server (nothing was selected), GMP's anchor then
                if (r.Kind == "range")
                {
                    if (r.To is { } a && a >= 0 && a < m.Rows.Count && m.Rows[(int)a] is { } from && from.Kind == row.Kind && m.CanSelect(from))
                        m.SelectOnly(MeasurementTabViewModel.Key(from));
                    if (m.SelectRange(row)) return null;
                }
                if (r.On == true) m.ToggleInSelection(row);
                else m.SelectOnly(m.CanSelect(row) ? MeasurementTabViewModel.Key(row) : null);
                return null;
            case "ruler":
                if (row == null) return Api.Bad("No such row.");
                m.CycleUnit(row, field);
                return null;
            case "column":
                if (row == null || r.Column == null) return Api.Bad("No such row.");
                m.SetColumn(row, r.Column);
                return null;
            case "addcharge":
                m.AddChargeCommand.Execute(null);
                return null;
            case "toggleall":   // GMP 1.1.37: the one button next to "Show in report" (ToggleAllCommand: collapse all while any is open)
                m.ToggleAllCommand.Execute(null);
                return null;
            case "collapseall":   // GMP 1.1.37's CollapseAllCommand / ExpandAllCommand (1.1.30's two buttons, now behind the one)
                m.CollapseAllCommand.Execute(null);
                return null;
            case "expandall":
                m.ExpandAllCommand.Execute(null);
                return null;
            case "chartmode":   // the Chart sub-tab's mode buttons (v:p, v~p, v, p) and charge buttons: view state, as GMP's
                if (m.ModeButtons.FirstOrDefault(b => b.Value == r.Item) is not { } mode) return Api.Bad("No such mode.");
                m.SetModeCommand.Execute(mode);
                return null;
            case "chartfocus":
                if (m.ChargeButtons.FirstOrDefault(b => b.Value == r.Item) is not { } charge) return Api.Bad("No such charge.");
                m.FocusChargeCommand.Execute(charge);
                return null;
            case "addshot":
                m.AddShotCommand.Execute(row);
                return null;
            case "menu":
                var items = Flat(m.MenuFor(row));
                if (r.Item is not { } k || k < 0 || k >= items.Count || items[k].Command is not { } cmd) return Api.Bad("No such menu item.");
                if (r.On == true)
                {
                    s.Dialogs.Yes = true;   // GMP's question was asked by the page and answered yes
                    pending = Done(Run(cmd, items[k].Parameter, s));
                    return null;
                }
                // GMP asks before a charge goes (MeasurementTabViewModel's ConfirmAsync with Meas_DeleteCharge / Meas_Delete; a shot
                // goes without a question): the question is answered no here and handed to the page as a 409 with its yes word,
                // the page asks it like GMP's PromptWindow and sends the item again with on = true
                var outer = s.Dialogs.Confirm;
                (string Text, string Yes)? asked = null;
                s.Dialogs.Confirm = (text, yes) => { asked = (text, yes); return Task.FromResult(false); };
                Task run;
                try { run = Run(cmd, items[k].Parameter, s); }
                finally { s.Dialogs.Confirm = outer; }   // the question comes before GMP's first await: other questions go to the page again
                pending = Asked(run, () => asked);
                return null;
        }
        return Api.Bad("Unknown tab action.");
    }

    // a command's fault reaches the page as an error, not as a quiet redraw
    static async Task<IResult?> Done(Task run) { await run; return null; }

    static async Task<IResult?> Asked(Task run, Func<(string Text, string Yes)?> asked)
    {
        await run;
        return asked() is { } q ? Results.Conflict(new { error = q.Text, yes = q.Yes }) : null;
    }

    /// <summary>Runs a command and, when it is asynchronous, its remaining part outside the gate (GMP's commands post
    /// their view-model work back under it).</summary>
    internal static Task Run(ICommand cmd, object? parameter, LoadSession s)
    {
        // a Yes answers only the question the command asks before its first await, so it ends with the synchronous start
        try
        {
            if (cmd is IAsyncRelayCommand a) return a.ExecuteAsync(parameter);
            cmd.Execute(parameter);
            return Task.CompletedTask;
        }
        finally { s.Dialogs.Yes = false; }
    }

    static List<MeasurementMenuItem> Flat(IReadOnlyList<MeasurementMenuItem> items)
    {
        var list = new List<MeasurementMenuItem>();
        foreach (var i in items)
        {
            list.Add(i);
            if (i.Children != null) list.AddRange(Flat(i.Children));
        }
        return list;
    }

    // ---------- the appendix tabs' JSON (StateJson calls these under the gate) ----------

    public static object Tabs(LoadSession s)
    {
        var vm = s.Vm;
        return new
        {
        selected = vm.SelectedTab,
        list = vm.AppendixTabs.Select(t => new { id = t.Id, title = t.Title, shortTitle = t.ShortTitle, kind = Kind(t), showInReport = t.ShowInReport }),
        locked = vm.Document.Locked,
        tab = vm.SelectedTab > 0 && vm.SelectedTab <= vm.AppendixTabs.Count ? TabJson(s, vm.AppendixTabs[vm.SelectedTab - 1]) : null,
        };
    }

    static string Kind(AppendixTabViewModel t) => t switch
    {
        NoteTabViewModel => "note", MeasurementTabViewModel => "measurement", GalleryTabViewModel => "gallery",
        ShotGroupTabViewModel => "shotgroup", _ => "placeholder",
    };

    static object TabJson(LoadSession s, AppendixTabViewModel t) => t switch
    {
        ShotGroupTabViewModel sg => ShotGroupTab.Json(s, sg),
        NoteTabViewModel n => new { kind = "note", text = n.Text, canEdit = !s.Document.Locked },
        MeasurementTabViewModel m => new
        {
            kind = "measurement",
            canEdit = m.CanEdit,
            allCollapsed = m.AllCollapsed, toggleAllTip = m.ToggleAllTip,   // GMP 1.1.37's ToggleAllButton
            rows = m.Rows.Select((r, i) => Row(m, r, i)),
            menu = Menu(m.MenuFor(null), m),
            modes = m.ModeButtons.Select(b => new { value = b.Value, label = b.Label, selected = b.IsSelected }),
            charges = m.ChargeButtons.Select(b => new { value = b.Value, label = b.Label, selected = b.IsSelected }),
        },
        GalleryTabViewModel g => Gallery.Json(g, s.Document.Locked),
        PlaceholderTabViewModel p => new { kind = "placeholder", message = p.Message },
        _ => new { kind = "placeholder", message = "" },
    };

    static object Row(MeasurementTabViewModel m, MeasurementRow r, int i)
    {
        var fields = Enum.GetValues<MeasurementField>();
        return new
        {
            i,
            kind = r.Kind.ToString(),
            property = r.Property, value = r.Value, pressure = r.Pressure, note = r.Note,
            charge = r.ChargeIndex, shot = r.ShotIndex, expanded = r.IsExpanded, excluded = r.IsExcluded, massMissing = r.MassMissing,
            indented = r.IsIndented, odd = r.IsOdd, toggle = r.HasToggle, toggleTip = r.HasToggle ? r.ToggleTip : null, track = r.HasTrack, canAddShot = r.CanAddShot,
            menuItems = r.HasMenu ? r.MenuItems : null, menuValue = r.MenuValue,
            chips = Chips(m, r),
            // GMP 1.1.62's content button (CycleContent): what the charge shows; its tip says what a click shows next
            content = r.IsCharge ? r.Content.ToString() : null, contentTip = r.IsCharge ? r.ContentTip : null,
            diagram = r.Diagram is { } dg ? new { highlight = dg.Highlight, shots = dg.Tracks.Count, hasPoints = dg.Tracks.Any(t => t.Count > 0) } : null,
            editable = fields.Where(f => m.CanEditCell(r, f)).Select(f => f.ToString()),
            editText = fields.Where(f => m.CanEditCell(r, f)).ToDictionary(f => f.ToString(), f => MeasurementTabViewModel.EditText(r, f)),
            rulers = fields.Where(f => m.HasRuler(r, f)).Select(f => f.ToString()),
            noteButton = r.HasNoteButton && m.CanEditCell(r, MeasurementField.Note),   // GMP's "…" (EditNote): the page's editor sends the Note cell
            selectable = m.CanSelect(r), selected = m.IsInSelection(r),   // GMP's selected lines (several by Ctrl/Cmd+click)
            // true: the row has GMP's menu, which the page reads as it opens (GET …/menu, MenuFor at that moment). Not sent
            // here: MenuFor reads the whole appendix for its Import ▸ (~1.4 ms a row, 115 rows ~160 ms of each state, perf-lag)
            menu = r.IsHeader ? null : (bool?)true,
        };
    }

    // the menu's check marks without building the menu (MenuFor reads the whole appendix, perf-lag): GMP's view state
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_shots")]
    static extern ref readonly List<bool> ShownShots(MeasurementTabViewModel m);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_summary")]
    static extern ref readonly List<bool> ShownSummary(MeasurementTabViewModel m);

    /// <summary>The charge row's two chips, the row menu's "Show shots" and "Show summary" made visible (none on a
    /// collapsed charge, which shows neither); the tips are GMP's menu texts.</summary>
    static object? Chips(MeasurementTabViewModel m, MeasurementRow r)
    {
        if (r.Kind != MeasurementRowKind.Charge || !r.IsExpanded || r.ChargeIndex < 0 || r.ChargeIndex >= ShownShots(m).Count) return null;
        return new
        {
            shots = ShownShots(m)[r.ChargeIndex],
            summary = ShownSummary(m)[r.ChargeIndex],
            shotsTip = Strings.WithoutAccessKey(Strings.Format("Meas_ShowShots", r.Property)),
            summaryTip = Strings.WithoutAccessKey(Strings.Format("Meas_ShowSummary", r.Property)),
        };
    }

    /// <summary>GMP's menu as the page draws it; an item that opens one of GMP's windows names the web dialog (tool)
    /// standing in for it, and the page opens that instead of running the command.</summary>
    static List<object> Menu(IReadOnlyList<MeasurementMenuItem> items, MeasurementTabViewModel m)
    {
        var list = new List<object>();
        int k = 0;
        void Add(IReadOnlyList<MeasurementMenuItem> its, int depth)
        {
            var n = 0;
            foreach (var i in its)
            {
                var tool = ReferenceEquals(i.Command, m.ChronoVsSimCommand) ? "chrono-vs-sim" : null;
                // Import ▸ = the "+" menu's devices adding into this tab; Browse… is the page's picker
                // (device), a gallery file goes by its index in GMP's GalleryImportFiles(device) = its place in the submenu
                string? device = i.Parameter switch { ImportDevice d => d.ToString(), GalleryImport g => g.Device.ToString(), _ => null };
                int? gallery = i.Parameter is GalleryImport ? n : null;
                // a gallery file's name shows as it is (no access key), as MeasurementTabView.Item's TextBlock header
                var label = i.Parameter is GalleryImport ? i.Header : Strings.WithoutAccessKey(i.Header);
                list.Add(new { item = k++, label, enabled = i.IsEnabled && (i.Command != null || i.Children != null), isChecked = i.IsChecked, depth, tool,
                    sub = i.Children != null, device, gallery });
                if (i.Children != null) Add(i.Children, depth + 1);
                n++;
            }
        }
        Add(items, 0);
        return list;
    }

    // ---------- the SVG ----------

    static readonly string[] ColourKeys =
    [
        "bg", "border", "dimensions", "centerline", "highlight", "selected", "table_border", "table_bg", "text", "text_highlight",
        "text_label", "text_value", "chamber_line", "case", "projectile", "case_shot",
    ];

    static Dictionary<string, string> Colours(PresetColours p)
    {
        var d = ColourKeys.ToDictionary(k => k, k => p.Hex("color_drawing_" + k));
        d["pressure"] = p.Hex("color_diagram_pressure");
        d["energy"] = p.Hex("color_diagram_energy");
        return d;
    }

    /// <summary>The cartridge drawing as SVG at a given size (the report's caliber.drawing.png); caller holds the gate.</summary>
    internal static string CartridgeSvg(LoadSession s, double width, double height)
    {
        var doc = s.Document;
        var units = s.Vm.Units;
        var p = CartridgeDrawing.Layout(n => doc.GetVar("caliberfile", n), width, height,
            new DrawingOptions(true, true, false, true, units), Measure);
        return Svg(p, width, height, Grt.App.Views.CartridgeDrawingView.TitleLine2(DrawingKind.Cartridge, p.Standard, units), false);
    }

    static (double Width, double Height) Measure(string text, double size) => CartridgeDrawing.EstimateText(text, size);

    /// <summary>GMP's CartridgeDrawingView in the database windows (DbWindow's details): the cartridge or the chamber panel of a
    /// caliber document at the view's defaults (dimensioning and the values table, no icons, no 3D), every dimension clickable
    /// (data-col) and the one of <paramref name="selected"/> framed like GMP's SelectedColumn.</summary>
    internal static string DetailSvg(LoadDocument doc, DrawingKind kind, double width, double height, UnitSet units, string? selected, double textScale = 1)
    {
        string? Var(string n) => doc.GetVar("caliberfile", n);
        var opts = new DrawingOptions(true, true, false, true, units);
        var chamber = kind != DrawingKind.Cartridge;
        var measure = Scaled(textScale);   // GMP's control measures with MeasureScaled = the Diagram text factor
        var p = chamber ? ChamberPanel.Layout(Var, width, height, opts, measure) : CartridgeDrawing.Layout(Var, width, height, opts, measure);
        var standard = Grt.App.Views.CartridgeDrawingView.TitleLine2(chamber ? DrawingKind.ChamberPanel : DrawingKind.Cartridge, p.Standard, units);
        return Svg(p, width, height, standard, chamber, textScale: textScale, selected: selected);
    }

    /// <summary>GMP's MeasureScaled: the text measure at the Diagram text factor (PresetBrushes.TextScale).</summary>
    static TextMeasure Scaled(double textScale)
        => textScale == 1 ? Measure : (t, size) => Measure(t, size * textScale);

    static string N(double v) => v.ToString("0.##", Inv);
    static string E(string s) => WebUtility.HtmlEncode(s);
    static string V(string key) => $"var(--dw-{key})";

    static string Poly(IReadOnlyList<Pt> pts) => string.Join(" ", pts.Select(p => N(p.X) + "," + N(p.Y)));

    /// <summary>The picture as GMP paints it (CartridgeDrawingView.PaintCartridge / PaintChamber / PaintFixed): the
    /// parts, centre line and marker, or the chamber block; the dimensions with their labels over cleared gaps; the
    /// values table; the title lines; the zoom icon. A dimension is a group with data-col for the page's hover and
    /// selection frames.</summary>
    /// <summary>GMP's 3D/Glow marks of the cartridge in the preset's colours (CartridgeDrawingView: the Default or
    /// DefaultDark palette, whichever the page shows).</summary>
    static IReadOnlyList<EffectMark> Effects(CartridgePicture p, bool glow, double width, PresetColours k)
    {
        Rgb C(string key) => Rgb.Parse(k.Hex(key));
        return CartridgeEffects.Paint(p, C("color_drawing_case"), C("color_drawing_projectile"), C("color_drawing_bg"), glow, width, C("color_drawing_case_shot"));
    }

    /// <summary>One GDI call of the 3D/Glow picture as GMP paints it (CartridgeDrawingView.PaintMark): whole pixels
    /// unsmoothed, a line through the pixel centres with both ends painted, a filled oval, round rect (10 × 10
    /// corners) or polygon, inside its clip.</summary>
    static void Mark(StringBuilder b, EffectMark m, string? clip)
    {
        var fill = m.Colour.ToString();
        var bb = m.Bounds;
        string g = clip != null ? $" clip-path=\"url(#{clip})\"" : "";
        switch (m.Kind)
        {
            case MarkKind.Line:
                b.Append($"<line{g} x1=\"{N(m.Points[0].X + 0.5)}\" y1=\"{N(m.Points[0].Y + 0.5)}\" x2=\"{N(m.Points[1].X + 0.5)}\" y2=\"{N(m.Points[1].Y + 0.5)}\" stroke=\"{fill}\" stroke-linecap=\"square\"/>");
                break;
            case MarkKind.Oval:
                b.Append($"<ellipse{g} cx=\"{N(bb.X + bb.W / 2)}\" cy=\"{N(bb.Y + bb.H / 2)}\" rx=\"{N(bb.W / 2)}\" ry=\"{N(bb.H / 2)}\" fill=\"{fill}\"/>");
                break;
            case MarkKind.RoundRect:
                b.Append($"<rect{g} x=\"{N(bb.X)}\" y=\"{N(bb.Y)}\" width=\"{N(bb.W)}\" height=\"{N(bb.H)}\" rx=\"5\" ry=\"5\" fill=\"{fill}\"/>");
                break;
            case MarkKind.Polygon:
                b.Append($"<polygon{g} points=\"{Poly(m.Points)}\" fill=\"{fill}\"/>");
                break;
        }
    }

    static string Svg(CartridgePicture p, double w, double h, string standard, bool chamber, IReadOnlyList<EffectMark>? effects = null, double textScale = 1,
        string? selected = null)
    {
        var b = new StringBuilder();
        b.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {N(w)} {N(h)}\" width=\"{N(w)}\" height=\"{N(h)}\" class=\"dw\">");
        b.Append($"<rect width=\"{N(w)}\" height=\"{N(h)}\" fill=\"{V("bg")}\"/>");
        if (p.NoCaliber || (chamber && p.Geometry is null))
        {
            b.Append($"<text x=\"{N(w / 2)}\" y=\"{N(h / 2)}\" text-anchor=\"middle\" dominant-baseline=\"central\" font-size=\"{N(CartridgeDrawing.TextSize * textScale)}\" fill=\"{V("text")}\">{E(Strings.Plain(p.NoCaliber ? "Drawing_NoCaliber" : "Drawing_NoChamber"))}</text></svg>");
            return b.ToString();
        }
        if (p.Geometry is { } g) Chamber(b, g);
        else
        {
            if (effects is { Count: > 0 }) Marks(b, effects);
            else
                foreach (var part in p.Parts)
                {
                    var ink = part.Role switch { PartRole.Projectile => "projectile", PartRole.CaseShot => "case_shot", _ => "case" };
                    b.Append($"<polygon points=\"{Poly(part.Outline)}\" fill=\"{V(ink)}\"><title>{E(part.Name)}</title></polygon>");
                }
            if (p.CentreLine is { } c) Line(b, c, V("centerline"), "8 3 2 3");
            if (p.Marker is { } mk)
            {
                double r = p.MarkerRadius;
                b.Append($"<circle cx=\"{N(mk.X)}\" cy=\"{N(mk.Y)}\" r=\"{N(r)}\" fill=\"none\" stroke=\"{V("highlight")}\"/>");
                Line(b, new Segment(new Pt(mk.X - r, mk.Y - r), new Pt(mk.X + r, mk.Y + r)), V("dimensions"));
                Line(b, new Segment(new Pt(mk.X - r, mk.Y + r), new Pt(mk.X + r, mk.Y - r)), V("dimensions"));
            }
        }
        foreach (var d in p.Dimensions) Dimension(b, d, textScale, selected: selected != null && d.Column == selected);
        if (p.TableBox is { } tb) Table(b, p, tb, textScale);
        if (p.Title)
        {
            const double m = CartridgeDrawing.Margin;
            double size = CartridgeDrawing.TextSize * textScale;
            Text(b, CartridgeDrawing.Fit(p.Name, p.NameWidth, size, Drawing.Measure), m + 10, m + 2 + CartridgeDrawing.LineHeight / 2.0, size, V("text"));
            Text(b, CartridgeDrawing.Fit(standard, p.StandardWidth, size, Drawing.Measure), m + 10, m + 2 + CartridgeDrawing.LineHeight * 1.5, size, V("text"));
        }
        if (p.ExportIcon is { } x)
        {
            // GMP's export icon (CartridgeDrawingView.PaintFixed): a sheet with an arrow out of its top right corner
            string ink = V("text");
            b.Append($"<g class=\"dw-export\"><title>Export drawing</title><rect x=\"{N(x.X)}\" y=\"{N(x.Y)}\" width=\"{N(x.W)}\" height=\"{N(x.H)}\" fill=\"{V("table_bg")}\" stroke=\"{V("table_border")}\"/>");
            b.Append($"<rect x=\"{N(x.X + 4)}\" y=\"{N(x.Y + 7)}\" width=\"9\" height=\"9\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"1.5\"/>");
            b.Append($"<path d=\"M{N(x.X + 9)} {N(x.Y + 11)} L{N(x.X + 16)} {N(x.Y + 4)} M{N(x.X + 12)} {N(x.Y + 4)} L{N(x.X + 16)} {N(x.Y + 4)} L{N(x.X + 16)} {N(x.Y + 8)}\" fill=\"none\" stroke=\"{ink}\" stroke-width=\"1.5\"/></g>");
        }
        if (p.ZoomIcon is { } z)
        {
            b.Append($"<g class=\"dw-zoom\" data-zoom=\"1\"><title>Large view</title><rect x=\"{N(z.X)}\" y=\"{N(z.Y)}\" width=\"{N(z.W)}\" height=\"{N(z.H)}\" fill=\"{V("table_bg")}\" stroke=\"{V("table_border")}\"/>");
            b.Append($"<circle cx=\"{N(z.X + 8)}\" cy=\"{N(z.Y + 8)}\" r=\"5\" fill=\"none\" stroke=\"{V("text")}\" stroke-width=\"1.5\"/>");
            b.Append($"<line x1=\"{N(z.X + 11.5)}\" y1=\"{N(z.Y + 11.5)}\" x2=\"{N(z.X + 17)}\" y2=\"{N(z.Y + 17)}\" stroke=\"{V("text")}\" stroke-width=\"2\"/></g>");
        }
        b.Append("</svg>");
        return b.ToString();
    }

    static void Chamber(StringBuilder b, ChamberGeometry g)
    {
        var s = g.Stock;
        string line = V("chamber_line");
        var clip = "c" + Guid.NewGuid().ToString("N")[..8];
        b.Append($"<rect x=\"{N(s.X)}\" y=\"{N(s.Y)}\" width=\"{N(s.W)}\" height=\"{N(s.H)}\" fill=\"{V("bg")}\"/>");
        b.Append($"<defs><clipPath id=\"{clip}a\"><rect x=\"{N(s.X)}\" y=\"{N(s.Y)}\" width=\"{N(s.W)}\" height=\"{N(s.H)}\"/></clipPath>");
        b.Append($"<clipPath id=\"{clip}b\"><rect x=\"{N(s.X - 1)}\" y=\"{N(s.Y)}\" width=\"{N(s.W + 2)}\" height=\"{N(g.ClipBottom - s.Y)}\"/></clipPath></defs>");
        b.Append($"<g clip-path=\"url(#{clip}a)\">");
        foreach (var hch in g.Hatch) Line(b, hch, line);
        b.Append("</g>");
        b.Append($"<rect x=\"{N(s.X)}\" y=\"{N(s.Y)}\" width=\"{N(s.W)}\" height=\"{N(s.H)}\" fill=\"none\" stroke=\"{line}\"/>");
        b.Append($"<g clip-path=\"url(#{clip}b)\">");
        foreach (var c in g.Pieces)
        {
            double x = g.CentreX, y1 = c.Top, y2 = c.Top + c.Length;
            Pt a = new(x - c.RTop, y1), bb = new(x + c.RTop, y1), d = new(x + c.RBottom, y2), e = new(x - c.RBottom, y2);
            b.Append($"<polygon points=\"{Poly([a, bb, d, e])}\" fill=\"{V("bg")}\"><title>{E(c.Name)}</title></polygon>");
            Line(b, new Segment(a, e), line);
            Line(b, new Segment(bb, d), line);
            if (c.CapTop) Line(b, new Segment(a, bb), line);
            if (c.CapBottom) Line(b, new Segment(e, d), line);
        }
        b.Append("</g>");
        foreach (var m in g.GrooveMarks) Line(b, m, line, "3 3");
        Line(b, g.CentreLine, V("centerline"), "8 3 2 3");
    }

    /// <summary>With <paramref name="pick"/> (an index) the group is clickable in a tool dialog (data-pick); <paramref name="selected"/>
    /// frames it like GMP's selected dimension (class sel; the stylesheet strokes its area).</summary>
    static void Dimension(StringBuilder b, DimensionLine d, double textScale, int pick = -1, bool selected = false)
    {
        var area = d.Area((t, size) => Measure(t, size * textScale));
        var box = d.LabelBox((t, size) => Measure(t, size * textScale));
        b.Append($"<g class=\"dim{(selected ? " sel" : "")}\" data-col=\"{E(d.Column)}\"{(pick >= 0 ? $" data-pick=\"{pick}\"" : "")}><title>{E(d.Name)}</title>");
        foreach (var s in d.Lines) Line(b, s, V("dimensions"));
        foreach (var s in d.CentreLines) Line(b, s, V("centerline"));
        foreach (var head in d.Heads) b.Append($"<polygon points=\"{Poly(head)}\" fill=\"{V("dimensions")}\"/>");
        b.Append($"<rect x=\"{N(box.X)}\" y=\"{N(box.Y)}\" width=\"{N(box.W)}\" height=\"{N(box.H)}\" fill=\"{V("bg")}\"/>");
        Text(b, d.Label, box.X + 2, box.Y + box.H / 2, CartridgeDrawing.SmallTextSize * textScale, V(d.Highlight ? "text_highlight" : "dimensions"));
        b.Append($"<rect class=\"area\" x=\"{N(area.X)}\" y=\"{N(area.Y)}\" width=\"{N(area.W)}\" height=\"{N(area.H)}\" fill=\"transparent\" stroke=\"none\"/></g>");
    }

    /// <summary>GMP's CAD sheet (CartridgeDrawingView.RenderSheet / PaintSheet) for the Cartridge Designer: frame, ruler
    /// triangles, the title block with the page's logo, the drawing (cartridge, chamber or both) in its own units under
    /// the sheet's scale, clipped to the drawing area, and the values tables. Every dimension of either picture is
    /// clickable (data-pick = its index in <paramref name="columns"/>, filled here) and the one of <paramref name="selected"/>
    /// is framed. The no-caliber / no-chamber message is centred like GMP's.</summary>
    internal static string SheetSvg(LoadDocument doc, DrawingKind kind, double w, double h, UnitSet units, string? selected, List<string> columns, double textScale = 1)
    {
        var s = CadSheet.Layout(n => doc.GetVar("caliberfile", n), kind, w, h, units, CadWord, Scaled(textScale));   // GMP's RenderSheet: MeasureScaled
        return Sheet(s, w, h, 1, null, false, null, selected, columns, textScale);
    }

    /// <summary>GMP's drawing image export (CartridgeDrawingView.PaintExport, DrawingPicture.Png): the cartridge + chamber
    /// sheet of <paramref name="column"/>'s caliber on a page of the config's size at 300 dpi (side by side when wider than
    /// high, else stacked), lines the pen's width, in GMP's Default colours or black and white (the parts as outlines
    /// then), with or without the 3D/Glow effects, the dimension lines and the values tables. The colours are inline:
    /// the page rasterizes the SVG as it is. Throws <see cref="ToolError"/> when the page is too small or too big.</summary>
    internal static string ExportSvg(Func<string, string?> column, UnitSet? units, ExportDrawingConfig c, double textScale = 1)
    {
        int width = DrawingExport.Px(c.WidthMm), height = DrawingExport.Px(c.HeightMm);
        if (!(c.WidthMm > 1 && c.HeightMm > 1) || !DrawingExport.PxOk(width) || !DrawingExport.PxOk(height))
            throw new ToolError(Strings.Plain("ExpDrw_Failed"));
        double pen = DrawingExport.PenPx(c.PenMm);
        var s = CadSheet.Layout(column, CadSheet.ExportKind(width, height), width, height, units, CadWord, Scaled(textScale), CadSheet.ExportMarginMm,
            DrawingExport.Dpi, a12: 1, paddingMm: DrawingExport.PaddingMm, dimensioning: c.Dimensioning);   // GMP's PaintExport measures with MeasureScaled too
        if (!c.DimensionsTable) s = s with { Table = CadLayer.None, ChamberTable = CadLayer.None };
        var preset = c.Colors ? PresetColours.Default : PresetColours.DefaultBlackAndWhite;
        var effects = c.Effect3D && s.Drawing.Parts.Count > 0 ? Effects(s.Drawing, c.Shadow, s.Area.W / s.A12, preset) : null;
        var svg = Sheet(s, width, height, pen, pen / s.A12, !c.Colors, effects, null, null, textScale);
        var set = Colours(preset);
        return Regex.Replace(svg, @"var\(--dw-([a-z_]+)\)", m => set.TryGetValue(m.Groups[1].Value, out var hex) ? hex : m.Value);
    }

    /// <summary>GMP's CAD sheet (CartridgeDrawingView.PaintSheet): frame, triangles, logo, header, the drawing (and the
    /// chamber) scaled into the area, the tables. <paramref name="pen"/> is the sheet's line width, <paramref name="innerPen"/>
    /// the drawing's own (null: the drawing's lines scale with it, as in the designer); <paramref name="outline"/> strokes the
    /// parts instead of filling them (GRT's black-and-white export); <paramref name="effects"/> replace the flat parts. A
    /// dimension is a group with data-col for the page's hover and selection frames when <paramref name="columns"/> is given.</summary>
    static string Sheet(CadSheetPicture s, double w, double h, double pen, double? innerPen, bool outline, IReadOnlyList<EffectMark>? effects,
        string? selected, List<string>? columns, double textScale = 1)
    {
        var b = new StringBuilder();
        b.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {N(w)} {N(h)}\" width=\"{N(w)}\" height=\"{N(h)}\" class=\"dw\">");
        b.Append($"<rect width=\"{N(w)}\" height=\"{N(h)}\" fill=\"{V("bg")}\"/>");
        b.Append($"<g stroke-width=\"{N(pen)}\">");
        var d = s.Drawing;
        double a = s.A12;
        var o = s.DrawingOrigin;
        Layer(b, s.Frame, textScale);
        foreach (var t in s.Triangles) b.Append($"<polygon points=\"{Poly(t)}\" fill=\"{V("border")}\"/>");
        if (!s.NoCaliber && s.Logo.W > 0)
            b.Append($"<image href=\"/logo.png\" x=\"{N(s.Logo.X)}\" y=\"{N(s.Logo.Y)}\" width=\"{N(s.Logo.W)}\" height=\"{N(s.Logo.H)}\" preserveAspectRatio=\"xMidYMid meet\"/>");
        Layer(b, s.Header, textScale);
        if (d.Parts.Count > 0 || d.Geometry is not null || s.Chamber.Geometry is not null)
        {
            var clip = "sa" + Guid.NewGuid().ToString("N")[..8];
            b.Append($"<defs><clipPath id=\"{clip}\"><rect x=\"{N(s.Area.X)}\" y=\"{N(s.Area.Y)}\" width=\"{N(s.Area.W)}\" height=\"{N(s.Area.H)}\"/></clipPath></defs>");
            b.Append($"<g clip-path=\"url(#{clip})\"><g transform=\"translate({N(o.X)} {N(o.Y)}) scale({N(a)})\">");
            if (innerPen is { } ip) b.Append($"<g stroke-width=\"{N(ip)}\">");
            void Picture(CartridgePicture p, bool main)
            {
                if (p.Geometry is { } g) Chamber(b, g);
                else if (p.Parts.Count > 0)
                {
                    if (main && effects is { Count: > 0 }) Marks(b, effects);
                    else
                        foreach (var part in p.Parts)
                        {
                            var ink = part.Role switch { PartRole.Projectile => "projectile", PartRole.CaseShot => "case_shot", _ => "case" };
                            var paint = outline ? $"fill=\"none\" stroke=\"{V(ink)}\"" : $"fill=\"{V(ink)}\"";
                            b.Append($"<polygon points=\"{Poly(part.Outline)}\" {paint}><title>{E(part.Name)}</title></polygon>");
                        }
                    if (p.CentreLine is { } c) Line(b, c, V("centerline"), "8 3 2 3");
                    if (p.Marker is { } mk)
                    {
                        double r = p.MarkerRadius;
                        b.Append($"<circle cx=\"{N(mk.X)}\" cy=\"{N(mk.Y)}\" r=\"{N(r)}\" fill=\"none\" stroke=\"{V("highlight")}\"/>");
                        Line(b, new Segment(new Pt(mk.X - r, mk.Y - r), new Pt(mk.X + r, mk.Y + r)), V("dimensions"));
                        Line(b, new Segment(new Pt(mk.X - r, mk.Y + r), new Pt(mk.X + r, mk.Y - r)), V("dimensions"));
                    }
                }
                else return;
                foreach (var dim in p.Dimensions)
                {
                    int pick = -1;
                    if (columns != null && dim.Column.Length > 0) { pick = columns.IndexOf(dim.Column); if (pick < 0) { pick = columns.Count; columns.Add(dim.Column); } }
                    Dimension(b, dim, textScale, pick, selected != null && dim.Column == selected);
                }
            }
            Picture(d, true);
            if (s.Chamber.Geometry is not null) Picture(s.Chamber, false);
            if (innerPen != null) b.Append("</g>");
            b.Append("</g></g>");
        }
        Layer(b, s.ChamberTable, textScale);
        Layer(b, s.Table, textScale);
        if (s.NoCaliber || s.NoChamber)
            b.Append($"<text x=\"{N(w / 2)}\" y=\"{N(h / 2)}\" text-anchor=\"middle\" dominant-baseline=\"central\" font-size=\"{N(CartridgeDrawing.TextSize * textScale)}\" fill=\"{V("text")}\">{E(Strings.Plain(s.NoCaliber ? "Drawing_NoCaliber" : "Drawing_NoChamber"))}</text>");
        b.Append("</g></svg>");
        return b.ToString();
    }

    /// <summary>The 3D/Glow picture in place of the flat parts: each distinct clip once, the marks unsmoothed and one pixel
    /// wide as GMP paints them (CartridgeDrawingView.PaintMark).</summary>
    static void Marks(StringBuilder b, IReadOnlyList<EffectMark> effects)
    {
        var fx = "fx" + Guid.NewGuid().ToString("N")[..8];   // ids of this picture's own, as the other clips: two drawings share a page
        var clips = effects.Select(m => m.Clip).OfType<Box>().Distinct().Select((c, i) => (c, id: $"{fx}c{i}")).ToDictionary(t => t.c, t => t.id);
        if (clips.Count > 0)
        {
            b.Append("<defs>");
            foreach (var (cb, id) in clips)
                b.Append($"<clipPath id=\"{id}\"><rect x=\"{N(cb.X)}\" y=\"{N(cb.Y)}\" width=\"{N(cb.W)}\" height=\"{N(cb.H)}\"/></clipPath>");
            b.Append("</defs>");
        }
        b.Append("<g shape-rendering=\"crispEdges\" stroke-width=\"1\">");
        foreach (var m in effects) Mark(b, m, m.Clip is { } mc ? clips[mc] : null);
        b.Append("</g>");
    }

    /// <summary>One sheet layer as GMP paints it (CartridgeDrawingView.Layer): rects and lines in the border colour at
    /// half-pixel positions, texts in their ink at the diagram text factor (GMP's Text: size × TextScale), inside the layer's clip.</summary>
    static void Layer(StringBuilder b, CadLayer layer, double textScale = 1)
    {
        if (layer.Rects.Count == 0 && layer.Lines.Count == 0 && layer.Texts.Count == 0) return;
        string? clip = null;
        if (layer.Clip is { } c)
        {
            clip = "sl" + Guid.NewGuid().ToString("N")[..8];
            b.Append($"<defs><clipPath id=\"{clip}\"><rect x=\"{N(c.X)}\" y=\"{N(c.Y)}\" width=\"{N(c.W)}\" height=\"{N(c.H)}\"/></clipPath></defs>");
        }
        b.Append(clip != null ? $"<g clip-path=\"url(#{clip})\">" : "<g>");
        foreach (var r in layer.Rects) b.Append($"<rect x=\"{N(r.X + 0.5)}\" y=\"{N(r.Y + 0.5)}\" width=\"{N(r.W)}\" height=\"{N(r.H)}\" fill=\"none\" stroke=\"{V("border")}\"/>");
        foreach (var l in layer.Lines) Line(b, new Segment(new Pt(l.A.X + 0.5, l.A.Y + 0.5), new Pt(l.B.X + 0.5, l.B.Y + 0.5)), V("border"));
        foreach (var t in layer.Texts)
            Text(b, t.Text, t.X, t.Y, t.Size * textScale, V(t.Ink switch { CadInk.Border => "border", CadInk.Pressure => "pressure", CadInk.Energy => "energy", _ => "text" }));
        b.Append("</g>");
    }

    /// <summary>GMP's CadKeys (CartridgeDrawingView): the sheet's fixed words in the current language.</summary>
    static readonly Dictionary<string, string> CadKeys = new()
    {
        ["Scale"] = "Cad_Scale", ["Date"] = "Cad_Date", ["Rev. Date"] = "Cad_RevDate", ["Standard"] = "Cad_Standard", ["Type"] = "Cad_Type",
        ["Cartridge (max.)"] = "Cad_CartridgeTitle", ["Chamber (min.)"] = "Cad_ChamberTitle", ["Lengths"] = "Cad_Lengths", ["Case Head"] = "Cad_CaseHead",
        ["Powder Chamber"] = "Cad_PowderChamber", ["Junction Cone"] = "Cad_JunctionCone", ["Collar"] = "Cad_Collar", ["Projectile"] = "Cad_Projectile",
        ["Pressures, Energy"] = "Cad_PressuresEnergy", ["Breech"] = "Cad_Breech", ["Begin of Rifling"] = "Cad_BeginOfRifling", ["Barrel"] = "Cad_Barrel",
        ["Rifling"] = "Cad_Rifling", ["Headspace"] = "Cad_Headspace",
    };

    static string CadWord(string word) => CadKeys.TryGetValue(word, out var key) ? Strings.Plain(key) : word;

    static void Table(StringBuilder b, CartridgePicture p, Box box, double textScale)
    {
        static string Ink(RowRole role, string normal) => role switch
        {
            RowRole.Highlight => V("text_highlight"), RowRole.Pressure => V("pressure"), _ => V(normal),
        };
        double x = box.X, y = box.Y, width = box.W, rh = p.TableRowHeight;
        b.Append($"<rect x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(width)}\" height=\"{N(box.H)}\" fill=\"{V("table_bg")}\" stroke=\"{V("table_border")}\"/>");
        var rows = p.VisibleTable;
        for (int i = 0; i < rows.Count; i++)
        {
            double ry = y + 1 + i * rh + rh / 2;
            Text(b, rows[i].Label, x + 2, ry, CartridgeDrawing.SmallTextSize * textScale, Ink(rows[i].Role, "text_label"));
            Text(b, rows[i].Value, x + width - 2, ry, CartridgeDrawing.SmallTextSize * textScale, Ink(rows[i].Role, "text_value"), "end");
        }
    }

    static void Line(StringBuilder b, Segment s, string stroke, string? dash = null) =>
        b.Append($"<line x1=\"{N(s.A.X)}\" y1=\"{N(s.A.Y)}\" x2=\"{N(s.B.X)}\" y2=\"{N(s.B.Y)}\" stroke=\"{stroke}\"{(dash != null ? $" stroke-dasharray=\"{dash}\"" : "")}/>");

    static void Text(StringBuilder b, string text, double x, double y, double size, string fill, string anchor = "start") =>
        b.Append($"<text x=\"{N(x)}\" y=\"{N(y)}\" font-size=\"{N(size)}\" fill=\"{fill}\" text-anchor=\"{anchor}\" dominant-baseline=\"central\">{E(text)}</text>");
}
