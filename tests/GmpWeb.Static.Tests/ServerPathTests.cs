// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.Core;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>What the page is told about files: names, never the server's folders.</summary>
public class ServerPathTests
{
    [Fact]
    public void StartUpNoticesNameTheFiles()
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-start-notices-").FullName;
        var elsewhere = Directory.CreateTempSubdirectory("gmpweb-start-elsewhere-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(loads, "broken.grtload"), "not a load");
            var recovered = Path.Combine(Recovery.Folder(loads), "lost.grtload.recovered");
            Directory.CreateDirectory(Path.GetDirectoryName(recovered)!);
            File.WriteAllText(recovered, "copy");
            File.WriteAllText(Path.Combine(Recovery.Folder(loads), "recovered.txt"), recovered + Environment.NewLine);
            string[] paths = [Path.Combine(loads, "gone.grtload"), Path.Combine(loads, "broken.grtload"), Path.Combine(elsewhere, "away.grtload")];
            LastOpen.Write(Path.Combine(loads, "gmp-web-session.json"), new LastOpen(paths, 0, Windows: [new WindowSession(paths, 0, null)]));

            IReadOnlyList<string> notices;
            using (var st = new AppState(Options.Parse(["--loads", loads, "--db", Db])))
            {
                st.StartUp();
                notices = st.TakeStartNotices();
            }
            var all = string.Join("\n", notices);
            Assert.Equal(3, notices.Count);
            Assert.Contains("Recovered/lost.grtload.recovered", all);
            Assert.Contains("broken.grtload", all);
            Assert.Contains("gone.grtload", all);
            Assert.Contains("away.grtload", all);
            Assert.DoesNotContain(loads, all);
            Assert.DoesNotContain(elsewhere, all);
        }
        finally
        {
            Directory.Delete(loads, true);
            Directory.Delete(elsewhere, true);
        }
    }

    [Fact]
    public void ServerFoldersStayOnTheServerPastTheProxy()
    {
        var root = Datasheet.DefaultCacheRoot();
        var message = $"The datasheet x.pdf was not found.\nIt is looked for here:\n{Path.Combine(root, "CIP", "x.pdf")}";
        Options Opts(string? host) => new(Port: 0, Lan: false, Loads: Scratch, Db: Db, DbGiven: true, Open: false, Host: host);
        Assert.Equal(message, Guard.Proxied(Opts(null), message, root, "datasheets"));   // here GMP's message as it is
        var proxied = Guard.Proxied(Opts("gmp.example.org"), message, root, "datasheets");
        Assert.DoesNotContain(root, proxied);
        Assert.Contains(Path.Combine("datasheets", "CIP", "x.pdf"), proxied);
    }
}
