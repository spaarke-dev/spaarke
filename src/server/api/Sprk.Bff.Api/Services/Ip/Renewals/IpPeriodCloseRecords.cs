using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What a Decision Record says that a person did with one renewal period: closing it by hand, or changing its decision.</summary>
internal enum IpPeriodRecordKind
{
    /// <summary>A person closed the period.</summary>
    Close,

    /// <summary>A person stated that the period was closed by mistake.</summary>
    Mistake,

    /// <summary>A person recorded the true outcome of a period stated as closed by mistake.</summary>
    TrueOutcome,

    /// <summary>A person changed the decision on the period.</summary>
    DecisionChange,
}

/// <summary>
/// The facts of one such record, as it keeps them in <c>sprk_factsnapshot</c>: written by <see cref="ToFactValues"/> and read by <see cref="Parse"/>, side by
/// side so the two agree. Codes, ids, dates, numbers and hashes only (ADR-015): a reason and a reference stand in the record's own columns, never here.
/// </summary>
/// <param name="RenewalId">The renewal row. It is the computed id of the right, the design item and the period, so it proves those three.</param>
/// <param name="RightId">The renewal's right.</param>
/// <param name="DesignItemId">The renewal's design item; null for a right that renews as a whole.</param>
/// <param name="PeriodNumber">The renewal's period.</param>
internal abstract record IpPeriodRecordFacts(Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber)
{
    // One fact of each kind is in no other decision's snapshot: it tells what a record is, also when its action code was changed (KindOf).
    private const string CloseFact = "periodCloseOutcome";
    private const string MistakeFact = "mistakenOutcome";
    private const string TrueOutcomeFact = "mistakeStatementId";
    private const string DecisionChangeFact = "changedDecision";

    /// <summary>The facts that tell a statement "closed by mistake" and a true outcome.</summary>
    internal static readonly IReadOnlyList<string> TellingFactsOfMistakes = [MistakeFact, TrueOutcomeFact];

    // Only in a close of a period with a payment under way.
    private protected const string PriorPaymentStepFact = "priorPaymentStep";

    // Who made the earlier decision. In a change of the decision always; in a close only when the row held a decision.
    private protected const string PriorActorFact = "priorActor";
    private protected const string PriorDecidedByFact = "priorDecidedBy";

    private const string DecidedOnToWriteFact = "decidedOnToWrite";
    private const string RowCreatedOnFact = "rowCreatedOn";

    // Two facts of a true outcome that an administrator recorded for a statement whose own record is not trusted; no other record has them.
    private protected const string StatementNotTrustedFact = "statementNotTrusted";
    private protected const string StatementNotTrustedCodeFact = "statementNotTrustedCode";

    /// <summary>What the record is.</summary>
    internal abstract IpPeriodRecordKind Kind { get; }

    /// <summary>The action code the record carries.</summary>
    internal abstract string ActionCode { get; }

    /// <summary>The record's key (<see cref="IpRenewalDecisionKey"/>), from these facts.</summary>
    internal abstract Guid KeyId { get; }

    /// <summary>The record's primary id, from these facts.</summary>
    internal Guid RecordId => DecisionRecordWriter.DecisionRecordIdOf(KeyId);

    /// <summary>The person the facts name; null for a statement, which the column <c>sprk_confirmedby</c> alone names.</summary>
    internal abstract Guid? Person { get; }

    /// <summary>
    /// The decided-on the row gets with this record: UTC, to the whole second. Null for a statement, which writes no row, and until the Decision Record writer
    /// has set it. It is not in the key: a repeat finds the first record, and its value stands.
    /// </summary>
    internal DateTime? DecidedOnToWrite { get; init; }

    /// <summary>Whether the facts are there and fit together; <see cref="DecidedOnToWrite"/> aside, except where it contradicts them.</summary>
    internal virtual bool IsComplete() =>
        RightId != Guid.Empty && PeriodNumber is >= 1 and <= IpRenewalRowId.MaxPeriod && DesignItemId != Guid.Empty
        && RenewalId == IpRenewalRowId.RowIdOf(RightId, DesignItemId, PeriodNumber)
        && (DecidedOnToWrite is not { } on || on == IpRenewalDecisionKey.ToStoredSecond(on));

    /// <summary>Whether a new record of these facts has to write a later decided-on than <paramref name="earlier"/> states: of the same renewal's closes
    /// and changes of its decision, and of the answers to the same statement.</summary>
    internal abstract bool ComesAfter(IpPeriodRecordFacts earlier);

    /// <summary>This kind's own facts, in the order they are written.</summary>
    private protected abstract IEnumerable<KeyValuePair<string, object?>> OwnFactValues();

