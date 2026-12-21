// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Grt.App;
using Grt.App.ViewModels;
using Grt.App.Views;
using Grt.Core.Report;
using SkiaSharp;

namespace GmpWeb.Features;

/// <summary>GMP's Avalonia started headless on a thread of its own, the way GMP's self test renders PDF pages: ReportPdf lays the
/// pages out with Avalonia controls, so it needs GMP's UI thread. Work is queued to that thread and pumps the dispatcher until done.</summary>
static class HeadlessUi
{
    static readonly BlockingCollection<Action> Queue = [];
    static readonly Lazy<Task> Started = new(Start);

    static Task Start()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .WithInterFont().LogToTrace().SetupWithoutStarting();
                SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            }
            catch (Exception e) { tcs.SetException(e); return; }
            tcs.SetResult();
            foreach (var work in Queue.GetConsumingEnumerable()) work();
        }) { IsBackground = true, Name = "GMP print renderer" };
        t.Start();
        return tcs.Task;
    }

    /// <summary>Runs <paramref name="work"/> on GMP's UI thread.</summary>
    public static async Task<T> RunAsync<T>(Func<T> work)
    {
        await Started.Value;
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        return await tcs.Task;
    }

    /// <summary>Runs the dispatcher until <paramref name="t"/> is done; UI thread only. The dispatcher's own frame runs GMP's
    /// continuations and sleeps between them (no RunJobs / Thread.Yield spin holding a core while a print renders);
    /// the task's end, posted to it, ends the frame. The static build (WebAssembly) keeps the old loop: a pushed frame there
    /// never gave the PDF back (tools/pages/test.mjs's Save as PDF… check).</summary>
    public static T Pump<T>(Task<T> t)
    {
        if (OperatingSystem.IsBrowser())
        {
            while (!t.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (!t.IsCompleted) Thread.Yield();
            }
        }
        else if (!t.IsCompleted)
        {
            var frame = new DispatcherFrame();
            t.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.Send), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
        return t.GetAwaiter().GetResult();
    }
}

/// <summary>What a print preview or a PDF is made of: a report page / design of a load, or a help page, built the way
/// ReportWindow / HelpWindow hand their blocks and images to ReportPdf. The images read the load, so the layout runs under its gate.</summary>
sealed record Printable(IReadOnlyList<DokuBlock> Blocks, string Title, string? LoadPath, Func<DokuImage, double, bool, Control?> Images, object Gate)
{
    public static Printable Report(LoadSession s, string? page, string? design)
    {
        lock (s.Gate)
        {
            var pages = ReportPages.Default();
            var vm = new ReportViewModel(s.Vm, pages, ReportDesigns.Default(Strings.Get));
            try
            {
                if (!string.IsNullOrEmpty(design)) vm.ShowDesign(design);
                else if (!string.IsNullOrEmpty(page)) { vm.CurrentId = pages.Normalize(page); vm.Refresh(); }
                return new(vm.Blocks, vm.Title, s.Document.Path, (img, w, print) => ReportImages.Create(img, s.Vm, w, print), s.Gate);
            }
            finally { vm.Detach(); }
        }
    }

    public static Printable Help(string? page)
    {
        var vm = new HelpViewModel(HelpViewModel.DefaultPages(), WebDialogs.New().Dialogs, page ?? HelpViewModel.StartId);
        return new(vm.Blocks, vm.Title, null, (img, w, _) => HelpImages.Create(img, w), new object());
    }

    /// <summary>GMP's RenderPrint: the pages at a text size, as the preview shows and the PDF holds them.</summary>
    public Task<PrintedReport> RenderAsync(int textSize) => HeadlessUi.RunAsync(() =>
    {
        lock (Gate) return HeadlessUi.Pump(ReportPdf.RenderAsync(Blocks, ReportPageSetup.ForThisComputer(DateTime.Now, textSize), Images));
    });

