using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Tick = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalTickCodes;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckJobWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: the look at the close records at the end of a complete pass, through the real job: a record the check cannot use raises
/// <see cref="SystemAlertCode.RulesRenewalCheckLook"/>, and the log names it. What a start does with the same records is in <see cref="RenewalCheckStarterTests"/>.
/// </summary>
public sealed class RenewalCheckCloseRecordTests
{
    private const string NotReadable = "not readable";

    private static readonly SystemAlertCode Look = SystemAlertCode.RulesRenewalCheckLook;

    // ── What is raised, and what the log says ──

    [Theory(DisplayName = "405o: a close record that is not trusted raises the look alert once at the end of the pass, and the log names the record and its right, also when that right starts nothing")]
    [InlineData("modifiedby", false)]
    [InlineData("modifiedby", true)]
    [InlineData("modifiedonbehalfby", true)]
    [InlineData("the document", false)]
    public async Task ARecordThatIsNotTrusted(string what, bool isFinished)
    {
        var world = await RaisingAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync(later: isFinished ? c => c with { Started = true } : null);
        if (what == "the document")
            record[RunRecorder.ResultColumn] = TextOf(record).Replace("\"2026-12-01\"", "\"a day\"", StringComparison.Ordinal);
        else
            record[what] = new EntityReference("systemuser", Rights.Person);

        await world.PassAsync();

        world.Submitted.Should().BeEmpty("the test's premise: the right starts nothing");
        TimesSeen(world).Should().Be(1);
        await ShouldNameAsync(world, (record.Id, Rights.RightA.ToString("D")));
        var summary = world.Log.Of(RenewalCheckEvents.PassAlerts).Should().ContainSingle().Subject;
        summary.Should().Contain("Close records not used: True (1 not trusted, 0 not readable, more than are read: False)").And.NotContain(record.Id.ToString("D"));
    }

    [Theory(DisplayName = "405o: a close record that waits, is listed or is finished, and is as this application wrote it, raises nothing and is not in the log")]
    [InlineData("waiting")]
    [InlineData("listed")]
    [InlineData("finished")]
    public async Task ARecordThatIsTrusted(string how)
    {
        var world = await RaisingAsync();
        await world.Stored.AddWrittenCloseChoiceAsync(later: how switch
        {
            "listed" => c => c with { Listed = true, Ended = "a_code" },
            "finished" => c => c with { Started = true },
            _ => null,
        });

        await world.PassAsync();

        ReadsOfTheRecords(world).Should().Be(1, "they were looked at");
        world.Alerts.Writes.Should().BeEmpty();
        Lines(world).Should().BeEmpty();
    }

