// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;
using Grt.App;
using Grt.App.Services;
using Avalonia.Media;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.PluginHost;
using Microsoft.AspNetCore.Mvc;

namespace GmpWeb.Features;

/// <summary>GMP's View ▸ Colors, Appearance.. (AppearanceWindow on AppearanceViewModel): the colour preset picker and
/// editor. One editor for the server, opened and closed by the page; every action answers with the whole window's
/// state. GMP's message boxes are answered by the page: a name or a confirmation comes with the request that needs it,
/// and without one the answer says what to ask. Import.. is an upload, Export.. a download, the colour picker the browser's.</summary>
public static class Appearance
{
    public static void Map(RouteGroupBuilder api, AppState st)
    {
        var editor = new Editor(st);
        api.MapGet("/appearance/active", () => Results.Json(Active(st)));
        api.MapGet("/appearance/chrome", () => new { light = Chrome(st.Colours("light")), dark = Chrome(st.Colours("dark")) });
        api.MapPost("/appearance", (AppearanceRequest r) => editor.DoAsync(r));
        api.MapGet("/appearance/export", (int? index) => editor.Export(index));
        api.MapPost("/appearance/upload", (IFormFile file, [FromForm] string? name) => editor.UploadAsync(file, name)).DisableAntiforgery();
    }

    /// <summary>The preset in use: the page's theme follows the lightness of a preset with its own colours (a user preset,
    /// or a shipped theme past Default / DefaultDark: Gordon's Classic, Amber Dark, GMP 1.1.47).</summary>
    internal static object Active(AppState st)
    {
        var p = st.Presets.Current;
        return new { name = p.Name, user = !st.FollowsPageTheme(p), light = PresetColours.IsLight(p), look = st.Look };
    }

    /// <summary>GMP's AppLook brushes the page's own stylesheet stands for: PresetChrome's key, the page's CSS variable.</summary>
    static readonly Dictionary<string, string> ChromeVars = new(StringComparer.Ordinal)
    {
        ["GrtListTitleBg"] = "list-title", ["GrtListChargeBg"] = "list-charge", ["GrtListChargeBgAlt"] = "list-charge-alt",
        ["GrtListBg"] = "list", ["GrtListBgAlt"] = "list-alt", ["GrtListStatBg"] = "list-stat", ["GrtListStatBgAlt"] = "list-stat-alt",
        ["GrtShotIncluded"] = "shot", ["GrtShotExcluded"] = "shot-x",
        ["GrtWindowBg"] = "bg", ["GrtText"] = "ink", ["GrtPanelBg"] = "panel", ["TextControlForegroundDisabled"] = "muted",
        ["ButtonBackground"] = "btn", ["ButtonBackgroundPointerOver"] = "btn-hover", ["ButtonForeground"] = "btn-text",
        ["ButtonBorderBrush"] = "btn-line", ["ButtonBorderBrushPointerOver"] = "btn-line-hover",
        ["GrtTabBg"] = "tab-bg", ["GrtTabBgInactive"] = "tab-inactive", ["GrtTabBorder"] = "tab-border",
        ["TabItemHeaderForegroundSelected"] = "tab-text", ["TabItemHeaderForegroundUnselected"] = "tab-text-inactive",
        ["GrtBorder"] = "line", ["GrtInputBg"] = "input",
        ["MenuFlyoutPresenterBorderBrush"] = "menu-line",   // A menu's frame, mixed toward the text
    };

