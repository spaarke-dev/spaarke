using System.Data;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai.Communication;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Auth.Finance;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 167: leaving rung 5 out of an evaluation changes no filing decision, and adding its labels afterwards
/// (<see cref="IncomingAssociationResolver.AddDeferredClassificationAsync"/>) changes nothing on the row but the trail's signals.
/// The REAL resolver, status ladder and rung 5; the record-finding rungs, the AI facade and Dataverse are doubled.
/// </summary>
public sealed class DeferredClassificationTests
{
    private const int ColumnLength = 10000;
    private const string TrailColumn = "sprk_associationprovenance";
    private static readonly Guid CommunicationId = Guid.Parse("16700000-0000-4000-8000-000000000001");
    private static readonly Guid MatterA = Guid.Parse("16700000-0000-4000-8000-00000000000a");
    private static readonly Guid MatterB = Guid.Parse("16700000-0000-4000-8000-00000000000b");

    private sealed class Rung(RungKind kind, params RungMatch[] matches) : IAssociationRung
    {
        public int Calls { get; private set; }
        public RungKind Kind => kind;
        public int Order => (int)kind;

        public Task<IReadOnlyList<RungMatch>> EvaluateAsync(NormalizedMessage message, AssociationContext context, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<RungMatch>>(matches);
        }
    }

    private static RungMatch Match(RungKind kind, Guid matter, double confidence) => new()
    {
        Rung = kind,
        RegardingFieldName = "sprk_regardingmatter",
        Target = new EntityReference("sprk_matter", matter),
        Confidence = confidence,
        Provenance = $"test:{kind}",
    };

    /// <summary>One communication row with a version: a conditional write lands only at the version it names.</summary>
    private sealed class World
    {
        public Mock<IDataverseService> Dataverse { get; } = new();
        public Mock<ICommunicationClassificationAi> Classifier { get; } = new();
        public Sprk.Bff.Api.Tests.Auth.Finance.CapturingLogger<IncomingAssociationResolver> Log { get; } = new();
        public List<Dictionary<string, object>> Writes { get; } = [];
        public string? Trail { get; set; }
        public long Version { get; set; } = 41;

        /// <summary>Runs just before a conditional write is judged: what another writer did since the read.</summary>
        public Action? Meanwhile { get; set; }

        public World(string? trail = null)
        {
            Trail = trail;
            Classifier.Setup(c => c.ClassifyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CommunicationClassificationResult
                {
                    Category = "court-notice",
                    Urgency = "urgent",
                    CandidateRecordTypes = ["sprk_matter"],
                    Obligations = ["deadline-response"],
                    PrivilegeFlagged = true,
                    Rationale = "Mentions a filing deadline.",
                });
            Dataverse.Setup(d => d.RetrieveAsync("sprk_communication", CommunicationId,
                    It.Is<string[]>(c => c.Contains(TrailColumn)), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new Entity("sprk_communication", CommunicationId) { [TrailColumn] = Trail, ["versionnumber"] = Version });
            Dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync("sprk_communication", CommunicationId, It.IsAny<string>(),
                    It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Meanwhile?.Invoke();
                    if (version != Version.ToString()) throw new DBConcurrencyException("the row changed");
                    Writes.Add(new(fields));
                    Trail = (string)fields[TrailColumn];
                    Version++;
                    return Task.CompletedTask;
                });
        }

        public IncomingAssociationResolver Resolver(params IAssociationRung[] rungs) => new(
            [.. rungs, new AiClassificationRung(RungTestSupport.ScopeFactoryFor(Classifier.Object),
                Microsoft.Extensions.Options.Options.Create(new AiClassificationOptions()), NullLogger<AiClassificationRung>.Instance)],
            Dataverse.Object, Dataverse.Object, AssociationTestSupport.Mapper(), CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(), Log);

        public Task AddAsync(CancellationToken ct = default) =>
            Resolver().AddDeferredClassificationAsync(CommunicationId, RungTestSupport.Envelope(), ct);

        public int Warnings => Log.Entries.Count(e => e.Level == LogLevel.Warning);
    }

    private static string TrailOf(AssociationDecision decision) => IncomingAssociationResolver.SerializeProvenance(decision.Provenance);

