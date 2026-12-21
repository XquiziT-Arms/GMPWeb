// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.Core;
using GmpWeb;

namespace GmpWeb.Static.Tests;

/// <summary>GMP's move-aside for the browser's stored .db (AppState.MoveStoredDb): kept in the user folder as
/// OldImport names it, only when a shipped database is there to open instead.</summary>
public class StoredDbMoveTests
{
    static (string Root, string Db, string User, string Shipped) Scratch(bool shipped = true)
    {
        var root = Directory.CreateTempSubdirectory("gmp-web-moved-").FullName;
        var db = Path.Combine(root, "db", "GordonsReloadingTool.db");
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        File.WriteAllBytes(db, new byte[4096]);
        var user = Path.Combine(root, "home", "GRTMultiPlatform");
        Directory.CreateDirectory(user);
        var ship = Path.Combine(root, "Database");
        Directory.CreateDirectory(ship);
        if (shipped) File.WriteAllText(Path.Combine(ship, "propellant.xml"), "<x/>");
        return (root, db, user, ship);
    }

    [Fact]
    public void MovedIntoTheNamedFolder()
    {
        var s = Scratch();
        try
        {
            var moved = AppState.MoveStoredDb(s.Db, s.User, s.Shipped);
            Assert.Equal(Path.Combine(Path.GetFullPath(s.User), OldImport.AsideName), moved);
            Assert.False(File.Exists(s.Db));
            Assert.Equal(4096, new FileInfo(Path.Combine(moved!, "GordonsReloadingTool.db")).Length);
            // another one later (not expected, but never over the first): " 2"
            File.WriteAllBytes(s.Db, new byte[10]);
            Assert.Equal(moved + " 2", AppState.MoveStoredDb(s.Db, s.User, s.Shipped));
            Assert.Equal(4096, new FileInfo(Path.Combine(moved!, "GordonsReloadingTool.db")).Length);
        }
        finally { Directory.Delete(s.Root, true); }
    }

    [Fact]
    public void KeptWithoutAShippedDatabaseOrWithoutADb()
    {
        var s = Scratch(shipped: false);
        try
        {
            Assert.Null(AppState.MoveStoredDb(s.Db, s.User, s.Shipped));
            Assert.True(File.Exists(s.Db));
            File.WriteAllText(Path.Combine(s.Shipped, "propellant.xml"), "<x/>");
            File.Delete(s.Db);
            Assert.Null(AppState.MoveStoredDb(s.Db, s.User, s.Shipped));
            Assert.False(Directory.Exists(Path.Combine(s.User, OldImport.AsideName)));
        }
        finally { Directory.Delete(s.Root, true); }
    }
}
