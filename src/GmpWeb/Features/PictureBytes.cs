// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace GmpWeb.Features;

/// <summary>Picture bytes from a load or a file (a gallery picture, a shot group's target) as the browser gets them. The
/// type comes from the bytes, never from the file's own type attribute: only a raster the browser draws as a picture
/// (JPEG, PNG, GIF, BMP, WebP) is served as one, anything else (an SVG, an HTML page in disguise) is a download, so
/// nothing from a shared load runs as a page of this origin. Each picture's URL carries <see cref="Stamp"/>, so a
/// changed picture gets a new URL; the URL with the current stamp may be cached for good, any other is checked again.</summary>
public static class PictureBytes
{
    // one SHA-256 per byte array: a load's pictures are read again only when the appendix changes
    static readonly ConditionalWeakTable<byte[], string> Stamps = new();

    /// <summary>The picture's version for its URL (?v=): a short hash of the bytes.</summary>
    public static string Stamp(byte[] data) =>
        Stamps.GetValue(data, d => Convert.ToHexString(SHA256.HashData(d), 0, 8).ToLowerInvariant());

    /// <summary>The raster type the bytes start with, or null.</summary>
    public static string? RasterMime(ReadOnlySpan<byte> d) =>
        d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : d.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : d.StartsWith("GIF87a"u8) || d.StartsWith("GIF89a"u8) ? "image/gif"
        : d.StartsWith("BM"u8) && d.Length >= 26 ? "image/bmp"
        : d.Length >= 12 && d.StartsWith("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    /// <summary>The cache headers for an item's bytes asked for with <paramref name="v"/>: the current stamp = kept for
    /// good (a change makes a new URL); none or an old one = asked again each time.</summary>
    public static void Cache(HttpResponse res, byte[] data, string? v) =>
        res.Headers["Cache-Control"] = v != null && v == Stamp(data) ? "private, max-age=31536000, immutable" : "no-cache";

    /// <summary>Picture bytes as a response: the raster inline, anything else a download named <paramref name="name"/>;
    /// never sniffed by the browser, sandboxed if opened on its own.</summary>
    public static IResult Serve(HttpResponse res, byte[] data, string? v, string name)
    {
        res.Headers.XContentTypeOptions = "nosniff";
        res.Headers.ContentSecurityPolicy = "sandbox";
        Cache(res, data, v);
        return RasterMime(data) is { } mime ? Results.File(data, mime) : Results.File(data, "application/octet-stream", name);
    }
}
