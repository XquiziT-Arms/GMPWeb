// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Reflection;
using Grt.App.Services;
using Grt.App.ViewModels;
using Grt.Core;

namespace GmpWeb;

/// <summary>GMP's dialog boxes for a browser: there is no window to ask in, so each question gets a fixed answer
/// (or one the browser sent with the request), and messages are kept to show on the page.</summary>
public class WebDialogs : DispatchProxy
{
    /// <summary>The database entry the next pick takes (the browser chose it from its own list).</summary>
    public DbItem? NextPick { get; set; }

    /// <summary>The answer to GMP's "use the stored case volume / projectile length?" before a pick.</summary>
    public bool UseStored { get; set; }

    /// <summary>The answer to yes/no questions (the jump's Unlock asks one); false unless a request says yes.</summary>
    public bool Yes { get; set; }
    /// <summary>The answer to GMP's "save the load as…" file dialog (a path in the loads folder), then cleared.</summary>
    public string? NextSavePath { get; set; }

    /// <summary>GMP's Chrono vs Sim window as the measurement tab's command opened it (Features/ChronoVsSim.cs shows it).</summary>
    public ChronoVsSimViewModel? ChronoVsSim { get; set; }

    /// <summary>The answer to Powder Calibration's "update the user DB entry, or save a dated copy?" (the page asked first).</summary>
    public CalibrationSaveChoice CalibrationSave { get; set; } = CalibrationSaveChoice.Cancel;
    /// <summary>The same question asked while GMP's Save waits (one Save may save Gordon's model, then Kolbe's):
    /// called with the entry's name, its task answers when the page does. Wins over <see cref="CalibrationSave"/> while set.</summary>
    public Func<string, Task<CalibrationSaveChoice>>? CalibrationAsk { get; set; }

    /// <summary>The translation editor's file questions (Features/Translate.cs): the file Open.. takes (the page's
    /// upload), the path a save goes to for a suggested name (null cancels), and Save / Discard / Cancel per changed file.</summary>
    public string? NextLocalePath { get; set; }
    public Func<string, string?>? LocalePath { get; set; }
    public Func<string, SaveChoice>? LocaleChanged { get; set; }

    /// <summary>The Appearance window's answers (Features/Appearance.cs): the name a text question gets and the colour
    /// theme file Import.. takes (the page's upload), each cleared once read.</summary>
    public string? NextText { get; set; }
    /// <summary>A text question the page asks over its dialog (GMP's Kolbe list asks a User line's name, then its Ba):
    /// called with GMP's title and suggested text, its task answers when the page does (null = cancelled). Wins over
    /// <see cref="NextText"/> while set.</summary>
    public Func<string, string, Task<string?>>? Text { get; set; }
    public string? NextThemePath { get; set; }

    /// <summary>The Cartridge Designer's file questions (Features/CartridgeDesigner.cs): the .caliber Open.. takes (the
    /// page's upload), the path a save goes to for a suggested name (null cancels), and Save / Don't save / Cancel.</summary>
    public string? NextCaliberPath { get; set; }
    public Func<string, string?>? CaliberSavePath { get; set; }
    public Func<string, SaveChoice>? CaliberChanged { get; set; }
    /// <summary>GMP's Save / Don't save / Cancel for an edited page or report design (the Report Designer).</summary>
    public Func<string, SaveChoice>? PageChanged { get; set; }

    /// <summary>The shot groups window's questions (Features/ShotGroups.cs): the .shotgroup Open.. and the picture
    /// Load Picture take (the page's uploads), the paths a save and a picture save go to for a suggested name (null
    /// cancels), Yes / Discard / Back for unsaved changes, and the note editor's answer (null cancels).</summary>
    public string? NextShotGroupPath { get; set; }
    public string? NextPicturePath { get; set; }
    public Func<string, string?>? ShotGroupSavePath { get; set; }
    public Func<string, string?>? ShotGroupPictureSavePath { get; set; }
    public Func<string, SaveChoice>? ShotGroupChanged { get; set; }
    public Func<ShotNote, IReadOnlyList<string>, ShotNote?>? ShotNoteEditor { get; set; }

