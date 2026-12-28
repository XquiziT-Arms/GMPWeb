// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;
using Grt.App.ViewModels;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace GmpWeb;

// GMP's dialog windows (the ★ assistants, Extras, the database editors…) in a browser: each is a Tool the server
// keeps, described to the page as rows of inputs and values plus the buttons it offers. The page draws every tool
// with the same code (app.js: GMP.tool) and sends back each input change and each button press.
//
// Contract (JSON the page gets from /api/tool/...):
//   { id, title, wide, rows: [row…], actions: [{ name, label, primary, enabled }], message }
// row kinds (ToolRow.Kind):
//   heading   label                         a bold line
//   note      text                          a paragraph (tone: "err" | "dim" | "warn" | null)
//   info      label, text, unit             a read-only value
//   text      label, text, unit, error, tip an input (ToolRow.Input); the page sends { key, text }; with min / max / step / value a
//             slider under the box (GMP's Slider), its change goes to sliderKey (or key) as { text }
//   select    label, choices, choice        a drop-down; the page sends { key, choice }
//   check     label, checked                a checkbox; the page sends { key, checked }
//   table     cols, cells (string[][])      a table; optional pick: true makes rows clickable, the page sends { key, choice: rowIndex };
//                                           action: a double-click on a row runs it with the row index; menu: a right-click on a row
//                                           selects it and shows these actions (GMP's list ContextMenu); tree: the list has group rows,
//                                           the keys send { key, choice, text: "select" | "toggle" | "open" | "close" };
//                                           selected, lead: several rows can be selected (ToolRow.Selected)
//   svg       text                          an SVG picture (the server's own markup)
//   button    label, action, text           a button inside the rows that runs an action (text: a row label before it)
//   tabs      choices, choice               a tab strip; the page sends { key, choice }
//   panel     rows                          rows drawn as one block (a column of a group that scrolls on its own)
// A Do() answer: { tool (the same JSON again), close, reload, download } — download is a file the page saves (name, text, type); — close ends the dialog, reload re-reads the load.

public sealed class ToolRow
{
    public string Kind { get; init; } = "info";
    public string? Key { get; init; }
    public string? Label { get; init; }
    public string? Text { get; init; }
    public string? Unit { get; init; }
    public string? Error { get; init; }
    public string? Tip { get; init; }
    public string? Tone { get; init; }
    public IReadOnlyList<string>? Choices { get; init; }
    public int? Choice { get; init; }
    public bool? Checked { get; init; }
    public bool? ReadOnly { get; init; }
    public IReadOnlyList<string>? Cols { get; init; }
    public IReadOnlyList<IReadOnlyList<string>>? Cells { get; init; }
    public bool? Pick { get; init; }
    /// <summary>Table rows drawn bold (GMP's semibold rows: the lowest-SD charge).</summary>
    public IReadOnlyList<int>? Bold { get; init; }
    /// <summary>A check box per row (null: none on that row); a tick sends { key, choice: i, checked }. A table's Label is the
    /// check column's header (GMP's AutoFit_Use_Column), empty when null.</summary>
    public IReadOnlyList<bool?>? Checks { get; init; }
    /// <summary>Rows shown muted (Powder Calibration's charges ticked off).</summary>
    public IReadOnlyList<int>? Dim { get; init; }
    /// <summary>Rows drawn as buttons (GMP 1.1.43's Report Designer list): per row "blue" (a built-in report),
    /// "orange" (your own) or null (a plain row).</summary>
    public IReadOnlyList<string?>? RowButtons { get; init; }
    public IReadOnlyList<string?>? Sort { get; init; }
    public string? Action { get; init; }
    public IReadOnlyList<ToolAction>? Menu { get; init; }
    /// <summary>A buttons row's buttons (see <see cref="ButtonRow"/>).</summary>
    public IReadOnlyList<ToolAction>? Buttons { get; init; }
    public bool? Tree { get; init; }
    /// <summary>A table whose rows can be selected together (GMP's SelectionMode="Multiple": the database windows): the
    /// selected rows, <see cref="Choice"/> the one the details show. Ctrl / Cmd+click sends { key, choice, text: "add" } (the row
    /// in or out), Shift+click and Shift+Up / Down "range" (from the last single pick to the row), Ctrl / Cmd+A "all". Null: one
    /// row at a time.</summary>
    public IReadOnlyList<int>? Selected { get; init; }
    /// <summary>With <see cref="Selected"/>: the row the last click or key was on, where the arrow keys go on from.</summary>
    public int? Lead { get; init; }
    /// <summary>A table whose column widths the user drags and the page keeps under this name (GMP's DbColumnPrefs table:
    /// "caliber", "projectile", "propellant").</summary>
    public string? Widths { get; init; }
    /// <summary>A table: the Do the Delete key runs on the focused list (GMP's Delete on a list = its Remove button).</summary>
    public string? Delete { get; init; }
    /// <summary>A row shown in a group with others (side by side) when the page is wide: the same group name.</summary>
    public string? Group { get; init; }
    /// <summary>A panel's rows.</summary>
    public IReadOnlyList<ToolRow>? Rows { get; init; }
    /// <summary>An svg row drawn at its box's width: the Set key that takes the width (see <see cref="Svg"/>).</summary>
    public string? Fit { get; init; }
    /// <summary>A list row's items (GMP's templated ListBox: the powder search's results).</summary>
    public IReadOnlyList<ToolItem>? Items { get; init; }
    /// <summary>An input row whose label is emphasised (the Cartridge Designer's important values).</summary>
    public bool? Strong { get; init; }
    /// <summary>A slider under an input's box (Powder Calibration's parameters, GMP's Slider): its range, step and value.</summary>
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public double? Value { get; init; }
    /// <summary>The key the slider's change is sent to; the input's key when null.</summary>
    public string? SliderKey { get; init; }
    /// <summary>A text box whose value is sent while it is typed (GMP's live TextBox binding), not only on Enter / blur.</summary>
    public bool? Live { get; init; }
    /// <summary>GMP's PlaceholderText in an empty text box (the burn rate chart's search).</summary>
    public string? Placeholder { get; init; }
    /// <summary>A "…" button after the box (the Cartridge Designer's Datasheet URL / Description, GMP's EditTextCommand): its tip;
    /// the page opens its text editor on the box's value and sends the result as the row's Set.</summary>
    public string? Editor { get; init; }
    /// <summary>GMP's ◇ "Important information about this value" (PropertyGrid's HasInfoWindow): a Do action that opens the info window.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("info")] public string? InfoAction { get; init; }
    /// <summary>GMP's ✎ (PropertyGrid's HasEdit, Field_Edit): a Do action that opens the value's editor.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("edit")] public string? EditAction { get; init; }
    /// <summary>A text button beside the box (the Report Designer's Rename, GMP's RenameButton docked right of the name box):
    /// its label and the Do action it runs (null = disabled).</summary>
    public string? ButtonLabel { get; init; }
    public string? ButtonAction { get; init; }
    /// <summary>GMP's TextBox MaxLength (the Report Designer's one-character Decimals box).</summary>
    public int? MaxLength { get; init; }
    /// <summary>GMP's FieldKeys on the box (the calibration window's boxes, the Cartridge Designer's rows): Enter commits and leaves it, Enter again reopens it selected,
    /// the first click selects its value.</summary>
    public bool? FieldKeys { get; init; }
    /// <summary>A text row's unit picker in place of its unit text (GMP's ComboBox beside the calibration window's pc / pcd):
    /// the unit labels in <see cref="Choices"/>, the picked one in <see cref="Choice"/>; a pick sends { key: UnitKey, choice }.</summary>
    public string? UnitKey { get; init; }
    public string? UnitTip { get; init; }
    /// <summary>GMP's ruler after the unit text (the Cartridge Designer's rows): the Do action that cycles the row's
    /// unit; its tip is <see cref="UnitTip"/>.</summary>
    public string? Ruler { get; init; }
    /// <summary>A chart row: GMP's ChartView data as the page's chart JSON (StateJson.Chart), drawn by the page's own chart function.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("chart")] public object? ChartData { get; init; }

