// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb.Features;

/// <summary>Help ▸ Translate Application.. like GMP's TranslateWindow and its Find and Replace window: one editor for
/// the app on GMP's TranslateViewModel (every shipped first translation gmp.&lt;code&gt;.locale plus the user's own
/// .locale files in the user locales folder), described whole to the page after every action (js/translate.js). GMP's
/// file dialogs become: Open.. = the page's upload into the user folder, Save = a file name in that folder (the page
/// asks for one when the destination has no file of its own), Export = a download, and the "save changes?" question
/// at closing is asked on the page per changed file.</summary>
public static class Translate
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        var editor = new TranslateEditor(st);
        api.MapPost("/translate", (TranslateRequest r) => editor.DoAsync(r));
        api.MapGet("/translate/export", () => editor.ExportAsync());
        api.MapPost("/translate/upload", (IFormFile file, string? choice, string? name, bool? overwrite) =>
            editor.UploadAsync(file, choice, name, overwrite == true)).DisableAntiforgery();
    }
}

sealed class TranslateEditor
{
    readonly AppState st;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly IDialogs _dialogs;
    readonly WebDialogs _state;
    GuiLanguages? _languages;
    TranslateViewModel? _vm;
    TranslateSearchViewModel? _search;
    bool _searchOpen;

    public TranslateEditor(AppState app)
    {
        st = app;
        (_dialogs, _state) = WebDialogs.New();
    }

    public async Task<IResult> DoAsync(TranslateRequest r)
    {
        await _gate.WaitAsync();
        try
        {
            if (r.Action == "open" || _vm == null && r.Action == "state") Open();
            if (_vm == null) return Results.Json(new { open = false });
            var vm = _vm;
            var closed = false;
            switch (r.Action)
            {
                case "open":
                case "state":
                    break;
                case "source": if (r.Code != null) vm.ChooseSourceCommand.Execute(r.Code); break;
                case "destination": if (r.Code != null) vm.ChooseDestinationCommand.Execute(r.Code); break;
                case "add": if (r.Code != null && LanguageNames.All.Any(l => l.Code == r.Code)) vm.AddLanguageCommand.Execute(r.Code); break;
                case "select":
                    if (r.Group != null && r.Name != null) vm.Select(r.Group, r.Name);
                    else if (r.Group != null && vm.Groups.FirstOrDefault(g => g.Name == r.Group) is { } g) vm.SelectedRow = g;
                    break;
                case "expand":
                    if (vm.Groups.FirstOrDefault(g => g.Name == r.Group) is { } grp) grp.IsExpanded = r.On ?? !grp.IsExpanded;
                    break;
                case "text": if (r.Text != null && vm.CanEdit) vm.Translation = r.Text; break;
                case "previous": vm.PreviousCommand.Execute(null); break;
                case "next": vm.NextCommand.Execute(null); break;
                case "nextUnprocessed": vm.NextUnprocessedCommand.Execute(null); break;
                case "confirm": if (vm.ConfirmCommand.CanExecute(null)) vm.ConfirmCommand.Execute(null); break;
                case "confirmOrNext": vm.ConfirmOrNext(); break;
                case "test": await vm.TestCommand.ExecuteAsync(null); break;
                case "save":
                case "saveAs":
                    _state.LocalePath = suggested => PathFor(r.Name ?? suggested);
                    try { await (r.Action == "save" ? vm.SaveCommand : vm.SaveAsCommand).ExecuteAsync(null); }
                    finally { _state.LocalePath = null; }
                    break;
                case "close":
                    if (vm.HasChanges && r.Answers == null)
                        return Results.Json(new { ask = ChangedFiles(vm) });   // the page asks Save / Discard / Cancel per file
                    closed = await CloseAsync(vm, r.Answers ?? []);
                    break;
                case "findReplace":
                    _search ??= new TranslateSearchViewModel(_dialogs, vm, _languages!, st.Prefs.Translate);
                    _searchOpen = true;
                    break;
                case "closeSearch": _searchOpen = false; break;
                case "searchSet": case "searchAll": case "replaceAll": case "undo": case "pickResult":
                    if (_search == null) break;
                    TakeSearch(r);
                    switch (r.Action)
                    {
                        case "searchAll":
                            if (_search.CanUndo && r.On != true) return Results.Json(new { askReset = true });   // GRT's reset-undo alert first
                            _state.Yes = true;
                            try { await _search.SearchAllCommand.ExecuteAsync(null); }
                            finally { _state.Yes = false; }
                            break;
                        case "replaceAll": await _search.ReplaceAllCommand.ExecuteAsync(null); break;
                        case "undo": _search.UndoCommand.Execute(null); break;
                        case "pickResult":
                            if (r.Index is { } i && i >= 0 && i < _search.Results.Count) _search.SelectedResult = _search.Results[i];
                            break;
                    }
                    break;
                default: return Api.Bad("Unknown translate action.");
            }
            st.Prefs.Save();
            return Results.Json(closed ? new { open = false, notices = TakeNotices() } : State(vm));
        }
        finally { _gate.Release(); }
    }

