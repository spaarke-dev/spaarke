using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: the one judgement of a right's renewal history (<see cref="IpRenewalHistory"/>): what each row is, for which rights a row
/// is judged, and what a readable history answers. The readers over the same rows: <c>IpRenewalHistoryReadersTests</c>. Domain-logic tests
/// (ADR-038): no mocks, no I/O.
/// </summary>
public class IpRenewalHistoryTests
{
    private static readonly Guid Right = IpRenewalSamples.Right;
    private static readonly Guid Other = Guid.Parse("06300000-0000-4000-8000-0000000000a2");
    private static readonly Guid Item = Guid.Parse("06300000-0000-4000-8000-0000000000b1");
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;
    private static readonly Guid App = IpRenewalSamples.OtherApplication;
    private static readonly Guid Missing = IpRenewalSamples.MissingUser;

    private static IpRenewalRow Row(int period, long? outcome = null, Guid? item = null, int? covered = null) => new()
    {
        Id = IpRenewalRowId.RowIdOf(Right, item, period),
        CreatedBy = Me,
        RightId = Right,
        DesignItemId = item,
        PeriodNumber = period,
        PeriodsCovered = covered,
        Outcome = outcome,
    };

    private static IpRenewalJudgedHistory<IpRenewalRow>.Readable Readable(params IpRenewalRow[] rows) =>
        IpRenewalSamples.Judge(rows, Right, Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>().Subject;

    private static IReadOnlyList<IpRenewalUnreadableRow> Unreadable(Guid right, params IpRenewalRow[] rows) =>
        IpRenewalSamples.Judge(rows, right, Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Unreadable>().Subject.Rows;

    public static TheoryData<string> UnreadableKinds => new()
    {
        "another application's, at a computed id", "another application's, at another id", "another application's, on behalf of a person",
        "ours, on behalf of a person", "ours, on our own behalf", "ours, moved to another right", "ours, moved here from another right",
        "ours, its design item set", "ours, its period number changed", "ours, its period number cleared", "ours, past the last period",
        "ours, its right cleared", "ours, its outcome not a known value", "a creator that is not found", "ours, at another id",
    };

    [Theory]
    [MemberData(nameof(UnreadableKinds))]
    public void ARowThatCannotBePlaced_MakesTheHistoryUnreadable_AndIsNamedWithItsReason(string kind)
    {
        var intact = Row(4);
        var (row, reason) = kind switch
        {
            "another application's, at a computed id" => (intact with { CreatedBy = App }, IpRenewalRowKind.OtherApplication),
            "another application's, at another id" => (intact with { CreatedBy = App, Id = Guid.NewGuid() }, IpRenewalRowKind.OtherApplication),
            "another application's, on behalf of a person" => (intact with { CreatedBy = App, CreatedOnBehalfBy = Person }, IpRenewalRowKind.ApplicationOnBehalfOf),
            "ours, on behalf of a person" => (intact with { CreatedOnBehalfBy = Person }, IpRenewalRowKind.ApplicationOnBehalfOf),
            "ours, on our own behalf" => (intact with { CreatedOnBehalfBy = Me }, IpRenewalRowKind.ApplicationOnBehalfOf),
            "ours, moved to another right" => (intact with { RightId = Other }, IpRenewalRowKind.IdMismatch),
            "ours, moved here from another right" => (intact with { Id = IpRenewalRowId.RowIdOf(Other, null, 4) }, IpRenewalRowKind.IdMismatch),
            "ours, its design item set" => (intact with { DesignItemId = Item }, IpRenewalRowKind.IdMismatch),
            "ours, its period number changed" => (intact with { PeriodNumber = 9 }, IpRenewalRowKind.IdMismatch),
            "ours, its period number cleared" => (intact with { PeriodNumber = null }, IpRenewalRowKind.IdMismatch),
            "ours, past the last period" => (Row(IpRenewalRowId.MaxPeriod + 1), IpRenewalRowKind.IdMismatch),
            "ours, its right cleared" => (intact with { RightId = null }, IpRenewalRowKind.IdMismatch),
            "ours, its outcome not a known value" => (intact with { Outcome = 100000007 }, IpRenewalRowKind.UnknownOutcome),
            "a creator that is not found" => (intact with { CreatedBy = Missing }, IpRenewalRowKind.CreatorNotFound),
            _ => (intact with { Id = Guid.NewGuid() }, IpRenewalRowKind.IdMismatch),
        };

        // Beside a row that counts and a person's: one is enough.
        Unreadable(Right, Row(3, IpFactCodes.OutcomePaid), row, Row(8) with { CreatedBy = Person })
            .Should().Equal(new IpRenewalUnreadableRow(row.Id, reason));
        IpRenewalHistory.IsUnreadable(reason).Should().BeTrue();
        IpRenewalHistory.CountedPeriod(row, Me).Should().BeNull();
    }

    /// <summary>The option values of <c>sprk_outcome</c> (<c>scripts/Set-IpRenewalSchema.ps1</c>, seven labels from 100000000), and none.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(100000000L)] // Paid
    [InlineData(100000001L)] // Paid by another channel
    [InlineData(100000002L)] // Not payable
    [InlineData(100000003L)] // Abandoned
    [InlineData(100000004L)] // Cancelled
    [InlineData(100000005L)] // On hold
    [InlineData(100000006L)] // Not paid
    public void ARowWithAKnownOutcome_Counts(long? outcome)
    {
        Readable(Row(4, outcome)).Series(null).Should().ContainSingle().Which.Period.Should().Be(4);
        IpRenewalHistory.CountedPeriod(Row(4, outcome), Me).Should().Be(4);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(99999999L)]
    [InlineData(100000007L)]
    [InlineData(659490000L)]
    public void ARowWithAnyOtherOutcome_IsUnreadable_AndGivesNoPeriod(long outcome)
    {
        Unreadable(Right, Row(4, outcome)).Should().Equal(new IpRenewalUnreadableRow(Row(4).Id, IpRenewalRowKind.UnknownOutcome));
        IpRenewalHistory.CountedPeriod(Row(4, outcome), Me).Should().BeNull();
    }

    [Fact]
    public void AnUnknownOutcome_OnARowThatDoesNotCountAnyway_ChangesNothing()
    {
        Readable(Row(4, 100000007) with { CreatedBy = Person }).Series(null).Should().BeEmpty("a person's row stays ignored");
        Unreadable(Right, Row(4, 100000007) with { PeriodNumber = 9 }).Should().ContainSingle().Which.Reason.Should().Be(IpRenewalRowKind.IdMismatch);
    }

    [Fact]
    public void AHistory_NamesEveryRowThatCannotBeRead()
    {
        var renumbered = Row(4) with { PeriodNumber = 9 };
        var anothers = Row(5) with { CreatedBy = App };

        Unreadable(Right, renumbered, Row(3), anothers).Should().Equal(
            new IpRenewalUnreadableRow(renumbered.Id, IpRenewalRowKind.IdMismatch), new IpRenewalUnreadableRow(anothers.Id, IpRenewalRowKind.OtherApplication));
    }

    [Fact]
    public void AnEmptyHistory_AndTheApplicationsIntactRows_AreReadable()
    {
        Readable().Series(null).Should().BeEmpty();
        var rows = new[] { Row(3, IpFactCodes.OutcomePaid, covered: 2), Row(5), Row(7, item: Item), Row(IpRenewalRowId.MaxPeriod, item: Item) };

        var history = Readable(rows);

        history.Series(null).Select(t => t.Period).Should().Equal(3, 5);
        history.Series(Item).Select(t => t.Period).Should().Equal(7, IpRenewalRowId.MaxPeriod);
        history.Series(Guid.NewGuid()).Should().BeEmpty();
        history.PersonRowsWithApplication.Should().BeEmpty();
        rows.Should().OnlyContain(r => IpRenewalHistory.KindOf(r, Me, new Dictionary<Guid, IpRenewalCreatorKind>()) == IpRenewalRowKind.Counts);
    }

    [Fact]
    public void TheHistoryQuestions_AnswerForOneSeriesOnly()
    {
        var history = Readable(Row(3, IpFactCodes.OutcomePaid, covered: 2), Row(5), Row(7, IpFactCodes.OutcomePaid, Item), Row(8, item: Item));

        IpRenewalHistory.LastRecordedPeriod(history, null).Should().Be(4);
        IpRenewalHistory.LastPaid(history, null, _ => null)!.Value.Period.Should().Be(4);
        IpRenewalHistory.OpenPeriod(history, null).Should().Be(5);
        IpRenewalHistory.LastRecordedPeriod(history, Item).Should().Be(7);
        IpRenewalHistory.LastPaid(history, Item, _ => null)!.Value.Period.Should().Be(7);
        IpRenewalHistory.OpenPeriod(history, Item).Should().Be(8);
    }

    [Fact]
    public void WithTwoOpenPeriods_TheLowestIsTheOpenOne_WhateverTheOrderOfTheRows()
    {
        IpRenewalHistory.OpenPeriod(Readable(Row(7), Row(5, IpFactCodes.OutcomeOnHold), Row(9)), null).Should().Be(5);
        IpRenewalHistory.OpenPeriod(Readable(Row(5), Row(7)), null).Should().Be(5);
    }

    /// <summary>One open row, and the lapsed period of the right's reinstatement: null when the right has none, or its record states that none was found.</summary>
    [Theory]
    [InlineData(4, null, false, 5, null)] // below it
    [InlineData(5, null, false, 5, null)] // at it
    [InlineData(6, null, false, 5, 6)]    // above it
    [InlineData(4, 2, false, 5, null)]    // a block that ends at it
    [InlineData(4, 3, false, 5, 4)]       // a block that ends above it
    [InlineData(5, null, true, 5, 5)]     // a design item's row at it
    [InlineData(4, null, true, 5, 4)]     // and below it
    [InlineData(5, null, false, null, 5)] // no lapsed period
    public void AnOpenRowUpToTheLapsedPeriod_IsNotOpen_UnlessItHasADesignItem(int period, int? covered, bool ofItem, int? lapsedPeriod, int? open)
    {
        var item = ofItem ? Item : (Guid?)null;
        foreach (var outcome in new long?[] { null, IpFactCodes.OutcomeOnHold })
        {
            var history = IpRenewalSamples.Judge([Row(period, outcome, item, covered)], Right, Me, lapsedPeriod)
                .Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>().Subject;

            IpRenewalHistory.OpenPeriod(history, item).Should().Be(open);
            history.Series(item).Should().ContainSingle("the row stays in the history").Which.Period.Should().Be(period);
        }
    }

    [Fact]
    public void AReinstatement_LeavesTheNextOpenPeriod_AndTheLastRecordedAndLastPaidPeriodAsTheyWere()
    {
        IpRenewalRow[] rows = [Row(2, IpFactCodes.OutcomePaid, covered: 2), Row(4, IpFactCodes.OutcomeAbandoned), Row(5), Row(6)];
        var with = (IpRenewalJudgedHistory<IpRenewalRow>.Readable)IpRenewalSamples.Judge(rows, Right, Me, lapsedPeriod: 5);
        var without = Readable(rows);

        (IpRenewalHistory.OpenPeriod(without, null), IpRenewalHistory.OpenPeriod(with, null)).Should().Be((5, 6));
        foreach (var history in new[] { with, without })
        {
            IpRenewalHistory.LastRecordedPeriod(history, null).Should().Be(4);
            IpRenewalHistory.LastPaid(history, null, _ => null)!.Value.Period.Should().Be(3);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARowAPersonCreated_IsIgnored_AtAComputedIdOrElsewhere_AndOneWithAnApplicationIsReported(bool computedId)
    {
        var persons = Row(4, IpFactCodes.OutcomePaid) with { CreatedBy = Person, PeriodNumber = 9 };
        persons = computedId ? persons : persons with { Id = Guid.NewGuid() };
        var withPerson = persons with { CreatedOnBehalfBy = Guid.NewGuid() };
        var withApplication = persons with { CreatedOnBehalfBy = App };
        var withUs = persons with { CreatedOnBehalfBy = Me };
        var withMissing = persons with { CreatedOnBehalfBy = Missing };

        foreach (var row in new[] { persons, withPerson })
        {
            var history = Readable(row, Row(3));
            history.Series(null).Select(t => t.Period).Should().Equal(3);
            history.PersonRowsWithApplication.Should().BeEmpty();
        }

        foreach (var row in new[] { withApplication, withUs, withMissing })
        {
            var history = Readable(row, Row(3));
            history.Series(null).Select(t => t.Period).Should().Equal(3);
            history.PersonRowsWithApplication.Should().Equal(new IpRenewalPersonRow(
                row.Id, row == withMissing ? IpRenewalCreatorKind.NotKnown : IpRenewalCreatorKind.Application));
        }

        IpRenewalSamples.Judge([withApplication, Row(5) with { PeriodNumber = 9 }], Right, Me).PersonRowsWithApplication
            .Should().Equal([new IpRenewalPersonRow(withApplication.Id, IpRenewalCreatorKind.Application)], "an unreadable history carries them too");
    }

    [Fact]
    public void AMovedRow_IsJudgedForTheRightItNamesAndTheRightItCameFrom_AndForNoOther()
    {
        var moved = Row(4) with { RightId = Other };

        Unreadable(Right, moved).Should().ContainSingle();
        Unreadable(Other, moved).Should().ContainSingle();
        IpRenewalSamples.Judge([moved], Guid.NewGuid(), Me).Should().BeOfType<IpRenewalJudgedHistory<IpRenewalRow>.Readable>();
    }

    [Fact]
    public void WhatIsNotKnown_Throws_AndIsNeverAnAnswer()
    {
        var none = new Dictionary<Guid, IpRenewalCreatorKind>();
        var persons = Row(4) with { CreatedBy = Person };

        FluentActions.Invoking(() => IpRenewalHistory.Judge([persons], Right, Me, none, null)).Should().Throw<InvalidOperationException>("the creator's kind is unknown");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([persons with { CreatedOnBehalfBy = App }], Right, Me,
            new Dictionary<Guid, IpRenewalCreatorKind> { [Person] = IpRenewalCreatorKind.Person }, null)).Should().Throw<InvalidOperationException>("nor the other user's");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([Row(4) with { CreatedBy = null }], Right, Me, none, null)).Should().Throw<InvalidOperationException>("no creator");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([Row(4)], Right, Guid.Empty, none, null)).Should().Throw<InvalidOperationException>("no identity");
        IpRenewalHistory.CountedPeriod(Row(4) with { CreatedBy = Guid.Empty }, Guid.Empty).Should().BeNull();
    }
}
