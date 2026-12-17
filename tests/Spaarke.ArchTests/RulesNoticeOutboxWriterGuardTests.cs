using System.Reflection;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411d (uac-r2 ruling, path b; ADR-047: one notification path): nothing but THE rules notice delivery
/// (<see cref="RulesNoticeDelivery"/>) writes a <c>sprk_notificationoutbox</c> row for the rules engine. Three IL scans over the BFF:
/// <list type="number">
/// <item>only <see cref="RulesNoticeDelivery"/> builds a <see cref="RulesNoticeEnvelope"/> (its constructor or any init accessor), anywhere;</item>
/// <item>inside the rules engine's namespace (<c>Sprk.Bff.Api.Services.Rules</c>), only <see cref="RulesNoticeDelivery"/> calls any
/// <see cref="OutboxService"/> write (<c>WriteAsync</c>; the read-only <c>ExistsAsync</c>, <c>GetPendingAsync</c> and the static
/// <c>IsDuplicateRow</c> are not writes);</item>
/// <item>no rules-engine type loads the outbox table's name (<c>sprk_notificationoutbox</c>), so none writes the table around the outbox
/// service.</item>
/// </list>
/// Each scan has must-fire and must-not-fire controls (compiled fixtures at the bottom of this file).
/// </summary>
public sealed class RulesNoticeOutboxWriterGuardTests
{
    private const string RulesNamespace = "Sprk.Bff.Api.Services.Rules";
    private const string OutboxTable = "sprk_notificationoutbox";

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    /// <summary>The ONLY writer. Reviewed; adding a type here needs the uac-r2 ruling that it is not a second notification path.</summary>
    private static readonly Type[] AllowedWriters = [typeof(RulesNoticeDelivery)];

    [Fact(DisplayName = "411d guard: only the rules notice delivery builds a RulesNoticeEnvelope, anywhere in the BFF")]
    public void OnlyTheDelivery_BuildsTheEnvelope()
    {
        var builders = EnvelopeBuilders(BffTypes.Value);

        Assert.True(builders.All(AllowedWriters.Contains),
            "A rules notice is built only by RulesNoticeDelivery, the one per-recipient path with the access gates (task 411d, ADR-047). Found:\n"
            + string.Join("\n", builders.Where(b => !AllowedWriters.Contains(b)).Select(b => b.FullName)));
        Assert.Contains(typeof(RulesNoticeDelivery), builders);
    }

    [Fact(DisplayName = "411d guard: inside the rules engine, only the rules notice delivery calls an outbox write")]
    public void OnlyTheDelivery_WritesTheOutbox_InTheRulesEngine()
    {
        var writers = OutboxWriters(BffTypes.Value);

        Assert.True(writers.All(AllowedWriters.Contains),
            "Inside the rules engine only RulesNoticeDelivery writes sprk_notificationoutbox rows (task 411d, ADR-047). Found:\n"
            + string.Join("\n", writers.Where(w => !AllowedWriters.Contains(w)).Select(w => w.FullName)));
        Assert.Contains(typeof(RulesNoticeDelivery), writers);
    }

    [Fact(DisplayName = "411d guard: no rules-engine type names the outbox table")]
    public void NoRulesType_NamesTheOutboxTable()
    {
        var found = TableNamers(BffTypes.Value);

        Assert.True(found.Length == 0,
            "A rules-engine type loads 'sprk_notificationoutbox': a write around the outbox service is a second notification path. Found:\n"
            + string.Join("\n", found.Select(t => t.FullName)));
    }

    [Fact(DisplayName = "411d guard controls: a second builder, a second outbox writer and a table name fire; reading the outbox and naming the type do not")]
    public void Controls_MustFireAndMustNotFire()
    {
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlBuildsEnvelope),
            EnvelopeBuilders(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlBuildsEnvelope))));
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlWritesOutbox),
            OutboxWriters(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlWritesOutbox))));
        Assert.Contains(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlNamesTable),
            TableNamers(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlNamesTable))));

        var quiet = IlCallScan.WithNested(typeof(Sprk.Bff.Api.Services.Rules.ArchControls.RulesNoticeControlReadsOnly)).ToArray();
        Assert.Empty(EnvelopeBuilders(quiet));
        Assert.Empty(OutboxWriters(quiet));
        Assert.Empty(TableNamers(quiet));

        // Outside the rules engine an outbox write is not this guard's (communication notices, suggestions): it must not fire there.
        Assert.Empty(OutboxWriters(IlCallScan.WithNested(typeof(RulesNoticeControlOutsideTheRules))));
    }

    private static Type[] EnvelopeBuilders(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(RulesNoticeEnvelope)
                        && (r.Target is ConstructorInfo || r.Target.Name.StartsWith("set_", StringComparison.Ordinal))
                        && IlCallScan.Outermost(r.Caller) != typeof(RulesNoticeEnvelope))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();

    private static Type[] OutboxWriters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(OutboxService) && r.Target.Name == nameof(OutboxService.WriteAsync))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(InTheRules)
            .Distinct()
            .ToArray();

    private static Type[] TableNamers(IEnumerable<Type> types) =>
        IlCallScan.StringLoads(types)
            .Where(s => string.Equals(s.Value, OutboxTable, StringComparison.OrdinalIgnoreCase))
            .Select(s => IlCallScan.Outermost(s.Caller))
            .Where(InTheRules)
            .Distinct()
            .ToArray();

    private static bool InTheRules(Type type) =>
        type.Namespace is { } ns && (ns == RulesNamespace || ns.StartsWith(RulesNamespace + ".", StringComparison.Ordinal));
}

/// <summary>MUST NOT FIRE (outside the rules engine's namespace): an outbox write is another producer's, not this guard's.</summary>
internal static class RulesNoticeControlOutsideTheRules
{
    internal static Task<Guid> Run(OutboxService outbox, SuggestionEnvelope envelope) =>
        outbox.WriteAsync(Guid.NewGuid(), NotificationKind.Suggestion, envelope, cancellationToken: CancellationToken.None);
}
