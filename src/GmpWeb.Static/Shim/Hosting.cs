// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

// The rest of the ASP.NET Core names GmpWeb's handler files use: the route group they map into, the builder
// DisableAntiforgery is called on, [FromForm], the content-type table, and the server types Guard.cs names.
namespace Microsoft.AspNetCore.Routing
{
    using Microsoft.AspNetCore.Builder;
    using Microsoft.AspNetCore.Http;

    /// <summary>The handlers mapped under one prefix, with the filters that run around every one of them (as an ASP.NET
    /// group's filters do, whenever the endpoint was mapped).</summary>
    public sealed class RouteGroupBuilder
    {
        internal RouteGroupBuilder(string prefix) => Prefix = prefix;
        internal string Prefix { get; }
        internal List<(string Method, string Pattern, Delegate Handler)> Endpoints { get; } = [];
        internal List<Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>>> Filters { get; } = [];

        RouteHandlerBuilder Map(string method, string pattern, Delegate handler)
        {
            Endpoints.Add((method, pattern, handler));
            return new RouteHandlerBuilder();
        }

        public RouteHandlerBuilder MapGet(string pattern, Delegate handler) => Map("GET", pattern, handler);
        public RouteHandlerBuilder MapPost(string pattern, Delegate handler) => Map("POST", pattern, handler);
        public RouteHandlerBuilder MapDelete(string pattern, Delegate handler) => Map("DELETE", pattern, handler);

        public RouteGroupBuilder AddEndpointFilter(Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> filter)
        {
            Filters.Add(filter);
            return this;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    using Microsoft.AspNetCore.Http;

    public sealed class RouteHandlerBuilder
    {
        /// <summary>Nothing to do: the static build has no antiforgery (the page and the handlers share one origin).</summary>
        public RouteHandlerBuilder DisableAntiforgery() => this;
    }

    /// <summary>The server's application, named by Guard.Use (server hosting the static build never runs).</summary>
    public sealed class WebApplication
    {
        WebApplication() { }
        public WebApplication Use(Func<HttpContext, Func<Task>, Task> middleware) =>
            throw new NotSupportedException("The static build has no middleware.");
    }
}

namespace Microsoft.AspNetCore.Http.Features
{
    public interface IFeatureCollection
    {
        TFeature? Get<TFeature>();
    }

    /// <summary>No server features in the browser: every Get is null.</summary>
    sealed class FeatureCollection : IFeatureCollection
    {
        public TFeature? Get<TFeature>() => default;
    }

    public interface IHttpMaxRequestBodySizeFeature
    {
        bool IsReadOnly { get; }
        long? MaxRequestBodySize { get; set; }
    }
}

namespace Microsoft.AspNetCore.Mvc
{
    /// <summary>The parameter comes from the form's field of its name.</summary>
    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
    public sealed class FromFormAttribute : Attribute;
}

namespace Microsoft.AspNetCore.StaticFiles
{
    using System.Diagnostics.CodeAnalysis;

    /// <summary>ASP.NET's extension table, the entries a caliber datasheet (the one use) can have.</summary>
    public sealed class FileExtensionContentTypeProvider
    {
        static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = "application/pdf", [".htm"] = "text/html", [".html"] = "text/html", [".txt"] = "text/plain",
            [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
            [".svg"] = "image/svg+xml", [".xml"] = "text/xml", [".json"] = "application/json", [".zip"] = "application/x-zip-compressed",
        };

        public bool TryGetContentType(string subpath, [MaybeNullWhen(false)] out string contentType) =>
            Types.TryGetValue(Path.GetExtension(subpath), out contentType);
    }
}
