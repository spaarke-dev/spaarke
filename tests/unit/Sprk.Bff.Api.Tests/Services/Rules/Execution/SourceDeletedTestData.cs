using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405h (uac-r2, 2026-12-23): a renewal period's completion Action whose source Action was deleted, and every way it is not one,
/// for the tests of the two right checks that ask <see cref="SourceDeletedAction"/> (a close or confirm, and IP's completion intake).
/// </summary>
internal static class SourceDeletedTestData
{
    internal const string FeePaid = "US.PAT.MAINT.FEE.PAID";
    internal const int Period = 2;

    /// <summary>The deleted source Action. No test store holds it unless the test puts it there.</summary>
    internal static readonly Guid Source = Guid.Parse("405a0000-0000-4000-8000-0000000003a1");
    internal static readonly Guid AnotherSource = Guid.Parse("405a0000-0000-4000-8000-0000000003a2");
    internal static readonly Guid OtherRight = Guid.Parse("405a0000-0000-4000-8000-0000000003f2");

    /// <summary>
    /// The Action as the engine made it, sealed with <see cref="Source"/> as its source Action, after that Action was deleted: the link is empty, the
    /// provenance keeps the id.
    /// </summary>
    internal static Entity CompletionAction(Guid id, Guid right, Guid app)
    {
        var row = EventOutcomeTestData.EngineRow(id,
            (CreateTaskHandler.TypeCodeColumn, FeePaid),
            (EngineEventColumns.BaseDate, new DateTime(2026, 12, 8)),
            (EngineEventColumns.IntentKey, CompletionActionKey.For(right, FeePaid, Period)),
            (EngineEventColumns.EngineRight, RightReference(right)),
            (EngineEventColumns.SourceAction, Reference(Source)),
            (EngineEventColumns.FieldProvenance, Provenance(Source)),
            ("createdby", new EntityReference("systemuser", app)),
            ("versionnumber", 1L));
        row[EngineEventColumns.SourceAction] = null;
        return row;
    }

    /// <summary>What makes such an Action a refused one, by name. None of them may lead to a read of a source Action.</summary>
    internal static readonly IReadOnlyDictionary<string, Action<Entity>> Refused = new Dictionary<string, Action<Entity>>
    {
        ["the base date changed as well"] = row => row[EngineEventColumns.BaseDate] = new DateTime(2026, 12, 9),
        ["the rule version changed as well"] = row => row[EngineEventColumns.RuleVersion] = "4",
        ["the engine right changed as well"] = row => row[EngineEventColumns.EngineRight] = RightReference(OtherRight),
        ["the seal is gone as well"] = row => row[EngineEventColumns.EngineSeal] = null,
        ["the entry names another Action"] = row => row[EngineEventColumns.FieldProvenance] = Provenance(AnotherSource),
        ["there is no provenance"] = row => row[EngineEventColumns.FieldProvenance] = null,
        ["the entry has no id"] = row => row[EngineEventColumns.FieldProvenance] = """{"v":1,"fields":{"sprk_sourceaction":{"source":"Engine","hash":"x"}}}""",
        ["it is another engine Action, sealed with its id"] = row =>
        {
            row[EngineEventColumns.SourceAction] = Reference(Source);
            row[EngineEventColumns.IntentKey] = "sha256:another";
            row.Sealed();
            row[EngineEventColumns.SourceAction] = null;
        },
        ["it is another engine Action, with no entry"] = row =>
        {
            row[EngineEventColumns.IntentKey] = "sha256:another";
            row[EngineEventColumns.FieldProvenance] = null;
        },
        ["its link is set and another value changed"] = row =>
        {
            row[EngineEventColumns.SourceAction] = Reference(Source);
            row[EngineEventColumns.RuleVersion] = "4";
        },
    };

    /// <summary>What Dataverse answers when whether the source Action exists cannot be read, by name.</summary>
    internal static readonly IReadOnlyDictionary<string, Func<Task<Entity>>> Unreadable = new Dictionary<string, Func<Task<Entity>>>
    {
        ["access denied"] = () => Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Principal user is missing prvReadsprk_Event privilege" })),
        ["a time-out"] = () => Task.FromException<Entity>(new TimeoutException("dataverse")),
        ["no row in the answer"] = () => Task.FromResult<Entity>(null!),
        ["another row in the answer"] = () => Task.FromResult(new Entity(EngineEventColumns.Table, AnotherSource)),
    };

    internal static Task<Entity> NotFound() => Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" }));

    internal static Task<Entity> Exists() => Task.FromResult(new Entity(EngineEventColumns.Table, Source));

    /// <summary>What the by-id read of the source Action answers, asked again each time.</summary>
    internal static void Answers(Mock<IGenericEntityService> dataverse, Func<Task<Entity>> answer) =>
        dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Source, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).Returns(answer);

    /// <summary>How often a source Action was read by its id.</summary>
    internal static int ReadsOfTheSource(Mock<IGenericEntityService> dataverse) =>
        dataverse.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && i.Arguments[1] is Guid id && (id == Source || id == AnotherSource));

    /// <summary>Dataverse gives the Action its link back.</summary>
    internal static void LinkBack(Entity action) => action[EngineEventColumns.SourceAction] = Reference(Source);

    internal static EntityReference Reference(Guid action) => new(EngineEventColumns.Table, action);

    internal static EntityReference RightReference(Guid right) => new(EngineEventColumns.EngineRightTable, right);

    private static string Provenance(Guid source) =>
        $$$$"""{"v":1,"fields":{"sprk_sourceaction":{"source":"Engine","hash":"sha256:x","sourceAction":"{{{{source:D}}}}"}}}""";
}
