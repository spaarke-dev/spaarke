using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The NotifyOutcomes area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 407a fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the executor whose registry resolves the handlers, the notification
// outbox it writes and the contact resolution it reads through.
public static partial class RulesModule
{
    static partial void AddNotifyOutcomes(IServiceCollection services)
    {
        // The Notify handler: an IOutcomeHandler the executor's closed registry (task 402) resolves. Scoped, as the other handlers are: it takes
        // the scoped ContactUserRepresentation (ExternalAccessModule, unconditional); OutboxService, SignalRDeliveryService (its Null Object when
        // SignalR is off, ADR-032) and ISystemUserIdentityResolver are unconditional singletons. NotifyRecipients is static (no registration).
        // No EmailDraft handler yet: task 407b. Until it lands the executor holds EmailDraft intents (HeldNoHandler) and writes nothing.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutcomeHandler, NotifyHandler>());
    }
}