    /// <summary>File ▸ Export: the source language as a .locale file, downloaded (GMP writes it where its dialog said).</summary>
    public async Task<IResult> ExportAsync()
    {
        await _gate.WaitAsync();   // Not a blocking Wait on a request thread
        try
        {
            if (_vm == null) return Api.Bad("The translation editor is not open.");
            var src = _vm.Source;
            return Results.File(new System.Text.UTF8Encoding(false).GetBytes(src.ToXml()), "application/xml", src.Code + ".locale");
        }
        finally { _gate.Release(); }
    }

    /// <summary>File ▸ Open..: the browser's file lands in the user locales folder (a different file of that name there
    /// is replaced only after the page asked), then it is opened as GMP opens a chosen file. A language with unsaved
    /// changes is asked about first (choice = save | discard).</summary>
    public async Task<IResult> UploadAsync(IFormFile file, string? choice, string? name, bool overwrite)
    {
        await _gate.WaitAsync();
        try
        {
            if (_vm == null) return Api.Bad("The translation editor is not open.");
            if (file.Length > 4 * 1024 * 1024) return Api.Bad($"{file.FileName} is too large for a .locale file.");
            byte[] bytes;
            using (var ms = new MemoryStream()) { await file.CopyToAsync(ms); bytes = ms.ToArray(); }
            string code;
            try { code = LocaleFile.Parse(System.Text.Encoding.UTF8.GetString(bytes)).Code; }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                return Api.Bad($"Can't read {file.FileName}: {e.Message}");
            }
            var folder = UserFolder();
            if (folder == null) return Api.Bad("There is no user locales folder to keep the file in.");
            var path = Path.Combine(folder, LocaleFile.LocaleName(Path.GetFileName(file.FileName)));
            // the loaded language of that code has unsaved changes: GMP asks Save / Discard / Cancel before it is replaced,
            // and nothing is written before the answer
            if (choice == null && ChangedFiles(_vm).FirstOrDefault(f => f.Code == code) is { } changed)
                return Results.Json(new { askChanged = changed });
            if (choice is not (null or "save" or "discard")) return Results.Json(State(_vm));
            // Save, when the edits' own file is the one the upload goes to: GMP saves them first (its open of that file asks,
            // saves and reads it again), so the save can't write over the upload; replacing the saved file is asked next
            if (choice == "save" && Files(_vm).FirstOrDefault(f => f.HasChanges && f.Code == code) is { } edited && OwnFile(edited)
                && string.Equals(Path.GetFullPath(edited.Path!), Path.GetFullPath(path), StringComparison.Ordinal))
            {
                await OpenAsync(path, SaveChoice.Save, name);
                if (edited.HasChanges) return Results.Json(State(_vm));   // not saved (GMP said why)
            }
            if (File.Exists(path) && !overwrite && !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return Results.Json(new { askOverwrite = Path.GetFileName(path) });
            try { AtomicFile.WriteAllBytes(path, bytes); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Api.Bad($"Can't keep {Path.GetFileName(path)}: {e.Message}");
            }
            await OpenAsync(path, choice == "save" ? SaveChoice.Save : SaveChoice.Discard, name);
            return Results.Json(State(_vm));
        }
        finally { _gate.Release(); }
    }

