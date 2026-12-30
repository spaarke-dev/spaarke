using System.Security.Claims;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;
using FactSnapshot = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>What Dataverse answers about a person and the status columns of a right.</summary>
public enum StatusRights
{
    /// <summary>Every column is granted by a field security profile of theirs.</summary>
    MayRead,

    /// <summary>Two of the three columns are granted.</summary>
    MayReadSome,

    /// <summary>No column is granted.</summary>
    MayNotRead,

    /// <summary>The columns' metadata is not answered.</summary>
    NoMetadata,

    /// <summary>The grants are not answered.</summary>
    NoGrants,

    /// <summary>Who the caller is, is not known.</summary>
    NoPerson,

    /// <summary>The lookup of the caller faults.</summary>
    PersonFaults,
}

/// <summary>
/// An Action whose plan reads the status facts: a Task that reads them, and an update of the stage. The rules, the plan and the service are the real
/// ones; Dataverse answers <see cref="Rights"/>, and the resolver the facts of a golden fixture with <see cref="Facts"/> in their place.
/// </summary>
internal sealed class StatusPreviewWorld : IFactResolver
{
    /// <summary>The status facts the rules of <see cref="Release"/> read.</summary>
    public static readonly string[] FactsRead =
        ["asset.status.lifecycle", "asset.status.stageCode", "asset.status.closedReasonCode", "asset.status.st27State", "asset.parent.lifecycle", "asset.parent.stageCode"];

    /// <summary>The value the update writes.</summary>
    public const string NewStage = "ZZ_NEW_STAGE";

    private const string Trigger = "US.PAT.OA.FINAL.MAILED";
    private const string TaskRule = "US-PAT-OA-FINAL";
    private const string FieldRule = "US-PAT-RCE";

    /// <summary>The two rules that read the status facts. The release has other rules for the same Action, which read none.</summary>
    public static readonly string[] Rules = [TaskRule, FieldRule];

    private static readonly Guid Person = Guid.Parse("40800000-0000-4000-8000-0000000000a1");
    private static readonly string[] Columns = ["sprk_lifecycle", "sprk_stageid", "sprk_closedreasonid"];

    public required EvaluationRig Rig { get; init; }

    public required Guid RightId { get; init; }

    public StatusRights Rights { get; set; }

    /// <summary>The values of <see cref="FactsRead"/>: set by default.</summary>
    public Func<string, FactValue> Facts { get; set; } = Set;

    /// <summary>How often the rights on the columns were asked: the reads of the table's metadata.</summary>
    public int Asked { get; private set; }

    /// <summary>The value of a status fact when the right has one.</summary>
    public static FactValue Set(string fact) => FactValue.OfText(ValueOf(fact));

    public static string ValueOf(string fact) => "ZZ_" + fact.Replace('.', '_').ToUpperInvariant();