    /// <summary>The page's chrome colours from the preset like GMP's AppLook.Apply: PresetChrome's brushes whose
    /// switch is on (the list rows and shot marks always, the window with Colored Window Background, the tabs with
    /// Colored Tabpanel) and its mixed border / edit colours, as the page's CSS variables; a key left out keeps
    /// the stylesheet's theme colour, as GMP's theme value shows. The page's second text tone is ours: the text a
    /// third of the way to the panel.</summary>
    internal static Dictionary<string, string> Chrome(PresetColours c)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, preset) in PresetChrome.Active(c))
            if (ChromeVars.TryGetValue(key, out var v)) d[v] = c.Hex(preset);
        foreach (var (key, colour) in PresetChrome.MixedActive(c))
            if (ChromeVars.TryGetValue(key, out var v)) d[v] = Hex(colour);
        // the results diagram's pressure zones take the preset's colors whatever its switches, as ChartPainter.PaletteFor
        foreach (var k in (string[])["area_pmax", "area_pmax15", "area_pmax25"])
            d[k.Replace('_', '-')] = c.Hex("color_diagram_" + k);
        if (d.TryGetValue("ink", out var ink) && d.TryGetValue("panel", out var panel))
            d["ink2"] = Hex(PresetChrome.Mix(Color.Parse(ink), Color.Parse(panel), 0.3));
        // the muted text (units, marks, chart axis labels) stays readable on the preset's panel and window: 4.5:1
        if (d.TryGetValue("muted", out var muted) && d.TryGetValue("panel", out var pn))
            d["muted"] = Hex(Readable(Color.Parse(muted), d.TryGetValue("bg", out var bg) ? [Color.Parse(pn), Color.Parse(bg)] : [Color.Parse(pn)]));
        return d;
    }

    static double Luminance(Color c)
    {
        static double Lin(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>The colour moved in lightness, its hue kept, away from the backgrounds until it reaches 4.5:1 on each (WCAG
    /// AA for text); one that already does stays as it is.</summary>
    internal static Color Readable(Color c, Color[] backgrounds)
    {
        const double min = 4.5;
        bool Ok(Color x) => backgrounds.All(b => Contrast(x, b) >= min);
        if (Ok(c)) return c;
        var hsl = c.ToHsl();
        var darker = backgrounds.Average(Luminance) > 0.4;   // dark text on a light panel, light text on a dark one
        var best = c;
        for (var i = 1; i <= 100; i++)
        {
            var l = Math.Clamp(hsl.L + (darker ? -i : i) * 0.01, 0, 1);
            best = new HslColor(hsl.A, hsl.H, hsl.S, l).ToRgb();
            if (Ok(best)) break;
        }
        return best;
    }

    static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    sealed class Editor
    {
        readonly AppState _st;
        readonly SemaphoreSlim _gate = new(1, 1);
        readonly IDialogs _dialogs;
        readonly WebDialogs _state;
        AppearanceViewModel? _vm;

        public Editor(AppState st)
        {
            _st = st;
            (_dialogs, _state) = WebDialogs.New();
        }

        public async Task<IResult> DoAsync(AppearanceRequest r)
        {
            await _gate.WaitAsync();
            try
            {
                if (r.Action == "open")
                {
                    _vm ??= new AppearanceViewModel(_st.Presets, _st.SelectPreset, _dialogs);
                    return Results.Json(State());
                }
                if (_vm is not { } vm) return Results.Json(new { open = false });
                switch (r.Action)
                {
                    case "state": break;
                    case "preset":
                        if (r.Index is { } i && i >= 0 && i < vm.Presets.Count) vm.Preset = i;
                        break;
                    case "new":
                    case "newCopy":
                    case "rename":
                        if (r.Action == "rename" && !vm.IsUserPreset) return Api.Bad(Strings.Plain("Look_ReadOnly"));
                        if (r.Name == null) return Results.Json(new { askName = r.Action == "rename" ? vm.Presets[vm.Preset] : "", title = Strings.Plain("Look_NameTitle") });
                        _state.NextText = r.Name;
                        await (r.Action switch { "new" => vm.NewCommand, "newCopy" => vm.NewWithCopyCommand, _ => vm.RenameCommand }).ExecuteAsync(null);
                        _state.NextText = null;
                        break;
                    case "delete":
                    case "reset":
                        if (!vm.IsUserPreset) return Api.Bad(Strings.Plain("Look_ReadOnly"));
                        if (r.On != true)
                            return Results.Json(new { confirm = string.Format(Strings.Plain(r.Action == "delete" ? "Look_DeleteConfirm" : "Look_ResetConfirm"), vm.Presets[vm.Preset]) });
                        _state.Yes = true;
                        try
                        {
                            if (r.Action == "delete") await vm.DeleteCommand.ExecuteAsync(null);
                            else await vm.ResetColoursCommand.ExecuteAsync(null);
                        }
                        finally { _state.Yes = false; }
                        break;
                    case "appendStandard":
                        if (!vm.IsUserPreset) return Api.Bad(Strings.Plain("Look_ReadOnly"));
                        vm.AppendStandardCommand.Execute(null);
                        break;
                    case "colour":
                        if (r.Key == null || r.Hex == null) return Api.Bad("A colour needs its key and value.");
                        vm.SetColour(r.Key, r.Hex.Trim());
                        break;
                    case "switch":
                        switch (r.Switch)
                        {
                            case "windowBg": vm.ColoredWindowBg = r.On ?? !vm.ColoredWindowBg; break;
                            case "tabPanel": vm.ColoredTabPanel = r.On ?? !vm.ColoredTabPanel; break;
                            case "scrollbars": vm.ColoredScrollbars = r.On ?? !vm.ColoredScrollbars; break;
                            default: return Api.Bad("Unknown switch.");
                        }
                        break;
                    case "standard": vm.Standard(); break;
                    case "apply": vm.Apply(); break;
                    case "ok":
                        vm.Apply();
                        Close();
                        return Results.Json(new { open = false, active = Active(_st) });
                    case "close":
                        Close();
                        return Results.Json(new { open = false, active = Active(_st) });
                    default: return Api.Bad("Unknown appearance action.");
                }
                return Results.Json(State());
            }
            finally { _gate.Release(); }
        }

        /// <summary>Export..: the preset's .colortheme text (UserColorPresets.ThemeText) as a download.</summary>
        public IResult Export(int? index)
        {
            var p = index is { } i ? _st.Presets.Find(i) : _st.Presets.Current;
            if (p == null) return Api.Bad("No such preset.");
            var text = UserColorPresets.ThemeText(p);
            var name = string.Concat(p.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            return Results.File(Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", name + UserColorPresets.ThemeExtension);
        }

        /// <summary>Import..: the uploaded .colortheme goes through GMP's ImportCommand (the file's name is the preset's;
        /// when that name is taken or bad the page is asked for one and sends it along).</summary>
        public async Task<IResult> UploadAsync(IFormFile file, string? name)
        {
            if (file.Length > UserColorPresets.MaxThemeBytes) return Api.Bad(string.Format(Strings.Plain("Look_ThemeIoError"), "the file is too large"));
            string text;
            using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8)) text = await reader.ReadToEndAsync();
            await _gate.WaitAsync();
            try
            {
                if (_vm is not { } vm) return Results.Json(new { open = false });
                if (UserColorPresets.ParseTheme(text) is not { } theme) return Api.Bad(Strings.Plain("Look_BadTheme"));
                if (name == null && !UserColorPresets.IsValidName(theme.Name, _st.Presets.All.Select(q => q.Name)))
                    return Results.Json(new { askName = theme.Name, title = Strings.Plain("Look_NameTitle"), file = true });
                var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + UserColorPresets.ThemeExtension);
                try
                {
                    await File.WriteAllTextAsync(path, text);
                    _state.NextThemePath = path;
                    _state.NextText = name;
                    await vm.ImportCommand.ExecuteAsync(null);
                }
                finally
                {
                    _state.NextThemePath = null;
                    _state.NextText = null;
                    try { File.Delete(path); } catch (IOException) { }
                }
                return Results.Json(State());
            }
            finally { _gate.Release(); }
        }

        void Close()
        {
            _vm?.Dispose();
            _vm = null;
        }

        object State()
        {
            var vm = _vm!;
            var picked = _st.Presets.Find(vm.Preset);
            var notices = _state.Notices.ToList();
            _state.Notices.Clear();
            return new
            {
                open = true,
                title = Strings.Plain("Look_AppearanceTitle"),
                presets = vm.Presets.ToList(),
                preset = vm.Preset,
                isUserPreset = vm.IsUserPreset,
                light = picked != null && PresetColours.IsLight(picked),
                activeIndex = _st.Presets.CurrentId,
                active = Active(_st),
                coloredWindowBg = vm.ColoredWindowBg,
                coloredTabPanel = vm.ColoredTabPanel,
                coloredScrollbars = vm.ColoredScrollbars,
                error = vm.Error,
                note = vm.Note,
                colours = vm.Colours.Select(c => new { key = c.Key, hex = c.Hex, readOnly = c.ReadOnly, marked = c.Marked, description = ColorPresets.Description(c.Key) }).ToList(),
                notices,
            };
        }
    }
}

public record AppearanceRequest(string Action, int? Index, string? Key, string? Hex, string? Name, bool? On, string? Switch);
