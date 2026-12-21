// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace GmpWeb.Static;

/// <summary>A request to /api as the page sends it: Path is the URL's path (still %-escaped), Query its "?..." part.</summary>
public sealed record ApiRequest(string Method, string Path, string Query, string? ContentType, byte[] Body);

/// <summary>The answer. FileName: a download's name (the server's Content-Disposition attachment); a 302's address is the body.</summary>
public sealed record ApiResponse(int Status, string ContentType, byte[] Body, string? FileName);

/// <summary>GmpWeb's /api handlers without ASP.NET: ApiMap.MapAll maps them into the stand-in route group, and requests
/// are matched and bound the way minimal APIs did on the server. A parameter named in the route comes from the route; an
/// IFormFile, IFormFileCollection or [FromForm] from the form; HttpRequest / HttpResponse are the request's; other simple
/// types from the query; one complex type from the JSON body. A Task is awaited, an IResult written, anything else is
/// JSON. No such path is 404, the wrong method 405, an unbindable request 400 (415 for the wrong body type).</summary>
public static class ApiRouter
{
    static Route[] _routes = [];

    /// <summary>Maps the handlers for this state; again for a new state.</summary>
    public static void Map(AppState st)
    {
        var api = new RouteGroupBuilder("/api");
        ApiMap.MapAll(api, st);
        var filters = api.Filters.ToArray();
        _routes = api.Endpoints.Select(e => Route.Of(e.Method, api.Prefix + e.Pattern, e.Handler, filters)).ToArray();
    }

    /// <summary>The handler runs on the thread pool, as on the server (never on the caller's synchronization context).</summary>
    public static Task<ApiResponse> DispatchAsync(ApiRequest r) => Task.Run(() => Dispatch(r));

