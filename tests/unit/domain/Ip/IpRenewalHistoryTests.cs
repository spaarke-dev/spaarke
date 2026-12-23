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
        "ours, its right cleared", "ours, at another id",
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
            _ => (intact with { Id = Guid.NewGuid() }, IpRenewalRowKind.IdMismatch),
        };

        // Beside a row that counts and a person's: one is enough.
        Unreadable(Right, Row(3, IpFactCodes.OutcomePaid), row, Row(8) with { CreatedBy = Person })
            .Should().Equal(new IpRenewalUnreadableRow(row.Id, reason));
        IpRenewalHistory.IsUnreadable(reason).Should().BeTrue();
        IpRenewalHistory.CountedPeriod(row, Me).Should().BeNull();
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

        foreach (var row in new[] { persons, withPerson })
        {
            var history = Readable(row, Row(3));
            history.Series(null).Select(t => t.Period).Should().Equal(3);
            history.PersonRowsWithApplication.Should().BeEmpty();
        }

        foreach (var row in new[] { withApplication, withUs })
        {
            var history = Readable(row, Row(3));
            history.Series(null).Select(t => t.Period).Should().Equal(3);
            history.PersonRowsWithApplication.Should().Equal(row.Id);
        }

        IpRenewalSamples.Judge([withApplication, Row(5) with { PeriodNumber = 9 }], Right, Me).PersonRowsWithApplication
            .Should().Equal([withApplication.Id], "an unreadable history carries them too");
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

        FluentActions.Invoking(() => IpRenewalHistory.Judge([persons], Right, Me, none)).Should().Throw<InvalidOperationException>("the creator's kind is unknown");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([persons with { CreatedOnBehalfBy = App }], Right, Me,
            new Dictionary<Guid, IpRenewalCreatorKind> { [Person] = IpRenewalCreatorKind.Person })).Should().Throw<InvalidOperationException>("nor the other user's");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([Row(4) with { CreatedBy = null }], Right, Me, none)).Should().Throw<InvalidOperationException>("no creator");
        FluentActions.Invoking(() => IpRenewalHistory.Judge([Row(4)], Right, Guid.Empty, none)).Should().Throw<InvalidOperationException>("no identity");
        IpRenewalHistory.CountedPeriod(Row(4) with { CreatedBy = Guid.Empty }, Guid.Empty).Should().BeNull();
    }
}
