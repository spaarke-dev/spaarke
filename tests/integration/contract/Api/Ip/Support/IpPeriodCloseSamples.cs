using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: the kinds of records a person makes about a period, as facts and as Dataverse holds them, for the
/// tests of their writer and of their readers.
/// </summary>
internal static class IpPeriodCloseSamples
{
    internal static readonly Guid Right = Guid.Parse("c105e000-0000-4000-8000-0000000000a1");
    internal static readonly Guid Person = Guid.Parse("c105e000-0000-4000-8000-0000000000b1");
    internal static readonly Guid OtherPerson = Guid.Parse("c105e000-0000-4000-8000-0000000000b2");
    internal const string Reason = "The annuity service paid this fee.";
    internal const string Reference = "RCPT-4471";

    /// <summary>When the row of a closed period was decided.</summary>
    internal static readonly DateTime ClosedAt = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>When a period's row was created.</summary>
    internal static readonly DateTime RowCreatedAt = new(2026, 3, 1, 8, 30, 15, DateTimeKind.Utc);

    internal static Guid RenewalOf(Guid right, int period = 4, Guid? design = null) => IpRenewalRowId.RowIdOf(right, design, period);

    internal static IpPeriodCloseFacts Close(
        Guid? person = null, string reason = Reason, string outcome = IpRenewalDecisionKey.OutcomePaidOtherChannel, DateTime? prior = null, Guid? right = null,
        int period = 4, Guid? design = null, DateTime? toWrite = null, DateTime? rowCreated = null) =>
        new(RenewalOf(right ?? Right, period, design), right ?? Right, design, period, rowCreated ?? RowCreatedAt, "NONE",
            prior is null ? "NONE" : IpRenewalDecisionKey.Pay, prior, new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1), outcome,
            person ?? Person, IpPeriodCloseRecords.HashOf(reason))
        { DecidedOnToWrite = toWrite };

    internal static IpMistakeStatementFacts Mistake(
        Guid? right = null, int period = 4, Guid? design = null, string outcome = IpRenewalDecisionKey.OutcomePaidOtherChannel, DateTime? decidedOn = null,
        DateTime? rowCreated = null) =>
        new(RenewalOf(right ?? Right, period, design), right ?? Right, design, period, rowCreated ?? RowCreatedAt, outcome, decidedOn ?? ClosedAt);

    /// <summary>The true outcome that answers <paramref name="statement"/>; paid unless <paramref name="outcome"/> says otherwise.</summary>
    internal static IpTrueOutcomeFacts TrueOutcome(
        IpMistakeStatementFacts? statement = null, Guid? person = null, string reason = Reason, string outcome = IpRenewalDecisionKey.OutcomePaid,
        DateOnly? paidOn = null, string reference = Reference, DateTime? toWrite = null)
    {
        var of = statement ?? Mistake();
        var paid = outcome == IpRenewalDecisionKey.OutcomePaid;
        return new(of.RenewalId, of.RightId, of.DesignItemId, of.PeriodNumber, of.RecordId, outcome, paid ? paidOn ?? new DateOnly(2026, 5, 1) : null,
            paid ? IpPeriodCloseRecords.HashOf(reference) : null, person ?? Person, IpPeriodCloseRecords.HashOf(reason))
        { DecidedOnToWrite = toWrite };
    }

    /// <summary>A person's change of the decision; from undecided when <paramref name="from"/> is null, else from a person's earlier decision.</summary>
    internal static IpDecisionChangeFacts Change(
        string to = IpRenewalDecisionKey.Hold, string? from = null, Guid? person = null, string? reason = Reason, DateTime? prior = null, Guid? right = null,
        int period = 4, string rowVersion = "7001", DateTime? toWrite = null) =>
        new(RenewalOf(right ?? Right, period), right ?? Right, null, period, RowCreatedAt, rowVersion,
            from == IpRenewalDecisionKey.Abandon ? IpRenewalDecisionKey.OutcomeAbandoned : "NONE", from ?? "NONE", prior,
            from is null ? null : IpRenewalDecisionKey.ActorPerson, from is null ? null : OtherPerson.ToString("D"), new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1), to,
            person ?? Person, reason is null ? null : IpPeriodCloseRecords.HashOf(reason))
        { DecidedOnToWrite = toWrite };

    /// <summary>A trusted record of <paramref name="facts"/>.</summary>
    internal static Entity Record(IpPeriodRecordFacts facts, Guid? person = null, string createdOn = "2026-12-21", Guid? writer = null)
    {
        var by = new EntityReference("systemuser", writer ?? IpReinstatementSamples.Writer);
        return new Entity("sprk_decisionrecord", facts.RecordId)
        {
            ["sprk_actioncode"] = facts.ActionCode,
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", facts.RightId),
            ["sprk_confirmedby"] = new EntityReference("systemuser", person ?? facts.Person ?? Person),
            ["sprk_factsnapshot"] = SnapshotOf(facts),
            ["createdon"] = InMemoryEntityWorld.Day(createdOn),
            ["createdby"] = by,
            ["modifiedby"] = by,
        };
    }

    internal static string SnapshotOf(IpPeriodRecordFacts facts) => JsonSerializer.Serialize(new { facts = facts.ToFactValues() });

    /// <summary>The reader of statements in force over <paramref name="entities"/>.</summary>
    internal static IpClosedByMistakeReader MistakeReader(IGenericEntityService entities, IpReinstatementReader? reinstatements = null) =>
        new(entities, reinstatements ?? IpReinstatementSamples.Reader(entities), NullLogger<IpClosedByMistakeReader>.Instance);

    /// <summary>The reader over a Dataverse that holds no Decision Record, for a test that is not about a period closed by hand.</summary>
    internal static IpClosedByMistakeReader NoStatements() => new(Mock.Of<IGenericEntityService>(MockBehavior.Strict), IpReinstatementSamples.NoneReader(),
        NullLogger<IpClosedByMistakeReader>.Instance);

    /// <summary>What W5 is given to have a changed decision recorded, for a test in which nobody changes one.</summary>
    internal static Task<DecisionRecordWriteResult> NoDecisionChange(IpDecisionChangeFacts facts, string? reason, ApplicationRecordIdentities identities, CancellationToken ct) =>
        throw new InvalidOperationException("No decision is changed here.");

    /// <summary>The identities of a server whose Ontology writer is <paramref name="writer"/>, and which knows no BFF user.</summary>
    internal static ApplicationRecordIdentities Identities(Guid? writer = null) =>
        new(Mock.Of<IGenericEntityService>(MockBehavior.Strict), _ => Task.FromResult(writer ?? IpReinstatementSamples.Writer), new HashSet<Guid>());
}
