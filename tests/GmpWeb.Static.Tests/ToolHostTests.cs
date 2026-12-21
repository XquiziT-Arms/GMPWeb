// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;

namespace GmpWeb.Static.Tests;

/// <summary>A dialog's fault that is not a ToolError answers 400 with a short message, not an empty 500.</summary>
public class ToolHostTests
{
    [Fact]
    public async Task FaultAnswersWithAMessage()
    {
        var r = await ToolHost.Safe("test", () => throw new InvalidOperationException("inner detail"));
        var ctx = new HttpContext(new HttpRequest("POST", "/api/tool/x/do", null, []));
        await r.ExecuteAsync(ctx);
        Assert.Equal(StatusCodes.Status400BadRequest, ctx.Response.StatusCode);
        var body = Encoding.UTF8.GetString(ctx.Response.Body);
        Assert.Contains("ran into an error", body);
        Assert.DoesNotContain("inner detail", body);
    }

    [Fact]
    public async Task CancelIsNotSwallowed() =>
        await Assert.ThrowsAsync<OperationCanceledException>(() => ToolHost.Safe("test", () => throw new OperationCanceledException()));
}
