using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// The engine's one read of IP's own renewal row (<see cref="IpRenewalRowReader"/>) trusts the rows IP's history counts
/// (<see cref="IpRenewalHistory.CountedPeriod"/>), over a Dataverse that returns only the columns asked for.
/// </summary>
public sealed class IpRenewalRowReaderTests
{
    private static readonly Guid App = Guid.Parse("0a5f3c51-6f0e-4a53-9a43-2f6f8b1d7c01");
    private static readonly Guid Right = Guid.Parse("7d0c9f2e-3b1a-4c8d-8e55-61c2a4b9d302");
    private const int Period = 4;

    [Fact]
    public async Task ARowWithNoOutcomeYet_IsFound() =>
        (await ReadAsync(Row(outcome: null))).Should().Be(new IpRenewalRowRead(IpRenewalRowState.Found));

    [Fact]
    public async Task ARowWithAKnownOutcome_IsFound_WithIt() =>
        (await ReadAsync(Row((int)IpFactCodes.OutcomePaid))).Should().Be(new IpRenewalRowRead(IpRenewalRowState.Found, IpFactCodes.OutcomePaid));

    [Fact]
    public async Task ARowWithAnUnknownOutcome_IsUntrusted_AndGivesNoValue() =>
        (await ReadAsync(Row(outcome: 1))).Should().Be(new IpRenewalRowRead(IpRenewalRowState.Untrusted));

    [Fact]
    public async Task ARowThatStoresAnotherPeriod_IsUntrusted() =>
        (await ReadAsync(Row(outcome: null, storedPeriod: Period + 1))).Should().Be(new IpRenewalRowRead(IpRenewalRowState.Untrusted));

    private static Entity Row(int? outcome, int storedPeriod = Period)
    {
        var row = new Entity(IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(Right, designItemId: null, Period))
        {
            ["createdby"] = new EntityReference("systemuser", App),
            ["sprk_rightid"] = new EntityReference("sprk_ipright", Right),
            ["sprk_periodnumber"] = storedPeriod,
        };
        if (outcome is { } value)
            row["sprk_outcome"] = new OptionSetValue(value);
        return row;
    }

    private static Task<IpRenewalRowRead> ReadAsync(Entity row)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => QueriedColumns.Of(query, new EntityCollection([row])));
        return IpRenewalRowReader.ReadAsync(dataverse.Object, Right, Period, App, CancellationToken.None);
    }
}