    public string PdfName(DateTime now) => ReportViewModel.SuggestedPdfName(LoadPath, Title, now);

    /// <summary>GMP's Save as PDF… on the report window (ReportViewModel.SavePdfCommand): the PDF at the print text size.</summary>
    public async Task<ToolFile> PdfAsync()
    {
        using var printed = await RenderAsync(PrintPrefs.TextSize);
        var ms = new MemoryStream();
        printed.WritePdf(ms);
        return new ToolFile(PdfName(DateTime.Now), Convert.ToBase64String(ms.ToArray()), "application/pdf", Base64: true);
    }
}

/// <summary>GMP's PrintPreviewWindow on GMP's PrintPreviewViewModel: Print / Save as PDF… / Text size / Zoom / Fit width / Fit page /
/// Pages / Close over the pages. The page draws the bar and the pages (js/printpreview.js) from one row; the pages are PNGs of
/// GMP's SKPictures at the zoom, served by a token route. The layout takes the load's gate itself on the renderer thread, so
/// nothing here waits for it while a gate is held: GMP's view model runs on a context of its own (its continuations under
/// <c>_lock</c>, the dialog's UI thread), and a call holding the load's gate returns at once with the dialog busy, which the
/// page polls. Without a load gate (js/reports.js opens it so) the call waits for the pages, as before.</summary>
sealed class PrintPreviewTool : ITool
{
    static readonly ConcurrentDictionary<string, PrintPreviewTool> Open = new();
    readonly AppState _app;
    readonly Printable _src;
    readonly PrintPreviewViewModel _vm;
    readonly WebDialogs _dialogs;
    readonly string _token = Guid.NewGuid().ToString("N");
    readonly object _lock = new();
    readonly SynchronizationContext _context;
    readonly bool _gated;   // ToolHost calls in under the load's gate: never wait for the renderer, it needs that gate
    PrintedReport? _shown, _last;
    readonly List<PrintedReport> _old = [];   // replaced pages, disposed once nothing draws or writes them (GMP: AfterFrames)
    int _version, _writing;
    bool _failed;   // the layout's error was shown: the pages at the asked size will not come

