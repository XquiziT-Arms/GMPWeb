// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.Core;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>GMP's AppArgs in GMP Web: --userdb and the files to open; GMP's --selftest (row 152).</summary>
public class StartArgumentsTests
{
    [Fact]
    public void FilesAreTheWordsThatAreNoOption()
    {
        var o = Options.Parse(["--port", "5099", "a.grtload", "--lan", "--userdb", "/u/db/", "--token", "secret-secret", "--db", "/x.db",
            "b.grtproject", "--open", "--host", "h", "--loads", "/l"]);
        Assert.Equal([Path.GetFullPath("a.grtload"), Path.GetFullPath("b.grtproject")], o.Files);
        Assert.Equal(Path.GetFullPath("/u/db"), o.UserDb);
        Assert.Null(Options.Parse([]).UserDb);
        Assert.Empty(Options.Parse(["--open"]).Files!);
    }

    [Fact]
    public void StartUpOpensTheFilesAfterTheSession()
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-start-args-").FullName;
        var elsewhere = Directory.CreateTempSubdirectory("gmpweb-start-args-away-").FullName;
        try
        {
            var source = Path.Combine(Validation, "loads", Loads[0] + ".grtload");
            var load = Path.Combine(loads, Loads[0] + ".grtload");
            File.Copy(source, load);
            var away = Path.Combine(elsewhere, "away.grtload");
            File.Copy(source, away);
            File.WriteAllText(Path.Combine(elsewhere, "broken.grtload"), "not a load");
            var user = Path.Combine(elsewhere, "user db");
            using var st = new AppState(Options.Parse(["--loads", loads, "--db", Db, "--userdb", user, load, away,
                Path.Combine(elsewhere, "broken.grtload"), Path.Combine(elsewhere, "gone.grtload"), load]));
            Assert.Equal(user, st.User.Folder);
            st.StartUp();
            var notices = string.Join("\n", st.TakeStartNotices());
            Assert.Equal([load, away], st.Sessions.All.Select(s => s.LoadsFile));   // a file given twice keeps its one tab
            Assert.Equal(st.Sessions.All[0].Id, st.OnTopId);                       // the last one given is on top
            Assert.Contains("broken.grtload", notices);
            Assert.Contains("gone.grtload", notices);
            Assert.DoesNotContain(elsewhere, notices);
            Assert.Equal([load, away], st.Prefs.Recent.Take(2));
        }
        finally
        {
            Directory.Delete(loads, true);
            Directory.Delete(elsewhere, true);
        }
    }

    [Fact]
    public void SelfTestChecksWithoutAServer()
    {
        var dir = Directory.CreateTempSubdirectory("gmpweb-selftest-").FullName;
        try
        {
            var load = Path.Combine(Validation, "loads", Loads[0] + ".grtload");
            var output = new StringWriter();
            Assert.Equal(2, SelfTest.Run([load, load], output, dir));
            output = new StringWriter();
            Assert.Equal(1, SelfTest.Run(["--db", Path.Combine(dir, "none.db"), "--userdb", dir, "--loads", dir, load], output, dir));
            var text = output.ToString();
            Assert.Contains("pmax ", text);
            Assert.Contains("Database not found", text);
            Assert.Contains("missing in", text);   // no page files beside this "program"
            Assert.EndsWith("selftest FAILED" + Environment.NewLine, text);
            Assert.True(SelfTest.TryGetArgs(["a", SelfTest.Flag, "b"], out var rest));
            Assert.Equal(["a", "b"], rest);
        }
        finally { Directory.Delete(dir, true); }
    }
}
