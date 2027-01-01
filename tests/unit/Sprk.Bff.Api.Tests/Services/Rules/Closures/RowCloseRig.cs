using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using static Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405as: <see cref="TaskRowCloseSource"/> over the rows of <see cref="ListCloseRig"/>, with the recorded start, the releases, the person's rights and the cache. Every run
/// builds the source anew, so nothing but the rows and the cache goes from one run to the next.
/// </summary>
internal sealed class RowCloseRig
{
    internal static readonly Guid Team = Guid.Parse("40900000-0000-4000-8000-0000000000d2");
    internal const string First = "release-1";

    private RowCloseRig(ListCloseRig closes)
    {
        Closes = closes;
        closes.Rows.OtherTables = Other;
        Applied(First, new DateTime(2027, 1, 1), Cand.Code);
        Rights.AnswerAppOnly(Person, "sprk_events", SourceAction, AccessRights.Read | AccessRights.Write);
    }

    /// <summary>The rows of a closure rig, and a lap that was completed a moment ago.</summary>
    internal static async Task<RowCloseRig> CreateAsync()
    {
        var rig = new RowCloseRig(await ListCloseRig.CreateAsync());
        var now = rig.Closes.Clock.GetUtcNow();
        await rig.Cache.SetAsync(EvaluateActionJobHandler.TenantKey, TaskRowCloseSource.LapResource, LapId, 1, new CloseLap(null, now, now));
        return rig;
    }

    internal const string LapId = "closed-tasks";

    /// <summary>A Task a person closed without a list, when the process ended after the step <paramref name="after"/>; <paramref name="on"/>: the day the person gave.</summary>
    internal static async Task<RowCloseRig> EndedAsync(string after = "the close", bool list = false, DateOnly? on = null)
    {
        var rig = await CreateAsync();
        await rig.CloseAsync(after, list ? rig.Closes.TheFirst : null, on: on);
        return rig;
    }

    /// <summary>A person closes the Task now, and the process ends after the step <paramref name="after"/>.</summary>
    internal async Task CloseAsync(string after = "the close", IReadOnlyList<LeaveOutRequest>? leaveOut = null, string outcome = "Completed", DateOnly? on = null)
    {
        ListCloseTests.EndAfter(Closes, after);
        await Rows.Service().CloseAsync(TaskA, Request(outcome, on) with { LeaveOut = leaveOut }, Closes.Caller(), bulk: false, "corr-405as", CancellationToken.None);
        ListCloseTests.EndAfter(Closes, "nothing");
        ClosedAt(Closes.Clock.GetUtcNow());
    }

    /// <summary>What the source answers a run that starts now.</summary>
    internal Task<UnfinishedCloses> ReadNowAsync() => Source().ReadAsync(Closes.Clock.GetUtcNow() - TaskCloseFinisher.Pause, TaskCloseFinisher.PerSource, CancellationToken.None);

    /// <summary>How often Dataverse was asked for rows.</summary>
    internal int Reads => Rows.Dataverse.Invocations.Count(i => i.Method.Name.StartsWith("Retrieve", StringComparison.Ordinal));

    /// <summary>Changes what the row with the tries says about the close, without a trace of who did it.</summary>
    internal void KeptFinish(Action<JsonObject> edit)
    {
        var document = JsonNode.Parse(KeptRow.GetAttributeValue<string>(RunRecorder.ResultColumn))!.AsObject();
        edit(document["closeFinish"]!.AsObject());
        KeptRow[RunRecorder.ResultColumn] = document.ToJsonString();
    }

    internal ListCloseRig Closes { get; }

    internal ClosureTestRig Rows => Closes.Rows;

    internal Entity Task_ => Closes.Task_;

    internal CallerRecordAccessProbeDouble Rights { get; } = new();

    internal ITenantCache Cache { get; set; } = new InMemoryTenantCache();

    /// <summary>The recorded start; null: none is recorded.</summary>
    internal DateTime? Start { get; set; } = new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    internal List<Guid> Teams { get; } = [Team];