    internal IReadOnlyDictionary<string, object?> ToFactValues()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["renewalId"] = Text(RenewalId),
            ["rightId"] = Text(RightId),
            ["designItemId"] = DesignItemId is { } item ? Text(item) : null,
            ["periodNumber"] = PeriodNumber,
        };
        foreach (var (name, value) in OwnFactValues())
            values[name] = value;
        if (Kind != IpPeriodRecordKind.Mistake)
            values[DecidedOnToWriteFact] = IpRenewalDecisionKey.PriorDecidedOnFact(DecidedOnToWrite);
        return values;
    }

    /// <summary>
    /// What a Decision Record is, or says it is: by the fact in its snapshot that only this kind has, else by its action code; null for another decision. The
    /// fact's name is matched with its quotes, and read as text, so a snapshot that <see cref="Parse"/> cannot read still tells. It says nothing about trust
    /// (<see cref="IpPeriodCloseRecords.CheckAsync"/>).
    /// </summary>
    internal static IpPeriodRecordKind? KindOf(string? actionCode, string? snapshot)
    {
        bool Names(string fact) => snapshot?.Contains($"\"{fact}\"", StringComparison.Ordinal) == true;

        if (Names(MistakeFact)) return IpPeriodRecordKind.Mistake;
        if (Names(TrueOutcomeFact)) return IpPeriodRecordKind.TrueOutcome;
        if (Names(CloseFact)) return IpPeriodRecordKind.Close;
        if (Names(DecisionChangeFact)) return IpPeriodRecordKind.DecisionChange;
        if (actionCode == IpRenewalDecisionKey.MistakeActionCode()) return IpPeriodRecordKind.Mistake;
        if (actionCode == IpRenewalDecisionKey.TrueOutcomeActionCode()) return IpPeriodRecordKind.TrueOutcome;
        if (actionCode == IpRenewalDecisionKey.DecisionChangeActionCode()) return IpPeriodRecordKind.DecisionChange;
        return IpRenewalDecisionKey.PersonCloseOutcomes.Any(o => IpRenewalDecisionKey.PersonCloseActionCodeOf(o) == actionCode) ? IpPeriodRecordKind.Close : null;
    }

    /// <summary>The facts of a stored snapshot of <paramref name="kind"/>; null when it is not one this module writes (a fact left out, of another shape, or
    /// not fitting).</summary>
    internal static IpPeriodRecordFacts? Parse(IpPeriodRecordKind kind, string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot))
            return null;
        try
        {
            using var document = JsonDocument.Parse(snapshot);
            var facts = document.RootElement.GetProperty("facts");

            string? Str(string name) => facts.GetProperty(name).GetString();
            string Required(string name) => Str(name) ?? throw new FormatException($"no {name}");
            Guid Id(string name) => Guid.ParseExact(Required(name), "D");
            DateOnly Date(string name) => DateOnly.ParseExact(Required(name), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateTime? Stamp(string name) =>
                Str(name) is { } text ? IpRenewalDecisionKey.DecidedOnOfFact(text) ?? throw new FormatException($"{name} is not a date-time") : null;
            string? PaymentStep() => !facts.TryGetProperty(PriorPaymentStepFact, out var step) ? null
                : step.GetString() ?? throw new FormatException($"no {PriorPaymentStepFact}");
            // Both or neither: a close of a period without a decision has none of them, and so has a close recorded before they were.
            (string? Actor, string? By) DecidedBefore()
            {
                var (hasActor, hasBy) = (facts.TryGetProperty(PriorActorFact, out var actor), facts.TryGetProperty(PriorDecidedByFact, out var by));
                if (!hasActor && !hasBy)
                    return (null, null);
                return hasActor && hasBy && actor.GetString() is { } known ? (known, by.GetString()) : throw new FormatException("half an earlier decision");
            }

            string? NotTrustedStatement()
            {
                var (stated, code) = (facts.TryGetProperty(StatementNotTrustedFact, out var flag), facts.TryGetProperty(StatementNotTrustedCodeFact, out var why));
                if (!stated && !code)
                    return null;
                return stated && code && flag.GetBoolean() && why.GetString() is { } known ? known : throw new FormatException("half a statement not trusted");
            }

            var decidedBefore = kind == IpPeriodRecordKind.Close ? DecidedBefore() : default;
            DateTime RowCreated() => Stamp(RowCreatedOnFact) ?? throw new FormatException($"no {RowCreatedOnFact}");

            var (renewal, right, item, period) =
                (Id("renewalId"), Id("rightId"), Str("designItemId") is null ? (Guid?)null : Id("designItemId"), facts.GetProperty("periodNumber").GetInt32());
            IpPeriodRecordFacts read = kind switch
            {
                IpPeriodRecordKind.Close => new IpPeriodCloseFacts(
                    renewal, right, item, period, RowCreated(),
                    Required("priorOutcome"), Required("priorDecision"), Stamp("priorDecidedOn"), Date("dueDate"), Date("lastPayableDate"),
                    Required(CloseFact), Id("closedBy"), Required("reasonHash"))
                {
                    DecidedOnToWrite = Stamp(DecidedOnToWriteFact),
                    PriorPaymentStep = PaymentStep(),
                    PriorActor = decidedBefore.Actor,
                    PriorDecidedBy = decidedBefore.By,
                },
                IpPeriodRecordKind.Mistake => new IpMistakeStatementFacts(
                    renewal, right, item, period, RowCreated(), Required(MistakeFact), Stamp("mistakenDecidedOn")),
                IpPeriodRecordKind.TrueOutcome => new IpTrueOutcomeFacts(
                    renewal, right, item, period, Id(TrueOutcomeFact), Required("trueOutcome"), Str("paidOn") is null ? null : Date("paidOn"), Str("referenceHash"),
                    Id("recordedBy"), Required("reasonHash"))
                { DecidedOnToWrite = Stamp(DecidedOnToWriteFact), StatementNotTrustedCode = NotTrustedStatement() },
                IpPeriodRecordKind.DecisionChange => new IpDecisionChangeFacts(
                    renewal, right, item, period, RowCreated(), Required("rowVersion"), Required("priorOutcome"), Required("priorDecision"), Stamp("priorDecidedOn"),
                    Str(PriorActorFact), Str(PriorDecidedByFact), Date("dueDate"), Date("lastPayableDate"),
                    Required(DecisionChangeFact), Id("changedBy"), Str("reasonHash"))
                { DecidedOnToWrite = Stamp(DecidedOnToWriteFact) },
                _ => throw new FormatException("not a kind this module writes"),
            };
            return read.IsComplete() && (read.DecidedOnToWrite is null) == (kind == IpPeriodRecordKind.Mistake) ? read : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The fact that tells a row from an earlier one with the same id, for <see cref="OwnFactValues"/>.</summary>
    private protected static KeyValuePair<string, object?> RowCreatedOnValue(DateTime rowCreatedOn) =>
        new(RowCreatedOnFact, IpRenewalDecisionKey.PriorDecidedOnFact(rowCreatedOn));

    /// <summary>Whether <paramref name="rowCreatedOn"/> is there, and to the whole second.</summary>
    private protected static bool IsRowCreatedOn(DateTime rowCreatedOn) =>
        rowCreatedOn != default && rowCreatedOn == IpRenewalDecisionKey.ToStoredSecond(rowCreatedOn);

    /// <summary>Whether <paramref name="actor"/> and <paramref name="by"/> can stand beside <paramref name="priorDecision"/>, as
    /// <see cref="IpRenewalDecisionRules.DecidedBefore"/> gives them. Without an actor there is no person, and nothing is said of the decision.</summary>
    private protected static bool IsDecidedBefore(string priorDecision, string? actor, string? by) => actor switch
    {
        null => by is null,
        _ when priorDecision == IpRenewalDecisionKey.PriorText(null) => false,
        IpRenewalDecisionKey.ActorInstruction => by is null,
        IpRenewalDecisionKey.ActorPerson or IpRenewalDecisionKey.NotStated =>
            by == IpRenewalDecisionKey.NotStated || (Guid.TryParseExact(by, "D", out var person) && person != Guid.Empty),
        _ => false,
    };

    private protected static string Text(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private protected static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The names of the facts that tell a kind, for <see cref="OwnFactValues"/>.</summary>
    private protected static string TellingFactOf(IpPeriodRecordKind kind) => kind switch
    {
        IpPeriodRecordKind.Close => CloseFact,
        IpPeriodRecordKind.Mistake => MistakeFact,
        IpPeriodRecordKind.TrueOutcome => TrueOutcomeFact,
        IpPeriodRecordKind.DecisionChange => DecisionChangeFact,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

/// <summary>A person's close of an open period: what the row held, its dates, the answer and who gave it.</summary>
/// <param name="RowCreatedOn">When the row was created (<c>createdon</c>). A row's id is computed from its right, design item and period, so a row that is
/// deleted and created again has the same id: this tells the two apart.</param>
/// <param name="PriorOutcome">The row's outcome before the close: one of <see cref="IpRenewalDecisionKey.OpenOutcomes"/>.</param>
/// <param name="PriorDecision">The row's decision before the close (<see cref="IpRenewalDecisionKey.PriorText"/>); the close leaves it as it is.</param>
/// <param name="PriorDecidedOn">The row's decided-on before the close; null when it had none.</param>
/// <param name="DueDate">The period's due date.</param>
/// <param name="LastPayableDate">The last day the fee can be paid: the grace end, else the due date.</param>
/// <param name="Outcome">One of <see cref="IpRenewalDecisionKey.PersonCloseOutcomes"/>.</param>
/// <param name="ClosedBy">The person, as a <c>systemuserid</c>.</param>
/// <param name="ReasonHash">The hash of the reason (<see cref="IpPeriodCloseRecords.HashOf"/>).</param>
internal sealed record IpPeriodCloseFacts(
    Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, DateTime RowCreatedOn, string PriorOutcome, string PriorDecision, DateTime? PriorDecidedOn,
    DateOnly DueDate, DateOnly LastPayableDate, string Outcome, Guid ClosedBy, string ReasonHash)
    : IpPeriodRecordFacts(RenewalId, RightId, DesignItemId, PeriodNumber)
{
    internal override IpPeriodRecordKind Kind => IpPeriodRecordKind.Close;

    /// <summary>The step of the payment that was under way before the close (<see cref="IpRenewalDecisionRules.PaymentStepOf"/>); null when there was none.
    /// It is in the record's facts and in its key only when there was one, so every other record stays as it is.</summary>
    internal string? PriorPaymentStep { get; init; }

    /// <summary>Who made the decision the row held before the close (<see cref="IpRenewalDecisionRules.DecidedBefore"/>):
    /// <see cref="IpRenewalDecisionKey.ActorPerson"/>, <see cref="IpRenewalDecisionKey.ActorInstruction"/> or <see cref="IpRenewalDecisionKey.NotStated"/>; null
    /// when it held none, and in a close recorded without it. Not in the record's key or its hash.</summary>
    internal string? PriorActor { get; init; }

    /// <summary>The person of that decision, as an id, or <see cref="IpRenewalDecisionKey.NotStated"/>; null for an instruction's, and where
    /// <see cref="PriorActor"/> is null. Shown in no answer and no log. Not in the record's key or its hash.</summary>
    internal string? PriorDecidedBy { get; init; }

    internal override string ActionCode => IpRenewalDecisionKey.PersonCloseActionCodeOf(Outcome);

    internal override Guid KeyId => IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.PersonCloseKeyOf(this));

    internal override Guid? Person => ClosedBy;

    internal override bool IsComplete() =>
        base.IsComplete() && IsRowCreatedOn(RowCreatedOn)
        && IpRenewalDecisionKey.OpenOutcomes.Contains(PriorOutcome) && IpRenewalDecisionKey.IsPriorText(PriorDecision)
        && IpRenewalDecisionKey.PersonCloseOutcomes.Contains(Outcome) && LastPayableDate >= DueDate && ClosedBy != Guid.Empty
        && IpPeriodCloseRecords.IsHash(ReasonHash)
        && (PriorPaymentStep is null || (PriorDecision == IpRenewalDecisionKey.Pay && IpRenewalDecisionKey.IsPaymentStep(PriorPaymentStep)))
        && IsDecidedBefore(PriorDecision, PriorActor, PriorDecidedBy)
        && (DecidedOnToWrite is not { } on || PriorDecidedOn is not { } prior || on > IpRenewalDecisionKey.ToStoredSecond(prior));

    internal override bool ComesAfter(IpPeriodRecordFacts earlier) => earlier is IpPeriodCloseFacts or IpDecisionChangeFacts && earlier.RenewalId == RenewalId;

    private protected override IEnumerable<KeyValuePair<string, object?>> OwnFactValues() =>
    [
        RowCreatedOnValue(RowCreatedOn), new("priorOutcome", PriorOutcome), new("priorDecision", PriorDecision),
        new("priorDecidedOn", IpRenewalDecisionKey.PriorDecidedOnFact(PriorDecidedOn)),
        new("dueDate", Text(DueDate)), new("lastPayableDate", Text(LastPayableDate)), new(TellingFactOf(Kind), Outcome), new("closedBy", Text(ClosedBy)),
        new("reasonHash", ReasonHash),
        .. PriorPaymentStep is { } step ? new KeyValuePair<string, object?>[] { new(PriorPaymentStepFact, step) } : [],
        .. PriorActor is { } actor ? new KeyValuePair<string, object?>[] { new(PriorActorFact, actor), new(PriorDecidedByFact, PriorDecidedBy) } : [],
    ];
}

/// <summary>The statement that a period was closed by mistake: the row, and what it held when the mistake was stated.</summary>
/// <param name="RowCreatedOn">When the row was created, as in <see cref="IpPeriodCloseFacts"/>: the statement is about this row, and not about one created again
/// with the same id and the same data.</param>
/// <param name="MistakenOutcome">The row's outcome: one of <see cref="IpRenewalDecisionKey.PersonCloseOutcomes"/>.</param>
/// <param name="MistakenDecidedOn">The row's decided-on; null when it had none.</param>
internal sealed record IpMistakeStatementFacts(
    Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, DateTime RowCreatedOn, string MistakenOutcome, DateTime? MistakenDecidedOn)
    : IpPeriodRecordFacts(RenewalId, RightId, DesignItemId, PeriodNumber)
{
    internal override IpPeriodRecordKind Kind => IpPeriodRecordKind.Mistake;

    internal override string ActionCode => IpRenewalDecisionKey.MistakeActionCode();

    internal override Guid KeyId => IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.MistakeKeyOf(this));

    internal override Guid? Person => null;

    internal override bool IsComplete() =>
        base.IsComplete() && IsRowCreatedOn(RowCreatedOn) && IpRenewalDecisionKey.PersonCloseOutcomes.Contains(MistakenOutcome) && DecidedOnToWrite is null;

    internal override bool ComesAfter(IpPeriodRecordFacts earlier) => false;

    private protected override IEnumerable<KeyValuePair<string, object?>> OwnFactValues() =>
    [
        RowCreatedOnValue(RowCreatedOn), new(TellingFactOf(Kind), MistakenOutcome),
        new("mistakenDecidedOn", IpRenewalDecisionKey.PriorDecidedOnFact(MistakenDecidedOn)),
    ];
}

/// <summary>The true outcome of a period stated as closed by mistake, which can be the outcome it already has.</summary>
/// <param name="StatementId">The Decision Record of the statement this answers.</param>
/// <param name="TrueOutcome">One of <see cref="IpRenewalDecisionKey.TrueOutcomes"/>.</param>
/// <param name="PaidOn">The date the fee was paid; only with the outcome paid.</param>
/// <param name="ReferenceHash">The hash of the payment's reference (<see cref="IpPeriodCloseRecords.HashOf"/>); only with the outcome paid.</param>
/// <param name="RecordedBy">The person, as a <c>systemuserid</c>.</param>
/// <param name="ReasonHash">The hash of the reason.</param>
internal sealed record IpTrueOutcomeFacts(
    Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, Guid StatementId, string TrueOutcome, DateOnly? PaidOn, string? ReferenceHash,
    Guid RecordedBy, string ReasonHash)
    : IpPeriodRecordFacts(RenewalId, RightId, DesignItemId, PeriodNumber)
{
    internal override IpPeriodRecordKind Kind => IpPeriodRecordKind.TrueOutcome;

    /// <summary>Why the statement's own record was not trusted, when an administrator recorded this outcome all the same (one of
    /// <see cref="IpPeriodCloseRecords.NotTrustedCodes"/>); null for an answer to a trusted statement. It is in the record's facts and in its key.</summary>
    internal string? StatementNotTrustedCode { get; init; }

    internal override string ActionCode => IpRenewalDecisionKey.TrueOutcomeActionCode();

    internal override Guid KeyId => IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.TrueOutcomeKeyOf(this));

    internal override Guid? Person => RecordedBy;

    internal override bool IsComplete()
    {
        var paid = TrueOutcome == IpRenewalDecisionKey.OutcomePaid;
        return base.IsComplete() && StatementId != Guid.Empty && IpRenewalDecisionKey.TrueOutcomes.Contains(TrueOutcome) && RecordedBy != Guid.Empty
               && IpPeriodCloseRecords.IsHash(ReasonHash) && PaidOn is not null == paid
               && (paid ? IpPeriodCloseRecords.IsHash(ReferenceHash) : ReferenceHash is null)
               && (StatementNotTrustedCode is null || IpPeriodCloseRecords.NotTrustedCodes.Contains(StatementNotTrustedCode));
    }

    internal override bool ComesAfter(IpPeriodRecordFacts earlier) => earlier is IpTrueOutcomeFacts answer && answer.StatementId == StatementId;

    private protected override IEnumerable<KeyValuePair<string, object?>> OwnFactValues() =>
    [
        new(TellingFactOf(Kind), Text(StatementId)), new("trueOutcome", TrueOutcome), new("paidOn", PaidOn is { } paid ? Text(paid) : null),
        new("referenceHash", ReferenceHash), new("recordedBy", Text(RecordedBy)), new("reasonHash", ReasonHash),
        .. StatementNotTrustedCode is { } code
            ? new KeyValuePair<string, object?>[] { new(StatementNotTrustedFact, true), new(StatementNotTrustedCodeFact, code) }
            : [],
    ];
}

/// <summary>A person's change of the decision on a period: what the row held, its dates, the new decision and who made it.</summary>
/// <param name="RowCreatedOn">When the row was created, as in <see cref="IpPeriodCloseFacts"/>.</param>
/// <param name="RowVersion">The row's version before the change, in digits.</param>
/// <param name="PriorOutcome">The row's outcome before the change: one of <see cref="IpRenewalDecisionKey.ChangeableOutcomes"/>.</param>
/// <param name="PriorDecision">The row's decision before the change: <c>NONE</c> or one of <see cref="IpRenewalDecisionKey.UserDecisions"/>.</param>
/// <param name="PriorDecidedOn">The row's decided-on before the change; null when it had none.</param>
/// <param name="PriorActor">Who made the earlier decision, as in <see cref="IpPeriodCloseFacts.PriorActor"/>; null exactly when there is none. Not in the record's
/// key, which has the row's version; in its hash.</param>
/// <param name="PriorDecidedBy">The person of that decision, as in <see cref="IpPeriodCloseFacts.PriorDecidedBy"/>. Shown in no answer and no log. Not in the
/// record's key; in its hash.</param>
/// <param name="DueDate">The period's due date.</param>
/// <param name="LastPayableDate">The last day the fee can be paid: the grace end, else the due date.</param>
/// <param name="ChangedDecision">The new decision: one of <see cref="IpRenewalDecisionKey.UserDecisions"/>.</param>
/// <param name="ChangedBy">The person, as a <c>systemuserid</c>.</param>
/// <param name="ReasonHash">The hash of the reason (<see cref="IpPeriodCloseRecords.HashOf"/>); null without one. To and from Abandon there is one.</param>
internal sealed record IpDecisionChangeFacts(
    Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, DateTime RowCreatedOn, string RowVersion, string PriorOutcome, string PriorDecision,
    DateTime? PriorDecidedOn, string? PriorActor, string? PriorDecidedBy, DateOnly DueDate, DateOnly LastPayableDate, string ChangedDecision, Guid ChangedBy,
    string? ReasonHash)
    : IpPeriodRecordFacts(RenewalId, RightId, DesignItemId, PeriodNumber)
{
    internal override IpPeriodRecordKind Kind => IpPeriodRecordKind.DecisionChange;

    internal override string ActionCode => IpRenewalDecisionKey.DecisionChangeActionCode();

    internal override Guid KeyId => IpRenewalDecisionKey.KeyIdOf(IpRenewalDecisionKey.DecisionChangeKeyOf(this));

    internal override Guid? Person => ChangedBy;

    internal override bool IsComplete() =>
        base.IsComplete() && IsRowCreatedOn(RowCreatedOn) && IpRenewalDecisionKey.IsRowVersion(RowVersion)
        && IpRenewalDecisionKey.ChangeableOutcomes.Contains(PriorOutcome)
        && (PriorDecision == IpRenewalDecisionKey.PriorText(null) ? PriorActor is null : IpRenewalDecisionKey.UserDecisions.Contains(PriorDecision) && PriorActor is not null)
        && IsDecidedBefore(PriorDecision, PriorActor, PriorDecidedBy) && LastPayableDate >= DueDate
        && IpRenewalDecisionKey.UserDecisions.Contains(ChangedDecision) && ChangedBy != Guid.Empty
        && (ReasonHash is null ? !IsReasonRequired : IpPeriodCloseRecords.IsHash(ReasonHash))
        && (DecidedOnToWrite is not { } on || PriorDecidedOn is not { } prior || on > IpRenewalDecisionKey.ToStoredSecond(prior));

    private bool IsReasonRequired =>
        ChangedDecision == IpRenewalDecisionKey.Abandon || PriorDecision == IpRenewalDecisionKey.Abandon || PriorOutcome == IpRenewalDecisionKey.OutcomeAbandoned;

    internal override bool ComesAfter(IpPeriodRecordFacts earlier) => earlier is IpPeriodCloseFacts or IpDecisionChangeFacts && earlier.RenewalId == RenewalId;

    private protected override IEnumerable<KeyValuePair<string, object?>> OwnFactValues() =>
    [
        RowCreatedOnValue(RowCreatedOn), new("rowVersion", RowVersion), new("priorOutcome", PriorOutcome), new("priorDecision", PriorDecision),
        new("priorDecidedOn", IpRenewalDecisionKey.PriorDecidedOnFact(PriorDecidedOn)), new(PriorActorFact, PriorActor),
        new(PriorDecidedByFact, PriorDecidedBy), new("dueDate", Text(DueDate)), new("lastPayableDate", Text(LastPayableDate)),
        new(TellingFactOf(Kind), ChangedDecision), new("changedBy", Text(ChangedBy)), new("reasonHash", ReasonHash),
    ];
}

/// <summary>
/// What a person records about a mistake, for <c>DecisionRecordWriter.WriteIpPeriodCorrectionAsync</c>: the statement, or the true outcome. A class with two
/// factories, so a reason or a reference is never part of a text this type makes of itself (ADR-015).
/// </summary>
internal sealed class IpPeriodCorrection
{
    private IpPeriodCorrection(IpPeriodRecordFacts facts, Guid person, string reason, string? reference, DateTime? rowDecidedOn) =>
        (Facts, Person, Reason, Reference, RowDecidedOn) = (facts, person, reason, reference, rowDecidedOn);

    internal IpPeriodRecordFacts Facts { get; }

    /// <summary>The person who says so, as a <c>systemuserid</c>.</summary>
    internal Guid Person { get; }

    internal string Reason { get; }

    /// <summary>The payment's reference; only with the outcome paid.</summary>
    internal string? Reference { get; }

    /// <summary>The row's decided-on as read: the true outcome writes a later one.</summary>
    internal DateTime? RowDecidedOn { get; }

    /// <summary>The statement that a period was closed by mistake.</summary>
    internal static IpPeriodCorrection Mistake(IpMistakeStatementFacts facts, Guid person, string reason)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new IpPeriodCorrection(facts, person, reason, reference: null, facts.MistakenDecidedOn);
    }

    /// <summary>The true outcome of such a period.</summary>
    internal static IpPeriodCorrection TrueOutcome(IpTrueOutcomeFacts facts, DateTime? rowDecidedOn, string reason, string? reference)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new IpPeriodCorrection(facts, facts.RecordedBy, reason, reference, rowDecidedOn);
    }
}

