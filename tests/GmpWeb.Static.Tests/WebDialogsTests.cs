// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

namespace GmpWeb.Static.Tests;

/// <summary>GMP's progress-window work (the datasheet download) stops when the request that runs it is dropped,
/// and answers false as GMP's ProgressWindow does on Cancel. Unread notices are capped, the oldest dropped.</summary>
public class WebDialogsTests
{
    [Fact]
    public async Task ProgressWorkStopsWhenTheRequestIsDropped()
    {
        var (dialogs, _) = WebDialogs.New();
        using var aborted = new CancellationTokenSource();
        Task<bool> run;
        using (WebDialogs.BeginRequest(aborted.Token))
        {
            run = dialogs.RunWithProgressAsync("t", "x", (_, ct) => Task.Delay(Timeout.Infinite, ct));
            aborted.Cancel();
            Assert.False(await run.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    [Fact]
    public async Task ProgressWorkRunsToTheEnd()
    {
        var (dialogs, _) = WebDialogs.New();
        var ran = false;
        using (WebDialogs.BeginRequest(CancellationToken.None))
            Assert.True(await dialogs.RunWithProgressAsync("t", "x", (_, _) => { ran = true; return Task.CompletedTask; }));
        Assert.True(ran);
    }

    /// <summary>GMP's SaveExportAsync (the Ballistic calculator's Export as CSV…) gets the path ExportSavePath gives for the
    /// suggested name and format; with none set it is cancelled (null), as before.</summary>
    [Fact]
    public async Task SaveExportAsksExportSavePath()
    {
        var (dialogs, d) = WebDialogs.New();
        Assert.Null(await dialogs.SaveExportAsync("a ballistics.csv", "csv"));
        d.ExportSavePath = (name, format) => "/tmp/x/" + name + "|" + format;
        Assert.Equal("/tmp/x/a ballistics.csv|csv", await dialogs.SaveExportAsync("a ballistics.csv", "csv"));
    }

    [Fact]
    public void UnreadNoticesKeepTheNewest()
    {
        var (_, d) = WebDialogs.New();
        for (var i = 0; i < WebDialogs.MaxNotices + 10; i++) d.Notice("n" + i);
        var taken = d.TakeNotices();
        Assert.Equal(WebDialogs.MaxNotices, taken.Count);
        Assert.Equal("n10", taken[0]);
        Assert.Empty(d.TakeNotices());
    }
}