    /// <summary>The measurement imports' questions (Features/Imports.cs): the files the device's file dialog gives (the
    /// page's upload, in the order sent), the folder the LabRadar Folder dialog gives, ProChrono's "Which units?" and
    /// Garmin's "really m/s?" answers (null = not asked yet: the question is noted in ImportAsked, GMP cancels, and
    /// the page asks and sends the files' token with the answer).</summary>
    public IReadOnlyList<string> ImportFiles { get; set; } = [];
    public string? ImportFolder { get; set; }
    public bool? ImportUnits { get; set; }
    public bool? GarminMs { get; set; }
    public string? ImportAsked { get; set; }

    /// <summary>The Pictures tab's file questions (Features/Gallery.cs): the files Add.. takes (the page's upload) and
    /// the path Save as.. writes to for a suggested name (null cancels).</summary>
    public IReadOnlyList<string> GalleryFiles { get; set; } = [];
    public Func<string, string?>? GallerySavePath { get; set; }

    /// <summary>The Gun Database window's questions (Features/GunDb.cs): the gun editor GMP opens (the answer's task
    /// completes when the gun-editor dialog closes: true = saved), the user DB files Import.. takes (the page's upload,
    /// several at once as in GMP, cleared once read), the path Export.. writes to for a table and suggested name (null cancels), and the gas leakage
    /// editor the gun editor's Edit.. opens (null: GMP's call returns at once, as for the load grid).</summary>
    public Func<GunEditorViewModel, Task<bool>>? GunEditor { get; set; }
    public IReadOnlyList<string> NextUserFilePaths { get; set; } = [];
    /// <summary>The powder search's Open configuration.. (an uploaded file) and Save configuration as.. (a path for the suggested name).</summary>
    public string? NextSearchConfigPath { get; set; }
    public Func<string, string?>? SearchConfigSavePath { get; set; }
    /// <summary>The powder search's Save the result list as.. (suggested name, html) answered with a path.</summary>
    public Func<string, bool, string?>? ResultsSavePath { get; set; }
    public Func<string, string, string?>? UserFileSavePath { get; set; }
    /// <summary>SaveExportAsync (the Ballistic calculator's Export as CSV…): the path for the suggested name and format, null = cancelled.</summary>
    public Func<string, string, string?>? ExportSavePath { get; set; }
    public Func<LeakageViewModel, Task>? Leakage { get; set; }
    /// <summary>GMP's ObtAutoFitWindow over the OBT window: the OBT tool opens the "obt-auto-fit" dialog.</summary>
    public Func<ObtAutoFitViewModel, Task>? ObtAutoFit { get; set; }
    /// <summary>GMP 1.1.79's BcTruingWindow over the Ballistic calculator (True the BC…): the calculator opens the "bc-truing"
    /// dialog (true = Keep in load); null = GMP's default, nothing kept.</summary>
    public Func<BcTruingViewModel, Task<bool>>? BcTruing { get; set; }
    /// <summary>GMP's ImportUserLinesWindow over the Kolbe powders list: the list opens the "import-user-lines" dialog
    /// (true = Import); null = cancelled.</summary>
    public Func<ImportUserLinesViewModel, Task<bool>>? ImportUserLines { get; set; }
    /// <summary>GMP 1.1.27's ImportBulletListWindow over the Projectile Database (Import… of a QuickLOAD .bul list): the database
    /// window opens the "import-bullet-list" dialog (true = Import); null = cancelled.</summary>
    public Func<ImportBulletListViewModel, Task<bool>>? ImportBulletList { get; set; }

    /// <summary>The database windows' questions (Features/UserDb.cs): the entry editor GMP opens (the answer's task completes
    /// when the entry-editor dialog closes: true = saved), a yes/no question the page answers (null: Yes decides), the
    /// projectile editor's tail assistant and UBCS editor (null: nothing opens, the UBCS answer is "cancelled").</summary>
    public Func<EntryEditorViewModel, Task<bool>>? EntryEditor { get; set; }
    /// <summary>GMP's "… is already in the database" question of Add to DB (AskDuplicateAsync: Add / Show similar / Cancel);
    /// null = Cancel, as a closed PromptWindow answers.</summary>
    public Func<string, Task<DuplicateChoice>>? Duplicate { get; set; }
    public Func<string, string, Task<bool>>? Confirm { get; set; }
    /// <summary>GMP's ConfirmListAsync (Kolbe powders ▸ Import…): message, list, yes word; null =
    /// <see cref="Confirm"/> over the message and the list, as IDialogs' default does. <see cref="Yes"/> answers it too.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmList { get; set; }
    public Func<TailViewModel, Task>? Tail { get; set; }
    public Func<UbcsViewModel, Task<bool>>? Ubcs { get; set; }
    /// <summary>GMP's "Save to the database?" after the load's UBCS chart: Yes / No / Back.</summary>
    public Func<Task<UbcsDbChoice>>? UbcsToDb { get; set; }
    /// <summary>GMP's Select picture.. (SelectPictureAsync from the propellant editor): the chosen picture's uuid, null = cancelled.</summary>
    public Func<PictureSelectViewModel, Task<string?>>? SelectPicture { get; set; }

