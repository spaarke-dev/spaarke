using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.SystemAlerts;

/// <summary>
/// The rules of an alert row's life (admin-monitoring-list-r1 FR-03, FR-04, FR-11): one test per line of the state table in spec.md, for
/// raise and for resolve, and the moment the bell rings. Column names are written out, because they are the contract with the table.
/// </summary>
public sealed class SystemAlertStateTests
{
    private const string Hourly = "0 * * * *";
    private const string Daily = "0 6 * * *";

    private static readonly DateTimeOffset Now = new(2026, 3, 4, 7, 30, 0, TimeSpan.FromHours(2));
    private static readonly DateTime NowUtc = new(2026, 3, 4, 5, 30, 0, DateTimeKind.Utc);

    // ── Raise ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Raise_NoRow_CreatesAnOpenRowWithCounterOne()
    {
        var change = SystemAlertState.Raise(Problem(Daily), row: null, Now, 12, SystemAlertReason.RunFailed, "a1b2c3");

        change.IsCreate.Should().BeTrue();
        change.Columns.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_name"] = "Scheduled job keeps failing: Test Job",
            ["sprk_key"] = "jobs:failed:test-job",
            ["sprk_area"] = new OptionSetValue(100000000),
            ["sprk_severity"] = new OptionSetValue(100000001),
            ["sprk_whattodo"] = SystemAlertCode.JobsFailed.WhatToDo,
            ["sprk_alertstatus"] = new OptionSetValue(100000000),
            ["sprk_firstseen"] = NowUtc,
            ["sprk_lastseen"] = NowUtc,
            ["sprk_timesseen"] = 1,
            ["sprk_affected"] = 12,
            ["sprk_reasoncode"] = "run-failed",
            ["sprk_correlationid"] = "a1b2c3",
        });
        change.BellDue.Should().BeTrue("a daily job rings at the first failure");
    }

    [Theory]
    [InlineData(SystemAlertStatus.Closed)]
    [InlineData(null)]
    public void Raise_ClosedRow_StartsANewOpeningAndClearsHandledByAndNote(SystemAlertStatus? closedOrMissing)
    {
        var change = SystemAlertState.Raise(Problem(Daily), new(closedOrMissing, TimesSeen: 7), Now);

        change.IsCreate.Should().BeFalse();
        change.Columns["sprk_alertstatus"].Should().Be(new OptionSetValue(100000000));
        change.Columns["sprk_timesseen"].Should().Be(1);
        change.Columns["sprk_firstseen"].Should().Be(NowUtc);
        change.Columns["sprk_lastseen"].Should().Be(NowUtc);
        change.Columns["sprk_handledby"].Should().Be(DBNull.Value, "a C# null would leave the last opening's value");
        change.Columns["sprk_note"].Should().Be(DBNull.Value);
        change.Columns["sprk_name"].Should().Be("Scheduled job keeps failing: Test Job", "a text changed in a later release must reach the row");
        change.Columns.Values.Should().NotContainNulls("the conditional update skips a null instead of clearing the column");
        change.BellDue.Should().BeTrue("a new opening rings again");
    }

    [Fact]
    public void Raise_OpenRow_CountsOneMoreAndDescribesTheLatestOccurrenceOnly()
    {
        var change = SystemAlertState.Raise(Problem(Daily), new(SystemAlertStatus.Open, TimesSeen: 1), Now, 3, SystemAlertReason.RunFailed);

        change.IsCreate.Should().BeFalse();
        change.Columns.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_timesseen"] = 2,
            ["sprk_lastseen"] = NowUtc,
            ["sprk_affected"] = 3,
            ["sprk_reasoncode"] = "run-failed",
            ["sprk_correlationid"] = DBNull.Value,
        });
        change.BellDue.Should().BeFalse("this opening rang at its first failure");
    }

    [Fact]
    public void Raise_AcknowledgedRow_CountsOneMoreAndKeepsTheStatus()
    {
        var change = SystemAlertState.Raise(Problem(Hourly), new(SystemAlertStatus.Acknowledged, TimesSeen: 1), Now);

        change.IsCreate.Should().BeFalse();
        change.Columns["sprk_timesseen"].Should().Be(2);
        change.Columns["sprk_lastseen"].Should().Be(NowUtc);
        change.Columns.Keys.Should().NotContain(["sprk_alertstatus", "sprk_firstseen", "sprk_handledby", "sprk_note"]);
        change.BellDue.Should().BeFalse("the second failure rings only while the row is Open");
    }

    // ── Resolve ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolve_NoRow_WritesNothing() =>
        SystemAlertState.Resolve(row: null).Should().BeNull();

    [Fact]
    public void Resolve_ClosedRow_WritesNothing() =>
        SystemAlertState.Resolve(new(SystemAlertStatus.Closed, TimesSeen: 4)).Should().BeNull();

    [Fact]
    public void Resolve_OpenRow_WritesClosedAndNothingElse() =>
        AssertCloses(SystemAlertState.Resolve(new(SystemAlertStatus.Open, TimesSeen: 4)));

    [Fact]
    public void Resolve_AcknowledgedRow_WritesClosedAndNothingElse() =>
        AssertCloses(SystemAlertState.Resolve(new(SystemAlertStatus.Acknowledged, TimesSeen: 4)));

    // ── Bell ────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Hourly, 2)]
    [InlineData("*/15 * * * *", 2)]
    [InlineData("0 */15 * * * *", 2)]
    [InlineData(Daily, 1)]
    [InlineData("0 6 * * 1", 1)]
    [InlineData("0 0 31 2 *", 1)]
    [InlineData("not a schedule", 1)]
    [InlineData("", 1)]
    public void BellThreshold_JobSchedule_IsTwoOnlyWhenItRunsMoreOftenThanDaily(string schedule, int expected) =>
        SystemAlertState.BellThreshold(SystemAlertSeverity.Warning, Job(schedule)).Should().Be(expected);

    [Fact]
    public void BellThreshold_OtherProducer_IsOne() =>
        SystemAlertState.BellThreshold(SystemAlertSeverity.Critical, AlertSubject.Queue("sdap-jobs", ["sdap-jobs"])).Should().Be(1);

    [Theory]
    [InlineData(Hourly)]
    [InlineData(Daily)]
    public void BellThreshold_Information_NeverRings(string schedule) =>
        SystemAlertState.BellThreshold(SystemAlertSeverity.Information, Job(schedule)).Should().BeNull();

    [Fact]
    public void Raise_HourlyJob_RingsAtTheSecondFailureOnly()
    {
        var problem = Problem(Hourly);

        SystemAlertState.Raise(problem, row: null, Now).BellDue.Should().BeFalse();
        SystemAlertState.Raise(problem, new(SystemAlertStatus.Open, TimesSeen: 1), Now).BellDue.Should().BeTrue();
        SystemAlertState.Raise(problem, new(SystemAlertStatus.Open, TimesSeen: 2), Now).BellDue.Should().BeFalse();
    }

    // ── No free text ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Raise_TextInsteadOfACorrelationId_IsNotWritten() =>
        SystemAlertState.Raise(Problem(Daily), row: null, Now, correlationId: "Could not open the file")
            .Columns.Should().NotContainKey("sprk_correlationid");

    private static void AssertCloses(SystemAlertChange? change)
    {
        change!.IsCreate.Should().BeFalse();
        change.BellDue.Should().BeFalse();
        change.Columns.Should().ContainSingle().Which.Should()
            .Be(new KeyValuePair<string, object>("sprk_alertstatus", new OptionSetValue(100000002)));
    }

    private static SystemAlertProblem Problem(string schedule) => SystemAlertProblem.For(SystemAlertCode.JobsFailed, Job(schedule))!;

    private static AlertSubject? Job(string schedule) =>
        AlertSubject.Job(new BackgroundJobDefinition("test-job", "Test Job", "Test", true, schedule, null));
}
