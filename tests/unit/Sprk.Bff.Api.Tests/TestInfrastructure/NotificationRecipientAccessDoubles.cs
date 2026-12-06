using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Services.Ai.Nodes;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// #1548: doubles of <see cref="NotificationRecipientAccess"/> for tests of the notification write paths that are about something
/// else (field sets, priorities, idempotency). The check itself is pinned by <c>NotificationRecipientAccessTests</c>.
/// </summary>
internal static class NotificationRecipientAccessDoubles
{
    /// <summary>A check that lets every (record, recipient) through, without reading anything.</summary>
    public static Mock<NotificationRecipientAccess> Allowing(bool allow = true)
    {
        var access = new Mock<NotificationRecipientAccess>(MockBehavior.Loose,
            null!, null!, null!, null!, null!, null!, null!, null!, null!);
        access.Setup(a => a.MayNameRecordAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(allow);
        return access;
    }

    /// <summary>A scope factory whose scopes resolve <paramref name="access"/> (as the singleton executor and seam resolve it).</summary>
    public static IServiceScopeFactory ScopeFactoryWith(NotificationRecipientAccess access)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => access);
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }
}