    [Theory(DisplayName = "405o: a close record that cannot be read raises the look alert, and the log names the record and says that its right is not readable")]
    [InlineData("")]
    [InlineData("no document")]
    [InlineData("no right")]
    public async Task ARecordThatCannotBeRead(string text)
    {
        var world = await RaisingAsync();
        var record = await world.Stored.AddWrittenCloseChoiceAsync();
        record["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        record[RunRecorder.ResultColumn] = text == "no right" ? TextOf(record).Replace(Rights.RightA.ToString("D"), Guid.Empty.ToString("D"), StringComparison.Ordinal) : text;

        await world.PassAsync();

        TimesSeen(world).Should().Be(1);
        await ShouldNameAsync(world, (record.Id, NotReadable));
    }

    [Theory(DisplayName = "405o: a close record that somebody else gave another name raises the look alert too, and the log names it: it is known by the id of its close, or by its document")]
    [InlineData("the name", "another name")]
    [InlineData("the name", null)]
    [InlineData("the name, in the name of a person", "another name")]
    [InlineData("the name and the correlation id", "another name")]
    [InlineData("the name and the document", "another name")]
    public async Task ARecordUnderAnotherName(string what, string? name)
    {
        var world = await RaisingAsync();
        var record = await AddChangedAsync(world);
        record[RunRecorder.NameColumn] = name;
        if (what == "the name, in the name of a person")
            (record["modifiedby"], record["modifiedonbehalfby"]) = (new EntityReference("systemuser", Rights.App), new EntityReference("systemuser", Rights.Person));
        if (what == "the name and the correlation id")
            record[RunRecorder.CorrelationColumn] = Guid.NewGuid().ToString("N");
        if (what == "the name and the document")
            record[RunRecorder.ResultColumn] = "no document";

        await world.PassAsync();

        TimesSeen(world).Should().Be(1);
        await ShouldNameAsync(world, (record.Id, what == "the name and the document" ? NotReadable : Rights.RightA.ToString("D")));
    }

    [Theory(DisplayName = "405o: a run that somebody else changed is no close record: it raises nothing and is not in the log, and as many as there may be of them hide no close record and are not counted with them")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunThatSomebodyElseChanged(bool isOneARecord)
    {
        var world = await RaisingAsync();
        world.Stored.AddRun();
        var run = world.Stored.Table(RunRecorder.RunEntity).Values.Single();
        run["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        run[RunRecorder.CorrelationColumn] = Guid.NewGuid().ToString("N");
        for (var i = 1; i <= RunRecorder.MaxListedCloses; i++)
        {
            var copy = new Entity(run.LogicalName, new Guid(0, 0, (short)i, new byte[8]));
            foreach (var (column, value) in run.Attributes)
                copy[column] = value;
            world.Stored.Put(copy)["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        }

        var record = isOneARecord ? await AddChangedAsync(world) : null;
        if (record is not null)
            record[RunRecorder.NameColumn] = "another name";

        await world.PassAsync();

        if (record is not null)
        {
            await ShouldNameAsync(world, (record.Id, Rights.RightA.ToString("D")));
            TimesSeen(world).Should().Be(1);
        }
        else
        {
            Lines(world).Should().BeEmpty();
            world.Alerts.Writes.Should().BeEmpty();
        }
    }

    [Theory(DisplayName = "405o: every record is named, at most fifty in a line; each line has the id of the pass and says which part of how many it is, and the alert is raised once")]
    [InlineData(50, 1)]
    [InlineData(51, 2)]
    [InlineData(101, 3)]
    public async Task ManyRecords_AreNamedInParts(int count, int lines)
    {
        var world = await RaisingAsync();
        await RenewalCheckStarterTests.AddCopiesAsync(world, count - 1, byAnother: true);
        var unreadable = await world.Stored.AddWrittenCloseChoiceAsync();
        unreadable["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        unreadable[RunRecorder.ResultColumn] = "no document";

        await world.PassAsync();

        Lines(world).Should().HaveCount(lines);
        TimesSeen(world).Should().Be(1);
        await ShouldNameAsync(world, [.. world.Stored.Table(RunRecorder.RunEntity).Keys.Select(id => (id, id == unreadable.Id ? NotReadable : Rights.RightB.ToString("D")))]);
    }

    [Theory(DisplayName = "405o: more close records than are read for one answer raise the look alert, and the log has the number that was read; exactly as many raise nothing")]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AsManyRecordsAsAreRead(int more)
    {
        var world = await RaisingAsync();
        await AddTrustedAsync(world, RunRecorder.MaxListedCloses + more);

        await world.PassAsync();

        world.Alerts.Writes.Should().HaveCount(more);
        Lines(world).Should().HaveCount(more);
        if (more > 0)
            Lines(world).Single().Should().Contain(await PassIdAsync(world)).And.Contain("more close records than the 5000 that one pass reads");
    }

    [Fact(DisplayName = "405o: the next pass raises the look alert again while the record is there; once it is gone the alert is not raised, and stays as it is until a person closes it")]
    public async Task TheAlert_IsRaisedByEachPass_AndNeverClosedHere()
    {
        var world = await RaisingAsync();
        var record = await AddChangedAsync(world);
        await world.PassAsync();

        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        TimesSeen(world).Should().Be(2);
        Lines(world).Should().HaveCount(2).And.OnlyContain(line => line.Contains(record.Id.ToString("D")));

        world.Stored.Table(RunRecorder.RunEntity).Remove(record.Id);
        world.Clock.Advance(TimeSpan.FromDays(1));
        await world.PassAsync();
        TimesSeen(world).Should().Be(2);
        world.Alert(Look)!.GetAttributeValue<OptionSetValue>(SystemAlertColumns.Status).Value.Should().Be(100000000, "only a person closes it");
        Lines(world).Should().HaveCount(2);
    }

    // ── When ──

    [Fact(DisplayName = "405o: a tick that does not end the pass does not read the close records and raises nothing; the one that ends it does")]
    public async Task ATickThatDoesNotEndThePass()
    {
        var world = await RaisingAsync();
        await AddChangedAsync(world);
        world.Stored.Fault = q => q.EntityName == Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.Table && q.TopCount == RenewalCheckSweep.TasksPerPage ? new TimeoutException() : null;

        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
        ReadsOfTheRecords(world).Should().Be(0);
        world.Alerts.Mock.Invocations.Should().BeEmpty();

        world.Stored.Fault = null;
        (await world.NextTickAsync()).Code.Should().Be(Tick.Completed);
        ReadsOfTheRecords(world).Should().Be(1);
        TimesSeen(world).Should().Be(1);

        (await world.NextTickAsync()).Code.Should().Be(Tick.NothingDue);
        ReadsOfTheRecords(world).Should().Be(1);
    }

    [Theory(DisplayName = "405o: outside mode Raise, and while the switch of the renewals is off, the close records are not read and nothing is raised")]
    [InlineData("ReportOnly", true)]
    [InlineData("Raise", false)]
    public async Task WithoutRaiseAndTheRenewals(string mode, bool renewals)
    {
        var world = await RaisingAsync();
        await AddChangedAsync(world);
        world.Options.Mode = mode;
        world.Finding.Renewals.Enabled = renewals;

        await world.PassAsync();

        ReadsOfTheRecords(world).Should().Be(0);
        world.Alerts.Mock.Invocations.Should().BeEmpty();
        Lines(world).Should().BeEmpty();
    }

    // ── A read that faults ──

    [Fact(DisplayName = "405o: when the close records cannot be read at the end, the pass does not end and nothing is raised; its position is kept, and the next tick ends it without asking a right again")]
    public async Task AFaultAtTheEnd()
    {
        var world = await RaisingAsync();
        world.Stored.AddTask("response", rule: "US-PAT-OA-RESPONSE");
        var record = await AddChangedAsync(world);
        world.Stored.Fault = ReadsTheRecords;

        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
        var kept = await world.StateAsync();
        (kept.PassEndedOn, kept.Rights.DoneOn is null, kept.Tasks.Position is null).Should().Be((null, false, false));
        world.Alerts.Mock.Invocations.Should().BeEmpty();
        Lines(world).Should().BeEmpty();
        var asked = world.Stored.Asked.Count;

        world.Stored.Fault = null;
        var ended = await world.NextTickAsync();
        ended.Code.Should().Be(Tick.Completed);
        world.Stored.Asked.Should().HaveCount(asked);
        (await world.StateAsync()).Should().Match<RenewalPassState>(s => s.PassEndedOn != null && s.PassStartedOn == kept.PassStartedOn && s.Counts == kept.Counts);
        TimesSeen(world).Should().Be(1);
        await ShouldNameAsync(world, (record.Id, Rights.RightA.ToString("D")));
    }

    [Fact(DisplayName = "405o: while the close records can never be read at the end, no pass ends, and the check is late after the time that a pass has")]
    public async Task ALastingFaultAtTheEnd_IsLate()
    {
        var world = await RaisingAsync();
        world.Stored.Fault = ReadsTheRecords;
        var appStart = world.Clock.GetUtcNow().AddDays(-2);
        (await world.TickAsync()).Code.Should().Be(Tick.Faulted);

        for (var hour = 1; hour <= 26; hour++)
        {
            world.Clock.Advance(TimeSpan.FromHours(1));
            (await world.TickAsync()).Code.Should().Be(Tick.Faulted);
            (await world.Lateness(appStart).AskAsync(default)).Should().Be(new RenewalCheckStanding(IsLate: null, RaisesFindings: true));
        }

        world.Clock.Advance(TimeSpan.FromMinutes(1));
        (await world.Lateness(appStart).AskAsync(default)).IsLate.Should().BeTrue();

        world.Stored.Fault = null;
        (await world.TickAsync()).Code.Should().Be(Tick.Completed);
        (await world.Lateness(appStart).AskAsync(default)).IsLate.Should().BeFalse("the control");
    }

    // ── What is there ──

    private static async Task<World> RaisingAsync()
    {
        var world = await World.CreateAsync();
        world.Options.Mode = nameof(RenewalCheckMode.Raise);
        return world;
    }

    /// <summary>A record of right A that somebody else changed.</summary>
    private static async Task<Entity> AddChangedAsync(World world)
    {
        var record = await world.Stored.AddWrittenCloseChoiceAsync();
        record["modifiedby"] = new EntityReference("systemuser", Rights.Person);
        return record;
    }

    /// <summary>So many records of closes of their own, each as the recorder writes one.</summary>
    internal static async Task AddTrustedAsync(World world, int count)
    {
        var first = await world.Stored.AddWrittenCloseChoiceAsync(right: Rights.RightB);
        var close = RulesRunState.TryParse(TextOf(first))!.CloseChoice!.CloseId;
        for (var i = 1; i < count; i++)
        {
            var other = new Guid(i, 0, 0, new byte[8]);
            var copy = new Entity(first.LogicalName, RunRecorder.CloseChoiceRunIdFor(other));
            foreach (var (column, value) in first.Attributes)
                copy[column] = value is string text ? WithId(WithId(text, close, other), first.Id, copy.Id) : value;
            world.Stored.Put(copy);
        }

        static string WithId(string text, Guid from, Guid to) =>
            text.Replace(from.ToString("D"), to.ToString("D"), StringComparison.Ordinal).Replace(from.ToString("N"), to.ToString("N"), StringComparison.Ordinal);
    }

    private static string TextOf(Entity record) => record.GetAttributeValue<string>(RunRecorder.ResultColumn);

    private static bool IsReadOfTheRecords(QueryExpression query) =>
        query.EntityName == RunRecorder.RunEntity && query.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.NameColumn && Equals(c.Values.SingleOrDefault(), RunRecorder.CloseChoiceNamePrefix));

    private static Exception? ReadsTheRecords(QueryExpression query) => IsReadOfTheRecords(query) ? new TimeoutException() : null;

    private static int ReadsOfTheRecords(World world) => world.Stored.Queries.Count(IsReadOfTheRecords);

    private static IReadOnlyList<string> Lines(World world) => world.Log.Of(RenewalCheckEvents.CloseRecords);

    private static int? TimesSeen(World world) => world.Alert(Look)?.GetAttributeValue<int>(SystemAlertColumns.TimesSeen);

    private static async Task<string> PassIdAsync(World world) => RenewalCheckSweep.PassIdOf((await world.StateAsync()).PassStartedOn);

    /// <summary>The lines name exactly these records, each with its right, and each line says which pass it is of and which part it is.</summary>
    private static async Task ShouldNameAsync(World world, params (Guid Id, string Right)[] records)
    {
        var lines = Lines(world);
        world.Log.Entries.Where(e => e.Event == RenewalCheckEvents.CloseRecords).Should().OnlyContain(e => e.Level == LogLevel.Error);
        var pass = await PassIdAsync(world);
        for (var i = 0; i < lines.Count; i++)
            lines[i].Should().Contain(pass).And.Contain($"{records.Length} close records").And.Contain($"part {i + 1} of {lines.Count}:");

        var named = lines.Select(line => System.Text.RegularExpressions.Regex.Matches(line, @"([0-9a-f-]{36}) \(right ([^)]+)\)")).ToList();
        named.Should().OnlyContain(line => line.Count <= 50);
        named.SelectMany(line => line).Select(m => (Guid.Parse(m.Groups[1].Value), m.Groups[2].Value)).Should().BeEquivalentTo(records);
    }
}
