using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// What a run of <c>system-alert-sweep</c> writes about the daily renewal check (admin-monitoring-list-r1 FR-24; spaarke-rules-engine-r1 task 405m), with the real question of the
/// check over an in-memory table. When the check is late has its own tests (<c>RenewalCheckLatenessTests</c>).
/// </summary>
public sealed class RulesDailyCheckAlertTests
{
    private const int Open = 100000000;
    private const int Closed = 100000002;

    private static readonly SystemAlertCode NotFinished = SystemAlertCode.RulesRenewalCheckNotFinished;
    private static readonly SystemAlertCode Look = SystemAlertCode.RulesRenewalCheckLook;
    private static readonly SystemAlertCode Unassigned = SystemAlertCode.RulesRenewalFindingsUnassigned;

    private readonly HeldEmailSweepBed _bed = new();

    [Fact]
    public async Task ALateCheck_OpensItsRow_AndACheckInTimeClosesIt()
    {
        _bed.RenewalCheck.Raises();

        (await _bed.RunAsync()).Success.Should().BeTrue();

        var row = Row(NotFinished)!;
        StatusOf(row).Should().Be(Open);
        row.GetAttributeValue<OptionSetValue>(SystemAlertColumns.Severity).Value.Should().Be((int)SystemAlertSeverity.Critical);
        row.GetAttributeValue<int?>(SystemAlertColumns.Affected).Should().BeNull();
        row.GetAttributeValue<string>(SystemAlertColumns.CorrelationId).Should().BeNull();

        _bed.RenewalCheck.Ended(_bed.Time.GetUtcNow());
        (await _bed.RunAsync()).Success.Should().BeTrue();
        StatusOf(Row(NotFinished)!).Should().Be(Closed);
    }

    /// <summary>A run asks again each 15 minutes, so a repeat counts on the same row.</summary>
    [Fact]
    public async Task ACheckThatStaysLate_CountsOnItsRow()
    {
        _bed.RenewalCheck.Raises();
        await _bed.RunAsync();
        await _bed.RunAsync();

        Row(NotFinished)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(2);
    }

    /// <summary>
    /// An application that just started, by itself or beside another one, does not know yet whether the check is late: an open row stays as it is, and no row is made. A complete pass
    /// is an answer at once.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnApplicationThatJustStarted_LeavesTheRow_UntilItKnows(bool wasOpen)
    {
        _bed.RenewalCheck.Raises();
        if (wasOpen)
            await _bed.RunAsync();
        var writes = _bed.Rows.Writes.Count;
        _bed.RenewalCheck.RunsFor = TimeSpan.FromMinutes(5);

        (await _bed.RunAsync()).Success.Should().BeTrue();

        _bed.Rows.Writes.Should().HaveCount(writes);
        if (wasOpen)
            (StatusOf(Row(NotFinished)!), Row(NotFinished)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, 1));
        else
            Row(NotFinished).Should().BeNull();

