// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using GmpWeb.Features;

namespace GmpWeb;

/// <summary>Every /api route, in one place for the server (Program.cs) and the static build (GmpWeb.Static's router).</summary>
public static class ApiMap
{
    // GMP's texts the page shows outside its menus: the dialogs' ✕, the search boxes, the unit and lock buttons,
    // the report window's bar, the project tab, the database warning, the chart's axis buttons, the propellant chart's
    // alt text, the ladder's order button, the results tab and the measured-input states
    // texts newer than some GMP versions GMP Web may be pinned to: null (app.js's T falls back) until the pin has them
    static readonly string[] NewPageTexts = { "Web_OtherDevice",   // GMP 1.1.19
        "Web_DeleteRecovered", "Web_DeleteRecoveredAsk" };   // the Open list's Delete, GMP 1.1.20
    static readonly string[] PageTexts =
    {
        "Preview_Close", "Rd_Search", "Leak_DeleteYes", "Leak_DeleteConfirm", "Field_ChangeUnit", "Field_Unlock_Tip", "Report_Back", "Report_Forward", "Report_Home",
        "Help_Search", "Help_SearchNone", "Report_SavePdf", "Report_Print", "Help_CopyPage","Assist_Ps_Select", "Title_Project", "Db_Unavailable", "Chart_ByTravel", "Chart_ByTime", "Rd_PropellantChart",
        "PropChart_Model", "PropChart_TempDeviation", "Ladder_OrderToggle", "Tab_Results", "Cd_TabCartridge", "Cd_TabChamber", "Sg_Shots",
        "Field_Measure_Tip", "Field_Measure_TipEntered", "Field_Measure_TipVerified",
        // The grid colours' meanings (screen readers only); the page's own words in the GUI language
        "Field_Tone_Danger", "Field_Tone_Good", "Field_Tone_Dim", "Field_Tone_Muted", "Field_Tone_Derived",
        "Meas_Expand", "Meas_Collapse", "Cmd_New", "Group_caliber", "Group_projectile", "Group_propellant",
        "Web_ClipboardRefused", "Web_EmptyState", "Web_LoadsList", "Web_Open", "Web_Upload", "Web_SplitterTip", "Web_AllDiameters",
        "Web_DiameterNow", "Db_NoteTitle", "Db_NoteCaseVolume", "Db_AskCaseVolume", "Db_NoteProjectileLength", "Db_AskProjectileLength", "Db_Yes", "Db_No", "Db_DontShowWarning", "Web_Units", "Web_ReportDesign", "Web_Sort",
        "Web_NotOnWebYet", "Web_AddTab", "Web_TabTitle", "Web_TabItems", "Web_Mine", "Web_LoadsFolderMenu",
        "Web_StoredHere",
        // Open from this device's answer to a file that isn't a load
        "Error_NotALoad", "Web_SecCompact", "Web_SecCaliberGun", "Web_SecProjectilePropellant", "Web_Menu", "Web_Toolbar",
        // the toolbar's Model button's words and tip
        "Model_ButtonGordons", "Model_ButtonKolbe", "Model_TipGordons", "Model_TipKolbe",
        // the Model panel
        "Model_Panel", "Model_Interior", "Model_Gordons", "Model_NoteGordons", "Model_NoteKolbe", "Model_HeatLoss", "Model_HeatLossNote",
        "Model_CovolumeNote", "Model_CompareNote", "Model_On", "Model_Off", "Model_Footnote", "Chart_Bnp1Covolume", "Label_Bnp1Model",
        // the Model panel's "Kolbe powders…" button and its tip
        "Bnp1List_Open", "Bnp1List_Title",
        // the Model panel's "Model applies to" row and the tabs' "Kolbe" tag
        "Model_AppliesTo", "Model_AllTabs", "Model_ThisTab", "Model_TabTag",
        // the All tick of the caliber list's column filters
        "Db_FilterAll",
        // the load's picker's "Remember my settings" after the filters and its tip
        "Db_FilterRemember", "Db_FilterRememberTip",
        // the Preferred Arrangement window at start-up (its property panes: Panel_*)
        "Arrangement_Title", "Arrangement_Text", "Arrangement_Compact", "Arrangement_Expert", "Arrangement_Inputs",
        "Arrangement_Results", "Arrangement_Drawing", "Arrangement_Skip", "Arrangement_DontShow",
        // the results' standing caution and the tip of its ✕
        "Results_Caution", "Appendix_Close",
        // the toolbar drawing button's tip while the drawing pane's Chamber tab is picked (GMP 1.1.10, DrawingTip)
        "Drawing_Chamber",
        // the Measurement tab's collapse / expand all button (GMP 1.1.30, one button since 1.1.37)
        "Meas_CollapseAll", "Meas_ExpandAll",
    };