    public static ToolRow Heading(string label) => new() { Kind = "heading", Label = label };
    public static ToolRow Note(string text, string? tone = null, string? group = null) => new() { Kind = "note", Text = text, Tone = tone, Group = group };
    /// <summary>A shown value; with a key the row can be clicked (GMP's ListBox selection): the page sends the key as a Set.</summary>
    public static ToolRow Info(string label, string? text, string? unit = null, string? group = null, string? tone = null, string? key = null) => new() { Kind = "info", Label = label, Text = text, Unit = unit, Group = group, Tone = tone, Key = key };
    /// <summary>An input; tone "sel" marks it as the selected row (the Cartridge Designer's bar).</summary>
    /// <summary><paramref name="action"/>: GMP's ★ / "…" button after the box (an assistant or editor for the value); the
    /// page sends it as a Do.</summary>
    public static ToolRow Input(string key, string label, string? text, string? unit = null, string? error = null, string? tip = null, bool readOnly = false, string? group = null,
        bool strong = false, string? tone = null, string? action = null, (double Min, double Max, double Step, double Value)? slider = null, string? sliderKey = null, bool live = false,
        string? editor = null, string? info = null, string? edit = null, string? button = null, string? buttonAction = null, int? maxLength = null, bool fieldKeys = false,
        (string Key, IReadOnlyList<string> Choices, int Choice, string? Tip)? units = null, (string Action, string? Tip)? ruler = null)
        => new() { Kind = "text", Key = key, Label = label, Text = text, Unit = unit, Error = error, Tip = tip, ReadOnly = readOnly ? true : null, Group = group, Strong = strong ? true : null, Tone = tone, Action = action,
            Min = slider?.Min, Max = slider?.Max, Step = slider?.Step, Value = slider?.Value, SliderKey = slider == null ? null : sliderKey, Live = live ? true : null, Editor = editor, InfoAction = info, EditAction = edit,
            ButtonLabel = button == null ? null : Strings.WithoutAccessKey(button), ButtonAction = buttonAction, MaxLength = maxLength, FieldKeys = fieldKeys ? true : null,
            UnitKey = units?.Key, Choices = units?.Choices, Choice = units?.Choice, UnitTip = units?.Tip ?? ruler?.Tip, Ruler = ruler?.Action };
    public static ToolRow Select(string key, string label, IReadOnlyList<string> choices, int choice, string? group = null, bool readOnly = false, string? action = null)
        => new() { Kind = "select", Key = key, Label = label, Choices = choices, Choice = choice, Group = group, ReadOnly = readOnly ? true : null, Action = action };
    public static ToolRow Tabs(string key, IReadOnlyList<string> choices, int choice, string? group = null)
        => new() { Kind = "tabs", Key = key, Choices = choices, Choice = choice, Group = group };
    public static ToolRow Panel(IReadOnlyList<ToolRow> rows, string? group = null) => new() { Kind = "panel", Rows = rows, Group = group };
    /// <summary>GMP's templated ListBox (the powder search's result list): a title line over a wrap of toned cells per item,
    /// a pressure mark at the right; picked, keyed and menued like a <see cref="Table"/>.</summary>
    public static ToolRow List(string key, IReadOnlyList<ToolItem> items, int? selected = null, IReadOnlyList<ToolAction>? menu = null, string? delete = null, string? group = null)
        => new() { Kind = "list", Key = key, Items = items, Pick = true, Choice = selected, Menu = menu, Delete = delete, Group = group };
    public static ToolRow Check(string key, string label, bool on, string? group = null, bool readOnly = false, string? tip = null) =>
        new() { Kind = "check", Key = key, Label = label, Checked = on, Group = group, ReadOnly = readOnly ? true : null, Tip = tip };
    /// <summary><paramref name="sort"/>: a name per column (null for an unsortable one); a click on the header sends it as
    /// the row's Text, like GMP's sort buttons over the database lists. <paramref name="action"/>: a double-click on a row
    /// sends it as a Do with the row's index (GMP's double-tap on a list).</summary>
    public static ToolRow Table(string key, IReadOnlyList<string>? cols, IReadOnlyList<IReadOnlyList<string>> cells, bool pick = false, int? selected = null, IReadOnlyList<int>? bold = null,
        IReadOnlyList<bool?>? checks = null, IReadOnlyList<int>? dim = null, string? group = null, IReadOnlyList<string?>? sort = null, string? action = null,
        IReadOnlyList<ToolAction>? menu = null, bool tree = false, string? delete = null, string? widths = null,
        IReadOnlyList<int>? selectedRows = null, int? lead = null, IReadOnlyList<string?>? rowButtons = null)
        => new() { Kind = "table", Key = key, Cols = cols, Cells = cells, Pick = pick ? true : null, Choice = selected, Bold = bold, Checks = checks, Dim = dim, Group = group, Sort = sort, Action = action,
            Menu = menu, Tree = tree ? true : null, Delete = delete, Widths = widths, Selected = selectedRows, Lead = lead, RowButtons = rowButtons };
    /// <summary>The page sets the markup as HTML. Elements with data-pick="i" send { key, choice: i } when clicked.</summary>
    /// <summary>A multi-line editor; the whole text comes back in ToolInput.Text on blur.</summary>
    public static ToolRow TextArea(string key, string label, string text, string? group = null, string? editor = null)
        => new() { Kind = "textarea", Key = key, Label = label, Text = text, Group = group, Editor = editor };
    /// <summary><paramref name="fit"/>: a Set key the page sends the row's box width to when the picture was drawn for another
    /// width (GMP's controls that fill their column: DbWindow's drawing and vivacity chart), so the server draws it at the box's size.</summary>
    public static ToolRow Svg(string markup, string? key = null, string? group = null, string? fit = null) => new() { Kind = "svg", Text = markup, Key = key, Group = group, Fit = fit };
    public static ToolRow Chart(object chart, string? key = null, string? group = null) => new() { Kind = "chart", ChartData = chart, Key = key, Group = group };
    /// <summary><paramref name="text"/>: a row label before the button (GMP's "Gas-Leakage (gas losses)   Edit..").</summary>
    /// <summary>GMP's ProgressBar 0..1 (the powder calibration's fit): a bar across the dialog.</summary>
    public static ToolRow Progress(double value, string? group = null) => new() { Kind = "progress", Value = value, Group = group };
    public static ToolRow Button(string label, string action, string? group = null, string? text = null) => new() { Kind = "button", Label = Strings.WithoutAccessKey(label), Action = action, Group = group, Text = text };
    /// <summary>A row of buttons like GMP's StackPanel of dialog buttons (the powder search's Sort by / Results: Text / Results: HTML
    /// over its result list): each a <see cref="ToolAction"/> run like a footer button, one with a <see cref="ToolAction.Menu"/> opens
    /// its items as a popup (GMP's Button.Flyout MenuFlyout).</summary>
    public static ToolRow ButtonRow(IReadOnlyList<ToolAction> buttons, string? group = null) => new() { Kind = "buttons", Buttons = buttons, Group = group };

