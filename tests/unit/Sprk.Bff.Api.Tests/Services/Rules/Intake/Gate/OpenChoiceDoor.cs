using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;
using EvaluationAction = Spaarke.Rules.Evaluation.EvaluationAction;
using TaskChoices = Spaarke.Rules.Evaluation.TaskChoices;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// The check of the Tasks to leave out, opened (task 408b-2): over the committed release and one golden fact fixture, whose facts every right has here.
/// </summary>
internal sealed class OpenChoiceDoor
{
    private readonly OneRight _facts;
    private readonly RunRowsFake _rows;

    private OpenChoiceDoor(EvaluationRig rig, string fixture)
    {
        _rows = rig.Rows;
        _facts = new OneRight(rig.Facts, RulesFactTestSupport.RightIdOf(fixture));
        Service = new InteractiveRulesService(rig.Rows.Service, _facts, rig.Store.Store, rig.Time, NullLogger<InteractiveRulesService>.Instance, events: Docket.Reader());
        var services = new ServiceCollection().AddSingleton(Service).AddSingleton(rig.Recorder).AddSingleton(rig.Rows.Service).BuildServiceProvider();
        Door = new TaskChoiceDoor(services, NullLogger<TaskChoiceDoor>.Instance) { IsOpen = true };
        Shut = new TaskChoiceDoor(services, NullLogger<TaskChoiceDoor>.Instance);
        Closing = new TaskChoiceDoor(services, NullLogger<TaskChoiceDoor>.Instance) { ClosingTakesAList = true };

        _rows.Mock.Setup(e => e.GetColumnMetadataAsync(IpNumbering.RightTable, It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(StatusColumns()));
        _rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "fieldpermission" || q.EntityName == "role"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(new EntityCollection(query.EntityName == "role"
                ? []
                : [.. StatusGrants.Select(column => new Entity("fieldpermission") { ["entityname"] = IpNumbering.RightTable, ["attributelogicalname"] = column })])));
    }

    /// <summary>The right's three status columns.</summary>
    internal static readonly string[] ThreeStatusColumns = ["sprk_lifecycle", "sprk_stageid", "sprk_closedreasonid"];

    /// <summary>The same door as every environment has it: nobody opened it.</summary>
    internal TaskChoiceDoor Shut { get; }

    /// <summary>The door of the closings alone, opened.</summary>
    internal TaskChoiceDoor Closing { get; }

    /// <summary>What the metadata of the rights table says about its status columns: field-secured.</summary>
    internal Func<IReadOnlyDictionary<string, ColumnMetadata>> StatusColumns { get; set; } =
        () => ThreeStatusColumns.ToDictionary(column => column, column => new ColumnMetadata(column, "Lookup", true, true, null));

    /// <summary>The status columns a field security profile gives the person.</summary>
    internal IReadOnlyList<string> StatusGrants { get; set; } = ThreeStatusColumns;

    /// <summary>The rows, as Dataverse answers them.</summary>
    internal IGenericEntityService Dataverse => _rows.Service;

    /// <summary>The writes that reached Dataverse.</summary>
    internal IEnumerable<string> Writes => _rows.Calls.Where(call => !call.StartsWith("retrieve", StringComparison.Ordinal));

    /// <summary>What the source gives in place of the fixture's facts.</summary>
    internal Func<EngineFacts, EngineFacts> Given { set => _facts.Given = value; }

    /// <summary>Whether the source finds no right.</summary>
    internal bool NoRight { set => _facts.NoRight = value; }

    internal InteractiveRulesService Service { get; }

    internal TaskChoiceDoor Door { get; }

    /// <summary>The events of the right that the person can read. None at first.</summary>
    internal CallerDocket Docket { get; } = new();

    /// <summary>The facts that were asked for.</summary>
    internal List<FactRequest> FactReads => _facts.Requests;

    /// <summary>What a read of the facts throws.</summary>
    internal Exception? Fault { set => _facts.Fault = value; }

    /// <summary>What the metadata of the run table says about the column of the reasons.</summary>
    internal Func<IReadOnlyDictionary<string, ColumnMetadata>> ReasonColumn { set => _rows.ReasonColumn = value; }

