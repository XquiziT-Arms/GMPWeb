// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Net;
using System.Text;
using Grt.App;
using Grt.App.ViewModels;
using Grt.Core;
using Grt.Core.Report;

namespace GmpWeb.Features;

/// <summary>GMP's report window, help window and About box for the browser. The pages (DokuWiki text, the report's
/// placeholders expanded by GMP's ReportViewModel) are turned into HTML here; GMP's own pictures (the drawing, the
/// results diagram, appendix pictures) come in through the drawing and gallery routes. Print… and Save as PDF… are the
/// browser's own print of the shown page (js/reports.js; in place of GMP's PDF writer on a headless Avalonia).</summary>
public static class Reports
{
    public record PreviewRequest(string? Title, string? Text);

    static readonly object SearchGate = new();
    static HelpViewModel? helpSearch;   // the help search's view model (GMP's page index), made on the first search

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        api.MapGet("/about", () => new
        {
            name = Strings.Plain("AppTitle"),
            version = BuildInfo.Text,
            copyright = AboutInfo.Copyright,
            owner = AboutInfo.Owner,
            // GMP's About lines in its order; the book credit stays in every release (Kolbe's terms)
            lines = new[] { Strings.Plain("About_Made"), Strings.Plain("About_Book"), Strings.Plain("About_License") },
            title = Strings.Plain("About_Title"),
            showLicense = Strings.Plain("About_ShowLicense"),
            showNotice = Strings.Plain("About_ShowNotice"),
            ok = Strings.Plain("Ok"),
            // the static site's build (its stamp, js/reports.js): a newer one on the site is GMP's "New version {0} is
            // available!" with the update window's Restart now
            newBuild = Strings.Plain("Update_Available"),
            restart = OperatingSystem.IsBrowser() ? Strings.Plain("Cmd_RestartNow") : null,
            license = Safe(() => AboutInfo.LicenseText),
            // GMP Web's NOTICE, then GMP's (GMP Web runs GMP's code; the licence, GPL v3, is the same text)
            notice = Safe(() => WebNotice + "\n\n" + AboutInfo.NoticeText),
        });

        // the handbook shipped next to the server (help/en): a page as HTML, links resolved to page ids
        api.MapGet("/help", (string? page) =>
        {
            var pages = HelpViewModel.DefaultPages();
            var vm = new HelpViewModel(pages, WebDialogs.New().Dialogs, page ?? HelpViewModel.StartId);
            // each block marked (data-block) so a search hit can scroll to its passage like HelpWindow.OnPassage
            var html = Html(vm.Blocks, t => pages.Resolve(t, vm.CurrentId), img => HelpImage(img), marks: true);
            // text: GMP's Copy page (HelpViewModel.CopyPage), the page as GMP's PageText puts it on the clipboard
            return Results.Json(new { title = vm.Title, id = vm.CurrentId, html, text = HelpViewModel.PageText(vm.Blocks), start = HelpViewModel.StartId, syntax = HelpViewModel.SyntaxId });
        });
        // GMP's help search box: HelpViewModel.SearchText = q, its Hits (page, passage block, the excerpt split
        // around the match) and NothingFound; one view model for the server, so GMP's page index is built once
        api.MapGet("/help/search", (string? q) =>
        {
            lock (SearchGate)
            {
                var vm = helpSearch ??= new HelpViewModel(HelpViewModel.DefaultPages(), WebDialogs.New().Dialogs, HelpViewModel.StartId);
                vm.SearchText = q ?? "";
                return Results.Json(new
                {
                    searching = vm.IsSearching, nothingFound = vm.NothingFound,
                    hits = vm.Hits.Select(h => new { page = h.PageId, title = h.PageTitle, block = h.Block, before = h.Before, match = h.Match, after = h.After }),
                });
            }
        });
        // GMP's InfoGjumpWindow: the primer impulse jump text (InfoGjump_Descr) with its checkbox and buttons, shown before an unlock
        api.MapGet("/info/gjump", () => Results.Json(new
        {
            title = Strings.Plain("InfoGjump_Title"),
            html = Html(DokuParser.Parse(Strings.Plain("InfoGjump_Descr")), t => t, _ => null),
            understood = Strings.Plain("InfoGjump_Understood"),
            unlock = Strings.Plain("InfoGjump_Unlock"),
            close = Strings.Plain("Info_Close"),
        }));

