using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>spaarke-rules-engine-r1 task 405as: the source that finds unfinished closes by their Tasks: what it finishes, what it leaves, what lands on the list, its reads and its limits.</summary>
[Trait("Category", "Unit")]
public sealed class RowCloseSourceTests
{
    private static readonly TaskCloseFinishRun Nothing = new(0, 0, 0, 0, 0, false);
    private static readonly TaskCloseFinishRun OneFinished = new(1, 1, 0, 0, 0, false);
    private static readonly DateTimeOffset Closed = new(2027, 1, 20, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Nothing was recorded for the Task, and nothing was submitted.</summary>
    private static void NothingRecorded(RowCloseRig rig)
    {
        rig.Rows.Claims.Rows.Should().BeEmpty();
        rig.Rows.Submitted.Should().BeEmpty();
    }

    private static async Task ShouldBeListedAsync(RowCloseRig rig, string code, Guid? right = null)
    {
        rig.Kept.Should().ContainSingle().Which.Should().Match<RunCloseFinish>(k => k.Listed && k.Ended == code && k.TaskId == TaskA);
        var cases = await rig.Rows.Runs().CloseFinishCasesAsync(default);
        cases.Rows.Should().ContainSingle().Which.RightId.Should().Be(right ?? Right);
        cases.LeftOut.Should().BeFalse();
    }

    // ── What is finished ──

    [Theory(DisplayName = "405as must-fire: wherever the process ended after an ordinary close, the run finishes it from the Task alone: one Action, one evaluation, the day of the close")]
    [InlineData("the close")]
    [InlineData("the choice row")]
    public async Task AnInterruptedClose_IsFinished(string after)
    {
        var rig = await RowCloseRig.EndedAsync(after);
        rig.Rows.Submitted.Should().BeEmpty();

        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Rows.Claims.Rows.Should().ContainSingle().Which.Value.Create.Columns["sprk_basedate"].Should().Be("2027-01-20");
        rig.Rows.Submitted.Should().ContainSingle();
        rig.Kept.Should().ContainSingle().Which.Should().Match<RunCloseFinish>(k => k.Tries == 1 && k.SubmittedAt != null && k.Ended == null && !k.Listed);
        rig.KeptRow.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", RowCloseRig.Team));
        rig.Rights.AppOnlyCalls.Should().ContainSingle().Which.Should().Be((Person, "sprk_events", SourceAction));

        (await rig.RunAsync()).Should().Be(Nothing, "the evaluation was submitted minutes ago");
        rig.Evaluated();
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == CloseFinishCodes.Finished && !k.Listed);
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405as: a close whose Action has its evaluation run needs nothing: no row, no question about the person")]
    public async Task AFinishedClose_IsLeftAlone()
    {
        var rig = await RowCloseRig.EndedAsync("nothing");
        rig.Evaluated();

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Should().BeEmpty();
        rig.Rights.AppOnlyCalls.Should().BeEmpty();
        rig.Rows.Submitted.Should().ContainSingle("the close's own");
    }

    [Theory(DisplayName = "405as must-fire: an Action or a run that is not this application's own does not count as there")]
    [InlineData("the run")]
    [InlineData("the Action")]
    public async Task WhatIsNotTrusted_DoesNotCount(string what)
    {
        var rig = await RowCloseRig.EndedAsync("nothing");
        rig.Evaluated();
        if (what == "the run")
            rig.Rows.ConfirmRuns.Values.Single()["modifiedby"] = new EntityReference("systemuser", Forger);
        else
            rig.Rows.Claims.HoldersUnverified = true;

        (await rig.RunAsync()).Met.Should().Be(1);
    }

    [Fact(DisplayName = "405as must-fire: a person's repeat and the run at the same time: one Action, one run id")]
    public async Task ARepeatAtTheSameTime_IsOneAction()
    {
        var rig = await RowCloseRig.EndedAsync();

        await rig.RunAsync(between: () => rig.Closes.CloseAsync(null).GetAwaiter().GetResult());

        rig.Rows.Claims.Rows.Should().ContainSingle();
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Theory(DisplayName = "405as must-fire: two runs at the same time make one try, whether the close has a row or not")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoRuns_MakeOneTry(bool triedBefore)
    {
        var rig = await RowCloseRig.EndedAsync();
        if (triedBefore)
        {
            rig.Rows.Claims.FailCreates = true;
            (await rig.RunAsync()).Failed.Should().Be(1);
            rig.Rows.Claims.FailCreates = false;
        }

        rig.Closes.Clock.Advance(TimeSpan.FromMinutes(6));
        var (one, two) = (rig.Source(), rig.Source());
        var before = rig.Closes.Clock.GetUtcNow() - TaskCloseFinisher.Pause;
        var first = (await one.ReadAsync(before, 50, default)).Closes.Single();
        var second = (await two.ReadAsync(before, 50, default)).Closes.Single();

        (await one.ClaimTryAsync(first, default)).Should().BeTrue();
        (await two.ClaimTryAsync(second, default)).Should().BeFalse();

        rig.Kept.Single().Tries.Should().Be(triedBefore ? 2 : 1);
    }

    [Fact(DisplayName = "405as must-fire: a close that was tried a moment ago rests for the pause before the next try")]
    public async Task ATry_IsFollowedByAPause()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();

        foreach (var (minutes, found) in new[] { (4, 0), (2, 1) })
        {
            rig.Closes.Clock.Advance(TimeSpan.FromMinutes(minutes));
            (await rig.Source().ReadAsync(rig.Closes.Clock.GetUtcNow() - TaskCloseFinisher.Pause, 50, default)).Closes.Should().HaveCount(found);
        }
    }

    [Fact(DisplayName = "405as must-fire: a submit that led to no run is repeated after an hour, not before")]
    public async Task ALostSubmit_IsRepeated()
    {
        var rig = await RowCloseRig.EndedAsync();
        await rig.RunAsync();
        (await rig.RunAsync()).Met.Should().Be(0);
        rig.Closes.Clock.Advance(TaskRowCloseSource.SubmitLimit);

        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Rows.Submitted.Should().HaveCount(2);
        rig.Rows.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
        rig.Kept.Single().Tries.Should().Be(2);
    }

    [Theory(DisplayName = "405as must-fire: an Action that is there, was not resumed and has no run is listed; with its run it is finished")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotResumed(bool evaluatedInBetween)
    {
        var rig = await RowCloseRig.EndedAsync("the choice row");
        rig.Rows.Claims.NotResumable = true;

        await rig.RunAsync(between: () =>
        {
            if (evaluatedInBetween)
                rig.Evaluated();
        });

        rig.Rows.Submitted.Should().BeEmpty();
        if (evaluatedInBetween)
            rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == CloseFinishCodes.Finished && !k.Listed);
        else
            await ShouldBeListedAsync(rig, CloseFinishCodes.NotEvaluated);
    }

    [Fact(DisplayName = "405as must-fire: five tries, and the sixth time it is listed; nobody tries it after that")]
    public async Task TheTriesAreLimited()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        for (var i = 1; i <= TaskCloseFinisher.MaxTries; i++)
        {
            (await rig.RunAsync()).Failed.Should().Be(1);
            rig.Kept.Single().Tries.Should().Be(i);
        }

        (await rig.RunAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 1, 1, 0, false));