    /// <summary>Errors and notes GMP showed (a powder's description before it is applied), until the page reads them.
    /// During a request (<see cref="BeginRequest"/>) these are the ones that request raised, so they go to the browser
    /// that acted, not to another one showing the same load; the ones raised outside a request, or left unread by theirs,
    /// wait for the next request that reads them.</summary>
    public List<string> Notices => _request.Value is { } r && r.For(this) is { } mine ? mine : _left;

    readonly List<string> _left = [];
    static readonly AsyncLocal<RequestNotices?> _request = new();

    /// <summary>Starts a request's own notices (an endpoint filter on every API request); disposing it hands the unread
    /// ones back to the shared list. Work the request started that goes on after it uses the shared list again.
    /// <paramref name="aborted"/> (the request's RequestAborted) cancels GMP's progress-window work.</summary>
    public static IDisposable BeginRequest(CancellationToken aborted = default) => _request.Value = new RequestNotices(aborted);

    /// <summary>The running request's abort, for work GMP would show a progress window for (its Cancel button); none
    /// outside a request or once it ended.</summary>
    static CancellationToken Aborted => _request.Value is { Live: true } r ? r.Aborted : default;

    sealed class RequestNotices(CancellationToken aborted) : IDisposable
    {
        readonly Dictionary<WebDialogs, List<string>> _lists = new(ReferenceEqualityComparer.Instance);
        bool _done;
        public CancellationToken Aborted { get; } = aborted;
        public bool Live { get { lock (_lists) return !_done; } }

        /// <summary>This request's list for the dialogs (starting with what an earlier one left unread), null once it ended.</summary>
        public List<string>? For(WebDialogs d)
        {
            lock (_lists)
            {
                if (_done) return null;
                if (!_lists.TryGetValue(d, out var list))
                {
                    lock (d._left) { list = [.. d._left]; d._left.Clear(); }
                    _lists[d] = list;
                }
                return list;
            }
        }

        public void Dispose()
        {
            lock (_lists)
            {
                _done = true;
                foreach (var (d, list) in _lists)
                    if (list.Count > 0) lock (d._left) { d._left.InsertRange(0, list); Trim(d._left); }
                _lists.Clear();
            }
        }
    }

    /// <summary>The most notices kept unread; past it the oldest go (a background task raising them with no page
    /// open can't grow the list without end).</summary>
    public const int MaxNotices = 50;

    /// <summary>Adds a notice under the list's lock (callers off the request's thread, e.g. a continuation, use this).</summary>
    public void Notice(string text)
    {
        var list = Notices;
        lock (list) { list.Add(text); Trim(list); }
    }

    /// <summary>The unread notices, taken off the list under its lock (one added meanwhile is not lost).</summary>
    public List<string> TakeNotices()
    {
        var list = Notices;
        lock (list) { var taken = list.ToList(); list.Clear(); return taken; }
    }

    static void Trim(List<string> list)
    {
        if (list.Count > MaxNotices) list.RemoveRange(0, list.Count - MaxNotices);
    }