    /// <summary>GMP's column filters over the caliber list: a button per filter opens its ticks, <paramref name="text"/>
    /// after them says how many are listed. A tick sends { key, choice: the filter, text: the group's key (none = All), checked }.</summary>
    public static ToolRow FilterBar(string key, IReadOnlyList<ToolFilter> filters, string text) => new() { Kind = "filters", Key = key, Filters = filters, Text = text };
    /// <summary>A filters row's filters (see <see cref="FilterBar"/>).</summary>
    public IReadOnlyList<ToolFilter>? Filters { get; init; }
}

/// <summary>One of GMP's column filters (ColumnFilterViewModel): its button's text, the All tick (null = some groups ticked), whether
/// it leaves anything out, and its groups.</summary>
public sealed record ToolFilter(string Text, bool? All, bool Active, IReadOnlyList<ToolFilterChoice> Choices)
{
    public static IReadOnlyList<ToolFilter> Of(DbPickerViewModel picker) =>
        picker.ColumnFilters.Select(f => Of(f)).ToList();

    public static ToolFilter Of(ColumnFilterViewModel f) =>
        new(f.ButtonText, f.All, f.IsActive, f.Choices.Select(c => new ToolFilterChoice(c.Key, c.Text, c.IsOn)).ToList());
}

/// <summary>A filter's group: its key ("" = the blank ones), "SAAMI (24)" and its tick.</summary>
public sealed record ToolFilterChoice(string Key, string Text, bool On);

