using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.Models;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>
/// #4817: the root types (project, matter, work assignment) a <c>/api/v1/external</c> route reads. The caller-principal filter
/// composes only those. An endpoint without this metadata composes all three, and so does a request whose need cannot be told.
/// </summary>
/// <remarks>
/// Read the handler and everything it calls before declaring a route. No write route is declared (rule 7).
/// <c>ExternalRootTypesDeclarationTests</c> pins the reviewed list; a read outside a declaration fails the request
/// (<see cref="RootTypeNotComposedException"/>).
/// </remarks>
internal sealed class RootTypesReadMetadata
{
    private readonly RootTypesNeeded? _fixed;
    private readonly Func<EndpointFilterInvocationContext, RootTypesNeeded?>? _resolve;

    private RootTypesReadMetadata(
        RootTypesNeeded? types, Func<EndpointFilterInvocationContext, RootTypesNeeded?>? resolve, string description)
    {
        _fixed = types;
        _resolve = resolve;
        Description = description;
    }

    /// <summary>What was declared, for the reviewed list.</summary>
    public string Description { get; }

    public static RootTypesReadMetadata ForRoute(RootTypesNeeded types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return new(types, null, types.Fixed switch
        {
            null => "by caller",
            { Count: 0 } => "none",
            var stated => string.Join(", ", stated.Order()),
        });
    }

    /// <summary>The need depends on the request; <paramref name="resolve"/> answers null when it cannot tell (all three).</summary>
    public static RootTypesReadMetadata ForRequest(
        Func<EndpointFilterInvocationContext, RootTypesNeeded?> resolve, string description) =>
        new(null, resolve ?? throw new ArgumentNullException(nameof(resolve)), description);

    /// <summary>The root types this request needs composed.</summary>
    public RootTypesNeeded For(EndpointFilterInvocationContext context) =>
        _fixed ?? _resolve?.Invoke(context) ?? RootTypesNeeded.All;

    /// <summary>
    /// #4817 rule 4: the stated root types of the module that owns <paramref name="entity"/>, from the same lookup the handler
    /// makes (<see cref="ExternalModuleRegistry.FindByEntity"/>). No entity, or no module: null.
    /// </summary>
    internal static RootTypesNeeded? OfModule(EndpointFilterInvocationContext context, string? entity) =>
        !string.IsNullOrWhiteSpace(entity)
        && context.HttpContext.RequestServices.GetService<ExternalModuleRegistry>()?.FindByEntity(entity) is { } module
            ? RootTypesNeeded.Of(module.RootTypesRead)
            : null;
}

/// <summary>Declares the root types a route reads (#4817). On a single route only, never a group.</summary>
internal static class RootTypesReadEndpointExtensions
{
    /// <summary>The route reads the caller's access to exactly these root types.</summary>
    public static RouteHandlerBuilder ReadsRootTypes(this RouteHandlerBuilder builder, params ExternalGrantRootType[] types) =>
        builder.WithMetadata(RootTypesReadMetadata.ForRoute(RootTypesNeeded.Of(ExternalRootTypes.Of(types))));

    /// <summary>The route reads no record scope.</summary>
    public static RouteHandlerBuilder ReadsNoRootTypes(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(RootTypesReadMetadata.ForRoute(RootTypesNeeded.None));

    /// <summary>The route reads what the record-tab entitlement needs of this caller (<see cref="RootTypesNeeded.ByCaller"/>).</summary>
    public static RouteHandlerBuilder ReadsRootTypesByCaller(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(RootTypesReadMetadata.ForRoute(RootTypesNeeded.ByCaller));

    /// <summary>The route reads what the module of the bound <see cref="FetchRequestDto.EntityName"/> states.</summary>
    public static RouteHandlerBuilder ReadsRootTypesOfFetchedModule(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(RootTypesReadMetadata.ForRequest(
            context => RootTypesReadMetadata.OfModule(
                context, context.Arguments.OfType<FetchRequestDto>().FirstOrDefault()?.EntityName),
            "module of the body's entity"));

    /// <summary>The route reads what the module of the route value <paramref name="routeKey"/> states.</summary>
    public static RouteHandlerBuilder ReadsRootTypesOfRouteModule(this RouteHandlerBuilder builder, string routeKey) =>
        builder.WithMetadata(RootTypesReadMetadata.ForRequest(
            context => RootTypesReadMetadata.OfModule(context, context.HttpContext.Request.RouteValues[routeKey] as string),
            "module of the route's entity"));
}