    public static (IDialogs Dialogs, WebDialogs State) New()
    {
        var proxy = Create<IDialogs, WebDialogs>();
        return (proxy, (WebDialogs)(object)proxy);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case nameof(IDialogs.ShowErrorAsync):
            case nameof(IDialogs.ShowInfoAsync):
                Notice((string)args![0]!);
                return Task.CompletedTask;
            case nameof(IDialogs.ShowAlertAsync):
                Notice($"{args![0]}: {args[1]}");
                return Task.CompletedTask;
            case nameof(IDialogs.RunWithProgressAsync):   // no progress window here: the work runs inside the request, cancelled if it is dropped
                return RunAsync((Func<IProgress<double>, CancellationToken, Task>)args![2]!);
            case nameof(IDialogs.PickAsync):
                var pick = NextPick;
                NextPick = null;
                return Task.FromResult(pick);
            case nameof(IDialogs.AskDuplicateAsync):
                return Duplicate?.Invoke((string)args![0]!) ?? Task.FromResult(DuplicateChoice.Cancel);
            case nameof(IDialogs.AskNoMatchAsync):
                return Task.FromResult(DuplicateChoice.ShowAll);   // straight to the list; the browser already chose
            case nameof(IDialogs.SaveLoadAsync):
                var save = NextSavePath;
                NextSavePath = null;
                return Task.FromResult(save);
            case nameof(IDialogs.AskImportantNoteAsync):
                return Task.FromResult((UseStored, false));
            case nameof(IDialogs.ShowChronoVsSim):
                ChronoVsSim = (ChronoVsSimViewModel)args![0]!;
                return null;
            case nameof(IDialogs.AskCalibrationSaveAsync):
                return CalibrationAsk?.Invoke((string)args![0]!) ?? Task.FromResult(CalibrationSave);
            case nameof(IDialogs.EditEntryAsync):   // without a window: a saved copy stays as saved
                return EntryEditor?.Invoke((EntryEditorViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.AskCloseTabAsync):   // GMP's "Close Tab?": the page asks it before the close request (js/drawing.js closeTab)
                return Task.FromResult(Yes);
            case nameof(IDialogs.ConfirmAsync):
                return Yes ? Task.FromResult(true) : Confirm?.Invoke((string)args![0]!, (string)args[1]!) ?? Task.FromResult(false);
            case nameof(IDialogs.ConfirmListAsync):   // A question over a scrolling list
            {
                if (Yes) return Task.FromResult(true);
                string message = (string)args![0]!, list = (string)args[1]!, yes = (string)args[2]!;
                return ConfirmList?.Invoke(message, list, yes) ?? Confirm?.Invoke(message + "\n\n" + list, yes) ?? Task.FromResult(false);
            }
            case nameof(IDialogs.ShowTailAsync):
                return Tail?.Invoke((TailViewModel)args![0]!) ?? Task.CompletedTask;
            case nameof(IDialogs.ShowUbcsAsync):
                return Ubcs?.Invoke((UbcsViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.AskUbcsToDbAsync):
                return UbcsToDb?.Invoke() ?? Task.FromResult(UbcsDbChoice.No);   // nobody asking: the load takes the code, the DB is left alone
            case nameof(IDialogs.SelectPictureAsync):
                return SelectPicture?.Invoke((PictureSelectViewModel)args![0]!) ?? Task.FromResult<string?>(null);
            case nameof(IDialogs.OpenLocaleAsync):
                var open = NextLocalePath;
                NextLocalePath = null;
                return Task.FromResult(open);
            case nameof(IDialogs.SaveLocaleAsync):
                return Task.FromResult(LocalePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.AskLocaleChangedAsync):
                return Task.FromResult(LocaleChanged?.Invoke((string)args![0]!) ?? SaveChoice.Cancel);
            case nameof(IDialogs.AskTextAsync):
                if (Text is { } asker) return asker((string)args![0]!, (string)args[1]!);
                var text = NextText;
                NextText = null;
                return Task.FromResult(text);
            case nameof(IDialogs.OpenCaliberFileAsync):
                var caliber = NextCaliberPath;
                NextCaliberPath = null;
                return Task.FromResult(caliber);
            case nameof(IDialogs.SaveCaliberFileAsync):
                return Task.FromResult(CaliberSavePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.AskCaliberChangedAsync):
                return Task.FromResult(CaliberChanged?.Invoke((string)args![0]!) ?? SaveChoice.Cancel);
            case nameof(IDialogs.AskSavePageAsync):
                return Task.FromResult(PageChanged?.Invoke((string)args![0]!) ?? SaveChoice.Cancel);
            case nameof(IDialogs.OpenShotGroupAsync):
                var group = NextShotGroupPath;
                NextShotGroupPath = null;
                return Task.FromResult(group);
            case nameof(IDialogs.OpenPictureAsync):
                var picture = NextPicturePath;
                NextPicturePath = null;
                return Task.FromResult(picture);
            case nameof(IDialogs.SaveShotGroupAsync):
                return Task.FromResult(ShotGroupSavePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.SaveShotGroupPictureAsync):
                return Task.FromResult(ShotGroupPictureSavePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.AskShotGroupChangedAsync):
                return Task.FromResult(ShotGroupChanged?.Invoke((string)args![0]!) ?? SaveChoice.Cancel);
            case nameof(IDialogs.EditShotNoteAsync):
                return Task.FromResult(ShotNoteEditor?.Invoke((ShotNote)args![0]!, (IReadOnlyList<string>)args[1]!));
            case nameof(IDialogs.OpenImportFilesAsync):
                return Task.FromResult(ImportFiles);
            case nameof(IDialogs.OpenFolderAsync):
                return Task.FromResult(ImportFolder);
            case nameof(IDialogs.AskImportUnitsAsync):
                if (ImportUnits == null) ImportAsked = "units";
                return Task.FromResult(ImportUnits);
            case nameof(IDialogs.AskGarminUnitsAsync):
                if (GarminMs == null) ImportAsked = "garmin";
                return Task.FromResult(GarminMs);
            case nameof(IDialogs.OpenGalleryFilesAsync):
                return Task.FromResult(GalleryFiles);
            case nameof(IDialogs.SaveGalleryFileAsync):
                return Task.FromResult(GallerySavePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.EditGunAsync):
                return GunEditor?.Invoke((GunEditorViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.OpenUserFilesAsync):
                var userFiles = NextUserFilePaths;
                NextUserFilePaths = [];
                return Task.FromResult(userFiles);
            case nameof(IDialogs.SaveUserFileAsync):
                return Task.FromResult(UserFileSavePath?.Invoke((string)args![0]!, (string)args[1]!));
            case nameof(IDialogs.OpenSearchConfigAsync):
                var config = NextSearchConfigPath;
                NextSearchConfigPath = null;
                return Task.FromResult(config);
            case nameof(IDialogs.SaveExportAsync):
                return Task.FromResult(ExportSavePath?.Invoke((string)args![0]!, (string)args[1]!));
            case nameof(IDialogs.SavePdfAsync):
                return Task.FromResult<string?>(null);   // Save as PDF… is the browser's print window (js/reports.js)
            case nameof(IDialogs.SaveSearchConfigAsync):
                return Task.FromResult(SearchConfigSavePath?.Invoke((string)args![0]!));
            case nameof(IDialogs.SaveResultsAsync):
                return Task.FromResult(ResultsSavePath?.Invoke((string)args![0]!, (bool)args[1]!));
            case nameof(IDialogs.ShowLeakageAsync):
                return Leakage?.Invoke((LeakageViewModel)args![0]!) ?? Task.CompletedTask;
            case nameof(IDialogs.ShowObtAutoFitAsync):
                return ObtAutoFit?.Invoke((ObtAutoFitViewModel)args![0]!) ?? Task.CompletedTask;
            case nameof(IDialogs.ShowBcTruingAsync):
                return BcTruing?.Invoke((BcTruingViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.ShowImportUserLinesAsync):
                return ImportUserLines?.Invoke((ImportUserLinesViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.ShowImportBulletListAsync):
                return ImportBulletList?.Invoke((ImportBulletListViewModel)args![0]!) ?? Task.FromResult(false);
            case nameof(IDialogs.OpenColorThemeAsync):
                var theme = NextThemePath;
                NextThemePath = null;
                return Task.FromResult(theme);
        }
        return Default(method.ReturnType);
    }

    /// <summary>As GMP's ProgressWindow: true when the work ran, false when it was cancelled (here: the browser closed the
    /// tab or dropped the request, so a datasheet download stops instead of running on for its 60 s).</summary>
    static async Task<bool> RunAsync(Func<IProgress<double>, CancellationToken, Task> work)
    {
        var ct = Aborted;
        try { await work(new Progress<double>(), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        return true;
    }

    object? Default(Type type)
    {
        if (type == typeof(Task)) return Task.CompletedTask;
        if (type == typeof(Task<bool>)) return Task.FromResult(Yes);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var inner = type.GetGenericArguments()[0];
            var value = inner.IsValueType ? Activator.CreateInstance(inner) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [value]);
        }
        return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }
}
