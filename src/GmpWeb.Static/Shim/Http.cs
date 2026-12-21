// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;

// The part of ASP.NET Core's Microsoft.AspNetCore.Http that GmpWeb's handler files use, under the same names, so
// those files compile unchanged without ASP.NET. ApiRouter builds the request and reads the answer back.
namespace Microsoft.AspNetCore.Http;

/// <summary>A handler's answer, written into the response as ASP.NET's results write theirs.</summary>
public interface IResult
{
    Task ExecuteAsync(HttpContext httpContext);
}

/// <summary>ASP.NET's Results, the overloads the handlers use: the same status codes, content types and JSON.</summary>
public static class Results
{
    /// <summary>Program.cs's ConfigureHttpJsonOptions: the web defaults, NaN allowed.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    internal const string JsonType = "application/json; charset=utf-8";
    const string TextType = "text/plain; charset=utf-8";

    sealed class Result(int status, string? contentType, Func<Task<byte[]>>? body, string? fileName = null) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var r = httpContext.Response;
            r.StatusCode = status;
            if (contentType != null) r.ContentType = contentType;
            if (body != null) r.Body = await body();
            r.FileName = fileName;
        }
    }

    internal static byte[] ToJson(object? value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, value?.GetType() ?? typeof(object), JsonOptions);

    static IResult Json(int status, object? value) => new Result(status, JsonType, () => Task.FromResult(ToJson(value)));
    static IResult Maybe(int status, object? value) => value == null ? new Result(status, null, null) : Json(status, value);

    public static IResult Json(object? data) => Json(StatusCodes.Status200OK, data);
    public static IResult Ok(object? value = null) => Maybe(StatusCodes.Status200OK, value);
    public static IResult NotFound(object? value = null) => Maybe(StatusCodes.Status404NotFound, value);
    public static IResult BadRequest(object? error = null) => Maybe(StatusCodes.Status400BadRequest, error);
    public static IResult Conflict(object? error = null) => Maybe(StatusCodes.Status409Conflict, error);

    public static IResult Bytes(byte[] contents, string? contentType = null) =>
        new Result(StatusCodes.Status200OK, contentType ?? "application/octet-stream", () => Task.FromResult(contents));

    public static IResult Text(string? content, string? contentType = null) =>
        new Result(StatusCodes.Status200OK, contentType ?? TextType, () => Task.FromResult(Encoding.UTF8.GetBytes(content ?? "")));

    public static IResult Content(string? content, string? contentType = null) => Text(content, contentType);

    /// <summary>A 302. ApiResponse has no headers: the address is the body.</summary>
    public static IResult Redirect(string url) =>
        new Result(StatusCodes.Status302Found, null, () => Task.FromResult(Encoding.UTF8.GetBytes(url)));

    public static IResult File(byte[] fileContents, string? contentType = null, string? fileDownloadName = null, bool enableRangeProcessing = false) =>
        new Result(StatusCodes.Status200OK, contentType ?? "application/octet-stream", () => Task.FromResult(fileContents), fileDownloadName);

    /// <summary>A file on disk (the handlers pass full paths), read when the answer is written.</summary>
    public static IResult File(string path, string? contentType = null, string? fileDownloadName = null, bool enableRangeProcessing = false) =>
        new Result(StatusCodes.Status200OK, contentType ?? "application/octet-stream", () => System.IO.File.ReadAllBytesAsync(path), fileDownloadName);
}

public static class StatusCodes
{
    public const int Status200OK = 200;
    public const int Status302Found = 302;
    public const int Status400BadRequest = 400;
    public const int Status403Forbidden = 403;
    public const int Status404NotFound = 404;
    public const int Status405MethodNotAllowed = 405;
    public const int Status409Conflict = 409;
    public const int Status415UnsupportedMediaType = 415;
    public const int Status500InternalServerError = 500;
}

public static class HttpMethods
{
    public static bool IsGet(string method) => string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
    public static bool IsHead(string method) => string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
    public static bool IsOptions(string method) => string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase);
}

public sealed class HttpContext
{
    internal HttpContext(HttpRequest request) => Request = request;
    public HttpRequest Request { get; }
    public HttpResponse Response { get; } = new();
    public IFeatureCollection Features { get; } = new FeatureCollection();
    /// <summary>Never: the page that asked is the one running the request.</summary>
    public CancellationToken RequestAborted => default;
    public ConnectionInfo Connection { get; } = new();
}

