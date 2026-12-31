using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, NFR-01): the reference number of an IP family and right in the create write, through the REAL
/// service and the REAL IP table rules. A PARTIAL of the pipeline seam fixture. The number columns are set in the ONE app-only create
/// (step 11); a lost race is retried only when the key refused the write and a row holds the number.
/// </summary>
/// <remarks>The family's year token is the UTC year at the time of the test; a run that crosses midnight on 31 December is the only
/// way it could differ, and it would fail rather than pass wrongly.</remarks>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>The numbering world: the records the allocator reads and the numbered rows it counts.</summary>
    private readonly IpNumberStore _numbers = new();

    private static int NumberYear => DateTime.UtcNow.Year;

    private void IpNumberWorld()
    {
        _numbers.AddRecord(new Entity(IpReferenceNumberAllocator.OfficeTable, IpOffice) { [IpReferenceNumberAllocator.OfficeCodeColumn] = "TT" });
        _numbers.AddRecord(new Entity(IpIdentity.FilingTypeTable, IpFilingType) { [IpReferenceNumberAllocator.FilingTypeNumberSuffixColumn] = "A" });
        foreach (var (family, number) in new[]
                 {
                     (IpExistingFamily, "ACME-P2027-0099"), (IpSecureFamily, "ACME-P2027-0098"), (IpOrdinaryFamily, "ACME-P2027-0097"),
                 })
        {
            _numbers.AddRecord(new Entity(IpFamilyInvariant.FamilyTable, family) { [IpReferenceNumberAllocator.NumberColumn] = number });
        }

        foreach (var table in new[] { IpFamilyInvariant.FamilyTable, IpReferenceNumberAllocator.ClientTable, IpReferenceNumberAllocator.OfficeTable, IpIdentity.FilingTypeTable })
        {
            _readBack
                .Setup(e => e.RetrieveAsync(table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(async (string t, Guid id, string[] columns, CancellationToken ct) => (await _numbers.RecordAsync(t, id, columns, ct))!);
        }

        _readBack
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => _numbers.QueryAsync(q, ct));
    }

    /// <summary>A created family or right is a numbered row the next create counts and, for a family, reads by id.</summary>
    private void KeepNumberedRow(string table, Guid id, Dictionary<string, object?> fields)
    {
        if (!IpReferenceNumberAllocator.Numbers(table) || Text(fields, IpReferenceNumberAllocator.NumberColumn) is not { } number)
            return;

        _numbers.AddRow(table, id,
            (IpReferenceNumberAllocator.NumberColumn, number),
            (IpReferenceNumberAllocator.NormColumn, Text(fields, IpReferenceNumberAllocator.NormColumn)));
    }

    /// <summary>A query the number allocator makes (the firm's setting, the sequence scan, the held-number probe), not another check's.</summary>
    private static bool IsNumberQuery(QueryExpression query) =>
        query.EntityName is IpNumberSettings.DefinitionTable or IpNumberSettings.ValueTable
        || query.ColumnSet.Columns.Contains(IpReferenceNumberAllocator.NumberColumn)
        || query.ColumnSet.Columns.Contains(IpReferenceNumberAllocator.NormColumn);

    private static RecordCreationRequest FamilyRequest(string? number = null)
    {
        var body = new Dictionary<string, object?> { ["sprk_name"] = "Widget", ["sprk_iptype"] = Patent };
        if (number is not null)
            body["sprk_referencenumber"] = number;
        return WebApiRequest(IpFamilyInvariant.FamilyTable, body);
    }

    [Fact]
    public async Task CreateAsync_AFamilyNamingNoNumber_IsWrittenWithTheFirmsNextNumber_AndItsKeyCopy_InTheOneCreate()
    {
        IpWorld();
        _numbers.AddNumbered(IpFamilyInvariant.FamilyTable, $"P{NumberYear}-0001");

        var outcome = await Service().CreateAsync(FamilyRequest(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle("the number rides the one app-only create").Subject.Fields;
        Text(fields, "sprk_referencenumber").Should().Be($"P{NumberYear}-0002");
        Text(fields, "sprk_referencenumbernorm").Should().Be($"P{NumberYear}-0002");
        outcome.WrittenColumns.Should().Contain(["sprk_referencenumber", "sprk_referencenumbernorm"]);
    }

    [Fact]
    public async Task CreateAsync_AFamilyNamingItsOwnNumber_KeepsItAsTyped_WithASlashForDisplayAndTheNormalisedCopyForTheKey()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(FamilyRequest("98/12345"), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        Text(fields, "sprk_referencenumber").Should().Be("98/12345");
        Text(fields, "sprk_referencenumbernorm").Should().Be("98-12345");
        _numbers.SequenceScans.Should().Be(0, "a typed number is never computed");
    }

    [Fact]
    public async Task CreateAsync_ATypedFamilyNumberThatIsHeld_Is409IpNumberCollision_AfterOneAttempt_AndCreatesNothing()
    {
        IpWorld();
        _numbers.AddNumbered(IpFamilyInvariant.FamilyTable, "98/12345");
        _createFaults.Enqueue(IpNumberStore.DuplicateKey()); // the key refuses the write: Dataverse holds the same row

        var outcome = await Service().CreateAsync(FamilyRequest("98 12345"), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(IpErrorCodes.NumberCollision);
        var problem = Problem(outcome, IpFamilyInvariant.FamilyTable);
        problem.Status.Should().Be(StatusCodes.Status409Conflict);
        problem.Extensions["errorCode"].Should().Be(IpErrorCodes.NumberCollision);
        _createAttempts.Should().ContainSingle("a typed number is never changed, so it is not retried");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_ALostRaceOnTheComputedNumber_IsRetriedOnTheSameId_WithTheNextNumber_AndOneRowLands()
    {
        IpWorld();
        var raced = false;
        _numbers.AfterSequenceRead = () =>
        {
            // The first scan has been answered (nothing held): a concurrent create now takes number 1 and the key refuses ours.
            if (!raced)
            {
                raced = true;
                _numbers.AddNumbered(IpFamilyInvariant.FamilyTable, $"P{NumberYear}-0001");
                _createFaults.Enqueue(IpNumberStore.DuplicateKey());
            }

            return Task.CompletedTask;
        };

        var outcome = await Service().CreateAsync(FamilyRequest(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _createAttempts.Should().HaveCount(2);
        _createAttempts.Select(a => a.Id).Distinct().Should().ContainSingle("the refused create wrote nothing, so the retry reuses the id");
        Text(_creates.Should().ContainSingle().Subject.Fields, "sprk_referencenumber").Should().Be($"P{NumberYear}-0002");
    }

    [Fact]
    public async Task CreateAsync_AFamilyLessRight_GetsItsFamilysNumber_ThenARightNumberBuiltFromIt()
    {
        IpWorld();

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "EP 23 123 456.7"), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var familyNumber = $"P{NumberYear}-0001";
        Text(_creates[0].Fields, "sprk_referencenumber").Should().Be(familyNumber);
        Text(_creates[1].Fields, "sprk_referencenumber").Should().Be($"{familyNumber}-TT01A", "{family}-{office}{seq:2}{suffix}");
        Text(_creates[1].Fields, "sprk_referencenumbernorm").Should().Be($"{familyNumber}-TT01A");
    }

    [Fact]
    public async Task CreateAsync_ASecondRightInTheSameFamilyAndOffice_TakesTheNextSequence()
    {
        IpWorld();
        _numbers.AddNumbered(IpFamilyInvariant.RightTable, "ACME-P2027-0099-TT01A",
            ("sprk_familyid", new EntityReference(IpFamilyInvariant.FamilyTable, IpExistingFamily)),
            ("sprk_officeid", new EntityReference(IpReferenceNumberAllocator.OfficeTable, IpOffice)));

        var outcome = await Service().CreateAsync(RightRequest(IpFilingType, "17/123,456", IpExistingFamily), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        Text(_creates.Should().ContainSingle().Subject.Fields, "sprk_referencenumber").Should().Be("ACME-P2027-0099-TT02A");
    }

    [Fact]
    public async Task CreateAsync_ACallerNamingARightsNumber_OrAFamilysKeyCopyOrAlias_IsRefusedBlocked_AndNothingIsWritten()
    {
        IpWorld();

        var right = await Service().CreateAsync(WebApiRequest(IpFamilyInvariant.RightTable, new
        {
            sprk_name = "Widget",
            sprk_referencenumber = "MINE-1",
            sprk_FamilyId_bind = $"/sprk_ipfamilies({IpExistingFamily:D})",
        }), AsCaller(), CancellationToken.None);
        var key = await Service().CreateAsync(WebApiRequest(IpFamilyInvariant.FamilyTable, new { sprk_name = "Widget", sprk_referencenumbernorm = "MINE-1" }),
            AsCaller(), CancellationToken.None);
        var alias = await Service().CreateAsync(WebApiRequest(IpFamilyInvariant.FamilyTable, new { sprk_name = "Widget", sprk_referencenumberalias = "OLD-1" }),
            AsCaller(), CancellationToken.None);

        foreach (var refused in new[] { right, key, alias })
            refused.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        _createAttempts.Should().BeEmpty();
    }

    // Task 064 (uac-r2): the columns only a typed writer sets are refused in a caller's create, on every table that holds them.
    [Theory]
    [InlineData("sprk_ipfamily", "sprk_renewalinstruction")]
    [InlineData("sprk_ipfamily", "sprk_renewalservicestartdate")]
    [InlineData("sprk_ipfamily", "sprk_renewalinstructionseton")]
    [InlineData("sprk_ipfamily", "sprk_firstfilingrightid")]
    [InlineData("sprk_ipright", "sprk_renewalinstruction")]
    [InlineData("sprk_ipright", "sprk_renewalservicestartdate")]
    [InlineData("sprk_ipright", "sprk_renewalinstructionseton")]
    [InlineData("sprk_iprenewal", "sprk_duedate")]
    [InlineData("sprk_iprenewal", "sprk_graceperiodend")]
    [InlineData("sprk_iprenewal", "sprk_periodscovered")]
    [InlineData("sprk_iprenewal", "sprk_rightid")]
    [InlineData("sprk_iprenewal", "sprk_designitemid")]
    [InlineData("sprk_iprenewal", "sprk_periodnumber")]
    public async Task CreateAsync_ACallerNamingAWritersColumn_IsRefused_AndNothingIsWritten(string table, string column)
    {
        IpWorld();
        var body = new Dictionary<string, object> { ["sprk_name"] = "Widget", [column] = "2027-01-01" };
        if (table == IpFamilyInvariant.RightTable)
            body["sprk_FamilyId@odata.bind"] = $"/sprk_ipfamilies({IpExistingFamily:D})";

        var outcome = await Service().CreateAsync(WebApiRequest(table, body), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull($"{table}.{column}");
        // A renewal is refused whole (no generic create of the table at all); the family and the right are refused for the column.
        if (table != "sprk_iprenewal")
        {
            outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn, outcome.Refusal.Detail);
            outcome.Refusal.Detail.Should().Contain(column);
        }

        _createAttempts.Should().BeEmpty();
    }

    // The lookup among them, in the bind form a create sends it: the same create-side check.
    [Theory]
    [InlineData("sprk_ipfamily")]
    [InlineData("sprk_ipright")]
    public void TheCreateSideCheck_NamesTheInstructionsSetByLookup_AsACallerBindsIt(string table) =>
        RecordTableRules.RefuseWriterOnlyColumns(table, ["sprk_RenewalInstructionSetBy@odata.bind"]).Should().NotBeNull();

    [Fact]
    public void TheCreateSideCheck_NamesTheFirstFilingRight_AsACallerBindsIt() =>
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipfamily", ["sprk_FirstFilingRightId@odata.bind"]).Should().NotBeNull();

    [Fact]
    public void TheFamilysRegistryEntry_LetsACallerTypeTheNumberAtCreate_NeverChangeIt_AndKeepsTheKeyCopyAndAliasTheServers()
    {
        var family = RecordTableRules.Get(IpFamilyInvariant.FamilyTable);
        var right = RecordTableRules.Get(IpFamilyInvariant.RightTable);

        // Task 029d: plus onboarding's landing columns, which are the import writer's on every IP table (the number itself stays typable).
        // Task 064a (uac-r2 review 1, F4): plus the renewal instruction columns, which only 064c's typed instruction path writes.
        // Plus the first filing right, which only the typed key-field change writes.
        family.WriterOnlyColumns.Should().BeEquivalentTo(
            ["sprk_referencenumbernorm", "sprk_referencenumberalias", "sprk_firstfilingrightid", .. Spaarke.Dataverse.Ip.IpLanding.Columns,
             .. Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter.InstructionColumns]);
        family.FixedAfterCreateColumns.Should().Contain("sprk_referencenumber", "an update cannot change the number (FR-15)");
        right.WriterOnlyColumns.Should().Contain(["sprk_referencenumber", "sprk_referencenumbernorm", "sprk_referencenumberalias"]);
        family.PreWriteRules.Should().Contain(IpReferenceNumberAllocator.Rule);
        right.PreWriteRules.Should().Contain(IpReferenceNumberAllocator.Rule);
    }
}
