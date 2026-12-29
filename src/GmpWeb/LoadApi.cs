// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>The load screen's own requests: open, edit a field, pick from the database, save, download.</summary>
public static class LoadApi
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // every API request's GMP messages are its own (WebDialogs.Notices): the browser that acted sees them
        st.User.Changed += _ => Interlocked.Increment(ref _userChanges);
        api.AddEndpointFilter(async (ctx, next) =>
        {
            using var notices = WebDialogs.BeginRequest(ctx.HttpContext.RequestAborted);
            return await next(ctx);
        });

        // the loads folder and its subfolders, as "subfolder/name.grtload" (or .gmpload, GMP's other name for a load)
        api.MapGet("/loads", () => Directory.EnumerateFiles(st.Opts.Loads, "*", SearchOption.AllDirectories).Where(GrtLoadFile.IsLoadPath)
            .Select(st.LoadsName).Order(StringComparer.OrdinalIgnoreCase));

        // every open load, for the page's tab strip
        api.MapGet("/sessions", () => Sessions(st));
        // a load tab dragged along the row (GMP's TabSlideDrag → MainWindowViewModel.MoveTab): the new order comes back
        api.MapPost("/sessions/move", (MoveRequest r) =>
            st.Sessions.Move(r.Id, r.Taken) ? Results.Ok(Sessions(st)) : Results.NotFound());

        api.MapPost("/open", (OpenRequest r) =>
        {
            if (r.File is { } name)
            {
                if (st.LoadsPath(name) is not { } path || !File.Exists(path)) return Task.FromResult(Results.NotFound(new { error = $"No load named {name}." }));
                try { return Api.Show(Remembered(st, st.OpenFile(path), path)); }   // a file open already: its tab
                catch (Exception e) { return Task.FromResult(Api.Bad($"Can't open {name}: {e.Message}")); }
            }
            return Api.Show(st.Start(LoadDocument.CreateNew(), null));
        });

        // the Open list's Delete (delete the Recovered copies): only a load file strictly inside the
        // loads folder (LoadsPath: no rooted names, no "..", no link out of the folder), never one open in a tab (refused
        // with a message, not closed: its unsaved changes are never thrown away by a delete); it leaves Last opened too
        api.MapPost("/loads/delete", (OpenRequest r) =>
        {
            var name = r.File ?? "";
            if (!GrtLoadFile.IsLoadPath(name) || st.LoadsPath(name) is not { } path) return Api.Bad("Only a load in the loads folder can be deleted.");
            if (!File.Exists(path)) return Results.NotFound(new { error = $"No load named {name}." });
            try
            {
                if (!st.DeleteLoad(path))
                    return Results.Conflict(new { error = string.Format(Strings.Find("Web_DeleteOpen") ?? "{0} is open in a tab. Close its tab first, then delete it.", name) });
            }
            catch (Exception e) { return Api.Bad($"Can't delete {name}: {Guard.Scrub(e.Message, path, name)}"); }
            return Results.Ok(new { deleted = name });
        });

        // File ▸ Last opened.. (GMP's Recent): the newest first, labelled like GMP's SetRecent (the file name, with its
        // folder when another entry has the same name); the tooltip is the loads-folder name, or the path for a file outside it.
        api.MapGet("/recent", () =>
        {
            var list = st.Recent;
            return Results.Json(list.Select(p =>
            {
                var label = AppShell.RecentLabel(list, p);
                return new { path = Guard.RecentKey(st, p), label, name = Guard.InLoads(st, p) ?? label };   // no server paths to the page
            }));
        });

        // GMP's OpenRecentAsync: only a listed path opens (the list is the server's own); a file that is gone shows GMP's
        // open error and leaves the list.
        api.MapPost("/recent/open", (RecentRequest r) =>
        {
            if (st.Recent.FirstOrDefault(p => Guard.RecentKey(st, p) == r.Path) is not { } path) return Task.FromResult(Results.NotFound(new { error = "That file is not in the Last opened list." }));
            try { return Api.Show(Remembered(st, st.OpenFile(path), path)); }   // a file open already: its tab
            catch (Exception e)
            {
                if (!File.Exists(path)) st.Forget(path);
                var name = Guard.Shown(st, path);
                return Task.FromResult(Api.Bad(Strings.Format("Error_OpenFailed", name, Guard.Scrub(e.Message, path, name))));
            }
        });

        // File ▸ Create copy: the same load again as a new tab (GMP's tab menu).
        // The tab menu's Create copy / Create copy (with attachments): GMP's LoadDocument.CreateCopy = the load in a new
        // unsaved tab named "name (n+1)" past the open loads and the files beside it, without the appendix unless asked.
        api.MapPost("/s/{id}/copy", (string id, CopyRequest r) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Task.FromResult(Api.Gone());
            LoadDocument copy;
            lock (s.Gate) copy = s.Document.CreateCopy(r.WithAttachments, st.Sessions.All.Select(x => x.Document));
            return Api.Show(st.Start(copy, null));
        });

        // a load from the browser's computer: read from a temporary copy, which goes once the load is in memory (the load
        // has no file in the loads folder, so a recovery copy goes to the Recovered folder)
        api.MapPost("/upload", async (IFormFile file) =>
        {
            // the browser sends a quote in the name as %22 (and only that is decoded: a name may hold a real "%41")
            var name = Path.GetFileName(file.FileName.Replace("%22", "\""));
            // GMP 1.1.29: File ▸ Open also takes a QuickLOAD load (.dat), opened as a new load
            bool quickLoad = QuickLoadLoads.IsLoadFile(name);
            if (!(GrtLoadFile.IsLoadPath(name) || quickLoad) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Length > 5_000_000)
                return Api.Bad("Choose a .grtload, .gmpload or QuickLOAD .dat file.");
            var dir = Directory.CreateTempSubdirectory("gmp-web-");
            LoadDocument doc;
            QuickLoadLoad? ql = null;
            try
            {
                var path = Path.Combine(dir.FullName, name);
                await using (var fs = File.Create(path)) await file.CopyToAsync(fs);
                if (quickLoad)
                {
                    // GMP's ImportQuickLoadAsync: caliber, bullet and powder looked up in the user's entries and the GMP Database
                    lock (st.DbGate) ql = QuickLoadLoads.Read(path, QuickLoadLookup.From(st.Db, st.User));
                    doc = ql.Document;
                }
                else doc = GrtLoadFile.Open(path);
            }
            catch (FormatException) when (quickLoad) { return Api.Bad(string.Format(Strings.Plain("Error_NotALoad"), name)); }
            catch (Exception e) { return Api.Bad($"Can't open {name}: {e.Message}"); }
            finally { try { dir.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            // kept with the session, so a restart (a language change, a reload of the page) opens it again
            var s = TellRestored(st.StartUpload(doc));
            s.TellOpened();
            if (ql != null) s.Dialogs.Notice(Strings.Plain("QlImport_Title") + ": " + QuickLoadNote(ql));
            return await Api.Show(s);
        }).DisableAntiforgery();

        api.MapGet("/s/{id}", (string id) => st.Sessions.Find(id) is { } s ? Api.Show(s) : Task.FromResult(Api.Gone()));

        api.MapDelete("/s/{id}", (string id) => { st.Sessions.Close(id); return Results.Ok(); });
#if DEBUG
        // tests only, not in a Release build: the idle sweep now, for the loads left alone longer than idle seconds (and
        // the changed ones left longer than abandon seconds, written as recovery copies)
        api.MapPost("/debug/sweep", (double idle, double? abandon) =>
        {
            st.Sessions.Sweep(TimeSpan.FromSeconds(idle), abandon is { } a ? TimeSpan.FromSeconds(a) : null);
            return Results.Ok(Sessions(st));
        });
#endif

        api.MapPost("/s/{id}/field", (string id, FieldRequest r) => Api.Change(st, id, s =>
        {
            if (!StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f)) return Results.NotFound(new { error = $"No field {r.Key}." });
            if (f.IsLocked || f.IsMuted || f.HasStandIn) return Api.Bad(f.Tip ?? "This value can't be changed now.");
            if (r.Checked is { } on) f.IsChecked = on;
            else if (r.Choice is { } i) f.ChoiceIndex = i;
            else if (r.Text is { } t) f.Text = t;
            return null;
        }));

        // GMP's BNP1 rows (Bnp1PowderViewModel): the base choice and the Ba box save to the BNP1 powder store and to the load's
        // own Ba as one undo step; the store's Changed event recomputes every open load (AppState). UseStore = GMP's
        // UseStoreBaCommand, the differs note's "Use …" button: your powders' Ba into the load.
        api.MapPost("/s/{id}/bnp1", (string id, Bnp1Request r) => Api.Change(st, id, s =>
        {
            if (r.UseStore == true) s.Vm.Bnp1Panel.UseStoreBaCommand.Execute(null);
            else if (r.Base is { } i) s.Vm.Bnp1Panel.BaseIndex = i;
            else if (r.Ba is { } ba) s.Vm.Bnp1Panel.BaText = ba;
            if (!s.Vm.Bnp1Panel.IsInvalid) st.ApplyBnp1(s);
            return null;
        }));

        api.MapPost("/s/{id}/toggle", (string id, KeyRequest r) => Api.Change(st, id, s =>
        {
            if (StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f)) f.ToggleCommand.Execute(null);
            return null;
        }));

        // On a case that isn't straight-walled the page first asks GMP's Field_Gjump_AnyCase_Ask and sends
        // anyCase = true: the command's ConfirmAsync says yes and its Info - Primer Impulse Jump window no, so the load takes
        // gjumpAnyCase (a saved jump opens at once) and the page then shows that window itself while the jump is still locked
        api.MapPost("/s/{id}/unlock", (string id, UnlockRequest r) => Api.Change(st, id, s =>
        {
            if (StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f) && f.Unlock is { } unlock)
            {
                if (r.AnyCase == true)
                {
                    var outer = s.Dialogs.Confirm;
                    s.Dialogs.Confirm = (_, _) => Task.FromResult(true);
                    try { unlock.Execute(null); } finally { s.Dialogs.Confirm = outer; }
                    return null;
                }
                s.Dialogs.Yes = true;   // the page already asked
                try { unlock.Execute(null); } finally { s.Dialogs.Yes = false; }
            }
            return null;
        }));

        // GMP's ✓ beside an input you measured (and the ✕ that takes it back).
        api.MapPost("/s/{id}/measure", (string id, FieldRequest r) => Api.Change(st, id, s =>
        {
            if (StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f) && f.CanMeasure)
                (r.Checked == true ? f.ConfirmMeasureCommand : f.UnconfirmMeasureCommand).Execute(null);
            return null;
        }));

        // GMP's UseStandardCommand (PropertyGrid's "Default" button): the field back to its standard value = an empty text
        api.MapPost("/s/{id}/standard", (string id, KeyRequest r) => Api.Change(st, id, s =>
        {
            if (StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f) && f.CanUseStandard) f.UseStandardCommand.Execute(null);
            return null;
        }));
        api.MapPost("/s/{id}/ruler", (string id, KeyRequest r) => Api.Change(st, id, s =>
        {
            if (StateJson.Fields(s.Vm).TryGetValue(r.Key, out var f)) f.ChangeUnit?.Execute(null);
            else StateJson.Info(s.Vm, r.Key)?.ChangeUnit?.Execute(null);
            return null;
        }));

        api.MapPost("/s/{id}/units", (string id, KeyRequest r) => Api.Change(st, id, s =>
        {
            // "cycle": GMP's toolbar units button = CycleUnits (Metric <-> Imperial, Default -> Imperial, a mixed set -> Metric)
            if (r.Key == "cycle") { s.Vm.CycleUnitsCommand.Execute(null); return null; }
            // "cycle:Pressure": the results menu's Change Units ▸ quantity, the next unit of that result (ChangeResultUnit)
            UnitSet? u = r.Key switch
            {
                "metric" => UnitSet.Metric, "imperial" => UnitSet.Imperial, "default" => UnitSet.Default,
                _ when r.Key.StartsWith("cycle:", StringComparison.Ordinal) && Enum.TryParse<Quantity>(r.Key[6..], out var q) => s.Vm.Units.CycleResult(q),
                _ => null,
            };
            if (u == null) return Api.Bad("Units are metric, imperial, default, cycle or cycle:<quantity>.");
            s.Workspace.SetUnits(u);
            return null;
        }));

        // GMP's diagram axis buttons: a tab's Axis change sets MainWindowViewModel.DiagramMode, so every open load follows
        // and the session keeps it. Set outside the load's gate (UseDiagramMode takes every load's in turn).
        api.MapPost("/s/{id}/axis", (string id, KeyRequest r) =>
        {
            if (st.Sessions.Find(id) is null) return Task.FromResult(Api.Gone());
            st.UseDiagramMode(r.Key == "Time" ? ChartAxis.Time : ChartAxis.Travel);
            return Api.Change(st, id, _ => null);
        });

        // The results diagram at the page's size and text factor (the layout's frame and label places
        // depend on both); kept for the following states unless keep=false (an export at its own size)
        api.MapGet("/s/{id}/chart", (string id, double? w, double? h, double? text, bool? keep) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                var size = ChartSize.Of(w, h, text);
                if (keep != false) s.ChartSize = size;
                return Results.Json(StateJson.Chart(s.Vm, size));
            }
        });

        // GMP's ladder strip: the box clicked shows its results, summary and curve on top; "next" is a click on the chart.
        // The order (GMP's LadderDescending) is every open load's, kept in the session; set outside the load's gate.
        api.MapPost("/s/{id}/ladder", (string id, LadderRequest r) =>
        {
            if (st.Sessions.Find(id) is null) return Task.FromResult(Api.Gone());
            if (r.Descending is { } d) st.UseLadderDescending(d);
            return Api.Change(st, id, s =>
            {
                if (r.Next == true) s.Vm.NextLadderRow();
                else if (r.Run is { } run) s.Vm.SelectedLadderRow = s.Vm.LadderRows.FirstOrDefault(x => x.Run == run);
                return null;
            });
        });

        api.MapPost("/s/{id}/undo", (string id) => Api.Change(st, id, s => { if (s.Document.CanUndo) s.Document.Undo(); return null; }));
        api.MapPost("/s/{id}/redo", (string id) => Api.Change(st, id, s => { if (s.Document.CanRedo) s.Document.Redo(); return null; }));

        // View ▸ BNP1 model / Compare with Gordon's Reloading Tool / BNP1 heat loss (shown while GMP's
        // Bnp1Startup.Available), for every open load and kept in the prefs; Compare and the heat loss are kept while BNP1
        // is off. The heat loss goes to GMP's AppShell.Bnp1HeatLoss (its menu's 1, 0.75, 0.5, 0.25 or 0; 0 to 1).
        api.MapPost("/model", (ModelRequest r) =>
        {
            if (r.Bnp1HeatLoss is { } h && !(h >= 0 && h <= 1)) return Api.Bad("The Kolbe heat loss is from 0 to 1.");
            // GMP's UseModelScopeCommand: the Model panel's "Model applies to" segments, "all" or "tab"
            if (r.Scope is { } scope && scope is not ("all" or "tab")) return Api.Bad("The model scope is \"all\" or \"tab\".");
            // the page's selected load (GMP's CurrentTab): with This tab only the change is that load's alone
            var s = r.Id is { Length: > 0 } id ? st.Sessions.Find(id) : null;
            // GMP's Extras ▸ BNP1 covolume (ToggleBnp1CovolumeCommand): does nothing outside BNP1 mode, as GMP's
            st.UseModelChoice(s, r.Scope is null ? null : r.Scope == "tab", r.Bnp1, r.CompareGrt, r.Bnp1HeatLoss, r.Bnp1Covolume);
            return Results.Json(new { bnp1 = st.Bnp1Model, compareGrt = st.CompareGrt, bnp1HeatLoss = st.Bnp1HeatLoss, bnp1Covolume = st.Bnp1Covolume,
                modelPerTab = st.ModelPerTab });
        });

        // View ▸ Dimensioning, Values table, 3D effect, Glow/Shadow effect, Propellant graph, Mono icons and Results &
        // diagram ▸ p/l | p/t without a load: GMP's session flags, for every browser (null keeps one).
        api.MapPost("/view", (ViewRequest r) =>
        {
            if (r.Axis is { } axis) st.UseDiagramMode(axis == "Time" ? ChartAxis.Time : ChartAxis.Travel);
            return Results.Json(ViewInfo(st, st.UseView(r.Dimensioning, r.ValuesTable, r.Effect3D, r.Glow, r.PropellantGraph, r.MonoIcons)));
        });

        // View ▸ Size of text and toolbar..'s Apply: GMP's TextSizeViewModel reads the three percent fields (its Val, junk is
        // the minimum), clamps them to ViewSizes' range and answers the factors and the fields it writes back. The page keeps
        // the factors (they are the browser's, like GMP's session file).
        api.MapPost("/text-size", (TextSizeRequest r) =>
        {
            var vm = new TextSizeViewModel(ViewSizes.Standard, _ => { }) { GuiText = r.Gui ?? "", DiagramText = r.Dia ?? "", Toolbar = r.Tb ?? "" };
            var s = vm.Apply();
            return Results.Json(new { gui = s.Gui, dia = s.Diagram, tb = s.Toolbar, fields = new { gui = vm.GuiText, dia = vm.DiagramText, tb = vm.Toolbar } });
        });

        // View ▸ Expert mode, for every open load: off is GRT's compact list.
        api.MapPost("/expert", (ExpertRequest r) =>
        {
            st.UseExpertMode(r.On);
            return Results.Json(new { expertMode = st.ExpertMode });
        });

        // View ▸ Change GUI language.. (GMP's LanguageMenu): the languages with a .locale file and Reset to default, the
        // saved choice ticked; a choice answers with GMP's "Restart needed" alert in the new language and its Restart now /
        // Later buttons, or with GMP's "Change language failed" alert when the file can't be read.
        api.MapGet("/languages", () => Results.Json(st.Languages.Items.Select(i => new { code = i.Code, label = i.Header, isChecked = i.IsChecked })));
        api.MapPost("/language", (LanguageRequest r) =>
        {
            if (!st.ChooseLanguage(r.Code))
            {
                var f = st.Languages.Alert(st.Languages.Running, "Alert_ChangeLanguageFailed");
                return Results.Json(new { failed = true, title = f.Title, text = f.Text, button = f.Button });
            }
            var (a, restart, later) = AppShell.LanguageChanged(st.Languages, r.Code);
            return Results.Json(new { title = a.Title, text = a.Text, restart, later });
        });
        // GMP's restart after a language change, in place: the page starts again afterwards. In the browser the page's
        // reload starts GMP again (the worker stores what changed before it answers).
        api.MapPost("/restart", () => { if (!OperatingSystem.IsBrowser()) st.Restart(); return Results.Ok(); });

        // View ▸ Inspector / Tool Tips: the info line above the panels, for every browser.
        api.MapPost("/inspector", (ExpertRequest r) =>
        {
            st.UseInspector(r.On);
            return Results.Json(new { inspector = st.Inspector });
        });

        // Extras ▸ Edit database… (GMP's ToggleDbEditAsync): a toggle; every turn on asks GMP's password window
        // (ask = the page shows it and posts the password), a wrong password or no database to edit answers
        // GMP's error text, turning it off GMP's DbEdit_Off box (info); on Gordon's Reloading Tool's .db GMP's
        // question to make the plain copy (makeCopy = the page asks it and posts the password with copy = true on Ok), then
        // the restart (restart = the page starts again). With no database at all makeCopy is GMP's question to
        // start an empty one, answered the same way.
        api.MapPost("/db-edit", async (DbEditRequest r) =>
        {
            var a = await st.ToggleDbEditAsync(r.Password, r.Copy);
            return Results.Json(new
            {
                // The tick and the red bar are either password (KolbeOn), On is
                // the full-access password's alone, the Kolbe-only texts while BNP1's password unlocks only the Kolbe powders window
                dbEdit = st.DbEdit.KolbeOn, dbEditFull = st.DbEdit.On, dbEditKolbe = st.DbEdit.KolbeOnly,
                error = a.Error, info = a.Info,
                ask = a.Ask ? new { title = Strings.Plain("DbEdit_Title"), text = Strings.Plain("DbEdit_Password") } : null,
                makeCopy = a.MakeCopy is { } text
                    ? new { title = Strings.Plain("DbEdit_Title"), text, ok = Strings.Plain("Ok"), cancel = Strings.Plain("Cancel") }
                    : null,
                restart = a.Restart,
            });
        });

        // View ▸ Choose the window arrangement at start-up: the check item and the window's "Don't show this again".
        api.MapPost("/arrangement", (ExpertRequest r) =>
        {
            st.UseArrangementAtStartup(r.On);
            return Results.Json(new { arrangementAtStartup = st.ArrangementAtStartup });
        });
        // the page's start asks whether the question is due: once per server start like GMP's once per program start
        api.MapPost("/arrangement/ask", () => Results.Json(new { ask = st.TakeArrangementAsk() }));

        // GMP's VerifyNotice: the "user verified" note's "Don't show this again" (on = false), and on again
        api.MapPost("/verify-notice", (ExpertRequest r) =>
        {
            st.UseVerifyNotice(r.On);
            return Results.Json(new { verifyNotice = st.VerifyNotice });
        });

        // GMP's "Remember my settings" next to the database filters: one tick for every database's filters
        api.MapPost("/db-filters/remember", (ExpertRequest r) =>
        {
            lock (st.DbGate) st.DbFilters.Remember = r.On;
            return Results.Json(new { remember = st.DbFilters.Remember });
        });

        // GMP's database list for one input group: GRT's entries and the user's own, as GMP's picker finds them.
        // off: the caliber filters' unticked groups, a line each: the filter's number, a tab, the group's key.
        // set=true (the page after its first list): the filters are set to off exactly; without it they stand as kept (GMP's
        // DbFilterPrefs), off only unticking more.
        api.MapGet("/s/{id}/db/{group}", (string id, string group, string? q, bool? all, bool? current, string? off, bool? set) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                if (s.Vm.Groups.FirstOrDefault(g => g.Def.Section == group && g.Def.DbTable != null) is not { Def.DbTable: { } table })
                    return Results.NotFound(new { error = $"{group} has no database." });
                lock (st.DbGate)
                {
                    // the page's open window searching again (set=true) searches its picker again, as GMP's window does: a new
                    // picker lists the whole table again (about 0.3 s a search for projectiles in the browser). Its first search,
                    // another table, diameter or database, or a change to the user's entries makes a new one.
                    var diameter = table == "projectile" && all != true ? Math.Max(0, s.Document.GetNumber("projectile", "Dbul")) : -1;
                    var pickerKey = (table, diameter, st.Db, Volatile.Read(ref _userChanges));
                    DbPickerViewModel picker;
                    if (ReusePickers && set == true && s.Picker is { } kept && kept.Key.Equals(pickerKey))
                    {
                        picker = kept.Picker;
                        picker.SelectedRow = null;   // as a new one: nothing selected
                    }
                    else
                    {
                        // The filters start as left in the app's DbFilterPrefs (NewPicker passes DbFilters)
                        picker = DbPickerViewModel.Create(st.Db, st.User, table, s.DialogsProxy, () => s.Workspace.Units, filterPrefs: st.DbFilters);
                        if (diameter >= 0) picker.DiameterFilter = diameter;
                        s.Picker = (pickerKey, picker);
                    }
                    picker.SearchText = q ?? "";
                    Untick(picker, off, set == true);
                    if (current == true && string.IsNullOrEmpty(q) && string.IsNullOrEmpty(off) && all != true)
                    {
                        // GMP's PickAsync: the picker opens at the load's current entry (SelectCurrent)
                        var load = DbEntry.FromLoad(table, s.Document).ToDictionary(c => c.Column, c => c.Value);
                        string Get(string column) => load.GetValueOrDefault(column) ?? "";
                        var name = Get(DbEntry.NameColumn(table));
                        if (table == "caliber")
                        {
                            // Of calibers with one name the one of the load's Org.; a name with "(SAAMI)" that the list no
                            // longer has opens at the SAAMI caliber without it (PickAsync's RenamedSaami)
                            var org = (s.Document.GetVar("caliberfile", "standard") ?? "").Trim();
                            picker.SelectCurrent("", name, "", i => org.Equals(i.Maker.Trim(), StringComparison.OrdinalIgnoreCase));
                            if (!picker.OpensAtMatch && DbEntry.WithoutSaami("SAAMI", name) is { } bare && DbEntry.RowKey(table, "SAAMI", bare, "") is var key
                                && picker.Results.Any(i => DbEntry.RowKey(table, i.Maker, i.Name, i.LotId) == key))
                                picker.SelectCurrent("", bare, "", i => i.Maker.Trim().Equals("SAAMI", StringComparison.OrdinalIgnoreCase));
                        }
                        else picker.SelectCurrent(Get("mname"), name, Get("lotid"), i => DbEntry.SameValues(table, s.Document, i.User ?? st.Db.Entry(table, i.Id)));
                    }
                    var at = picker.Selected;
                    picker.Detach();
                    var items = picker.Results.Take(500).ToList();
                    if (at != null && !items.Contains(at)) items.Add(at);   // past the cut: still listed, at the end
                    s.LastPick = (table, items, Interlocked.Increment(ref _searches));
                    return Results.Json(new
                    {
                        table,
                        token = s.LastPick.Value.Token,   // the pick sends it back: a pick from an older list is refused
                        diameter = picker.HasDiameterFilter ? picker.DiameterFilterText : null,
                        count = picker.Results.Count,
                        filters = picker.HasColumnFilters ? ToolFilter.Of(picker) : null,   // Projectiles and propellants too
                        remember = picker.HasRememberFilters ? st.DbFilters.Remember : (bool?)null,   // GMP's Remember my settings
                        current = at == null ? (int?)null : items.IndexOf(at),
                        items = s.LastPick.Value.Items.Select((i, n) => new
                        {
                            n, maker = i.Maker, name = i.Name, lot = i.LotId, caliber = i.Caliber, user = i.User != null,
                            // GMP's projectile rows (DbWindow): ∅ and weight beside the name
                            dia = i.Bullet?.DiameterText, grain = i.Bullet?.GrainText,
                        }),
                    });
                }
            }
        });

        api.MapPost("/s/{id}/pick", async (string id, PickRequest r) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            Task run;
            lock (s.Gate)
            {
                if (s.LastPick is not { } last || last.Items.Count <= r.Index || r.Index < 0 || r.Token is { } token && token != last.Token
                    || s.Vm.Groups.FirstOrDefault(g => g.Def.DbTable == last.Table) is not { } group)
                    return Api.Bad("Search the database again.");
                s.Dialogs.NextPick = last.Items[r.Index];
                s.Dialogs.UseStored = r.UseStored;
                // GMP's pick may await (its dialogs); what follows an await runs under both gates again, not loose on the pool
                lock (st.DbGate) run = s.StartUnderGates(st.DbGate, () => s.Vm.PickCommand.ExecuteAsync(group));
            }
            await run;
            return await Api.Show(s);
        });

        api.MapPost("/s/{id}/save", (string id, SaveRequest r) => Api.Change(st, id, s =>
        {
            var name = (r.Name ?? "").Trim();
            // GMP's SaveAsync: a name without a load extension gets the load's own (.grtload or .gmpload), a typed one stays
            if (name.Length > 0 && !GrtLoadFile.IsLoadPath(name)) name += GrtLoadFile.ExtensionOf(s.LoadsFile ?? s.Document.Path ?? s.Document.CopyPath);
            if (st.LoadsPath(name) is not { } path) return Api.Bad("Use a file name, with a subfolder of the loads folder at most.");
            if (File.Exists(path) && path != s.LoadsFile && !r.Overwrite)
                return Results.Conflict(new { error = $"{name} is already in the loads folder. Replace it?" });
            // GMP's SaveAsync: never over a file another tab has open
            if (st.FindFile(path, except: s) != null) return Api.Bad(Strings.Format("Error_SaveOpenInTab", name));
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); GrtLoadFile.Save(s.Document, path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Api.Bad(Strings.Format("Error_SaveFailed", name, e.Message)); }
            s.LoadsFile = path;
            st.Remember(path);
            st.SessionChanged();
            return null;
        }));

        // File ▸ Refresh (GMP's RefreshAsync): the load as last saved, in the same tab. Unsaved changes are asked about first
        // (409 with GMP's question; the page asks and sends Confirm); an unreadable file keeps the load as it is.
        api.MapPost("/s/{id}/refresh", (string id, RefreshRequest r) => Api.Change(st, id, s =>
        {
            if (s.LoadsFile is not { } path || s.Document.Path == null) return Api.Bad("This load has no saved file to reload.");
            if (s.Document.Changed && !r.Confirm)
                return Results.Conflict(new { error = $"Discard your changes to {s.Vm.Header} and reload the last saved version?" });
            try { GrtLoadFile.Reload(s.Document); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException or InvalidOperationException)
            {
                return Api.Bad($"Could not open {s.LoadsName(path)}: {e.Message}");
            }
            TellRestored(s);
            return null;
        }));

        // Load Data ▸ Show caliber datasheet (GMP's DatasheetViewer): the caliber's sheet from the per-user cache, else
        // downloaded from its CIP link into the cache, shown inline in the tab the page opened; a link without a file
        // name is followed, as GMP opens the link itself. GMP's message boxes become the tab's text.
        api.MapGet("/s/{id}/datasheet", async (string id) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            string? cippdf, standard;
            lock (s.Gate) { cippdf = s.Document.GetVar("caliberfile", "cippdf"); standard = s.Document.GetVar("caliberfile", "standard"); }
            var (dialogs, answers) = WebDialogs.New();
            string? target = null;
            var viewer = new DatasheetViewer(dialogs, Datasheet.DefaultCacheRoot(), handler: DatasheetHttp) { Open = t => { target = t; return true; } };
            await viewer.ShowAsync(cippdf, standard);
            if (target == null)
            {
                var notice = Guard.Proxied(st.Opts, answers.Notices.LastOrDefault() ?? "This caliber has no datasheet.", Datasheet.DefaultCacheRoot(), "datasheets");
                return Results.Content(TextPage("Caliber datasheet", notice), "text/html; charset=utf-8");
            }
            // A shared load's link is shown, not followed from this origin; the user clicks it (as GMP opens it)
            if (target.Contains("://", StringComparison.Ordinal)) return Results.Content(LinkPage(target), "text/html; charset=utf-8");
            return Results.File(target, ContentTypes.TryGetContentType(target, out var type) ? type : "application/octet-stream", enableRangeProcessing: true);
        });

        api.MapGet("/s/{id}/download", (string id) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            System.Xml.Linq.XDocument xml;
            string name;
            lock (s.Gate) { xml = s.Document.Snapshot(); name = s.Vm.Header + GrtLoadFile.ExtensionOf(s.LoadsFile ?? s.Document.Path ?? s.Document.CopyPath); }
            return Results.File(LoadBytes(xml), "application/xml", name);
        });
    }

    /// <summary>GMP's View menu flags as /info and /view send them (AppState.View, the diagram axis).</summary>
    public static object ViewInfo(AppState st, ViewFlags v) => new
    {
        dimensioning = v.Dimensioning, valuesTable = v.ValuesTable, effect3D = v.Effect3D, glow = v.Glow,
        propellantGraph = v.PropellantGraph, monoIcons = v.MonoIcons, diagramAxis = st.DiagramMode.ToString(),
    };

    /// <summary>The database searches so far: each list's number, for its picks.</summary>
    static int _searches;

    /// <summary>The user's entries' changes so far (UserDb.Changed): a kept picker from before one is not searched again.</summary>
    static int _userChanges;

    /// <summary>Off in the tests that compare a kept picker's lists with a new one's.</summary>
    public static bool ReusePickers { get; set; } = true;

    /// <summary>The picker's column filters with these groups unticked ("filter number, tab, group key" lines; other lines are
    /// skipped). <paramref name="exact"/>: the rest ticked, so the page's list replaces GMP's kept filters the picker started
    /// with (and, through them, keeps its own); else only these are unticked on top of the kept ones.</summary>
    static void Untick(DbPickerViewModel picker, string? off, bool exact)
    {
        if (!exact && string.IsNullOrEmpty(off)) return;
        var lines = (off ?? "").Split('\n').ToHashSet();
        for (int i = 0; i < picker.ColumnFilters.Count; i++)
        {
            var filter = picker.ColumnFilters[i];
            var choices = filter.Choices;
            // read before any change: setting All changes every tick
            var want = new Dictionary<FilterChoice, bool>(ReferenceEqualityComparer.Instance);
            foreach (var c in choices) want[c] = !lines.Contains($"{i}\t{c.Key}") && (exact || c.IsOn);
            bool Want(FilterChoice c) => want[c];
            var diff = choices.Where(c => c.IsOn != Want(c)).ToList();
            if (diff.Count == 0) continue;
            // each change searches the list again (and, GMP, reloads the projectile filters after it): with most groups to
            // change, set All first and change the rest back, the fewer changes
            if (diff.Count * 2 > choices.Count)
            {
                var on = choices.Where(Want).ToList();
                var offs = choices.Where(c => !Want(c)).ToList();
                filter.All = on.Count > offs.Count;
                foreach (var c in on.Count > offs.Count ? offs : on) c.IsOn = on.Count <= offs.Count;
            }
            else foreach (var c in diff) c.IsOn = Want(c);
        }
    }

    // a load's link reaches public addresses only; the static build has no sockets: the browser's fetch (its own rules)
    static readonly HttpMessageHandler? DatasheetHttp = OperatingSystem.IsBrowser() ? null : Guard.PublicHttp();
    static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>GMP's TellRestoredFieldsAsync after an open or reload: GRT leaves out GMP's own fields when it saves a
    /// load; GMP puts them back from the "GMP fields" note and says which, so the user knows to save.</summary>
    /// <summary>Every open load in tab order, for the page's tab strip.</summary>
    internal static List<object> Sessions(AppState st) => st.Sessions.All.Select(s =>
    {
        lock (s.Gate) return (object)new { id = s.Id, header = s.Vm.Header, changed = s.Vm.Changed, loadsFile = s.LoadsFile is { } f ? s.LoadsName(f) : null,
            modelTag = s.Vm.ModelTag };   // GMP's "Kolbe" tag
    }).ToList();

    static LoadSession Remembered(AppState st, LoadSession s, string path) { st.Remember(path); return s; }

    /// <summary>GMP 1.1.29's MainWindowViewModel.QuickLoadNote (internal there): what was found for a QuickLOAD load's
    /// caliber, bullet and powder, then a tester's note on checking an import (units, caliber, powder).</summary>
    static string QuickLoadNote(QuickLoadLoad load)
    {
        static string Line(string key, string? found, string file) => Strings.Format(key,
            found ?? (file.Trim().Length == 0 ? "–" : Strings.Format("QlLoad_NotFound", file.Trim())));
        return string.Join("\n\n",
            Strings.Get("QlImport_Intro"),
            string.Join("\n", Line("QlLoad_Caliber", load.CaliberFound, load.Caliber),
                Line("QlLoad_Bullet", load.BulletFound, load.Bullet),
                Line("QlLoad_Powder", load.PowderFound, load.Powder)),
            Strings.Get("QlImport_Units"), Strings.Get("QlImport_Caliber"), Strings.Get("QlImport_Powder"));
    }

    internal static LoadSession TellRestored(LoadSession s)
    {
        if (s.Document.TakeRestoredFields() is { Count: > 0 } fields)
            s.Dialogs.Notice(string.Format(Strings.Plain("GmpFields_Restored"), s.Vm.Header, string.Join(", ", fields)));   // GMP's own text
        return s;
    }

    /// <summary>A plain page with one message, for a tab the page opened on a file that isn't there.</summary>
    /// <summary>A page with one link to another site, its host named (the link's text could say anything); not http(s): text only.</summary>
    internal static string LinkPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return TextPage("Caliber datasheet", "This caliber's datasheet link is not a web address:\n" + url);
        static string Html(string s) => System.Net.WebUtility.HtmlEncode(s);
        return "<!doctype html><meta charset=\"utf-8\"><title>Caliber datasheet</title>" +
            "<body style=\"font: 15px system-ui, sans-serif; margin: 40px\"><p>The datasheet is on another site, " + Html(u.Host) + ":</p>" +
            $"<p><a href=\"{Html(u.AbsoluteUri)}\" rel=\"noopener noreferrer\">Open external link</a></p>" +
            $"<p style=\"color: GrayText; word-break: break-all\">{Html(u.AbsoluteUri)}</p></body>";
    }

    static string TextPage(string title, string text) =>
        $"<!doctype html><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(title)}</title>" +
        $"<body style=\"font: 15px system-ui, sans-serif; margin: 40px; white-space: pre-wrap\">{System.Net.WebUtility.HtmlEncode(text)}</body>";

    /// <summary>The bytes GMP's Save writes for this load (GMP's own note on its extra fields included), without moving the load.</summary>
    public static byte[] LoadBytes(System.Xml.Linq.XDocument xml)
    {
        var dir = Directory.CreateTempSubdirectory("gmp-web-");
        try
        {
            var plain = Path.Combine(dir.FullName, "plain.grtload");
            GrtLoadFile.Write(xml, plain);
            var copy = GrtLoadFile.Open(plain);
            var saved = Path.Combine(dir.FullName, "saved.grtload");
            GrtLoadFile.Save(copy, saved);
            return File.ReadAllBytes(saved);
        }
        finally { dir.Delete(true); }
    }
}

