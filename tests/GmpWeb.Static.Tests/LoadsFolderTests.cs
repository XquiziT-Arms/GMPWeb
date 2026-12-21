// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

namespace GmpWeb.Static.Tests;

/// <summary>The default loads folder after the GRT-Web-UI → GMP Web rename: the old folder keeps being used while it is
/// the only one, so nobody's loads go missing.</summary>
public class LoadsFolderTests
{
    static string ScratchHome()
    {
        var home = Directory.CreateTempSubdirectory("gmpweb-home-").FullName;
        Directory.CreateDirectory(Path.Combine(home, "Documents"));
        return home;
    }

    [Fact]
    public void NewNameWhenNeitherExists()
    {
        var home = ScratchHome();
        try { Assert.Equal(Path.Combine(home, "Documents", "GMP Web loads"), Options.DefaultLoads(home)); }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void OldFolderWhileItIsTheOnlyOne()
    {
        var home = ScratchHome();
        try
        {
            Directory.CreateDirectory(Path.Combine(home, "Documents", "GRT-Web-UI loads"));
            Assert.Equal(Path.Combine(home, "Documents", "GRT-Web-UI loads"), Options.DefaultLoads(home));
            Directory.CreateDirectory(Path.Combine(home, "Documents", "GMP Web loads"));
            Assert.Equal(Path.Combine(home, "Documents", "GMP Web loads"), Options.DefaultLoads(home));
        }
        finally { Directory.Delete(home, true); }
    }

    /// <summary>File ▸ Loads folder…: the remembered folder is used at the next start, --loads still wins, a folder that
    /// is gone (an unplugged drive) falls back to the default.</summary>
    [Fact]
    public void RememberedFolder_IsUsedAtStart_LoadsFlagWins()
    {
        var home = ScratchHome();
        try
        {
            string file = Path.Combine(home, "config", "GMP Web", "loads-folder.txt"), mine = Path.Combine(home, "My loads");
            Directory.CreateDirectory(mine);
            var current = Directory.CreateDirectory(Path.Combine(home, "Documents", "GMP Web loads")).FullName;
            File.WriteAllText(Path.Combine(current, WebPrefs.FileName), "{\"GuiLanguage\":\"de\"}");

            Assert.Equal(mine, LoadsFolder.Remember("  \"" + mine + Path.DirectorySeparatorChar + "\"  ", current, file, home));
            Assert.Equal(mine, Options.Parse([], file).Loads);
            Assert.False(Options.Parse([], file).LoadsGiven);
            // its settings came along, so the next start looks the same
            Assert.Equal("{\"GuiLanguage\":\"de\"}", File.ReadAllText(Path.Combine(mine, WebPrefs.FileName)));

            var given = Options.Parse(["--loads", current], file);
            Assert.Equal(current, given.Loads);
            Assert.True(given.LoadsGiven);

            Directory.Delete(mine, true);
            Assert.NotEqual(mine, Options.Parse([], file).Loads);
            Assert.Null(LoadsFolder.Remembered(file));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void Remember_RefusesARelativeOrMissingFolder_EmptyForgets()
    {
        var home = ScratchHome();
        try
        {
            var file = Path.Combine(home, "config", "GMP Web", "loads-folder.txt");
            var current = Directory.CreateDirectory(Path.Combine(home, "Documents", "GMP Web loads")).FullName;
            Assert.Throws<ArgumentException>(() => LoadsFolder.Remember("loads", current, file, home));
            Assert.Throws<ArgumentException>(() => LoadsFolder.Remember(Path.Combine(home, "nowhere"), current, file, home));
            Assert.False(File.Exists(file));

            LoadsFolder.Remember(home, current, file, home);
            Assert.Equal(home, LoadsFolder.Remembered(file));
            Assert.Equal(Options.DefaultLoads(home), LoadsFolder.Remember("", current, file, home));
            Assert.False(File.Exists(file));
        }
        finally { Directory.Delete(home, true); }
    }

    /// <summary>The page never sees or sets a server path from another computer.</summary>
    [Fact]
    public void OnlyOnThisComputer()
    {
        var o = new Options(0, false, "/x", "/db", true, false, null);
        Assert.True(LoadsFolder.Allowed(o));
        Assert.False(LoadsFolder.Allowed(o with { Lan = true }));
        Assert.False(LoadsFolder.Allowed(o with { Host = "gmp.example" }));
    }
}
