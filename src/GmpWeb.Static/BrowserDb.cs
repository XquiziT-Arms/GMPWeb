// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Reflection;
using System.Runtime.InteropServices;
using Grt.Core;
using Grt.DbCodec;
using Grt.Shared;
using Microsoft.Data.Sqlite;

namespace GmpWeb.Static;

/// <summary>GMP's ReloadingDb.Open for the browser, where Aes.Create() throws: the same steps and the same words for each
/// failure, with the pages decrypted by <c>decrypt</c> (the browser's WebCrypto in ApiHost, GMP's OfbCipher in the tests).
/// The file is read into one unmanaged image, decrypted there in place, and SQLite reads it as GMP's does; ReloadingDb is
/// built by its private constructors (BrowserDbTests fails when they, Open or the linked SqliteImage.cs change).</summary>
public static class BrowserDb
{
    const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly ConstructorInfo Opened = typeof(ReloadingDb).GetConstructor(Own, [typeof(SqliteConnection), typeof(IntPtr), typeof(string)])
        ?? throw new MissingMethodException("ReloadingDb(SqliteConnection, IntPtr, string)");
    static readonly ConstructorInfo NotOpened = typeof(ReloadingDb).GetConstructor(Own, [typeof(string)])
        ?? throw new MissingMethodException("ReloadingDb(string)");
    static readonly ConstructorInfo FolderOpened = typeof(ReloadingDb).GetConstructor(Own, [typeof(SqliteConnection), typeof(string)])
        ?? throw new MissingMethodException("ReloadingDb(SqliteConnection, string)");
    static readonly FieldInfo Connection = typeof(ReloadingDb).GetField("_db", Own)
        ?? throw new MissingFieldException("ReloadingDb._db");

    /// <summary>The tables the shipped folder's files made, kept (gmp-worker.js): <c>cache</c> holds them when the browser
    /// has them for these files and this build; a start that reads the files leaves them in <c>cache</c>.new.</summary>
    public static string NewCache(string cache) => cache + ".new";

    /// <summary>A tester's Database folder (plain files) as GMP's ReloadingDb.Open opens it, from the tables an earlier
    /// start made of the same files when the browser kept them (<paramref name="cache"/>, put there by gmp-worker.js;
    /// reading the files' XML takes most of a start in the browser). Without them, or when they don't open, the files
    /// are read as in GMP and the tables written to <see cref="NewCache"/> for the worker to keep.</summary>
    public static ReloadingDb OpenFolder(string folder, string cache)
    {
        if (File.Exists(cache))
        {
            byte[]? image = null;
            try { image = File.ReadAllBytes(cache); File.Delete(cache); } catch { }
            if (image != null && FromImage(folder, image) is { } kept) return kept;
        }
        var db = ReloadingDb.Open(folder);
        if (db.Available && Connection.GetValue(db) is SqliteConnection c)
            try { File.WriteAllBytes(NewCache(cache), SqliteImage.Serialize(c)); } catch { }
        return db;
    }

    /// <summary>The folder's tables from a kept image (writable, as OpenFolder's in-memory ones), or null when it isn't one.</summary>
    static ReloadingDb? FromImage(string folder, byte[] image)
    {
        var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        try
        {
            db.Open();
            SqliteImage.OpenWritable(db, image);
            using var check = db.CreateCommand();
            foreach (var table in new[] { "caliber", "projectile", "propellant" })
            {
                check.CommandText = $"SELECT geloescht, mode FROM {table} LIMIT 1";
                check.ExecuteScalar();
            }
            check.CommandText = "SELECT uuid, name FROM image LIMIT 1";
            check.ExecuteScalar();
            return (ReloadingDb)FolderOpened.Invoke([db, Path.GetFullPath(folder)]);
        }
        catch
        {
            db.Dispose();
            return null;
        }
    }

    /// <param name="decrypt">decrypts the image's pages (the file's, from page 1) in place</param>
    public static ReloadingDb Open(string path, Action<IntPtr, long> decrypt)
    {
        if (Directory.Exists(path)) return ReloadingDb.Open(path);   // plain files: nothing to decrypt
        IntPtr image;
        long size;
        bool standIn = !GrtKey.HasGrtPassphrase;
        try
        {
            if (!File.Exists(path)) return Fail($"Database not found: {path}");
            (image, size) = Read(path);
            try { decrypt(image, size); }
            catch { Marshal.FreeHGlobal(image); throw; }
        }
        catch (Exception e)
        {
            return Fail($"Cannot read database {path}: {e.Message}");
        }

        // Pooling off: Dispose must really close the handle before the image is freed.
        var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        try
        {
            db.Open();
            SqliteImage.OpenReadOnly(db, image, size);
            using var check = db.CreateCommand();
            foreach (var table in new[] { "caliber", "projectile", "propellant" })
            {
                check.CommandText = $"SELECT geloescht, mode FROM {table} LIMIT 1";
                check.ExecuteScalar();
            }
            return (ReloadingDb)Opened.Invoke([db, image, path]);
        }
        catch (Exception e)
        {
            db.Dispose();
            Marshal.FreeHGlobal(image);
            if (standIn && e is not SqliteException { SqliteErrorCode: 1 })
                return Fail($"This build can't open the database of Gordon's Reloading Tool (built without its passphrase): {path}");
            return Fail($"Not a database of Gordon's Reloading Tool (wrong key or damaged): {path}: {e.Message}");
        }
    }

    static ReloadingDb Fail(string reason) => (ReloadingDb)NotOpened.Invoke([reason]);

    /// <summary>The file as it is (still encrypted) in a new unmanaged image, a slice at a time.</summary>
    static (IntPtr Image, long Size) Read(string path)
    {
        using var file = File.OpenRead(path);
        long size = file.Length;
        if (size % PageCipher.PageSize != 0) throw new ArgumentException($"Input length must be a multiple of {PageCipher.PageSize}.");
        var image = Marshal.AllocHGlobal((nint)size);
        try
        {
            var slice = new byte[256 * PageCipher.PageSize];
            for (long done = 0; done < size;)
            {
                int n = (int)Math.Min(slice.Length, size - done);
                file.ReadExactly(slice, 0, n);
                Marshal.Copy(slice, 0, image + (nint)done, n);
                done += n;
            }
            return (image, size);
        }
        catch
        {
            Marshal.FreeHGlobal(image);
            throw;
        }
    }
}
