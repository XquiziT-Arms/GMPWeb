// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Grt.Core;
using Grt.DbCodec;
using Microsoft.Data.Sqlite;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>BrowserDb against GMP's own ReloadingDb.Open, with GMP's managed OfbCipher standing in for WebCrypto.</summary>
public class BrowserDbTests
{
    /// <summary>The managed stand-in for the browser's WebCrypto: the image's pages decrypted in place, a slice at a time.</summary>
    static void Managed(IntPtr image, long size)
    {
        using var cipher = new OfbCipher(GrtKey.Derive(GrtKey.DefaultPassphrase));
        var slice = new byte[256 * PageCipher.PageSize];
        for (long done = 0; done < size;)
        {
            int n = (int)Math.Min(slice.Length, size - done);
            Marshal.Copy(image + (nint)done, slice, 0, n);
            DatabaseCodec.DecryptPages(cipher, slice.AsSpan(0, n), firstPage: (uint)(done / PageCipher.PageSize + 1));
            Marshal.Copy(slice, 0, image + (nint)done, n);
            done += n;
        }
    }

    /// <summary>BrowserDb copies Open's steps and builds ReloadingDb through its private constructors: a change to
    /// either, or to the linked SqliteImage.cs, must be looked at again.</summary>
    [Fact]
    public void GmpPiecesUnchanged()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(GmpRoot, "src/Shared/SqliteImage.cs"))));
        Assert.Equal("1b5bae69a5ac8dd99aa7ffd33092e4d1d3e1424c16f2253647b215e6b39fad09", hash);
        var open = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(OpenSource())));
        Assert.Equal(OpenHash, open);
        const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;
        Assert.NotNull(typeof(ReloadingDb).GetConstructor(Own, [typeof(SqliteConnection), typeof(IntPtr), typeof(string)]));
        Assert.NotNull(typeof(ReloadingDb).GetConstructor(Own, [typeof(string)]));
    }

    // ReloadingDb.Open and DecryptToImage as written in GMP's ReloadingDb.cs (from "public static ReloadingDb Open(" to
    // the next "public "), whose steps and words BrowserDb follows
    const string OpenHash = "8b3187c031be0feb95aba8b92d25d044eea0dc53d63d50c925dfbd72685a071f";

    static string OpenSource()
    {
        var src = File.ReadAllText(Path.Combine(GmpRoot, "src/Grt.Core/ReloadingDb.cs"));
        var from = src.IndexOf("    public static ReloadingDb Open(", StringComparison.Ordinal);
        var to = src.IndexOf("    public ", from + 10, StringComparison.Ordinal);
        return src[from..to];
    }

    /// <summary>An imported GordonsReloadingTool.db (a synthetic one, encrypted as Gordon's) and a tester's Database
    /// folder (what the site ships) open as in GMP.</summary>
    [Theory, InlineData("an encrypted .db"), InlineData("Charlie's Database folder")]
    public void OpensLikeGmp(string what)
    {
        var path = what == "an encrypted .db" ? SyntheticDb.Path : Db;
        using var gmp = ReloadingDb.Open(path);
        using var ours = BrowserDb.Open(path, Managed);
        Assert.True(gmp.Available, gmp.Reason);
        Assert.True(ours.Available, ours.Reason);
        Assert.Equal(gmp.Source, ours.Source);
        foreach (var list in new Func<ReloadingDb, IReadOnlyList<DbItem>>[]
                 { d => d.SearchPropellants("", int.MaxValue), d => d.SearchProjectiles("", null, int.MaxValue), d => d.SearchCalibers("", int.MaxValue) })
        {
            var (a, b) = (list(gmp), list(ours));
            Assert.Equal(a.Count, b.Count);
            Assert.True(a.Count > 100);
            Assert.Equal(JsonSerializer.Serialize(a.Take(20)), JsonSerializer.Serialize(b.Take(20)));
        }
    }

    public static TheoryData<string> BadFiles => new("missing", "empty", "odd size", "truncated", "a load");

    /// <summary>Review focus 4: the wrong file, a 0-byte or a truncated copy gives GMP's own reason, word for word.</summary>
    [Theory, MemberData(nameof(BadFiles))]
    public void FailsLikeGmp(string what)
    {
        var dir = Directory.CreateTempSubdirectory("gmpweb-browserdb-").FullName;
        try
        {
            var path = Path.Combine(dir, "GordonsReloadingTool.db");
            switch (what)
            {
                case "empty": File.WriteAllBytes(path, []); break;
                case "odd size": File.WriteAllBytes(path, new byte[1000]); break;
                case "truncated":
                    using (var f = File.OpenRead(SyntheticDb.Path)) { var b = new byte[64 * 1024]; f.ReadExactly(b); File.WriteAllBytes(path, b); }
                    break;
                case "a load": File.Copy(Path.Combine(Validation, "loads", Loads[0] + ".grtload"), path); break;
            }
            using var gmp = ReloadingDb.Open(path);
            using var ours = BrowserDb.Open(path, Managed);
            Assert.False(ours.Available);
            Assert.False(string.IsNullOrEmpty(ours.Reason));
            Assert.Equal(gmp.Reason, ours.Reason);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A decryption that fails (WebCrypto refusing) reads as a file that can't be read, not a crash.</summary>
    [Fact]
    public void DecryptFailureIsAReason()
    {
        using var ours = BrowserDb.Open(SyntheticDb.Path, (_, _) => throw new InvalidOperationException("no WebCrypto"));
        Assert.False(ours.Available);
        Assert.Equal($"Cannot read database {SyntheticDb.Path}: no WebCrypto", ours.Reason);
    }
}
