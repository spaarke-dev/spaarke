using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP write-path foundation's pure logic. Every IP check is a caller-independent static core
/// (owner 2026-12-08): each is called here with NO caller and, where it reads, a plain reader delegate. Also the identity derive
/// (FR-10), the family payload helpers (FR-09), the key-field change's shape (E1) and the registry's IP entries. Domain-logic
/// tests (ADR-038): no mocks, no I/O.
/// </summary>
public class IpWritePathFoundationTests
{
    private static readonly Guid Office = Guid.Parse("a0210000-0000-4000-8000-000000000001");
    private static readonly Guid FilingType = Guid.Parse("a0210000-0000-4000-8000-000000000002");
    private static readonly Guid Family = Guid.Parse("a0210000-0000-4000-8000-000000000003");

    private static IpRuleRow Right(params (string Column, object? Value)[] values) =>
        new("sprk_ipright", values.ToDictionary(v => v.Column, v => v.Value, StringComparer.OrdinalIgnoreCase));

    /// <summary>A reader that answers one filing type row with the given discriminator part (any other record: missing).</summary>
    private static InvoiceFamilyCoreRecordGuard.RecordLookup FilingTypeReader(string? part) => (table, id, columns, _) =>
        Task.FromResult<Entity?>(table == IpIdentity.FilingTypeTable && id == FilingType
            ? new Entity(table, id) { [IpIdentity.FilingTypeDiscriminatorColumn] = part }
            : null);

    // =====================================================================================
    // The cores run with no caller (owner 2026-12-08: system principals)
    // =====================================================================================

    [Fact]
    public async Task FamilyCheck_WithNoCaller_ARightNamingNoFamily_IsRefusedFamilyMissing()
    {
        var result = await IpFamilyInvariant.CheckAsync(Right(("sprk_name", "Widget")), read: null, CancellationToken.None);

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(IpErrorCodes.FamilyMissing);
        result.Refusal.IsUndecided.Should().BeFalse("what the row names wrong is a 400, not an undecided check");
    }

    [Fact]
    public async Task FamilyCheck_WithNoCaller_ARightNamingAFamily_AndAnyOtherTable_AreAdmitted()
    {
        (await IpFamilyInvariant.CheckAsync(Right((IpFamilyInvariant.FamilyColumn, Family)), null, CancellationToken.None))
            .Refusal.Should().BeNull();
        (await IpFamilyInvariant.CheckAsync(new IpRuleRow("sprk_ipfamily", new Dictionary<string, object?>()), null, CancellationToken.None))
            .Refusal.Should().BeNull("only a right needs a family");
    }