/// <summary>What <see cref="IpPeriodCloseRecords.CheckAsync"/> says of a record.</summary>
internal abstract record IpPeriodRecordTrust
{
    private IpPeriodRecordTrust()
    {
    }

    /// <summary>The record is this module's own and unchanged: its facts, and the person who confirmed it.</summary>
    internal sealed record Trusted(IpPeriodRecordFacts Facts, Guid ConfirmedBy) : IpPeriodRecordTrust;

    /// <summary>The record is not to be used, and why (one of the codes of <see cref="IpPeriodCloseRecords"/>).</summary>
    internal sealed record NotTrusted(string Code) : IpPeriodRecordTrust;

    /// <summary>The record could not be checked now: not used, and a retry may answer.</summary>
    /// <param name="LogCode">What the reader logs when the reason is the server's configuration (<see cref="ApplicationDecisionRecord.NoBffIdentityCode"/>);
    /// null for a look-up that failed.</param>
    internal sealed record Unavailable(string? LogCode = null) : IpPeriodRecordTrust;
}

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S1): THE check of the Decision Records a person makes about closing a period, before anyone uses
/// one, and the one query for them. Trusted only when the record has its kind's action code, is about the right asked for, names in its facts the person in
/// <c>sprk_confirmedby</c>, sits at the id computed from its facts, and passes the shared check of a record the application wrote
/// (<see cref="ApplicationDecisionRecord"/>): created by the Ontology writer on behalf of nobody, and changed last by the application. The person stands in
/// <c>sprk_confirmedby</c>, as in a reinstatement's record: the writer creates the record as itself, never as the person.
/// </summary>
/// <remarks>
/// <para><b>Nothing is logged here</b>; the answer is a code (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="IpReinstatementRecord"/> and W5's check of a standing or user decision.
/// Extension: each is about another record's facts and id; what all such records share is <see cref="ApplicationDecisionRecord"/>, which this uses. Cost of
/// doing nothing: no record says who closed a period and why, and W5, the screens and the rules engine would each decide what makes one genuine.</para>
/// </remarks>
internal static class IpPeriodCloseRecords
{
    internal const string OtherActionCode = "ip_period_record.other_action";
    internal const string OtherRightCode = "ip_period_record.other_right";
    internal const string UnreadableFactsCode = "ip_period_record.unreadable_facts";
    internal const string OtherPersonCode = "ip_period_record.other_person";
    internal const string OtherIdCode = "ip_period_record.other_id";
    internal const string NotTheWriterCode = "ip_period_record.not_the_writer";
    internal const string OnBehalfCode = "ip_period_record.on_behalf";
    internal const string ChangedCode = "ip_period_record.changed";