/// <summary>A footer button. With <paramref name="Picture"/> (SVG markup) the page draws that picture as a PNG and sends it
/// with the action (GMP's windows that save themselves as a picture). With <paramref name="Upload"/> (a file type list
/// like ".caliber,.xml") the page asks for a file first and the action gets its path in a temporary folder (GMP's file
/// open dialogs).</summary>
/// <summary>A dialog's button. Key: GMP's window key for it ("Ctrl+Shift+N"; the page's Ctrl / Cmd), shown as the button's tip.
/// Default: GMP's IsDefault button, run by Enter in the dialog (not in a multi-line box, a list box or on a button).
/// Menu: GMP's Button.Flyout (the powder search's Sort by): the button opens these items as a popup instead of running.
/// Multiple: with an Upload, GMP's AllowMultiple file dialog (the database windows' Import..): the page lets the user
/// pick several files, sent in one upload, and the action gets their paths one per line.
/// Folder: with an Upload ("" for any file), GMP's OpenFolderAsync (Bring back changes…): the page lets the user pick a folder and
/// sends its files with their relative paths and write times (a filter in GMP.tool.folders by the tool's name may leave some at
/// home); the action gets the picked folder's path. Only <see cref="ITool.FolderUploads"/> actions take it.</summary>
/// <remarks>Copy: the answer's <see cref="ToolResult.Copy"/> goes on the browser's clipboard (the Ballistic calculator's Copy table,
/// GMP's CopyText); the page starts the clipboard write in the click itself and fills it when the answer comes, as Safari
/// wants a click for it.</remarks>
public sealed record ToolAction(string Name, string Label, bool Primary = false, bool Enabled = true, string? Picture = null, string? Upload = null, double Scale = 2,
    string? Key = null, bool Default = false, bool? Check = null, bool Page = false, IReadOnlyList<ToolAction>? Menu = null, bool Multiple = false, bool Folder = false,
    bool Copy = false, string? Tip = null)
{
    /// <summary>GMP's Alt letter ("_Save") taken out: the page's buttons and menu items have no access keys, so a
    /// caption from GMP's strings or view models shows without the "_".</summary>
    public string Label { get; init; } = Strings.WithoutAccessKey(Label);

    /// <summary>A line in a <see cref="ToolMenu"/>.</summary>
    public static ToolAction Separator => new("-", "-");
}

/// <summary>One menu of GMP's window menu bar (ShotGroupWindow's File / Edit): its header and its items in GMP's order, with
/// <see cref="ToolAction.Separator"/> lines. An item with Page = true is run by the page itself (the shot groups' Fit and Paste
/// picture: the view box and the browser's clipboard live there), the others are sent like the footer buttons.</summary>
public sealed record ToolMenu(string Label, IReadOnlyList<ToolAction> Items)
{
    public string Label { get; init; } = Strings.WithoutAccessKey(Label);
}

/// <summary>One item of a <see cref="ToolRow.List"/>: its title line, its cells (wrapped under the title) and GMP's pressure
/// mark at the right ("hazard" / "warn" / null).</summary>
public sealed record ToolItem(string Title, IReadOnlyList<ToolCell> Cells, string? Mark = null);

/// <summary>A list item's cell: its text, bold or not, and its tone = GMP's SynthTones: -1 plain, -2 the danger colour, 0..5 the
/// deviation bands GrtSynthBand0..5.</summary>
public sealed record ToolCell(string Text, bool Bold = false, int Tone = -1);

/// <summary>A file the page saves for the user (GMP's file save dialogs): its name, text and media type.</summary>
/// <summary>A file the page downloads; Show = GMP's "Show exported file": the page also opens it in a new tab when the
/// browser can show the type. Download = false: a file only shown (GMP's "Show the result list"), downloaded when the
/// tab is blocked.</summary>
public sealed record ToolFile(string Name, string Text, string Type = "application/octet-stream", bool Base64 = false, bool Show = false,
    bool Download = true);

/// <summary>What the page sent for one input: exactly one of the three is set.</summary>
public sealed record ToolInput(string? Text, int? Choice, bool? Checked);

/// <summary>The answer to a button: close the dialog, re-read the load (the tool changed it), a message to show, a file to
/// download, another tool to open over this one (Open = its name; the page passes this dialog's id as the argument "tool"),
/// and data for the page (a closing result's Data is what the page's tool.open resolves with). Open = "db:caliber" asks the page
/// for its own database picker instead (GMP's PickAsync): the pick comes back as the action "db" with "index" or "index stored".
/// Copy: text for the browser's clipboard (an action with <see cref="ToolAction.Copy"/>).</summary>
public sealed record ToolResult(bool Close = false, bool Reload = false, string? Message = null, ToolFile? Download = null,
    string? Open = null, string? Data = null, string? Notify = null, ToolAsk? Ask = null, string? Copy = null)
{
    public static readonly ToolResult Stay = new();
    public static readonly ToolResult Done = new(Close: true, Reload: true);
    public static readonly ToolResult Cancel = new(Close: true);
}

/// <summary>A refusal the page shows beside the dialog (an input that can't be parsed, a step that can't run).</summary>
public sealed class ToolError(string message) : Exception(message);

/// <summary>A dialog's picture kept while what it is drawn from stays the same: a busy dialog is read again every 400 ms
/// (the page's poll), so its charts are drawn again only when their inputs change. Used under the dialog's gate.</summary>
public sealed class RenderedSvg<TKey>
{
    (TKey Key, string Svg)? _last;

    public string Get(TKey key, Func<string> draw)
    {
        if (_last is { } last && EqualityComparer<TKey>.Default.Equals(last.Key, key)) return last.Svg;
        var svg = draw();
        _last = (key, svg);
        return svg;
    }
}

