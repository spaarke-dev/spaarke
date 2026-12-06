using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// The profile layer compiler and its escalate-only ratchet (specialist-legal-agents-contracts-r2 task 003; spec FR-15,
/// FR-04, FR-16, FR-03). Pure domain logic (ADR-038 domain-logic KEEP category): no mocks, no I/O.
///
/// In scope: gate floor raise allowed / lower refused; tools and model tiers narrow allowed / widen refused, including a
/// later layer re-adding what an earlier one removed; default model tier inside the allowed set or refused, never picked
/// by the compiler; locked firm position override refused, unlocked override applied, new topic added; a lower layer
/// cannot lock or claim firm authority through Source, nor dodge a lock with a case-variant side; missing, incomplete or
/// invalid firm layer refuses (never a default profile); duplicate layers refuse; malformed lower-layer input is ignored
/// and reported; the version hash is stable across runs, independent of layer input order, and changes with any input.
/// </summary>
public class AgentProfileCompilerTests
{
    private readonly AgentProfileCompiler _sut = new();

    // =========================================================================================
    // Builders
    // =========================================================================================

    private static AgentPosition Position(
        string topicId, string text, string source, string side = "mutual", bool locked = false) =>
        new() { TopicId = topicId, OnBehalfOf = side, Text = text, Locked = locked, Source = source };

