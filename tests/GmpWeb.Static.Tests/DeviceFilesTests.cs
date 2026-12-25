// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;
using static GmpWeb.Static.Tests.Fixture;

namespace GmpWeb.Static.Tests;

/// <summary>A load file to and from the device (File ▸ Open from this device, Save a copy to this device, Share): the
/// page's own texts, the names the upload takes and the download the static build's page reads.</summary>
public class DeviceFilesTests
{
    [Fact]
    public void EveryGuiLanguageHasEveryText()
    {
        var languages = Directory.GetFiles(Path.Combine(GmpRoot, "src", "Grt.App", "Translations"), "gmp.*.locale")
            .Select(f => Path.GetFileName(f).Split('.')[1]).Append("en").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(languages, WebStrings.Texts.Keys.Order(StringComparer.Ordinal).ToList());
        foreach (var (language, texts) in WebStrings.Texts)
        {
            Assert.Equal(WebStrings.Keys.Length, texts.Length);
            Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t)));
            if (language != "en") Assert.All(texts.Zip(WebStrings.Texts["en"]), p => Assert.NotEqual(p.Second, p.First));
        }
    }

    [Fact]
    public async Task InfoHasTheTexts()
    {
        var texts = (await Send("GET", "/api/info")).Json()["texts"]!;
        foreach (var key in WebStrings.Keys) Assert.False(string.IsNullOrEmpty((string?)texts[key]), key);
        Assert.Contains("{0}", (string)texts["Error_NotALoad"]!);
    }

    [Fact]
    public async Task DownloadIsNamedAfterTheLoad()
    {
        var id = await Open(Loads[0]);
        try
        {
            var r = await Send("GET", $"/api/s/{Uri.EscapeDataString(id)}/download");
            Assert.Equal(200, r.Status);
            Assert.Equal(Loads[0] + ".grtload", r.FileName);
            Assert.True(r.Body.Length > 1000);
        }
        finally { await Close(id); }
    }

    // the picker takes any file: the page refuses other names, and so does the upload behind it
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("load.grtload.pdf")]
    public async Task UploadRefusesOtherNames(string name)
    {
        const string boundary = "----gmpweb-test-boundary";
        var body = Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\n" +
            $"Content-Type: application/octet-stream\r\n\r\nnot a load\r\n--{boundary}--\r\n");
        Assert.Equal(400, (await Send("POST", "/api/upload", "multipart/form-data; boundary=" + boundary, body)).Status);
    }
}