/// <summary>GMP's PromptWindow over the window: a title, a text and a button per answer (the first is GMP's IsDefault, the last
/// its IsCancel = what ✕ and Escape answer), with GMP's AddCheckBox line when <paramref name="Check"/> is set. The page asks it
/// over the dialog and sends the pressed button's Name as the action with the data "yes", or the box's "true" / "false" when
/// the question has one; a button without a name sends nothing (the powder search's Cancel). A GMP command that waits on the
/// answer (ConfirmAsync, AskDuplicateAsync, AskGunNoMatchAsync) keeps waiting until the action comes. List: GMP's
/// ConfirmListAsync, a read-only scrolling text under the question. Input: GMP's AskTextAsync (a User line's
/// name and Ba in the Kolbe list), a one-line box starting with this text; the first button sends the box's text as its data.</summary>
public sealed record ToolAsk(string Title, string Text, IReadOnlyList<ToolAction> Buttons, string? Check = null, string? List = null, string? Input = null)
{
    /// <summary>GMP's ConfirmAsync under the app title: Yes runs <paramref name="yes"/>'s action, Cancel <paramref name="no"/>'s (none = nothing).</summary>
    public static ToolAsk Confirm(string text, string yes, string yesAction, string? noAction = null) =>
        new(Strings.Plain("AppTitle"), text, [new(yesAction, yes), new(noAction ?? "", Strings.Plain("Cancel"))]);

    /// <summary>GMP's ConfirmListAsync (PromptWindow.Confirm with AddReadOnlyText): the question over <paramref name="list"/>.</summary>
    public static ToolAsk ConfirmList(string text, string list, string yes, string yesAction) =>
        Confirm(text, yes, yesAction) with { List = list };
}

public interface ITool
{
    string Title { get; }
    /// <summary>A wider dialog (tables, pictures).</summary>
    bool Wide => false;
    /// <summary>GMP's window Closing: the action the dialog's ✕ and Escape run instead of closing it (the window's Close with its
    /// unsaved question; while the question shows, its Cancel). Null = the dialog closes at once.</summary>
    string? CloseAction => null;
    /// <summary>GMP's Help.Topic for this window: the doku page F1 opens while the dialog has the focus (Help.Install's
    /// tunnelling KeyDown). Null = GMP's default, the help's start page.</summary>
    string? Help => null;
    IReadOnlyList<ToolRow> Rows();
    IReadOnlyList<ToolAction> Actions();
    /// <summary>GMP's window menu bar, drawn under the title (the shot groups window); null = no menu, the buttons alone.</summary>
    IReadOnlyList<ToolMenu>? Menus => null;
    /// <summary>GMP's window DragDrop (the powder calibration's OnDrop): files dropped anywhere on the dialog with one of the
    /// action's Upload extensions are sent to its Name through the upload route, one request each, while it is Enabled. Null =
    /// the dialog takes no drop.</summary>
    ToolAction? Drop => null;
    /// <summary>An input changed. Throws <see cref="ToolError"/> to refuse it.</summary>
    void Set(string key, ToolInput input);
    /// <summary>A button was pressed (ToolAction.Name, or a button row's Action).</summary>
    Task<ToolResult> DoAsync(string action);
    /// <summary>A button was pressed that sends data with it (an action with a Picture: the PNG as a data URL; an
    /// <see cref="Uploads"/> action: the uploaded file's server path).</summary>
    Task<ToolResult> DoAsync(string action, string? data) => DoAsync(action);
    /// <summary>The actions whose data is a file's path (ToolAction.Upload, Drop): only the upload route runs them, with the file
    /// it saved; /do refuses them, so the page can never name a server path. The upload route refuses every other action.</summary>
    IReadOnlyCollection<string> Uploads => [];
    /// <summary>The <see cref="Uploads"/> actions that take several files at once (ToolAction.Multiple); the others get the first.</summary>
    IReadOnlyCollection<string> MultiUploads => [];
    /// <summary>The <see cref="Uploads"/> actions that take a picked folder (ToolAction.Folder): the files keep their relative
    /// paths and write times, and the action gets the folder's path (gone after the action: a tool that keeps it moves it).</summary>
    IReadOnlyCollection<string> FolderUploads => [];
    /// <summary>The dialog closed (any way): release what the tool holds.</summary>
    void Close() { }
    /// <summary>Background work the next <see cref="Rows"/> should show settled (a debounced estimate, a fit's offsets):
    /// awaited before every description, without any gate held (their continuations may need it), so no request thread
    /// blocks on it.</summary>
    Task SettleAsync() => Task.CompletedTask;
    /// <summary>A run of GMP's goes on after the request that started it (the powder search): the page re-reads the dialog
    /// while this is true, so the progress text and the growing results follow the run as GMP's bindings do.</summary>
    bool Busy => false;
    /// <summary>A result for the page's re-read of this dialog after a dialog over it closed (GET /api/tool/{id}): close it,
    /// reload the load or show a message, as DoAsync's result would. Null when there is none; taken once.</summary>
    ToolResult? TakePending() => null;
}