    /// <summary>A complete firm layer: floor Tier2a, three tools, all three tiers (default Standard), one locked and one unlocked position.</summary>
    private static ProfileLayer Firm(params AgentPosition[] extra) => new()
    {
        Kind = ProfileLayerKind.Firm,
        GateFloor = GateRiskTier.Tier2a,
        AllowedTools = ["review_nda", "review_contract", "export_playbook"],
        AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard, AiModelTier.Reasoning],
        DefaultModelTier = AiModelTier.Standard,
        Positions =
        [
            Position("nda.term", "Two years from disclosure.", "firm", locked: true),
            Position("nda.governing-law", "England and Wales.", "firm"),
            .. extra,
        ],
    };

    private static ProfileLayer Layer(ProfileLayerKind kind, params AgentPosition[] positions) =>
        new() { Kind = kind, Positions = positions };

    private static string Name(ProfileLayerKind kind) => AgentProfileCompiler.LayerName(kind);

    private CompiledAgentProfile CompileOk(params ProfileLayer[] layers)
    {
        var result = _sut.Compile(layers);
        result.IsCompiled.Should().BeTrue(result.Refusal?.Detail);
        return result.Profile!;
    }

    // =========================================================================================
    // Four valid layers
    // =========================================================================================

    [Fact]
    public void Compile_FourValidLayers_ReturnsPositionsFloorNarrowedToolsAndTiersAndHash()
    {
        var layers = new[]
        {
            Firm(),
            Layer(ProfileLayerKind.Role, Position("nda.residuals", "No residuals clause.", "role"))
                with { GateFloor = GateRiskTier.Tier2b, AllowedTools = ["review_nda", "review_contract"] },
            Layer(ProfileLayerKind.Person, Position("nda.governing-law", "New York.", "person"))
                with { AllowedModelTiers = [AiModelTier.Standard, AiModelTier.Reasoning], DefaultModelTier = AiModelTier.Reasoning },
            Layer(ProfileLayerKind.Matter) with { GateFloor = GateRiskTier.Tier3, AllowedTools = ["review_nda"] },
        };

        var result = _sut.Compile(layers);

        result.IsCompiled.Should().BeTrue();
        result.Violations.Should().BeEmpty();
        var profile = result.Profile!;
        profile.Positions.Should().Equal(
            Position("nda.term", "Two years from disclosure.", "firm", locked: true),
            Position("nda.governing-law", "New York.", "person"),
            Position("nda.residuals", "No residuals clause.", "role"));
        profile.GateFloor.Should().Be(GateRiskTier.Tier3);
        profile.AllowedTools.Should().Equal("review_nda");
        profile.AllowedModelTiers.Should().Equal(AiModelTier.Standard, AiModelTier.Reasoning);
        profile.DefaultModelTier.Should().Be(AiModelTier.Reasoning);
        profile.Layers.Should().Equal(ProfileLayerKind.Firm, ProfileLayerKind.Role, ProfileLayerKind.Person, ProfileLayerKind.Matter);
        profile.VersionHash.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
    }

    [Fact]
    public void Compile_FirmLayerOnly_CompilesTheFirmValues()
    {
        var profile = CompileOk(Firm());

        profile.GateFloor.Should().Be(GateRiskTier.Tier2a);
        profile.AllowedTools.Should().Equal("export_playbook", "review_contract", "review_nda");
        profile.DefaultModelTier.Should().Be(AiModelTier.Standard);
        profile.Layers.Should().Equal(ProfileLayerKind.Firm);
    }

    // =========================================================================================
    // Gate floor: only rises
    // =========================================================================================

    [Theory]
    [InlineData(ProfileLayerKind.Role)]
    [InlineData(ProfileLayerKind.Person)]
    [InlineData(ProfileLayerKind.Matter)]
    public void Compile_LowerLayerRaisesGateFloor_FloorRises(ProfileLayerKind kind)
    {
        var profile = CompileOk(Firm(), Layer(kind) with { GateFloor = GateRiskTier.Tier4 });

        profile.GateFloor.Should().Be(GateRiskTier.Tier4);
    }

    [Theory]
    [InlineData(ProfileLayerKind.Role)]
    [InlineData(ProfileLayerKind.Person)]
    [InlineData(ProfileLayerKind.Matter)]
    public void Compile_LowerLayerLowersGateFloor_ViolationAndFirmFloorStays(ProfileLayerKind kind)
    {
        var result = _sut.Compile([Firm(), Layer(kind) with { GateFloor = GateRiskTier.Tier0 }]);

        result.Profile!.GateFloor.Should().Be(GateRiskTier.Tier2a);
        result.Violations.Should().ContainSingle()
            .Which.Should().Match<RatchetViolation>(v => v.Kind == RatchetViolationKind.GateFloorLowered && v.Layer == kind);
    }

    [Fact]
    public void Compile_MatterLowersFloorRaisedByPerson_ViolationAndPersonFloorStays()
    {
        // The floor is checked against what is in force, not only against the firm: Tier2b is above the firm's Tier2a
        // but below the person's Tier3.
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Person) with { GateFloor = GateRiskTier.Tier3 },
            Layer(ProfileLayerKind.Matter) with { GateFloor = GateRiskTier.Tier2b },
        ]);

        result.Profile!.GateFloor.Should().Be(GateRiskTier.Tier3);
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.GateFloorLowered && v.Layer == ProfileLayerKind.Matter);
    }

    [Fact]
    public void Compile_LowerLayerUndefinedGateTier_ViolationAndFloorStays()
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person) with { GateFloor = (GateRiskTier)99 }]);

        result.Profile!.GateFloor.Should().Be(GateRiskTier.Tier2a);
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.InvalidValue);
    }

    // =========================================================================================
    // Tools: only narrow
    // =========================================================================================

    [Fact]
    public void Compile_LowerLayerNarrowsTools_ToolsNarrow()
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person) with { AllowedTools = ["review_nda"] }]);

        result.Profile!.AllowedTools.Should().Equal("review_nda");
        result.Violations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProfileLayerKind.Person)]
    [InlineData(ProfileLayerKind.Matter)]
    public void Compile_LowerLayerWidensTools_ViolationAndNoToolAdded(ProfileLayerKind kind)
    {
        var result = _sut.Compile([Firm(), Layer(kind) with { AllowedTools = ["review_nda", "delete_matter"] }]);

        result.Profile!.AllowedTools.Should().Equal("review_nda").And.NotContain("delete_matter");
        result.Violations.Should().ContainSingle()
            .Which.Should().Match<RatchetViolation>(v =>
                v.Kind == RatchetViolationKind.ToolsWidened && v.Layer == kind && v.Subject == "delete_matter");
    }

    [Fact]
    public void Compile_MatterReAddsToolRemovedByPerson_ViolationAndToolStaysRemoved()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Person) with { AllowedTools = ["review_nda"] },
            Layer(ProfileLayerKind.Matter) with { AllowedTools = ["review_nda", "export_playbook"] },
        ]);

        result.Profile!.AllowedTools.Should().Equal("review_nda");
        result.Violations.Should().ContainSingle(v =>
            v.Kind == RatchetViolationKind.ToolsWidened && v.Layer == ProfileLayerKind.Matter && v.Subject == "export_playbook");
    }

    [Fact]
    public void Compile_ToolNameDiffersOnlyInCase_TreatedAsWideningAndNotAdded()
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person) with { AllowedTools = ["Review_NDA"] }]);

        result.Profile!.AllowedTools.Should().BeEmpty();
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.ToolsWidened);
    }

    // =========================================================================================
    // Model tiers: only narrow; the default stays inside; never picked by the compiler
    // =========================================================================================

    [Fact]
    public void Compile_LowerLayerNarrowsModelTiersKeepingDefault_TiersNarrow()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Role) with { AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard] },
        ]);

        result.Profile!.AllowedModelTiers.Should().Equal(AiModelTier.Fast, AiModelTier.Standard);
        result.Profile.DefaultModelTier.Should().Be(AiModelTier.Standard);
        result.Violations.Should().BeEmpty();
    }

    [Fact]
    public void Compile_LowerLayerWidensModelTiers_ViolationAndTierNotAdded()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Role) with { AllowedModelTiers = [AiModelTier.Standard] },
            Layer(ProfileLayerKind.Person) with { AllowedModelTiers = [AiModelTier.Standard, AiModelTier.Reasoning] },
        ]);

        result.Profile!.AllowedModelTiers.Should().Equal(AiModelTier.Standard);
        result.Violations.Should().ContainSingle(v =>
            v.Kind == RatchetViolationKind.ModelTiersWidened && v.Layer == ProfileLayerKind.Person && v.Subject == "Reasoning");
    }

    [Fact]
    public void Compile_DefaultModelTierOutsideAllowed_ViolationAndDefaultStays()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Role) with { AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard] },
            Layer(ProfileLayerKind.Person) with { DefaultModelTier = AiModelTier.Reasoning },
        ]);

        result.Profile!.DefaultModelTier.Should().Be(AiModelTier.Standard);
        result.Violations.Should().ContainSingle(v =>
            v.Kind == RatchetViolationKind.DefaultModelTierOutsideAllowed && v.Layer == ProfileLayerKind.Person);
    }

    [Fact]
    public void Compile_NarrowingDropsDefaultWithNoReplacement_ViolationAndHigherTiersAndDefaultStay()
    {
        // The compiler never picks a default itself (FR-03): the layer's whole model-tier change is refused.
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person) with { AllowedModelTiers = [AiModelTier.Reasoning] }]);

        result.Profile!.AllowedModelTiers.Should().Equal(AiModelTier.Fast, AiModelTier.Standard, AiModelTier.Reasoning);
        result.Profile.DefaultModelTier.Should().Be(AiModelTier.Standard);
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.DefaultModelTierOutsideAllowed);
    }

    [Fact]
    public void Compile_NarrowingWithNewDefaultInside_BothApplied()
    {
        var profile = CompileOk(
            Firm(),
            Layer(ProfileLayerKind.Person) with { AllowedModelTiers = [AiModelTier.Reasoning], DefaultModelTier = AiModelTier.Reasoning });

        profile.AllowedModelTiers.Should().Equal(AiModelTier.Reasoning);
        profile.DefaultModelTier.Should().Be(AiModelTier.Reasoning);
    }

    // =========================================================================================
    // Positions: locked firm positions hold; unlocked ones can be overridden; new topics can be added
    // =========================================================================================

    [Theory]
    [InlineData(ProfileLayerKind.Role)]
    [InlineData(ProfileLayerKind.Person)]
    [InlineData(ProfileLayerKind.Matter)]
    public void Compile_LowerLayerOverridesLockedFirmPosition_ViolationAndFirmPositionStays(ProfileLayerKind kind)
    {
        var result = _sut.Compile([Firm(), Layer(kind, Position("nda.term", "Six months.", Name(kind)))]);

        result.Profile!.Positions.Should().ContainSingle(p => p.TopicId == "nda.term")
            .Which.Should().Be(Position("nda.term", "Two years from disclosure.", "firm", locked: true));
        result.Violations.Should().ContainSingle()
            .Which.Should().Match<RatchetViolation>(v =>
                v.Kind == RatchetViolationKind.LockedPositionOverride && v.Layer == kind && v.Subject == "nda.term for mutual");
    }

    [Fact]
    public void Compile_LowerLayerOverridesUnlockedPosition_OverrideAppliedInPlace()
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person, Position("nda.governing-law", "Delaware.", "person"))]);

        result.Violations.Should().BeEmpty();
        result.Profile!.Positions.Select(p => p.TopicId).Should().Equal("nda.term", "nda.governing-law");
        result.Profile.Positions[1].Should().Be(Position("nda.governing-law", "Delaware.", "person"));
    }

    [Fact]
    public void Compile_LowerLayerAddsPositionFirmDidNotSet_PositionAdded()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Matter, Position("nda.term", "One year.", "matter", side: "receiving")),
        ]);

        // Same topic, other side: a different key, so it is an addition, not an override of the locked mutual position.
        result.Violations.Should().BeEmpty();
        result.Profile!.Positions.Should().Contain(Position("nda.term", "One year.", "matter", side: "receiving"))
            .And.Contain(Position("nda.term", "Two years from disclosure.", "firm", locked: true));
    }

    [Fact]
    public void Compile_LowerLayerLocksPosition_LockIgnoredSoNextLayerCanOverride()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Role, Position("nda.residuals", "No residuals.", "role", locked: true)),
            Layer(ProfileLayerKind.Person, Position("nda.residuals", "Residuals for general skills only.", "person")),
        ]);

        result.Profile!.Positions.Should().Contain(Position("nda.residuals", "Residuals for general skills only.", "person"));
        result.Violations.Should().ContainSingle()
            .Which.Kind.Should().Be(RatchetViolationKind.LockOutsideFirmLayer);
    }

    [Fact]
    public void Compile_PersonPositionClaimsFirmSourceAndLock_GetsNoFirmAuthority()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Person, Position("nda.non-solicit", "None.", "firm", locked: true)),
            Layer(ProfileLayerKind.Matter, Position("nda.non-solicit", "Twelve months.", "matter")),
        ]);

        result.Profile!.Positions.Should().Contain(Position("nda.non-solicit", "Twelve months.", "matter"));
        result.Violations.Select(v => v.Kind).Should().BeEquivalentTo(
            new[] { RatchetViolationKind.SourceMismatch, RatchetViolationKind.LockOutsideFirmLayer });
    }

    [Theory]
    [InlineData("Mutual")]
    [InlineData(" mutual")]
    [InlineData("MUTUAL")]
    public void Compile_CaseOrSpaceVariantSideOnLockedTopic_PositionRefusedAndLockHolds(string side)
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person, Position("nda.term", "Six months.", "person", side: side))]);

        result.Profile!.Positions.Should().ContainSingle(p => p.TopicId == "nda.term")
            .Which.Text.Should().Be("Two years from disclosure.");
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.InvalidPosition);
    }

    [Theory]
    [InlineData("NDA.term")]
    [InlineData("nda.term\n")]
    [InlineData("nda")]
    [InlineData("nda.Term")]
    public void Compile_LowerLayerTopicIdNotACatalogueId_PositionIgnoredWithViolation(string topicId)
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person, Position(topicId, "Anything.", "person"))]);

        result.Profile!.Positions.Should().HaveCount(2);
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.InvalidPosition);
    }

    [Fact]
    public void Compile_LowerLayerStatesSameKeyTwice_NeitherAppliesAndHigherStays()
    {
        var result = _sut.Compile([
            Firm(),
            Layer(ProfileLayerKind.Person,
                Position("nda.governing-law", "Delaware.", "person"),
                Position("nda.governing-law", "Texas.", "person")),
        ]);

        result.Profile!.Positions.Should().Contain(Position("nda.governing-law", "England and Wales.", "firm"));
        result.Violations.Should().ContainSingle(v => v.Kind == RatchetViolationKind.DuplicatePosition);
    }

    // =========================================================================================
    // Refusals: never a default profile
    // =========================================================================================

    [Fact]
    public void Compile_NoLayers_RefusesWithNoFirmLayer()
    {
        var result = _sut.Compile([]);

        result.IsCompiled.Should().BeFalse();
        result.Profile.Should().BeNull();
        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.NoFirmLayer);
    }

    [Fact]
    public void Compile_LowerLayersWithoutFirm_RefusesWithNoFirmLayer()
    {
        var result = _sut.Compile([
            Layer(ProfileLayerKind.Person) with
            {
                GateFloor = GateRiskTier.Tier0,
                AllowedTools = ["review_nda"],
                AllowedModelTiers = [AiModelTier.Fast],
                DefaultModelTier = AiModelTier.Fast,
            },
            Layer(ProfileLayerKind.Matter),
        ]);

        result.Profile.Should().BeNull();
        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.NoFirmLayer);
    }

    [Fact]
    public void Compile_FirmLayerWithoutDefaultModelTier_RefusesRatherThanDefaulting()
    {
        var result = _sut.Compile([Firm() with { DefaultModelTier = null }]);

        result.Profile.Should().BeNull();
        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.FirmLayerIncomplete);
        result.Refusal.Detail.Should().Contain("defaultModelTier");
    }

    [Fact]
    public void Compile_FirmLayerWithoutToolList_RefusesRatherThanAllowingEverything()
    {
        var result = _sut.Compile([Firm() with { AllowedTools = null }]);

        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.FirmLayerIncomplete);
    }

    [Fact]
    public void Compile_FirmDefaultTierOutsideFirmAllowedTiers_RefusesAsInvalid()
    {
        var result = _sut.Compile([Firm() with { AllowedModelTiers = [AiModelTier.Fast] }]);

        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.FirmLayerInvalid);
    }

    [Fact]
    public void Compile_FirmLayerWithMalformedPosition_RefusesAsInvalid()
    {
        // Dropping a malformed firm position would leave its topic open to any lower layer: refuse instead.
        var result = _sut.Compile([Firm(Position("Bad Topic", "Text.", "firm", locked: true))]);

        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.FirmLayerInvalid);
    }

    [Fact]
    public void Compile_SameLayerKindTwice_RefusesWithDuplicateLayer()
    {
        var result = _sut.Compile([Firm(), Layer(ProfileLayerKind.Person), Layer(ProfileLayerKind.Person)]);

        result.Refusal!.Code.Should().Be(AgentProfileRefusalCode.DuplicateLayer);
    }

    // =========================================================================================
    // Version hash: deterministic
    // =========================================================================================

    private static ProfileLayer[] HashFixture() =>
    [
        Firm(),
        Layer(ProfileLayerKind.Person, Position("nda.governing-law", "New York.", "person")) with { GateFloor = GateRiskTier.Tier3 },
        Layer(ProfileLayerKind.Matter) with { AllowedTools = ["review_nda"] },
    ];

    [Fact]
    public void Compile_SameInputsTwice_SameProfileAndHash()
    {
        var first = CompileOk(HashFixture());
        var second = CompileOk(HashFixture());

        second.VersionHash.Should().Be(first.VersionHash);
        second.Should().BeEquivalentTo(first, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Compile_KnownInputs_HashIsStableAcrossRuns()
    {
        // Pins the canonical form: run rows store this hash, so a change to the canonical JSON or the rules must bump
        // AgentProfileCompiler.CompilerVersion (and then this value) deliberately.
        CompileOk(HashFixture()).VersionHash.Should().Be(ExpectedFixtureHash);
    }

    private const string ExpectedFixtureHash = "sha256:637e0c7b358fb2bf6d92fc1d4b240bd2cf53ea82bee5906c7981cdfb4dbb566b";

    [Fact]
    public void Compile_LayersSuppliedInAnotherOrder_SameHash()
    {
        var fixture = HashFixture();

        CompileOk(Enumerable.Reverse(fixture).ToArray()).VersionHash.Should().Be(CompileOk(fixture).VersionHash);
    }

    [Fact]
    public void Compile_ToolListReorderedOrRepeated_SameHash()
    {
        var a = CompileOk(Firm() with { AllowedTools = ["review_nda", "review_contract"] });
        var b = CompileOk(Firm() with { AllowedTools = ["review_contract", "review_nda", "review_nda"] });

        b.VersionHash.Should().Be(a.VersionHash);
    }

    [Fact]
    public void Compile_OnePositionTextChanges_HashChanges()
    {
        var before = CompileOk(Firm(), Layer(ProfileLayerKind.Person, Position("nda.governing-law", "New York.", "person")));
        var after = CompileOk(Firm(), Layer(ProfileLayerKind.Person, Position("nda.governing-law", "New Jersey.", "person")));

        after.VersionHash.Should().NotBe(before.VersionHash);
    }

    [Fact]
    public void Compile_EmptyToolListVersusNoStatement_DifferentHashAndDifferentTools()
    {
        var silent = CompileOk(Firm(), Layer(ProfileLayerKind.Person));
        var none = CompileOk(Firm(), Layer(ProfileLayerKind.Person) with { AllowedTools = [] });

        none.AllowedTools.Should().BeEmpty();
        silent.AllowedTools.Should().HaveCount(3);
        none.VersionHash.Should().NotBe(silent.VersionHash);
    }
}