    public PrintPreviewTool(ToolContext c)
    {
        _app = c.App;
        if (c.Arg("help") == "1") _src = Printable.Help(c.Arg("page"));
        else
        {
            var s = c.Session ?? (c.Arg("load") is { } id ? c.App.Sessions.Find(id) : null) ?? throw new ToolError("The load is gone.");
            _src = Printable.Report(s, c.Arg("page"), c.Arg("design"));
        }
        var (proxy, dialogs) = WebDialogs.New();
        _dialogs = dialogs;
        _gated = c.Session != null;
        _context = new LoadSession.GateContext(_lock);
        _vm = new PrintPreviewViewModel(_src.RenderAsync, _src.PdfName, proxy);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PrintPreviewViewModel.Report)) return;
            if (_last != null && !ReferenceEquals(_last, _vm.Report)) _old.Add(_last);
            _last = _vm.Report;
            if (Monitor.IsEntered(_lock)) Monitor.PulseAll(_lock);   // the pages are in: WaitForPages wakes now
        };
        Open[_token] = this;
        lock (_lock)
        {
            LoadSession.StartUnder(_context, _vm.RefreshAsync);
            WaitForPages();
        }
    }

    /// <summary>The pages at the asked text size are still being laid out (no error shown about them).</summary>
    bool Pending => !_failed && _dialogs.Notices.Count == 0 && _vm.Report?.TextSize != _vm.TextSize;

    public bool Busy { get { lock (_lock) return Pending; } }

    /// <summary>Without a load gate held, the call waits for the pages (the page shows them at once); under _lock, which
    /// the wait gives up so GMP's continuations can run.</summary>
    void WaitForPages()
    {
        if (_gated) return;
        // woken when the pages come (the Report change above); now and then for an error shown instead
        var end = DateTime.UtcNow.AddMinutes(1);
        while (Pending && DateTime.UtcNow < end) Monitor.Wait(_lock, 250);
    }

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        PrintPrefs.TextSize = st.Prefs.PrintTextSize ?? PrintPrefs.TextSize;
        PrintPrefs.Zoom = st.Prefs.PrintZoom ?? PrintPrefs.Zoom;
        st.Tools.Register("print-preview", c => new PrintPreviewTool(c));
        // a page of the open preview at a zoom (PrintPreviewLayout's 150 dpi at 100 %), by the token the dialog's row carries
        api.MapGet("/print/{token}/{page:int}", (string token, int page, int? z) =>
            Open.TryGetValue(token, out var t) && t.Png(page, z ?? PrintPrefs.Zoom) is { } png
                ? Results.File(png, "image/png") : Results.NotFound());
        // GMP's Save as PDF… on the report window: the PDF at the print text size, without the preview
        api.MapGet("/s/{id}/report/pdf", async (string id, string? page, string? design) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            try { return Results.Json(await Printable.Report(s, page, design).PdfAsync()); }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException)
            {
                return Api.Bad(Strings.Format("Report_PdfFailed", "PDF", e.Message));
            }
        });
    }

    public string Title => PrintPreviewViewModel.Title;
    public bool Wide => true;

    /// <summary>The pages the dialog shows: GMP's Report, a new version when it changed (the page re-reads its PNGs).</summary>
    (PrintedReport? Report, int Version) Shown()
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_shown, _vm.Report)) { _shown = _vm.Report; _version++; }
            DropOld();
            return (_shown, _version);
        }
    }

    /// <summary>The replaced pages: the page re-reads the new ones, and no PDF is being written from them.</summary>
    void DropOld()
    {
        if (_writing > 0) return;
        foreach (var r in _old) if (!ReferenceEquals(r, _vm.Report)) r.Dispose();
        _old.Clear();
    }

    public IReadOnlyList<ToolRow> Rows()
    {
        lock (_lock) return RowsLocked();
    }

    List<ToolRow> RowsLocked()
    {
        var (report, version) = Shown();
        var rows = new List<ToolRow>();
        if (_dialogs.Notices.Count > 0)
        {
            rows.Add(ToolRow.Note(string.Join("\n", _dialogs.Notices), "err"));
            _dialogs.Notices.Clear();
            _failed = _vm.Report?.TextSize != _vm.TextSize;
        }
        var json = JsonSerializer.Serialize(new
        {
            token = _token, version, pages = report?.Count ?? 0, pageWidth = report?.PageWidth ?? 0, pageHeight = report?.PageHeight ?? 0,
            zoom = _vm.Zoom, textSize = _vm.TextSize, textSizes = _vm.TextSizes,
            labels = new
            {
                print = Strings.Plain("Preview_Print"), savePdf = Strings.Plain("Report_SavePdf"), textSize = Strings.Plain("Preview_TextSize"),
                zoom = _vm.ZoomText, zoomFmt = Strings.Plain("Preview_Zoom"), fitWidth = Strings.Plain("Preview_FitWidth"),
                fitPage = Strings.Plain("Preview_FitPage"), pages = _vm.PageCountText, close = Strings.Plain("Preview_Close"),
            },
        });
        rows.Add(ToolRow.Svg($"<div class=\"pprev\" data-print=\"{WebUtility.HtmlEncode(json)}\"></div>", "print"));
        return rows;
    }

    public IReadOnlyList<ToolAction> Actions() => [];

    public void Set(string key, ToolInput input)
    {
        var text = input.Text ?? "";
        lock (_lock)
        {
            if (text.StartsWith("size:"))
            {
                // GMP re-lays the pages out after its 300 ms rest
                _failed = false;
                LoadSession.StartUnder(_context, () => { _vm.TypeTextSize(text[5..]); return Task.CompletedTask; });
                WaitForPages();
            }
            else if (text.StartsWith("zoom:") && int.TryParse(text[5..], out var z)) _vm.Zoom = z;
        }
        SavePrefs();
    }

    void SavePrefs()
    {
        if (_app.Prefs.PrintTextSize == PrintPrefs.TextSize && _app.Prefs.PrintZoom == PrintPrefs.Zoom) return;
        _app.Prefs.PrintTextSize = PrintPrefs.TextSize;
        _app.Prefs.PrintZoom = PrintPrefs.Zoom;
        _app.Prefs.Save();
    }

    public Task<ToolResult> DoAsync(string action) => DoAsync(action, null);

    public async Task<ToolResult> DoAsync(string action, string? data)
    {
        switch (action)
        {
            case "print": return new ToolResult(Download: await PdfAsync(show: true));
            case "savepdf": return new ToolResult(Download: await PdfAsync(show: false));
            case "fit-width":
            case "fit-page":
                lock (_lock)
                {
                    Viewport(data);
                    if (action == "fit-width") _vm.FitWidthCommand.Execute(null); else _vm.FitPageCommand.Execute(null);
                }
                SavePrefs();
                return ToolResult.Stay;
            case "close": return ToolResult.Cancel;
            default: return ToolResult.Stay;
        }
    }

    void Viewport(string? data)
    {
        var parts = (data ?? "").Split(' ');
        if (parts.Length == 2 && double.TryParse(parts[0], out var w) && double.TryParse(parts[1], out var h))
        {
            _vm.ViewportWidth = w;
            _vm.ViewportHeight = h;
        }
    }

    /// <summary>GMP's Print / Save as PDF…: the PDF written through GMP's SavePdfCommand (its dialog answered with a temporary
    /// path), handed to the browser; Print shows it in a new tab, whose viewer prints. Started on the dialog's context,
    /// awaited outside every lock: a pending layout runs on the renderer, which takes the load's gate.</summary>
    async Task<ToolFile> PdfAsync(bool show)
    {
        var dir = Directory.CreateTempSubdirectory("gmp-print");
        string? saved = null;
        Task saving;
        lock (_lock)
        {
            _writing++;
            _dialogs.PdfSavePath = name => saved = Path.Combine(dir.FullName, name);
            saving = LoadSession.StartUnder(_context, () => _vm.SavePdfCommand.ExecuteAsync(null));
        }
        try
        {
            await saving;
            string? text = null;
            lock (_lock)
            {
                if (_dialogs.Notices.Count > 0 || saved == null)
                {
                    text = string.Join("\n", _dialogs.Notices);
                    _dialogs.Notices.Clear();
                }
            }
            if (text != null) throw new ToolError(text.Length > 0 ? text : Strings.Format("Report_PdfFailed", "PDF", ""));
            var bytes = await File.ReadAllBytesAsync(saved!);
            return new ToolFile(Path.GetFileName(saved!), Convert.ToBase64String(bytes), "application/pdf", Base64: true, Show: show, Download: !show);
        }
        finally
        {
            lock (_lock)
            {
                _writing--;
                _dialogs.PdfSavePath = null;
            }
            try { dir.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A page as a PNG at the zoom: GMP's page picture scaled by PrintPreviewLayout.PixelsPerPoint on white.</summary>
    byte[]? Png(int page, int zoom)
    {
        lock (_lock)
        {
            var (report, _) = Shown();
            if (report == null || page < 0 || page >= report.Count) return null;
            var scale = PrintPreviewLayout.PixelsPerPoint(PrintPreviewLayout.ClampZoom(zoom));
            var w = (int)Math.Ceiling(report.PageWidth * scale);
            var h = (int)Math.Ceiling(report.PageHeight * scale);
            using var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                canvas.Scale((float)scale);
                canvas.DrawPicture(report.Pages[page]);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            Open.TryRemove(_token, out _);
            _vm.Dispose();   // disposes every page it showed, the replaced ones included
            _old.Clear();
            _shown = _last = null;
        }
    }
}
