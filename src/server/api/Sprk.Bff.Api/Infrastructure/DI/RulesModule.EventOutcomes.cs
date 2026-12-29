using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The EventOutcomes area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 403 fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the executor whose registry resolves the handlers.
public static partial class RulesModule
{
    static partial void AddEventOutcomes(IServiceCollection services)
    {
        // The CreateTask handler: an IOutcomeHandler the executor's closed registry (task 402) resolves. EngineEventWriter, the engine
        // creator and the manual-value guard are registered by the Executor area (task 402), so this area adds none of them again.
        // No CloseTask handler is registered: the close waits on owner question Q-404-1 (issue #3933 gave the status triple its one owner,
        // EventStateColumns); until then the executor holds CloseTask intents (HeldNoHandler) and writes nothing.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutcomeHandler, CreateTaskHandler>());

        // Completion Actions (keyed claim + rules.evaluate) and the undo decision (it reads the completion's run through the Evaluation
        // area's RunRecorder). Callers: the closure routes (task 409) and the IP raise
        // path (task 405).
        services.TryAddScoped<CompletionActionEnqueuer>();

        // Task 405an: what hangs on an Action, and the marks for the transaction that deletes it. Its one caller is the delete route (the access project's).
        services.TryAddScoped<Services.Rules.Execution.Deletion.ActionDeletion>();
        services.TryAddScoped<UndoService>();

        // Task 405d: a notice on a right, made from code. Its callers are pinned (RightNoticeGuardTests).
        services.TryAddScoped<RightNotice>();
    }
}
