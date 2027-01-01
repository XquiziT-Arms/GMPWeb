// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

namespace GmpWeb.Static.Tests;

/// <summary>The browser keeps the changed loads after every change, and the next start writes them as the server's
/// recovery copies (Recovery), so a reload, a closed tab or a killed worker doesn't lose them.</summary>
public class BrowserRecoveryTests
{
    [Fact]
    public async Task ChangedLoad_KeptThenRecoveredAsTheServersCopy()
    {
        var dir = Directory.CreateTempSubdirectory("gmpweb-recovery-").FullName;
        var kept = Path.Combine(dir, "home", BrowserRecovery.FileName);
        var folder = Recovery.Folder(Path.Combine(dir, "loads"));
        var id = await Fixture.Open(Fixture.Loads[0]);
        var written = new List<string>();
        try
        {
            var s = Fixture.St.Sessions.All.Single(x => x.Id == id);
            var keep = new BrowserRecovery(kept);
            keep.Keep(Fixture.St.Sessions.All);
            Assert.False(File.Exists(kept));   // nothing changed: nothing kept

            lock (s.Gate) s.Document.Set("caliber", "name", "changed in the browser");
            keep.Keep(Fixture.St.Sessions.All);
            Assert.True(File.Exists(kept));
            keep.Keep([]);   // saved or closed without saving: no longer kept
            Assert.False(File.Exists(kept));
            keep.Keep(Fixture.St.Sessions.All);
            Assert.True(File.Exists(kept));

            // what the server writes for it on a crash, and what the next browser start writes from the kept file: the same
            var server = Recovery.Save([s], folder);
            written.AddRange(server);
            var browser = BrowserRecovery.Recover(kept, folder);
            written.AddRange(browser);
            Assert.Single(server);
            Assert.Single(browser);
            Assert.Equal(Path.Combine(Path.GetDirectoryName(s.LoadsFile!)!, Fixture.Loads[0] + " 2.recovered.grtload"), browser[0]);
            Assert.Equal(File.ReadAllBytes(server[0]), File.ReadAllBytes(browser[0]));
            Assert.False(File.Exists(kept));
            Assert.Equal(written, Recovery.TakeNotice(folder));
        }
        finally
        {
            await Fixture.Close(id);
            foreach (var f in written) File.Delete(f);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AKeptLoadWithADtdIsNotRecovered()
    {
        var dir = Directory.CreateTempSubdirectory("gmpweb-recovery-").FullName;
        try
        {
            var kept = Path.Combine(dir, BrowserRecovery.FileName);
            File.WriteAllText(kept, System.Text.Json.JsonSerializer.Serialize(new[]
                { new { Xml = "<!DOCTYPE x [<!ENTITY a \"b\">]><x>&a;</x>", LoadsFile = (string?)null, Caption = "bad" } }));
            Assert.Empty(BrowserRecovery.Recover(kept, Recovery.Folder(dir)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NothingKept_NothingRecovered()
    {
        var dir = Directory.CreateTempSubdirectory("gmpweb-recovery-").FullName;
        try
        {
            Assert.Empty(BrowserRecovery.Recover(Path.Combine(dir, BrowserRecovery.FileName), Recovery.Folder(dir)));
            File.WriteAllText(Path.Combine(dir, BrowserRecovery.FileName), "not json");
            Assert.Empty(BrowserRecovery.Recover(Path.Combine(dir, BrowserRecovery.FileName), Recovery.Folder(dir)));
        }
        finally { Directory.Delete(dir, true); }
    }
}