    /// <summary>GMP's File ▸ Open.. of <paramref name="path"/>, its unsaved question answered <paramref name="answer"/>
    /// (a save that needs a file name gets <paramref name="name"/>).</summary>
    async Task OpenAsync(string path, SaveChoice answer, string? name)
    {
        _state.NextLocalePath = path;
        _state.LocaleChanged = _ => answer;
        _state.LocalePath = suggested => PathFor(name ?? suggested);
        try { await _vm!.OpenCommand.ExecuteAsync(null); }
        finally { (_state.NextLocalePath, _state.LocaleChanged, _state.LocalePath) = (null, null, null); }
        st.Prefs.Save();
    }

    // ---- the editor ------------------------------------------------------------------------------------------------

    void Open()
    {
        if (_vm != null) return;
        _languages = st.Languages;   // GMP's one list: a saved file shows in Change GUI language.. at once
        _vm = new TranslateViewModel(_dialogs, _languages, st.Prefs.Translate);
        _vm.ShowLoadErrorsAsync().GetAwaiter().GetResult();   // alerts → notices
        _search = null;
        _searchOpen = false;
    }

    /// <summary>GMP's CanCloseAsync with the page's answers per changed file (by code); Save without a file of its own
    /// takes the name the page gave. A Cancel, or a save that failed, keeps the editor.</summary>
    async Task<bool> CloseAsync(TranslateViewModel vm, IReadOnlyList<TranslateAnswer> answers)
    {
        var byFile = ChangedFiles(vm).ToDictionary(f => f.File, f => f.Code, StringComparer.Ordinal);
        TranslateAnswer? Answer(string file) => byFile.TryGetValue(file, out var code) ? answers.FirstOrDefault(a => a.Code == code) : null;
        _state.LocaleChanged = file => Answer(file)?.Choice switch { "save" => SaveChoice.Save, "discard" => SaveChoice.Discard, _ => SaveChoice.Cancel };
        _state.LocalePath = suggested =>
        {
            var code = Path.GetFileNameWithoutExtension(suggested);
            return PathFor(answers.FirstOrDefault(a => a.Code == code)?.Name ?? suggested);
        };
        bool ok;
        try { ok = await vm.CanCloseAsync(); }
        finally { (_state.LocaleChanged, _state.LocalePath) = (null, null); }
        if (!ok) return false;
        _vm = null;
        _search = null;
        _searchOpen = false;
        return true;
    }

    /// <summary>The languages with unsaved changes as CanCloseAsync asks about them: the destination first, then by
    /// code; File = the name GMP's question shows; NeedsName when a save must be given a file name.</summary>
    List<TranslateChanged> ChangedFiles(TranslateViewModel vm) =>
        Files(vm).Where(f => f.HasChanges).Distinct()
            .OrderBy(f => f == vm.Destination ? 0 : 1).ThenBy(f => f.Code, StringComparer.Ordinal)
            .Select(f => new TranslateChanged(f.Code, LocaleFile.LocaleName(f.Path is { } p ? Path.GetFileName(p) : f.Code), !OwnFile(f))).ToList();