    // MenuModel.ToJson without texts (the page has them in texts, in the GUI language): parsed once, a JsonElement
    // serializes without reflection (the static build is trimmed)
    static readonly System.Text.Json.JsonElement Menus = System.Text.Json.JsonDocument.Parse(MenuModel.ToJson()).RootElement.Clone();

    // MenuModel.KeysOnly, the keys with no menu item (ToJson leaves them out): the Model panel's
    static readonly object[] KeysOnly = MenuModel.KeysOnly
        .Select(e => (object)new { key = e.Key, command = e.Command, gesture = e.Gesture, macGesture = e.MacGesture, bnp1 = e.Bnp1 }).ToArray();

    public static void MapAll(RouteGroupBuilder api, AppState st)
    {
        api.MapGet("/info", () => new
        {
            // the folder's name: no server path to the page; none in the browser, whose loads folder is its own storage
            loads = OperatingSystem.IsBrowser() ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(st.Opts.Loads))),
            loadsFolderMenu = LoadsFolder.Allowed(st),   // File ▸ Loads folder… is offered only on this computer
            dbAvailable = st.Db.Available,
            dbReason = st.Db.Reason,
            version = typeof(DocumentViewModel).Assembly.GetName().Version?.ToString(3),
            owner = "XquiziT Arms",
            // the Model panel's model, Compare and heat loss: GMP's Bnp1Startup.Available binds their keys (keysOnly)
            bnp1Available = Bnp1Startup.Available,
            bnp1Toolbar = Bnp1Startup.ToolbarShown,   // the toolbar's BNP1 toggle (shown again in GMP)
            bnp1 = st.Bnp1Model,
            compareGrt = st.CompareGrt,
            bnp1HeatLoss = st.Bnp1HeatLoss,
            bnp1Covolume = st.Bnp1Covolume,   // Extras ▸ BNP1 covolume's tick
            modelPerTab = st.ModelPerTab,   // the Model panel's "Model applies to: This tab only"
            view =LoadApi.ViewInfo(st, st.View),
            expertMode = st.ExpertMode,
            arrangementAtStartup = st.ArrangementAtStartup,
            verifyNotice = st.VerifyNotice,   // the "user verified" note on opened and new loads
            inspector = st.Inspector,
            dbEdit = st.DbEdit.KolbeOn,   // Extras ▸ Edit database…'s tick, either password
            dbEditFull = st.DbEdit.On,   // the full-access password
            dbEditKolbe = st.DbEdit.KolbeOnly,   // BNP1's Kolbe-only password: the item reads Cmd_DbEditKolbe
            // GMP's red bar under the toolbar while Edit database is on, with its Turn off button; with either
            // password, kolbe = DbEditMode.BannerText's Kolbe mode text for BNP1's password
            dbEditBar = new
            {
                text = Strings.Plain("DbEdit_Banner"), kolbe = Strings.Plain("DbEdit_BannerKolbe"),
                off = Strings.Plain("DbEdit_TurnOff"),
            },
            tools = st.Tools.Names,
            startNotices = st.TakeStartNotices(),
            onTop = st.OnTopId,
            tabUnsaved = Strings.Plain("Tab_Unsaved"),   // a changed tab's tip and screen-reader name (GMP's TabTip / TabName)
            noName = Grt.Core.LoadDocument.NoName,   // GMP's MinTitle: no tab shrinks under the width it has with this title
            fieldDefault = Strings.Plain("Field_Default"), fieldDefaultTip = Strings.Plain("Field_Default_Tip"),   // GMP's "Default" button on a standard-value field
            measureConfirm = Strings.Plain("Field_Measure_Confirm"), measureUnconfirm = Strings.Plain("Field_Measure_Unconfirm"),   // GMP's ✓ / ✕ tips
            assistTip = Strings.Plain("Assist_Mc_Tip"), infoTip = Strings.Plain("Info_Tip"), editTip = Strings.Plain("Field_Edit"),   // GMP's PropertyGrid ★ / ◇ / ✎ tips
            addToDb = Strings.Plain("Cmd_AddToDb"),   // the search row's context menu item
            reportEdit = Strings.Plain("Report_Edit"),   // the report window's "Edit this Page" button
            skipToContent = Strings.Plain("Web_SkipToContent"),   // the page's skip link
            popupBlocked = Strings.Plain("Web_PopupBlocked"),   // GMP's text for GMP Web: a link the browser didn't open ({0} = the address)
            // GMP's "Close Tab?" question (DocumentViewModel.CloseTab → AskCloseTabAsync), its text editors' Ok / Cancel, the
            // measurement note's "…" (Tr_EditValue / Meas_EditValue) and the help window's credit line
            tabClose = new { title = Strings.Plain("Tab_CloseTitle"), question = Strings.Plain("Tab_CloseQuestion"), yes = Strings.Plain("Tab_CloseYes"), back = Strings.Plain("Tab_CloseBack") },
            ok = Strings.Plain("Ok"), cancel = Strings.Plain("Cancel"), editValue = Strings.Plain("Tr_EditValue"), editValueTitle = Strings.Plain("Meas_EditValue"),
            helpCredit = Strings.Plain("Help_Credit"),
            noteOpenLink = Strings.Plain("Note_OpenLink"),   // a note link's right-click item
            // GMP's PromptWindow questions the page asks instead of the browser's confirm / prompt: the app title, Save changes
            // (MainWindowViewModel.ConfirmCloseAsync → AskSaveChangesAsync), Refresh's Reload, Replace (GMP's export question's word; the
            // OS dialog asks it in GMP) and the Save as / project items' names over the name boxes that stand in for GMP's file dialogs
            prompt = new { title = Strings.Plain("AppTitle"), saveChanges = Strings.Plain("Prompt_SaveChanges"), save = Strings.Plain("Prompt_Save"),
                dontSave = Strings.Plain("Prompt_DontSave"), refreshYes = Strings.Plain("Refresh_Yes"), replace = Strings.Plain("ExpRes_CsvReplaceYes"),
                saveAs = Strings.Plain("Cmd_SaveAs"), saveProject = Strings.Plain("Cmd_SaveProject"), saveAsProject = Strings.Plain("Cmd_SaveAsProject") },
            help = Updates.Info(st),
            // GMP's ViewSizes range (View ▸ Size of text and toolbar..): a stored factor outside it reads as 1, as GMP's Load
            sizes = new { max = ViewSizes.Max, minText = ViewSizes.MinText, minToolbar = ViewSizes.MinToolbar },
            // GMP's menu texts (Menu_*, Cmd_*, Units_*, Panel_*) in the GUI language: the page's menus are GMP's; and GMP's
            // texts of the page's own buttons, tips, search boxes and warning
            // GMP's menu bar, toolbar and tab menu as data (MenuModel): app.js renders them, their texts are in texts
            menus = Menus,
            keysOnly = KeysOnly,
            texts = Strings.English().Keys.Where(k => k.StartsWith("Menu_") || k.StartsWith("Cmd_") || k.StartsWith("Units_") || k.StartsWith("Panel_"))
                .Concat(PageTexts).Distinct().ToDictionary(k => k, k => (string?)Strings.Get(k))
                .Concat(NewPageTexts.Select(k => KeyValuePair.Create(k, Strings.Find(k))))
                .Concat(WebStrings.Keys.Select(k => KeyValuePair.Create(k, (string?)WebStrings.Get(k, st.Languages.Running))))
                .ToDictionary(e => e.Key, e => e.Value),
        });

        LoadApi.Map(api, st);          // open, edit, pick, save, download: the load screen
        Projects.Map(api, st);         // File ▸ Open Project.. / Save Project changes / Save this window as Project.. / Close Project
        LoadsFolder.Map(api, st);      // File ▸ Loads folder… (this computer only): the folder the next start uses
        Updates.Map(api, st);          // Help ▸ Check for new version/update.., the start-up check, Documentation (PDF)…
        st.Tools.Map(api);             // the generic dialog host (Tools.cs)
        Assistants.Map(api, st);       // the ★ assistants on the input rows, the UBCS and info windows, model switches
        Drawing.Map(api, st);          // the cartridge drawing, chamber view, appendix tabs (notes, measurements)
        Imports.Map(api, st);          // the "+" menu's chronograph imports into a new Measurement tab (uploads)
        Gallery.Map(api, st);          // the Pictures tab's items, Add.. / drag-drop uploads and Save as..
        ShotGroupTab.Map(api, st);     // the Shot group tab's picture, Open image.. upload and the two image downloads
        Extras.Map(api, st);           // the Extras menu: calculators, databases, OBT, ballistics
        GunDb.Map(st);                 // Extras ▸ Gun database.. (GMP's Gun Database window and its gun editor, two stacked dialogs)
        AddToDb.Map(st);               // the search row's right-click "Add to DB" (GMP's AddToDbCommand with its duplicate question and entry editor)
        UserDbWindow.Map(st);          // Extras ▸ Caliber / Projectile / Propellant database.. (GMP's database window, the entry editor)
        // Extras ▸ Import from your DB.. is gone since GMP (GMP ships a tester's database): ImportDbTool is no longer mapped
        BringBackTool.Map(st);         // Extras ▸ Bring back changes… (GMP's BringBackAsync: a portable copy's changes, from a folder pick)
        BringBackTool.MapReads(api);   // its folder pick: which of the picked files GMP's BringBack reads (the page sends only those)
        ImportUserLinesTool.Map(st);   // its Import… of a User lines file: the tick list (GMP's ImportUserLinesWindow)
        Bnp1PowdersTool.Map(st);       // Extras ▸ Kolbe Ba of every powder… and the Model panel's Kolbe powders…
        Reports.Map(api, st);          // reports, help pages, about
        ResultsPane.Map(api, st);      // the propellant mini-chart, trace overlays and the results menu's units
        MeasurementChart.Map(api, st); // the Measurement tab's Chart sub-tab
        TrackDiagram.Map(api, st);     // the Measurement tab's LabRadar tracking diagram row
        ChronoVsSimTool.Map(st);       // Measurement ▸ Chrono vs Sim.. (a dialog)
        PowderCalibrationTool.Map(st); // Extras ▸ Powder Calibration.. (a dialog without a load gate: its fits take a while)
        CartridgeDesignerTool.Map(st); // Extras ▸ Cartridge Designer.. and the toolbar button (a dialog; without a load it edits a new caliber)
        ShotGroupsTool.Map(api, st);   // Extras ▸ Calculate shot groups and the toolbar button (a dialog; the picture has its own route)
        FindReplace.Map(api, st);      // Edit ▸ Find/Replace.. and Continue search.. (the page's modeless window, GMP's search)
        Translate.Map(api, st);        // Help ▸ Translate Application.. (GMP's translation editor and its search window)
        Appearance.Map(api, st);       // View ▸ Colors, Appearance.. (GMP's colour preset editor)
        ReportDesignerTool.Map(st);        // Load Data ▸ Report Designer.. and the report window's button (a dialog; a load is optional)
        PageEditTool.Map(st);          // the report window's Edit this Page (GMP's PageEditWindow as a dialog)
        Exports.Map(st);               // GMP's export windows: simulation results, results chart image, cartridge drawing image
    }
}
