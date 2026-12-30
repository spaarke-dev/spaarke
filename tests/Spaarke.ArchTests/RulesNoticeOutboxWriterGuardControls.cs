using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;

// Compiled control fixtures for Spaarke.ArchTests.RulesNoticeOutboxWriterGuardTests (task 411d). Never run; only their IL is read. They sit
// in the rules engine's namespace to stand in for a rules-engine type (the guard scans the BFF assembly only, so this namespace in the test
// assembly grants nothing).
namespace Sprk.Bff.Api.Services.Rules.ArchControls;

/// <summary>MUST FIRE: a second builder of a rules notice envelope.</summary>
internal static class RulesNoticeControlBuildsEnvelope
{
    internal static RulesNoticeEnvelope Run() => new()
    {
        Kind = NotificationKind.RulesNotice,
        RegardingRecordId = Guid.Empty.ToString("D"),
        RegardingRecordType = "sprk_event",
        RuleKey = "RULE",
        OutcomeKind = RulesNoticeEnvelope.TaskMissedOutcomeKind,
    };
}

/// <summary>MUST FIRE: a rules-engine type writing an outbox row itself.</summary>
internal static class RulesNoticeControlWritesOutbox
{
    internal static Task<Guid> Run(OutboxService outbox, RulesNoticeEnvelope envelope) =>
        outbox.WriteAsync(Guid.NewGuid(), NotificationKind.RulesNotice, envelope, cancellationToken: CancellationToken.None);
}

/// <summary>MUST FIRE: a rules-engine type naming the outbox table (a write around the outbox service).</summary>
internal static class RulesNoticeControlNamesTable
{
    internal static string Run() => string.Concat("sprk_notificationoutbox", string.Empty);
}

/// <summary>MUST NOT FIRE: reading the outbox, testing a duplicate, naming the types and the constants.</summary>
internal static class RulesNoticeControlReadsOnly
{
    internal static async Task<string> Run(OutboxService outbox, Exception ex)
    {
        var found = await outbox.ExistsAsync(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
        return found || OutboxService.IsDuplicateRow(ex)
            ? nameof(RulesNoticeEnvelope) + nameof(OutboxService.WriteAsync)
            : RulesNoticeEnvelope.NotifyOutcomeKind;
    }
}
