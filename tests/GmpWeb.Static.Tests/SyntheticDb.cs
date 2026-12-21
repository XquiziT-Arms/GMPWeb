// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Runtime.InteropServices;
using Grt.Core;
using Grt.DbCodec;
using SQLitePCL;

namespace GmpWeb.Static.Tests;

/// <summary>An encrypted database shaped like Gordon's Reloading Tool's, as GMP's own tests make one (its
/// tests/TestSupport GrtTestDb and SqliteFixtures.CreateDb): GMP's columns (DbEntry.Columns), 1024-byte pages with 12
/// reserved bytes, encrypted with GMP's codec. Synthetic rows only: GMP Web ships no GordonsReloadingTool.db.</summary>
static class SyntheticDb
{
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_file_control")]
    static extern int FileControlReserve(IntPtr db, string zDbName, int op, ref int pArg);

    /// <summary>The encrypted file, made once per test run, with <paramref name="Rows"/> rows in each list.</summary>
    public static string Path => path.Value;
    public const int Rows = 150;
    static readonly Lazy<string> path = new(() => Create(System.IO.Path.Combine(Fixture.Scratch, "synthetic-db")));

    static string Create(string dir)
    {
        Directory.CreateDirectory(dir);
        var sql = string.Concat(DbEntry.Columns.Select(t =>
                $"CREATE TABLE {t.Key}(id INTEGER PRIMARY KEY, {string.Join(", ", t.Value)}, geloescht INTEGER NOT NULL DEFAULT 0);"))
            + "CREATE TABLE image(id INTEGER PRIMARY KEY, uuid, name, descr, scale, scaleunit, data, cdate, cby, type, mode, status, "
            + "geloescht INTEGER NOT NULL DEFAULT 0);"
            + string.Concat(DbEntry.Columns.Keys.Select(Rows_));
        var plain = System.IO.Path.Combine(dir, "plain.db");
        CreateDb(plain, sql);
        var file = System.IO.Path.Combine(dir, "GordonsReloadingTool.db");
        File.WriteAllBytes(file, DatabaseCodec.Encrypt(GrtKey.Derive(GrtKey.DefaultPassphrase), File.ReadAllBytes(plain)));
        File.Delete(plain);
        return file;
    }

    /// <summary>Rows 1..Rows of <paramref name="table"/>: every column "name nnn", mode blank (a row the lists show).</summary>
    static string Rows_(string table)
    {
        var cols = DbEntry.Columns[table];
        var values = cols.Select(c => c == "mode" ? "''" : $"printf('{c} %03d', n)");
        return $"WITH RECURSIVE s(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM s WHERE n < {Rows}) "
            + $"INSERT INTO {table}(id, {string.Join(", ", cols)}) SELECT n, {string.Join(", ", values)} FROM s;";
    }

    /// <summary>A SQLite file at <paramref name="file"/> as GRT's (1024-byte pages, 12 reserved bytes) with <paramref name="sql"/> run in it.</summary>
    static void CreateDb(string file, string sql)
    {
        Batteries.Init();
        if (File.Exists(file)) File.Delete(file);
        if (raw.sqlite3_open_v2(file, out var db, 6 /* READWRITE|CREATE */, null) is var rc and not 0)
            throw new InvalidOperationException($"sqlite3_open_v2 failed: {rc}");
        try
        {
            void Exec(string s)
            {
                if (raw.sqlite3_exec(db, s, null, null, out var err) is var r and not 0)
                    throw new InvalidOperationException($"sqlite3_exec failed ({r}: {err})");
            }
            Exec("PRAGMA page_size=1024;");
            int reserved = 12;
            if (FileControlReserve(db.DangerousGetHandle(), "main", 38 /* SQLITE_FCNTL_RESERVE_BYTES */, ref reserved) is var fc and not 0)
                throw new InvalidOperationException($"file_control RESERVE_BYTES failed: {fc}");
            Exec(sql);
        }
        finally { raw.sqlite3_close(db); }
    }
}