    /// <summary>Every reason a record is not trusted for.</summary>
    internal static readonly IReadOnlyList<string> NotTrustedCodes =
        [OtherActionCode, OtherRightCode, UnreadableFactsCode, OtherPersonCode, OtherIdCode, NotTheWriterCode, OnBehalfCode, ChangedCode];

    /// <summary>The longest reference a true outcome takes, as <c>sprk_payerreference</c>.</summary>
    internal const int ReferenceMaxLength = 100;

    internal const string CreatedOnColumn = "createdon";
    private const string ActionColumn = "sprk_actioncode";
    private const string ConfirmedByColumn = "sprk_confirmedby";
    private const string SnapshotColumn = "sprk_factsnapshot";

    /// <summary>Every Decision Record about <paramref name="rights"/> that the Ontology writer created on behalf of nobody, the rights' other decisions
    /// included. It selects by the right's lookup and by who created the record. It does not select by the action code, so a record whose code was changed is
    /// still found (<see cref="KindOf"/>) and judged. A record is found under the right that its lookup names now.</summary>
    internal static QueryExpression QueryOf(IReadOnlyCollection<Guid> rights, Guid ontologyWriter)
    {
        ArgumentNullException.ThrowIfNull(rights);
        var query = new QueryExpression(IpReinstatementRecord.Table) { ColumnSet = CheckedColumns() };
        query.Criteria.AddCondition(IpReinstatementRecord.RightColumn, ConditionOperator.In, rights.Cast<object>().ToArray());
        WriterCreatedRecord.AddConditions(query.Criteria, ontologyWriter);
        return query;
    }

