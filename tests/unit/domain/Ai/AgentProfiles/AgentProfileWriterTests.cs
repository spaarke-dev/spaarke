using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat.Gate;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// The profile writer (specialist-legal-agents-contracts-r2 task 030; spec FR-15, FR-26, NFR-01). The REAL writer, store, compiler and
/// resolver run over the in-memory Dataverse (which applies creates and updates). In scope: a put creates a new version row and moves the
/// active version, and never edits an old one; a loosening edit is refused whole and writes nothing; rollback creates a new version copying
/// the old one and is ratchet-checked against the firm layer as it is NOW; an import merges one-way into the person layer and is checked like a
/// put; another user's person layer is never written or read for rollback; firm and role are read-only; a matter write carries the matter and
/// no owner; no write carries <c>ownerid</c>, a role link or a practice key, and no assign is ever issued; a failed transaction leaves nothing and
/// says whether its outcome is known. Data is synthetic.
/// </summary>
public class AgentProfileWriterTests
{
    private static readonly ProfileLayer Person = new()
    {
        Kind = ProfileLayerKind.Person,
        AllowedTools = ["review_nda"],
        Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "One year from disclosure.", Source = "person" }],
    };

    private static readonly ProfileLayer MatterLayer = new()
    {
        Kind = ProfileLayerKind.Matter,
        Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Matter term.", Source = "matter" }],
    };

    private static JsonElement Body(ProfileLayer layer) => JsonDocument.Parse(JsonSerializer.Serialize(layer)).RootElement.Clone();

    private static AgentProfileWriter WriterFor(AgentProfileTestRig rig) => new(
        rig.Data.Service,
        new AgentProfileStore(rig.Data.Service, NullLogger<AgentProfileStore>.Instance),
        new AgentProfileCompiler(),
        new CallerSystemUserResolver(rig.Identity, NullLogger<CallerSystemUserResolver>.Instance),
        rig.Identity,
        rig.Cache,
        NullLogger<AgentProfileWriter>.Instance);

    private static IEnumerable<OrganizationRequest> AllRequests(AgentProfileTestRig rig) => rig.Data.Transactions.SelectMany(t => t);

    private static Task<AgentProfileWriteResult> PutPerson(AgentProfileWriter writer, ProfileLayer layer, ClaimsPrincipal? caller = null, int? baseVersion = null) =>
        writer.PutAsync(caller ?? Principal(CallerAOid), ProfileLayerKind.Person, null, Body(layer), baseVersion, CancellationToken.None);

    // ---- put ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_FirstWriteCreatesTheRowAndVersionOne_AndMovesTheActiveVersion()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var result = await PutPerson(WriterFor(rig), Person);

        result.IsWritten.Should().BeTrue(result.Detail);
        result.Written!.VersionNumber.Should().Be(1);
        var transaction = rig.Data.Transactions.Should().ContainSingle().Subject;
        transaction.Select(r => r.GetType()).Should().Equal(typeof(CreateRequest), typeof(CreateRequest), typeof(UpdateRequest));
        var profile = ((CreateRequest)transaction[0]).Target;
        profile.LogicalName.Should().Be("sprk_agentprofile");
        profile.GetAttributeValue<EntityReference>("sprk_owneruser").Id.Should().Be(CallerAUser);
        result.Compiled!.AllowedTools.Should().Equal("review_nda");

        // The caller's next resolution sees it.
        var resolved = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);
        resolved.Profile!.VersionHash.Should().Be(result.Compiled.VersionHash);
    }

    [Fact]
    public async Task Put_SecondWriteCreatesAnotherVersion_AndNeverEditsAnOldOne()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        var first = await PutPerson(writer, Person);
        var second = await PutPerson(writer, Person with { AllowedTools = ["review_nda", "review_contract"] });

        second.Written!.VersionNumber.Should().Be(2);
        second.Written.ProfileId.Should().Be(first.Written!.ProfileId);
        AllRequests(rig).OfType<UpdateRequest>().Should().OnlyContain(u => u.Target.LogicalName == "sprk_agentprofile");
        AllRequests(rig).OfType<CreateRequest>().Count(c => c.Target.LogicalName == "sprk_agentprofileversion").Should().Be(2);
    }

    [Fact]
    public async Task Put_ALoosening_IsRefusedWhole_AndWritesNothing()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var result = await PutPerson(WriterFor(rig), Person with { AllowedTools = ["review_nda", "delete_everything"] });

        result.IsWritten.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileWriteCodes.RatchetRefused);
        result.Violations.Should().Contain(v => v.Kind == RatchetViolationKind.ToolsWidened);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_ALoweredGateFloor_AndAnOverrideOfALockedFirmPosition_AreRefused()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(body: AgentProfileTestData.FirmBody() with
        {
            Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Two years.", Source = "firm", Locked = true }],
        });
        var writer = WriterFor(rig);

        (await PutPerson(writer, Person with { GateFloor = GateRiskTier.Tier1 })).Violations
            .Should().Contain(v => v.Kind == RatchetViolationKind.GateFloorLowered);
        (await PutPerson(writer, Person)).Violations
            .Should().Contain(v => v.Kind == RatchetViolationKind.LockedPositionOverride);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_ABodyThatIsNotTheSchema_IsSchemaInvalid()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);

        foreach (var json in new[] { "[]", "{\"layer\":\"person\"}", "{\"layer\":\"person\",\"positions\":[],\"extra\":1}", "{\"layer\":\"person\",\"positions\":[{\"topicId\":1}]}" })
        {
            var result = await writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, JsonDocument.Parse(json).RootElement, null, CancellationToken.None);
            result.RefusalCode.Should().Be(AgentProfileWriteCodes.SchemaInvalid, json);
        }

        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_ABodyForAnotherLayer_IsLayerMismatch()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var result = await PutPerson(WriterFor(rig), Person with { Kind = ProfileLayerKind.Firm });

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.LayerMismatch);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProfileLayerKind.Firm)]
    [InlineData(ProfileLayerKind.Role)]
    public async Task Put_TheFirmOrRoleLayer_IsReadOnly(ProfileLayerKind kind)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var result = await WriterFor(rig).PutAsync(Principal(CallerAOid), kind, null, Body(Person with { Kind = kind }), null, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.LayerReadOnly);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_StatingTheVersionItWasBasedOn_IsRefusedWhenTheLayerMovedOn()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        await PutPerson(writer, Person, baseVersion: 0);
        var stale = await PutPerson(writer, Person with { AllowedTools = ["review_contract"] }, baseVersion: 0);
        var fresh = await PutPerson(writer, Person with { AllowedTools = ["review_contract"] }, baseVersion: 1);

        stale.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionConflict);
        fresh.Written!.VersionNumber.Should().Be(2);
    }

    [Fact]
    public async Task Put_NeverSetsOwnerid_RoleLink_PracticeKey_OrIssuesAnAssign()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        await PutPerson(writer, Person);
        await writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Body(MatterLayer), null, CancellationToken.None);

        var requests = AllRequests(rig).ToList();
        requests.Should().NotBeEmpty();
        requests.Should().NotContain(r => r is AssignRequest || r is GrantAccessRequest || r is ModifyAccessRequest || r is SetStateRequest);
        requests.OfType<CreateRequest>().Select(c => c.Target).Should().OnlyContain(e =>
            !e.Contains("ownerid") && !e.Contains("sprk_roleprofile") && !e.Contains("sprk_practicekey"));
        requests.OfType<UpdateRequest>().Select(u => u.Target).Should().OnlyContain(e =>
            e.Attributes.Keys.SequenceEqual(new[] { "sprk_activeversion" }));
    }

    // ---- matter layer ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PutMatter_WritesTheMatterRowWithTheMatter_AndNoOwnerUser()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var result = await WriterFor(rig).PutAsync(
            Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Body(MatterLayer), null, CancellationToken.None);

        result.IsWritten.Should().BeTrue(result.Detail);
        var row = ((CreateRequest)rig.Data.Transactions.Single()[0]).Target;
        row.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(MatterOne);
        row.Contains("sprk_owneruser").Should().BeFalse();
        var resolved = await rig.Resolver.ResolveAsync(Principal(CallerBOid), MatterOne, CancellationToken.None);
        resolved.Layers.Should().Contain(l => l.Kind == ProfileLayerKind.Matter, "everyone on the matter gets the matter layer");
    }

    [Fact]
    public async Task PutMatter_WithoutAMatterId_OrAPersonWithOne_IsRefused()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);

        (await writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Matter, null, Body(MatterLayer), null, CancellationToken.None))
            .RefusalCode.Should().Be(AgentProfileWriteCodes.SchemaInvalid);
        (await writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Person, MatterOne, Body(Person), null, CancellationToken.None))
            .RefusalCode.Should().Be(AgentProfileWriteCodes.SchemaInvalid);
        rig.Data.Transactions.Should().BeEmpty();
    }

    // ---- another user's layer -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_WhenTheDataLayerHandsBackAnotherUsersPersonRow_NothingIsWritten()
    {
        var rig = new AgentProfileTestRig { IgnoreCriteria = true };
        rig.AddFirm();
        rig.AddPerson(CallerBUser, Person);

        var result = await PutPerson(WriterFor(rig), Person with { AllowedTools = ["review_contract"] });

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Rollback_ToAnotherUsersVersion_IsVersionNotFound_LikeAnUnknownId()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Person);
        var theirs = rig.AddPerson(CallerBUser, Person with { AllowedTools = ["review_contract"] });
        var writer = WriterFor(rig);

        var other = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, theirs.VersionId, CancellationToken.None);
        var unknown = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, Guid.NewGuid(), CancellationToken.None);

        other.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionNotFound);
        unknown.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionNotFound);
        other.Detail.Should().Be(unknown.Detail);
        rig.Data.Transactions.Should().BeEmpty();
    }

    // ---- rollback --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Rollback_CreatesANewVersionCopyingTheOldOne_AndLeavesTheOldRowAlone()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        var v1 = await PutPerson(writer, Person);
        await PutPerson(writer, Person with { AllowedTools = ["review_contract"] });

        var back = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None);

        back.IsWritten.Should().BeTrue(back.Detail);
        back.Written!.VersionNumber.Should().Be(3);
        back.Written.VersionId.Should().NotBe(v1.Written.VersionId);
        back.Compiled!.VersionHash.Should().Be(v1.Compiled!.VersionHash);
        AllRequests(rig).OfType<UpdateRequest>().Should().OnlyContain(u => u.Target.LogicalName == "sprk_agentprofile");
    }

    [Fact]
    public async Task Rollback_IsCheckedAgainstTheFirmLayerAsItIsNow()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        var writer = WriterFor(rig);
        var v1 = await PutPerson(writer, Person);
        await PutPerson(writer, Person with { AllowedTools = ["review_contract"] });

        // The firm narrows its tools after v1 was written: v1 now widens them.
        rig.Data.Replace(firm.VersionId, e => e["sprk_layerjson"] = JsonSerializer.Serialize(AgentProfileTestData.FirmBody() with { AllowedTools = ["review_contract"] }));
        var transactionsBefore = rig.Data.Transactions.Count;

        var back = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None);

        back.RefusalCode.Should().Be(AgentProfileWriteCodes.RatchetRefused);
        back.Violations.Should().Contain(v => v.Kind == RatchetViolationKind.ToolsWidened);
        rig.Data.Transactions.Should().HaveCount(transactionsBefore);
    }

    // ---- import -----------------------------------------------------------------------------------------------------------

    private const string Profile = """
        # Legal profile

        ## House positions

        - nda.term: One year from disclosure.
        - nda.governing-law: England and Wales.
        - xyz.other: Not a practice we know.

        ## Other
        """;

    [Fact]
    public async Task Import_CreatesAPersonVersionMergedIntoTheCurrentLayer_KeepingItsAuthorityMembers()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        await PutPerson(writer, Person with
        {
            Positions =
            [
                new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Old.", Source = "person" },
                new AgentPosition { TopicId = "nda.keep", Side = "mutual", Text = "Kept.", Source = "person" },
            ],
        });

        var result = await writer.ImportAsync(Principal(CallerAOid), Profile, "mutual", CancellationToken.None);

        result.IsWritten.Should().BeTrue(result.Detail);
        result.Written!.VersionNumber.Should().Be(2);
        result.Import!.Positions.Should().HaveCount(2);
        result.Import.UnmappedCount.Should().Be(1);
        result.Compiled!.AllowedTools.Should().Equal("review_nda");
        result.Compiled.Positions.Should().Contain(p => p.TopicId == "nda.term" && p.Text == "One year from disclosure.");
        result.Compiled.Positions.Should().Contain(p => p.TopicId == "nda.keep");
        result.Compiled.Positions.Should().Contain(p => p.TopicId == "nda.governing-law");
    }

    [Fact]
    public async Task Import_IsCheckedLikeAPut_ALockedFirmPositionIsNotOverridden()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(body: AgentProfileTestData.FirmBody() with
        {
            Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Two years.", Source = "firm", Locked = true }],
        });

        var result = await WriterFor(rig).ImportAsync(Principal(CallerAOid), Profile, "mutual", CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.RatchetRefused);
        result.Violations.Should().Contain(v => v.Kind == RatchetViolationKind.LockedPositionOverride);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("# Legal profile\n\nNo positions here.", "mutual")]
    [InlineData("## House positions\n\n- none\n", "mutual")]
    [InlineData("## House positions\n\n- nda.term: x\n", "everyone")]
    [InlineData("", "mutual")]
    public async Task Import_WithoutUsablePositionsOrASide_IsImportInvalid(string markdown, string side)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();

        var result = await WriterFor(rig).ImportAsync(Principal(CallerAOid), markdown, side, CancellationToken.None);

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.ImportInvalid);
        rig.Data.Transactions.Should().BeEmpty();
    }

    // ---- identity, data, failures ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_ForAnUnresolvedCaller_OrWithoutAFirmLayer_WritesNothing()
    {
        var rig = new AgentProfileTestRig();
        var writer = WriterFor(rig);

        (await PutPerson(writer, Person)).RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile);
        rig.AddFirm();
        (await PutPerson(writer, Person, Principal(UnknownOid))).RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerUnresolved);
        (await PutPerson(writer, Person, new ClaimsPrincipal())).RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerUnresolved);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryWrite_ForACallerFlaggedExternal_IsCallerExternal_AndWritesAndReadsNothing()
    {
        // uac-r2 F1: a flagged sprk_isexternal caller never creates or changes a profile row (person or matter), by put, rollback or import.
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Identity.External.Add(CallerAUser);
        var writer = WriterFor(rig);
        var queriesBefore = rig.Data.Queries;

        var results = new[]
        {
            await PutPerson(writer, Person),
            await writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Body(MatterLayer), null, CancellationToken.None),
            await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, Guid.NewGuid(), CancellationToken.None),
            await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Guid.NewGuid(), CancellationToken.None),
            await writer.ImportAsync(Principal(CallerAOid), "## House positions\n\n- nda.term: One year.\n", "mutual", CancellationToken.None),
        };

        results.Should().OnlyContain(r => !r.IsWritten && r.RefusalCode == AgentProfileResolutionCodes.CallerExternal);
        rig.Data.Transactions.Should().BeEmpty();
        rig.Data.Queries.Should().Be(queriesBefore, "the caller is refused before any profile row is read");
    }

    [Theory]
    [InlineData("externality-read")]
    [InlineData("systemuser-lookup")]
    public async Task Put_WhenTheCallersExternalityCannotBeRead_IsProfileUnavailable_AndWritesNothing(string fault)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        if (fault == "externality-read")
        {
            rig.Identity.ExternalityFault = new InvalidOperationException("Dataverse unavailable (test).");
        }
        else
        {
            rig.Identity.LookupFault = new InvalidOperationException("Dataverse unavailable (test).");
        }

        var result = await PutPerson(WriterFor(rig), Person);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_ForAGuestNotFlaggedExternal_IsWrittenAsBefore()
    {
        // Only a stored true is external: a B2B guest (#EXT# in the UPN) whose flag is not set writes their own person layer.
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var guest = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("oid", CallerAOid.ToString("D")), new Claim("upn", "alpha_partner.example#EXT#@firm.onmicrosoft.example")], "test"));

        var result = await PutPerson(WriterFor(rig), Person, guest);

        result.IsWritten.Should().BeTrue(result.Detail);
        rig.Identity.ExternalityReads.Should().BeGreaterThan(0);
    }

    // ---- FindRowAsync's own re-check (the query filter is not trusted alone) -------------------------------------------------

    /// <summary>The writer's row lookup (the only sprk_agentprofile query that selects sprk_name) answered with every row, whatever its filter.</summary>
    private static bool IsTheWritersRowLookup(Microsoft.Xrm.Sdk.Query.QueryExpression query) =>
        query.EntityName == "sprk_agentprofile" && query.ColumnSet.Columns.Contains("sprk_name");

    [Fact]
    public async Task Put_PersonWhenTheRowLookupReturnsAnotherAttorneysPersonRow_IsProfileInvalid_AndWritesNothing()
    {
        var rig = new AgentProfileTestRig();
        var theirs = rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.term", "Bravo person position.", "person")));
        rig.AddFirm();
        rig.Data.IgnoreCriteriaWhen = IsTheWritersRowLookup;

        var result = await PutPerson(WriterFor(rig), Person);

        result.IsWritten.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Detail.Should().Be($"profile-row-not-the-targets:{theirs.ProfileId}", "B's person row is caught by the owner re-check, not written as A's");
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_MatterWhenTheRowLookupReturnsAnotherMattersRow_IsProfileInvalid_AndWritesNothing()
    {
        var rig = new AgentProfileTestRig();
        var other = rig.AddMatter(MatterTwo, MatterLayer);
        rig.AddFirm();
        rig.Data.IgnoreCriteriaWhen = IsTheWritersRowLookup;

        var result = await WriterFor(rig).PutAsync(
            Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Body(MatterLayer), null, CancellationToken.None);

        result.IsWritten.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Detail.Should().Be($"profile-row-not-the-targets:{other.ProfileId}", "matter two's row is caught by the matter re-check, not written as matter one's");
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_WhenTheStoreCannotBeRead_IsUnavailable_NotNoProfile()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.Fault = new InvalidOperationException("down");

        (await PutPerson(WriterFor(rig), Person)).RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
    }

    [Theory]
    [InlineData(false, AgentProfileWriteCodes.ProfileChanged)]
    [InlineData(true, AgentProfileWriteCodes.WriteOutcomeUnknown)]
    public async Task Put_WhenTheTransactionFails_SaysWhetherTheOutcomeIsKnown(bool outcomeUnknown, string code)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.TransactionFault = new DataverseTransactionException("failed", 2, outcomeUnknown, null);

        var result = await PutPerson(WriterFor(rig), Person);

        result.IsWritten.Should().BeFalse();
        result.RefusalCode.Should().Be(code);
    }

    [Fact]
    public async Task Put_EvictsTheCallersCachedProfile_SoTheirNextResolutionSeesTheChange()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var caller = TenantPrincipal(CallerAOid);
        var writer = WriterFor(rig);
        var before = await rig.Resolver.ResolveAsync(caller, null, CancellationToken.None);

        await PutPerson(writer, Person, caller);
        var after = await rig.Resolver.ResolveAsync(caller, null, CancellationToken.None);

        before.Profile!.AllowedTools.Should().HaveCount(3);
        after.Profile!.AllowedTools.Should().Equal("review_nda");
    }

    [Fact]
    public void NewRowId_IsStablePerOwnerAndMatter_AndDiffersBetweenThem()
    {
        AgentProfileWriter.NewRowId(ProfileLayerKind.Person, CallerAUser, null)
            .Should().Be(AgentProfileWriter.NewRowId(ProfileLayerKind.Person, CallerAUser, null))
            .And.NotBe(AgentProfileWriter.NewRowId(ProfileLayerKind.Person, CallerBUser, null))
            .And.NotBe(AgentProfileWriter.NewRowId(ProfileLayerKind.Matter, CallerAUser, MatterOne));
    }

    // ---- the house-positions reader ------------------------------------------------------------------------------------------------

    [Fact]
    public void HouseImport_ReadsTheSectionLikeTheAccelerator()
    {
        var result = AgentProfileHouseImport.Read(
            "# Title\n\n## House positions\n\n> note\n- NDA.Term: First. [DEFAULT]\n* nda.term: Second.\n1. lh.fees: Fees.\n- nothing here\n- none\n\n## Next\n- nda.x: ignored\n",
            "disclosing");

        result.SectionFound.Should().BeTrue();
        result.DuplicateTopics.Should().Equal("nda.term");
        result.Positions.Select(p => (p.TopicId, p.Text)).Should().Equal(("nda.term", "Second."), ("lh.fees", "Fees."));
        result.Positions.Should().OnlyContain(p => p.Side == "disclosing" && p.Source == "person" && !p.Locked);
        result.UnmappedCount.Should().Be(1);
    }

    [Fact]
    public void HouseImport_WithoutTheSection_ReportsItAndReadsNothing()
    {
        var result = AgentProfileHouseImport.Read("# Title\nnda.term: x\n", "mutual");

        result.SectionFound.Should().BeFalse();
        result.Positions.Should().BeEmpty();
    }
}
