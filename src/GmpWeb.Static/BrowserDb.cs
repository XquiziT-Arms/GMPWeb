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
