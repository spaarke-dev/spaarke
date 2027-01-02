using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-09, FR-10; owner 2026-12-08, E2): the IP right's create through the REAL service, with the
/// REAL IP table rules (<c>RecordTableRules.Ip.cs</c>) and their caller-independent cores. A PARTIAL of the pipeline seam
/// fixture: the same service, doubles and journal.
/// </summary>
/// <remarks>
/// <para><b>Rollback semantics (tests/CLAUDE.md: every new write path).</b> A family-less right makes its one-member family first,
/// then the right; when the right is refused (at step 5½, or by the identity key at step 11) or its create faults, the family is
/// deleted again (<see cref="IGenericEntityService.DeleteAsync"/>, app-only) and nothing else is left. Two creates, not one
/// transaction: task 030 makes the pair atomic.</para>
/// </remarks>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid IpOffice = Guid.Parse("a0210000-0000-4000-8000-0000000000e1");
    private static readonly Guid IpFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000e2");
    private static readonly Guid IpMissingFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000e3");
    private static readonly Guid IpExistingFamily = Guid.Parse("a0210000-0000-4000-8000-0000000000e4");
    private const long Patent = 659490000; // the real sprk_iptype Patent: task 024 maps the type to its number letter (P)

    /// <summary>Task 030: a created row the ownership world must then see (a one-member family the right is owned through).</summary>
    private Action<string, Guid, Dictionary<string, object?>>? _afterCreate;

    /// <summary>The families the compensation deleted (app-only).</summary>
    private readonly List<Guid> _deletedFamilies = [];

    /// <summary>The caller may create IP rights and families and append to the organization-owned office and filing type; the
    /// filing type reads as <c>UP</c>; a filing type that does not exist reads 404 as the caller and app-only.</summary>
    private void IpWorld()
    {
        IpNumberWorld();
        foreach (var privilege in new[]
                 {
                     "prvCreatesprk_ipright", "prvAppendsprk_ipright", "prvCreatesprk_ipfamily", "prvAppendsprk_ipfamily",
                     "prvAppendTosprk_countryregion_ref", "prvAppendTosprk_ipfilingtype_ref", "prvAppendTosprk_ipstage_ref", "prvAppendTosprk_ipclosedreason_ref",
                 })
        {
            _scripted.Held.Add(privilege);
        }

        // Task 030: the family is the right's ownership parent, so the families a right names exist in the ownership world:
        // the existing one in the caller's unit, and a one-member family as its create leaves it (owned by the team it binds).
        // Task 038a: a non-secure IP row is owned by the IP owner team of its record-first unit, never the unit's default team; the world
        // needs that team (and the unit's "Spaarke IP Users" team) or every IP create refuses record_owner_ip_owner_team_unresolved.
        _world.WithIpOwnerTeams();
        _world.WithRecord(IpFamilyInvariant.FamilyTable, IpExistingFamily, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
        _afterCreate = (table, id, fields) =>
        {
            KeepNumberedRow(table, id, fields);
            if (table != IpFamilyInvariant.FamilyTable)
                return;
            var owner = Text(fields, "ownerid@odata.bind");
            var team = owner is null ? Directory.IpOwnerTeam : Guid.Parse(owner[(owner.IndexOf('(') + 1)..owner.IndexOf(')')]);
            _world.WithRecord(table, id, Directory.ChildBu, isSecure: false, owningTeam: team);
        };

        // Task 022: the classification rules read the filing type and the office. This filing type is for a patent at any national
        // office, takes no parent and requires nothing; its identity discriminator part is UP.
        _scripted.RowValues[IpFilingType] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "TEST-PAT-APP",
            ["sprk_iptype"] = Patent,
            ["sprk_officecodes"] = null,
            ["sprk_treatygroup"] = 659490005,
            ["sprk_route"] = 659490000,
            ["sprk_parentrule"] = 659490000,
            ["sprk_parentsameoffice"] = false,
            [IpIdentity.FilingTypeDiscriminatorColumn] = "UP",
        };
        _scripted.RowValues[IpOffice] = new Dictionary<string, object?> { ["sprk_st3code"] = "TT", ["sprk_officekind"] = 100000000, ["sprk_treatypct"] = true };
        _scripted.MissingRows.Add(IpMissingFilingType);
        _readBack
            .Setup(e => e.RetrieveAsync(IpIdentity.FilingTypeTable, IpMissingFilingType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Entity>(null!));
        _readBack
            .Setup(e => e.DeleteAsync(IpFamilyInvariant.FamilyTable, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid id, CancellationToken _) =>
            {
                _journal.Add("delete-family");
                _deletedFamilies.Add(id);
            })
            .Returns(Task.CompletedTask);
    }

    private static RecordCreationRequest RightRequest(Guid filingType, string number, Guid? family = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_applicationnumber"] = number,
            ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
            ["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({filingType:D})",
        };
        if (family is { } named)
            body["sprk_FamilyId_bind"] = $"/sprk_ipfamilies({named:D})";
        return WebApiRequest(IpFamilyInvariant.RightTable, body);
    }

    private static string? Text(IReadOnlyDictionary<string, object?> fields, string column) =>
        fields.TryGetValue(column, out var value)
            ? value switch
            {
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                JsonElement { ValueKind: JsonValueKind.Null } => null,
                _ => value?.ToString(),
            }
            : null;

    // =====================================================================================
    // Task 023: the status columns derived from the stage are written by the create
    // =====================================================================================

    private static readonly Guid IpStageFiled = Guid.Parse("a0230000-0000-4000-8000-0000000000a1");
    private static readonly Guid IpStageClosed = Guid.Parse("a0230000-0000-4000-8000-0000000000a2");
    private static readonly Guid IpReasonAbandoned = Guid.Parse("a0230000-0000-4000-8000-0000000000a3");

    private RecordCreationRequest RightRequestAtStage(Guid stage, Guid? reason = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_applicationnumber"] = "EP 23 123 456.7",
            ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
            ["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({IpFilingType:D})",
            ["sprk_StageId_bind"] = $"/sprk_ipstage_refs({stage:D})",
        };
        if (reason is { } r)
            body["sprk_ClosedReasonId_bind"] = $"/sprk_ipclosedreason_refs({r:D})";
        return WebApiRequest(IpFamilyInvariant.RightTable, body);
    }

    [Fact]
    public async Task CreateAsync_ARightAtTheFiledStage_CarriesTheDerivedLifecycleAndSt27Columns_AsChoiceNumbers()
    {
        IpWorld();
        _scripted.RowValues[IpStageFiled] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "FILED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490001,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };

        // Dateless active create (owner decision 2026-12-17): an active create needs its filing type's base date.
        _scripted.RowValues[IpFilingType][Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.CreatingActionCodeColumn] =
            Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.FilingCode;

        var outcome = await Service().CreateAsync(
            ActiveRightRequest(IpStageFiled, IpFilingType, null, null, FilingDate), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var (_, _, rightFields) = _creates.Single(c => c.Table == IpFamilyInvariant.RightTable);
        Text(rightFields, "sprk_lifecycle").Should().Be("659490001");
        Text(rightFields, "sprk_st27state").Should().Be("659490000");
        Text(rightFields, "sprk_st27stage").Should().Be("659490000");
    }

    private static readonly Guid IpReasonExpired = Guid.Parse("a0230000-0000-4000-8000-0000000000a5");

    private void ClosedStageAndReasons()
    {
        _scripted.RowValues[IpStageClosed] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "CLOSED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490003,
            ["sprk_st27state"] = 659490003,
            ["sprk_st27stage"] = 659490005,
        };
        _scripted.RowValues[IpReasonAbandoned] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "ABANDONED",
            ["sprk_nonroutine"] = true,
            ["sprk_st27state"] = 659490001,
            ["sprk_continuedinlaterfilings"] = false,
        };
        _scripted.RowValues[IpReasonExpired] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "EXPIRED",
            ["sprk_nonroutine"] = false,
            ["sprk_st27state"] = 659490003,
            ["sprk_continuedinlaterfilings"] = false,
        };
    }

    [Theory]
    [InlineData("routine")]
    [InlineData("non-routine")]
    public async Task CreateAsync_ARightNamingAClosedReason_IsRefusedWriterOnly_NothingCreated(string kind)
    {
        // DEF-40 (c): the closed reason is the stage change's alone, so a right is created open (or Planned) and closed there. That covers the
        // non-routine reason the create refused before (task 023 c4 slice C) and the routine one it used to accept.
        IpWorld();
        ClosedStageAndReasons();

        var outcome = await Service().CreateAsync(
            RightRequestAtStage(IpStageClosed, kind == "routine" ? IpReasonExpired : IpReasonAbandoned), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        outcome.Refusal.Detail.Should().Contain(IpStatusRules.ClosedReasonColumn);
        _creates.Should().NotContain(c => c.Table == IpFamilyInvariant.RightTable);
        _creates.Where(c => c.Table == IpFamilyInvariant.FamilyTable).Select(c => c.Id)
            .Should().BeSubsetOf(_deletedFamilies, "nothing is left written, not even a one-member family");
    }

    [Fact]
    public async Task CreateAsync_ARightAtAClosingStageWithNoReason_IsStillRefused_SoNoCreateMakesAClosedRight()
    {
        IpWorld();
        ClosedStageAndReasons();

        var outcome = await Service().CreateAsync(RightRequestAtStage(IpStageClosed), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.CloseWithoutReason);
        _creates.Should().NotContain(c => c.Table == IpFamilyInvariant.RightTable);
    }

    // =====================================================================================
    // E2: a family-less right gets a one-member family first
    // =====================================================================================

    [Fact]
    public async Task CreateAsync_ARightNamingNoFamily_CreatesItsOneMemberFamilyFirst_ThenTheRightBoundToIt_WithTheIdentityDerived()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "EP 23 123 456.7"), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Select(c => c.Table).Should().Equal(IpFamilyInvariant.FamilyTable, IpFamilyInvariant.RightTable);
        var (_, familyId, familyFields) = _creates[0];
        Text(familyFields, "sprk_name").Should().Be("Widget", "the family takes the right's title");
        var (_, rightId, rightFields) = _creates[1];
        outcome.CreatedId.Should().Be(rightId);
        Text(rightFields, "sprk_FamilyId@odata.bind").Should().Be($"/sprk_ipfamilies({familyId:D})");
        Text(rightFields, IpIdentity.IdentityNumberColumn).Should().Be("EP231234567");
        Text(rightFields, IpIdentity.ApplicationNumberNormColumn).Should().Be("EP231234567");
        Text(rightFields, IpIdentity.DiscriminatorColumn).Should().Be("UP", "the filing type's discriminator part");
        _deletedFamilies.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_ARightNamingItsPriorityClaim_WritesIt()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(
            WebApiRequest(IpFamilyInvariant.RightTable, new Dictionary<string, object?>
            {
                ["sprk_name"] = "Widget",
                ["sprk_iptype"] = Patent,
                ["sprk_applicationnumber"] = "17/123,456",
                ["sprk_priorityclaim"] = 100000001,
                ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
                ["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({IpFilingType:D})",
                ["sprk_FamilyId_bind"] = $"/sprk_ipfamilies({IpExistingFamily:D})",
            }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(_creates.Should().ContainSingle().Subject.Fields, "sprk_priorityclaim").Should().Be("100000001");
    }

    [Fact]
    public async Task CreateAsync_ARightNamingItsFamily_CreatesOnlyTheRight()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456", IpExistingFamily), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(_creates.Should().ContainSingle().Subject.Fields, "sprk_FamilyId@odata.bind").Should().Be($"/sprk_ipfamilies({IpExistingFamily:D})");
    }

    // =====================================================================================
    // E2 compensation: refused at step 5½, refused by the identity key, or faulted → the family is deleted
    // =====================================================================================

    [Fact]
    public async Task CreateAsync_AFamilyLessRightRefusedByItsChecks_DeletesTheFamilyItMade_AndReturnsTheRefusal()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(RightRequest(IpMissingFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.NotFoundOrDenied, "a filing type that does not exist");
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(StatusCodes.Status404NotFound);
        var family = _creates.Should().ContainSingle("only the family was written").Subject;
        family.Table.Should().Be(IpFamilyInvariant.FamilyTable);
        _deletedFamilies.Should().Equal(family.Id);
        _createAttempts.Should().ContainSingle("the right never reached step 11");
    }

    [Fact]
    public async Task CreateAsync_AFamilyLessRightWhoseIdentityIsHeld_Is409IdentityDuplicate_AndDeletesTheFamily()
    {
        IpWorld();
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(IpFamilyInvariant.RightTable, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>(), null))
            .ThrowsAsync(NumberTaken());
        QueryExpression? asked = null;
        _readBack
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) =>
            {
                if (!IsNumberQuery(q))
                    asked = q; // the identity probe, not the number allocator's reads (task 024)
            })
            .Returns((QueryExpression q, CancellationToken ct) => IsNumberQuery(q)
                ? _numbers.QueryAsync(q, ct)
                : Task.FromResult(new EntityCollection([new Entity(IpFamilyInvariant.RightTable, Guid.NewGuid())])));

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "EP 23 123 456.7"), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.IdentityDuplicate);
        var problem = Problem(outcome, IpFamilyInvariant.RightTable);
        problem.Status.Should().Be(StatusCodes.Status409Conflict);
        problem.Extensions["errorCode"].Should().Be(IpErrorCodes.IdentityDuplicate);
        asked!.Criteria.Conditions.Select(c => c.Values.Single()).Should().Equal(IpOffice, (int)Patent, "EP231234567", "UP");
        _deletedFamilies.Should().Equal(_creates.Single().Id);
    }

    [Theory]
    [InlineData("EP 23 123 456.7")]
    [InlineData("23 123 456.7")]
    public async Task CreateAsync_AtAnEpOffice_EitherSpellingOfAHeldApplication_Is409IdentityDuplicate_OnTheOfficeCanonicalNumber(string printed)
    {
        // DEF-27 (#4057): the identity number is office-canonical, so both spellings of one EP application write and probe the same
        // identity: the alternate key refuses the second right, whichever spelling the first was typed in.
        IpWorld();
        _scripted.RowValues[IpOffice] = new Dictionary<string, object?> { ["sprk_st3code"] = "EP", ["sprk_officekind"] = 100000000, ["sprk_treatypct"] = true };
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(IpFamilyInvariant.RightTable, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>(), null))
            .ThrowsAsync(NumberTaken());
        QueryExpression? asked = null;
        _readBack
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) =>
            {
                if (!IsNumberQuery(q))
                    asked = q;
            })
            .Returns((QueryExpression q, CancellationToken ct) => IsNumberQuery(q)
                ? _numbers.QueryAsync(q, ct)
                : Task.FromResult(new EntityCollection([new Entity(IpFamilyInvariant.RightTable, Guid.NewGuid())])));

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, printed), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.IdentityDuplicate);
        asked!.Criteria.Conditions.Select(c => c.Values.Single()).Should().Equal(IpOffice, (int)Patent, "231234567", "UP");
    }

    [Theory]
    [InlineData("EP 23 123 456.7", "EP231234567")]
    [InlineData("23 123 456.7", "231234567")]
    public async Task CreateAsync_AtAnEpOffice_WritesTheOfficeCanonicalIdentity_AndKeepsThePrintedAndNormalisedNumbers(
        string printed, string normalisedAsPrinted)
    {
        IpWorld();
        _scripted.RowValues[IpOffice] = new Dictionary<string, object?> { ["sprk_st3code"] = "EP", ["sprk_officekind"] = 100000000, ["sprk_treatypct"] = true };

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, printed), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var (_, _, rightFields) = _creates.Single(c => c.Table == IpFamilyInvariant.RightTable);
        Text(rightFields, IpIdentity.IdentityNumberColumn).Should().Be("231234567", "one identity for both spellings");
        Text(rightFields, IpIdentity.ApplicationNumberNormColumn).Should().Be(normalisedAsPrinted);
        Text(rightFields, IpIdentity.ApplicationNumberColumn).Should().Be(printed, "the printed number stays as typed");
    }

    [Fact]
    public async Task CreateAsync_WhenTheKeyRefusalIsNotTheIdentity_TheFaultPropagates_AndTheFamilyIsDeleted()
    {
        IpWorld();
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(IpFamilyInvariant.RightTable, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>(), null))
            .ThrowsAsync(NumberTaken());
        _readBack
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => IsNumberQuery(q) ? _numbers.QueryAsync(q, ct) : Task.FromResult(new EntityCollection()));

        var create = () => Service().CreateAsync(RightRequest(IpFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        await create.Should().ThrowAsync<HttpRequestException>("another alternate key refused it: never named as a duplicate identity");
        _deletedFamilies.Should().ContainSingle();
    }

    [Fact]
    public async Task CreateAsync_WhenTheRightsCreateFaults_DeletesTheFamily_AndRethrows()
    {
        IpWorld();
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(IpFamilyInvariant.RightTable, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>(), null))
            .ThrowsAsync(new TimeoutException("Dataverse did not answer"));

        var create = () => Service().CreateAsync(RightRequest(IpFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        await create.Should().ThrowAsync<TimeoutException>();
        var family = _creates.Should().ContainSingle().Subject;
        family.Table.Should().Be(IpFamilyInvariant.FamilyTable);
        _deletedFamilies.Should().Equal(family.Id);
    }

    [Fact]
    public async Task CreateAsync_WhenTheFamilysOwnCreateFaults_DeletesItUnderTheIdItSent_AndRethrows_WithNoRightAttempted()
    {
        // NFR-03: a family create that faulted may still have landed; its id was chosen first, so the compensation can name it.
        IpWorld();
        _createFaults.Enqueue(new HttpRequestException("Dataverse answered 500", null, System.Net.HttpStatusCode.InternalServerError));

        var create = () => Service().CreateAsync(RightRequest(IpFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        await create.Should().ThrowAsync<HttpRequestException>();
        var attempt = _createAttempts.Should().ContainSingle("the right is never attempted").Subject;
        attempt.Table.Should().Be(IpFamilyInvariant.FamilyTable);
        _deletedFamilies.Should().Equal(attempt.Id);
    }

    [Fact]
    public async Task CreateAsync_WhenTheCompensatingDeleteFails_TheRefusalIsStillReturned()
    {
        IpWorld();
        _readBack
            .Setup(e => e.DeleteAsync(IpFamilyInvariant.FamilyTable, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse did not answer"));

        var outcome = await Service().CreateAsync(RightRequest(IpMissingFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.NotFoundOrDenied, "the right's answer, not the delete's fault");
    }

    // =====================================================================================
    // Task 030 census: the family is a secure root, so a right is owned as its family's child (secure / ordinary / refusal)
    // =====================================================================================

    private static readonly Guid IpSecureFamily = Guid.Parse("a0300000-0000-4000-8000-0000000000f1");
    private static readonly Guid IpOrdinaryFamily = Guid.Parse("a0300000-0000-4000-8000-0000000000f2");

    [Fact]
    public async Task CreateAsync_ARightUnderASecureFamily_IsOwnedByTheSecureTeam_NeverTheCallersUnit()
    {
        IpWorld();
        _world.WithRecord(IpFamilyInvariant.FamilyTable, IpSecureFamily, Directory.SecureBu, isSecure: true,
            owningTeam: Directory.SecureNamedTeam);

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456", IpSecureFamily), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        Owner(fields).Should().Be(Directory.SecureNamedTeam, "secure-if-any: the family is a secure root (task 030)");
        Text(fields, "sprk_RegardingIPFamily@odata.bind").Should().Be($"/sprk_ipfamilies({IpSecureFamily:D})",
            "the family stamp is bound in the create body");
    }

    [Fact]
    public async Task CreateAsync_ARightUnderAnOrdinaryFamily_IsOwnedByTheIpOwnerTeamOfTheFamilysUnit()
    {
        IpWorld();
        _world.WithRecord(IpFamilyInvariant.FamilyTable, IpOrdinaryFamily, Directory.ChildBu, isSecure: false,
            owningTeam: Directory.IpOwnerTeam);

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456", IpOrdinaryFamily), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Owner(_creates.Should().ContainSingle().Subject.Fields).Should().Be(Directory.IpOwnerTeam,
            "task 038a: a child of an ordinary IP family is owned by the IP owner team of its parent's business unit, never that unit's default team");
    }

    [Fact]
    public async Task CreateAsync_ARightUnderAFamilyTheCallerCannotAppendTo_IsTheUniformNotFound_AndCreatesNothing()
    {
        IpWorld();
        _world.WithRecord(IpFamilyInvariant.FamilyTable, IpSecureFamily, Directory.SecureBu, isSecure: true,
            owningTeam: Directory.SecureNamedTeam);
        _scripted.NoAppendTo.Add(IpSecureFamily);

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456", IpSecureFamily), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.NotFoundOrDenied);
        Problem(outcome, IpFamilyInvariant.RightTable).Status.Should().Be(StatusCodes.Status404NotFound);
        _createAttempts.Should().BeEmpty();
    }

    // =====================================================================================
    // System principals and protected rows
    // =====================================================================================

    [Fact]
    public async Task CreateAsync_AsTheSystem_ARight_IsRefusedSystemPrincipalUnsupported_AndNoFamilyIsMade()
    {
        IpWorld();
        var request = await MappedRequest(IpFamilyInvariant.RightTable, new { sprk_name = "Widget" });
        _journal.Clear();

        var outcome = await Service().CreateAsync(
            request, RecordCreationPrincipal.ForSystem(RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.SystemPrincipalUnsupportedCode);
        _createAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_AnIdentitySentByTheCaller_IsReplacedByTheBffsValue()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(WebApiRequest(IpFamilyInvariant.RightTable, new
        {
            sprk_name = "Widget",
            sprk_iptype = Patent,
            sprk_applicationnumber = "17/123,456",
            sprk_identitynumbernorm = "CALLER",
            sprk_identitydiscriminator = "C09",
            sprk_FamilyId_bind = $"/sprk_ipfamilies({IpExistingFamily:D})",
            sprk_OfficeId_bind = $"/sprk_countryregion_refs({IpOffice:D})",
        }), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        Text(fields, IpIdentity.IdentityNumberColumn).Should().Be("17123456");
        Text(fields, IpIdentity.DiscriminatorColumn).Should().Be(IpIdentity.BaseDiscriminator, "no filing type: BASE, never the caller's");
    }

    [Fact]
    public async Task CreateAsync_ACallerWithoutCreateOnRights_IsRefused_AndTheFamilyItMadeIsDeleted()
    {
        IpWorld();
        _scripted.Held.Remove("prvCreatesprk_ipright");

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456"), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull("the caller's own Create privilege is asked as the caller");
        var family = _creates.Should().ContainSingle().Subject;
        family.Table.Should().Be(IpFamilyInvariant.FamilyTable);
        _deletedFamilies.Should().Equal(family.Id);
    }

    [Fact]
    public async Task CreateAsync_AFilingTypeRow_IsRefusedReferenceRowProtected_AndNothingIsWritten()
    {
        IpWorld();
        _scripted.Held.Add("prvCreatesprk_ipfilingtype_ref");
        _scripted.Held.Add("prvAppendsprk_ipfilingtype_ref");

        var outcome = await Service().CreateAsync(
            WebApiRequest(IpIdentity.FilingTypeTable, new { sprk_name = "Firm's own type", sprk_code = "XX-PAT-OWN" }), AsCaller(),
            CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.ReferenceRowProtected);
        Problem(outcome, IpIdentity.FilingTypeTable).Status.Should().Be(StatusCodes.Status400BadRequest);
        _createAttempts.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_ARightNamingItsLifecycle_IsRefusedBeforeAnythingIsWritten()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(
            WebApiRequest(IpFamilyInvariant.RightTable, new
            {
                sprk_name = "Widget",
                sprk_lifecycle = 100000001,
                sprk_FamilyId_bind = $"/sprk_ipfamilies({IpExistingFamily:D})",
            }),
            AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull("FR-14: the lifecycle follows the stage and is never written directly");
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        outcome.Refusal.Detail.Should().Contain("sprk_lifecycle");
        _createAttempts.Should().BeEmpty();
    }
}