    /// <summary>A door over <paramref name="rig"/> and the facts of <paramref name="fixture"/>.</summary>
    internal static OpenChoiceDoor Over(EvaluationRig rig, string fixture) => new(rig, fixture);

    /// <summary>The drafting service of a host that has no reader of the right's events.</summary>
    internal static InteractiveRulesService WithoutADocket(EvaluationRig rig, string fixture) =>
        new(rig.Rows.Service, new OneRight(rig.Facts, RulesFactTestSupport.RightIdOf(fixture)), rig.Store.Store, rig.Time, NullLogger<InteractiveRulesService>.Instance);

    /// <summary>A door for Actions of the code <paramref name="code"/>, whose plan has at least two Tasks that can be left out.</summary>
    internal static async Task<OpenChoiceDoor> CreateAsync(string code = Cand.Code)
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(plan => plan.Intents.Count(TaskChoices.CanBeLeftOut) >= 2, trigger => trigger == code);
        found.Should().NotBeNull($"the committed release plans two such Tasks for {code} and some fixture");
        return new OpenChoiceDoor(rig, found!.Value.Fixture);
    }

    /// <summary>The Tasks that can be left out of the Action <paramref name="candidate"/> would get with the number <paramref name="entry"/>.</summary>
    internal async Task<IReadOnlyList<CreateTaskIntent>> TasksAsync(DocketCandidate candidate, int entry = 1, DateOnly? date = null, string? code = null)
    {
        var action = new EvaluationAction
        {
            ActionId = CandidateActionRecorder.ActionIdOf(candidate.Id, entry).ToString("D"),
            TypeCode = code ?? candidate.Resolution.ActionTypeCode,
            BaseDate = LocalDate.FromDateOnly(date ?? candidate.OfficeDate),
        };
        var plan = (await Service.DraftAsync(action, candidate.RightId, Cand.User(), CancellationToken.None)).Value!.Plan;
        FactReads.Clear();
        return [.. plan.Intents.Where(TaskChoices.CanBeLeftOut).Cast<CreateTaskIntent>()];
    }

    /// <summary>The Tasks that can be left out of <paramref name="action"/>.</summary>
    internal async Task<IReadOnlyList<CreateTaskIntent>> TasksAsync(EvaluationAction action, Guid rightId)
    {
        var plan = (await Service.DraftAsync(action, rightId, Cand.User(), CancellationToken.None)).Value!.Plan;
        FactReads.Clear();
        return [.. plan.Intents.Where(TaskChoices.CanBeLeftOut).Cast<CreateTaskIntent>()];
    }

    /// <summary>What a person sends to leave out <paramref name="task"/>.</summary>
    internal static LeaveOutRequest Ask(CreateTaskIntent task, string? reason = "agreed with the client") => new(task.IntentId, LocalDatePattern.Iso.Format(task.DueDate!.Value), reason);

    private sealed class OneRight(IFactResolver inner, Guid right) : IFactResolver
    {
        public List<FactRequest> Requests { get; } = [];

        public Exception? Fault { get; set; }

        public Func<EngineFacts, EngineFacts> Given { get; set; } = facts => facts;

        public bool NoRight { get; set; }

        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Fault is { } fault)
                throw fault;
            if (NoRight)
                return FactResolution.NotFound;
            var read = (await inner.ResolveAsync(new FactRequest
            {
                RightId = right,
                AsOf = request.AsOf,
                Caller = request.Caller,
                FamilyId = request.FamilyId,
                ActionId = request.ActionId,
            }, cancellationToken)).Snapshot!;
            return FactResolution.Found(new FactSnapshot
            {
                RightId = read.RightId,
                FamilyId = read.FamilyId,
                ContractVersion = read.ContractVersion,
                ReferenceRelease = read.ReferenceRelease,
                AsOf = read.AsOf,
                ActionId = read.ActionId,
                Source = read.Source,
                Facts = Given(read.Facts),
                NullFacts = read.NullFacts,
            });
        }
    }
}