    public static async Task<StatusPreviewWorld> CreateAsync()
    {
        var probe = new RulesStoreRig(); var files = Release(); var answer = await probe.ImportAsync(files.Bundle, files.Manifest); if (answer.Outcome != Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied) throw new InvalidOperationException(System.Text.Json.JsonSerializer.Serialize(answer));
        var rig = await EvaluationRig.CreateAsync(release: Release());
        var found = await rig.FindAsync(p => p.Intents.OfType<CreateTaskIntent>().Any(i => i.Rule.RuleKey == TaskRule) && p.Intents.OfType<UpdateFieldIntent>().Any(), t => t == Trigger);
        found.Should().NotBeNull("the release plans the Task and the update for some golden fixture");
        rig.Rows.AddAction(EvaluationRig.ActionId, Trigger, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        var world = new StatusPreviewWorld { Rig = rig, RightId = RulesFactTestSupport.RightIdOf(found!.Value.Fixture) };
        world.AnswerColumns();
        return world;
    }

    /// <summary>The service as production builds it, except that the server knows the Action's right, so a commit is evaluated.</summary>
    public InteractiveRulesService Service() =>
        new(Rig.Rows.Service, this, Rig.Store.Store, Rig.Executor, Rig.Recorder, Rig.Time, NullLogger<InteractiveRulesService>.Instance, callers: Callers())
        {
            RightSource = (_, _, _) => Task.FromResult(ActionRightCheck.Matches),
        };

    public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        var snapshot = (await Rig.Facts.ResolveAsync(request, cancellationToken)).Snapshot!;
        return FactResolution.Found(new FactSnapshot
        {
            RightId = snapshot.RightId,
            FamilyId = snapshot.FamilyId,
            ContractVersion = snapshot.ContractVersion,
            ReferenceRelease = snapshot.ReferenceRelease,
            AsOf = snapshot.AsOf,
            ActionId = snapshot.ActionId,
            Source = snapshot.Source,
            Facts = EngineFacts.Create(
                snapshot.Facts.Names.Union(FactsRead).Select(n => KeyValuePair.Create(n,
                    FactsRead.Contains(n) ? Facts(n) : snapshot.Facts.TryGet(n, out var value) ? value : FactValue.Null)),
                snapshot.Facts.Links),
            NullFacts = snapshot.NullFacts,
        });
    }

    /// <summary>The committed release, in which one rule reads the status facts and another updates the stage.</summary>
    private static (byte[] Bundle, byte[] Manifest) Release() => RulesReleaseFiles.WithRules(Rules, rule =>
    {
        var tests = rule["match"]!["tests"]!.AsArray();
        foreach (var fact in FactsRead)
            tests.Add(new JsonObject { ["attr"] = fact, ["test"] = "notIn", ["values"] = new JsonArray("NO_SUCH_CODE"), ["matchesNull"] = true });
        if (rule["ruleKey"]!.GetValue<string>() != FieldRule)
            return;
        rule["ruleType"] = "FieldDerivation";
        foreach (var part in new[] { "members", "closureGroups", "priorSetPolicy" })
            rule.Remove(part);
        foreach (var source in rule["sources"]!.AsArray())
            source!.AsObject().Remove("member");
        rule["hitPolicy"] = "Collect";
        rule["outcomes"] = new JsonArray(new JsonObject
        {
            ["type"] = "UpdateField",
            ["gate"] = "Confirm",
            ["field"] = "asset.status.stageCode",
            ["valueKind"] = "code",
            ["value"] = NewStage,
        });
    });

    private ICallerSystemUserResolver Callers()
    {
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).Returns(() => Rights switch
        {
            StatusRights.NoPerson => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
            StatusRights.PersonFaults => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
            _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
        });
        return callers.Object;
    }

    private void AnswerColumns()
    {
        Rig.Rows.Mock.Setup(e => e.GetColumnMetadataAsync("sprk_ipright", It.IsAny<CancellationToken>())).Returns(() =>
        {
            Asked++;
            return Rights == StatusRights.NoMetadata
                ? Task.FromException<IReadOnlyDictionary<string, ColumnMetadata>>(new TimeoutException())
                : Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(Columns.ToDictionary(c => c, c => new ColumnMetadata(c, null, null, true, null)));
        });
        Rig.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "fieldpermission" || q.EntityName == "role"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (Rights == StatusRights.NoGrants)
                    return Task.FromException<EntityCollection>(new TimeoutException());
                var asked = query.LinkEntities.Single();
                var granted = query.EntityName == "fieldpermission" && asked.LinkToEntityName == "systemuserprofiles" && asked.LinkCriteria.Conditions.Single().Values.Contains(Person)
                    ? Rights switch { StatusRights.MayRead => Columns, StatusRights.MayReadSome => Columns[1..], _ => [] }
                    : [];
                return Task.FromResult(new EntityCollection(granted.Select(c =>
                    new Entity("fieldpermission", Guid.NewGuid()) { ["attributelogicalname"] = c, ["entityname"] = "sprk_ipright" }).ToList()));
            });
    }
}
