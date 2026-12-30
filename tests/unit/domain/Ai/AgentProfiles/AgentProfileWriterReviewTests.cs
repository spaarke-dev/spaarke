using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// The profile writer after the task 030 review (specialist-legal-agents-contracts-r2). In scope: version numbers and lists never depend on an
/// unordered or short page (F1); a row without a row version is never written, and two writers from the same state cannot both succeed (K1); a
/// person write is seen by the author's matter-scoped cache entries too (K2); a fault on the author's own current version never locks them out (K4);
/// store faults and timeouts are coded, a caller's cancellation still cancels (K7); the stored ratchet result lists violations by kind and id (K8).
/// </summary>
public class AgentProfileWriterReviewTests
{
    private static readonly ProfileLayer Person = new()
    {
        Kind = ProfileLayerKind.Person,
        AllowedTools = ["review_nda"],
        Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "One year from disclosure.", Source = "person" }],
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

    private static Task<AgentProfileWriteResult> Put(AgentProfileWriter writer, ProfileLayer layer, int? baseVersion = null, CancellationToken ct = default) =>
        writer.PutAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, Body(layer), baseVersion, ct);

    private static ProfileLayer Tools(params string[] tools) => Person with { AllowedTools = tools };

    // ---- F1: paging ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NextVersionNumber_DoesNotDependOnAnUnorderedShortPage()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        for (var i = 0; i < 5; i++)
        {
            (await Put(writer, Tools(i % 2 == 0 ? "review_nda" : "review_contract"))).IsWritten.Should().BeTrue();
        }

        rig.Data.UnorderedPageLimit = 3; // an unordered read would now see only versions 5, 4, 3 or whatever the page held

        var sixth = await Put(writer, Tools("review_nda", "review_contract"), baseVersion: 5);

        sixth.Written!.VersionNumber.Should().Be(6);
    }

    [Fact]
    public async Task List_IsNewestFirst_CappedAtTheLimit_AndAlwaysShowsTheVersionInForce()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        AgentProfileWriteResult first = null!;
        for (var i = 0; i < AgentProfileWriter.MaxListedVersions + 10; i++)
        {
            var result = await Put(writer, Tools(i % 2 == 0 ? "review_nda" : "review_contract"));
            first ??= result;
        }

        rig.Data.UnorderedPageLimit = 3;
        var listed = await writer.ListEditableAsync(CallerAUser, null, CancellationToken.None);
        var layer = listed.Layers.Single();

        layer.Versions.Should().HaveCount(AgentProfileWriter.MaxListedVersions);
        layer.VersionsTruncated.Should().BeTrue();
        layer.Versions.Select(v => v.VersionNumber).Should().BeInDescendingOrder();
        layer.Versions[0].VersionNumber.Should().Be(AgentProfileWriter.MaxListedVersions + 10);
        layer.ActiveVersionNumber.Should().Be(AgentProfileWriter.MaxListedVersions + 10);

        // The row's active version is moved to the oldest: it is listed although it is far outside the cap.
        rig.Data.Replace(first.Written!.ProfileId, e => e["sprk_activeversion"] = new EntityReference("sprk_agentprofileversion", first.Written.VersionId));
        var older = (await writer.ListEditableAsync(CallerAUser, null, CancellationToken.None)).Layers.Single();

        older.ActiveVersionNumber.Should().Be(1);
        older.Versions.Should().Contain(v => v.VersionNumber == 1 && v.Active);
        older.Versions.Select(v => v.VersionNumber).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task List_WithFewVersions_IsNotTruncated()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        await Put(writer, Person);

        var layer = (await writer.ListEditableAsync(CallerAUser, null, CancellationToken.None)).Layers.Single();

        layer.VersionsTruncated.Should().BeFalse();
        layer.Versions.Should().ContainSingle();
    }

    // ---- K1: concurrency ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_ToARowWithoutARowVersion_IsRefusedAsUnknown_AndWritesNothing()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Person);
        rig.Data.OmitRowVersion = true;

        var result = await Put(WriterFor(rig), Tools("review_contract"));

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.WriteOutcomeUnknown);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoFirstWrites_OnlyOneSucceeds_AndTheOtherGetsACleanConflict()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var a = WriterFor(rig);
        var b = WriterFor(rig);
        AgentProfileWriteResult? inner = null;
        rig.Data.BeforeTransaction = async () => inner = await Put(b, Tools("review_contract"));

        var outer = await Put(a, Tools("review_nda"));

        inner!.IsWritten.Should().BeTrue();
        outer.IsWritten.Should().BeFalse();
        outer.RefusalCode.Should().Be(AgentProfileWriteCodes.ProfileChanged);
        var resolved = await rig.Resolver.ResolveAsync(Principal(CallerAOid), null, CancellationToken.None);
        resolved.IsResolved.Should().BeTrue("exactly one person row exists: " + resolved.Detail);
        resolved.Profile!.AllowedTools.Should().Equal("review_contract");
    }

    [Fact]
    public async Task TwoUpdatesFromTheSameBase_OnlyOneSucceeds()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Person);
        var a = WriterFor(rig);
        var b = WriterFor(rig);
        AgentProfileWriteResult? inner = null;
        rig.Data.BeforeTransaction = async () => inner = await Put(b, Tools("review_contract"), baseVersion: 1);

        var outer = await Put(a, Tools("review_nda", "review_contract"), baseVersion: 1);

        inner!.IsWritten.Should().BeTrue();
        outer.RefusalCode.Should().Be(AgentProfileWriteCodes.ProfileChanged);
        rig.Data.Transactions.Should().HaveCount(2);
    }

    [Fact]
    public async Task TheRigRefusesADuplicatePrimaryKey()
    {
        var rig = new AgentProfileTestRig();
        var row = rig.AddFirm();
        var duplicate = new Entity("sprk_agentprofile", row.ProfileId);

        var act = async () => await rig.Data.Service.ExecuteTransactionAsync([new CreateRequest { Target = duplicate }]);

        await act.Should().ThrowAsync<Spaarke.Dataverse.DataverseTransactionException>();
    }

    [Fact]
    public async Task ASecondWrite_Succeeds_WhenTheReadCarriesOnlyTheVersionNumberAttribute()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        (await Put(writer, Person)).IsWritten.Should().BeTrue();
        rig.Data.OmitEntityRowVersion = true; // Entity.RowVersion is absent; versionnumber is still returned

        var second = await Put(writer, Tools("review_contract"), baseVersion: 1);

        second.IsWritten.Should().BeTrue(second.Detail);
        var update = rig.Data.Transactions.Last().OfType<UpdateRequest>().Single();
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().Be("2", "the first write left the row at version 2, read from versionnumber");
    }

    [Fact]
    public async Task AStaleVersionNumber_StillConflicts()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Person);
        rig.Data.OmitEntityRowVersion = true;
        var writer = WriterFor(rig);
        rig.Data.BeforeTransaction = async () =>
        {
            rig.Data.OmitEntityRowVersion = false;
            await Put(WriterFor(rig), Tools("review_contract"));
            rig.Data.OmitEntityRowVersion = true;
        };

        var outer = await Put(writer, Tools("review_nda", "review_contract"));

        outer.RefusalCode.Should().Be(AgentProfileWriteCodes.ProfileChanged);
    }

    // ---- K-a: only the four own-version faults are ignored, matched exactly --------------------------------------------------------------

    [Theory]
    [InlineData("version-missing", true)]
    [InlineData("version-not-active", true)]
    [InlineData("version-not-this-profiles", true)]
    [InlineData("layer-json-empty", true)]
    [InlineData("role-row-not-role-layer", false)]
    [InlineData("role-missing", false)]
    [InlineData("role-not-active", false)]
    [InlineData("person-row-not-callers", false)]
    [InlineData("profile-not-active", false)]
    [InlineData("xversion-missing", false)]
    public void OnlyTheFourVersionFaults_OfTheOwnRow_AreIgnored(string kind, bool ignored)
    {
        var own = Guid.NewGuid();

        AgentProfileWriter.IsOwnVersionFault($"{kind}:{own}", own).Should().Be(ignored);
        AgentProfileWriter.IsOwnVersionFault($"{kind}:{Guid.NewGuid()}", own).Should().BeFalse("another row's fault is never ignored");
        AgentProfileWriter.IsOwnVersionFault($"{kind}:{own}", null).Should().BeFalse();
    }

    [Fact]
    public async Task APersonRowWhoseRoleLinkPointsAtItself_StillRefuses()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var person = rig.AddPerson(CallerAUser, Person);
        rig.Data.Replace(person.ProfileId, e => e["sprk_roleprofile"] = new EntityReference("sprk_agentprofile", person.ProfileId));

        var result = await Put(WriterFor(rig), Tools("review_contract"));

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        result.Detail.Should().Contain("role-row-not-role-layer");
        rig.Data.Transactions.Should().BeEmpty();
    }

    // ---- K2: cache ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APersonWrite_IsSeenByTheAuthorsMatterScopedResolution()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var caller = TenantPrincipal(CallerAOid);
        var writer = WriterFor(rig);
        var before = await rig.Resolver.ResolveAsync(caller, MatterOne, CancellationToken.None);
        var cachedAgain = await rig.Resolver.ResolveAsync(caller, MatterOne, CancellationToken.None);

        await writer.PutAsync(caller, ProfileLayerKind.Person, null, Body(Person), null, CancellationToken.None);
        var after = await rig.Resolver.ResolveAsync(caller, MatterOne, CancellationToken.None);

        before.Profile!.AllowedTools.Should().HaveCount(3);
        cachedAgain.Profile!.AllowedTools.Should().HaveCount(3);
        after.Profile!.AllowedTools.Should().Equal("review_nda");
    }

    [Fact]
    public async Task AnotherUsersCachedEntries_AreNotTouchedByTheAuthorsWrite()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var other = TenantPrincipal(CallerBOid);
        await rig.Resolver.ResolveAsync(other, null, CancellationToken.None);
        var queriesBefore = rig.Data.Queries;

        await WriterFor(rig).PutAsync(TenantPrincipal(CallerAOid), ProfileLayerKind.Person, null, Body(Person), null, CancellationToken.None);
        var queriesAfterWrite = rig.Data.Queries;
        await rig.Resolver.ResolveAsync(other, null, CancellationToken.None);

        rig.Data.Queries.Should().Be(queriesAfterWrite, "the other user's entry is still cached");
        queriesAfterWrite.Should().BeGreaterThan(queriesBefore);
    }

    // ---- Task 031 review: first write, rollback and import carry baseVersion ---------------------------------------------------------

    [Fact]
    public async Task TwoFirstWrites_TheSecondSendingBaseVersionZeroAfterTheFirstCommitted_IsAVersionConflict()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);

        var first = await Put(writer, Person, baseVersion: 0);
        var second = await Put(writer, Tools("review_contract"), baseVersion: 0);

        first.IsWritten.Should().BeTrue(first.Detail);
        second.IsWritten.Should().BeFalse();
        second.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionConflict);
    }

    [Fact]
    public async Task ARollbackFromAStaleList_IsAVersionConflict_AndWithoutBaseVersionBehavesAsBefore()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        var v1 = await Put(writer, Person);
        await Put(writer, Tools("review_contract"), baseVersion: 1); // v2 is now in force; the author's list still says v1

        var stale = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None, baseVersion: 1);
        var current = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None, baseVersion: 2);

        stale.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionConflict);
        current.IsWritten.Should().BeTrue(current.Detail);
        (await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None)).IsWritten
            .Should().BeTrue("no baseVersion keeps today's behaviour");
    }

    [Fact]
    public async Task AnImportFromAStaleView_IsAVersionConflict()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        await Put(writer, Person);
        await Put(writer, Tools("review_contract"), baseVersion: 1);
        const string markdown = "## House positions\n\n- nda.term: x y\n";

        var stale = await writer.ImportAsync(Principal(CallerAOid), markdown, "mutual", CancellationToken.None, baseVersion: 1);
        var current = await writer.ImportAsync(Principal(CallerAOid), markdown, "mutual", CancellationToken.None, baseVersion: 2);

        stale.RefusalCode.Should().Be(AgentProfileWriteCodes.VersionConflict);
        current.IsWritten.Should().BeTrue(current.Detail);
    }

    // ---- K4: the author's own faulty current version -----------------------------------------------------------------------------------

    [Fact]
    public async Task APersonRowWhoseCurrentVersionIsMissing_DoesNotLockTheAuthorOut_OfPutRollbackOrImport()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var seeded = rig.AddPerson(CallerAUser, Person);
        rig.Data.Remove(seeded.VersionId); // the version the row names is gone: the store reports version-missing for the caller's own row
        var writer = WriterFor(rig);

        (await Put(writer, Person)).IsWritten.Should().BeTrue("a put replaces the unusable version");

        rig.Data.Replace(seeded.ProfileId, e => e["sprk_activeversion"] = new EntityReference("sprk_agentprofileversion", Guid.NewGuid()));
        var import = await writer.ImportAsync(Principal(CallerAOid), "## House positions\n\n- nda.term: x y\n", "mutual", CancellationToken.None);
        import.IsWritten.Should().BeTrue(import.Detail);
    }

    [Fact]
    public async Task ARollbackWorksWhileTheCurrentVersionIsUnusable()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var writer = WriterFor(rig);
        var v1 = await Put(writer, Person);
        var v2 = await Put(writer, Tools("review_contract"));
        rig.Data.Remove(v2.Written!.VersionId);

        var back = await writer.RollbackAsync(Principal(CallerAOid), ProfileLayerKind.Person, null, v1.Written!.VersionId, CancellationToken.None);

        back.IsWritten.Should().BeTrue(back.Detail);
    }

    [Fact]
    public async Task AFaultOnTheFirmLayer_StillRefuses()
    {
        var rig = new AgentProfileTestRig();
        var firm = rig.AddFirm();
        rig.Data.Remove(firm.VersionId);

        var result = await Put(WriterFor(rig), Person);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task AMatterWrite_IsNotBlockedByAFaultOnTheAuthorsPersonRow()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var seeded = rig.AddPerson(CallerAUser, Person);
        rig.Data.Remove(seeded.VersionId);
        var matter = new ProfileLayer
        {
            Kind = ProfileLayerKind.Matter,
            Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Matter term.", Source = "matter" }],
        };

        var result = await WriterFor(rig).PutAsync(Principal(CallerAOid), ProfileLayerKind.Matter, MatterOne, Body(matter), null, CancellationToken.None);

        result.IsWritten.Should().BeTrue(result.Detail);
    }

    // ---- K7: store failures and timeouts ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFailedRowRead_IsUnavailable()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.QueryFault = q => q.EntityName == "sprk_agentprofile" && q.ColumnSet.Columns.Contains("sprk_name") ? new InvalidOperationException("down") : null;

        var result = await Put(WriterFor(rig), Person);

        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedVersionRead_IsUnavailable_ForPutAndForList()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Person);
        var writer = WriterFor(rig);
        rig.Data.QueryFault = q => q.EntityName == "sprk_agentprofileversion" && q.TopCount is not null ? new TimeoutException() : null;

        var put = await Put(writer, Tools("review_contract"));
        var list = await writer.ListEditableAsync(CallerAUser, null, CancellationToken.None);

        put.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        list.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        rig.Data.Transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(typeof(TaskCanceledException))]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(HttpRequestException))]
    public async Task ATimeoutOnTheTransaction_IsOutcomeUnknown(Type exception)
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.TransactionFault = (Exception)Activator.CreateInstance(exception)!;

        var result = await Put(WriterFor(rig), Person);

        result.RefusalCode.Should().Be(AgentProfileWriteCodes.WriteOutcomeUnknown);
    }

    [Fact]
    public async Task ACancellationByTheCaller_StillCancels()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        using var cts = new CancellationTokenSource();
        rig.Data.BeforeTransaction = () =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        };
        rig.Data.TransactionFault = new TaskCanceledException();

        var act = async () => await Put(WriterFor(rig), Person, ct: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ---- K8: the stored ratchet result ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRatchetResult_ListsTheCompilesViolationsByKindAndId_NeverText()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var role = rig.AddRole(new ProfileLayer
        {
            Kind = ProfileLayerKind.Role,
            AllowedTools = ["review_nda", "tool_the_firm_lacks"], // widens the firm's list: the role layer carries one violation
            Positions = [],
        });
        rig.AddPerson(CallerAUser, Person, roleProfile: role.ProfileId);
        const string secret = "SECRET-POSITION-TEXT-7731";
        var layer = Person with { Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = secret, Source = "person" }] };

        var result = await Put(WriterFor(rig), layer);

        result.IsWritten.Should().BeTrue(result.Detail);
        var version = rig.Data.Transactions.Last().OfType<CreateRequest>().Select(c => c.Target).Single(e => e.LogicalName == "sprk_agentprofileversion");
        var ratchet = version.GetAttributeValue<string>("sprk_ratchetresult");
        ratchet.Should().Contain("ToolsWidened").And.Contain("\"layer\":\"role\"").And.Contain("tool_the_firm_lacks");
        ratchet.Should().NotContain(secret);
    }
}