    private static async Task<string> DeferredTrailAsync(params IAssociationRung[] rungs) => TrailOf(await new World().Resolver(rungs)
        .EvaluateAsync(RungTestSupport.Envelope(), new AssociationContext { DeferClassification = true }, CancellationToken.None));

    private static JsonObject Parse(string? json) => JsonNode.Parse(json!)!.AsObject();

    private static List<string> Categories(string? trail) =>
        Parse(trail)["signals"]!.AsArray().Select(s => (string)s!["category"]!).ToList();

    public static TheoryData<string> Filings => new() { "filed", "unfiled", "ambiguous", "semantic-only" };

    private static Rung[] RungsFor(string filing) => filing switch
    {
        "filed" => [new(RungKind.ExplicitReference, Match(RungKind.ExplicitReference, MatterA, 0.99)), new(RungKind.SemanticMatch)],
        "unfiled" => [new(RungKind.ExplicitReference), new(RungKind.SemanticMatch)],
        "ambiguous" => [new(RungKind.ExplicitReference, Match(RungKind.ExplicitReference, MatterA, 0.95), Match(RungKind.ExplicitReference, MatterB, 0.95)),
            new(RungKind.SemanticMatch)],
        _ => [new(RungKind.ExplicitReference), new(RungKind.SemanticMatch, Match(RungKind.SemanticMatch, MatterA, 0.8))],
    };

    [Theory]
    [MemberData(nameof(Filings))]
    public async Task Evaluate_WithoutTheClassification_DecidesTheSame_AndTheDeferredLabelsCompleteTheSameTrail(string filing)
    {
        var world = new World();
        var full = await world.Resolver(RungsFor(filing)).EvaluateAsync(RungTestSupport.Envelope(), new AssociationContext(), CancellationToken.None);
        world.Classifier.Invocations.Should().ContainSingle("the precondition: mailbox intake and previews classify in the evaluation");
        world.Classifier.Invocations.Clear();
        var rungs = RungsFor(filing);

        var deferred = await world.Resolver(rungs).EvaluateAsync(
            RungTestSupport.Envelope(), new AssociationContext { DeferClassification = true }, CancellationToken.None);

        world.Classifier.Invocations.Should().BeEmpty();
        rungs[1].Calls.Should().Be(1, "the record search still runs in the save");
        deferred.Status.Should().Be(full.Status);
        deferred.AutoFiled.Should().Be(full.AutoFiled);
        deferred.RegardingWrites.Should().BeEquivalentTo(full.RegardingWrites);
        deferred.Provenance.Candidates.Should().BeEquivalentTo(full.Provenance.Candidates, o => o.WithStrictOrdering());
        deferred.Provenance.Decision.Should().BeEquivalentTo(full.Provenance.Decision);

        world.Trail = TrailOf(deferred);
        await world.AddAsync();

        world.Trail.Should().Be(TrailOf(full), "the row ends up exactly as when the save classified");
        world.Writes.Should().ContainSingle().Which.Keys.Should().Equal(TrailColumn);
    }

    [Fact]
    public async Task AddDeferred_AFilingAndAnOverrideLandMeanwhile_BothSurvive_WithOneAiCall()
    {
        var world = new World(await DeferredTrailAsync());
        var filed = Parse(await DeferredTrailAsync(new Rung(RungKind.ExplicitReference, Match(RungKind.ExplicitReference, MatterA, 0.99))));
        filed["decision"]!["overrideReason"] = "Client asked for it"; // where the review panel writes it
        world.Meanwhile = () =>
        {
            world.Meanwhile = null;
            world.Trail = filed.ToJsonString();
            world.Version++;
        };

        await world.AddAsync();

        world.Classifier.Invocations.Should().ContainSingle("a changed row is read again, not classified again");
        var stored = Parse(world.Trail);
        ((string)stored["decision"]!["overrideReason"]!).Should().Be("Client asked for it");
        JsonNode.DeepEquals(stored["candidates"], filed["candidates"]).Should().BeTrue();
        JsonNode.DeepEquals(stored["decision"], filed["decision"]).Should().BeTrue();
        Categories(world.Trail).Should().Equal("court-notice", "privilege-flag");
        world.Warnings.Should().Be(0);
    }