    // The view model keeps its languages to itself (its CanCloseAsync walks them); the page's question needs the same
    // list, read from that field. Should GMP rename it, only the source and the destination are asked about.
    static readonly System.Reflection.FieldInfo? LoadedField =
        typeof(TranslateViewModel).GetField("_loaded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    static IEnumerable<LocaleFile> Files(TranslateViewModel vm) =>
        LoadedField?.GetValue(vm) is Dictionary<string, LocaleFile> loaded ? loaded.Values : new[] { vm.Source, vm.Destination }.OfType<LocaleFile>();

    bool OwnFile(LocaleFile f) => f.Path is { } p && Path.GetDirectoryName(p) is { } dir && _languages != null && !GuiLanguages.SameFolder(dir, _languages.Folder);

    string? UserFolder()
    {
        if (_languages?.UserFolder is not { } u) return null;
        try { Directory.CreateDirectory(u); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return u;
    }

    /// <summary>A save's path: the given name (its own file name only, .locale appended) in the user locales folder.</summary>
    string? PathFor(string name)
    {
        var file = Path.GetFileName(name.Trim());
        if (file.Length == 0 || UserFolder() is not { } folder) return null;
        return Path.Combine(folder, LocaleFile.LocaleName(file));
    }

    void TakeSearch(TranslateRequest r)
    {
        var s = _search!;
        if (r.SearchIn is { } w) s.SearchIn = w == 1 && s.HasDestination ? 1 : 0;
        if (r.Find != null) s.FindText = r.Find;
        if (r.Replace != null) s.ReplaceText = r.Replace;
        if (r.Regex is { } rx) s.UseRegex = rx;
        if (r.CaseSensitive is { } cs) s.CaseSensitive = cs;
    }

    List<string> TakeNotices()
    {
        var shown = _state.Notices.ToList();
        _state.Notices.Clear();
        return shown;
    }

    object State(TranslateViewModel vm)
    {
        static object Item(TranslateLanguageItem i) => new { code = i.Code, label = i.Header, enabled = i.IsEnabled };
        var d = vm.Destination;
        return new
        {
            open = true,
            title = vm.Title,
            source = new { code = vm.Source.Code, label = vm.SourceLabel },
            destination = d == null ? null : new { code = d.Code, label = vm.DestinationLabel },
            destinationLabel = vm.DestinationLabel,
            file = vm.FileText,
            sourceItems = vm.SourceItems.Select(Item).ToList(),
            destinationItems = vm.DestinationItems.Select(Item).ToList(),
            addItems = vm.AddItems.Select(Item).ToList(),
            groups = vm.Groups.Select(g => new
            {
                name = g.Name, header = g.Header, pencil = g.Pencil, expanded = g.IsExpanded,
                entries = g.Entries.Select(e => new { name = e.Name, id = e.Id, text = e.Text, unedited = e.Unedited, changed = e.Changed }).ToList(),
            }).ToList(),
            selected = vm.Selected?.Id,
            selectedGroup = (vm.SelectedRow as TranslateGroupRow)?.Name,
            keyName = vm.KeyName,
            sourceText = vm.SourceText,
            translation = vm.Translation,
            canEdit = vm.CanEdit,
            isAlert = vm.IsAlert,
            isFirst = vm.IsFirstTranslation,
            canConfirm = vm.ConfirmCommand.CanExecute(null),
            progress = vm.Progress,
            hasChanges = vm.HasChanges,
            needsName = d != null && !OwnFile(d),
            search = _search == null ? null : new
            {
                open = _searchOpen,
                title = _search.Title,
                inItems = _search.SearchInItems,
                searchIn = _search.SearchIn,
                find = _search.FindText, replace = _search.ReplaceText, regex = _search.UseRegex, caseSensitive = _search.CaseSensitive,
                caption = _search.SearchCaption,
                results = _search.Results.Select(x => new { id = x.Id, group = x.Group, name = x.Name, line = x.Line }).ToList(),
                selected = _search.SelectedResult is { } sr ? _search.Results.IndexOf(sr) : -1,
                canReplace = _search.CanReplace, canUndo = _search.CanUndo,
            },
            notices = TakeNotices(),
        };
    }
}

/// <summary>A language with unsaved changes: its code, the file name GMP's question names, and whether a save needs a name.</summary>
public sealed record TranslateChanged(string Code, string File, bool NeedsName);

/// <summary>The page's answer for one changed file: save | discard | cancel, with the file name for a save that needs one.</summary>
public sealed record TranslateAnswer(string Code, string Choice, string? Name);

public sealed record TranslateRequest(string Action, string? Code, string? Group, string? Name, string? Text, bool? On, int? Index,
    IReadOnlyList<TranslateAnswer>? Answers, int? SearchIn, string? Find, string? Replace, bool? Regex, bool? CaseSensitive);
