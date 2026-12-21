// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Windows.Input;
using Grt.App;
using Grt.App.Services;
using Grt.App.ViewModels;

namespace GmpWeb.Features;

/// <summary>GMP's Pictures/Files tab (GalleryTabViewModel) for the browser: the cards with their selection, GMP's
/// right-click menu in GalleryTabView's order with each item enabled as GMP has it, Add.. and a drop as one multipart
/// upload into a temporary folder that GMP's Add / AddDropped read through WebDialogs, Save as.. as a download of
/// the file GMP's SaveAs writes, Show.. as the item served inline (the page opens it in a new tab). Every edit is
/// GMP's own: one undo step, the lock honoured, the too-large message as a notice.</summary>
public static class Gallery
{
    // GalleryTabView.axaml's menu: key, string, command; "-" a separator. Show.., Add.. and Save as.. run on the page
    // (a new tab, a file picker, a download), the rest through the view model's commands.
    static readonly (string Key, string Label)?[] MenuDef =
    [
        ("show", "Gallery_Show"), ("rename", "Gallery_Rename"), null,
        ("shotgroup", "Gallery_AddShotGroup"), null,
        ("left", "Gallery_RotateLeft"), ("right", "Gallery_RotateRight"), null,
        ("add", "Gallery_Add"), ("saveas", "Gallery_SaveAs"), null,
        ("cut", "Gallery_Cut"), ("copy", "Gallery_Copy"), ("paste", "Gallery_Paste"), null,
        ("delete", "Gallery_Delete"), null,
        ("selectall", "Gallery_SelectAll"),
    ];

    static ICommand Command(GalleryTabViewModel g, string key) => key switch
    {
        "show" => g.ShowCommand, "rename" => g.RenameCommand, "shotgroup" => g.AddShotGroupCommand,
        "left" => g.RotateLeftCommand, "right" => g.RotateRightCommand, "add" => g.AddCommand, "saveas" => g.SaveAsCommand,
        "cut" => g.CutCommand, "copy" => g.CopyCommand, "paste" => g.PasteCommand, "delete" => g.DeleteCommand,
        _ => g.SelectAllCommand,
    };