    /// <summary>The applied releases, oldest first, each with what its catalog declares for a completed Task; "unreadable": its content cannot be read.</summary>
    internal List<(ReleaseRow Row, string? Action)> Releases { get; } = [];

    /// <summary>The releases whose content was read.</summary>
    internal List<string> ContentReads { get; } = [];

    internal const string Unreadable = "unreadable";

    internal void Applied(string id, DateTime on, string? action, bool withdrawn = false) => Releases.Add((new ReleaseRow(
        Guid.NewGuid(), id, id, "sha256:" + new string('a', 64), "1.0", withdrawn ? 1 : 0, withdrawn ? RuleSetService.RuleSetRetired : RuleSetService.RuleSetPublished, on, null, null), action));

    /// <summary>The applied release changes at <paramref name="on"/>, for the closes and for the source.</summary>
    internal void Changes(DateTime on, string? action, string id = "release-2")
    {
        Applied(id, on, action);
        if (action != Unreadable)
            Rows.Catalog = EventOutcomeTestData.Catalog(moreRenewalOutcomes: null, action);
    }

    internal TaskRowCloseSource Source() => new(
        Rows.Dataverse.Object, Rows.Runs(), Rows.Enqueuer(), new RuleStore(null!, null!, null!, NullLogger<RuleStore>.Instance),
        new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), Rights, Cache, new ConfigurationBuilder().Build(), Closes.Clock, Closes.Log.For<TaskRowCloseSource>())
    {
        ReleasesSource = (since, _) => Task.FromResult<IReadOnlyList<ReleaseRow>>(InForceSince(since)),
        ContentSource = (id, _) =>
        {
            ContentReads.Add(id);
            return Task.FromResult(Releases.Single(r => r.Row.ReleaseId == id).Action is var action && action == Unreadable
                ? new ReleaseContentRead(ReleaseContentState.Broken)
                : new ReleaseContentRead(ReleaseContentState.Found, new ReleaseBundleContent
                {
                    ReleaseId = id,
                    VersionLabel = id,
                    Rules = [],
                    Calendars = null,
                    Parameters = [],
                    Catalog = EventOutcomeTestData.Catalog(moreRenewalOutcomes: null, action),
                    SignalMaps = [],
                }));
        },
    };

    private IReadOnlyList<ReleaseRow> InForceSince(DateTimeOffset since)
    {
        var rows = Releases.Select(r => r.Row).OrderByDescending(r => r.AppliedOn).ToList();
        var inForce = rows.FindIndex(r => r.IsPublished && r.AppliedOn <= since.UtcDateTime);
        return inForce < 0 ? rows : rows.Take(inForce + 1).ToList();
    }

    /// <summary>One run of the finisher with this source alone, a pause after now.</summary>
    internal Task<TaskCloseFinishRun> RunAsync() => Closes.FinishAsync(Source());

    /// <summary>One run with something that happens between the source's read and its first try.</summary>
    internal Task<TaskCloseFinishRun> RunAsync(Action between) => Closes.FinishAsync(new BetweenReadAndTry(Source(), between));

    /// <summary>The rows with the tries of a close.</summary>
    internal IReadOnlyList<RunCloseFinish> Kept =>
        [.. Rows.ConfirmRuns.Values.Select(r => RulesRunState.TryParse(r.GetAttributeValue<string>(RunRecorder.ResultColumn))?.CloseFinish).OfType<RunCloseFinish>()];

    internal Entity KeptRow => Rows.ConfirmRuns[RunRecorder.CloseFinishIdFor(TaskA)];

    /// <summary>The evaluation of the completion Action starts: its run is stored.</summary>
    internal void Evaluated(Guid? actionId = null)
    {
        var action = actionId ?? Closes.ActionId!.Value;
        var run = RunRecorder.RunIdFor(action, Right, EvaluateActionJobHandler.DefaultPassKey);
        Rows.ConfirmRuns[run] = new Entity(RunRecorder.RunEntity, run)
        {
            RowVersion = "1",
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [RunRecorder.NameColumn] = "Rules run",
            [RunRecorder.ResultColumn] = new RulesRunState
            {
                RunId = run,
                ActionEventId = action,
                RightId = Right,
                PassKey = EvaluateActionJobHandler.DefaultPassKey,
                EvaluatedAt = "2027-01-20T09:00:00Z",
                Status = RulesRunStatus.Completed,
            }.Serialize(),
            ["createdby"] = new EntityReference("systemuser", Engine),
            ["modifiedby"] = new EntityReference("systemuser", Engine),
            ["modifiedon"] = Closes.Clock.GetUtcNow().UtcDateTime,
        };
    }

    /// <summary>Sets the moment the Task's provenance gives, without a write of the row.</summary>
    internal void ClosedAt(DateTimeOffset at) => ClosedAt(at.ToString("O", CultureInfo.InvariantCulture));

    internal void ClosedAt(string at) => Provenance(text => Regex.Replace(text, "\"at\":\"[^\"]*\"", $"\"at\":\"{at}\""));

    /// <summary>Changes the Task's provenance, without a trace of who did it.</summary>
    internal void Provenance(Func<string, string> edit) => Task_[EngineEventColumns.FieldProvenance] = edit((string)Task_[EngineEventColumns.FieldProvenance]);

    /// <summary>Another Task of the block that <see cref="Person"/> closed as completed at <paramref name="at"/>.</summary>
    internal Entity ClosedTask(Guid id, DateTimeOffset at, string member = MemberB, Func<Entity, Entity>? change = null, DateOnly? on = null)
    {
        var row = TaskRow(id, member, EventStatusCode.Completed);
        var day = on ?? DateOnly.FromDateTime(at.UtcDateTime);
        var choice = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed);
        var run = ClosureRunId.For(id, choice);
        row[EngineEventColumns.CompletionOutcome] = new OptionSetValue(choice);
        row[EventStateColumns.CompletedDate] = day.ToDateTime(TimeOnly.MinValue);
        row[EngineEventColumns.RunId] = run.ToString("D");
        row[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null, [(EngineEventColumns.CompletionOutcome, FieldProvenanceEntry.For(FieldValueSource.Human, choice, run) with
        {
            At = at.ToString("O", CultureInfo.InvariantCulture), ClosedBy = Person.ToString("D"), ClosedOn = day.ToString(EngineEventWriter.ClosedOnFormat, CultureInfo.InvariantCulture),
        })]);
        row["modifiedon"] = at.UtcDateTime;
        row["modifiedby"] = new EntityReference("systemuser", Engine);
        return Rows.Rows[id] = change?.Invoke(row) ?? row;
    }

    /// <summary>The right people see on the Task.</summary>
    internal void Shown(Guid right) => Task_[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, right);

    private EntityCollection Other(QueryExpression query) => query.EntityName switch
    {
        "environmentvariabledefinition" => new([new Entity(query.EntityName, Guid.NewGuid()) { ["type"] = new OptionSetValue(100000000) }]),
        "environmentvariablevalue" when Start is { } start => new([new Entity(query.EntityName, ClosedTaskQuery.StartValueRowId)
        {
            ["value"] = start.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), ["createdon"] = start, ["modifiedon"] = start,
        }]),
        "businessunit" => new([new Entity(query.EntityName, Guid.Parse("40900000-0000-4000-8000-0000000000d3"))]),
        "team" => new([.. Teams.Select(id => new Entity(query.EntityName, id))]),
        _ => new EntityCollection(),
    };

    private sealed class BetweenReadAndTry(ITaskCloseSource source, Action between) : ITaskCloseSource
    {
        private bool _done;

        public string Name => source.Name;

        public Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct) => source.ReadAsync(before, most, ct);

        public Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct)
        {
            if (!_done)
                between();
            _done = true;
            return source.ClaimTryAsync(close, ct);
        }

        public Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct) => source.FinishedAsync(close, actionId, submitted, ct);

        public Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct) => source.StopAsync(close, code, listed, ct);
    }
}