/// <summary>The request never left the browser: it comes from this computer.</summary>
public sealed class ConnectionInfo
{
    public System.Net.IPAddress? RemoteIpAddress => System.Net.IPAddress.Loopback;
}

public sealed class HttpRequest
{
    readonly byte[] _body;
    Task<IFormCollection>? _form;

    internal HttpRequest(string method, string path, string? contentType, byte[] body)
    {
        Method = method;
        Path = new PathString(path);
        ContentType = contentType;
        _body = body;
    }

    public string Method { get; }
    public PathString Path { get; }
    public string? ContentType { get; }
    public long? ContentLength => _body.Length;
    public HeaderDictionary Headers { get; } = new();
    /// <summary>No Host: the request never left the browser.</summary>
    public HostString Host => default;
    public bool IsHttps => false;
    internal byte[] Body => _body;

    internal bool HasFormContentType => FormReader.IsForm(ContentType);

    /// <summary>The form, read once; a body that is no form throws as ASP.NET's does.</summary>
    public Task<IFormCollection> ReadFormAsync() => _form ??= Task.FromResult(FormReader.Read(ContentType, _body));
}

public sealed class HttpResponse
{
    readonly List<Func<Task>> _starting = [];
    public int StatusCode { get; set; } = StatusCodes.Status200OK;
    public string? ContentType { get; set; }
    public HeaderDictionary Headers { get; } = new();
    public void OnStarting(Func<Task> callback) => _starting.Add(callback);

    internal byte[] Body { get; set; } = [];
    internal string? FileName { get; set; }
    internal async Task StartAsync() { foreach (var c in _starting) await c(); }
}

/// <summary>Headers by name, any case; a missing one reads as "" (ASP.NET's empty StringValues).</summary>
public sealed class HeaderDictionary
{
    readonly Dictionary<string, string> _h = new(StringComparer.OrdinalIgnoreCase);
    public string this[string key] { get => _h.TryGetValue(key, out var v) ? v : ""; set => _h[key] = value; }
    public bool TryAdd(string key, string value) => _h.TryAdd(key, value);
    public string Origin { get => this["Origin"]; set => this["Origin"] = value; }
    public string XContentTypeOptions { get => this["X-Content-Type-Options"]; set => this["X-Content-Type-Options"] = value; }
    public string ContentSecurityPolicy { get => this["Content-Security-Policy"]; set => this["Content-Security-Policy"] = value; }
}

public readonly struct HostString
{
    public bool HasValue => Host.Length > 0;
    public string Host => "";
    public int? Port => null;
}

public readonly struct PathString(string? value)
{
    public string? Value { get; } = value;
    public bool Equals(string? other, StringComparison comparisonType) => string.Equals(Value, other, comparisonType);
}

public interface IFormFile
{
    string Name { get; }
    string FileName { get; }
    long Length { get; }
    Stream OpenReadStream();
    Task CopyToAsync(Stream target, CancellationToken cancellationToken = default);
}

public interface IFormFileCollection : IReadOnlyList<IFormFile>
{
    IFormFile? GetFile(string name);
}

public interface IFormCollection
{
    /// <summary>The field's value ("" when missing, values joined by commas: ASP.NET's StringValues as a string).</summary>
    string this[string key] { get; }
    IFormFileCollection Files { get; }
}

public delegate ValueTask<object?> EndpointFilterDelegate(EndpointFilterInvocationContext context);

public sealed class EndpointFilterInvocationContext
{
    internal EndpointFilterInvocationContext(HttpContext httpContext, object?[] arguments) => (HttpContext, Arguments) = (httpContext, arguments);
    public HttpContext HttpContext { get; }
    internal object?[] Arguments { get; }
}

/// <summary>multipart/form-data and application/x-www-form-urlencoded bodies, as ASP.NET's form reader reads them: a part
/// with a file name is a file, any other part a field.</summary>
static class FormReader
{
    sealed class FormFile(string name, string fileName, byte[] data) : IFormFile
    {
        public string Name => name;
        public string FileName => fileName;
        public long Length => data.Length;
        public Stream OpenReadStream() => new MemoryStream(data, false);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => target.WriteAsync(data, cancellationToken).AsTask();
    }

    sealed class Files(List<IFormFile> files) : IFormFileCollection
    {
        public IFormFile this[int index] => files[index];
        public int Count => files.Count;
        public IFormFile? GetFile(string name) => files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        public IEnumerator<IFormFile> GetEnumerator() => files.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    sealed class Form(Dictionary<string, List<string>> fields, List<IFormFile> files) : IFormCollection
    {
        public string this[string key] => fields.TryGetValue(key, out var v) ? string.Join(',', v) : "";
        public IFormFileCollection Files { get; } = new Files(files);
    }

