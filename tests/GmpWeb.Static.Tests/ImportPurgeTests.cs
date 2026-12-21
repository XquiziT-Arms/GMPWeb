// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using GmpWeb.Features;

namespace GmpWeb.Static.Tests;

/// <summary>Import uploads nobody comes back for leave the temp folder without another import.</summary>
public class ImportPurgeTests
{
    [Fact]
    public void OldUploadFoldersGo()
    {
        var old = Directory.CreateTempSubdirectory("gmp-web-import-").FullName;
        File.WriteAllText(Path.Combine(old, "track.csv"), "x");
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        var fresh = Directory.CreateTempSubdirectory("gmp-web-import-").FullName;
        try
        {
            Imports.Purge();
            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(fresh));
        }
        finally
        {
            foreach (var d in new[] { old, fresh }) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
    }
}
