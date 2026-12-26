using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;

/// <summary>
/// The two services the internal-caller classification asks (<c>RulesEndpoints.ClassifyInternalCallerAsync</c> over
/// <see cref="CallerExternality"/>), answering for one kind of caller. The classification itself is the real one.
/// </summary>
/// <remarks>Global namespace, like <c>MappingSourceCallerReadDouble</c>.</remarks>
public static class CallerVerdictServices
{
    public const string Internal = "internal";
    public const string FlaggedExternal = "flagged-external";
    public const string NoSystemUser = "no-systemuser";
    public const string LookupFailed = "lookup-failed";
    public const string FlagUnreadable = "flag-unreadable";

    /// <summary>The host registers neither service, so nobody can be told to be internal.</summary>
    public const string NotRegistered = "not-registered";

    /// <summary>Every caller who is not known to be an internal user.</summary>
    public static TheoryData NotInternal => new([FlaggedExternal, NoSystemUser, LookupFailed, FlagUnreadable, NotRegistered]);

    /// <summary>A theory's callers, each a row of its own.</summary>
    public sealed class TheoryData(IEnumerable<string> callers) : Xunit.TheoryData<string>(callers);

    public static IServiceCollection AddCallerVerdict(this IServiceCollection services, string caller, Guid? systemUserId = null)
    {
        if (caller == NotRegistered)
            return services;

        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ReturnsAsync(caller switch
        {
            NoSystemUser => CallerSystemUserResolution.Unresolved("no-systemuser-row"),
            LookupFailed => CallerSystemUserResolution.Unresolved(CallerExternality.LookupFailedReason),
            _ => CallerSystemUserResolution.Resolved((systemUserId ?? Guid.NewGuid()).ToString("D")),
        });
        var identities = new Mock<ISystemUserIdentityResolver>();
        var flag = identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()));
        if (caller == FlagUnreadable)
            flag.ThrowsAsync(new HttpRequestException("the flag could not be read"));
        else
            flag.ReturnsAsync(caller != Internal);
        return services.AddSingleton(resolver.Object).AddSingleton(identities.Object);
    }
}