    static async Task<ApiResponse> Dispatch(ApiRequest r)
    {
        var segments = r.Path.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        Route? best = null, other = null;
        Dictionary<string, string>? values = null;
        foreach (var route in _routes)
        {
            if (route.Match(segments) is not { } v) continue;
            if (!string.Equals(route.Method, r.Method, StringComparison.OrdinalIgnoreCase)) { other ??= route; continue; }
            if (best == null || route.Rank > best.Rank) (best, values) = (route, v);
        }
        if (best == null) return Empty(other == null ? StatusCodes.Status404NotFound : StatusCodes.Status405MethodNotAllowed);

        var ctx = new HttpContext(new HttpRequest(r.Method, r.Path, r.ContentType, r.Body));
        try
        {
            var query = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in Microsoft.AspNetCore.Http.Query.Parse(r.Query))
            {
                if (!query.TryGetValue(k, out var l)) query[k] = l = [];
                l.Add(v);
            }
            var call = new Call(ctx, values!, query);
            object?[] args;
            try { args = await best.Bind(call); }
            catch (BindException e) { return Empty(e.Status); }
            var result = await best.Invoke(new EndpointFilterInvocationContext(ctx, args));
            switch (result)
            {
                case IResult ir: await ir.ExecuteAsync(ctx); break;
                case string s: await Results.Text(s).ExecuteAsync(ctx); break;
                case null when best.ReturnsResult: throw new InvalidOperationException("The IResult returned by the Delegate must not be null.");
                default: await Results.Json(result).ExecuteAsync(ctx); break;
            }
            await ctx.Response.StartAsync();
            return new ApiResponse(ctx.Response.StatusCode, ctx.Response.ContentType ?? "", ctx.Response.Body, ctx.Response.FileName);
        }
        catch (GmpWeb.SessionStore.FullException e)   // The open-loads cap, with its reason (the server answers 429)
        {
            var refused = new HttpContext(new HttpRequest(r.Method, r.Path, r.ContentType, r.Body));
            await Results.BadRequest(new { error = e.Message }).ExecuteAsync(refused);
            await refused.Response.StartAsync();
            return new ApiResponse(refused.Response.StatusCode, refused.Response.ContentType ?? "", refused.Response.Body, null);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"{r.Method} {r.Path}: {e}");
            return Empty(StatusCodes.Status500InternalServerError);
        }
    }

    static ApiResponse Empty(int status) => new(status, "", [], null);

    sealed class BindException(int status) : Exception
    {
        public int Status { get; } = status;
    }

    sealed record Call(HttpContext Ctx, Dictionary<string, string> Route, Dictionary<string, List<string>> Query);

    sealed class Route
    {
        public required string Method { get; init; }
        /// <summary>Literal text, or a parameter's name with its constraint ("" / "int" / "long").</summary>
        public required (string Text, bool IsParam, string Constraint)[] Segments { get; init; }
        public required Func<Call, Task<object?>>[] Binders { get; init; }
        public required Func<EndpointFilterInvocationContext, ValueTask<object?>> Invoke { get; init; }
        public required bool ReturnsResult { get; init; }
        /// <summary>ASP.NET's precedence: a literal segment over a constrained parameter over a plain one.</summary>
        public required long Rank { get; init; }

        public Dictionary<string, string>? Match(string[] path)
        {
            if (path.Length != Segments.Length) return null;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < path.Length; i++)
            {
                var (text, isParam, constraint) = Segments[i];
                if (!isParam) { if (!string.Equals(text, path[i], StringComparison.OrdinalIgnoreCase)) return null; continue; }
                if (path[i].Length == 0) return null;
                var ok = constraint switch
                {
                    "int" => int.TryParse(path[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
                    "long" => long.TryParse(path[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
                    "" => true,
                    _ => throw new NotSupportedException($"Route constraint {constraint}"),
                };
                if (!ok) return null;
                values[text] = path[i];
            }
            return values;
        }

        public async Task<object?[]> Bind(Call call)
        {
            var args = new object?[Binders.Length];
            for (var i = 0; i < args.Length; i++) args[i] = await Binders[i](call);
            return args;
        }

        public static Route Of(string method, string pattern, Delegate handler, Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>>[] filters)
        {
            var segments = pattern.Trim('/').Split('/').Select(s =>
            {
                if (!s.StartsWith('{')) return (s, false, "");
                var inner = s[1..^1];
                var colon = inner.IndexOf(':');
                return colon < 0 ? (inner, true, "") : (inner[..colon], true, inner[(colon + 1)..]);
            }).ToArray();
            var names = segments.Where(s => s.Item2).Select(s => s.Item1).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var m = handler.Method;
            var ps = m.GetParameters();
            if (ps.Count(p => Source(p, names) == From.Body) > 1) throw new NotSupportedException($"{pattern}: two body parameters");
            var binders = ps.Select(p => Binder(p, names, pattern)).ToArray();

            // the handler, its Task awaited, inside the group's filters (the first added outermost)
            var target = handler.Target;
            EndpointFilterDelegate inner = async c =>
            {
                object? value;
                try { value = m.Invoke(target, c.Arguments); }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException);
                    throw;
                }
                return await Awaited(value);
            };
            foreach (var f in filters.Reverse())
            {
                var next = inner;
                inner = c => f(c, next);
            }
            var rank = segments.Aggregate(0L, (r, s) => r * 3 + (!s.Item2 ? 2 : s.Item3.Length > 0 ? 1 : 0));
            var returns = Unwrapped(m.ReturnType);
            return new Route
            {
                Method = method, Segments = segments, Binders = binders, Invoke = c => inner(c), Rank = rank,
                ReturnsResult = typeof(IResult).IsAssignableFrom(returns),
            };
        }

        static Type Unwrapped(Type t) =>
            t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>) ? t.GetGenericArguments()[0] : t;

        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Task<>))]
        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Task<T>.Result, kept by the DynamicDependency")]
        static async Task<object?> Awaited(object? value)
        {
            switch (value)
            {
                case Task t:
                    await t;
                    var type = t.GetType();
                    // Task<T>'s Result (a plain Task's runtime type may be Task<VoidTaskResult>: no value)
                    return type.IsGenericType && type.GetProperty("Result") is { } p && p.PropertyType.Name != "VoidTaskResult" ? p.GetValue(t) : null;
                default:
                    return value;
            }
        }
    }

    enum From { Route, Form, Request, Response, Query, Body }

    static readonly NullabilityInfoContext Nullability = new();

    static From Source(ParameterInfo p, HashSet<string> routeNames)
    {
        var t = p.ParameterType;
        if (routeNames.Contains(p.Name!)) return From.Route;
        if (t == typeof(IFormFile) || t == typeof(IFormFileCollection) || p.GetCustomAttribute<FromFormAttribute>() != null) return From.Form;
        if (t == typeof(HttpRequest)) return From.Request;
        if (t == typeof(HttpResponse)) return From.Response;
        if (Parsers.ContainsKey(Nullable.GetUnderlyingType(t) ?? t)) return From.Query;
        return From.Body;
    }

    /// <summary>Not required: a default value, a Nullable or a nullable reference (string?).</summary>
    static bool Optional(ParameterInfo p) =>
        p.HasDefaultValue || Nullable.GetUnderlyingType(p.ParameterType) != null
        || !p.ParameterType.IsValueType && Nullability.Create(p).WriteState == NullabilityState.Nullable;

    static readonly Dictionary<Type, Func<string, (bool ok, object? value)>> Parsers = new()
    {
        [typeof(string)] = s => (true, s),
        [typeof(int)] = s => (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v), v),
        [typeof(long)] = s => (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v), v),
        [typeof(double)] = s => (double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v), v),
        [typeof(bool)] = s => (bool.TryParse(s, out var v), v),
    };

    static Func<Call, Task<object?>> Binder(ParameterInfo p, HashSet<string> routeNames, string pattern)
    {
        var name = p.Name!;
        var type = p.ParameterType;
        var optional = Optional(p);
        var missing = p.HasDefaultValue ? p.DefaultValue : null;
        var parse = Parsers.GetValueOrDefault(Nullable.GetUnderlyingType(type) ?? type);

        // a text value (route, query or form field) as the parameter's type; none or "" for a non-string is missing
        object? Simple(string? text)
        {
            if (text == null || text.Length == 0 && type != typeof(string))
                return optional ? missing : throw new BindException(StatusCodes.Status400BadRequest);
            var (ok, value) = parse!(text);
            return ok ? value : throw new BindException(StatusCodes.Status400BadRequest);
        }

        async Task<IFormCollection> Form(Call c) => c.Ctx.Request.HasFormContentType
            ? await c.Ctx.Request.ReadFormAsync() : throw new BindException(StatusCodes.Status415UnsupportedMediaType);

        switch (Source(p, routeNames))
        {
            case From.Route when parse != null:
                return c => Task.FromResult(Simple(c.Route[name]));
            case From.Form when type == typeof(IFormFile):
                return async c => (await Form(c)).Files.GetFile(name) is { } f ? f
                    : optional ? null : throw new BindException(StatusCodes.Status400BadRequest);
            case From.Form when type == typeof(IFormFileCollection):
                return async c => (await Form(c)).Files;
            case From.Form when parse != null:
                return async c => (await Form(c))[name] is { Length: > 0 } text ? Simple(text) : Simple(null);
            case From.Request:
                return c => Task.FromResult<object?>(c.Ctx.Request);
            case From.Response:
                return c => Task.FromResult<object?>(c.Ctx.Response);
            case From.Query:
                return c => Task.FromResult(Simple(c.Query.TryGetValue(name, out var v) ? string.Join(',', v) : null));
            case From.Body:
                return c =>
                {
                    // as on the server: no body is no value (whatever its type); a body must be JSON
                    var req = c.Ctx.Request;
                    object? value = null;
                    if (req.Body.Length > 0)
                    {
                        var media = (req.ContentType ?? "").Split(';')[0].Trim();
                        if (!media.Equals("application/json", StringComparison.OrdinalIgnoreCase) && !media.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
                            throw new BindException(StatusCodes.Status415UnsupportedMediaType);
                        try { value = JsonSerializer.Deserialize(req.Body, type, Results.JsonOptions); }
                        catch (JsonException) { throw new BindException(StatusCodes.Status400BadRequest); }
                    }
                    return Task.FromResult(value ?? (optional ? missing : throw new BindException(StatusCodes.Status400BadRequest)));
                };
            default:
                throw new NotSupportedException($"{pattern}: can't bind {type.Name} {name}");
        }
    }
}