    /// <summary>The one Decision Record at <paramref name="recordId"/>, whoever wrote it: <see cref="CheckAsync"/> judges that.</summary>
    internal static QueryExpression QueryOfRecord(Guid recordId)
    {
        var query = new QueryExpression(IpReinstatementRecord.Table) { ColumnSet = CheckedColumns(), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalDecisionWriter.RecordIdColumn, ConditionOperator.Equal, recordId);
        return query;
    }

    /// <summary>The Decision Records at <paramref name="recordIds"/>, as <see cref="QueryOfRecord"/> reads one.</summary>
    internal static QueryExpression QueryOfRecords(IReadOnlyCollection<Guid> recordIds)
    {
        ArgumentNullException.ThrowIfNull(recordIds);
        var query = new QueryExpression(IpReinstatementRecord.Table) { ColumnSet = CheckedColumns() };
        query.Criteria.AddCondition(IpRenewalDecisionWriter.RecordIdColumn, ConditionOperator.In, recordIds.Cast<object>().ToArray());
        return query;
    }

    /// <summary>The newest <paramref name="top"/> records that say by their action code that they are a statement "closed by mistake" or a true outcome, of every right
    /// and whoever wrote them.</summary>
    internal static QueryExpression QueryOfMistakes(int top)
    {
        var query = NewestFirst(top);
        query.Criteria.AddCondition(ActionColumn, ConditionOperator.In, IpRenewalDecisionKey.MistakeActionCode(), IpRenewalDecisionKey.TrueOutcomeActionCode());
        return query;
    }

