using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 402 (uac-r2 conditions C2, C3 and C5; owner question Q-305-1): the engine's create of an <c>sprk_event</c>
/// row through the one server create. Only the engine route may name the stamps and the origin Engine; everything else (the owner, the
/// secure flag, the Access Permission floor) runs as for any create; a duplicate intent key is the claim, held.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid EngineRunId = Guid.Parse("a0130000-0000-4000-8000-000000000402");
    private static readonly EngineRunRoute EngineRoute = new(EngineRunKind.Evaluation, EngineRunId);
    private static readonly EngineEventStamp EngineStamp = new("US-PAT-OA-NONFINAL", "7", "2027.Q1-full-draft", "sha256:" + new string('a', 64));
    private const string EngineIntentKey = "sha256:0000000000000000000000000000000000000000000000000000000000000402";

    /// <summary>The source Action (a parent event) filed under <paramref name="matter"/>.</summary>
    private void TheSourceActionUnder(Guid matter)
    {
        _world.WithRecord("sprk_event", ParentEvent, Directory.ChildBu, owningTeam: Directory.ChildTeam,
            extra: new() { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter) });
        _stamps.Row("sprk_event", ParentEvent, [("sprk_regardingmatter", "sprk_matter", matter)]);
        _shareWorld.OrdinaryChild("sprk_event", ParentEvent, ("sprk_regardingmatter", "sprk_matter", matter));
    }

    private EngineEventCreator Creator(Mock<Spaarke.Dataverse.IGenericEntityService>? reads = null) =>
        new(Service(), (reads ?? new Mock<Spaarke.Dataverse.IGenericEntityService>()).Object, NullLogger<EngineEventCreator>.Instance);

    private static EngineEventCreate TheTask(IReadOnlyDictionary<string, object?>? columns = null) =>
        new(ParentEvent, EngineIntentKey, EngineStamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = columns ?? new Dictionary<string, object?> { ["sprk_eventname"] = "Respond to Office Action" },
            MemberKey = "ssp",
        };

    // ── C5 (1): an engine create under a secure parent is owned by Secure Record Owners and stamped secure ──────────

    [Fact]
    public async Task EngineCreate_UnderASourceActionOfASecureMatter_IsOwnedBySecureRecordOwners_AndBoundToTheSecureMatter()
    {
        TheSourceActionUnder(SecureMatter);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "the engine route lifts the stamp refusal (C2)");
        var (_, id, fields) = _creates.Should().ContainSingle().Subject;
        Owner(fields).Should().Be(Directory.SecureNamedTeam, "the ownership resolver still decides the owner: secure-if-filed-under-secure (C2)");
        _stamps.Lookup("sprk_event", id, "sprk_regardingmatter").Should().Be(SecureMatter, "the core-ancestor stamp still runs (C2)");
        Bind(fields, EngineEventCreator.RegardingEventBind).Should().Be($"/sprk_events({ParentEvent:D})", "filed under its source Action (C4)");
        IntOf(fields, EngineEventColumns.Source).Should().Be(EngineEventColumns.EngineSourceValue);
        StringOf(fields, EngineEventColumns.RuleKey).Should().Be(EngineStamp.RuleKey);
        StringOf(fields, EngineEventColumns.IntentKey).Should().Be(EngineIntentKey);
        StringOf(fields, EngineEventColumns.RunId).Should().Be(EngineRunId.ToString("D"));
    }

    // ── C5 (2): an engine create under a Restricted parent inherits Restricted ─────────────────────────────────────

    [Fact]
    public async Task EngineCreate_UnderASourceActionOfARestrictedMatter_InheritsRestricted()
    {
        TheSourceActionUnder(OrdinaryMatter);
        _stamps.Set("sprk_matter", OrdinaryMatter, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted))
            .Set("sprk_event", ParentEvent, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted))
            .WithColumn("sprk_matter", InheritedAccessPermission.Column)
            .WithColumn("sprk_event", InheritedAccessPermission.Column);

        var result = await Creator().CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        var (_, id, fields) = _creates.Should().ContainSingle().Subject;
        IntOf(fields, InheritedAccessPermission.Column)
            .Should().Be(InheritedAccessPermission.Restricted, "the Access Permission floor still runs for the engine (C2)");
    }

    // ── C3 / Q-305-1: a non-engine create naming a stamp or the origin Engine is refused ──────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonEngineCreate_NamingTheOriginEngine_IsRefused_AndNothingIsCreated(bool asCaller)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Forged", sprk_source = EngineEventColumns.EngineSourceValue, sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        var outcome = await Service().CreateAsync(
            request, asCaller ? AsCaller() : RecordCreationPrincipal.ForSystem(RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull("only the engine route names the origin Engine (Q-305-1, must fire)");
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Code.Should().Be(RecordCreationService.EngineOriginRefusedCode, "the same check on the caller and the system branch");
        _createAttempts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"sprk_source\":5}", true)]
    [InlineData("{\"sprk_source\":5.0}", true)]
    [InlineData("{\"sprk_source\":5e0}", true)]
    [InlineData("{\" SPRK_SOURCE \":\" 5.0 \"}", true)]
    [InlineData("{\"sprk_source\":4}", false)]
    [InlineData("{\"sprk_source\":null}", false)]
    public void TheOriginCheck_ReadsEveryNumericFormOfEngine(string body, bool refused)
    {
        var item = new DataverseWriteItemMapper.MappedItem(body, [EngineEventColumns.Source]);

        (RecordCreationService.EngineOriginRefusal(EngineEventColumns.Table, new RecordCreationRequest(EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(item)), item, "event") is not null).Should().Be(refused, body);
    }

    [Fact]
    public async Task NonEngineSystemCreate_NamingAStamp_IsRefusedAsWriterOnly()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Forged", sprk_rulekey = "X", sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode, "no engine route, no stamps (C3)");
        _createAttempts.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task NonEngineCreate_NamingAnotherOrigin_IsNotRefusedByTheEngineCheck(int origin)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_source = origin, sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal?.Code.Should().NotBe(RecordCreationService.EngineOriginRefusedCode, "only the Engine value is the engine's (must not fire)");
        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
    }

    [Fact]
    public async Task EngineRoute_OnACallersCreate_OrAnotherTable_OrUnknown_IsAnArgumentError()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = await MappedRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_regardingevent = Lookup("sprk_event", ParentEvent) });

        await FluentActions.Awaiting(() => Service().CreateAsync(request with { EngineRoute = EngineRoute }, AsCaller(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>("a caller never writes the engine's stamps");
        await FluentActions.Awaiting(() => Service().CreateAsync(
                request with { EngineRoute = new EngineRunRoute(EngineRunKind.Unknown, EngineRunId) }, RecordCreationPrincipal.ForSystem(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        var matter = await MappedRequest("sprk_matter", new { sprk_mattername = "Acme" });
        await FluentActions.Awaiting(() => Service().CreateAsync(matter with { EngineRoute = EngineRoute }, RecordCreationPrincipal.ForSystem(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        _createAttempts.Should().BeEmpty();
    }

    // ── The claim: a duplicate intent key is "held", never a fault, and nothing is written ─────────────────────────

    [Fact]
    public async Task EngineCreate_WhoseIntentKeyIsTaken_IsTheClaimHeld()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var holder = Guid.Parse("a0130000-0000-4000-8000-0000000004c1");
        _createFaults.Enqueue(NumberTaken());
        _readBack.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_event", holder) { [EngineEventColumns.RunId] = EngineRunId.ToString("D") }]));
        var reads = new Mock<Spaarke.Dataverse.IGenericEntityService>();
        reads.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_event", holder) { [EngineEventColumns.RunId] = EngineRunId.ToString("D") }]));

        var result = await Creator(reads).CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Should().Be(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder));
        _creates.Should().BeEmpty();
        _createAttempts.Should().ContainSingle("a held claim is never retried");
    }

    [Fact]
    public void EngineCreate_ColumnsNamingAStampTheOriginOrAFiling_AreRefusedBeforeAnything()
    {
        foreach (var key in new[] { EngineEventColumns.RuleKey, EngineEventColumns.Source, "ownerid", "sprk_RegardingMatter@odata.bind" })
        {
            var act = () => EngineEventCreator.BodyOf(EngineRoute, TheTask(new Dictionary<string, object?> { [key] = "x" }));
            act.Should().Throw<ArgumentException>(key);
        }

        var unknown = () => EngineEventCreator.BodyOf(new EngineRunRoute(EngineRunKind.Unknown, EngineRunId), TheTask());
        unknown.Should().Throw<InvalidOperationException>("FR-14: never a bare engine row");
    }

    private static int? IntOf(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value)
            ? value switch
            {
                JsonElement { ValueKind: JsonValueKind.Number } element => element.GetInt32(),
                int number => number,
                OptionSetValue choice => choice.Value,
                _ => null,
            }
            : null;

    private static string? StringOf(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value)
            ? value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : value?.ToString()
            : null;
}
