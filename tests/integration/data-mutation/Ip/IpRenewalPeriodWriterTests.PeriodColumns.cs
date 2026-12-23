// spaarke-ip-module-r1 task 064: the period's due date, grace end, periods covered, right, design item and period number are writer-only;
// W3 still writes them.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

public sealed partial class IpRenewalPeriodWriterTests
{
    [Fact]
    public async Task W3WritesTheWriterOnlyPeriodColumns_OnCreateAndOnAnUpdateOfAnOpenRow()
    {
        var first = IpRenewalSamples.Period(4, through: 6);
        (await Writer().WriteFreshAsync(first, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        var row = _renewals[IdOf(4)];
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(first.DueDate.ToDateTime(TimeOnly.MinValue));
        row.GetAttributeValue<DateTime>("sprk_graceperiodend").Should().Be(first.GraceEnd!.Value.ToDateTime(TimeOnly.MinValue));
        row.GetAttributeValue<int>("sprk_periodscovered").Should().Be(3);
        row.GetAttributeValue<int>("sprk_periodnumber").Should().Be(4);
        row.GetAttributeValue<EntityReference>("sprk_rightid").Id.Should().Be(Right);
        // A design item period is not yet written (design_item_unsupported): the column is one of W3's own.
        IpRenewalPeriodWriter.EngineColumns.Should().Contain("sprk_designitemid");

        var moved = IpRenewalSamples.Period(4, through: 5, due: new NodaTime.LocalDate(2026, 9, 1));
        (await Writer().WriteFreshAsync(moved, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);

        row = _renewals[IdOf(4)];
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 9, 1));
        row.GetAttributeValue<DateTime>("sprk_graceperiodend").Should().Be(moved.GraceEnd!.Value.ToDateTime(TimeOnly.MinValue));
        row.GetAttributeValue<int>("sprk_periodscovered").Should().Be(2);
    }
}