        await ShouldBeListedAsync(rig, CloseFinishCodes.TriesSpent);
        rig.Rows.Claims.FailCreates = false;
        (await rig.RunAsync()).Should().Be(Nothing);
        NothingRecorded(rig);
    }

    [Fact(DisplayName = "405as must-fire: a listed close leaves the list when the run sees its Action evaluated, and when the Task is open again")]
    public async Task AListedClose_LeavesTheList()
    {
        foreach (var reopened in new[] { false, true })
        {
            var rig = await RowCloseRig.EndedAsync();
            rig.Task_["modifiedby"] = new EntityReference("systemuser", Person);
            await rig.RunAsync();
            await ShouldBeListedAsync(rig, CloseFinishCodes.ChangedSince);

            if (reopened)
                rig.Closes.Reopen();
            else
            {
                await rig.Closes.CloseAsync(null);
                rig.Evaluated();
            }

            await rig.RunAsync();

            rig.Kept.Single().Should().Match<RunCloseFinish>(k => !k.Listed && k.Ended == (reopened ? CloseFinishCodes.TaskOpen : CloseFinishCodes.Finished));
        }
    }

    [Fact(DisplayName = "405as must-fire: another close of the Task starts at no tries, also after the one before was listed")]
    public async Task AnotherClose_StartsAnew()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Task_["modifiedby"] = new EntityReference("systemuser", Person);
        await rig.RunAsync();
        rig.Kept.Single().Listed.Should().BeTrue();
        rig.Closes.Reopen();
        ListCloseTests.EndAfter(rig.Closes, "the close");
        await rig.Closes.CloseAsync(null);
        ListCloseTests.EndAfter(rig.Closes, "nothing");
        rig.ClosedAt(rig.Closes.Clock.GetUtcNow());

        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Tries == 1 && !k.Listed && k.Ended == null);
    }

    /// <summary>A Task whose close has a row, on the list or waiting; then it was opened again.</summary>
    private static async Task<RowCloseRig> ReopenedAsync(bool listed)
    {
        var rig = await RowCloseRig.EndedAsync();
        if (listed)
            rig.Task_["modifiedby"] = new EntityReference("systemuser", Person);
        else
            rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Kept.Single().Listed.Should().Be(listed);
        rig.Closes.Reopen();
        return rig;
    }

    [Theory(DisplayName = "405as must-fire: a Task that was closed again a moment ago rests for the pause, whatever the row of its earlier close says: not tried, not listed, its row as it was")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClosedAgainTask_RestsForThePause(bool listed)
    {
        var rig = await ReopenedAsync(listed);
        await rig.CloseAsync();
        var (row, version) = (rig.KeptRow.GetAttributeValue<string>(RunRecorder.ResultColumn), rig.KeptRow.RowVersion);

        (await rig.ReadNowAsync()).Closes.Should().BeEmpty();

        rig.KeptRow.GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(row);
        rig.KeptRow.RowVersion.Should().Be(version);
        (await rig.RunAsync()).Should().Be(OneFinished);
        rig.Kept.Single().Tries.Should().Be(1);
    }

    [Theory(DisplayName = "405as must-fire: a Task whose present close needs nothing: what was kept of its earlier close ends, and nobody finds it on the list")]
    [InlineData(true, "not applicable")]
    [InlineData(true, "with a list")]
    [InlineData(true, "without an outcome")]
    [InlineData(false, "not applicable")]
    [InlineData(false, "with a list")]
    [InlineData(false, "without an outcome")]
    public async Task AnEarlierClose_LeavesTheList(bool listed, string again)
    {
        var rig = await ReopenedAsync(listed);
        switch (again)
        {
            case "not applicable": await rig.CloseAsync(outcome: "NotApplicable"); break;
            case "with a list": await rig.CloseAsync(leaveOut: rig.Closes.TheFirst); break;
            case "without an outcome":
                rig.Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
                rig.Task_[EngineEventColumns.CompletionOutcome] = null;
                rig.Task_[EngineEventColumns.FieldProvenance] = null;
                rig.Task_["modifiedon"] = rig.Closes.Clock.GetUtcNow().UtcDateTime;
                break;
        }

        await rig.ReadNowAsync();
        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Listed == listed && (k.Ended == null) == !listed, "the pause is not over");

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => !k.Listed && k.Ended != null);
        (await rig.Rows.Runs().CloseFinishCasesAsync(default)).Rows.Should().BeEmpty();
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: a row that does not say which close it is about, or says it in a form that is not known, is another close's: the tries start anew")]
    [InlineData("missing")]
    [InlineData("another form")]
    [InlineData("another value")]
    public async Task ARowWithoutAKnownValue_IsAnotherCloses(string value)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        await rig.RunAsync();
        rig.Kept.Single().Tries.Should().Be(2);
        rig.KeptFinish(row =>
        {
            row.Remove("close");
            if (value != "missing")
                row["close"] = value == "another form" ? "v0" : "sha256:" + new string('0', 64);
        });

        (await rig.RunAsync()).Failed.Should().Be(1);

        rig.Kept.Single().Tries.Should().Be(1);
    }

    [Theory(DisplayName = "405as must-fire: the row of one close cannot be written: that close is held up alone, the other one is finished, and the run ends as failed")]
    [InlineData("opened again")]
    [InlineData("evaluated")]
    public async Task ARowThatCannotBeWritten_HoldsUpItsCloseAlone(string what)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Rows.Claims.FailCreates = false;
        if (what == "opened again")
            rig.Closes.Reopen();
        else
        {
            await rig.Closes.CloseAsync(null);
            rig.Evaluated();
            rig.Rows.Submitted.Clear();
        }

        rig.ClosedTask(SiblingB, Closed);
        rig.Rows.BeforeRunUpdate = () => throw new TimeoutException();

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Closes.Log.Text.Should().Contain("1 held up");
        rig.Rows.Submitted.Should().ContainSingle();
        rig.Kept.Single(k => k.TaskId == TaskA).Ended.Should().BeNull();
        await rig.RunAsync();
        rig.Kept.Single(k => k.TaskId == TaskA).Ended.Should().Be(what == "opened again" ? CloseFinishCodes.TaskOpen : CloseFinishCodes.Finished);
    }

    [Fact(DisplayName = "405as must-fire: a missing row with the tries hides no close")]
    public async Task AMissingRow_HidesNothing()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Rows.Claims.FailCreates = false;
        rig.Rows.ConfirmRuns.Clear();

        (await rig.RunAsync()).Should().Be(OneFinished);
    }

    [Theory(DisplayName = "405as must-fire: a row with the tries that somebody else changed is not used, and the run says that something is left out")]
    [InlineData("modifiedby")]
    [InlineData("modifiedonbehalfby")]
    public async Task ARowSomebodyChanged_IsNotUsed(string column)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Rows.Claims.FailCreates = false;
        rig.KeptRow[column] = new EntityReference("systemuser", Person);

        (await rig.RunAsync()).Should().Be(Nothing with { LeftOut = true });

        NothingRecorded(rig);
        (await rig.Rows.Runs().CloseFinishCasesAsync(default)).LeftOut.Should().BeTrue();
    }

    [Fact(DisplayName = "405as must-fire: without exactly one Secure Record owner team no row is opened, so nothing is tried")]
    public async Task WithoutAnOwner_NothingIsTried()
    {
        foreach (var teams in new[] { 0, 2 })
        {
            var rig = await RowCloseRig.EndedAsync();
            rig.Teams.Clear();
            rig.Teams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));

            (await rig.RunAsync()).Failed.Should().Be(1);

            rig.Kept.Should().BeEmpty();
            NothingRecorded(rig);
        }
    }

    // ── The start ──

    [Theory(DisplayName = "405as must-fire: a close a second before the start is counted and nothing else; one at the start is finished")]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task TheStart_Decides(int secondsAfterTheClose, bool finished)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Start = Closed.UtcDateTime.AddSeconds(secondsAfterTheClose);
        rig.Task_["modifiedon"] = Closed.UtcDateTime.AddSeconds(30);

        (await rig.RunAsync()).Should().Be(finished ? OneFinished : Nothing);

        rig.Closes.Log.Text.Should().Contain($"{(finished ? 0 : 1)} closed before the start");
        if (!finished)
        {
            rig.Kept.Should().BeEmpty();
            NothingRecorded(rig);
        }
    }

    [Fact(DisplayName = "405as must-fire: closes from before the start cost no read of their own when their rows say all of it; another one is counted or listed as before")]
    public async Task BeforeTheStart_CostsNoReadOfItsOwn()
    {
        var reads = new List<int>();
        foreach (var number in new[] { 1, 4 })
        {
            var rig = await BeforeTheStartAsync(number);
            (await rig.RunAsync()).Should().Be(Nothing);
            rig.Closes.Log.Text.Should().Contain($"{number} closed before the start");
            rig.Kept.Should().BeEmpty();
            reads.Add(rig.Reads);
        }

        reads[1].Should().Be(reads[0]);

        foreach (var what in new[] { "written by a person", "marks apart" })
        {
            var rig = await BeforeTheStartAsync(4);
            var task = rig.Rows.Rows[new Guid(1, 0, 0, new byte[8])];
            if (what == "written by a person")
                task["modifiedby"] = new EntityReference("systemuser", Person);
            else
                task[EngineEventColumns.RunId] = Guid.NewGuid().ToString("D");

            await rig.RunAsync();

            rig.Reads.Should().BeGreaterThan(reads[0]);
            rig.Closes.Log.Text.Should().Contain($"{(what == "marks apart" ? 3 : 4)} closed before the start");
            rig.Kept.Select(k => k.Ended).Should().BeEquivalentTo(what == "marks apart" ? [CloseFinishCodes.MarksApart] : Array.Empty<string>());
        }

        static async Task<RowCloseRig> BeforeTheStartAsync(int number)
        {
            var rig = await RowCloseRig.CreateAsync();
            rig.Start = Closed.UtcDateTime.AddSeconds(1);
            for (var i = 1; i <= number; i++)
                rig.ClosedTask(new Guid(i, 0, 0, new byte[8]), Closed)["modifiedon"] = Closed.UtcDateTime.AddSeconds(30);
            return rig;
        }
    }

    [Fact(DisplayName = "405as must-fire: without a valid start the run throws and nothing is looked at")]
    public async Task WithoutAStart_TheRunThrows()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Start = null;

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);
    }

    // ── Between the read and the try ──

    [Theory(DisplayName = "405as must-fire: the Task is not as it was read when the try is made: nothing is recorded")]
    [InlineData("reopened", CloseFinishCodes.TaskOpen, false)]
    [InlineData("deleted", CloseFinishCodes.TaskGone, false)]
    [InlineData("another person", CloseFinishCodes.OtherClose, true)]
    [InlineData("another day", CloseFinishCodes.OtherClose, true)]
    [InlineData("another Action", CloseFinishCodes.ActionChanged, true)]
    [InlineData("the Action's right", CloseFinishCodes.RightChanged, true)]
    [InlineData("edited", CloseFinishCodes.ChangedSince, true)]
    public async Task ChangedBeforeTheTry_RecordsNothing(string what, string code, bool listed)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rights.AnswerAppOnly(ListCloseRig.Other, "sprk_events", SourceAction, AccessRights.Read | AccessRights.Write);

        await rig.RunAsync(between: () =>
        {
            switch (what)
            {
                case "reopened": rig.Closes.Reopen(); break;
                case "deleted": rig.Rows.Rows.TryRemove(TaskA, out _); break;
                case "another person": rig.Provenance(t => t.Replace(Person.ToString("D"), ListCloseRig.Other.ToString("D"), StringComparison.Ordinal)); break;
                case "another day": rig.Task_[EventStateColumns.CompletedDate] = new DateTime(2027, 1, 19); break;
                case "another Action": rig.Task_[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid()); break;
                case "the Action's right": rig.Rows.PersonsAction(Guid.NewGuid()); break;
                case "edited": rig.Task_["modifiedby"] = new EntityReference("systemuser", Person); break;
            }
        });

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == code && k.Listed == listed);
        NothingRecorded(rig);
    }

    // ── What the marks say ──

    [Theory(DisplayName = "405as must-fire: marks that do not belong together are listed, and nothing is recorded")]
    [InlineData("the value was changed")]
    [InlineData("the entry's run")]
    [InlineData("the Task's run")]
    [InlineData("the entry's day")]
    [InlineData("the Task's day")]
    [InlineData("no moment")]
    [InlineData("a moment that is none")]
    [InlineData("before the Task was made")]
    [InlineData("after the last change")]
    [InlineData("another day than the close")]
    public async Task MarksApart_AreListed(string what)
    {
        var rig = await RowCloseRig.EndedAsync();
        var run = rig.Task_.GetAttributeValue<string>(EngineEventColumns.RunId);
        switch (what)
        {
            case "the value was changed": rig.Provenance(t => System.Text.RegularExpressions.Regex.Replace(t, "sha256:[0-9a-f]{64}", "sha256:" + new string('0', 64))); break;
            case "the entry's run": rig.Provenance(t => t.Replace(run, Guid.NewGuid().ToString("D"), StringComparison.Ordinal)); break;
            case "the Task's run": rig.Task_[EngineEventColumns.RunId] = Guid.NewGuid().ToString("D"); break;
            case "the entry's day": rig.Provenance(t => t.Replace("\"closedOn\":\"2027-01-20\"", "\"closedOn\":\"2027-01-19\"", StringComparison.Ordinal)); break;
            case "the Task's day": rig.Task_[EventStateColumns.CompletedDate] = new DateTime(2027, 1, 19); break;
            case "no moment": rig.Provenance(t => System.Text.RegularExpressions.Regex.Replace(t, ",?\"at\":\"[^\"]*\"", string.Empty)); break;
            case "a moment that is none": rig.ClosedAt("yesterday"); break;
            case "before the Task was made": rig.Task_["createdon"] = Closed.UtcDateTime.AddMinutes(2); break;
            case "after the last change": rig.ClosedAt(Closed.AddMinutes(2)); break;
            case "another day than the close": rig.ClosedAt(Closed.AddDays(-2)); break;
        }

        (await rig.RunAsync()).Should().Be(Nothing);

        await ShouldBeListedAsync(rig, CloseFinishCodes.MarksApart);
        NothingRecorded(rig);
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Kept.Should().ContainSingle();
    }

    [Theory(DisplayName = "405as: a difference between the two clocks within a minute, and a day next to the close's, are no contradiction")]
    [InlineData(1, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 1)]
    [InlineData(0, 0, 60)]
    public async Task SmallDifferences_AreFinished(int minutes, int days, int createdSecondsAfter = 0)
    {
        var rig = await RowCloseRig.EndedAsync();
        if (createdSecondsAfter > 0)
            rig.Task_["createdon"] = Closed.UtcDateTime.AddSeconds(createdSecondsAfter);
        rig.Task_["modifiedon"] = Closed.UtcDateTime.AddDays(Math.Max(days, 0));
        rig.ClosedAt(Closed.AddMinutes(minutes).AddDays(days));
        if (days > 0)
            rig.Closes.Clock.Advance(TimeSpan.FromDays(days));

        (await rig.RunAsync()).Should().Be(OneFinished);
    }

    [Theory(DisplayName = "405as must-fire: a close with any day the close route takes is finished, and its Action has that day; the day before those is listed")]
    [InlineData("2027-01-12", true)]
    [InlineData("2027-01-01", true)]
    [InlineData("2026-12-31", false)]
    public async Task TheDay_IsOneTheRouteTakes(string given, bool finished)
    {
        var day = DateOnly.Parse(given, System.Globalization.CultureInfo.InvariantCulture);
        var route = await ListCloseRig.CreateAsync();
        (await route.CloseAsync(null, on: day)).Value.Should().Match(closed => closed != null == finished, "the Task was made on 2027-01-02");
        var rig = await RowCloseRig.CreateAsync();
        rig.ClosedTask(TaskA, Closed, on: day);

        (await rig.RunAsync()).Should().Be(finished ? OneFinished : Nothing);

        if (finished)
        {
            rig.Rows.Claims.Rows.Should().ContainSingle().Which.Value.Create.Columns["sprk_basedate"].Should().Be(given);
            return;
        }

        await ShouldBeListedAsync(rig, CloseFinishCodes.MarksApart);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: the day of a close is at most one day later than its moment; two days later is listed")]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task TheDay_IsAtMostOneDayLater(int days, bool finished)
    {
        var rig = await RowCloseRig.CreateAsync();
        rig.ClosedTask(TaskA, Closed, on: DateOnly.FromDateTime(Closed.UtcDateTime).AddDays(days));

        (await rig.RunAsync()).Should().Be(finished ? OneFinished : Nothing);

        if (!finished)
            await ShouldBeListedAsync(rig, CloseFinishCodes.MarksApart);
    }

    [Theory(DisplayName = "405as must-fire: a close whose person, outcome or day cannot be told is listed, and nothing is recorded")]
    [InlineData("no person")]
    [InlineData("a person that is none")]
    [InlineData("an entry without an outcome")]
    [InlineData("an outcome without an entry")]
    [InlineData("unreadable provenance")]
    [InlineData("no day")]
    public async Task CloserUnknown_IsListed(string what)
    {
        var rig = await RowCloseRig.EndedAsync();
        switch (what)
        {
            case "no person": rig.Provenance(t => System.Text.RegularExpressions.Regex.Replace(t, ",?\"closedBy\":\"[^\"]*\"", string.Empty)); break;
            case "a person that is none": rig.Provenance(t => t.Replace(Person.ToString("D"), "somebody", StringComparison.Ordinal)); break;
            case "an entry without an outcome": rig.Task_[EngineEventColumns.CompletionOutcome] = null; break;
            case "an outcome without an entry": rig.Provenance(_ => "{\"v\":1,\"fields\":{}}"); break;
            case "unreadable provenance": rig.Provenance(_ => "{"); break;
            case "no day": rig.Task_[EventStateColumns.CompletedDate] = null; break;
        }

        (await rig.RunAsync()).Should().Be(Nothing);

        await ShouldBeListedAsync(rig, CloseFinishCodes.CloserUnknown);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as: a Task without an outcome and without an entry was closed in another way: counted, apart when its type declares an Action, never listed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutOutcomeAndEntry_IsCounted(bool declares)
    {
        var rig = await RowCloseRig.EndedAsync();
        if (!declares)
        {
            rig.Releases.Clear();
            rig.Applied(RowCloseRig.First, new DateTime(2027, 1, 1), null);
        }

        rig.Task_[EngineEventColumns.CompletionOutcome] = null;
        rig.Task_[EngineEventColumns.FieldProvenance] = null;

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Closes.Log.Text.Should().Contain($"1 without an outcome, {(declares ? 1 : 0)} without an outcome whose type declares an Action");
        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: a Task that cannot be verified is listed under the right it names twice; when its columns do not agree on one, only the log says so")]
    [InlineData("the same right", true)]
    [InlineData("another right", false)]
    [InlineData("no right shown", false)]
    public async Task NotVerified_IsListedUnderTheRightItNames(string shown, bool listed)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Task_[EngineEventColumns.RuleKey] = "another.rule";
        if (shown != "no right shown")
            rig.Shown(shown == "the same right" ? Right : Guid.NewGuid());

        (await rig.RunAsync()).Should().Be(Nothing);

        if (listed)
            await ShouldBeListedAsync(rig, CloseFinishCodes.NotVerified);
        else
            rig.Kept.Should().BeEmpty();
        rig.Closes.Log.Text.Should().Contain(CloseFinishCodes.NotVerified);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: a Task whose source Action is gone is counted, and no line or entry names it; a notice and a renewal period's Task are not counted")]
    [InlineData("an ordinary Task", 1)]
    [InlineData("a renewal period's Task", 0)]
    [InlineData("a notice", 0)]
    public async Task TheSourceActionIsGone_IsCounted(string what, int counted)
    {
        var rig = await RowCloseRig.EndedAsync("nothing");
        rig.Evaluated();
        rig.Rows.Claims.HoldersUnverified = true;
        if (what != "an ordinary Task")
            rig.ClosedTask(TaskA, Closed, change: row => what == "a notice" ? Lone(row, RenewalMember).AsNotice(RightNoticeSamples.Open) : Lone(row, RenewalMember));
        rig.Task_[EngineEventColumns.SourceAction] = null;

        foreach (var _ in new[] { 1, 2 })
        {
            rig.Closes.Log.Clear();
            (await rig.RunAsync()).Should().Be(Nothing);
            rig.Closes.Log.Text.Should().Contain($"{counted} whose source Action is gone");
            rig.Closes.Log.Errors.Should().BeEmpty();
        }

        rig.Kept.Should().BeEmpty();
    }

    [Fact(DisplayName = "405as must-fire: a close that waits ends when the source Action of its Task is gone, and is not listed")]
    public async Task TheSourceActionIsGone_EndsTheTries()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Task_[EngineEventColumns.SourceAction] = null;

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == CloseFinishCodes.NotVerified && !k.Listed);
    }

    [Fact(DisplayName = "405as: a Task without the link that is still filed under its source Action did not lose it: the log names it")]
    public async Task TheSourceActionIsThere_IsNotCountedAsGone()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Task_[EngineEventColumns.SourceAction] = null;
        rig.Task_[EngineEventCreator.RegardingEventColumn] = new EntityReference(EngineEventColumns.Table, SourceAction);

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Closes.Log.Errors.Should().ContainSingle().Which.Should().Contain(CloseFinishCodes.NotVerified);
        rig.Kept.Should().BeEmpty();
    }

    // ── What is left alone ──

    /// <summary>The Task <paramref name="row"/> as a lone one with the member key <paramref name="member"/>.</summary>
    private static Entity Lone(Entity row, string member)
    {
        row.Attributes.Remove(EngineEventColumns.BlockId);
        row.Attributes.Remove(EngineEventColumns.ClosureGroup);
        row[EngineEventColumns.MemberKey] = member;
        row[EngineEventColumns.IntentKey] = IntentKeyOf(member);
        return row.Sealed();
    }

    [Theory(DisplayName = "405as must-fire: what is no person's ordinary close of an engine Task is left alone: no row, no Action")]
    [InlineData("another origin")]
    [InlineData("no rule")]
    [InlineData("made by a person")]
    [InlineData("made on behalf of a person")]
    [InlineData("made for a person")]
    [InlineData("open")]
    [InlineData("closed as missed")]
    [InlineData("closed with its block")]
    [InlineData("closed as not applicable")]
    [InlineData("closed by the engine")]
    [InlineData("its type declares no Action")]
    [InlineData("the Action was deleted by a person")]
    [InlineData("a renewal period's Task")]
    [InlineData("a notice")]
    public async Task NotOurs_IsLeftAlone(string what)
    {
        var rig = await RowCloseRig.EndedAsync();
        switch (what)
        {
            case "another origin": rig.Task_[EngineEventColumns.Source] = new OptionSetValue(4); break;
            case "no rule": rig.Task_[EngineEventColumns.RuleKey] = null; break;
            case "made by a person": rig.Task_["createdby"] = new EntityReference("systemuser", Person); break;
            case "made on behalf of a person": rig.Task_["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "made for a person": rig.Task_[RecordCreatorPersonColumn.LogicalName] = new EntityReference("contact", Guid.NewGuid()); break;
            case "open": rig.Closes.Reopen(); break;
            case "closed as missed": Outcome(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Missed)); break;
            case "closed with its block": Outcome(CompletionOutcomeChoice.ClosedByBlock); break;
            case "closed as not applicable": Outcome(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable)); break;
            case "closed by the engine": rig.Provenance(t => t.Replace("\"Human\"", "\"Engine\"", StringComparison.Ordinal).Replace(Person.ToString("D"), Engine.ToString("D"), StringComparison.Ordinal)); break;
            case "its type declares no Action": rig.Releases.Clear(); rig.Applied(RowCloseRig.First, new DateTime(2027, 1, 1), null); break;
            case "the Action was deleted by a person": rig.Closes.DeletedByAPerson(); break;
            case "a renewal period's Task": Replaced(row => Lone(row, RenewalMember)); break;
            case "a notice": Replaced(row => Lone(row, RenewalMember).AsNotice(RightNoticeSamples.Open)); break;
        }

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);

        void Outcome(int choice) => rig.Task_[EngineEventColumns.CompletionOutcome] = new OptionSetValue(choice);

        void Replaced(Func<Entity, Entity> change) => rig.ClosedTask(TaskA, Closed, change: change);
    }

    [Theory(DisplayName = "405as must-fire: a person deleted the completion Action: the close is left alone, also when it would be listed for something else")]
    [InlineData("the Action changed once")]
    [InlineData("the Action changed twice")]
    [InlineData("no person")]
    [InlineData("marks apart")]
    public async Task TheActionWasDeleted_NothingIsListed(string also)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Closes.DeletedByAPerson();
        switch (also)
        {
            case "the Action changed twice": Change(21, EventOutcomeTestData.RenewalFiled, "release-2"); Change(22, "US.TM.THIRD", "release-3"); break;
            case "the Action changed once": Change(21, EventOutcomeTestData.RenewalFiled, "release-2"); break;
            case "no person": rig.Provenance(t => System.Text.RegularExpressions.Regex.Replace(t, ",?\"closedBy\":\"[^\"]*\"", string.Empty)); break;
            case "marks apart": rig.Task_[EngineEventColumns.RunId] = Guid.NewGuid().ToString("D"); break;
        }

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Should().BeEmpty();
        rig.Closes.Log.Errors.Should().BeEmpty();
        NothingRecorded(rig);

        void Change(int day, string action, string id)
        {
            rig.Changes(new DateTime(2027, 1, day), action, id);
            rig.Closes.Clock.Advance(TimeSpan.FromDays(1.5));
        }
    }

    [Fact(DisplayName = "405as must-fire: a person deletes the completion Action of a close that waits: the tries end, and nothing is listed")]
    public async Task TheActionWasDeleted_EndsTheTries()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Claims.FailCreates = true;
        await rig.RunAsync();
        rig.Kept.Single().Ended.Should().BeNull();
        rig.Closes.DeletedByAPerson();

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == CompletionCodes.DeletedByPerson && !k.Listed);
    }

    [Fact(DisplayName = "405as must-fire: a person deletes the completion Action of a close that is on the list: it leaves the list, and not before")]
    public async Task TheActionWasDeleted_LeavesTheList()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Task_["modifiedby"] = new EntityReference("systemuser", Person);
        await rig.RunAsync();
        await ShouldBeListedAsync(rig, CloseFinishCodes.ChangedSince);
        await rig.RunAsync();
        await ShouldBeListedAsync(rig, CloseFinishCodes.ChangedSince);
        rig.Closes.DeletedByAPerson();

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => k.Ended == CompletionCodes.DeletedByPerson && !k.Listed);
        NothingRecorded(rig);
    }

    [Fact(DisplayName = "405as must-fire: whether the completion Action was deleted cannot be told: the close is held up, never listed for something else")]
    public async Task TheDeletionCannotBeTold_HoldsUp()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Closes.DeletedByAPerson();
        rig.Rows.ConfirmRuns.Values.Single()["modifiedby"] = new EntityReference("systemuser", Person);
        rig.Changes(new DateTime(2027, 1, 20, 12, 0, 0), EventOutcomeTestData.RenewalFiled);
        rig.Closes.Clock.Advance(TimeSpan.FromHours(6));

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Closes.Log.Text.Should().Contain("1 held up");
        rig.Kept.Should().BeEmpty();
    }

    [Fact(DisplayName = "405as must-fire: the deletions are asked for together, in one read for the Tasks of a batch")]
    public async Task TheDeletions_AreAskedTogether()
    {
        var rig = await RowCloseRig.CreateAsync();
        for (var i = 1; i <= 3; i++)
            rig.ClosedTask(new Guid(i, 0, 0, new byte[8]), Closed);
        rig.Changes(new DateTime(2027, 1, 20, 12, 0, 0), EventOutcomeTestData.RenewalFiled);
        rig.Closes.Clock.Advance(TimeSpan.FromHours(6));
        var asked = new List<int>();
        rig.Rows.OnMany = (query, answer) =>
        {
            if (KindOf(query) == "deletions")
                asked.Add(query.Criteria.Conditions.Single().Values.Count);
            return answer();
        };

        await rig.RunAsync();

        rig.Kept.Should().HaveCount(3).And.OnlyContain(k => k.Ended == CloseFinishCodes.ReleaseChanged);
        asked.Should().Equal([6], "three Tasks, two releases");
        rig.Rows.Dataverse.Verify(d => d.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory(DisplayName = "405as: the same Task, made as those cases are, is finished when it is an ordinary one; a Task of a block is one, whatever its member is called")]
    [InlineData(MemberB)]
    [InlineData(RenewalMember)]
    public async Task AnOrdinaryTask_MadeTheSameWay_IsFinished(string member)
    {
        var rig = await RowCloseRig.CreateAsync();
        rig.ClosedTask(TaskA, Closed, member);

        (await rig.RunAsync()).Should().Be(OneFinished);
    }

    // ── A Task that names the record of its close ──

    [Theory(DisplayName = "405as must-fire: a close with a record belongs to the other source as long as there may be one, also when it was changed or cannot be read")]
    [InlineData("there")]
    [InlineData("changed")]
    [InlineData("unreadable")]
    public async Task ACloseWithARecord_IsTheOtherSources(string record)
    {
        var rig = await RowCloseRig.EndedAsync(list: true);
        if (record == "changed")
            rig.Closes.RowOf(rig.Closes.Records.Single())["modifiedby"] = new EntityReference("systemuser", Person);
        if (record == "unreadable")
            rig.Closes.RecordReadsFault = true;

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);
    }

    [Fact(DisplayName = "405as must-fire: the record of a close is gone: the close is finished with every Task of the Action, and is on the list after that")]
    public async Task ACloseWhoseRecordIsGone_IsFinishedAndListed()
    {
        var rig = await RowCloseRig.EndedAsync(list: true);
        rig.Rows.ConfirmRuns.Clear();

        (await rig.RunAsync()).Should().Be(OneFinished);
        rig.Kept.Single().Listed.Should().BeFalse("its evaluation is not there yet");
        rig.Evaluated();
        (await rig.RunAsync()).Should().Be(Nothing);

        await ShouldBeListedAsync(rig, CloseFinishCodes.CloseRecordGone);
        (await rig.Closes.ChoiceRowAsync()).Should().BeNull("nothing is left out");
        rig.Rows.Submitted.Should().ContainSingle();
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Kept.Single().Listed.Should().BeTrue();
    }

    [Fact(DisplayName = "405as must-fire: the case of a close whose record is gone ends when the Task has another close and its Action is evaluated")]
    public async Task ACloseWhoseRecordIsGone_LeavesTheListWithAnotherClose()
    {
        var rig = await RowCloseRig.EndedAsync(list: true);
        rig.Rows.ConfirmRuns.Clear();
        await rig.RunAsync();
        rig.Evaluated();
        await rig.RunAsync();
        await ShouldBeListedAsync(rig, CloseFinishCodes.CloseRecordGone);
        rig.Closes.Reopen();
        await rig.CloseAsync("nothing");

        await rig.RunAsync();

        rig.Kept.Single().Should().Match<RunCloseFinish>(k => !k.Listed && k.Ended == CloseFinishCodes.Finished);
    }

    [Theory(DisplayName = "405o: a close that is not finished and whose record was changed is finished by nobody while the record is there; once that one record is gone its Action is recorded with every Task, never with one too few, and the close is on the list")]
    [InlineData("the close")]
    [InlineData("the claim")]
    [InlineData("the choice row")]
    public async Task AChangedRecordThatIsGone_LeavesNoTaskOut(string after)
    {
        var rig = await RowCloseRig.EndedAsync(after, list: true);
        var record = rig.Closes.RowOf(rig.Closes.Records.Single());
        record["modifiedby"] = new EntityReference("systemuser", Person);

        (await rig.Closes.FinishAsync()).Finished.Should().Be(0);
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Rows.Submitted.Should().BeEmpty();
        ((await rig.Closes.ChoiceRowAsync()) is null).Should().Be(after != "the choice row", "the test's premise");

        rig.Rows.ConfirmRuns.Remove(record.Id, out _).Should().BeTrue();
        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Rows.Submitted.Should().ContainSingle();
        rig.Rows.Claims.Rows.Should().ContainSingle();
        (await CountedAsync(rig)).Should().BeEmpty("every Task is made");
        rig.Evaluated();
        (await rig.RunAsync()).Should().Be(Nothing);
        await ShouldBeListedAsync(rig, CloseFinishCodes.CloseRecordGone);
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405o: a finished close whose Action is evaluated needs its record no more: once it is gone no Action is recorded, no run is started, nothing is listed, and the choice of the Action stays; without the run every Task is made instead")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AFinishedRecordThatIsGone(bool isEvaluated, bool wasChanged)
    {
        var rig = await RowCloseRig.EndedAsync("nothing", list: true);
        var record = rig.Closes.RowOf(rig.Closes.Records.Single());
        rig.Closes.Records.Single().Started.Should().BeTrue("the test's premise");
        await rig.Closes.ShouldLeaveOutTheFirstAsync();
        if (isEvaluated)
            rig.Evaluated();
        if (wasChanged)
            record["modifiedby"] = new EntityReference("systemuser", Person);
        var (action, submitted) = (rig.Closes.ActionId, rig.Rows.Submitted.Count);

        rig.Rows.ConfirmRuns.Remove(record.Id, out _).Should().BeTrue();
        rig.Closes.Clock.Advance(TaskRowCloseSource.SubmitLimit);
        (await rig.RunAsync()).Should().Be(isEvaluated ? Nothing : OneFinished);
        rig.Closes.Clock.Advance(TaskRowCloseSource.Recent + TaskRowCloseSource.SubmitLimit);

        rig.Closes.ActionId.Should().Be(action);
        rig.Rows.Claims.Rows.Should().ContainSingle();
        if (isEvaluated)
        {
            (await rig.RunAsync()).Should().Be(Nothing);
            rig.Rows.Submitted.Should().HaveCount(submitted);
            rig.Kept.Should().BeEmpty();
            await rig.Closes.ShouldLeaveOutTheFirstAsync();
        }
        else
        {
            (await CountedAsync(rig)).Should().BeEmpty("every Task is made");
            rig.Rows.Submitted.Should().HaveCount(submitted + 1).And.OnlyContain(j => j.IdempotencyKey == rig.Rows.Submitted[0].IdempotencyKey);
        }
    }

    /// <summary>The Tasks that the evaluation of the completion Action leaves out.</summary>
    private static async Task<IReadOnlyList<RunLeftOutTask>> CountedAsync(RowCloseRig rig) => [.. (await rig.Closes.ChoiceRowAsync())?.Tasks.Where(task => !task.NotCounted) ?? []];

    [Theory(DisplayName = "405as must-fire: another release applies when the try is made than when the close was judged: nothing is recorded and no try counted; the next run judges it again")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheReleaseChangesBeforeTheTry_IsJudgedAgain(bool anotherAction)
    {
        var rig = await RowCloseRig.EndedAsync();

        (await rig.RunAsync(between: () => rig.Changes(rig.Closes.Clock.GetUtcNow().UtcDateTime, anotherAction ? EventOutcomeTestData.RenewalFiled : Cand.Code)))
            .Should().Be(new TaskCloseFinishRun(1, 0, 0, 0, 0, false));

        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);
        (await rig.RunAsync()).Should().Be(anotherAction ? Nothing : OneFinished);
        if (anotherAction)
            await ShouldBeListedAsync(rig, CloseFinishCodes.ReleaseChanged);
    }

    // ── The releases ──

    [Theory(DisplayName = "405as must-fire: a close is finished only when the release in force at the close and the one in force now declare the same Action")]
    [InlineData("another one since", CloseFinishCodes.ReleaseChanged)]
    [InlineData("none since", CloseFinishCodes.ReleaseChanged)]
    [InlineData("one only since", null)]
    [InlineData("the same since", "finished")]
    [InlineData("another one half an hour before", CloseFinishCodes.ReleaseChanged)]
    [InlineData("another one two hours before", "finished")]
    [InlineData("withdrawn before, another one before it", CloseFinishCodes.ReleaseChanged)]
    public async Task TheReleases_HaveToAgree(string change, string? end)
    {
        var rig = await RowCloseRig.EndedAsync();
        var now = Closed.UtcDateTime.AddMinutes(61);
        rig.Closes.Clock.Advance(TimeSpan.FromMinutes(70));
        switch (change)
        {
            case "another one since": rig.Changes(now, EventOutcomeTestData.RenewalFiled); break;
            case "none since": rig.Changes(now, null); break;
            case "one only since": rig.Releases.Clear(); rig.Applied(RowCloseRig.First, new DateTime(2027, 1, 1), null); rig.Changes(now, Cand.Code); break;
            case "the same since": rig.Changes(now, Cand.Code); break;
            case "another one half an hour before": Before(TimeSpan.FromMinutes(30)); break;
            case "another one two hours before": Before(TimeSpan.FromHours(2)); break;
            case "withdrawn before, another one before it":
                rig.Releases.Clear();
                rig.Applied(RowCloseRig.First, new DateTime(2027, 1, 1), EventOutcomeTestData.RenewalFiled);
                rig.Applied("withdrawn", new DateTime(2027, 1, 12), Cand.Code, withdrawn: true);
                rig.Changes(now, Cand.Code);
                break;
        }

        (await rig.RunAsync()).Finished.Should().Be(end == "finished" ? 1 : 0);

        if (end == CloseFinishCodes.ReleaseChanged)
            await ShouldBeListedAsync(rig, CloseFinishCodes.ReleaseChanged);
        if (end is null)
            rig.Kept.Should().BeEmpty();
        if (end != "finished")
            NothingRecorded(rig);

        void Before(TimeSpan time)
        {
            rig.Releases.Clear();
            rig.Applied(RowCloseRig.First, new DateTime(2027, 1, 1), EventOutcomeTestData.RenewalFiled);
            rig.Changes(Closed.UtcDateTime - time, Cand.Code);
        }
    }

    [Theory(DisplayName = "405as must-fire: the Action was recorded and evaluated, and the release declared another one since, once or twice: no second Action and no entry on the list")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TheActionChangedAfterAFinishedClose_NothingMore(int changes)
    {
        var rig = await RowCloseRig.EndedAsync("nothing");
        rig.Evaluated();
        rig.Changes(new DateTime(2027, 1, 21), EventOutcomeTestData.RenewalFiled);
        if (changes == 2)
            rig.Changes(new DateTime(2027, 1, 22), "US.TM.THIRD", "release-3");
        rig.Closes.Clock.Advance(TimeSpan.FromDays(3));

        (await rig.RunAsync()).Should().Be(Nothing);

        rig.Kept.Should().BeEmpty();
        rig.Rows.Claims.Rows.Should().ContainSingle();
        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405as must-fire: a release that cannot be read holds up only the close that needs it: nothing is counted for it, the other one is finished, and the run ends as failed")]
    public async Task AnUnreadableRelease_HoldsUpOnlyWhatNeedsIt()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Applied("release-2", new DateTime(2027, 1, 11), RowCloseRig.Unreadable);
        rig.Applied("release-3", new DateTime(2027, 1, 15), Cand.Code);
        var early = rig.ClosedTask(SiblingB, new DateTimeOffset(2027, 1, 12, 9, 0, 0, TimeSpan.Zero)).Id;

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Closes.ActionId.Should().NotBeNull();
        rig.Kept.Should().ContainSingle().Which.TaskId.Should().Be(TaskA);

        rig.Releases[1] = (rig.Releases[1].Row, Cand.Code);
        (await rig.RunAsync()).Should().Be(OneFinished);
        rig.Kept.Select(k => k.TaskId).Should().BeEquivalentTo([TaskA, early]);
    }

    // ── The person who closed it ──

    [Theory(DisplayName = "405as must-fire: nothing is recorded for a person who does not hold Read and Write on the source Action now")]
    [InlineData(AccessRights.None)]
    [InlineData(AccessRights.Read)]
    [InlineData(AccessRights.Write)]
    public async Task ThePersonMayNot_IsListed(AccessRights held)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rights.AnswerAppOnly(Person, "sprk_events", SourceAction, held);

        (await rig.RunAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 0, 0, 0, false));

        await ShouldBeListedAsync(rig, CloseFinishCodes.CloserMayNot);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: an answer about the person that does not come is never a yes: tried again, listed when the tries are spent")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoAnswerAboutThePerson_IsTriedAgain(bool comesLater)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rights.AnswerAppOnly(Person, "sprk_events", SourceAction, null);

        (await rig.RunAsync()).Should().Be(new TaskCloseFinishRun(1, 0, 0, 0, 1, false));
        NothingRecorded(rig);

        if (comesLater)
        {
            rig.Rights.AnswerAppOnly(Person, "sprk_events", SourceAction, AccessRights.Read | AccessRights.Write);
            (await rig.RunAsync()).Should().Be(OneFinished);
            return;
        }

        for (var i = 0; i < TaskCloseFinisher.MaxTries; i++)
            await rig.RunAsync();
        await ShouldBeListedAsync(rig, CloseFinishCodes.TriesSpent);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: a person whose account is disabled: whatever Dataverse answers to the question about them, nothing is recorded")]
    [InlineData(TestInfrastructure.CallerRecordAccessProbeDouble.WireShape.Denial, CloseFinishCodes.CloserMayNot)]
    [InlineData(TestInfrastructure.CallerRecordAccessProbeDouble.WireShape.Unknown, CloseFinishCodes.TriesSpent)]
    public async Task ADisabledPerson_RecordsNothing(string answer, string code)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rights.UseAppOnlyWire(answer);

        for (var i = 0; i <= TaskCloseFinisher.MaxTries; i++)
            await rig.RunAsync();

        await ShouldBeListedAsync(rig, code);
        NothingRecorded(rig);
    }

    [Theory(DisplayName = "405as must-fire: a Task that somebody changed after the close is listed, and the person is not asked about")]
    [InlineData("modifiedby")]
    [InlineData("modifiedonbehalfby")]
    public async Task ChangedByAPersonAfterTheClose_IsListed(string column)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Task_[column] = new EntityReference("systemuser", Person);

        (await rig.RunAsync()).Should().Be(Nothing);

        await ShouldBeListedAsync(rig, CloseFinishCodes.ChangedSince);
        rig.Rights.AppOnlyCalls.Should().BeEmpty();
        NothingRecorded(rig);
    }

    // ── The reads ──

    /// <summary>The reads of a run, by what they ask for.</summary>
    private static string KindOf(QueryExpression query)
    {
        bool Asks(string column, ConditionOperator how) => query.Criteria.Conditions.Any(c => c.AttributeName == column && c.Operator == how);
        if (query.EntityName == RunRecorder.RunEntity)
        {
            return Asks(RunRecorder.RunEntity + "id", ConditionOperator.In) ? query.ColumnSet.Columns.Contains(RunRecorder.IdempotencyColumn) ? "deletions" : "rows by id"
                : query.Criteria.Conditions.Any(c => c.Values.Contains(RunRecorder.CloseFinishWaitingCode)) ? "waiting"
                : query.Criteria.Conditions.Any(c => c.Values.Contains(RunRecorder.CloseFinishListedCode)) ? "listed" : "changed";
        }

        return Asks(EngineEventColumns.IntentKey, ConditionOperator.In) ? "Actions" : query.ColumnSet.Columns.Contains(EngineEventColumns.FieldProvenance) ? "marks" : "page";
    }

    [Theory(DisplayName = "405as must-fire: a read that faults, or answers nothing or too much, is never \"none\": the run throws, nothing is tried, and the next run finds the close")]
    [InlineData("page", "faults")]
    [InlineData("page", "no answer")]
    [InlineData("page", "too much")]
    [InlineData("marks", "faults")]
    [InlineData("marks", "no answer")]
    [InlineData("marks", "too much")]
    [InlineData("Actions", "faults")]
    [InlineData("Actions", "no answer")]
    [InlineData("Actions", "too much")]
    [InlineData("rows by id", "faults")]
    [InlineData("rows by id", "no answer")]
    [InlineData("rows by id", "too much")]
    [InlineData("deletions", "faults")]
    [InlineData("deletions", "no answer")]
    [InlineData("deletions", "too much")]
    [InlineData("waiting", "faults")]
    [InlineData("waiting", "no answer")]
    [InlineData("listed", "faults")]
    [InlineData("changed", "no answer")]
    public async Task AReadWithoutAWholeAnswer_IsAnError(string read, string how)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.OnMany = (query, answer) => KindOf(query) != read ? answer() : how switch
        {
            "faults" => throw new TimeoutException(),
            "no answer" => null!,
            _ => new EntityCollection([.. Enumerable.Range(0, query.TopCount!.Value + 1).Select(_ => new Entity(query.EntityName, Guid.NewGuid()))]),
        };

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Kept.Should().BeEmpty();
        NothingRecorded(rig);
        rig.Rows.OnMany = null;
        (await rig.RunAsync()).Should().Be(OneFinished);
    }

    [Fact(DisplayName = "405as must-fire: every listed close is read, a page after the other, also by the run, which ends all of those whose Task is gone")]
    public async Task ListedCloses_AreReadPageByPage()
    {
        var rig = await RowCloseRig.CreateAsync();
        var runs = rig.Rows.Runs();
        for (var i = 1; i <= RunRecorder.MaxCloseFinishRows + 1; i++)
        {
            var task = new Guid(i, 0, 0, new byte[8]);
            await runs.OpenCloseFinishAsync(
                new RunCloseFinish { TaskId = task, Close = RunCloseFinish.ValueOf(task, null, null), Ended = CloseFinishCodes.MarksApart, Listed = true }, Right, new ConfigurationBuilder().Build(), default);
        }

        var pages = 0;
        rig.Rows.OnMany = (query, answer) =>
        {
            pages += KindOf(query) == "listed" ? 1 : 0;
            return answer();
        };
        var cases = await runs.CloseFinishCasesAsync(default);
        cases.Rows.Select(c => c.Finish.TaskId).Distinct().Should().HaveCount(RunRecorder.MaxCloseFinishRows + 1);
        cases.LeftOut.Should().BeFalse();
        pages.Should().Be(2);

        await rig.RunAsync();

        rig.Kept.Should().OnlyContain(k => k.Ended == CloseFinishCodes.TaskGone && !k.Listed);
    }

    [Fact(DisplayName = "405as must-fire: when the application's own identity is not known, the run throws")]
    public async Task WithoutAnIdentity_TheRunThrows()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Rows.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        NothingRecorded(rig);
    }

    [Fact(DisplayName = "405as must-fire: a run reads a bounded number of pages and the next one goes on after the last Task: a close behind 5,000 others is finished, and a lap without an end is an error")]
    public async Task TheLap_GoesOnWhereItStopped()
    {
        var rig = await RowCloseRig.CreateAsync();
        var old = new DateTimeOffset(2027, 1, 12, 9, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= TaskRowCloseSource.MaxPages * ClosedTaskQuery.PageSize; i++)
        {
            var other = new Entity(EngineEventColumns.Table, new Guid(i, 0, 0, new byte[8]));
            foreach (var (column, value) in TaskRow(other.Id, MemberB, EventStatusCode.Completed).Attributes)
                other[column] = value;
            other["modifiedon"] = old.UtcDateTime;
            rig.Rows.Rows[other.Id] = other;
        }

        var last = rig.ClosedTask(Guid.Parse("ffffffff-0000-4000-8000-000000000001"), old).Id;
        await rig.Cache.SetAsync(EvaluateActionJobHandler.TenantKey, TaskRowCloseSource.LapResource, RowCloseRig.LapId, 1, new CloseLap(null, Closed.AddDays(-8), null));

        (await rig.RunAsync()).Should().Be(Nothing with { LeftOut = true });
        rig.Closes.Log.Text.Should().Contain("no lap over the closed Tasks was completed for more than 7 days");

        (await rig.RunAsync()).Should().Be(OneFinished);
        rig.Kept.Single().TaskId.Should().Be(last);
        rig.Closes.Log.Clear();
        await rig.RunAsync();
        rig.Closes.Log.Text.Should().NotContain("no lap over the closed Tasks");
    }

    private const string PlaceNotFound = "the place of the lap was not found; it begins again";

    [Fact(DisplayName = "405as must-fire: the cache has no place of the lap in any run, and the start is older than a lap may take: an error in every run, which ends as failed; the closes are finished all the same")]
    public async Task APlaceThatIsLostEveryTime_IsAnErrorInEveryRun()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Start = Closed.UtcDateTime - TaskRowCloseSource.LapLimit;

        foreach (var _ in new[] { 1, 2, 3 })
        {
            rig.Cache = new InMemoryTenantCache();
            rig.Closes.Log.Clear();
            await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();
            rig.Closes.Log.Errors.Should().Contain(line => line.Contains(PlaceNotFound));
        }

        rig.Rows.Submitted.Should().ContainSingle();
        rig.Closes.Log.Clear();
        (await rig.RunAsync()).Should().Be(Nothing);
        rig.Closes.Log.Errors.Should().BeEmpty("the last run kept the place");
    }

    [Fact(DisplayName = "405as: the first run after a start that is younger than a lap may take has no place of the lap, and that is no error")]
    public async Task TheFirstRun_BeginsTheLap()
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Start = Closed.UtcDateTime - TaskRowCloseSource.LapLimit + TimeSpan.FromMinutes(7);
        rig.Cache = new InMemoryTenantCache();

        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Closes.Log.Errors.Should().BeEmpty();
        rig.Closes.Log.Text.Should().Contain("the present one began at");
    }

    [Theory(DisplayName = "405as must-fire: what the cache holds is no place of a lap: as when it holds nothing")]
    [InlineData("no lap")]
    [InlineData("{}")]
    [InlineData("{\"startedAt\":\"2027-02-20T09:00:00+00:00\"}")]
    [InlineData("{\"startedAt\":\"2027-01-20T08:00:00+00:00\",\"completedAt\":\"2027-02-20T09:00:00+00:00\"}")]
    public async Task AValueThatIsNoLap_IsNone(string value)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Cache = new TenantCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance, redis: null, instanceName: null, TimeProvider.System);
        await rig.Cache.SetStringAsync(EvaluateActionJobHandler.TenantKey, TaskRowCloseSource.LapResource, RowCloseRig.LapId, 1, value);

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Closes.Log.Errors.Should().Contain(line => line.Contains(PlaceNotFound));
        rig.Closes.Log.Clear();
        await rig.RunAsync();
        rig.Closes.Log.Errors.Should().BeEmpty();
    }

    [Theory(DisplayName = "405as must-fire: the cache cannot be read or written: what was closed in the last day is finished all the same, and the run ends as failed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutTheCache_TheRecentOnesAreFinished(bool reads)
    {
        var rig = await RowCloseRig.EndedAsync();
        rig.Cache = new FaultableTenantCache(new InMemoryTenantCache()) { FailGet = _ => reads, FailSet = _ => !reads };

        await FluentActions.Awaiting(rig.RunAsync).Should().ThrowAsync<InvalidOperationException>();

        rig.Rows.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405as must-fire: a run takes at most its number of closes, and the next one takes the rest")]
    public async Task ARun_TakesItsNumberOfCloses()
    {
        var rig = await RowCloseRig.CreateAsync();
        for (var i = 1; i <= TaskCloseFinisher.PerSource + 1; i++)
            rig.ClosedTask(new Guid(i, 0, 0, new byte[8]), Closed);

        (await rig.RunAsync()).Should().Be(new TaskCloseFinishRun(50, 50, 0, 0, 0, true));
        (await rig.RunAsync()).Should().Be(OneFinished);

        rig.Rows.Claims.Rows.Should().HaveCount(51);
    }

    [Theory(DisplayName = "405as must-fire: nothing of the close is in clear on the row with its tries, in any column, or in the lines of the finisher: not the person, the outcome, the day, the moment or the close's own id")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRow_ShowsNoPersonOutcomeOrDay(bool list)
    {
        var rig = await RowCloseRig.EndedAsync(list: list);
        var closeId = rig.Closes.CloseIdOnTheTask;
        rig.Rows.ConfirmRuns.Clear();
        rig.ClosedAt("2027-01-20T09:00:00.1234567+00:00");
        rig.Closes.Log.Clear();
        rig.Closes.Clock.Advance(TimeSpan.FromDays(1)); // the row has times of its own, which are of the day it is written
        (await rig.RunAsync()).Should().Be(OneFinished);

        var row = rig.KeptRow;
        row.GetAttributeValue<string>(RunRecorder.NameColumn).Should().Be($"{RunRecorder.CloseFinishNamePrefix}{TaskA:N}");
        row.Attributes.Values.OfType<EntityReference>().Should().NotContain(r => r.Id == Person);
        var all = string.Join("\n", row.Attributes.Select(a => $"{a.Key}={a.Value switch { EntityReference r => r.Id, OptionSetValue o => o.Value, DateTime at => at.ToString("O"), var other => other }}"));
        var lines = string.Join("\n", rig.Closes.Log.Text.Split('\n').Where(line => line.Contains("[RULES-CLOSE]", StringComparison.Ordinal)));
        lines.Should().NotBeEmpty();
        List<string> parts = [Person.ToString("D"), Person.ToString("N"), "2027-01-20", "1234567", CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed).ToString()];
        if (list)
            parts.AddRange([closeId!.Value.ToString("D"), closeId.Value.ToString("N")]);
        foreach (var part in parts)
        {
            all.Should().NotContainEquivalentOf(part);
            lines.Should().NotContainEquivalentOf(part);
        }

        foreach (var part in parts.Take(4))
            rig.Closes.Log.Text.Should().NotContainEquivalentOf(part);

        var finish = System.Text.Json.Nodes.JsonNode.Parse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!["closeFinish"]!.AsObject();
        finish.Select(p => p.Key).Should().BeEquivalentTo("taskId", "close", "tries", "submittedAt", "listed");
        finish["close"]!.GetValue<string>().Should().MatchRegex("^sha256:[0-9a-f]{64}$");
    }

    [Fact(DisplayName = "405as must-fire: the value of a close is another one when any part of the close is, a part that is not given is told from an empty one, and no part runs into the next")]
    public void TheValue_StandsForEveryPart()
    {
        var run = new Guid("40900000-0000-4000-8000-00000000c105");
        const string At = "2027-01-20T09:00:00.1234567+00:00";
        var close = new TaskCloseRecord(TaskA, ContentCompletionOutcome.Completed, new DateOnly(2027, 1, 20), Person, null);

        string[] values =
        [
            RunCloseFinish.ValueOf(TaskA, close, At),
            RunCloseFinish.ValueOf(SiblingB, close, At),
            RunCloseFinish.ValueOf(TaskA, close with { Outcome = ContentCompletionOutcome.NotApplicable }, At),
            RunCloseFinish.ValueOf(TaskA, close with { ClosedOn = new DateOnly(2027, 1, 19) }, At),
            RunCloseFinish.ValueOf(TaskA, close with { ClosedBy = run }, At),
            RunCloseFinish.ValueOf(TaskA, close with { CloseId = run }, At),
            RunCloseFinish.ValueOf(TaskA, close, "2027-01-20T09:00:00.1234568+00:00"),
            RunCloseFinish.ValueOf(TaskA, close, string.Empty),
            RunCloseFinish.ValueOf(TaskA, close, null),
            RunCloseFinish.ValueOf(TaskA, close, At + run.ToString("D")),
            RunCloseFinish.ValueOf(TaskA, close, At + "\",\"" + run.ToString("D")),
            RunCloseFinish.ValueOf(TaskA, null, At),
        ];

        values.Should().OnlyHaveUniqueItems().And.OnlyContain(value => RunCloseFinish.IsValue(value));
        RunCloseFinish.ValueOf(TaskA, close with { }, At).Should().Be(values[0]);
        new[] { null, string.Empty, "v0", values[0].ToUpperInvariant(), values[0][..^1], values[0] + "0", "sha256:" + new string('g', 64) }.Should().OnlyContain(value => !RunCloseFinish.IsValue(value));
    }
}
