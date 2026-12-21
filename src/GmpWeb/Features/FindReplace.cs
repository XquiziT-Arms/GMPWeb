// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>Edit ▸ Find/Replace.. (Ctrl+F) and Continue search.. (F3) like GMP's: the page's find window works on the
/// text box that had the focus (a load field, the note editor) and the search itself runs in GMP's
/// FindReplaceViewModel here. Each request brings the box's text and selection; the view model's Select and Replace
/// calls on a <see cref="WebFindTarget"/> go back as actions for the page to apply (js/find.js). One window for the
/// app, its texts and switches kept in the prefs as GMP keeps them in its session.</summary>
public static class FindReplace
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        var (dialogs, notices) = WebDialogs.New();
        var vm = new FindReplaceViewModel(dialogs, st.Prefs.Find);
        WebFindTarget? target = null;
        var gate = new SemaphoreSlim(1, 1);

        api.MapPost("/find", async (FindRequest r) =>
        {
            await gate.WaitAsync();
            try
            {
                var text = r.Text ?? "";
                var fresh = target == null || target.Id != r.Target || r.Action == "open";
                if (fresh) target = new WebFindTarget(r.Target);
                target!.Text = text;
                target.SelectionStart = Math.Clamp(r.Start, 0, text.Length);
                target.SelectionEnd = Math.Clamp(r.End, 0, text.Length);
                target.IsReadOnly = r.ReadOnly;

                // MainWindowViewModel.Find: FindReplace(target) reloads the shared prefs and takes the target anew; Continue
                // search opens the window instead when nothing was searched yet
                var open = r.Action == "open";
                if (!open)
                {
                    if (r.Find != null) vm.FindText = r.Find;
                    if (r.Replace != null) vm.ReplaceText = r.Replace;
                    if (r.Regex is { } rx) vm.UseRegex = rx;
                    if (r.FromCursor is { } fc) vm.FromCursor = fc;
                    if (r.DoReplace is { } dr) vm.DoReplace = dr;
                    if (r.Action == "continue" && string.IsNullOrEmpty(vm.FindText)) open = true;
                }
                if (open)
                {
                    vm.Reload();
                    vm.SetTarget(target);
                }
                else
                {
                    if (fresh) vm.SetTarget(target);
                    if (r.InSelection is { } sel) vm.InSelection = sel && vm.CanInSelection;
                    switch (r.Action)
                    {
                        case "next": await vm.FindNextAsync(); break;
                        case "continue": await vm.FindNextFromSelectionAsync(); break;
                        case "replace": await vm.ReplaceAsync(); break;
                        case "all": await vm.ReplaceAllAsync(); break;
                        default: return Api.Bad("Unknown find action.");
                    }
                }
                st.Prefs.Save();
                var shown = notices.Notices.ToList();
                notices.Notices.Clear();
                return Results.Json(new
                {
                    opened = open,
                    find = vm.FindText, replace = vm.ReplaceText, regex = vm.UseRegex, fromCursor = vm.FromCursor,
                    doReplace = vm.DoReplace, inSelection = vm.InSelection, canInSelection = vm.CanInSelection,
                    status = vm.Status, actions = target.Take(), notices = shown,
                });
            }
            finally { gate.Release(); }
        });
    }
}

/// <summary>The page's text box as Find's target: its text and selection as the page last sent them, and what the view
/// model asked of it (a selection, a replacement) until the page takes it. Replace selects the new text as GMP's
/// text box does, then the view model goes on to the next match.</summary>
sealed class WebFindTarget(string id) : IFindTarget
{
    readonly List<object> _actions = [];

    public string Id => id;
    public string Text { get; set; } = "";
    public int SelectionStart { get; set; }
    public int SelectionEnd { get; set; }
    public bool IsReadOnly { get; set; }
    public bool IsAlive => true;

    public void Select(int start, int length)
    {
        SelectionStart = start;
        SelectionEnd = start + length;
        _actions.Add(new { kind = "select", start, length });
    }

    public void Replace(int start, int length, string text)
    {
        Text = Text.Remove(start, length).Insert(start, text);
        _actions.Add(new { kind = "replace", start, length, text });
        Select(start, text.Length);
    }

    public List<object> Take()
    {
        var a = _actions.ToList();
        _actions.Clear();
        return a;
    }
}

/// <summary>What the page sends: the action (open, next, continue, replace, all), the box it works on (load and field,
/// or the note) with its text, selection and whether it can be edited, and the window's inputs when it is open.</summary>
public record FindRequest(string Action, string Target, string? Text, int Start, int End, bool ReadOnly,
    string? Find, string? Replace, bool? Regex, bool? FromCursor, bool? DoReplace, bool? InSelection);