        // GMP's NotePreviewWindow (Open as a help page on a note tab): the note as a doku page, its title as the heading
        api.MapPost("/doku-preview", (PreviewRequest r) => Results.Json(new
        {
            title = Strings.Plain("Note_PreviewTitle"),
            html = Html(DokuParser.Parse("====" + (r.Title ?? "") + "====\n" + DokuParser.KeepLineBreaks(r.Text ?? "")), t => t, _ => null),
        }));

        api.MapGet("/help/media", (string name) =>
            HelpMedia.Resolve(Path.Combine(AppContext.BaseDirectory, "help"), name) is { } file ? Results.File(file) : Results.NotFound());

        // the report on a load: the start page (or the load's own template note), a page, or a design
        api.MapGet("/s/{id}/report", (string id, string? page, string? design) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            lock (s.Gate)
            {
                var pages = ReportPages.Default();
                var vm = new ReportViewModel(s.Vm, pages, ReportDesigns.Default(Strings.Get));
                try
                {
                    if (!string.IsNullOrEmpty(design)) vm.ShowDesign(design);
                    else if (!string.IsNullOrEmpty(page)) { vm.CurrentId = pages.Normalize(page); vm.Refresh(); }
                    var html = Html(vm.Blocks, t => pages.Resolve(t, vm.CurrentId), img => ReportImage(s, img));
                    return Results.Json(new
                    {
                        title = vm.Title, id = vm.CurrentId, html,
                        // GMP's Save as PDF… file name (the load's name and the time), the print window's title (js/reports.js)
                        pdfName = Path.GetFileNameWithoutExtension(ReportViewModel.SuggestedPdfName(s.Document.Path, vm.Title, DateTime.Now)),
                        designs = vm.DesignNames, design = vm.CurrentDesign,
                        isTemplate = vm.IsTemplatePage, isDesign = vm.IsDesignPage, canRestore = vm.CanRestore,
                        start = ReportPages.StartPage(LoadAppendix.Read(s.Document)),
                    });
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException)
                {
                    return Api.Bad(e.Message);
                }
                finally { vm.Detach(); }
            }
        });
    }

    /// <summary>GMP Web's own NOTICE (embedded from the repository's root by GmpWeb.csproj and Sources.props).</summary>
    static string WebNotice
    {
        get
        {
            using var s = typeof(Reports).Assembly.GetManifestResourceStream("GmpWeb.NOTICE")
                ?? throw new InvalidOperationException("no embedded GmpWeb.NOTICE");
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
    }

    static string? Safe(Func<string> text)
    {
        try { return text(); } catch (Exception) { return null; }
    }

    // ---- pictures -------------------------------------------------------------------------------------------------

    /// <summary>A help page's picture: the file below help/ (the handbook ships few; a missing one shows its name).</summary>
    static string HelpImage(DokuImage img) => Img("/api/help/media?name=" + WebUtility.UrlEncode(img.Name), img);

    /// <summary>A report picture: GMP's special names (ReportImages) as the drawing, the live chart or an appendix
    /// picture; anything else is left out, as GMP leaves it out.</summary>
    static string? ReportImage(LoadSession s, DokuImage img)
    {
        var size = Size(img);
        switch (img.Name.ToLowerInvariant())
        {
            case "caliber.drawing.png":
            {
                double w = img.Width ?? 360, h = img.Height ?? (img.Width ?? 360);
                return $"<span class=\"rep-pic rep-drawing{Align(img)}\" style=\"{size}\">{Drawing.CartridgeSvg(s, w, h)}</span>";
            }
            case "result.diagram.png":
            case "result.diagramcurves.png":
                return $"<span class=\"rep-pic rep-chart{Align(img)}\" style=\"{size}\" title=\"{E(img.Title)}\"></span>";
            case "result.diagrampropellant.png":
            {
                // GMP's PropellantChartView at the fitted size (native 500 × 500): the page asks the server's picture at the
                // size the holder gets, in the page's theme, as the tracking diagram does (js/reports.js)
                var style = img.Percent == null && img.Width == null ? "width:min(100%, 500px)" : size;
                return $"<span class=\"rep-pic rep-prop{Align(img)}\" style=\"{style}\" title=\"{E(img.Title)}\"{(img.Height is { } ph ? $" data-height=\"{ph}\"" : "")}></span>";
            }
            case "appendix.shotgroup.png":
            {
                // (GMP's ShotGroupPrint): the Shot group tab's picture with everything the tab draws on it, by the tab's
                // hidden ID; the tab's own calculator, so the print matches the tab (its units, the selected group); the
                // native size is the picture's, capped at the page. Left out without a tab or a picture, as GMP leaves it out.
                if (ShotGroupTab.ReportSvg(s, img.AppendixId) is not { } svg) return null;
                return $"<span class=\"rep-pic rep-shot{Align(img)}\" style=\"{size}\" title=\"{E(img.Title)}\">{svg}</span>";
            }
            case "appendix.measurementtrackdiagram.png":
            {
                // GMP's TrackPicture: a tab, series and shot named by the markup; a picture GMP would leave out is left out.
                // The page fills the holder at the width it fits (GMP's Fit: the asked width, else native 1920 capped at the page)
                if (TrackDiagram.ReportPicture(s, img) is not var (ptab, pgroup, pshot)) return null;
                var style = img.Percent == null && img.Width == null ? "width:100%" : size;
                return $"<span class=\"rep-pic rep-track{Align(img)}\" style=\"{style}\" title=\"{E(img.Title)}\" data-tab=\"{ptab}\" data-group=\"{pgroup}\" data-shot=\"{pshot}\"{(img.Height is { } ph ? $" data-height=\"{ph}\"" : "")}></span>";
            }
        }
        const string prefix = "result.picture.";
        if (!img.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var name = img.Name[prefix.Length..];
        var galleries = s.Vm.AppendixTabs.OfType<GalleryTabViewModel>().ToList();
        GalleryTabViewModel? tab = null;
        int index = -1;
        if (img is { AppendixId: >= 1 and var id, Group: >= 0 and var at })
        {
            tab = galleries.FirstOrDefault(g => g.Id == id);
            if (tab != null && at < tab.Cards.Count && tab.Cards[at].Item.IsPicture) index = at;
        }
        else
            foreach (var g in galleries)
            {
                var card = g.Cards.FirstOrDefault(c => c.Item.IsPicture && string.Equals(c.Item.Name, name, StringComparison.OrdinalIgnoreCase));
                if (card == null) continue;
                tab = g; index = card.Index; break;
            }
        if (tab == null || index < 0) return null;
        return Img($"/api/s/{s.Id}/gallery/{tab.Id}/{index}?v={PictureBytes.Stamp(tab.Cards[index].Item.Data)}", img);
    }

    static string Img(string src, DokuImage img) =>
        $"<img class=\"rep-pic{Align(img)}\" src=\"{E(src)}\" alt=\"{E(img.Title.Length > 0 ? img.Title : img.Name)}\" title=\"{E(img.Title)}\" style=\"{Size(img)}\" loading=\"lazy\">";

    static string Size(DokuImage img)
    {
        if (img.Percent is { } p) return $"width:{p}%";
        var sb = new StringBuilder();
        if (img.Width is { } w) sb.Append($"width:{w}px;");
        if (img.Height is { } h) sb.Append($"height:{h}px;");
        return sb.ToString();
    }

    static string Align(DokuImage img) => img.Align switch
    {
        DokuAlign.Left => " al",
        DokuAlign.Right => " ar",
        DokuAlign.Center => " ac",
        _ => "",
    };

    // ---- DokuBlock → HTML ---------------------------------------------------------------------------------------

    /// <summary>The parsed page as HTML: <paramref name="link"/> turns a page link into its full page id (the page
    /// follows it through the API), <paramref name="image"/> gives a picture's markup or null to leave it out.</summary>
    internal static string Html(IReadOnlyList<DokuBlock> blocks, Func<string, string> link, Func<DokuImage, string?> image, bool marks = false)
    {
        var sb = new StringBuilder();
        for (int n = 0; n < blocks.Count; n++)
        {
            var b = blocks[n];
            // an empty marker before block n (the help search's passage index, DokuPageView.BlockControl); it draws nothing
            if (marks) sb.Append("<span class=\"blk\" data-block=\"").Append(n).Append("\"></span>");
            switch (b)
            {
                case DokuHeading h:
                    sb.Append($"<h{Math.Clamp(h.Level, 1, 5)}>").Append(Inlines(h.Inlines, link, image)).Append($"</h{Math.Clamp(h.Level, 1, 5)}>\n");
                    break;
                case DokuParagraph p:
                    sb.Append("<p>").Append(Inlines(p.Inlines, link, image)).Append("</p>\n");
                    break;
                case DokuList l:
                    List(sb, l, link, image);
                    break;
                case DokuTable t:
                    Table(sb, t, link, image);
                    break;
                case DokuImageBlock i:
                    if (image(i.Image) is { } markup) sb.Append("<figure>").Append(markup).Append("</figure>\n");
                    break;
                case DokuRule:
                    sb.Append("<hr>\n");
                    break;
                case DokuPageBreak:
                    sb.Append("<div class=\"pagebreak\"></div>\n");
                    break;
            }
        }
        return sb.ToString();
    }

    static void List(StringBuilder sb, DokuList l, Func<string, string> link, Func<DokuImage, string?> image)
    {
        var open = new Stack<string>();
        bool li = false;
        foreach (var item in l.Items)
        {
            int d = Math.Max(1, item.Depth);
            while (open.Count > d)
            {
                if (li) sb.Append("</li>");
                sb.Append("</").Append(open.Pop()).Append('>');
                li = true;
            }
            if (open.Count == d && li) { sb.Append("</li>\n"); li = false; }
            while (open.Count < d)
            {
                var tag = item.Ordered ? "ol" : "ul";
                sb.Append('<').Append(tag).Append('>');
                open.Push(tag);
                li = false;
            }
            sb.Append("<li>").Append(Inlines(item.Inlines, link, image));
            li = true;
        }
        while (open.Count > 0)
        {
            if (li) sb.Append("</li>");
            sb.Append("</").Append(open.Pop()).Append(">\n");
            li = true;
        }
    }

    static void Table(StringBuilder sb, DokuTable t, Func<string, string> link, Func<DokuImage, string?> image)
    {
        sb.Append("<table class=\"doku").Append(t.FullWidth ? " full" : "").Append(t.StretchLast ? " stretch" : "").Append("\">");
        if (t.ColumnWidths is { Count: > 0 } widths)
        {
            sb.Append("<colgroup>");
            for (int c = 0; c < t.Columns; c++)
            {
                var w = widths[c % widths.Count];
                sb.Append(w is { } pct ? $"<col style=\"width:{pct}%\">" : "<col>");
            }
            sb.Append("</colgroup>");
        }
        for (int r = 0; r < t.Rows; r++)
        {
            sb.Append("<tr>");
            foreach (var cell in t.Cells.Where(c => c.Row == r).OrderBy(c => c.Column))
            {
                var tag = cell.Header ? "th" : "td";
                sb.Append('<').Append(tag);
                if (cell.RowSpan > 1) sb.Append($" rowspan=\"{cell.RowSpan}\"");
                if (cell.ColSpan > 1) sb.Append($" colspan=\"{cell.ColSpan}\"");
                var align = cell.Align switch { DokuAlign.Right => "right", DokuAlign.Center => "center", DokuAlign.Left => "left", _ => null };
                if (align != null) sb.Append($" class=\"{align}\"");
                sb.Append('>').Append(Inlines(cell.Inlines, link, image)).Append("</").Append(tag).Append('>');
            }
            sb.Append("</tr>\n");
        }
        sb.Append("</table>\n");
    }

    static string Inlines(IReadOnlyList<DokuInline> inlines, Func<string, string> link, Func<DokuImage, string?> image)
    {
        var sb = new StringBuilder();
        foreach (var i in inlines)
            switch (i)
            {
                case DokuText t:
                    sb.Append(Styled(E(t.Text), t.Style));
                    break;
                case DokuBreak:
                    sb.Append("<br>");
                    break;
                case DokuLink l:
                    sb.Append(l.IsExternal
                        ? $"<a href=\"{E(l.Target)}\" target=\"_blank\" rel=\"noopener\">{Styled(E(l.Text), l.Style)}</a>"
                        : $"<a href=\"#\" data-page=\"{E(link(l.Target))}\">{Styled(E(l.Text), l.Style)}</a>");
                    break;
                case DokuImageRun r:
                    if (image(r.Image) is { } markup) sb.Append(markup);
                    break;
            }
        return sb.ToString();
    }

    static string Styled(string html, InlineStyle style)
    {
        if (style.HasFlag(InlineStyle.Mono)) html = "<code>" + html + "</code>";
        if (style.HasFlag(InlineStyle.Underline)) html = "<u>" + html + "</u>";
        if (style.HasFlag(InlineStyle.Italic)) html = "<i>" + html + "</i>";
        if (style.HasFlag(InlineStyle.Bold)) html = "<b>" + html + "</b>";
        return html;
    }

    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