        _bed.RenewalCheck.Ended(_bed.Time.GetUtcNow());
        await _bed.RunAsync();
        (Row(NotFinished) is { } row ? StatusOf(row) : null).Should().Be(wasOpen ? Closed : null);
    }

    /// <summary>A try that began says nothing about its end: it opens no row and closes none, also when the run state it began with was replaced or gone.</summary>
    [Theory]
    [InlineData(true, "there")]
    [InlineData(true, "replaced")]
    [InlineData(true, "gone")]
    [InlineData(false, "there")]
    [InlineData(false, "gone")]
    public async Task ANewTry_LeavesTheRow_UntilItsPassEnds(bool wasOpen, string runState)
    {
        _bed.RenewalCheck.Raises();
        var now = _bed.Time.GetUtcNow();
        if (runState != "gone")
            _bed.RenewalCheck.Ended(now.AddHours(-27));
        if (runState == "replaced")
            _bed.RenewalCheck.Table.Change(RenewalCheckColumns.RunStateId, RenewalCheckWorld.Person);
        if (wasOpen)
            await _bed.RunAsync();
        var writes = _bed.Rows.Writes.Count;
        _bed.RenewalCheck.Began(now);

        (await _bed.RunAsync()).Success.Should().BeTrue();

        _bed.Rows.Writes.Should().HaveCount(writes);
        (Row(NotFinished) is { } row ? StatusOf(row) : null).Should().Be(wasOpen ? Open : null);

        _bed.RenewalCheck.Ended(now);
        await _bed.RunAsync();
        (Row(NotFinished) is { } after ? StatusOf(after) : null).Should().Be(wasOpen ? Closed : null);
    }

    [Fact]
    public async Task AFirstTryOlderThanTwentySixHours_OpensTheRow()
    {
        _bed.RenewalCheck.Raises();
        _bed.RenewalCheck.Began(_bed.Time.GetUtcNow().AddHours(-26).AddMinutes(-1));

        await _bed.RunAsync();

        StatusOf(Row(NotFinished)!).Should().Be(Open);
    }

    /// <summary>Two instances ask in turn: the one that runs for longer counts on the row, the new one does not touch it.</summary>
    [Fact]
    public async Task ASecondInstanceThatJustStarted_DoesNotCloseTheRowOfTheFirst()
    {
        _bed.RenewalCheck.Raises();
        foreach (var hours in new[] { 2, 0, 2, 0 })
        {
            _bed.RenewalCheck.RunsFor = TimeSpan.FromHours(hours);
            await _bed.RunAsync();
            StatusOf(Row(NotFinished)!).Should().Be(Open);
        }

        Row(NotFinished)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(2);
    }

    /// <summary>What cannot be read changes no row, stops no other source, and makes the run fail.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReadThatFails_LeavesTheRow_AndTheOtherSourcesAreRead(bool wasOpen)
    {
        _bed.RenewalCheck.Raises();
        if (wasOpen)
            await _bed.RunAsync();
        _bed.RenewalCheck.Table.ReadFaultOf = () => new TimeoutException();
        _bed.Hold("message-1");

        var result = await _bed.RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("1 of 4 sources could not be read.");
        if (wasOpen)
            (StatusOf(Row(NotFinished)!), Row(NotFinished)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen)).Should().Be((Open, 1));
        else
            Row(NotFinished).Should().BeNull();
        StatusOf(Row(SystemAlertCode.CommunicationsHeld)!).Should().Be(Open);
    }

    /// <summary>While the check raises no findings its own passes close nothing, so the run does, except for the row that a person closes.</summary>
    [Theory]
    [InlineData("Raise", false, Closed)]
    [InlineData("ReportOnly", false, Closed)]
    [InlineData("ReportOnly", true, Open)]
    [InlineData("Off", true, Open)]
    public async Task WhileNoFindingsAreRaised_UnassignedIsClosed_AndLookIsNot(string mode, bool renewals, int notFinished)
    {
        await OpenAllAsync();
        _bed.RenewalCheck.Ended(_bed.Time.GetUtcNow());
        _bed.RenewalCheck.Options.Mode = mode;
        _bed.RenewalCheck.Renewals.Enabled = renewals;
        var reads = _bed.RenewalCheck.Table.Reads;

        await _bed.RunAsync();

        (StatusOf(Row(NotFinished)!), StatusOf(Row(Unassigned)!), StatusOf(Row(Look)!)).Should().Be((notFinished, Closed, Open));
        _bed.RenewalCheck.Table.Reads.Should().Be(reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhileTheCheckRaisesFindings_ItsOwnRowsAreLeftToIt(bool late)
    {
        await OpenAllAsync();
        _bed.RenewalCheck.Raises();
        if (!late)
            _bed.RenewalCheck.Ended(_bed.Time.GetUtcNow());

        await _bed.RunAsync();

        (StatusOf(Row(NotFinished)!), StatusOf(Row(Unassigned)!), StatusOf(Row(Look)!)).Should().Be((late ? Open : Closed, Open, Open));
        Row(Unassigned)!.GetAttributeValue<int>(SystemAlertColumns.TimesSeen).Should().Be(1);
    }

    private async Task OpenAllAsync()
    {
        var alerts = _bed.Alerts();
        await alerts.RaiseAsync(NotFinished);
        await alerts.RaiseAsync(Look);
        await alerts.RaiseAsync(Unassigned, affected: 3);
    }

    private Entity? Row(SystemAlertCode code)
    {
        var id = SystemAlertProblem.For(code, null)!.RowId;
        return _bed.Rows.Writes.Any(w => w.Id == id) ? _bed.Rows.Get(SystemAlertService.EntityLogicalName, id) : null;
    }

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>(SystemAlertColumns.Status)?.Value;
}

/// <summary>The daily renewal check as the sweep asks it: its settings and its table. With the renewals off, which is the default, nothing is read.</summary>
internal sealed class RenewalCheckSource
{
    internal IpRenewalsOptions Renewals { get; } = new();

    internal RenewalCheckOptions Options { get; } = new();

    internal RenewalCheckWorld Table { get; } = new();

    /// <summary>For how long the application that asks runs.</summary>
    internal TimeSpan RunsFor { get; set; } = TimeSpan.FromHours(2);

    internal void Raises() => (Renewals.Enabled, Options.Mode) = (true, "Raise");

    /// <summary>The run-state row of a pass that ended at <paramref name="at"/>, as the check writes it.</summary>
    internal void Ended(DateTimeOffset at) => Write(new RenewalPassState { PassStartedOn = at.AddMinutes(-5), PassEndedOn = at, Mode = RenewalCheckMode.Raise });

    /// <summary>The run-state row of a pass whose first try began at <paramref name="at"/> and that did not end.</summary>
    internal void Began(DateTimeOffset at) => Write(new RenewalPassState { PassStartedOn = at, FirstTryOn = at, Mode = RenewalCheckMode.Raise });

    private void Write(RenewalPassState state)
    {
        var stored = Table.Store.ReadRunStateAsync(Table.NotChanged, default).GetAwaiter().GetResult();
        var write = Table.Store.WriteRunStateAsync(state, stored, Table.NotChanged, default).GetAwaiter().GetResult();
        write.IsKept.Should().BeTrue();
    }

    /// <summary>The question of the sweep.</summary>
    internal RenewalCheckLateness Question(TimeProvider time) => new(
        Table.Dataverse, Table.Store, new RenewalCheckAppStart(time.GetUtcNow() - RunsFor), Microsoft.Extensions.Options.Options.Create(Options),
        Microsoft.Extensions.Options.Options.Create(Renewals), time);
}