    [Fact]
    public async Task IdentityDerive_WithNoCaller_ReadsTheFilingTypesPart_AndWritesTheIdentityColumns()
    {
        var result = await IpIdentity.DeriveAsync(
            Right((IpIdentity.ApplicationNumberColumn, "EP 23 123 456.7"), (IpIdentity.FilingTypeColumn, FilingType)),
            FilingTypeReader("up"), CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            [IpIdentity.ApplicationNumberNormColumn] = "EP231234567",
            [IpIdentity.InternationalNumberNormColumn] = null,
            [IpIdentity.IdentityNumberColumn] = "EP231234567",
            [IpIdentity.DiscriminatorColumn] = "UP",
        });
    }

    [Fact]
    public async Task IdentityDerive_WithNoReader_WhenTheRightNamesAFilingType_IsUndecidedCheckFailed_NeverBase()
    {
        var result = await IpIdentity.DeriveAsync(Right((IpIdentity.FilingTypeColumn, FilingType)), read: null, CancellationToken.None);

        result.Refusal.Should().NotBeNull("a part that could not be read is never taken as BASE (fail closed)");
        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task IdentityDerive_WhenTheFilingTypeCannotBeRead_IsUndecided_AndWhenItDoesNotExist_IsNotFound()
    {
        InvoiceFamilyCoreRecordGuard.RecordLookup unreadable = (table, id, _, _) => Task.FromResult<Entity?>(new Entity(table, id));
        var undecided = await IpIdentity.DeriveAsync(Right((IpIdentity.FilingTypeColumn, FilingType)), unreadable, CancellationToken.None);
        undecided.Refusal!.IsUndecided.Should().BeTrue("a caller's read of a row they may not read comes back with no columns");

        var missing = await IpIdentity.DeriveAsync(
            Right((IpIdentity.FilingTypeColumn, Guid.Parse("a0210000-0000-4000-8000-0000000000ff"))), FilingTypeReader("UP"),
            CancellationToken.None);
        missing.Refusal!.ParentUnavailable.Should().BeTrue("a filing type that does not exist is the uniform not-found");
    }

    [Fact]
    public async Task IdentityDerive_ARightWithNoFilingType_IsBase_WithoutARead()
    {
        var result = await IpIdentity.DeriveAsync(Right((IpIdentity.InternationalNumberColumn, "PCT/US2023/012345")), read: null,
            CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns[IpIdentity.IdentityNumberColumn].Should().Be("PCTUS2023012345", "the international number when there is no application number");
        result.AdditionalColumns[IpIdentity.DiscriminatorColumn].Should().Be(IpIdentity.BaseDiscriminator);
    }

    /// <summary>A reader that answers one office row with the given ST.3 code (any other record: missing).</summary>
    private static InvoiceFamilyCoreRecordGuard.RecordLookup OfficeReader(string code) => (table, id, columns, _) =>
        Task.FromResult<Entity?>(table == "sprk_countryregion_ref" && id == Office
            ? new Entity(table, id) { ["sprk_st3code"] = code }
            : null);

    [Theory]
    [InlineData("EP 23 123 456.7")]
    [InlineData("23 123 456.7")]
    public async Task IdentityDerive_ReadsTheRightsOffice_AndKeysTheOfficeCanonicalNumber(string printed)
    {
        // DEF-27 (#4057): both spellings of one EP application write the same identity number, so the alternate key refuses the second.
        var result = await IpIdentity.DeriveAsync(
            Right((IpIdentity.ApplicationNumberColumn, printed), (IpIdentity.OfficeColumn, Office)), OfficeReader("ep"), CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns[IpIdentity.IdentityNumberColumn].Should().Be("231234567");
        result.AdditionalColumns[IpIdentity.ApplicationNumberNormColumn].Should().Be(IpNumberNormalizer.Normalise(printed), "the norm column keeps the printed form");
    }

    [Fact]
    public async Task IdentityDerive_WhenTheOfficeCannotBeRead_IsUndecided_AndWhenItDoesNotExist_IsNotFound()
    {
        InvoiceFamilyCoreRecordGuard.RecordLookup unreadable = (table, id, _, _) => Task.FromResult<Entity?>(new Entity(table, id));
        var undecided = await IpIdentity.DeriveAsync(
            Right((IpIdentity.ApplicationNumberColumn, "23 123 456.7"), (IpIdentity.OfficeColumn, Office)), unreadable, CancellationToken.None);
        undecided.Refusal!.IsUndecided.Should().BeTrue("an office that could not be read never keys the plain form (fail closed)");
        undecided.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);

        var missing = await IpIdentity.DeriveAsync(
            Right((IpIdentity.ApplicationNumberColumn, "23 123 456.7"), (IpIdentity.OfficeColumn, Office)), FilingTypeReader("UP"),
            CancellationToken.None);
        missing.Refusal!.ParentUnavailable.Should().BeTrue("an office that does not exist is the uniform not-found");
    }

    [Fact]
    public async Task SeamsAndAllocator_WithNoCaller_AdmitEveryRow()
    {
        var row = Right(("sprk_name", "Widget"));
        IpRuleRow.Check[] seams =
        [
            IpStatusRules.CheckAsync, IpLinkRules.CheckAsync, IpPartyRules.CheckAsync, IpReferenceNumberAllocator.AllocateAsync,
        ];

        foreach (var seam in seams)
        {
            var result = await seam(row, null, CancellationToken.None);
            result.Refusal.Should().BeNull("a seam admits until its task (023 to 026) fills it (classification is task 022's, tested in IpClassificationRulesTests)");
            result.AdditionalColumns.Should().BeEmpty();
        }
    }

    // =====================================================================================
    // Identity derive (FR-10; acceptance criterion 11, option 1: the printed form is compared)
    // =====================================================================================

    // DEF-27 (#4057): the identity number is office-canonical, so one number typed two ways is ONE identity at its office; the
    // normalised application number column keeps the form as printed.
    [Theory]
    [InlineData("EP", "EP 23 123 456.7", "EP231234567")]
    [InlineData("EP", "23 123 456.7", "231234567")]
    public void Derive_TheTwoPrintedFormsOfOneEpNumber_AreOneIdentity_TheNormColumnKeepsThePrintedForm(
        string office, string printed, string normalisedAsPrinted)
    {
        var values = IpIdentity.Derive(office, printed, null, null);

        values.IdentityNumber.Should().Be("231234567");
        values.ApplicationNumberNorm.Should().Be(normalisedAsPrinted);
    }

    [Theory]
    [InlineData("PCT/US2023/050012", "PCTUS2023050012")]
    [InlineData("US2023/050012", "2023050012")]
    public void Derive_TheTwoPrintedFormsOfOnePctNumber_AreOneIdentity_AtWo(string printed, string normalisedAsPrinted)
    {
        var values = IpIdentity.Derive("WO", printed, null, null);

        values.IdentityNumber.Should().Be("US2023050012");
        values.ApplicationNumberNorm.Should().Be(normalisedAsPrinted);
    }

    [Fact]
    public void Derive_AnotherOfficesPrefix_IsKept_AndARightWithNoOffice_KeysThePlainForm()
    {
        IpIdentity.Derive("DE", "EP 23 123 456.7", null, null).IdentityNumber.Should().Be("EP231234567");
        IpIdentity.Derive(null, "EP 23 123 456.7", null, null).IdentityNumber.Should().Be("EP231234567");
    }

    [Fact]
    public void Derive_TheInternationalNumber_IsOfficeCanonicalToo_WhenThereIsNoApplicationNumber()
    {
        IpIdentity.Derive("WO", null, "PCT/US2023/050012", null).IdentityNumber
            .Should().Be(IpIdentity.Derive("WO", null, "US2023/050012", null).IdentityNumber).And.Be("US2023050012");
    }

    [Fact]
    public void Derive_TheUsLabel_IsDropped_SoBothSpellingsAreOneIdentity() =>
        IpIdentity.Derive("US", "US 17/123,456", null, null).IdentityNumber.Should().Be(IpIdentity.Derive("US", "17123456", null, null).IdentityNumber);

    [Fact]
    public void Derive_TheApplicationNumberWinsOverTheInternationalNumber()
    {
        var values = IpIdentity.Derive("US", "17/123,456", "PCT/US2023/012345", null);

        values.IdentityNumber.Should().Be("17123456");
        values.InternationalNumberNorm.Should().Be("PCTUS2023012345");
    }

    [Theory]
    [InlineData(null, "BASE")]
    [InlineData("  ", "BASE")]
    [InlineData(" up ", "UP")]
    public void Derive_TheDiscriminator_IsThePartUpperCased_ElseBase(string? part, string expected) =>
        IpIdentity.Derive("EP", "1", null, part).Discriminator.Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("EP")]
    [InlineData("WO")]
    public void Derive_ARightWithNoNumber_HasNoIdentityNumber_SoItIsNotKeyed(string? office) =>
        IpIdentity.Derive(office, null, "  ", null).IdentityNumber.Should().BeNull();

    // =====================================================================================
    // Key path and duplicate query (acceptance criterion 12)
    // =====================================================================================

    [Fact]
    public void WebApiKeyPath_SpellsTheOfficeAsItsValueName_AndDoublesQuotes()
    {
        IpIdentity.WebApiKeyPath(Office, 100000000, "O'1", "BASE").Should().Be(
            $"sprk_iprights(_sprk_officeid_value={Office:D},sprk_iptype=100000000,sprk_identitynumbernorm='O''1',sprk_identitydiscriminator='BASE')");
    }

    [Fact]
    public void DuplicateQuery_AsksForOneRightWithAllFourIdentityValues()
    {
        var query = IpIdentity.DuplicateQuery(Office, 100000001, "EP231234567", "UP");

        query.EntityName.Should().Be("sprk_ipright");
        query.TopCount.Should().Be(1);
        query.Criteria.Conditions.Select(c => (c.AttributeName, c.Operator, c.Values.Single())).Should().BeEquivalentTo(new[]
        {
            (IpIdentity.OfficeColumn, ConditionOperator.Equal, (object)Office),
            (IpIdentity.IpTypeColumn, ConditionOperator.Equal, (object)100000001),
            (IpIdentity.IdentityNumberColumn, ConditionOperator.Equal, (object)"EP231234567"),
            (IpIdentity.DiscriminatorColumn, ConditionOperator.Equal, (object)"UP"),
        });
    }

    // =====================================================================================
    // Family payload helpers (FR-09; owner 2026-12-08, E2)
    // =====================================================================================

    private static RecordCreationPayload.WebApi Body(string json) => new(JsonDocument.Parse(json).RootElement.Clone());

    [Theory]
    [InlineData("""{"sprk_name":"A"}""", true)]
    [InlineData("""{"sprk_name":"A","sprk_FamilyId@odata.bind":null}""", true)]
    [InlineData("""{"sprk_name":"A","sprk_FamilyId@odata.bind":"/sprk_ipfamilies(a0210000-0000-4000-8000-000000000003)"}""", false)]
    [InlineData("""{"_sprk_familyid_value":"a0210000-0000-4000-8000-000000000003"}""", false)]
    [InlineData("""{"SPRK_FAMILYID":"a0210000-0000-4000-8000-000000000003"}""", false)]
    [InlineData("""["not","a","row"]""", false)]
    public void NamesNoFamily_ReadsEveryFormAWriterSends(string json, bool namesNone) =>
        IpFamilyInvariant.NamesNoFamily(Body(json)).Should().Be(namesNone);

    [Fact]
    public void OneMemberFamilyPayload_CopiesTheTitleAndIpTypeOnly()
    {
        var family = (RecordCreationPayload.WebApi)IpFamilyInvariant.OneMemberFamilyPayload(
            Body("""{"sprk_name":"Widget","sprk_iptype":100000000,"sprk_applicationnumber":"17/123,456"}"""));

        family.Body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_name", "sprk_iptype");
        family.Body.GetProperty("sprk_iptype").GetInt32().Should().Be(100000000);
    }

    [Fact]
    public void WithFamily_AWebApiBody_ReplacesANullFamilyKeyWithTheBind()
    {
        var bound = (RecordCreationPayload.WebApi)IpFamilyInvariant.WithFamily(
            Body("""{"sprk_name":"Widget","sprk_FamilyId@odata.bind":null}"""), Family);

        bound.Body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_name", "sprk_FamilyId@odata.bind");
        bound.Body.GetProperty("sprk_FamilyId@odata.bind").GetString().Should().Be($"/sprk_ipfamilies({Family:D})");
        IpFamilyInvariant.NamesNoFamily(bound).Should().BeFalse();
    }

    [Fact]
    public void WithFamily_AMappedItem_SetsTheLookupAndDropsTheClear()
    {
        var item = new DataverseWriteItemMapper.MappedItem("""{"sprk_name":"Widget","sprk_FamilyId@odata.bind":null}""", ["sprk_name", "sprk_familyid"])
        {
            ClearedColumns = ["sprk_familyid"],
        };

        var bound = ((RecordCreationPayload.Mapped)IpFamilyInvariant.WithFamily(new RecordCreationPayload.Mapped(item), Family)).Item;

        bound.Lookups.Should().ContainSingle(l => l.Column == "sprk_familyid" && l.RecordId == Family && l.RelatedEntitySet == "sprk_ipfamilies");
        bound.ClearedColumns.Should().BeEmpty();
        bound.Columns.Should().ContainSingle(c => c == "sprk_familyid");
        IpRuleRow.FromMapped("sprk_ipright", bound).Lookup(IpFamilyInvariant.FamilyColumn).Should().Be(Family);
    }

    // =====================================================================================
    // The key-field change's shape (owner 2026-12-08, E1)
    // =====================================================================================

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("sprk_ipright", """{"sprk_lifecycle":100000001}""", IpErrorCodes.LifecycleWrittenDirectly)]
    [InlineData("sprk_ipright", """{"sprk_familyid":null}""", IpErrorCodes.FamilyMissing)]
    [InlineData("sprk_ipright", """{"sprk_identitynumbernorm":"X"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{"sprk_referencenumber":"X"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{"sprk_name":"X"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{"sprk_officeid":"not-a-guid"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{"sprk_iptype":"100000000"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{"sprk_officeid":null,"SPRK_OFFICEID":null}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipright", """{}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_ipfamily", """{"sprk_familyid":"a0210000-0000-4000-8000-000000000003"}""", IpErrorCodes.KeyChangeInvalid)]
    [InlineData("sprk_matter", """{"sprk_iptype":1}""", IpErrorCodes.KeyChangeInvalid)]
    public void ParseChange_ARefusedShape_NamesItsCode(string table, string body, string code)
    {
        var (change, refusal) = IpKeyFieldChange.ParseChange(table, Json(body));

        change.Should().BeNull();
        refusal!.Code.Should().Be(code);
    }

    [Fact]
    public void ParseChange_EveryKeyFieldOfARight_ParsesToItsKind()
    {
        var (change, refusal) = IpKeyFieldChange.ParseChange("sprk_ipright", Json($$"""
            {"sprk_officeid":"{{Office:D}}","sprk_iptype":100000001,"sprk_filingtypeid":"{{FilingType:D}}","sprk_applicationnumber":" 17/123,456 ",
             "sprk_internationalnumber":""}
            """));

        refusal.Should().BeNull();
        change.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["sprk_officeid"] = Office,
            ["sprk_iptype"] = 100000001L,
            ["sprk_filingtypeid"] = FilingType,
            ["sprk_applicationnumber"] = "17/123,456",
            ["sprk_internationalnumber"] = null,
        });

        // The family is the one key field changed on its own (DEF-40 (c), uac-r2 2026-12-22).
        var (family, familyRefusal) = IpKeyFieldChange.ParseChange("sprk_ipright", Json($$"""{"sprk_familyid":"{{Family:D}}"}"""));
        familyRefusal.Should().BeNull();
        family.Should().BeEquivalentTo(new Dictionary<string, object?> { ["sprk_familyid"] = Family });
    }

    [Fact]
    public void ParseChange_ClearingTheFilingType_IsRefused_SoTheClassificationCannotBeSteppedAround()
    {
        // Task 022: a right that names no filing type is not classified, so a key change cannot clear it.
        var (change, refusal) = IpKeyFieldChange.ParseChange("sprk_ipright", Json("""{"sprk_filingtypeid":null}"""));

        change.Should().BeNull();
        refusal!.Code.Should().Be(IpErrorCodes.KeyChangeInvalid);
    }

    // =====================================================================================
    // The registry's IP entries (E1: key fields locked on every generic update; reference rows protected)
    // =====================================================================================

    [Theory]
    [InlineData("sprk_OfficeId@odata.bind")]
    [InlineData("sprk_iptype")]
    [InlineData("_sprk_filingtypeid_value")]
    [InlineData("sprk_applicationnumber")]
    [InlineData("sprk_internationalnumber")]
    [InlineData("sprk_identitynumbernorm")]
    [InlineData("sprk_identitydiscriminator")]
    [InlineData("sprk_FamilyId@odata.bind")]
    // B4 (owner rule 2026-12-17): the two base dates change only through the typed base-date change (IpBaseDateGenericPathTests has the controls).
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    [InlineData("sprk_priorityclaim")]
    public void RefuseFixedAfterCreateColumns_EveryKeyFieldOfARight_IsRefusedOnAGenericUpdate(string key) =>
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipright", [key])!.RefusalCode
            .Should().Be(RecordTableRules.FixedAfterCreateReasonCode);

    // Task 030 fix (uac-r2 review K1, 2026-12-09): a right's secure flag, Access Permission and security business unit are
    // Spaarke's, as on the family: refused in a caller's create, never mapped, refused on every generic update.
    [Theory]
    [InlineData("sprk_issecure")]
    [InlineData("sprk_accesspermission")]
    [InlineData("sprk_securitybu")]
    [InlineData("SPRK_IsSecure")]
    public void ARightsAccessColumn_IsRefusedInACallersCreate(string column)
    {
        var refusal = RecordCreationService.CallerBlockedColumnRefusal(
            RecordTableRules.Get("sprk_ipright"), "right", ["sprk_name", column]);

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode);
    }

    [Theory]
    [InlineData("sprk_issecure")]
    [InlineData("sprk_accesspermission")]
    [InlineData("sprk_SecurityBU@odata.bind")]
    [InlineData("_sprk_securitybu_value")]
    public void ARightsAccessColumn_IsRefusedOnAGenericUpdate(string key) =>
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipright", [key])!.RefusalCode
            .Should().Be(RecordTableRules.FixedAfterCreateReasonCode);

    [Fact]
    public void ARightsAccessColumns_AreNeverMapped_AndItsTitleStaysOpen()
    {
        var rule = RecordTableRules.Get("sprk_ipright");
        RecordCreationService.ProtectedFromMapping("sprk_ipright", rule, null)
            .Should().Contain(["sprk_issecure", "sprk_accesspermission", "sprk_securitybu"]);

        // Must not fire: an ordinary column of a right is still a caller's.
        RecordCreationService.CallerBlockedColumnRefusal(rule, "right", ["sprk_name"]).Should().BeNull();
    }

    [Fact]
    public void RefuseFixedAfterCreateColumns_ARightsTitle_AndAFamilysIpType_AreDecidedPerColumn()
    {
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipright", ["sprk_name"]).Should().BeNull("only the key fields are locked");
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipfamily", ["sprk_iptype"]).Should().NotBeNull();
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipfilingtype_ref", ["sprk_firmnameoverride"])
            .Should().BeNull("a firm may rename a filing type");
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipfilingtype_ref", ["sprk_identitydiscriminator"]).Should().NotBeNull();
    }

    [Theory]
    [InlineData("sprk_ipright", "sprk_lifecycle")]
    [InlineData("sprk_ipright", "sprk_referencenumber")]
    [InlineData("sprk_ipfamily", "sprk_referencenumbernorm")]
    public void RefuseWriterOnlyColumns_TheLifecycleAndTheReferenceNumber_AreRefusedToEveryGenericWriter(string table, string column) =>
        RecordTableRules.RefuseWriterOnlyColumns(table, [column])!.RefusalCode
            .Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);

    [Fact]
    public async Task IpReferenceRowProtected_AnyRow_IsRefusedReferenceRowProtected()
    {
        foreach (var table in RecordTableRules.IpReferenceTables)
        {
            var rule = RecordTableRules.Get(table);
            rule.PreWriteRules.Should().ContainSingle().Which.Should().BeSameAs(RecordTableRules.IpReferenceRowProtected);
            var result = await rule.PreWriteRules[0].Check(
                new PreWriteRow(null!, table, new DataverseWriteItemMapper.MappedItem("{}", [])), CancellationToken.None);
            result.Refusal!.Code.Should().Be(IpErrorCodes.ReferenceRowProtected, table);
        }
    }

    [Fact]
    public void Registry_TheRight_RunsTheFamilyCheckFirst_ThenTheIdentity_ThenTheSeams()
    {
        RecordTableRules.Get("sprk_ipright").PreWriteRules.Should().Equal(
            IpFamilyInvariant.Rule, IpLinkRules.ParentRule, IpIdentity.Rule, IpClassificationRules.Rule, IpStatusRules.Rule,
            IpInternationalFilingDateRule.CreateRule, IpBaseDateRule.CreateRule, IpCreateApprovalRule.Rule, IpReferenceNumberAllocator.Rule);
        // The filing date rule is not in the list both share: the key-field change asks it only for another parent or filing type.
        // Dateless active create (owner 2026-12-17): the base-date rule is the create's only; the key-field change never moves a stage.
        // The key-field change runs the same checks' cores, in the same order (one list, IpRightChecks).
        IpRightChecks.All.Select(c => c.Core).Should().Equal(
            IpFamilyInvariant.CheckAsync, IpLinkRules.CheckParentAsync, IpIdentity.DeriveAsync, IpClassificationRules.CheckAsync,
            IpStatusRules.CheckAsync);
        RecordTableRules.Get("sprk_iprightlink").PreWriteRules.Should().Equal(IpLinkRules.Rule);
        foreach (var party in new[] { "sprk_ipinventor", "sprk_ipinventorlink", "sprk_ipownership" })
            RecordTableRules.Get(party).PreWriteRules.Should().Equal(IpPartyRules.Rule);
    }

    // =====================================================================================
    // Error codes
    // =====================================================================================

    [Fact]
    public void ErrorCodes_AreAllIpPrefixed_AndDistinct()
    {
        var codes = typeof(IpErrorCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(IpErrorCodes.Prefix))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        codes.Should().HaveCountGreaterThan(25).And.OnlyHaveUniqueItems();
        codes.Should().OnlyContain(c => IpErrorCodes.IsIpCode(c));
        IpErrorCodes.IsIpCode("record_creation.check_failed").Should().BeFalse();
        IpErrorCodes.IsIpCode(null).Should().BeFalse();
    }
}