/// <summary>What a tool is opened with: the load it is for (null for Extras that need none), the server state and
/// the page's arguments (a field key, a table name…).</summary>
public sealed record ToolContext(AppState App, LoadSession? Session, JsonElement Args)
{
    public string? Arg(string name) => Args.ValueKind == JsonValueKind.Object && Args.TryGetProperty(name, out var v)
        ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
    public LoadSession Load => Session ?? throw new ToolError("Open a load first.");
    /// <summary>View ▸ Size of text and toolbar.. Diagram, sent by the page as arg "text" (1 = 100 %), clamped like GMP's
    /// ViewSizes: the factor GMP's server-drawn pictures paint their texts at (PresetBrushes.TextScale / MeasureScaled).</summary>
    public double TextScale => double.TryParse(Arg("text"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0
        ? Grt.App.ViewModels.ViewSizes.ClampText(f) : 1;
}

/// <summary>The open tool dialogs, by id, and the tools that can be opened, by name.</summary>
public sealed class ToolHost : IDisposable
{
    readonly AppState app;
    readonly Dictionary<string, Func<ToolContext, ITool>> _makers = new();
    readonly Dictionary<string, (ITool Tool, LoadSession? Session, DateTime LastUsed)> _open = new();
    readonly object _gate = new();
    /// <summary>A dialog left alone this long is closed when another one opens, and by the 10-minute sweep.</summary>
    static readonly TimeSpan IdleLimit = TimeSpan.FromHours(2);
    readonly Timer _sweep;

    public ToolHost(AppState app)
    {
        this.app = app;
        _sweep = new Timer(_ =>
        {
            try { CloseIdle(); }
            catch (Exception e) { Background.Log("closing idle dialogs", e); }
        }, null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
    }

    public void Dispose() => _sweep.Dispose();

    /// <summary>Closes the dialogs left alone for <see cref="IdleLimit"/>, each under its load's gate like Close.</summary>
    void CloseIdle()
    {
        List<(ITool Tool, LoadSession? Session, DateTime LastUsed)> idle = [];
        lock (_gate)
            foreach (var (k, v) in _open.Where(e => e.Value.LastUsed < DateTime.UtcNow - IdleLimit).ToList()) { idle.Add(v); _open.Remove(k); }
        foreach (var e in idle) Run(e.Session, e.Tool, e.Tool.Close);
    }

    public void Register(string name, Func<ToolContext, ITool> make) { lock (_gate) _makers[name] = make; }

    public IReadOnlyList<string> Names { get { lock (_gate) return _makers.Keys.Order().ToList(); } }

    /// <summary>Opens a tool and answers with its first description.</summary>
    public async Task<IResult> OpenAsync(string name, string? sessionId, JsonElement args)
    {
        Func<ToolContext, ITool>? make;
        lock (_gate) _makers.TryGetValue(name, out make);
        if (make == null) return Results.NotFound(new { error = $"No tool named {name}." });
        var session = sessionId == null ? null : app.Sessions.Find(sessionId);
        if (sessionId != null && session == null) return Api.Gone();
        var ctx = new ToolContext(app, session, args);
        try
        {
            ITool tool;
            if (session != null) lock (session.Gate) tool = make(ctx);
            else tool = make(ctx);
            var id = Guid.NewGuid().ToString("N");
            lock (_gate) _open[id] = (tool, session, DateTime.UtcNow);
            CloseIdle();
            return await WithPending(id, tool, session);   // a tool may ask for a dialog over it, or finish, as it opens (Add to DB)
        }
        catch (ToolError e) { return Api.Bad(e.Message); }
    }

    /// <summary>The dialog as it is now (the page redraws a dialog after one opened over it closed).</summary>
    /// <summary><paramref name="rows"/>: the busy run's poll sends the row revisions of the view it has; a row
    /// that is still the same comes back as null (the page keeps its own), so a chart that didn't change is not sent again
    /// every 400 ms.</summary>
    public async Task<IResult> GetAsync(string id, string? rows = null)
    {
        if (!TryGet(id, out var tool, out var session)) return Results.NotFound(new { error = "This dialog is closed; open it again." });
        return await WithPending(id, tool, session, rows);
    }

    /// <summary>The view with each row's revision (a hash of its JSON), and the rows the page already has (same
    /// revision at the same place in <paramref name="since"/>) left out as null.</summary>
    internal static IResult Polled(ToolView view, string since)
    {
        if (view.Tool is not { } body) return Results.Json(view);
        var old = since.Split(',');
        var revs = new string[body.Rows.Count];
        var sent = new ToolRow[body.Rows.Count];
        for (var i = 0; i < revs.Length; i++)
        {
            revs[i] = Rev(Api.ToJson(body.Rows[i]));
            sent[i] = i < old.Length && old[i] == revs[i] ? null! : body.Rows[i];
        }
        return Results.Bytes(Api.ToJson(view with { Tool = body with { Rows = sent }, Revs = revs }), "application/json; charset=utf-8");
    }

    /// <summary>FNV-1a, 64 bits, in hex: a change check, not a secret.</summary>
    static string Rev(ReadOnlySpan<byte> bytes)
    {
        var h = 14695981039346656037UL;
        foreach (var b in bytes) h = (h ^ b) * 1099511628211UL;
        return h.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The dialog with the tool's pending result (TakePending) merged in: closed when it says so.</summary>
    async Task<IResult> WithPending(string id, ITool tool, LoadSession? session, string? rows = null)
    {
        await tool.SettleAsync();
        ToolResult? r = null;
        Run(session, tool, () => r = tool.TakePending());
        if (r == null) return rows == null ? Results.Json(await DescribeAsync(id, tool, session)) : Polled(await DescribeAsync(id, tool, session), rows);
        if (r.Close) Close(id);
        return Results.Json((r.Close ? new ToolView(id, session?.Id, null, null) : await DescribeAsync(id, tool, session))
            with { Close = r.Close, Reload = r.Reload, Message = r.Message, Download = r.Download, Open = r.Open, Data = r.Data, Notify = r.Notify, Ask = r.Ask, Copy = r.Copy });
    }

    public async Task<IResult> SetAsync(string id, string key, ToolInput input)
    {
        if (!TryGet(id, out var tool, out var session)) return Results.NotFound(new { error = "This dialog is closed; open it again." });
        string? error = null;
        Run(session, tool, () => { try { tool.Set(key, input); } catch (ToolError e) { error = e.Message; } });
        return Results.Json(await DescribeAsync(id, tool, session) with { Error = error });
    }

    /// <summary>An action with a file (ToolAction.Upload): the file is kept in a temporary folder under its own name while
    /// the action runs (a tool that keeps it moves it away first). Several files (a ToolAction.Multiple pick) each go into
    /// a subfolder of their own, so two of the same name don't meet, and the action gets their paths one per line.</summary>
    public async Task<IResult> UploadAsync(string id, string action, IFormFileCollection files, string? times = null)
    {
        if (!TryGet(id, out var tool, out _)) return Results.NotFound(new { error = "This dialog is closed; open it again." });
        if (!tool.Uploads.Contains(action) || files.Count == 0) return Results.BadRequest();
        var dir = Path.Combine(Path.GetTempPath(), "gmpweb-tool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            if (tool.FolderUploads.Contains(action)) return await RunAsync(id, action, await StoreFolder(dir, files, times));
            var paths = new List<string>();
            var count = tool.MultiUploads.Contains(action) ? files.Count : 1;
            for (var i = 0; i < count; i++)
            {
                var sub = count == 1 ? dir : Path.Combine(dir, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Directory.CreateDirectory(sub);
                // a line break in a name would split the path list: it can come only from the decoded %0D / %0A
                var name = Path.GetFileName(files[i].FileName).Replace('\r', '_').Replace('\n', '_');
                var path = Path.Combine(sub, name);
                await using (var f = File.Create(path)) await files[i].CopyToAsync(f);
                paths.Add(path);
            }
            return await RunAsync(id, action, string.Join('\n', paths));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>A folder pick (ToolAction.Folder) written under <paramref name="dir"/> with its relative paths, every segment
    /// reduced to a file name (as the chronograph imports keep a LabRadar folder), each file with the write time the page sent
    /// (<paramref name="times"/>: the files' lastModified in ms, comma-separated in their order). The picked folder = the first
    /// segment every path shares, else <paramref name="dir"/>.</summary>
    static async Task<string> StoreFolder(string dir, IFormFileCollection files, string? times)
    {
        var stamps = (times ?? "").Split(',');
        string? top = null;
        var oneTop = true;
        for (var i = 0; i < files.Count; i++)
        {
            var parts = files[i].FileName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => (Path.GetFileName(x) ?? "").Replace('\r', '_').Replace('\n', '_')).Where(x => x is not ("" or "." or "..")).ToArray();
            if (parts.Length == 0) continue;
            if (parts.Length > 1) { top ??= parts[0]; oneTop &= parts[0] == top; }
            else oneTop = false;
            var path = Path.Combine([dir, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var f = File.Create(path)) await files[i].CopyToAsync(f);
            if (i < stamps.Length && long.TryParse(stamps[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var ms)
                && ms > 0 && ms < 253402300799000)
                File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);
        }
        return oneTop && top != null ? Path.Combine(dir, top) : dir;
    }

    /// <summary>A picture action's PNG: it comes as a file, not as a data URL in JSON, so the JSON limit stays small;
    /// the tool gets the data URL it always got.</summary>
    public async Task<IResult> PictureAsync(string id, string action, IFormFileCollection files)
    {
        if (files.Count != 1 || files[0].Length > Guard.PictureLimit) return Results.BadRequest();
        byte[] bytes;
        using (var ms = new MemoryStream((int)files[0].Length)) { await files[0].CopyToAsync(ms); bytes = ms.ToArray(); }
        return await DoAsync(id, action, "data:image/png;base64," + Convert.ToBase64String(bytes));   // the page draws PNGs only
    }

    /// <summary>A button of the page's (/do): never a file action, whose data would be a server path.</summary>
    public Task<IResult> DoAsync(string id, string action, string? data = null) =>
        Find(id) is { } tool && tool.Uploads.Contains(action) ? Task.FromResult(Results.BadRequest()) : RunAsync(id, action, data);

    async Task<IResult> RunAsync(string id, string action, string? data)
    {
        if (!TryGet(id, out var tool, out var session)) return Results.NotFound(new { error = "This dialog is closed; open it again." });
        ToolResult r;
        try
        {
            if (session != null)
            {
                // A tool's action that awaits goes on under its load's gate (GMP's UI thread), not loose on the pool
                Task<ToolResult>? t = null;
                lock (session.Gate) session.StartUnderGate(() => t = tool.DoAsync(action, data));
                r = await t!;
            }
            else r = await tool.DoAsync(action, data);
        }
        catch (ToolError e) { return Results.Json(await DescribeAsync(id, tool, session) with { Error = e.Message }); }
        if (r.Close) Close(id);
        return Results.Json((r.Close ? new ToolView(id, session?.Id, null, null) : await DescribeAsync(id, tool, session))
            with { Close = r.Close, Reload = r.Reload, Message = r.Message, Download = r.Download, Open = r.Open, Data = r.Data, Notify = r.Notify, Ask = r.Ask, Copy = r.Copy });
    }

    public void Close(string id)
    {
        (ITool Tool, LoadSession? Session, DateTime LastUsed) e;
        lock (_gate) if (!_open.Remove(id, out e)) return;
        Run(e.Session, e.Tool, e.Tool.Close);
    }

    /// <summary>Every open dialog closes (the database was reopened and the loads rebuilt: the dialogs' sessions are gone).</summary>
    public void CloseAll()
    {
        List<(ITool Tool, LoadSession? Session, DateTime LastUsed)> all;
        lock (_gate) { all = _open.Values.ToList(); _open.Clear(); }
        foreach (var e in all) Run(e.Session, e.Tool, e.Tool.Close);
    }

    /// <summary>An open tool by its dialog id (a tool opened over another one reads the first one's state, which uses it too).</summary>
    public ITool? Find(string id) => TryGet(id, out var tool, out _) ? tool : null;

    /// <summary>An open tool and its load; the dialog and its load count as used now (the idle closes). A dialog whose load
    /// was closed meanwhile (its tab closed in another browser, the idle sweep) closes with it, as GMP's window goes with
    /// its load: it is not found, so nothing is written into a load no tab shows.</summary>
    bool TryGet(string id, out ITool tool, out LoadSession? session)
    {
        bool found, gone;
        lock (_gate)
        {
            found = _open.TryGetValue(id, out var e);
            (tool, session) = (e.Tool, e.Session);
            gone = found && e.Session?.IsDisposed == true;
            if (gone) _open.Remove(id);
            else if (found) _open[id] = (e.Tool, e.Session, DateTime.UtcNow);
        }
        if (gone)
        {
            try { Run(session, tool, tool.Close); } catch (ObjectDisposedException) { }   // its own clean-up; the load is gone
            return false;
        }
        if (found) session?.Touch();
        return found;
    }

    /// <summary>A tool with no load still gets a lock of its own (GateOf), so two requests (a Set and the page's
    /// poll) don't run its Rows/Set at once, as a load's gate does for the tools on a load. Its awaited actions are not
    /// held under it, so a long one (a powder fit) doesn't stop the poll that shows its progress.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ITool, object> Gates = new();

    static object GateOf(ITool tool) => Gates.GetValue(tool, _ => new object());

    static void Run(LoadSession? session, ITool tool, Action a)
    {
        lock ((object?)session?.Gate ?? GateOf(tool)) a();
    }

    static async Task<ToolView> DescribeAsync(string id, ITool tool, LoadSession? session)
    {
        await tool.SettleAsync();
        ToolBody body = null!;
        Run(session, tool, () => body = Body(tool));
        return new ToolView(id, session?.Id, null, body);
    }

    /// <summary>A tool's fault other than a ToolError answers with a short message the page shows (and the console
    /// gets the details), not an empty 500 the page can only call a failure.</summary>
    internal static async Task<IResult> Safe(string what, Func<Task<IResult>> run)
    {
        try { return await run(); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Background.Log("dialog " + what, e);
            return Api.Bad("This dialog ran into an error. Close it and try again.");
        }
    }

    static ToolBody Body(ITool tool) => new(tool.Title, tool.Wide, tool.Rows(), tool.Actions(), tool.CloseAction, tool.Busy, tool.Help, tool.Menus, tool.Drop);

    public void Map(RouteGroupBuilder api)
    {
        api.MapGet("/tools", () => Names);
        api.MapPost("/tool/{name}", (string name, ToolOpenRequest r) => Safe(name, () => OpenAsync(name, r.Session, r.Args)));
        api.MapGet("/tool/{id}", (string id, string? rows) => Safe(id, () => GetAsync(id, rows)));
        api.MapPost("/tool/{id}/set", (string id, ToolSetRequest r) => Safe(id, () => SetAsync(id, r.Key, new ToolInput(r.Text, r.Choice, r.Checked))));
        api.MapPost("/tool/{id}/do", (string id, ToolDoRequest r) => Safe(id, () => DoAsync(id, r.Action, r.Data)));
        api.MapPost("/tool/{id}/upload", (string id, [FromForm] string action, IFormFileCollection files, [FromForm] string? times) => Safe(id, () => UploadAsync(id, action, files, times))).DisableAntiforgery();
        api.MapPost("/tool/{id}/picture", (string id, [FromForm] string action, IFormFileCollection files) => Safe(id, () => PictureAsync(id, action, files))).DisableAntiforgery();
        api.MapDelete("/tool/{id}", (string id) => { Close(id); return Results.Ok(); });
    }
}

/// <summary>What the page gets back from every tool request.</summary>
public sealed record ToolView(string Id, string? Session, string? Error, ToolBody? Tool)
{
    /// <summary>A GMP callback of the window's for the page that opened it (the Report Designer's Changed / Moved to the
    /// report window), as the tool encodes it; the page's opener gets it with the answer. Null when there is none.</summary>
    public string? Notify { get; init; }
    public bool Close { get; init; }
    public bool Reload { get; init; }
    public string? Message { get; init; }
    public ToolFile? Download { get; init; }
    public string? Open { get; init; }
    public string? Data { get; init; }
    public ToolAsk? Ask { get; init; }
    /// <summary>Text the page puts on the browser's clipboard (ToolResult.Copy).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Copy { get; init; }
    /// <summary>A busy run's poll only: each row's revision, for the next poll's "rows".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Revs { get; init; }
}

public sealed record ToolBody(string Title, bool Wide, IReadOnlyList<ToolRow> Rows, IReadOnlyList<ToolAction> Actions, string? Close = null, bool Busy = false, string? Help = null,
    IReadOnlyList<ToolMenu>? Menus = null, ToolAction? Drop = null);

public record ToolOpenRequest(string? Session, JsonElement Args);
public record ToolSetRequest(string Key, string? Text, int? Choice, bool? Checked);
public record ToolDoRequest(string Action, string? Data = null);