    public static void Map(RouteGroupBuilder api, AppState st)
    {
        // an item's bytes: a picture inline (PictureBytes: a raster by its bytes, else a download); a file as a download, or
        // inline for Show.. when it is a PDF (what a browser opens in place of GMP's system opener) or a raster. Nothing else
        // goes inline: an .xml or .svg would run as a page of this origin. ?v= is the picture's stamp (Json), so a URL
        // names one picture and may be cached; an index that now holds another item is asked again.
        api.MapGet("/s/{id}/gallery/{tab:long}/{index:int}", (string id, long tab, int index, string? show, string? v, HttpResponse res) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            res.Headers.XContentTypeOptions = "nosniff";
            res.Headers.ContentSecurityPolicy = "sandbox";
            lock (s.Gate)
            {
                if (Find(s, tab) is not { } g || index < 0 || index >= g.Cards.Count) return Results.NotFound();
                var item = g.Cards[index].Item;
                if (item.IsPicture) return PictureBytes.Serve(res, item.Data, v, item.Name);
                PictureBytes.Cache(res, item.Data, null);
                var inline = show is "1" or "true" && GalleryImages.CanShow(item)
                    ? Path.GetExtension(item.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" : PictureBytes.RasterMime(item.Data)
                    : null;
                return Results.File(item.Data, inline ?? "application/octet-stream", inline == null ? item.Name : null);
            }
        });

        // Add.. (GMP's "Add files..") or a drop / paste (dropped=1); both keep a file that is no
        // picture as a file: the files uploaded to a temporary folder, each under its own name, read by GMP, then removed
        api.MapPost("/s/{id}/gallery/{tab:long}/add", async (string id, long tab, HttpRequest req) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var form = await req.ReadFormAsync();
            if (form.Files.Count == 0) return Api.Bad("Choose a file.");
            var dir = Directory.CreateTempSubdirectory("gmp-web-gallery-").FullName;
            var paths = new List<string>();
            try
            {
                var n = 0;
                foreach (var f in form.Files)
                {
                    var name = SafeFileName.Of(Path.GetFileName(f.FileName.Replace('\\', '/')), Strings.Plain("Gallery_Noname"));
                    var path = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, (n++).ToString())).FullName, name);
                    await using var fs = File.Create(path);
                    await f.CopyToAsync(fs);
                    paths.Add(path);
                }
                Task run;
                lock (s.Gate)
                {
                    if (Find(s, tab) is not { } g) return Api.Bad("No such tab.");
                    if (s.Document.Locked) return Api.Bad("The load is locked.");
                    // GMP's add goes on after its Task.Run (Take), then edits the load: its continuations come back under the gate
                    if (form["dropped"] == "1") run = s.StartUnderGate(() => g.AddDroppedAsync(paths));
                    else
                    {
                        s.Dialogs.GalleryFiles = paths;
                        run = s.StartUnderGate(() => g.AddCommand.ExecuteAsync(null));
                    }
                }
                try { await run; }
                finally { lock (s.Gate) s.Dialogs.GalleryFiles = []; }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return await Api.Show(s);
        });

        // Save as..: GMP's SaveAs writes the selected item (a picture as JPEG or PNG by its name) to a temporary file
        // under the name GMP suggests, handed back as a download
        api.MapGet("/s/{id}/gallery/{tab:long}/saveas", async (string id, long tab) =>
        {
            if (st.Sessions.Find(id) is not { } s) return Api.Gone();
            var dir = Directory.CreateTempSubdirectory("gmp-web-gallery-").FullName;
            try
            {
                string? path = null;
                Task run;
                lock (s.Gate)
                {
                    if (Find(s, tab) is not { } g) return Api.Bad("No such tab.");
                    if (!g.SaveAsCommand.CanExecute(null)) return Api.Bad("Select one item.");
                    // GMP's dialog lets the user give the name an extension; a download can't, so a picture named
                    // without one gets its type's
                    var type = g.Cards.First(c => c.IsSelected).Item is { IsPicture: true, Type.Length: > 0 } item ? "." + item.Type.ToLowerInvariant() : "";
                    s.Dialogs.GallerySavePath = name => path = Path.Combine(dir, Path.HasExtension(name) ? name : name + type);
                    run = g.SaveAsCommand.ExecuteAsync(null);
                }
                await run;
                lock (s.Gate) s.Dialogs.GallerySavePath = null;
                if (path == null || !File.Exists(path)) return Api.Bad("The file could not be written.");
                return Results.File(await File.ReadAllBytesAsync(path), "application/octet-stream", Path.GetFileName(path));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
    }

    static GalleryTabViewModel? Find(LoadSession s, long tab) => s.Vm.AppendixTabs.FirstOrDefault(t => t.Id == tab) as GalleryTabViewModel;

    /// <summary>The tab's actions under the gate: gclick = a click on a card (Row; On = Ctrl/Cmd held, toggles it),
    /// gmenu = a menu item by key (Field) after GMP's right-click selection of the card (Row); Change Name/Description..
    /// brings the new name (Text) the page asked for.</summary>
    internal static IResult? Tab(LoadSession s, GalleryTabViewModel g, Drawing.TabRequest r, out Task? pending)
    {
        pending = null;
        var card = r.Row is { } i && i >= 0 && i < g.Cards.Count ? g.Cards[i] : null;
        switch (r.Action)
        {
            case "gclick":
                if (card == null) return Api.Bad("No such item.");
                g.Click(card, r.On == true);
                return null;
            case "gmenu":
                var key = r.Field ?? "";
                if (MenuDef.All(m => m?.Key != key) || key is "show" or "add" or "saveas") return Api.Bad("No such menu item.");
                g.SelectForMenu(card);
                g.MenuOpening();
                var cmd = Command(g, key);
                if (!cmd.CanExecute(null)) return Api.Bad("Not available for this selection.");
                if (key == "rename")
                {
                    if (string.IsNullOrWhiteSpace(r.Text)) return null;
                    s.Dialogs.NextText = r.Text;
                }
                pending = Drawing.Run(cmd, null, s);
                return null;
        }
        return Api.Bad("Unknown tab action.");
    }

    /// <summary>The tab as the page draws it: the cards (selected, whether Show.. may open it), the lock, and GMP's
    /// menu with each item enabled for the selection as it is.</summary>
    public static object Json(GalleryTabViewModel g, bool locked)
    {
        g.MenuOpening();
        return new
        {
            kind = "gallery",
            canEdit = !locked,
            cards = g.Cards.Select(c => new
            {
                index = c.Index, header = c.Header, ext = c.Extension, picture = c.Item.IsPicture, name = c.Item.Name,
                selected = c.IsSelected, canShow = GalleryImages.CanShow(c.Item),
                v = c.Item.IsPicture ? PictureBytes.Stamp(c.Item.Data) : null,   // the picture's URL version
            }),
            menu = MenuDef.Select(m => m is { } x ? new { key = x.Key, label = Strings.Plain(x.Label), enabled = Command(g, x.Key).CanExecute(null) } : null),
        };
    }
}