public record OpenRequest(string? File);
public record MoveRequest(string Id, string Taken);
public record CopyRequest(bool WithAttachments);
public record RecentRequest(string Path);
public record FieldRequest(string Key, string? Text, int? Choice, bool? Checked);
public record KeyRequest(string Key);
public record UnlockRequest(string Key, bool? AnyCase);
/// <param name="Token">The search the list came from (the db answer's token); without it the last search's list is used.</param>
public record PickRequest(int Index, bool UseStored, int? Token = null);
public record SaveRequest(string? Name, bool Overwrite);
public record LadderRequest(int? Run, bool? Next, bool? Descending);
public record ModelRequest(bool? Bnp1, bool? CompareGrt, double? Bnp1HeatLoss = null, bool? Bnp1Covolume = null, string? Scope = null, string? Id = null);
public record ViewRequest(bool? Dimensioning, bool? ValuesTable, bool? Effect3D, bool? Glow, bool? PropellantGraph, bool? MonoIcons, string? Axis);
public record Bnp1Request(int? Base, string? Ba, bool? UseStore = null);
public record ExpertRequest(bool On);
public record TextSizeRequest(string? Gui, string? Dia, string? Tb);
public record DbEditRequest(string? Password, bool Copy = false);
/// <summary>AppState.ToggleDbEditAsync's answer: GMP's error, the password window, the make-a-copy question's text, the
/// restart after the copy, GMP's "is off" box.</summary>
public record DbEditAnswer(string? Error = null, bool Ask = false, string? MakeCopy = null, bool Restart = false, string? Info = null);
public record LanguageRequest(string? Code);
public record RefreshRequest(bool Confirm);
