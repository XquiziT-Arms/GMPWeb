// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Globalization;
using System.Runtime.CompilerServices;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's Shot group tab (ShotGroupTabViewModel) for the browser: the whole shot group calculator inside the
/// tab, as GMP shows it. The rows and the target are the Calculate shot groups window's (ShotGroupsTool's static
/// helpers over the tab's own ShotGroupViewModel), the picture is served from the load, and every edit goes through
/// GMP's Calc.Edited → the load as one undo step (the load's Undo, not the window's). On top GMP's picture menu in
/// ShotGroupTabView's order: Size shot markers to the bullet diameter, Open a picture from the gallery ▸, Open
/// image.. (an upload), Save the original image as.. (a download), Save the group image as.. ▸ current view / current
/// zoom (the page rasterizes the target, GMP names the file), Rotate left / right, Delete (GMP's question is asked
/// by the page first). GMP's Edit Note window opens as a dialog over the page, and the interrupted command runs
/// again with the answer.</summary>
public static class ShotGroupTab
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The Edit Note window while it is open over a tab: the note as edited, the pragma list and the command
    /// it interrupted, which runs again with the answer.</summary>
    sealed class NoteState
    {
        public ShotNote? Note;
        public IReadOnlyList<string> Pragmas = ShotGroupStats.PragmaNames;
        public int Pragma;
        public string? Pending, PendingData;
        public ShotNote? Answer;
    }

    static readonly ConditionalWeakTable<ShotGroupTabViewModel, NoteState> States = new();
    static NoteState StateOf(ShotGroupTabViewModel sg) => States.GetOrCreateValue(sg);

    /// <summary>A menu entry as the page draws it; Items = a submenu, Item = the gallery picture's index.</summary>
    sealed record MenuItem(string Key, string Label, bool Enabled, int? Item = null, IReadOnlyList<MenuItem>? Items = null);

    const string NotAvailable = "Not available for this tab as it is.";

    static string S(string key) => Strings.Plain(key);

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // the sheet's target picture, as stored in the load: a raster by its bytes (never the file's own type), ?v= its stamp
        api.MapGet("/s/{id}/shotgroup/{tab:long}/picture", (string id, long tab, string? v, HttpResponse res) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                if (Find(s, tab) is not { } sg || sg.Calc.Sheet.Picture is not { } pic) return Results.NotFound();
                return PictureBytes.Serve(res, pic.Data, v, "picture");
            }
        });

        // Open image..: the browser's file stands in for GMP's picture dialog
        api.MapPost("/s/{id}/shotgroup/{tab:long}/openimage", async (string id, long tab, HttpRequest req) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var form = await req.ReadFormAsync();
            if (form.Files.Count == 0) return Api.Bad("Choose a picture.");
            var dir = Directory.CreateTempSubdirectory("gmp-web-shotgroup-").FullName;
            try
            {
                var f = form.Files[0];
                var path = Path.Combine(dir, SafeFileName.Of(Path.GetFileName(f.FileName.Replace('\\', '/')), "picture"));
                await using (var fs = File.Create(path)) await f.CopyToAsync(fs);
                Task run;
                lock (s.Gate)
                {
                    if (Find(s, tab) is not { } sg) return Api.Bad("No such tab.");
                    if (!sg.OpenImageCommand.CanExecute(null)) return Api.Bad("The load is locked.");
                    s.Dialogs.NextPicturePath = path;
                    run = Drawing.Run(sg.OpenImageCommand, null, s);
                }
                await run;
                return await Api.Show(s);
            }
            finally { Clean(dir); }
        });

        // Save the original image as..: the stored picture as GMP writes it (its own type, or converted by the extension)
        api.MapGet("/s/{id}/shotgroup/{tab:long}/saveoriginal", async (string id, long tab) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var dir = Directory.CreateTempSubdirectory("gmp-web-shotgroup-").FullName;
            try
            {
                string? path = null;
                Task run;
                lock (s.Gate)
                {
                    if (Find(s, tab) is not { } sg) return Api.Bad("No such tab.");
                    if (!sg.SaveOriginalCommand.CanExecute(null) || sg.Calc.Sheet.Picture is not { } pic) return Api.Bad("The tab has no picture.");
                    // GMP's dialog lets the user give the name an extension; a download can't, so a nameless type gets its own
                    var type = "." + pic.Type.ToLowerInvariant();
                    s.Dialogs.GallerySavePath = name => path = Path.Combine(dir, SafeFileName.Of(Path.HasExtension(name) ? name : name + type, "picture" + type));
                    run = sg.SaveOriginalCommand.ExecuteAsync(null);
                }
                await run;
                lock (s.Gate) s.Dialogs.GallerySavePath = null;
                if (path == null || !File.Exists(path)) return Api.Bad(Notice(s) ?? "The file could not be written.");
                return Results.File(await File.ReadAllBytesAsync(path), "application/octet-stream", Path.GetFileName(path));
            }
            finally { Clean(dir); }
        });

        // Save the group image as.. ▸ current view / current zoom: the page's PNG of the target goes through GMP's
        // command (which names the file after the sheet) and comes back as a download
        api.MapPost("/s/{id}/shotgroup/{tab:long}/savepic", async (string id, long tab, HttpRequest req) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var form = await req.ReadFormAsync();
            if (form.Files.Count == 0) return Api.Bad("The page sent no picture.");
            var zoom = form["which"] == "zoom";
            byte[] png;
            using (var ms = new MemoryStream()) { await form.Files[0].CopyToAsync(ms); png = ms.ToArray(); }
            var dir = Directory.CreateTempSubdirectory("gmp-web-shotgroup-").FullName;
            try
            {
                string? path = null;
                Task run;
                ShotGroupTabViewModel sg;
                lock (s.Gate)
                {
                    if (Find(s, tab) is not { } found) return Api.Bad("No such tab.");
                    sg = found;
                    var cmd = zoom ? sg.SaveZoomCommand : sg.SaveViewCommand;
                    if (!cmd.CanExecute(null)) return Api.Bad("The tab has no picture.");
                    s.Dialogs.ShotGroupPictureSavePath = name => path = Path.Combine(dir, SafeFileName.Of(Path.GetFileName(name), "Shot group.png"));
                    Action<string> writer = p => File.WriteAllBytes(p, png);
                    if (zoom) sg.ZoomWriter = writer; else sg.ViewWriter = writer;
                    run = cmd.ExecuteAsync(null);
                }
                await run;
                lock (s.Gate) { s.Dialogs.ShotGroupPictureSavePath = null; sg.ViewWriter = sg.ZoomWriter = null; }
                if (path == null || !File.Exists(path)) return Api.Bad(Notice(s) ?? "The file could not be written.");
                return Results.File(await File.ReadAllBytesAsync(path), "image/png", Path.GetFileName(path));
            }
            finally { Clean(dir); }
        });
    }

    static ShotGroupTabViewModel? Find(LoadSession s, long tab) => s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) as ShotGroupTabViewModel;

    /// <summary>The report's picture of the Shot group tab with hidden ID <paramref name="id"/> (GMP's ShotGroupCalc +
    /// ShotGroupPrint): the open tab's own calculator drawn as the tab's target (the picture served from the load, the
    /// groups, statistics box, notes and reference on it); the hint and the grabs are not part of the SVG's static
    /// picture. Null for a missing ID, another kind of tab or a tab without a picture. Under the gate.</summary>
    internal static string? ReportSvg(LoadSession s, int? id)
    {
        if (id is not (>= 1 and var tabId) || Find(s, tabId) is not { } sg || sg.Calc.Sheet.Picture is not { Width: >= 1, Height: >= 1 } pic) return null;
        var href = $"/api/s/{s.Id}/shotgroup/{sg.Id}/picture?v={PictureBytes.Stamp(pic.Data)}";
        // GMP 1.1.45 (ShotGroupPrint.Native): the tab's view as last shown (its zoom and position, the field's size),
        // else the whole picture
        return WithView(ShotGroupsTool.Svg(sg.Calc, href), sg.Calc, report: true);
    }

    /// <summary>GMP 1.1.45: the field's kept view (ShotGroupViewModel.FieldView) as the part of the picture it
    /// showed, in picture pixels, and the field's size; null when there is none for this picture (fitted).</summary>
    static (double X, double Y, double W, double H, double FieldW, double FieldH)? ViewBox(ShotGroupViewModel vm) =>
        vm.FieldView is { } v && v.Fits(vm.Sheet.Picture)
            ? (-v.X / v.Zoom, -v.Y / v.Zoom, v.Width / v.Zoom, v.Height / v.Zoom, v.Width, v.Height) : null;

    /// <summary>The target SVG with the kept view: on the tab a data-view="x y w h" the page opens the picture at
    /// (js/shotgroups.js); in the report the SVG's own view box and size, so it prints the part of the picture the
    /// field showed at the field's size (GMP's ShotGroupPrint clips to the field).</summary>
    static string WithView(string svg, ShotGroupViewModel vm, bool report)
    {
        if (ViewBox(vm) is not { } b || vm.Sheet.Picture is not { } pic) return svg;
        string G(double v) => v.ToString("0.###", Inv);
        var whole = $"viewBox=\"0 0 {pic.Width} {pic.Height}\" width=\"{pic.Width}\" height=\"{pic.Height}\"";
        var at = svg.IndexOf(whole, StringComparison.Ordinal);
        if (at < 0) return svg;
        var repl = report
            ? $"viewBox=\"{G(b.X)} {G(b.Y)} {G(b.W)} {G(b.H)}\" width=\"{G(b.FieldW)}\" height=\"{G(b.FieldH)}\""
            : $"{whole} data-view=\"{G(b.X)} {G(b.Y)} {G(b.W)} {G(b.H)}\"";
        return svg[..at] + repl + svg[(at + whole.Length)..];
    }

    /// <summary>GMP 1.1.45 (ShotGroupView.Keep / Fit): the page's view of the tab's picture, "zoom:x:y:width:height"
    /// (screen pixels per picture pixel, the picture's top left in the field, the field's size), into the view model;
    /// anything else (Fit) clears it. GMP 1.1.46: through ShotGroupViewModel.KeepView as the user's zoom, pan or
    /// Fit, so ShotGroupTabViewModel saves it with the load (no undo step, the load marked changed; a locked load keeps
    /// it on screen only) and the tab opens with it after the load is saved, closed and opened again.</summary>
    static void SetView(ShotGroupViewModel vm, string? text)
    {
        var a = (text ?? "").Split(':');
        double[] d = new double[5];
        var ok = a.Length == 5;
        for (var i = 0; ok && i < 5; i++) ok = double.TryParse(a[i], NumberStyles.Float, Inv, out d[i]);
        ShotGroupFieldView? v = ok && vm.Sheet.Picture is { } p
            ? new(Math.Clamp(d[0], 0.01, 40), d[1], d[2], d[3], d[4], p.Width, p.Height) : null;
        vm.KeepView(v != null && v.Fits(vm.Sheet.Picture) ? v : null, byUser: true);
    }

    /// <summary>GMP's error box of a failed save, taken off the notices so it answers the request instead.</summary>
    static string? Notice(LoadSession s)
    {
        lock (s.Gate)
        {
            var taken = s.Dialogs.TakeNotices();
            return taken.Count == 0 ? null : string.Join("\n", taken);
        }
    }

    static void Clean(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- the tab's JSON (StateJson, under the gate) --------------------------------------------------------------------

    /// <summary>The tab as the page draws it: GMP's panel and the target as the shot groups window's rows, the Edit
    /// Note window while it is open, and GMP's picture menu with each item enabled as GMP has it.</summary>
    public static object Json(LoadSession s, ShotGroupTabViewModel sg)
    {
        var vm = sg.Calc;
        var n = StateOf(sg);
        // the picture's URL changes with the picture, so the browser fetches a new one and caches it otherwise
        var pic = vm.Sheet.Picture;
        var href = $"/api/s/{s.Id}/shotgroup/{sg.Id}/picture?v={(pic == null ? "0" : PictureBytes.Stamp(pic.Data))}";
        sg.MenuOpening();
        return new
        {
            kind = "shotgroup",
            canEdit = !s.Document.Locked,
            hasPicture = vm.HasPicture,
            rows = new[]
            {
                ToolRow.Panel(ShotGroupsTool.PanelRows(vm), "shotgroups:sg"),
                ToolRow.Panel([ToolRow.Svg(ShotGroupsTool.HintBar(vm) + WithView(ShotGroupsTool.Svg(vm, href), vm, report: false), "pic")], "shotgroups:sg"),
            },
            note = n.Note is { } note ? new { title = S("Sg_EditNote"), rows = ShotGroupsTool.NoteRows(note, n.Pragmas, n.Pragma) } : null,
            menu = Menu(sg),
            ask = new { title = S("Sg_Delete"), text = S("SgTab_DeleteAsk"), yes = S("SgTab_DeleteYes"), cancel = S("Cancel") },
        };
    }

    /// <summary>GMP's picture menu, ShotGroupTabView's order; null = a separator.</summary>
    static IReadOnlyList<MenuItem?> Menu(ShotGroupTabViewModel sg)
    {
        var pics = sg.GalleryPictures();
        return
        [
            new("pointsize", S("SgTab_PointSizeToBullet"), sg.PointSizeToBulletCommand.CanExecute(null)),
            null,
            new("gallery", S("SgTab_OpenFromGallery"), pics.Count > 0 && sg.OpenFromGalleryCommand.CanExecute(null),
                Items: pics.Select((p, i) => new MenuItem("gallery", p.Name, true, i)).ToList()),
            new("openimage", S("SgTab_OpenImage"), sg.OpenImageCommand.CanExecute(null)),
            null,
            new("saveoriginal", S("SgTab_SaveOriginal"), sg.SaveOriginalCommand.CanExecute(null)),
            new("savepic", S("SgTab_SavePicture"), sg.Calc.HasPicture, Items:
            [
                new("saveview", sg.SaveViewHeader, sg.SaveViewCommand.CanExecute(null)),
                new("savezoom", sg.SaveZoomHeader, sg.SaveZoomCommand.CanExecute(null)),
            ]),
            null,
            new("rotl", S("Sg_RotateLeft"), sg.RotateLeftCommand.CanExecute(null)),
            new("rotr", S("Sg_RotateRight"), sg.RotateRightCommand.CanExecute(null)),
            null,
            new("delpic", S("Sg_Delete"), sg.DeletePictureCommand.CanExecute(null)),
        ];
    }

    // ---- the tab's actions (POST /s/{id}/tab, under the gate) --------------------------------------------------------

    /// <summary>sgset = a panel input or the target's pointer message (Field = the row's key, Text / Row = choice /
    /// On = checked); sgdo = a button or menu item by key (Field; Text = a note index, Item = a gallery picture, On =
    /// the Delete question's answer); sgmenu = before the menu shows (Text = "width:height:zoom" of the view); sgview = the page's zoom / pan (SetView);
    /// sgnset / sgndo = the Edit Note window's inputs and its OK / Cancel / Insert pragma.</summary>
    internal static IResult? Tab(LoadSession s, ShotGroupTabViewModel sg, Drawing.TabRequest r, out Task? pending)
    {
        pending = null;
        var n = StateOf(sg);
        var input = new ToolInput(r.Text, r.Row, r.On);
        try
        {
            switch (r.Action)
            {
                case "sgset":
                    if (s.Document.Locked) return Api.Bad("The load is locked.");
                    if (n.Note != null) return null;   // the modal note window has the input
                    ShotGroupsTool.Set(sg.Calc, r.Field ?? "", input);
                    return null;
                case "sgmenu":
                {
                    var a = (r.Text ?? "").Split(':');
                    if (a.Length == 3 && double.TryParse(a[0], NumberStyles.Float, Inv, out var w) && double.TryParse(a[1], NumberStyles.Float, Inv, out var h)
                        && double.TryParse(a[2], NumberStyles.Float, Inv, out var z) && double.IsFinite(w) && double.IsFinite(h) && double.IsFinite(z))
                        sg.MenuOpening(w, h, z);
                    else sg.MenuOpening();
                    return null;
                }
                case "sgview":
                    SetView(sg.Calc, r.Text);
                    return null;
                case "sgnset":
                    if (n.Note is not { } edited) return Api.Bad("No note is being edited.");
                    (n.Note, n.Pragma) = ShotGroupsTool.SetNote(edited, n.Pragmas, n.Pragma, r.Field ?? "", input);
                    return null;
                case "sgndo":
                    if (n.Note is not { } note) return Api.Bad("No note is being edited.");
                    switch (r.Field)
                    {
                        case "n-ok":
                        {
                            var (action, data) = (n.Pending, n.PendingData);
                            n.Pending = n.PendingData = null;
                            n.Answer = note;
                            n.Note = null;
                            return action is null ? null : Do(s, sg, n, action, data, null, null, out pending);
                        }
                        case "n-cancel":
                            n.Note = null;
                            n.Pending = n.PendingData = null;
                            return null;
                        case "insertpragma":
                            n.Note = ShotGroupsTool.InsertPragma(note, n.Pragmas, n.Pragma);
                            return null;
                    }
                    return Api.Bad("Unknown note action.");
                case "sgdo":
                    if (n.Note != null) return null;
                    // GMP 1.1.2: a unit click changes the display only, so a locked load allows it too
                    if (ShotGroupsTool.Unit(sg.Calc, r.Field ?? "")) { s.ShotGroupUnitsChanged?.Invoke(); return null; }
                    return Do(s, sg, n, r.Field ?? "", r.Text, r.Item, r.On, out pending);
            }
        }
        catch (ToolError e) { return Api.Bad(e.Message); }
        return Api.Bad("Unknown tab action.");
    }

    static IResult? Do(LoadSession s, ShotGroupTabViewModel sg, NoteState n, string action, string? text, int? item, bool? on, out Task? pending)
    {
        pending = null;
        var vm = sg.Calc;
        if (s.Document.Locked) return Api.Bad("The load is locked.");
        switch (action)
        {
            case "addgroup": vm.AddGroupCommand.Execute(null); return null;
            case "delgroup": vm.DeleteGroupCommand.Execute(null); return null;
            case "delpoint": vm.DeletePointCommand.Execute(null); return null;
            case "delnote": vm.DeleteNoteCommand.Execute(null); return null;
            case "addnote": pending = RunNote(s, n, action, text, () => vm.AddNoteCommand.ExecuteAsync(null)); return null;
            case "editnote": pending = RunNote(s, n, action, text, () => vm.EditNoteCommand.ExecuteAsync(null)); return null;
            case "editnoteat":
                if (!int.TryParse(text, NumberStyles.Integer, Inv, out var i) || vm.Group is not { } g || i < 0 || i >= g.Notes.Count) return Api.Bad("No such note.");
                pending = RunNote(s, n, action, text, () => vm.EditNoteAtAsync(i));
                return null;
            case "pointsize":
                if (!sg.PointSizeToBulletCommand.CanExecute(null)) return Api.Bad(NotAvailable);
                sg.PointSizeToBulletCommand.Execute(null);
                return null;
            case "gallery":
            {
                var pics = sg.GalleryPictures();
                if (item is not { } k || k < 0 || k >= pics.Count) return Api.Bad("No such picture.");
                if (!sg.OpenFromGalleryCommand.CanExecute(pics[k])) return Api.Bad(NotAvailable);
                sg.OpenFromGalleryCommand.Execute(pics[k]);
                return null;
            }
            case "rotl":
                if (!sg.RotateLeftCommand.CanExecute(null)) return Api.Bad(NotAvailable);
                sg.RotateLeftCommand.Execute(null);
                return null;
            case "rotr":
                if (!sg.RotateRightCommand.CanExecute(null)) return Api.Bad(NotAvailable);
                sg.RotateRightCommand.Execute(null);
                return null;
            case "delpic":
                if (!sg.DeletePictureCommand.CanExecute(null)) return Api.Bad(NotAvailable);
                if (on != true) return null;   // the page asks GMP's "Delete Image" question first
                s.Dialogs.Yes = true;   // the Yes answers only this command's question: GMP asks it before its first await
                try { pending = Drawing.Run(sg.DeletePictureCommand, null, s); }
                finally { s.Dialogs.Yes = false; }
                return null;
        }
        return Api.Bad("Unknown shot group action.");
    }

    /// <summary>A command that may open GMP's Edit Note window: without an answer the window's note goes to the page
    /// and GMP cancels; the answer (the page's OK) runs the same command again and is used once.</summary>
    static Task RunNote(LoadSession s, NoteState n, string action, string? data, Func<Task> run)
    {
        s.Dialogs.ShotNoteEditor = (note, pragmas) =>
        {
            if (n.Answer is { } a) { n.Answer = null; return a; }
            n.Note = note;
            n.Pragmas = pragmas;
            n.Pragma = 0;
            n.Pending = action;
            n.PendingData = data;
            return null;
        };
        Task t;
        try { t = run(); }
        catch { s.Dialogs.ShotNoteEditor = null; n.Answer = null; throw; }
        return t.ContinueWith(_ => { lock (s.Gate) { s.Dialogs.ShotNoteEditor = null; n.Answer = null; } });
    }
}
