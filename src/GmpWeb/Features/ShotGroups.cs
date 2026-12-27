// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>GMP's Calculate shot groups window (Extras ▸ Calculate shot groups, the toolbar's target button) as a
/// wide tool dialog on GMP's ShotGroupViewModel. Left GMP's ShotGroupPanel as rows: the distances, Darken image,
/// the groups with their name and the Shots / POA / Reference mode, the Options, the Shots list with the flyer
/// mark, the scoring and Delete, the Notes list and the Statistics. Right the target: GMP's ShotGroupView drawn as
/// SVG in picture pixels (the picture itself is served by its own route, so the state stays small) with the
/// reference line, the analysis marks, the shots, the stats box and the notes; js/shotgroups.js does the pointer
/// work (click, drag, wheel zoom, double-click on a note) and sends GMP's calls as "pic" inputs. The footer is
/// GMP's File and Edit menus: New / Open.. (an upload) / Load Picture (an upload, or Ctrl+V) / Save / Save as.. (a
/// download) / Save shot group picture.. (the page rasterizes the SVG, GMP names the file) / Undo / Rotate left /
/// right / Close; GMP's Yes / Discard / Back question for unsaved changes and the Edit Note window are shown in
/// the dialog, and the interrupted action runs again with the answer.</summary>
public sealed class ShotGroupsTool : ITool
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        st.Tools.Register("shotgroups", c => new ShotGroupsTool(c));
        // the sheet's picture, by the token the open dialog's SVG carries (a new one for every picture): a raster by its
        // bytes, never the file's own type (PictureBytes); the token names one picture, so it may be cached
        api.MapGet("/shotgroups/picture/{token}", (string token, HttpResponse res) =>
            Pictures.TryGetValue(token, out var p) ? PictureBytes.Serve(res, p.Data, PictureBytes.Stamp(p.Data), "picture") : Results.NotFound());
    }

    static readonly ConcurrentDictionary<string, ShotGroupPicture> Pictures = new();
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    readonly ShotGroupViewModel _vm;
    readonly AppState _app;
    readonly WebDialogs _d;
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "gmpweb-shotgroups-" + Guid.NewGuid().ToString("N"));
    (string Text, IReadOnlyList<ToolAction> Choices)? _question;
    string? _pending;        // the action a question or the note editor interrupts
    string? _pendingData;
    SaveChoice? _answer;     // the question's answer while the action runs again
    ShotNote? _note;         // the note editor's note while it is open
    ShotNote? _noteAnswer;   // its answer while the action runs again
    IReadOnlyList<string> _pragmas = ShotGroupStats.PragmaNames;
    int _pragma;
    string? _pictureFile;    // the path GMP's picture save chose (in _tmp)
    byte[]? _png;            // the page's rasterized picture while Save shot group picture.. runs
    string? _picToken;       // the served picture
    ShotGroupPicture? _picShown;

    ShotGroupsTool(ToolContext c)
    {
        var (dialogs, d) = WebDialogs.New();
        _d = d;
        var imperial = c.Session is { } s && s.Workspace.Units[Quantity.Length] == UnitCatalog.Inch;
        _app = c.App;
        _vm = new ShotGroupViewModel(dialogs, c.App.Prefs.ShotGroups, imperial);   // GMP's MainWindowViewModel.ShotGroups, shared with the tabs
        // GMP's Yes / Discard / Back (New, Open.., Close with changes): without an answer the question goes to the page
        // and the command is cancelled; the answer runs the same action again and is used once
        d.ShotGroupChanged = file =>
        {
            if (_answer is { } a) { _answer = null; return a; }
            _question = (Strings.Format("Sg_ChangedMessage", file), [new("q-save", S("Sg_Yes"), true, Default: true), new("q-discard", S("Sg_Discard"))]);
            return SaveChoice.Cancel;
        };
        d.ShotGroupSavePath = name => TempFile(name);
        d.ShotGroupPictureSavePath = name => _pictureFile = TempFile(name);
        // GMP's Edit Note window: the editor opens in the dialog, the command is cancelled and runs again with the answer
        d.ShotNoteEditor = (note, pragmas) =>
        {
            if (_noteAnswer is { } n) { _noteAnswer = null; return n; }
            _note = note;
            _pragmas = pragmas;
            _pragma = 0;
            return null;
        };
        _vm.PictureWriter = path => File.WriteAllBytes(path, _png ?? throw new IOException("the page sent no picture"));
    }

    static string S(string key) => Strings.Plain(key);
    static string F(double v) => v.ToString("0.##", Inv);
    static double Sane(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
    // the stats text's size factor (the file's statisticSize); a group's stats box has its own (GMP 1.1.52)
    static double StatScale(ShotGroupSheet s, ShotGroup? g = null) => Sane(s.StatisticSizeOf(g),ShotGroupViewModel.MinStatisticSize, ShotGroupViewModel.MaxStatisticSize, 1);

    string TempFile(string name)
    {
        Directory.CreateDirectory(_tmp);
        var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        return Path.Combine(_tmp, safe.Length > 0 ? safe : "Shot group");
    }

    public string Title => _note != null ? S("Sg_EditNote") : _vm.Title;
    public string? Help => "doku:shotgroup";   // GMP's Help.Topic for ShotGroupWindow and ShotNoteEditWindow
    public bool Wide => true;
    /// <summary>✕ / Escape = GMP's ShotGroupWindow.OnClosing: the Close with its Yes / Discard / Back question (the note window's Cancel while it shows).</summary>
    public string? CloseAction => _question != null ? "no" : _note != null ? "n-cancel" : "close";

    // ---- rows ---------------------------------------------------------------------------------------------------------

    public IReadOnlyList<ToolRow> Rows()
    {
        if (_question is { } q) return [ToolRow.Note(q.Text, "warn")];
        if (_note is { } n) return NoteRows(n, _pragmas, _pragma);
        const string g = "shotgroups:sg";
        return
        [
            ToolRow.Panel(PanelRows(_vm), g),
            ToolRow.Panel([ToolRow.Svg(HintBar(_vm) + Svg(), "pic")], g),
        ];
    }

    /// <summary>GMP's ShotGroupPanel, top to bottom (the Shot group tab shows the same rows: Features/ShotGroupTab.cs).</summary>
    internal static List<ToolRow> PanelRows(ShotGroupViewModel vm)
    {
        var rows = new List<ToolRow>();
        if (vm.HasSheets) rows.Add(ToolRow.Select("sheet", S("Sg_NewSheet"), vm.SheetNames, vm.SheetIndex));
        // GMP 1.1.2: the unit with the ruler switches yards ↔ metres / inches ↔ mm (ChangeDistanceUnit / ChangeLengthUnit)
        rows.Add(ToolRow.Input("shootdist", S("Sg_ShootDistance"), vm.ShootDistanceText, vm.DistanceUnit, ruler: ("unit:dist", S("Field_ChangeUnit"))));
        rows.Add(ToolRow.Input("refdist", S("Sg_ReferenceDistance"), vm.RefDistanceText, vm.LengthUnit, tip: S("Sg_HintRef1"), readOnly: !vm.HasPicture,
            ruler: ("unit:length", S("Field_ChangeUnit"))));
        rows.Add(ToolRow.Select("darken", S("Sg_Darken"), ShotGroupViewModel.DarkenSteps, vm.DarkenIndex));
        rows.Add(ToolRow.Heading(S("Sg_Groups")));
        rows.Add(ToolRow.Select("group", S("Sg_Groups"), vm.GroupNames, vm.GroupIndex));
        rows.Add(ToolRow.Button(S("Sg_AddGroup"), "addgroup"));
        if (vm.Group != null)
        {
            rows.Add(ToolRow.Button(S("Sg_DeleteGroup"), "delgroup"));
            rows.Add(ToolRow.Input("groupname", Strings.Format("Sg_GroupName", vm.GroupIndex + 1), vm.GroupName));
        }
        rows.Add(ToolRow.Tabs("mode", [S("Sg_ModeShots"), S("Sg_ModePoa"), S("Sg_ModeRef")], vm.IsPoaMode ? 1 : vm.IsReferenceMode ? 2 : 0));
        rows.Add(ToolRow.Heading(S("Sg_Options")));
        rows.Add(ToolRow.Check("o-poa", S("Sg_OptPoa"), vm.ShowPoa));
        rows.Add(ToolRow.Check("o-sd1", S("Sg_OptSd1"), vm.ShowSd1));
        rows.Add(ToolRow.Check("o-sd2", S("Sg_OptSd2"), vm.ShowSd2));
        rows.Add(ToolRow.Check("o-sd3", S("Sg_OptSd3"), vm.ShowSd3));
        rows.Add(ToolRow.Check("o-es", S("Sg_OptEs"), vm.ShowEs));
        rows.Add(ToolRow.Check("o-size", S("Sg_OptSize"), vm.ShowSizeRect));
        rows.Add(ToolRow.Check("o-flyer", S("Sg_OptFlyer"), vm.ShowFlyerTendency));
        rows.Add(ToolRow.Check("o-caption", S("Sg_OptCaption"), vm.ShowPointCaption));
        rows.Add(ToolRow.Check("o-stats", S("Sg_OptStats"), vm.ShowStatsText));
        rows.Add(ToolRow.Heading(S("Sg_Shots")));
        rows.Add(ToolRow.Table("points", null, vm.PointRows.Select(r => (IReadOnlyList<string>)[r.Text]).ToList(), pick: true,
            selected: vm.PointIndex >= 0 ? vm.PointIndex : null));
        if (vm.HasPoint)
        {
            rows.Add(ToolRow.Check("flyer", S("Sg_Flyer"), vm.PointFlyer));
            rows.Add(ToolRow.Select("score", S("Sg_Scoring"), ShotGroupViewModel.ScoreNames, Math.Max(0, vm.PointScoreIndex)));
            rows.Add(ToolRow.Button(S("Sg_Delete"), "delpoint"));
        }
        rows.Add(ToolRow.Info(S("Sg_Scoring"), vm.ScoreText));
        rows.Add(ToolRow.Heading(S("Sg_Notes")));
        rows.Add(ToolRow.Table("notes", null, vm.NoteRows.Select(r => (IReadOnlyList<string>)[r]).ToList(), pick: true,
            selected: vm.NoteIndex >= 0 ? vm.NoteIndex : null));
        if (vm.Group != null) rows.Add(ToolRow.Button(S("Sg_AddNote"), "addnote"));
        if (vm.NoteIndex >= 0 && vm.NoteIndex < vm.NoteRows.Count)
        {
            rows.Add(ToolRow.Button(S("Sg_EditNoteButton"), "editnote"));
            rows.Add(ToolRow.Button(S("Sg_Delete"), "delnote"));
        }
        rows.Add(ToolRow.Heading(S("Sg_Statistics")));
        rows.Add(ToolRow.Table("stats", null, vm.StatRows.Select(r => (IReadOnlyList<string>)[r.Caption, r.Length, r.Moa, r.Mil]).ToList()));
        return rows;
    }

    static readonly IReadOnlyList<string> Fonts = ["System", "Serif", "Sans-serif", "Monospace"];

    /// <summary>GMP's ShotNoteEditWindow: the text, the pragma list with Insert, and the options.</summary>
    internal static List<ToolRow> NoteRows(ShotNote n, IReadOnlyList<string> pragmas, int pragma)
    {
        var font = Math.Max(0, Fonts.ToList().IndexOf(n.TextFont));
        return
        [
            ToolRow.TextArea("n-text", S("Sg_Notes"), n.Text),
            ToolRow.Select("n-pragma", "~~…~~", pragmas, pragma),
            ToolRow.Button(S("Sg_InsertPragma"), "insertpragma"),
            ToolRow.Heading(S("Sg_Options")),
            ToolRow.Input("n-size", S("Sg_NoteFontSize"), F(n.TextSize), "pt"),
            ToolRow.Select("n-font", S("Sg_NoteFont"), Fonts, font),
            ToolRow.Input("n-fore", S("Sg_NoteTextColour"), n.ForeColor),
            ToolRow.Input("n-back", S("Sg_NoteBackColour"), n.BackColor),
            ToolRow.Input("n-bordercolor", S("Sg_NoteBorderColour"), n.BorderColor),
            ToolRow.Input("n-border", S("Sg_NoteBorder"), n.Border.ToString(Inv), "px"),
            ToolRow.Input("n-alpha", S("Sg_NoteOpacity"), F(Math.Round(n.Alpha * 100)), "%"),
        ];
    }

    /// <summary>GMP's ShotGroupWindow has no button row: its commands sit in the File / Edit menus (<see cref="Menus"/>); the
    /// question's and the note editor's buttons are the only footer.</summary>
    public IReadOnlyList<ToolAction> Actions()
    {
        if (_question is { } q) return [.. q.Choices, new("no", S("Sg_Back"))];
        if (_note != null) return [new("n-ok", "OK", true), new("n-cancel", S("Cancel"))];
        return [];
    }

    /// <summary>GMP's menu bar (ShotGroupWindow.axaml) in its order with its gestures (Ctrl+O / S / Z / V, Cmd on a Mac), enabled by
    /// HasPicture / HasPoint / CanUndo as GMP's items are; hidden while the question or the note editor shows. Paste picture and Fit
    /// picture to window are run by the page (ToolAction.Page: js/shotgroups.js = ShotGroupWindow.PasteAsync over the browser's
    /// clipboard and ShotGroupView.Fit on the view box); the Delete key stays the target's.</summary>
    public IReadOnlyCollection<string> Uploads => ["open", "loadpic"];

    public IReadOnlyList<ToolMenu>? Menus
    {
        get
        {
            if (_question != null || _note != null) return null;
            var pic = _vm.HasPicture;
            return
            [
                new(Menu("Menu_File"),
                [
                    new("new", S("Cmd_New")),
                    new("open", S("Cmd_Open"), Upload: ".shotgroup,.xml", Key: "Ctrl+O"),
                    new("loadpic", S("Sg_LoadPicture"), Upload: "image/*"),
                    ToolAction.Separator,
                    new("save", S("Cmd_Save"), Key: "Ctrl+S"),
                    new("saveas", S("Cmd_SaveAs")),
                    new("savepic", S("Sg_SavePicture"), Enabled: pic, Picture: pic ? Svg() : null, Scale: 1),
                    ToolAction.Separator,
                    new("close", S("Sg_Close")),
                ]),
                new(Menu("Menu_Edit"),
                [
                    new("undo", S("Cmd_Undo"), Enabled: _vm.CanUndo, Key: "Ctrl+Z"),
                    new("paste", S("Sg_PastePicture"), Key: "Ctrl+V", Page: true),
                    new("delpoint", S("Sg_DeletePoint"), Enabled: _vm.HasPoint),
                    ToolAction.Separator,
                    new("rotl", S("Sg_RotateLeft"), Enabled: pic),
                    new("rotr", S("Sg_RotateRight"), Enabled: pic),
                    new("fit", S("Sg_Fit"), Enabled: pic, Page: true),
                ]),
            ];
        }
    }

    /// <summary>A menu header without Avalonia's access-key underscore ("_File").</summary>
    static string Menu(string key) => S(key).Replace("_", "");

    // ---- inputs -------------------------------------------------------------------------------------------------------

    public void Set(string key, ToolInput input)
    {
        if (_question != null) return;
        if (_note is { } n) { (_note, _pragma) = SetNote(n, _pragmas, _pragma, key, input); return; }
        Set(_vm, key, input);
    }

    /// <summary>GMP 1.1.2's click on a distance's unit, the window's and the tab's: only the display changes,
    /// kept in the shared ShotGroupPrefs; the caller writes the prefs. False: not a unit action.</summary>
    internal static bool Unit(ShotGroupViewModel vm, string action)
    {
        switch (action)
        {
            case "unit:dist": vm.ChangeDistanceUnitCommand.Execute(null); return true;
            case "unit:length": vm.ChangeLengthUnitCommand.Execute(null); return true;
            default: return false;
        }
    }

    /// <summary>One of GMP's panel inputs into the view model (the tab uses it too).</summary>
    internal static void Set(ShotGroupViewModel vm, string key, ToolInput input)
    {
        switch (key)
        {
            case "sheet" when input.Choice is { } i: vm.SheetSelection = i; break;
            case "shootdist": vm.ShootDistanceText = input.Text ?? ""; break;
            case "refdist": vm.RefDistanceText = input.Text ?? ""; break;
            case "darken" when input.Choice is { } i: vm.DarkenIndex = i; break;
            case "group" when input.Choice is { } i: vm.GroupSelection = i; break;
            case "groupname": vm.GroupName = input.Text ?? ""; break;
            case "mode" when input.Choice is { } i:
                if (i == 1) vm.IsPoaMode = true; else if (i == 2) vm.IsReferenceMode = true; else vm.IsShotsMode = true;
                break;
            case "o-poa": vm.ShowPoa = input.Checked ?? vm.ShowPoa; break;
            case "o-sd1": vm.ShowSd1 = input.Checked ?? vm.ShowSd1; break;
            case "o-sd2": vm.ShowSd2 = input.Checked ?? vm.ShowSd2; break;
            case "o-sd3": vm.ShowSd3 = input.Checked ?? vm.ShowSd3; break;
            case "o-es": vm.ShowEs = input.Checked ?? vm.ShowEs; break;
            case "o-size": vm.ShowSizeRect = input.Checked ?? vm.ShowSizeRect; break;
            case "o-flyer": vm.ShowFlyerTendency = input.Checked ?? vm.ShowFlyerTendency; break;
            case "o-caption": vm.ShowPointCaption = input.Checked ?? vm.ShowPointCaption; break;
            case "o-stats": vm.ShowStatsText = input.Checked ?? vm.ShowStatsText; break;
            case "points" when input.Choice is { } i: vm.PointSelection = i; break;
            case "flyer": vm.PointFlyer = input.Checked ?? vm.PointFlyer; break;
            case "score" when input.Choice is { } i: vm.PointScoreIndex = i; break;
            case "notes" when input.Choice is { } i: vm.NoteSelection = i; break;
            case "pic" when input.Text is { } msg: Picture(vm, msg); break;
        }
    }

    /// <summary>The page's pointer work on the target, as GMP's ShotGroupView calls the view model: a click adds a shot
    /// or sets the reference / POA, a click on a shot selects it, a drag moves a shot, a reference end, the stats box
    /// (a corner resizes it) or a note (a corner resizes it) in one undo step, Ctrl+wheel scales the shot markers.
    /// Coordinates are normalised to the picture.</summary>
    internal static void Picture(ShotGroupViewModel vm, string msg)
    {
        var a = msg.Split(':');
        try
        {
            double D(int i) => Math.Clamp(double.Parse(a[i], Inv), -1, 2);
            int I(int i) => int.Parse(a[i], Inv);
            switch (a[0])
            {
                case "click": vm.Click(Math.Clamp(D(1), 0, 1), Math.Clamp(D(2), 0, 1)); break;
                case "select": vm.Select(I(1), I(2)); break;
                case "selnote": vm.NoteSelection = I(1); break;
                case "pointsize": vm.ScalePointSize(Math.Clamp(double.Parse(a[1], Inv), 0.5, 2)); break;
                case "point":
                {
                    var (g, i) = (I(1), I(2));
                    if (g != vm.GroupIndex || i != vm.PointIndex) vm.Select(g, i);
                    if (vm.Point is null) return;
                    vm.BeginDrag();
                    vm.MovePoint(i, D(3), D(4));
                    vm.EndDrag();
                    break;
                }
                case "ref" when vm.HasPicture:
                    vm.BeginDrag();
                    vm.MoveReferencePoint(I(1), D(2), D(3));
                    vm.EndDrag();
                    break;
                case "stats" when vm.Group != null:
                    vm.BeginDrag();
                    vm.MoveStatsBox(D(1), D(2));
                    vm.EndDrag();
                    break;
                case "statsize" when vm.Group != null:
                    vm.BeginDrag();
                    vm.ResizeStatsBox(double.Parse(a[1], Inv), D(2), D(3));
                    vm.EndDrag();
                    break;
                case "note" when vm.Group is { } g && I(1) >= 0 && I(1) < g.Notes.Count:
                    vm.BeginDrag();
                    vm.MoveNote(I(1), D(2), D(3));
                    vm.EndDrag();
                    break;
                case "notesize" when vm.Group is { } g && I(1) >= 0 && I(1) < g.Notes.Count:
                    vm.BeginDrag();
                    vm.ResizeNote(I(1), Math.Clamp(I(2), 0, 3), D(3), D(4));
                    vm.EndDrag();
                    break;
            }
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            throw new ToolError("The picture sent something the window does not understand.");
        }
    }

    /// <summary>One of the Edit Note window's inputs: the note as edited and the chosen pragma.</summary>
    internal static (ShotNote Note, int Pragma) SetNote(ShotNote n, IReadOnlyList<string> pragmas, int pragma, string key, ToolInput input)
    {
        var text = (input.Text ?? "").Trim();
        switch (key)
        {
            case "n-text": n = n with { Text = input.Text ?? "" }; break;
            case "n-pragma" when input.Choice is { } i && i >= 0 && i < pragmas.Count: pragma = i; break;
            case "n-size": n = n with { TextSize = Number(text, 1, 400) }; break;
            case "n-font" when input.Choice is { } i && i >= 0 && i < Fonts.Count: n = n with { TextFont = Fonts[i] }; break;
            case "n-fore": n = n with { ForeColor = Colour(text) }; break;
            case "n-back": n = n with { BackColor = Colour(text) }; break;
            case "n-bordercolor": n = n with { BorderColor = Colour(text) }; break;
            case "n-border": n = n with { Border = (int)Math.Round(Number(text, 0, 100)) }; break;
            case "n-alpha": n = n with { Alpha = Number(text, 0, 100) / 100 }; break;
        }
        return (n, pragma);
    }

    /// <summary>The Insert pragma button: the chosen ~~pragma~~ appended to the text.</summary>
    internal static ShotNote InsertPragma(ShotNote note, IReadOnlyList<string> pragmas, int pragma) =>
        note with { Text = note.Text + pragmas[Math.Clamp(pragma, 0, pragmas.Count - 1)] };

    static double Number(string text, double lo, double hi) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, Inv, out var v) && double.IsFinite(v) ? Math.Clamp(v, lo, hi) : throw new ToolError($"\"{text}\" is not a number.");

    static string Colour(string text)
    {
        var t = text.StartsWith('#') ? text : "#" + text;
        return t.Length is 7 or 9 && t.Skip(1).All(Uri.IsHexDigit) ? t.ToLowerInvariant() : throw new ToolError($"\"{text}\" is not a colour (#rrggbb).");
    }

    // ---- actions ------------------------------------------------------------------------------------------------------

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        if (_question != null)
        {
            if (action is not ("q-save" or "q-discard" or "no")) return ToolResult.Stay;
            _question = null;
            var (pending, pendingData) = (_pending, _pendingData);
            _pending = _pendingData = null;
            if (action == "no" || pending is null) return ToolResult.Stay;
            _answer = action == "q-save" ? SaveChoice.Save : SaveChoice.Discard;
            return await DoAsync(pending, pendingData);
        }
        if (_note is { } note)
        {
            switch (action)
            {
                case "n-ok":
                {
                    var (pending, pendingData) = (_pending, _pendingData);
                    _pending = _pendingData = null;
                    _noteAnswer = note;
                    _note = null;
                    return pending is null ? ToolResult.Stay : await DoAsync(pending, pendingData);
                }
                case "n-cancel":
                    _note = null;
                    _pending = _pendingData = null;
                    return ToolResult.Stay;
                case "insertpragma":
                    _note = InsertPragma(note, _pragmas, _pragma);
                    return ToolResult.Stay;
                default:
                    return ToolResult.Stay;
            }
        }

        var vm = _vm;
        var result = ToolResult.Stay;
        if (Unit(vm, action)) { _app.Prefs.Save(); return result; }
        switch (action)
        {
            case "new": await vm.NewCommand.ExecuteAsync(null); break;
            case "open" when data != null:
                data = Keep(data);
                _d.NextShotGroupPath = data;
                await vm.OpenCommand.ExecuteAsync(null);
                break;
            case "loadpic" when data != null:
                _d.NextPicturePath = Keep(data);
                await vm.LoadPictureCommand.ExecuteAsync(null);
                break;
            case "save":
            case "saveas":
                await (action == "save" ? vm.SaveCommand : vm.SaveAsCommand).ExecuteAsync(null);
                if (!vm.Modified && vm.Path is { } p && File.Exists(p))
                        result = new ToolResult(Download: new ToolFile(Path.GetFileName(p), await File.ReadAllTextAsync(p), "application/xml"));
                break;
            case "savepic" when data != null:
                result = await SavePictureAsync(data);
                break;
            case "undo": vm.UndoCommand.Execute(null); break;
            case "rotl": vm.RotateLeftCommand.Execute(null); break;
            case "rotr": vm.RotateRightCommand.Execute(null); break;
            case "addgroup": vm.AddGroupCommand.Execute(null); break;
            case "delgroup": vm.DeleteGroupCommand.Execute(null); break;
            case "delpoint": vm.DeletePointCommand.Execute(null); break;
            case "addnote": await vm.AddNoteCommand.ExecuteAsync(null); break;
            case "editnote": await vm.EditNoteCommand.ExecuteAsync(null); break;
            case "editnoteat" when int.TryParse(data, NumberStyles.Integer, Inv, out var i) && vm.Group is { } g && i >= 0 && i < g.Notes.Count:
                await vm.EditNoteAtAsync(i);
                break;
            case "delnote": vm.DeleteNoteCommand.Execute(null); break;
            case "close":
                if (await vm.CanCloseAsync()) return new ToolResult(Close: true);
                break;
        }
        if (_question != null || _note != null)
        {
            _pending = action;
            _pendingData = data;
            return ToolResult.Stay;
        }
        _answer = null;
        _noteAnswer = null;
        if (_d.Notices.Count > 0)
        {
            result = result with { Message = string.Join("\n", _d.Notices) };
            _d.Notices.Clear();
        }
        return result;
    }

    /// <summary>An upload copied into the dialog's folder: the host deletes its file when the action returns, and an
    /// action a question interrupted runs again later.</summary>
    string Keep(string path)
    {
        if (Path.GetDirectoryName(path) == _tmp) return path;
        Directory.CreateDirectory(_tmp);
        var kept = Path.Combine(_tmp, Path.GetFileName(path));
        File.Copy(path, kept, true);
        return kept;
    }

    /// <summary>Save shot group picture..: the page's PNG of the SVG goes through GMP's command (the file name is
    /// GMP's) and comes back as a download.</summary>
    async Task<ToolResult> SavePictureAsync(string dataUrl)
    {
        var comma = dataUrl.IndexOf(',');
        if (comma < 0) throw new ToolError("The page sent no picture.");
        _png = Convert.FromBase64String(dataUrl[(comma + 1)..]);
        _pictureFile = null;
        try { await _vm.SavePictureCommand.ExecuteAsync(null); }
        finally { _png = null; }
        if (_pictureFile is { } f && File.Exists(f))
            return new ToolResult(Download: new ToolFile(Path.GetFileName(f), Convert.ToBase64String(await File.ReadAllBytesAsync(f)), "image/png", Base64: true));
        return ToolResult.Stay;
    }

    public void Close()
    {
        if (_picToken != null) Pictures.TryRemove(_picToken, out _);
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- the target as SVG (GMP's ShotGroupView.Draw) -------------------------------------------------------------------

    static string E(string s) => System.Security.SecurityElement.Escape(s) ?? "";

    /// <summary>The served picture follows the sheet's: a new token for a new picture.</summary>
    void ShowPicture(ShotGroupPicture pic)
    {
        if (ReferenceEquals(_picShown, pic)) return;
        if (_picToken != null) Pictures.TryRemove(_picToken, out _);
        _picToken = Guid.NewGuid().ToString("N");
        Pictures[_picToken] = pic;
        _picShown = pic;
    }

    /// <summary>Everything in picture pixels, like GMP's saved picture: one "screen pixel" is max(w, h) / 1000 picture
    /// pixels, so lines and text keep their weight whatever the picture's size. Elements the page can grab carry data
    /// attributes; the grab squares are hidden until hovered (opacity 0, the stylesheet shows them).</summary>
    string Svg()
    {
        if (_vm.Sheet.Picture is { } pic) ShowPicture(pic);
        return Svg(_vm, $"/api/shotgroups/picture/{_picToken}");
    }

    /// <summary>GMP's hint bar over the top of the target (ShotGroupView.Render: a black 60 % band with the hint in white,
    /// shown while the sheet's quick help is on or no picture is loaded); the page lays it over the target box.</summary>
    internal static string HintBar(ShotGroupViewModel vm) =>
        vm.Sheet.ShowQuickHelp || vm.Sheet.Picture is null ? $"<div class=\"sghint\">{E(vm.Hint)}</div>" : "";

    /// <summary>The target of a view model, its picture at the given URL (the tab serves it from the load).</summary>
    internal static string Svg(ShotGroupViewModel vm, string href)
    {
        var s = vm.Sheet;
        if (s.Picture is not { } pic)
            return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 800 500\" width=\"800\" height=\"500\" data-shots=\"800 500\">"
                 + $"<rect width=\"800\" height=\"500\" fill=\"{ShotGroup.FieldColor}\"/></svg>";
        int W = pic.Width, H = pic.Height;
        double px = Math.Max(1, Math.Max(W, H) / 1000.0), lw = 1.5 * px, fs = 12 * px * StatScale(s);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {W} {H}\" width=\"{W}\" height=\"{H}\" data-shots=\"{W} {H}\" data-px=\"{F(px)}\" font-family=\"system-ui, -apple-system, 'Segoe UI', sans-serif\">");
        sb.Append($"<rect width=\"{W}\" height=\"{H}\" fill=\"{ShotGroup.FieldColor}\"/>");
        sb.Append($"<image href=\"{E(href)}\" width=\"{W}\" height=\"{H}\" preserveAspectRatio=\"none\"/>");
        if (s.DarkenImageAlpha > 0) sb.Append($"<rect width=\"{W}\" height=\"{H}\" fill=\"#000000\" fill-opacity=\"{F(Sane(s.DarkenImageAlpha, 0, 1, 0))}\"/>");

        // the selected group's reference distance: a dashed line between the two points, grabbable ends
        var rf = s.ReferenceOf(vm.Group);
        if (rf.X1 != rf.X2 || rf.Y1 != rf.Y2)
        {
            double ax = rf.X1 * W, ay = rf.Y1 * H, bx = rf.X2 * W, by = rf.Y2 * H;
            sb.Append($"<line x1=\"{F(ax)}\" y1=\"{F(ay)}\" x2=\"{F(bx)}\" y2=\"{F(by)}\" stroke=\"#ffffff\" stroke-width=\"{F(lw)}\" stroke-dasharray=\"{F(4 * lw)} {F(3 * lw)}\"/>");
            var which = 0;
            foreach (var (x, y) in new[] { (ax, ay), (bx, by) })
            {
                sb.Append($"<g data-refpt=\"{which++}\" data-at=\"{F(x)} {F(y)}\">");
                sb.Append($"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"{F(4 * px)}\" fill=\"none\" stroke=\"#ffffff\" stroke-width=\"{F(lw)}\"/>");
                sb.Append($"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"{F(7 * px)}\" fill=\"#000000\" fill-opacity=\"0\"/>");
                Grab(sb, x, y, px, null);
                sb.Append("</g>");
            }
            if (rf.DistanceMm > 0)
                sb.Append($"<text x=\"{F((ax + bx) / 2)}\" y=\"{F((ay + by) / 2 - 3 * px)}\" text-anchor=\"middle\" fill=\"#ffffff\" font-size=\"{F(fs)}\">{E(vm.Length(rf.DistanceMm))}</text>");
        }

        var hits = new StringBuilder();      // the shots' hit circles, other groups first, the selected group on top
        var selectedHits = new StringBuilder();
        for (var gi = 0; gi < s.Groups.Count; gi++)
        {
            var g = s.Groups[gi];
            var selected = gi == vm.GroupIndex;
            var r = Radius(s, g);
            var st = ShotGroupStats.Of(s, g);
            if (st != null) Analysis(sb, g, st, lw, fs);
            for (var i = 0; i < g.Points.Count; i++)
            {
                var p = g.Points[i];
                double cx = p.X * W, cy = p.Y * H;
                var isSel = selected && i == vm.PointIndex;
                if (p.PointOfAim && !g.ShowPoa && !isSel) continue;
                sb.Append($"<g data-vis=\"p:{gi}:{i}\">");
                if (p.PointOfAim)
                {
                    var poa = $"stroke=\"{ShotGroup.PoaColor}\" stroke-width=\"{F(lw * 1.5)}\"";
                    sb.Append($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(r)}\" fill=\"none\" {poa}/>");
                    sb.Append($"<line x1=\"{F(cx - r * 1.6)}\" y1=\"{F(cy)}\" x2=\"{F(cx + r * 1.6)}\" y2=\"{F(cy)}\" {poa}/>");
                    sb.Append($"<line x1=\"{F(cx)}\" y1=\"{F(cy - r * 1.6)}\" x2=\"{F(cx)}\" y2=\"{F(cy + r * 1.6)}\" {poa}/>");
                }
                else
                {
                    var hex = p.Flyer ? ShotGroup.FlyerColor : p.ForeColor;
                    sb.Append($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(r)}\" fill=\"{E(hex)}\" fill-opacity=\"0.55\" stroke=\"{E(hex)}\" stroke-width=\"{F(lw)}\"/>");
                    if (g.ShowPointCaption && p.Caption.Length > 0)
                        sb.Append($"<text x=\"{F(cx)}\" y=\"{F(cy)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{E(g.ForeColor)}\" font-size=\"{F(Math.Max(fs * 0.8, r))}\">{E(p.Caption)}</text>");
                }
                if (isSel) sb.Append($"<circle cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(r + 3 * px)}\" fill=\"none\" stroke=\"#ffffff\" stroke-width=\"{F(lw * 1.5)}\"/>");
                sb.Append("</g>");
                (selected ? selectedHits : hits).Append($"<circle data-point=\"{gi}:{i}\" data-at=\"{F(cx)} {F(cy)}\" cx=\"{F(cx)}\" cy=\"{F(cy)}\" r=\"{F(Math.Max(r, 6 * px))}\" fill=\"#000000\" fill-opacity=\"0\"/>");
            }
            if (st != null && g.ShowStatsText) StatsBox(vm, sb, g, s, W, H, 12 * px * StatScale(s, g), lw, px, selected);
            for (var i = 0; i < g.Notes.Count; i++) Note(vm, sb, g, g.Notes[i], gi, i, W, H, px, selected);
        }
        sb.Append(hits).Append(selectedHits);
        sb.Append("</svg>");
        return sb.ToString();
    }

    static double Radius(ShotGroupSheet s, ShotGroup? g)
    {
        double big = Math.Max(s.Picture!.Width, s.Picture.Height), mm = s.MmPerPixelOf(g);
        return Sane(mm > 0 ? s.PointSize / 2 / mm : big * 0.006, 0.5, Math.Max(0.5, big), big * 0.006);
    }

    static void Analysis(StringBuilder sb, ShotGroup g, ShotGroupStats st, double lw, double fs)
    {
        var color = E(g.Color);
        if (g.ShowSizeRect && st.Count > 1)
            sb.Append($"<rect x=\"{F(st.MinX)}\" y=\"{F(st.MinY)}\" width=\"{F(st.WidthPx)}\" height=\"{F(st.HeightPx)}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"{F(lw)}\" stroke-dasharray=\"{F(3 * lw)} {F(3 * lw)}\"/>");
        foreach (var (on, k) in new[] { (g.ShowSd1, 1), (g.ShowSd2, 2), (g.ShowSd3, 3) })
        {
            if (!on || st.SdPx <= 0) continue;
            sb.Append($"<circle cx=\"{F(st.CenterX)}\" cy=\"{F(st.CenterY)}\" r=\"{F(st.SdPx * k)}\" fill=\"none\" stroke=\"{ShotGroup.SdColor}\" stroke-width=\"{F(lw)}\"/>");
            sb.Append($"<text x=\"{F(st.CenterX)}\" y=\"{F(st.CenterY - st.SdPx * k - fs * 0.25)}\" text-anchor=\"middle\" fill=\"{ShotGroup.SdColor}\" font-size=\"{F(fs * 0.8)}\">{k}SD</text>");
        }
        if (g.ShowEs && st.Count > 1)
        {
            var (ax, ay) = st.Hits[st.EsA];
            var (bx, by) = st.Hits[st.EsB];
            sb.Append($"<line x1=\"{F(ax)}\" y1=\"{F(ay)}\" x2=\"{F(bx)}\" y2=\"{F(by)}\" stroke=\"{ShotGroup.EsColor}\" stroke-width=\"{F(lw)}\"/>");
        }
        if (g.ShowFlyerTendency && st.MeanRadiusPx > 0)
        {
            var rf = st.MeanRadiusPx * Math.PI / 2;
            sb.Append($"<circle cx=\"{F(st.CenterX)}\" cy=\"{F(st.CenterY)}\" r=\"{F(rf)}\" fill=\"none\" stroke=\"{ShotGroup.FlyerColor}\" stroke-width=\"{F(lw)}\" stroke-dasharray=\"{F(2 * lw)} {F(3 * lw)}\"/>");
        }
        var arm = 6 * lw;
        sb.Append($"<line x1=\"{F(st.CenterX - arm)}\" y1=\"{F(st.CenterY)}\" x2=\"{F(st.CenterX + arm)}\" y2=\"{F(st.CenterY)}\" stroke=\"{color}\" stroke-width=\"{F(lw)}\"/>");
        sb.Append($"<line x1=\"{F(st.CenterX)}\" y1=\"{F(st.CenterY - arm)}\" x2=\"{F(st.CenterX)}\" y2=\"{F(st.CenterY + arm)}\" stroke=\"{color}\" stroke-width=\"{F(lw)}\"/>");
    }

    /// <summary>GMP's stats box: the group name bold, then the rows in four columns (caption left in the group's colour,
    /// values right-aligned, white) on a dark box in the group's colour. Text widths are estimated (no font metrics
    /// on the server), so the box is as wide as GMP's give or take a letter.</summary>
    static void StatsBox(ShotGroupViewModel vm, StringBuilder sb, ShotGroup g, ShotGroupSheet s, int W, int H, double fs, double lw, double px, bool selected)
    {
        var rows = vm.RowsOf(g).Select(r => new[] { r.Caption, r.Length, r.Moa, r.Mil }).ToList();
        var widths = new double[4];
        foreach (var row in rows)
            for (var i = 0; i < 4; i++) widths[i] = Math.Max(widths[i], TextWidth(row[i], fs));
        double rowH = fs * 1.25, pad = fs * 0.5;
        var w = Math.Max(TextWidth(g.Name, fs) * 1.05, widths.Sum() + pad * 3) + pad * 2;
        var h = rowH * (rows.Count + 1) + pad * 2;
        double x = Sane(g.StatsTextLeft, -1, 2, 0) * W, y = Sane(g.StatsTextTop, -1, 2, 0) * H;
        var color = E(g.Color);
        sb.Append(selected ? $"<g data-stats=\"{F(x)} {F(y)} {F(w)} {F(h)} {F(StatScale(s, g))}\">" : "<g>");
        sb.Append($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"#000000\" fill-opacity=\"0.65\" stroke=\"{color}\" stroke-width=\"{F(lw)}\"/>");
        sb.Append($"<text x=\"{F(x + pad)}\" y=\"{F(y + pad)}\" dominant-baseline=\"text-before-edge\" font-weight=\"bold\" fill=\"{color}\" font-size=\"{F(fs)}\">{E(g.Name)}</text>");
        for (var r = 0; r < rows.Count; r++)
        {
            var cx = x + pad;
            var cy = y + pad + rowH * (r + 1);
            for (var i = 0; i < 4; i++)
            {
                var t = rows[r][i];
                if (t.Length > 0)
                    sb.Append(i == 0
                        ? $"<text x=\"{F(cx)}\" y=\"{F(cy)}\" dominant-baseline=\"text-before-edge\" fill=\"{color}\" font-size=\"{F(fs)}\">{E(t)}</text>"
                        : $"<text x=\"{F(cx + widths[i])}\" y=\"{F(cy)}\" dominant-baseline=\"text-before-edge\" text-anchor=\"end\" fill=\"#ffffff\" font-size=\"{F(fs)}\">{E(t)}</text>");
                cx += widths[i] + pad;
            }
        }
        if (selected) Corners(sb, x, y, w, h, px, "data-statscorner");
        sb.Append("</g>");
    }

    static readonly Dictionary<string, string> NoteFonts = new() { ["Serif"] = "serif", ["Sans-serif"] = "sans-serif", ["Monospace"] = "monospace" };

    static void Note(ShotGroupViewModel vm, StringBuilder sb, ShotGroup g, ShotNote n, int gi, int i, int W, int H, double px, bool selected)
    {
        double x = n.X * W, y = n.Y * H, w = Math.Max(1, n.W * W), h = Math.Max(1, n.H * H);
        var ts = Sane(n.TextSize, 1, 400, 12) * px;
        var id = $"sgn{gi}-{i}-" + Guid.NewGuid().ToString("N")[..8];   // ids of this picture's own: two pictures share a page
        sb.Append(selected ? $"<g data-note=\"{i}\" data-box=\"{F(x)} {F(y)} {F(w)} {F(h)}\">" : "<g>");
        sb.Append($"<clipPath id=\"{id}\"><rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\"/></clipPath>");
        sb.Append($"<rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" fill=\"{E(n.BackColor)}\" fill-opacity=\"{F(Sane(n.Alpha, 0, 1, 1))}\"");
        if (n.Border > 0) sb.Append($" stroke=\"{E(n.BorderColor)}\" stroke-width=\"{F(Math.Min(n.Border, 100) * px)}\"");
        sb.Append("/>");
        var font = NoteFonts.TryGetValue(n.TextFont, out var f) ? $" font-family=\"{f}\"" : n.TextFont is "System" or "" ? "" : $" font-family=\"{E(n.TextFont)}\"";
        var lineH = ts * 1.2;
        var lines = Wrap(vm.NoteText(g, n), ts, Math.Max(1, w - 8 * px));
        var fit = Math.Max(0, (int)Math.Floor(Math.Max(1, h - 4 * px) / lineH));
        sb.Append($"<g clip-path=\"url(#{id})\" fill=\"{E(n.ForeColor)}\" font-size=\"{F(ts)}\"{font}>");
        for (var k = 0; k < Math.Min(lines.Count, fit); k++)
            sb.Append($"<text x=\"{F(x + 4 * px)}\" y=\"{F(y + 2 * px + k * lineH)}\" dominant-baseline=\"text-before-edge\" xml:space=\"preserve\">{E(lines[k])}</text>");
        sb.Append("</g>");
        if (selected) Corners(sb, x, y, w, h, px, $"data-notecorner", i);
        sb.Append("</g>");
    }

    /// <summary>The four corner grabs: 0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left (GMP's order).</summary>
    static void Corners(StringBuilder sb, double x, double y, double w, double h, double px, string attr, int? index = null)
    {
        var c = 0;
        foreach (var (cx, cy) in new[] { (x, y), (x + w, y), (x + w, y + h), (x, y + h) })
            Grab(sb, cx, cy, px, $"{attr}=\"{(index is { } i ? i + ":" : "")}{c++}\"");
    }

    static void Grab(StringBuilder sb, double x, double y, double px, string? attr) =>
        sb.Append($"<rect class=\"grab\" {attr} x=\"{F(x - 4 * px)}\" y=\"{F(y - 4 * px)}\" width=\"{F(8 * px)}\" height=\"{F(8 * px)}\" fill=\"#ffffff\" stroke=\"#000000\" stroke-width=\"{F(px)}\" opacity=\"0\"/>");

    /// <summary>A text's width in a proportional font, estimated per character.</summary>
    internal static double TextWidth(string s, double fs) => s.Sum(ch => ch switch
    {
        ' ' => 0.28, 'i' or 'l' or 'j' or 't' or 'f' or 'r' or 'I' or '.' or ',' or ':' or '\'' or '(' or ')' or '/' or '|' => 0.3,
        'm' or 'w' or 'M' or 'W' => 0.85, _ when char.IsUpper(ch) => 0.68, _ when char.IsDigit(ch) => 0.56, _ => 0.54,
    }) * fs;

    /// <summary>Lines of a note's text: its own line breaks, then words wrapped to the width.</summary>
    static List<string> Wrap(string text, double fs, double width)
    {
        var lines = new List<string>();
        foreach (var para in text.Replace("\r", "").Split('\n'))
        {
            var line = new StringBuilder();
            foreach (var word in para.Split(' '))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && TextWidth(next, fs) > width) { lines.Add(line.ToString()); line.Clear().Append(word); }
                else line.Clear().Append(next);
            }
            lines.Add(line.ToString());
        }
        return lines;
    }
}
