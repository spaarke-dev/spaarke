using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 402 (ebilling-r1's review of task 305): the communication Create Task flow
/// (<see cref="CommunicationCreateTaskApplyService"/>) writes <c>sprk_event</c> AS the person through <see cref="IActionSeam"/>. Run against
/// a Task the engine created (its columns built by <see cref="EngineEventCreator.BodyOf"/>, the engine create path), every write it makes
/// succeeds, because none names an engine stamp or the origin; a payload through the same seam that does name a stamp is refused.
/// </summary>
/// <remarks>The seam double forwards each request to the real <see cref="UpdateRecordActionCore"/> exactly as <c>ActionSeam.UpdateRecordAsync</c>
/// does (rendered mappings, the person's impersonation, <see cref="UpdateRecordPayloadSource.ConfirmedProposal"/>).</remarks>
public sealed class EngineTaskCommunicationApplyTests
{
    private const string Event = EngineEventColumns.Table;
    private static readonly Guid EngineTask = Guid.Parse("e4020000-0000-0000-0000-0000000e0e01");
    private static readonly Guid Action = Guid.Parse("e4020000-0000-0000-0000-0000000e0e0a");
    private static readonly Guid Caller = Guid.Parse("e4020000-0000-0000-0000-0000000e0eca");
    private static readonly Guid Communication = Guid.Parse("e4020000-0000-0000-0000-0000000e0ec0");
    private static readonly Guid Matter = Guid.Parse("e4020000-0000-0000-0000-0000000e0e3a");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();
    private readonly List<Dictionary<string, object?>> _written = [];
    private int _origin = EngineEventColumns.EngineSourceValue;

    public EngineTaskCommunicationApplyTests()
    {
        _writes.Setup(w => w.UpdateExistingRecordFieldsAsync(Event, EngineTask, It.IsAny<Dictionary<string, object?>>(), Caller, It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((_, _, fields, _, _) => _written.Add(fields))
            .Returns(Task.CompletedTask);
    }

    [Fact(DisplayName = "402: the communication undo cancels an engine-created Task as the person, naming no stamp")]
    public async Task Undo_OfAnEngineCreatedTask_Succeeds()
    {
        var result = await Service().UndoCreateTaskAsync(Communication, EngineTask, new ClaimsPrincipal(), CancellationToken.None);

        result.Should().NotBeNull();
        _written.Should().ContainSingle().Which.Keys.Should().BeEquivalentTo(["statuscode", "statecode"]);
        _written.Single().Keys.Should().NotIntersectWith(EngineEventColumns.WriterOnly).And.NotContain(EngineEventColumns.Source);
    }

    [Fact(DisplayName = "402: the communication ad-hoc Create Task's person PATCH lands on an engine-stamped Task and names no stamp")]
    public async Task AdHocCreate_WhosePatchLandsOnAnEngineTask_Succeeds()
    {
        var result = await Service().CreateAdHocAsync(Communication, new CreateAdHocTaskRequest
        {
            Subject = "Call the client",
            RegardingEntity = "sprk_matter",
            RegardingRecordId = Matter,
            FinalDueDate = new DateOnly(2027, 3, 1),
            StatusCode = 659490001,
        }, new ClaimsPrincipal(), CancellationToken.None);

        result.Should().NotBeNull();
        var fields = _written.Should().ContainSingle().Subject;
        fields.Keys.Should().Contain(["sprk_finalduedate", "statuscode"]).And.NotContain("sprk_basedate");
        fields.Keys.Should().NotIntersectWith(EngineEventColumns.WriterOnly).And.NotContain(EngineEventColumns.Source);
    }

    [Theory(DisplayName = "405h: the communication ad-hoc Create Task's base date is written to the person's own Task; on an engine Task it is refused and nothing is written")]
    [InlineData(0, true)]
    [InlineData(EngineEventColumns.EngineSourceValue, false)]
    public async Task AdHocCreate_WithABaseDate(int origin, bool written)
    {
        _origin = origin;
        var create = () => Service().CreateAdHocAsync(Communication, new CreateAdHocTaskRequest
        {
            Subject = "Call the client",
            RegardingEntity = "sprk_matter",
            RegardingRecordId = Matter,
            BaseDate = new DateOnly(2027, 1, 4),
        }, new ClaimsPrincipal(), CancellationToken.None);

        if (written)
        {
            await create.Should().NotThrowAsync();
            _written.Should().ContainSingle().Which.Keys.Should().Contain("sprk_basedate");
            return;
        }

        (await create.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Detail.Should().Contain(EngineEventRegardingLock.BaseDateReasonCode);
        _written.Should().BeEmpty();
    }

    [Theory(DisplayName = "402 must-fire: a payload through the same seam naming a stamp is refused, nothing written")]
    [InlineData(EngineEventColumns.RuleKey)]
    [InlineData(EngineEventColumns.IntentKey)]
    [InlineData(EngineEventColumns.ConfirmationState)]
    [InlineData(EngineEventColumns.EngineSeal)] // task 405h
    public async Task ASeamPayloadNamingAStamp_IsRefused(string stamp)
    {
        var result = await ForwardingSeam().UpdateRecordAsync(new UpdateRecordRequest
        {
            EntityLogicalName = Event,
            RecordId = EngineTask,
            FieldMappings = [new ActionFieldMapping(stamp, ActionFieldType.String, "FORGED", null)],
            ImpersonateSystemUserId = Caller,
        }, CancellationToken.None);

        result.Success.Should().BeFalse(stamp);
        result.Error.Should().Contain(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        _written.Should().BeEmpty();
    }

    /// <summary>The engine Task as the engine create path writes it (its own body, read back as a stored row).</summary>
    private static Entity TheEngineTask()
    {
        var body = EngineEventCreator.BodyOf(
            new EngineRunRoute(EngineRunKind.Evaluation, Guid.Parse("e4020000-0000-0000-0000-0000000e0e99")),
            new EngineEventCreate(Action, Guid.Parse("e4020000-0000-0000-0000-00000000a11e"), "sha256:" + new string('4', 64),
                new EngineEventStamp("US-PAT-OA", "7", "2027.Q1-full-draft", "sha256:" + new string('a', 64)),
                EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
            {
                Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond to Office Action" },
            });
        var row = new Entity(Event, EngineTask);
        foreach (var (key, value) in body.Where(kv => !kv.Key.Contains('@')))
            row[key] = key == EngineEventColumns.Source ? new OptionSetValue((int)value!) : value;
        return row;
    }

    private CommunicationCreateTaskApplyService Service()
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(Caller.ToString("D")));
        var generic = new Mock<IGenericEntityService>();
        generic.Setup(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());

        var seam = ForwardingSeam();
        var sut = new CommunicationCreateTaskApplyService(
            resolver.Object, generic.Object, seam, new Mock<ICommunicationEnvelopeReader>().Object,
            new RecordOwnershipResolverDouble(), NullLogger<CommunicationCreateTaskApplyService>.Instance);
        return sut;
    }

    /// <summary>An <see cref="IActionSeam"/> whose create answers the engine Task and whose update is <c>ActionSeam.UpdateRecordAsync</c>'s own path.</summary>
    private IActionSeam ForwardingSeam()
    {
        var core = new UpdateRecordActionCore(
            _writes.Object,
            new ServiceCollection()
                .AddSingleton(TheRow())
                .AddSingleton(new StampWorld().Restamper)
                .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>(),
            NullLogger.Instance);

        var seam = new Mock<IActionSeam>();
        seam.Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateTaskResult(true, EngineTask, null));
        seam.Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .Returns<UpdateRecordRequest, CancellationToken>(async (request, ct) =>
            {
                try
                {
                    var fields = await core.UpdateAsync(new UpdateRecordActionInput(
                        request.EntityLogicalName, request.RecordId,
                        request.FieldMappings?.Select(m => new RenderedFieldMapping(m.Field, TypeOf(m.Type), m.Value, m.Options)).ToList(),
                        request.LegacyFields, null, request.ImpersonateSystemUserId, UpdateRecordPayloadSource.ConfirmedProposal), ct);
                    return new UpdateRecordResult(true, fields.ToArray(), null);
                }
                catch (RecordOwnerUnresolvedException ex)
                {
                    return new UpdateRecordResult(false, [], $"{ex.RefusalCode}: {ex.Message}");
                }
            });
        return seam.Object;
    }

    private IGenericEntityService TheRow()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Event, EngineTask, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(TheEngineTask());
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
        app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == Event && q.ColumnSet.Columns.Contains(EngineEventColumns.Source)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection([new Entity(Event, EngineTask) { [EngineEventColumns.Source] = new OptionSetValue(_origin) }]));
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => EntitySetNameFixtures.SetOf(table));
        return app.Object;
    }

    private static FieldMappingType TypeOf(ActionFieldType type) => type switch
    {
        ActionFieldType.Choice => FieldMappingType.Choice,
        ActionFieldType.Boolean => FieldMappingType.Boolean,
        ActionFieldType.Number => FieldMappingType.Number,
        ActionFieldType.Lookup => FieldMappingType.Lookup,
        _ => FieldMappingType.String,
    };
}
