using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S1): the keys and the facts of the three records. Stored records are found by these keys, so
/// their text never changes.
/// </summary>
public sealed class IpPeriodCloseKeyTests
{
    public static TheoryData<string> Records => new() { "close", "close on hold, not payable, with a design item", "close with a payment under way", "close after a person's decision", "close after an instruction's", "close after a decision of nobody", "statement", "paid", "not payable after all", "decision change", "decision change without a reason" };

    private static IpPeriodRecordFacts Of(string record) => record switch
    {
        "close" => Close(toWrite: ClosedAt),
        "close on hold, not payable, with a design item" =>
            Close(outcome: IpRenewalDecisionKey.OutcomeNotPayable, prior: ClosedAt, design: Guid.Parse("c105e000-0000-4000-8000-0000000000d1"), toWrite: ClosedAt.AddSeconds(1))
                with
            { PriorOutcome = "ON_HOLD" },
        "close with a payment under way" => Close(prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1)) with { PriorPaymentStep = "REMINDER_SENT" },
        "close after a person's decision" => DecidedBefore("PERSON", OtherPerson.ToString("D")),
        "close after an instruction's" => DecidedBefore("INSTRUCTION", null),
        "close after a decision of nobody" => DecidedBefore("NOT_STATED", "NOT_STATED"),
        "statement" => Mistake(),
        "paid" => TrueOutcome(toWrite: ClosedAt.AddSeconds(1)),
        "decision change" => Change(IpRenewalDecisionKey.Pay, IpRenewalDecisionKey.Abandon, prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1)),
        "decision change without a reason" => Change(reason: null, toWrite: ClosedAt),
        _ => TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeNotPayable, toWrite: ClosedAt.AddSeconds(1)),
    };

    private static IpPeriodCloseFacts DecidedBefore(string? actor, string? by) =>
        Close(prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1)) with { PriorActor = actor, PriorDecidedBy = by };

    [Theory]
    [MemberData(nameof(Records))]
    public void ARecordsFacts_AreReadBackAsWritten_AndGiveItsIdAgain(string record)
    {
        var facts = Of(record);

        var read = IpPeriodRecordFacts.Parse(facts.Kind, SnapshotOf(facts));

        read.Should().Be(facts);
        read!.RecordId.Should().Be(facts.RecordId).And.Be(DecisionRecordWriter.DecisionRecordIdOf(facts.KeyId));
        IpPeriodRecordFacts.KindOf(facts.ActionCode, null).Should().Be(facts.Kind, "the action code tells the kind");
        IpPeriodRecordFacts.KindOf("another-code", SnapshotOf(facts)).Should().Be(facts.Kind, "and so do the facts");
    }

    [Fact]
    public void TheKeyTexts_AreTheOnesStoredRecordsWereWrittenWith()
    {
        var renewal = RenewalOf(Right).ToString("D");
        var reason = IpPeriodCloseRecords.HashOf(Reason);

        IpRenewalDecisionKey.PersonCloseKeyOf(Close()).Should().Be(
            $"ip-renewal-close-dr-sprk_iprenewal-{renewal}-20260301T083015Z-NONE-NONE-0-20260601-20261201-PAID_OTHER_CHANNEL-{Person:D}-{reason}");
        IpRenewalDecisionKey.PersonCloseKeyOf(Close(prior: ClosedAt)).Should().Contain("-NONE-PAY-20261220T090000Z-");
        IpRenewalDecisionKey.MistakeKeyOf(Mistake()).Should().Be(
            $"ip-renewal-mistake-dr-sprk_iprenewal-{renewal}-20260301T083015Z-PAID_OTHER_CHANNEL-20261220T090000Z");
        IpRenewalDecisionKey.MistakeKeyOf(Mistake() with { MistakenDecidedOn = null }).Should().EndWith($"-{renewal}-20260301T083015Z-PAID_OTHER_CHANNEL-0");
        IpRenewalDecisionKey.TrueOutcomeKeyOf(TrueOutcome()).Should().Be(
            $"ip-renewal-true-outcome-dr-sprk_decisionrecord-{Mistake().RecordId:D}-PAID-20260501-{IpPeriodCloseRecords.HashOf(Reference)}-{Person:D}-{reason}");
        IpRenewalDecisionKey.TrueOutcomeKeyOf(TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeAbandoned)).Should().Contain("-ABANDONED-0-0-");
    }

    [Fact]
    public void ACloseWithAPaymentUnderWay_HasAnIdForEachStep_AndSaysTheStepInItsFacts()
    {
        var ordinary = Close(prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1));
        IpRenewalDecisionKey.PersonCloseKeyOf(ordinary with { PriorPaymentStep = "NOT_STATED" })
            .Should().Be(IpRenewalDecisionKey.PersonCloseKeyOf(ordinary) + "-NOT_STATED");
        long?[] pipelines =
        [
            null, 100000042L, .. Enumerable.Range((int)IpRenewalDecisionRules.PipelineUnprocessed, 9).Select(p => (long?)p)
                .Except([IpRenewalDecisionRules.PipelineInstructedToPay, IpRenewalDecisionRules.PipelineLapsed]),
        ];
        var closes = pipelines.Select(p => ordinary with { PriorPaymentStep = IpRenewalDecisionKey.PaymentStepText(p) }).ToList();

        closes.Append(ordinary).Select(c => c.RecordId).Should().OnlyHaveUniqueItems();
        foreach (var close in closes)
            IpPeriodRecordFacts.Parse(close.Kind, SnapshotOf(close)).Should().Be(close);
        SnapshotOf(ordinary).Should().NotContain("priorPaymentStep");
        IpPeriodRecordFacts.Parse(ordinary.Kind, SnapshotOf(closes[0]).Replace("\"NOT_STATED\"", "null")).Should().BeNull("a fact without a value is not one this module writes");
    }

    [Fact]
    public void AnAnswerToAStatementThatIsNotTrusted_HasAnIdForEachReason_AndSaysTheReasonInItsFacts()
    {
        var ordinary = TrueOutcome(toWrite: ClosedAt.AddSeconds(1));
        IpRenewalDecisionKey.TrueOutcomeKeyOf(ordinary with { StatementNotTrustedCode = IpPeriodCloseRecords.ChangedCode })
            .Should().Be(IpRenewalDecisionKey.TrueOutcomeKeyOf(ordinary) + "-" + IpPeriodCloseRecords.ChangedCode);
        var answers = IpPeriodCloseRecords.NotTrustedCodes.Select(code => ordinary with { StatementNotTrustedCode = code }).ToList();

        answers.Append(ordinary).Select(a => a.RecordId).Should().OnlyHaveUniqueItems();
        foreach (var answer in answers)
        {
            answer.IsComplete().Should().BeTrue();
            IpPeriodRecordFacts.Parse(answer.Kind, SnapshotOf(answer)).Should().Be(answer);
        }

        (ordinary with { StatementNotTrustedCode = "another code" }).IsComplete().Should().BeFalse();
        IpPeriodRecordFacts.Parse(ordinary.Kind, SnapshotOf(answers[0]).Replace("\"statementNotTrusted\":true,", string.Empty)).Should().BeNull("one of the two facts is no answer");
        IpPeriodRecordFacts.Parse(ordinary.Kind, SnapshotOf(answers[0]).Replace("\"statementNotTrusted\":true", "\"statementNotTrusted\":false")).Should().BeNull();
        SnapshotOf(ordinary).Should().NotContain("statementNotTrusted");
    }

    [Fact]
    public void WhatAKeyHolds_ChangesTheId_AndWhatItDoesNotHold_DoesNot()
    {
        var close = Close();
        IpPeriodCloseFacts[] otherCloses =
        [
            Close(person: OtherPerson), Close(reason: "Another reason."), Close(outcome: IpRenewalDecisionKey.OutcomeNotPayable), Close(prior: ClosedAt), Close(period: 5),
            close with { PriorOutcome = "ON_HOLD" }, close with { PriorDecision = IpRenewalDecisionKey.Hold }, close with { DueDate = new(2026, 6, 2) },
            close with { LastPayableDate = new(2026, 12, 2) }, close with { RowCreatedOn = close.RowCreatedOn.AddSeconds(1) },
        ];
        otherCloses.Select(c => c.RecordId).Append(close.RecordId).Should().OnlyHaveUniqueItems();

        var paid = TrueOutcome();
        IpTrueOutcomeFacts[] otherAnswers =
        [
            TrueOutcome(person: OtherPerson), TrueOutcome(reason: "Another reason."), TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeNotPayable),
            TrueOutcome(paidOn: new(2026, 5, 21)), TrueOutcome(reference: "RCPT-1"), TrueOutcome(Mistake(decidedOn: ClosedAt.AddSeconds(9))),
        ];
        otherAnswers.Select(c => c.RecordId).Append(paid.RecordId).Should().OnlyHaveUniqueItems();

        Mistake(decidedOn: ClosedAt.AddSeconds(1)).RecordId.Should().NotBe(Mistake().RecordId);
        Mistake(outcome: IpRenewalDecisionKey.OutcomeNotPayable).RecordId.Should().NotBe(Mistake().RecordId);
        var again = Mistake(rowCreated: RowCreatedAt.AddSeconds(1));
        again.RecordId.Should().NotBe(Mistake().RecordId, "it is about a row created again");
        TrueOutcome(again).RecordId.Should().NotBe(paid.RecordId, "a true outcome's key holds the statement's id");

        (Close(prior: ClosedAt) with { PriorActor = "PERSON", PriorDecidedBy = OtherPerson.ToString("D") }).RecordId
            .Should().Be(Close(prior: ClosedAt).RecordId, "who decided before is in the facts, not in the key");
        (close with { DecidedOnToWrite = ClosedAt }).RecordId.Should().Be(close.RecordId, "a repeat finds the first record, whatever the time");
        (paid with { DecidedOnToWrite = ClosedAt }).RecordId.Should().Be(paid.RecordId);
        IpPeriodCloseRecords.HashOf("  " + Reason + "\n").Should().Be(IpPeriodCloseRecords.HashOf(Reason), "the space around a reason is no part of it");
    }

    public static TheoryData<string> Unfit => new()
    {
        "another period than the renewal's", "a close of a closed period", "a close as paid", "a last payable date before the due date", "a close without its decided-on",
        "a close that writes no later decided-on", "a part of a second", "a statement on an abandoned period", "a payment without a date", "a payment without a reference",
        "a date without a payment", "no reason", "a payment step that is no payment's", "an unknown payment step", "a payment step without a Pay",
        "who decided before without a decision", "an unknown actor", "a person without an actor", "an instruction with a person", "a person's decision without a person",
        "a person who is no id", "a person who is the empty id",
    };

    [Theory]
    [MemberData(nameof(Unfit))]
    public void FactsThatDoNotFit_AreNotRead(string unfit)
    {
        var close = Close(prior: ClosedAt, toWrite: ClosedAt.AddSeconds(1));
        var paid = TrueOutcome(toWrite: ClosedAt.AddSeconds(1));
        IpPeriodRecordFacts facts = unfit switch
        {
            "another period than the renewal's" => close with { PeriodNumber = 5 },
            "a close of a closed period" => close with { PriorOutcome = IpRenewalDecisionKey.OutcomePaid },
            "a close as paid" => close with { Outcome = IpRenewalDecisionKey.OutcomePaid },
            "a last payable date before the due date" => close with { LastPayableDate = new(2026, 5, 31) },
            "a close without its decided-on" => close with { DecidedOnToWrite = null },
            "a close that writes no later decided-on" => close with { DecidedOnToWrite = ClosedAt },
            "a part of a second" => close,
            "a statement on an abandoned period" => Mistake() with { MistakenOutcome = IpRenewalDecisionKey.OutcomeAbandoned },
            "a payment without a date" => paid with { PaidOn = null },
            "a payment without a reference" => paid with { ReferenceHash = null },
            "a date without a payment" => paid with { TrueOutcome = IpRenewalDecisionKey.OutcomeAbandoned, ReferenceHash = null },
            "a payment step that is no payment's" => close with { PriorPaymentStep = "INSTRUCTED_TO_PAY" },
            "an unknown payment step" => close with { PriorPaymentStep = "SOON" },
            "a payment step without a Pay" => close with { PriorDecision = IpRenewalDecisionKey.Hold, PriorPaymentStep = "REMINDER_SENT" },
            "who decided before without a decision" => close with { PriorDecision = "NONE", PriorActor = "NOT_STATED", PriorDecidedBy = "NOT_STATED" },
            "an unknown actor" => DecidedBefore("ADMINISTRATOR", OtherPerson.ToString("D")),
            "a person without an actor" => DecidedBefore("NOBODY", null) with { PriorActor = null, PriorDecidedBy = OtherPerson.ToString("D") },
            "an instruction with a person" => DecidedBefore("INSTRUCTION", OtherPerson.ToString("D")),
            "a person's decision without a person" => DecidedBefore("PERSON", null),
            "a person who is no id" => DecidedBefore("PERSON", "somebody"),
            "a person who is the empty id" => DecidedBefore("PERSON", Guid.Empty.ToString("D")),
            _ => close with { ReasonHash = "" },
        };
        var snapshot = SnapshotOf(facts);
        if (unfit == "a part of a second")
            snapshot = snapshot.Replace("09:00:01Z", "09:00:01.5Z", StringComparison.Ordinal);

        facts.IsComplete().Should().Be(unfit is "a close without its decided-on" or "a part of a second");
        // Facts that name a person and no actor are written without either.
        if (unfit != "a person without an actor")
            IpPeriodRecordFacts.Parse(facts.Kind, snapshot).Should().BeNull();
        IpPeriodRecordFacts.Parse(close.Kind, SnapshotOf(close)).Should().Be(close, "the same facts, fitting, are read");
        IpPeriodRecordFacts.Parse(paid.Kind, SnapshotOf(paid)).Should().Be(paid);
    }

    [Fact]
    public void AFactLeftOut_OrNoSnapshot_IsNotRead()
    {
        IpPeriodRecordFacts facts = Close(toWrite: ClosedAt), statement = Mistake(), change = Change(reason: null, toWrite: ClosedAt);
        foreach (var name in change.ToFactValues().Keys)
        {
            var without = change.ToFactValues().Where(f => f.Key != name).ToDictionary(f => f.Key, f => f.Value);
            IpPeriodRecordFacts.Parse(change.Kind, System.Text.Json.JsonSerializer.Serialize(new { facts = without })).Should().BeNull($"{name} is left out");
        }

        foreach (var name in statement.ToFactValues().Keys)
        {
            var without = statement.ToFactValues().Where(f => f.Key != name).ToDictionary(f => f.Key, f => f.Value);
            IpPeriodRecordFacts.Parse(statement.Kind, System.Text.Json.JsonSerializer.Serialize(new { facts = without })).Should().BeNull($"{name} is left out");
        }

        foreach (var name in facts.ToFactValues().Keys)
        {
            var without = facts.ToFactValues().Where(f => f.Key != name).ToDictionary(f => f.Key, f => f.Value);
            IpPeriodRecordFacts.Parse(facts.Kind, System.Text.Json.JsonSerializer.Serialize(new { facts = without })).Should().BeNull($"{name} is left out");
        }

        // Who decided before: both facts or neither.
        var after = DecidedBefore("PERSON", OtherPerson.ToString("D"));
        foreach (var (left, read) in new[]
                 {
                     (new[] { "priorActor" }, (IpPeriodRecordFacts?)null), (["priorDecidedBy"], null), (["priorActor", "priorDecidedBy"], DecidedBefore(null, null)),
                 })
        {
            var without = after.ToFactValues().Where(f => !left.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value);
            IpPeriodRecordFacts.Parse(after.Kind, System.Text.Json.JsonSerializer.Serialize(new { facts = without })).Should().Be(read);
        }

        foreach (var text in new[] { null, "", "not json", "{}", "{\"facts\":null}" })
            IpPeriodRecordFacts.Parse(facts.Kind, text).Should().BeNull();
        IpPeriodRecordFacts.Parse((IpPeriodRecordKind)99, SnapshotOf(TrueOutcome(toWrite: ClosedAt))).Should().BeNull("a kind this module does not know is none of the others");
    }

    [Fact]
    public void AnotherDecision_IsNoneOfThese()
    {
        IpPeriodRecordFacts.KindOf(DecisionActionCatalog.IpReinstateCode, IpReinstatementSamplesSnapshot()).Should().BeNull();
        foreach (var other in DecisionActionCatalog.IpRenewalActions)
            IpPeriodRecordFacts.KindOf(other.Code, "{\"facts\":{\"renewalId\":\"x\",\"outcome\":\"PAID\"}}").Should().BeNull(other.Code);

        static string IpReinstatementSamplesSnapshot() =>
            System.Text.Json.JsonSerializer.Serialize(new { facts = IpReinstatementSamples.Facts(Right, 4).ToFactValues() });
    }

    [Fact]
    public void TheFiveCodes_AreASetOfTheirOwn_JudgedByAPerson()
    {
        DecisionActionCatalog.IpPeriodCloseActions.Select(a => a.Code).Should().Equal(
            "ip-renewal-close-paid-other", "ip-renewal-close-not-payable", "ip-renewal-closed-by-mistake", "ip-renewal-true-outcome",
            "ip-renewal-decision-changed");
        foreach (var action in DecisionActionCatalog.IpPeriodCloseActions)
        {
            action.RecordClass.Should().Be(DecisionRecordClass.Judgement);
            action.Gate!.DeclaredTier.Should().Be(Sprk.Bff.Api.Services.Ai.PublicContracts.GateRiskTier.Tier2b);
            DecisionActionCatalog.TryGetIpRenewal(action.Code, out _).Should().BeFalse("the standing entry and the engine take renewal codes only");
            DecisionActionCatalog.TryGetIpReinstate(action.Code, out _).Should().BeFalse();
            DecisionActionCatalog.TryGet(action.Code, out _).Should().BeFalse();
            DecisionActionCatalog.TryGetIpPeriodClose(action.Code.ToUpperInvariant(), out _).Should().BeFalse("a code is never guessed");
        }

        DecisionActionCatalog.IpRenewalActions.Should().HaveCount(5);
        foreach (var renewal in DecisionActionCatalog.IpRenewalActions)
            DecisionActionCatalog.TryGetIpPeriodClose(renewal.Code, out _).Should().BeFalse();
    }
}
