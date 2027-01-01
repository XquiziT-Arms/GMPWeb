// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.Core;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>A load from the browser's computer has no file in the loads folder, so the session keeps its content: a
/// restart (a language change, a reload of the page) opens it again under its name, as GMP opens its session's files.</summary>
public class UploadsKeptTests
{
    [Fact]
    public void AnUploadedLoadComesBackAfterARestart()
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-uploads-").FullName;
        var away = Directory.CreateTempSubdirectory("gmpweb-uploads-away-").FullName;
        try
        {
            var picked = Path.Combine(away, "Picked load.grtload");
            File.Copy(Path.Combine(Validation, "loads", Loads[0] + ".grtload"), picked);
            string[] args = ["--loads", loads, "--db", Db];
            string caption, xml;
            using (var st = new AppState(Options.Parse(args)))
            {
                st.StartUp();
                var s = st.StartUpload(GrtLoadFile.Open(picked));
                xml = s.Document.Snapshot().ToString();   // as the tab shows it (the app's settings put in, as on any open)
                caption = s.Document.Caption;
                Assert.Equal("Picked load", caption);
                Assert.True(File.Exists(st.UploadsFile));
            }
            File.Delete(picked);   // the browser's file is gone: the kept copy is what opens

            using (var st = new AppState(Options.Parse(args)))
            {
                st.StartUp();
                var s = Assert.Single(st.Sessions.All);   // no new empty load: the upload is the session's load
                Assert.Null(s.LoadsFile);
                Assert.Equal(caption, s.Document.Caption);
                Assert.Equal(xml, s.Document.Snapshot().ToString());
                Assert.False(s.Document.Changed);
                Assert.Equal(s.Id, st.OnTopId);

                // saved to the loads folder, it is a file of the session and no longer kept as an upload
                var saved = Path.Combine(loads, "Picked load.grtload");
                GrtLoadFile.Save(s.Document, saved);
                s.LoadsFile = saved;
                st.SessionChanged();
                Assert.False(File.Exists(st.UploadsFile));
            }

            using (var st = new AppState(Options.Parse(args)))
            {
                st.StartUp();
                Assert.Equal([Path.Combine(loads, "Picked load.grtload")], st.Sessions.All.Select(s => s.LoadsFile));
            }
        }
        finally
        {
            Directory.Delete(loads, true);
            Directory.Delete(away, true);
        }
    }

    [Fact]
    public void TheSameUploadsAreNotWrittenAgain()
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-uploads-same-").FullName;
        try
        {
            using var st = new AppState(Options.Parse(["--loads", loads, "--db", Db]));
            st.StartUp();
            st.StartUpload(GrtLoadFile.Open(Path.Combine(Validation, "loads", Loads[0] + ".grtload")));
            var old = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(st.UploadsFile, old);
            st.SessionChanged();
            Assert.Equal(old, File.GetLastWriteTimeUtc(st.UploadsFile));
        }
        finally { Directory.Delete(loads, true); }
    }

    [Theory]
    [InlineData(false, 1L << 20)]   // loads with a DTD are refused, as GMP's own reader refuses them
    [InlineData(true, 10)]          // a file over the limit is not read
    public void AnUnsafeOrOversizedUploadsFileOpensNothing(bool oversized, long limit)
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-uploads-bad-").FullName;
        try
        {
            var xml = GrtLoadFile.Open(Path.Combine(Validation, "loads", Loads[0] + ".grtload")).Snapshot().ToString();
            if (!oversized) xml = "<!DOCTYPE x [<!ENTITY a \"b\">]>" + xml;
            File.WriteAllText(Path.Combine(loads, "gmp-web-uploads.json"),
                System.Text.Json.JsonSerializer.Serialize(new[] { new { Xml = xml, Caption = "bad", OnTop = true } }));
            using var st = new AppState(Options.Parse(["--loads", loads, "--db", Db]));
            st.UploadsLimit = limit;
            st.StartUp();
            Assert.All(st.Sessions.All, s => Assert.Null(s.Uploaded));
        }
        finally { Directory.Delete(loads, true); }
    }

    [Fact]
    public void AClosedUploadIsNotKept()
    {
        var loads = Directory.CreateTempSubdirectory("gmpweb-uploads-closed-").FullName;
        try
        {
            string[] args = ["--loads", loads, "--db", Db];
            using (var st = new AppState(Options.Parse(args)))
            {
                st.StartUp();
                var s = st.StartUpload(GrtLoadFile.Open(Path.Combine(Validation, "loads", Loads[0] + ".grtload")));
                Assert.True(File.Exists(st.UploadsFile));
                st.Sessions.Close(s.Id);
                Assert.False(File.Exists(st.UploadsFile));
            }
            File.WriteAllText(Path.Combine(loads, "gmp-web-uploads.json"), "not json");   // a broken file opens nothing
            using (var st = new AppState(Options.Parse(args)))
            {
                st.StartUp();
                Assert.All(st.Sessions.All, s => Assert.Null(s.Uploaded));
            }
        }
        finally { Directory.Delete(loads, true); }
    }
}
