using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1: one person's rights on the renewal rows of a right, as a route asks them (<see cref="IpRenewalReadRights.HeldAsync"/>,
/// <see cref="IpRenewalReadRights.MayWriteAsync"/>). The questions of the fact document have their tests in <c>IpFactSourceRenewalRightsTests</c>, and each route has
/// its own.
/// </summary>
/// <remarks>Over the in-memory Dataverse boundary and the access probe double (ADR-038).</remarks>
public class IpRenewalReadRightsTests
{
    private const string RowSet = "sprk_iprenewals", Outcome = "sprk_outcome";
    private static readonly Guid Caller = IpFactsScenario.CallerSystemUser, Right = IpFactsScenario.Open;
    private static readonly Guid Row = IpRenewalHistoryCases.Row(Right, 4).Id, Other = IpRenewalHistoryCases.Row(Right, 5).Id;

    private readonly IpFactsScenario _scenario = new();
    private readonly CallerRecordAccessProbeDouble _probe;
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalReadRightsTests> _log = new();

    public IpRenewalReadRightsTests()
    {
        foreach (var row in new[] { IpRenewalHistoryCases.Row(Right, 4), IpRenewalHistoryCases.Row(Right, 5) })
            _scenario.World.Add("sprk_iprenewal", row.Id, [.. row.Attributes.Select(a => (a.Key, (object?)a.Value))]);
        _probe = _scenario.Insider();
        foreach (var row in new[] { Row, Other })
            _probe.AnswerAppOnly(Caller, RowSet, row, AccessRights.Read | AccessRights.Write);
    }

    private IpRenewalReadRights Rights() => new(Caller, _probe, _scenario.World.Entities.Object, IpFactSource.RenewalColumns, _log, "[TEST]");

    [Theory(DisplayName = "Renewal routes: with every right yes; without one of them, or without an answer to one, no")]
    [InlineData("everything", true, true)]
    [InlineData("no Read on the table", false, false)]
    [InlineData("no answer about the table", false, false)]
    [InlineData("no Read on another row", false, false)]
    [InlineData("no answer about another row", false, false)]
    [InlineData("a field-secured column", false, false)]
    [InlineData("a field-secured column they may read", true, true)]
    [InlineData("no answer about the columns", false, false)]
    [InlineData("no Write on the row", true, false)]
    [InlineData("no Write on another row", true, true)]
    [InlineData("Write without Read on the row", false, false)]
    public async Task EachRight_IsNeeded(string with, bool reads, bool changes)
    {
        switch (with)
        {
            case "no Read on the table": _probe.AppOnlyHeldPrivileges[(Caller, IpFactsScenario.ReadRenewals)] = false; break;
            case "no answer about the table": _probe.PrivilegeUnansweredAppOnly(Caller, IpFactsScenario.ReadRenewals); break;
            case "no Read on another row": _probe.AnswerAppOnly(Caller, RowSet, Other, AccessRights.None); break;
            case "no answer about another row": _probe.AnswerAppOnly(Caller, RowSet, Other, null); break;
            case "a field-secured column": _scenario.World.SecuredRenewalColumns.Add(Outcome); break;
            case "a field-secured column they may read":
                _scenario.World.SecuredRenewalColumns.Add(Outcome);
                _scenario.World.ColumnGrants.Add((Caller, "sprk_iprenewal", Outcome, false));
                break;
            case "no answer about the columns":
                _scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("scripted"));
                break;
            case "no Write on the row": _probe.AnswerAppOnly(Caller, RowSet, Row, AccessRights.Read); break;
            case "no Write on another row": _probe.AnswerAppOnly(Caller, RowSet, Other, AccessRights.Read); break;
            case "Write without Read on the row": _probe.AnswerAppOnly(Caller, RowSet, Row, AccessRights.Write); break;
        }

        (await Rights().HeldAsync(Right, changes: null, CancellationToken.None)).Should().Be(reads);
        (await Rights().HeldAsync(Right, changes: Row, CancellationToken.None)).Should().Be(changes);
        _log.Messages.Should().NotContain(m => m.Contains("scripted", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Renewal routes: a right without rows needs Read on the table and the columns all the same, and no row is asked about")]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(null, true, false)]
    [InlineData(true, false, false)]
    public async Task ARightWithoutRows_HasItsQuestionsToo(bool? table, bool columns, bool held)
    {
        _probe.AppOnlyHeldPrivileges[(Caller, IpFactsScenario.ReadRenewals)] = table;
        if (!columns)
            _scenario.World.SecuredRenewalColumns.Add(Outcome);
        _probe.AppOnlyCalls.Clear();

        (await Rights().HeldAsync(IpFactsScenario.ReadableTarget, changes: null, CancellationToken.None)).Should().Be(held);

        _probe.AppOnlyCalls.Should().BeEmpty();
        _probe.AppOnlyPrivilegeCalls.Should().Equal((Caller, IpFactsScenario.ReadRenewals));
    }

    [Theory(DisplayName = "Renewal routes: Write on the row is asked again each time, and no answer is no")]
    [InlineData(AccessRights.Read | AccessRights.Write, true)]
    [InlineData(AccessRights.Read, false)]
    [InlineData(null, false)]
    public async Task WriteNow_IsAskedEachTime(AccessRights? held, bool may)
    {
        var rights = Rights();
        (await rights.MayWriteAsync(Row, CancellationToken.None)).Should().BeTrue();
        _probe.AnswerAppOnly(Caller, RowSet, Row, held);

        (await rights.MayWriteAsync(Row, CancellationToken.None)).Should().Be(may);
        _probe.AppOnlyCalls.Should().Equal((Caller, RowSet, Row), (Caller, RowSet, Row));
    }

    [Fact(DisplayName = "Renewal routes: a request the caller cancels is cancelled, not refused")]
    public async Task ACancellation_IsACancellation()
    {
        using var cancel = new CancellationTokenSource();
        _scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) =>
            {
                cancel.Cancel();
                return Task.FromException<IReadOnlyDictionary<string, ColumnMetadata>>(new OperationCanceledException(ct));
            });

        var asked = () => Rights().HeldAsync(Right, changes: null, cancel.Token);

        await asked.Should().ThrowAsync<OperationCanceledException>();
    }
}
