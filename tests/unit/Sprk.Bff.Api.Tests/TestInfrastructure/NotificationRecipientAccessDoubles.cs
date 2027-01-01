using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// #1548: doubles of <see cref="NotificationRecipientAccess"/> for tests of the notification write paths that are about something
/// else (field sets, idempotency, how a caller reports each answer). The check itself is pinned by
/// <c>NotificationRecipientAccessTests</c>.
/// </summary>
internal static class NotificationRecipientAccessDoubles
{
    /// <summary>A check that answers <paramref name="decision"/> for every (record, recipient), without reading anything.</summary>
    public static Mock<NotificationRecipientAccess> Answering(NotificationRecipientDecision decision)
    {
        var access = new Mock<NotificationRecipientAccess>(MockBehavior.Loose,
            null!, null!, null!, null!, null!, null!, null!, null!);
        access.Setup(a => a.CheckAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(decision);
        access.Setup(a => a.CheckReadAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((decision, "test"));
        return access;
    }

    /// <summary>An identity resolver that answers every systemuser internal (<c>IsExternalAsync</c> false).</summary>
    public static ISystemUserIdentityResolver InternalIdentities()
    {
        var identities = new Mock<ISystemUserIdentityResolver>();
        identities.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        return identities.Object;
    }

    /// <summary>A scope factory whose scopes resolve <paramref name="access"/> (as the singleton seam resolves it).</summary>
    public static IServiceScopeFactory ScopeFactoryWith(NotificationRecipientAccess access)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => access);
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }
}