    [Theory]
    [InlineData("ai-classify:category=invoice:urgency=normal:types=[]:actions=[]:x")]
    [InlineData("ai-classify:privilege-flagged (reviewer)")]
    public async Task AddDeferred_TheTrailAlreadyHoldsLabels_AsksTheAiNothing_AndWritesNothing(string provenance)
    {
        var trail = Parse(await DeferredTrailAsync());
        trail["signals"]!.AsArray().Add(new JsonObject { ["category"] = "any", ["confidence"] = 0.5, ["provenance"] = provenance });
        var world = new World(trail.ToJsonString());

        await world.AddAsync();

        world.Classifier.Invocations.Should().BeEmpty();
        world.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{ not json", 1)]
    [InlineData("[]", 1)]
    [InlineData("{\"signals\":\"text\"}", 1)]
    [InlineData(null, 0)]
    public async Task AddDeferred_ATrailThatCannotTakeLabels_IsLeftAsItIs(string? trail, int warnings)
    {
        var world = new World(trail);

        await world.AddAsync();

        world.Trail.Should().Be(trail);
        world.Classifier.Invocations.Should().BeEmpty();
        world.Writes.Should().BeEmpty();
        world.Warnings.Should().Be(warnings);
    }

    [Fact]
    public async Task AddDeferred_TheRowIsGone_StopsWithoutARetryOrAWarning()
    {
        var world = new World();
        world.Dataverse.Setup(d => d.RetrieveAsync("sprk_communication", CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, new FaultReason("Does Not Exist")));

        await world.AddAsync();

        world.Dataverse.Invocations.Should().ContainSingle();
        world.Classifier.Invocations.Should().BeEmpty();
        world.Warnings.Should().Be(0);
    }

    [Fact]
    public async Task AddDeferred_TheRowIsDeletedBeforeTheWrite_StopsWithoutARetryOrAWarning()
    {
        var world = new World(await DeferredTrailAsync());
        var writes = 0;
        world.Meanwhile = () =>
        {
            writes++;
            throw DataverseServiceClientImpl.MapConditionalUpdateFailure("sprk_communication", CommunicationId, "41",
                new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, new FaultReason("Does Not Exist")));
        };

        await world.AddAsync();

        writes.Should().Be(1);
        world.Warnings.Should().Be(0);
    }

    [Fact]
    public async Task AddDeferred_TheHostStopsDuringTheWrite_TheCancellationPropagates()
    {
        var world = new World(await DeferredTrailAsync());
        using var host = new CancellationTokenSource();
        world.Meanwhile = () =>
        {
            host.Cancel();
            throw DataverseServiceClientImpl.MapConditionalUpdateFailure(
                "sprk_communication", CommunicationId, "41", new OperationCanceledException(host.Token)); // as the Dataverse client reports it
        };

        var stopped = () => world.AddAsync(host.Token);

        await stopped.Should().ThrowAsync<OperationCanceledException>("the job must be redelivered, not marked done without labels");
        world.Warnings.Should().Be(0);
    }

    [Fact]
    public async Task AddDeferred_TheRowChangesEveryTime_GivesUpAfterThreeWrites_WithOneWarning()
    {
        var before = await DeferredTrailAsync();
        var world = new World(before);
        var attempts = 0;
        world.Meanwhile = () => { attempts++; world.Version++; };

        await world.AddAsync();

        attempts.Should().Be(3);
        world.Classifier.Invocations.Should().ContainSingle();
        world.Trail.Should().Be(before);
        world.Warnings.Should().Be(1);
    }

    [Fact]
    public async Task AddDeferred_ATrailNearTheColumnLimit_KeepsEveryCandidate_AndOnlyTheLabelsThatFit()
    {
        // Room for one more signal of rung 5's two, not for both.
        var trail = Parse(await DeferredTrailAsync(new Rung(RungKind.ExplicitReference, Match(RungKind.ExplicitReference, MatterA, 0.99))));
        var options = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default };
        var reason = trail["decision"]!.AsObject();
        reason["reason"] = "";
        reason["reason"] = new string('r', ColumnLength - 330 - trail.ToJsonString(options).Length);
        var world = new World(trail.ToJsonString(options));

        await world.AddAsync();

        world.Trail!.Length.Should().BeInRange(ColumnLength - 330, ColumnLength);
        JsonNode.DeepEquals(Parse(world.Trail)["candidates"], trail["candidates"]).Should().BeTrue();
        Categories(world.Trail).Should().HaveCount(1);
        world.Warnings.Should().Be(1, "a label that does not fit is reported");
    }
}