    /// <summary>The newest <paramref name="top"/> records of the Ontology writer that are such a record by their facts (<see cref="KindOf"/>) under another action code.
    /// Only somebody else's change does that, so only records that were changed by somebody else are asked for.</summary>
    internal static QueryExpression QueryOfMistakesUnderAnotherCode(Guid ontologyWriter, int top)
    {
        var query = NewestFirst(top);
        WriterCreatedRecord.AddConditions(query.Criteria, ontologyWriter);
        var changed = query.Criteria.AddFilter(LogicalOperator.Or);
        changed.AddCondition(ApplicationDecisionRecord.ModifiedByColumn, ConditionOperator.NotEqual, ontologyWriter);
        changed.AddCondition(ApplicationDecisionRecord.ModifiedOnBehalfByColumn, ConditionOperator.NotNull);
        var code = query.Criteria.AddFilter(LogicalOperator.Or);
        code.AddCondition(ActionColumn, ConditionOperator.NotIn, IpRenewalDecisionKey.MistakeActionCode(), IpRenewalDecisionKey.TrueOutcomeActionCode());
        code.AddCondition(ActionColumn, ConditionOperator.Null);
        var facts = query.Criteria.AddFilter(LogicalOperator.Or);
        foreach (var fact in IpPeriodRecordFacts.TellingFactsOfMistakes)
            facts.AddCondition(SnapshotColumn, ConditionOperator.Like, $"%\"{fact}\"%");
        return query;
    }