    static string MediaType(string? contentType) => (contentType ?? "").Split(';')[0].Trim();

    public static bool IsForm(string? contentType) => MediaType(contentType).ToLowerInvariant() is "multipart/form-data" or "application/x-www-form-urlencoded";

    public static IFormCollection Read(string? contentType, byte[] body)
    {
        var fields = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var files = new List<IFormFile>();
        void Field(string k, string v) { if (!fields.TryGetValue(k, out var l)) fields[k] = l = []; l.Add(v); }
        switch (MediaType(contentType).ToLowerInvariant())
        {
            case "application/x-www-form-urlencoded":
                foreach (var (k, v) in Query.Parse(Encoding.UTF8.GetString(body))) Field(k, v);
                break;
            case "multipart/form-data":
                var boundary = Parameters(contentType!).GetValueOrDefault("boundary")
                    ?? throw new InvalidDataException("Missing content-type boundary.");
                foreach (var (headers, data) in Parts(body, boundary))
                {
                    var disposition = headers.GetValueOrDefault("content-disposition") ?? "";
                    var p = Parameters(disposition);
                    var name = p.GetValueOrDefault("name") ?? "";
                    if (p.GetValueOrDefault("filename") is { Length: > 0 } fileName) files.Add(new FormFile(name, fileName, data));
                    else Field(name, Encoding.UTF8.GetString(data));
                }
                break;
            default:
                throw new InvalidOperationException($"Incorrect Content-Type: {contentType}");
        }
        return new Form(fields, files);
    }

    /// <summary>The "; key=value" parameters of a header (quoted values may hold ';').</summary>
    static Dictionary<string, string> Parameters(string header)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = header.IndexOf(';');
        while (i >= 0 && i < header.Length)
        {
            var eq = header.IndexOf('=', i + 1);
            if (eq < 0) break;
            var key = header[(i + 1)..eq].Trim();
            string value;
            var j = eq + 1;
            while (j < header.Length && header[j] == ' ') j++;
            if (j < header.Length && header[j] == '"')
            {
                var end = header.IndexOf('"', j + 1);
                if (end < 0) end = header.Length;
                value = header[(j + 1)..end];
                i = header.IndexOf(';', Math.Min(end + 1, header.Length));
            }
            else
            {
                var end = header.IndexOf(';', j);
                value = header[j..(end < 0 ? header.Length : end)].Trim();
                i = end;
            }
            result.TryAdd(key, value);
        }
        return result;
    }

    static IEnumerable<(Dictionary<string, string> headers, byte[] data)> Parts(byte[] body, string boundary)
    {
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var next = Encoding.ASCII.GetBytes("\r\n--" + boundary);
        var span = body.AsSpan();
        var pos = span.IndexOf(delimiter);
        if (pos < 0) throw new InvalidDataException("Unexpected end of Stream, the content may have already been read by another component.");
        pos += delimiter.Length;
        var parts = new List<(Dictionary<string, string>, byte[])>();
        while (pos + 2 <= span.Length && !(span[pos] == '-' && span[pos + 1] == '-'))
        {
            pos = span[pos..].IndexOf("\r\n"u8) is var nl and >= 0 ? pos + nl + 2 : throw new InvalidDataException("Bad multipart section.");
            var end = span[pos..].IndexOf(next);
            if (end < 0) throw new InvalidDataException("Unexpected end of multipart body.");
            var part = span.Slice(pos, end);
            var split = part.IndexOf("\r\n\r\n"u8);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var head = split < 0 ? part : part[..split];
            foreach (var line in Encoding.UTF8.GetString(head).Split("\r\n"))
                if (line.IndexOf(':') is var c and > 0) headers[line[..c].Trim()] = line[(c + 1)..].Trim();
            parts.Add((headers, split < 0 ? [] : part[(split + 4)..].ToArray()));
            pos += end + next.Length;
        }
        return parts;
    }
}

/// <summary>A query string's or urlencoded form's pairs: '+' is a space, then %-escapes.</summary>
static class Query
{
    public static IEnumerable<(string key, string value)> Parse(string query)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
            yield return eq < 0 ? (Decode(pair), "") : (Decode(pair[..eq]), Decode(pair[(eq + 1)..]));
        }
    }
}