    private static QueryExpression NewestFirst(int top)
    {
        var query = new QueryExpression(IpReinstatementRecord.Table) { ColumnSet = CheckedColumns(), TopCount = top };
        query.AddOrder(CreatedOnColumn, OrderType.Descending);
        query.AddOrder(IpRenewalDecisionWriter.RecordIdColumn, OrderType.Ascending);
        return query;
    }

    /// <summary>The columns <see cref="CheckAsync"/> judges a record by.</summary>
    private static ColumnSet CheckedColumns() =>
        new([ActionColumn, IpReinstatementRecord.RightColumn, ConfirmedByColumn, SnapshotColumn, CreatedOnColumn, .. ApplicationDecisionRecord.Columns]);

    /// <summary><see cref="IpPeriodRecordFacts.KindOf"/> for a record that <see cref="QueryOf"/> or <see cref="QueryOfRecord"/> read.</summary>
    internal static IpPeriodRecordKind? KindOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpPeriodRecordFacts.KindOf(row.GetAttributeValue<string>(ActionColumn), row.GetAttributeValue<string>(SnapshotColumn));
    }

    /// <summary>What a record's own facts state, trusted or not; null when they cannot be read, or the record is another decision.</summary>
    internal static IpPeriodRecordFacts? StatedFactsOf(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return KindOf(row) is { } kind ? IpPeriodRecordFacts.Parse(kind, row.GetAttributeValue<string>(SnapshotColumn)) : null;
    }

    /// <summary>The check of a record that <see cref="QueryOf"/> or <see cref="QueryOfRecord"/> read, as one of right <paramref name="rightId"/>. Throws only for the caller's own
    /// cancellation.</summary>
    /// <param name="identities">The identities it compares with, looked up once for all the records of one read.</param>
    internal static async Task<IpPeriodRecordTrust> CheckAsync(Entity row, Guid rightId, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        var own = Judge(row, rightId);
        if (own is not IpPeriodRecordTrust.Trusted)
            return own;
        return await ApplicationDecisionRecord.CheckAsync(row, identities, ct).ConfigureAwait(false) switch
        {
            ApplicationDecisionRecordAnswer.Trusted => own,
            ApplicationDecisionRecordAnswer.OtherCreator => new IpPeriodRecordTrust.NotTrusted(NotTheWriterCode),
            ApplicationDecisionRecordAnswer.CreatedOnBehalf => new IpPeriodRecordTrust.NotTrusted(OnBehalfCode),
            ApplicationDecisionRecordAnswer.ChangedByAnother => new IpPeriodRecordTrust.NotTrusted(ChangedCode),
            ApplicationDecisionRecordAnswer.NoBffIdentity => new IpPeriodRecordTrust.Unavailable(ApplicationDecisionRecord.NoBffIdentityCode),
            _ => new IpPeriodRecordTrust.Unavailable(),
        };
    }

    /// <summary>The hash of a reason or a reference as a record's facts and key hold it: SHA-256 of the text without the space around it, in hex.</summary>
    internal static string HashOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Trim())));
    }

    /// <summary>Whether <paramref name="value"/> has the shape <see cref="HashOf"/> gives.</summary>
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is (>= '0' and <= '9') or (>= 'A' and <= 'F'));

    /// <summary>What makes the row as read one of these records about <paramref name="rightId"/>: Trusted here means only that. Who wrote it is decided by
    /// <see cref="ApplicationDecisionRecord"/>. Pure.</summary>
    private static IpPeriodRecordTrust Judge(Entity row, Guid rightId)
    {
        Guid? Reference(string column) => row.GetAttributeValue<EntityReference>(column)?.Id;
        IpPeriodRecordTrust No(string code) => new IpPeriodRecordTrust.NotTrusted(code);

        var actionCode = row.GetAttributeValue<string>(ActionColumn);
        if (KindOf(row) is not { } kind || IpPeriodRecordFacts.KindOf(actionCode, snapshot: null) != kind)
            return No(OtherActionCode);
        if (rightId == Guid.Empty || Reference(IpReinstatementRecord.RightColumn) != rightId)
            return No(OtherRightCode);
        if (StatedFactsOf(row) is not { } facts || Reference(ConfirmedByColumn) is not { } confirmedBy || confirmedBy == Guid.Empty)
            return No(UnreadableFactsCode);
        if (facts.ActionCode != actionCode)
            return No(OtherActionCode);
        if (facts.RightId != rightId)
            return No(OtherRightCode);
        if (facts.Person is { } person && person != confirmedBy)
            return No(OtherPersonCode);
        return row.Id == facts.RecordId ? new IpPeriodRecordTrust.Trusted(facts, confirmedBy) : No(OtherIdCode);
    }
}
