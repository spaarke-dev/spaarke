using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, NFR-01; design 5.7): the reference-number allocator's core, over an in-memory store whose
/// alternate key is real (a held normalised number refuses the write), with no caller and no service. The parallel-create test is
/// <c>tests/integration/data-mutation/Ip/IpNumberingConcurrencyTests</c>; the create path's seam tests are
/// <c>RecordCreationServiceIpNumberSeamTests</c>.
/// </summary>
public class IpReferenceNumberAllocatorTests
{
    private const string Family = "sprk_ipfamily";
    private const string Right = "sprk_ipright";
    private const long Patent = 659490000;
    private const long Trademark = 659490003;

    private static readonly Guid Acme = Guid.Parse("a0240000-0000-4000-8000-000000000001");
    private static readonly Guid Beta = Guid.Parse("a0240000-0000-4000-8000-000000000002");
    private static readonly Guid Gamma = Guid.Parse("a0240000-0000-4000-8000-000000000003");
    private static readonly Guid NoNumberClient = Guid.Parse("a0240000-0000-4000-8000-000000000004");
    private static readonly Guid UsOffice = Guid.Parse("a0240000-0000-4000-8000-000000000011");
    private static readonly Guid EpOffice = Guid.Parse("a0240000-0000-4000-8000-000000000012");
    private static readonly Guid ContinuationType = Guid.Parse("a0240000-0000-4000-8000-000000000021");
    private static readonly Guid PlainType = Guid.Parse("a0240000-0000-4000-8000-000000000022");
    private static readonly Guid TheFamily = Guid.Parse("a0240000-0000-4000-8000-000000000031");
    private static readonly Guid OtherFamily = Guid.Parse("a0240000-0000-4000-8000-000000000032");

    private static readonly DateTimeOffset In2027 = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly IpNumberStore _store = new();

    public IpReferenceNumberAllocatorTests()
    {
        _store.AddRecord(Organization(Acme, "ACME"));
        _store.AddRecord(Organization(Beta, "BETA"));
        _store.AddRecord(Organization(Gamma, "GAMMA"));
        _store.AddRecord(new Entity("sprk_organization", NoNumberClient));
        _store.AddRecord(new Entity(IpReferenceNumberAllocator.OfficeTable, UsOffice) { [IpReferenceNumberAllocator.OfficeCodeColumn] = "US" });
        _store.AddRecord(new Entity(IpReferenceNumberAllocator.OfficeTable, EpOffice) { [IpReferenceNumberAllocator.OfficeCodeColumn] = "EP" });
        _store.AddRecord(new Entity(IpIdentity.FilingTypeTable, ContinuationType) { [IpReferenceNumberAllocator.FilingTypeNumberSuffixColumn] = "C" });
        _store.AddRecord(new Entity(IpIdentity.FilingTypeTable, PlainType));
        _store.AddRecord(new Entity(Family, TheFamily) { [IpReferenceNumberAllocator.NumberColumn] = "ACME-P2027-0012" });
        _store.AddRecord(new Entity(Family, OtherFamily) { [IpReferenceNumberAllocator.NumberColumn] = "ACME-P2027-0013" });
    }

    private static Entity Organization(Guid id, string number) =>
        new("sprk_organization", id) { [IpReferenceNumberAllocator.ClientNumberColumn] = number };

    /// <summary>The firm's setting: a definition and its value row (what task 027's admin set will write).</summary>
    private void FirmSets(string pattern, string scope)
    {
        var definition = Guid.NewGuid();
        _store.AddRow(IpNumberSettings.DefinitionTable, definition, (IpNumberSettings.SchemaNameColumn, IpNumberSettings.DefinitionSchemaName));
        _store.AddRow(IpNumberSettings.ValueTable, Guid.NewGuid(),
            (IpNumberSettings.DefinitionIdColumn, new EntityReference(IpNumberSettings.DefinitionTable, definition)),
            (IpNumberSettings.ValueColumn, IpNumberSettings.ToJson(Parsed(pattern, scope))));
    }

    private static IpNumberPattern Parsed(string pattern, string scope)
    {
        IpNumberPattern.Parse(pattern, IpNumberPattern.ParseScope(scope)!.Value, out var parsed, out var error).Should().BeTrue(error);
        return parsed!;
    }

    private static IpRuleRow FamilyRow(Guid? client, long? type = Patent, string? named = null)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (client is { } c)
            values["sprk_clientid"] = c;
        if (type is { } t)
            values["sprk_iptype"] = t;
        if (named is not null)
            values["sprk_referencenumber"] = named;
        return new IpRuleRow(Family, values);
    }

    private static IpRuleRow RightRow(Guid family, Guid? office, Guid? filingType, string? named = null)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_familyid"] = family };
        if (office is { } o)
            values["sprk_officeid"] = o;
        if (filingType is { } f)
            values["sprk_filingtypeid"] = f;
        if (named is not null)
            values["sprk_referencenumber"] = named;
        return new IpRuleRow(Right, values);
    }

    private async Task<string> NextNumberAsync(IpRuleRow row)
    {
        var planned = await IpReferenceNumberAllocator.PlanAsync(row, _store.Reads, In2027, CancellationToken.None);
        planned.Refusal.Should().BeNull(planned.Refusal?.Detail);
        return await planned.Plan!.NextAsync(CancellationToken.None);
    }

    private async Task<RecordCreationRefusal?> WriteAsync(IpRuleRow row, Func<string, string, Task>? write = null)
    {
        var planned = await IpReferenceNumberAllocator.PlanAsync(row, _store.Reads, In2027, CancellationToken.None);
        planned.Refusal.Should().BeNull(planned.Refusal?.Detail);
        return await IpReferenceNumberAllocator.WriteAsync(
            planned.Plan!, _store.Reads,
            (number, norm, _) => write is not null ? write(number, norm) : _store.WriteAsync(row.Table, Guid.NewGuid(), number, norm),
            IpNumberStore.IsDuplicateKey, NullLogger.Instance, CancellationToken.None);
    }

    // =====================================================================================
    // Family numbers from the firm's pattern (AC 1)
    // =====================================================================================

    [Fact]
    public async Task APatternWithClientScope_NumbersTheTwelfthFamilyOfTheClientInTheYear_AsAcmeP2027_0012()
    {
        FirmSets("{client}-{type}{yyyy}-{seq:4}", "client");
        for (var i = 1; i <= 10; i++)
            _store.AddNumbered(Family, $"ACME-P2027-{i:D4}", ("sprk_clientid", new EntityReference("sprk_organization", Acme)));
        _store.AddNumbered(Family, "ACME-T2027-0011", ("sprk_clientid", new EntityReference("sprk_organization", Acme)));
        // None of these counts: another client, another year, a number typed in another shape.
        _store.AddNumbered(Family, "BETA-P2027-0040", ("sprk_clientid", new EntityReference("sprk_organization", Beta)));
        _store.AddNumbered(Family, "ACME-P2026-0090", ("sprk_clientid", new EntityReference("sprk_organization", Acme)));
        _store.AddNumbered(Family, "ACME-LEGACY-7", ("sprk_clientid", new EntityReference("sprk_organization", Acme)));

        (await NextNumberAsync(FamilyRow(Acme))).Should().Be("ACME-P2027-0012");
    }

    [Fact]
    public async Task AFirmThatSetNothing_GetsTheDefaultPattern_OneSequenceForEveryTypeAndClientInTheYear()
    {
        _store.AddNumbered(Family, "P2027-0001");
        _store.AddNumbered(Family, "T2027-0007");
        _store.AddNumbered(Family, "P2026-0050");

        (await NextNumberAsync(FamilyRow(client: null))).Should().Be("P2027-0008");
        (await NextNumberAsync(FamilyRow(client: Beta, type: Trademark))).Should().Be("T2027-0008");
    }

    [Fact]
    public async Task ATypeScopedSequence_CountsTheTypesFamiliesOfEveryClient_AndNoOtherType()
    {
        FirmSets("{client}-{type}{seq:3}", "type");
        _store.AddNumbered(Family, "ACME-P001", ("sprk_iptype", new OptionSetValue((int)Patent)));
        _store.AddNumbered(Family, "BETA-P002", ("sprk_iptype", new OptionSetValue((int)Patent)));
        _store.AddNumbered(Family, "ACME-T009", ("sprk_iptype", new OptionSetValue((int)Trademark)));

        (await NextNumberAsync(FamilyRow(Gamma))).Should().Be("GAMMA-P003");
    }

    [Fact]
    public async Task APatternThatNeedsTheClient_ForAFamilyWithNone_OrAClientWithNoNumber_IsRefusedAsInvalid_AndNothingIsWritten()
    {
        FirmSets("{client}-{type}{yyyy}-{seq:4}", "client");

        foreach (var row in new[] { FamilyRow(client: null), FamilyRow(NoNumberClient) })
        {
            var planned = await IpReferenceNumberAllocator.PlanAsync(row, _store.Reads, In2027, CancellationToken.None);

            planned.Plan.Should().BeNull();
            planned.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Invalid);
            planned.Refusal.Code.Should().Be(RecordCreationRefusal.InvalidPayloadCode);
        }

        _store.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task AStoredSettingThatIsNotAUsablePattern_RefusesTheFamilyAsCheckFailed_NeverNumbersItByTheDefault()
    {
        var definition = Guid.NewGuid();
        _store.AddRow(IpNumberSettings.DefinitionTable, definition, (IpNumberSettings.SchemaNameColumn, IpNumberSettings.DefinitionSchemaName));
        _store.AddRow(IpNumberSettings.ValueTable, Guid.NewGuid(),
            (IpNumberSettings.DefinitionIdColumn, new EntityReference(IpNumberSettings.DefinitionTable, definition)),
            (IpNumberSettings.ValueColumn, """{"pattern":"{client}-{yyyy}","scope":"client"}"""));

        var planned = await IpReferenceNumberAllocator.PlanAsync(FamilyRow(Acme), _store.Reads, In2027, CancellationToken.None);

        planned.Plan.Should().BeNull();
        planned.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Unavailable);
        planned.Refusal.Code.Should().Be(RecordCreationRefusal.CheckFailedCode);
        planned.Refusal.Detail.Should().Contain("{seq:n}");
    }

    // =====================================================================================
    // Right numbers (AC 2)
    // =====================================================================================

    [Fact]
    public async Task TheFirstUsContinuationInAFamily_IsTheFamilyNumberPlusUs01C()
    {
        (await NextNumberAsync(RightRow(TheFamily, UsOffice, ContinuationType))).Should().Be("ACME-P2027-0012-US01C");
    }

    [Fact]
    public async Task ARightsSequenceRunsPerFamilyAndOffice_SoAnotherOfficeOrAnotherFamilyDoesNotCount()
    {
        _store.AddNumbered(Right, "ACME-P2027-0012-US01P", ("sprk_familyid", new EntityReference(Family, TheFamily)), ("sprk_officeid", new EntityReference("sprk_countryregion_ref", UsOffice)));
        _store.AddNumbered(Right, "ACME-P2027-0012-EP01", ("sprk_familyid", new EntityReference(Family, TheFamily)), ("sprk_officeid", new EntityReference("sprk_countryregion_ref", EpOffice)));
        _store.AddNumbered(Right, "ACME-P2027-0013-US05", ("sprk_familyid", new EntityReference(Family, OtherFamily)), ("sprk_officeid", new EntityReference("sprk_countryregion_ref", UsOffice)));

        (await NextNumberAsync(RightRow(TheFamily, UsOffice, ContinuationType))).Should().Be("ACME-P2027-0012-US02C");
        (await NextNumberAsync(RightRow(TheFamily, EpOffice, PlainType))).Should().Be("ACME-P2027-0012-EP02", "a filing type with no suffix adds none");
    }

    [Fact]
    public async Task TheFirmsSuffixOverride_ReplacesTheSeedSuffix()
    {
        _store.AddRecord(new Entity(IpIdentity.FilingTypeTable, ContinuationType)
        {
            [IpReferenceNumberAllocator.FilingTypeNumberSuffixColumn] = "C",
            [IpReferenceNumberAllocator.FilingTypeFirmSuffixColumn] = "K",
        });

        (await NextNumberAsync(RightRow(TheFamily, UsOffice, ContinuationType))).Should().Be("ACME-P2027-0012-US01K");
    }

    [Fact]
    public async Task ARightInAFamilyWithNoNumber_IsRefusedAsUnavailable_AndNothingIsWritten()
    {
        var unnumbered = Guid.NewGuid();
        _store.AddRecord(new Entity(Family, unnumbered));

        var planned = await IpReferenceNumberAllocator.PlanAsync(RightRow(unnumbered, UsOffice, ContinuationType), _store.Reads, In2027, CancellationToken.None);

        planned.Plan.Should().BeNull();
        planned.Refusal!.Code.Should().Be(RecordCreationRefusal.NumberUnavailableCode);
    }

    // =====================================================================================
    // A number the row names (AC 5, AC 6)
    // =====================================================================================

    [Fact]
    public async Task AUniqueManualFamilyNumber_IsKeptAsTyped_WithItsKeyCopy_AndNothingIsRead()
    {
        string? written = null, key = null;

        var refusal = await WriteAsync(FamilyRow(Acme, named: "  MY-FAM 1 "), (number, norm) =>
        {
            (written, key) = (number, norm);
            return Task.CompletedTask;
        });

        refusal.Should().BeNull();
        written.Should().Be("MY-FAM 1", "kept as typed, trimmed");
        key.Should().Be("MY-FAM-1");
        _store.ReadCalls.Should().Be(0, "a named number needs neither the firm's setting nor the sequence");
    }

    [Fact]
    public async Task AnImportedRight_KeepsItsLegacyNumber_AndAnImportedSlashIsStoredForDisplayAndKeyedOnTheNormalisedCopy()
    {
        string? written = null, key = null;

        var refusal = await WriteAsync(RightRow(TheFamily, UsOffice, ContinuationType, named: "98/12345-A"), (number, norm) =>
        {
            (written, key) = (number, norm);
            return Task.CompletedTask;
        });

        refusal.Should().BeNull();
        written.Should().Be("98/12345-A", "the display value keeps the slash");
        key.Should().Be("98-12345-A", "the key never holds one");
    }

    [Theory]
    [InlineData(Family, "MY-FAM/1", "my fam 1")]
    [InlineData(Right, "LEG/2020/45", "LEG-2020-45")]
    public async Task ADuplicateManualOrImportedNumber_IsRefusedAsIpNumberCollision_WithOneWriteAndNoRetry(string table, string held, string typed)
    {
        _store.AddNumbered(table, held);
        var row = table == Family ? FamilyRow(Acme, named: typed) : RightRow(TheFamily, UsOffice, ContinuationType, named: typed);

        var refusal = await WriteAsync(row);

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be(IpErrorCodes.NumberCollision);
        refusal.Kind.Should().Be(RecordCreationRefusalKind.Conflict);
        _store.WriteCalls.Should().Be(1, "a named number is never changed, so a retry cannot help");
        _store.Numbers(table).Should().Equal(held);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("///")]
    public async Task ANamedNumberThatIsBlankOrHoldsNoLetterOrDigit_IsRefusedBeforeAnythingIsWritten(string named)
    {
        var planned = await IpReferenceNumberAllocator.PlanAsync(FamilyRow(Acme, named: named), _store.Reads, In2027, CancellationToken.None);
        var preWrite = await IpReferenceNumberAllocator.AllocateAsync(FamilyRow(Acme, named: named), null, CancellationToken.None);

        planned.Refusal!.Code.Should().Be(RecordCreationRefusal.InvalidPayloadCode);
        preWrite.Refusal.Should().NotBeNull();
        preWrite.Refusal!.Code.Should().Be(RecordCreationRefusal.InvalidPayloadCode);
    }

    [Fact]
    public async Task TheRule_AdmitsARowNamingNoNumber_AndAnyOtherTable_AndRefusesANumberTooLongForTheColumn()
    {
        (await IpReferenceNumberAllocator.AllocateAsync(FamilyRow(Acme), null, CancellationToken.None)).Refusal.Should().BeNull();
        (await IpReferenceNumberAllocator.AllocateAsync(new IpRuleRow("sprk_ipinventor", new Dictionary<string, object?> { ["sprk_referencenumber"] = "" }), null, CancellationToken.None))
            .Refusal.Should().BeNull("the allocator numbers families and rights only");
        (await IpReferenceNumberAllocator.AllocateAsync(FamilyRow(Acme, named: new string('A', 101)), null, CancellationToken.None))
            .Refusal.Should().NotBeNull();
    }

    // =====================================================================================
    // Retry only on a duplicate key (AC 7)
    // =====================================================================================

    [Fact]
    public async Task AFailureThatIsNotADuplicateKey_IsNotRetried_AndPropagates()
    {
        var attempts = 0;
        var act = () => WriteAsync(FamilyRow(client: null), (_, _) =>
        {
            attempts++;
            throw new HttpRequestException("server error", null, HttpStatusCode.InternalServerError);
        });

        await act.Should().ThrowAsync<HttpRequestException>();
        attempts.Should().Be(1, "a create that faulted may have landed, so it is never repeated");
    }

    [Fact]
    public async Task ADuplicateKeyThatNoRowOfTheNumberExplains_IsRethrown_NotRetried_ForTheCallersOwnKeyHandling()
    {
        var attempts = 0;
        var act = () => WriteAsync(RightRow(TheFamily, UsOffice, ContinuationType), (_, _) =>
        {
            attempts++;
            throw IpNumberStore.DuplicateKey();
        });

        await act.Should().ThrowAsync<HttpRequestException>("the right's identity key refused the write, which is not a number race");
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task WhenEveryNumberIsTaken_TheAllocatorGivesUpAfterTheBound_WithConsecutiveNumbers_AndRefusesAsUnavailable()
    {
        // The sequence read never sees the rows that hold the numbers (as with a row the scope filter hides) and every write is
        // refused by the key: the floor, not the read, is what moves the allocator past a number it lost.
        var reads = new IpNumberReads(_store.RecordAsync, (query, _) =>
            Task.FromResult(query.ColumnSet.Columns.Contains(IpReferenceNumberAllocator.NormColumn)
                ? new EntityCollection([new Entity(Family, Guid.NewGuid())])
                : new EntityCollection()));
        var planned = await IpReferenceNumberAllocator.PlanAsync(FamilyRow(client: null), reads, In2027, CancellationToken.None);
        var tried = new List<string>();

        var refusal = await IpReferenceNumberAllocator.WriteAsync(
            planned.Plan!, reads,
            (number, _, _) =>
            {
                tried.Add(number);
                return Task.FromException(IpNumberStore.DuplicateKey());
            },
            IpNumberStore.IsDuplicateKey, NullLogger.Instance, CancellationToken.None);

        refusal!.Code.Should().Be(RecordCreationRefusal.NumberUnavailableCode);
        refusal.Kind.Should().Be(RecordCreationRefusalKind.Conflict);
        tried.Should().Equal(Enumerable.Range(1, IpReferenceNumberAllocator.MaxAttempts).Select(n => $"P2027-{n:D4}"));
    }

    // =====================================================================================
    // The storage contract task 027 builds on
    // =====================================================================================

    [Fact]
    public async Task TheSetting_IsTheValueRowsJson_ElseTheDefinitionsDefault_ElseTheCodeDefault()
    {
        (await IpNumberSettings.ReadAsync(_store.Reads, CancellationToken.None)).Pattern!.Text.Should().Be(IpNumberPattern.DefaultText, "no definition: the code default");

        var definition = Guid.NewGuid();
        _store.AddRow(IpNumberSettings.DefinitionTable, definition,
            (IpNumberSettings.SchemaNameColumn, IpNumberSettings.DefinitionSchemaName),
            (IpNumberSettings.DefaultValueColumn, """{"pattern":"F{yy}-{seq:3}"}"""));
        var fromDefault = await IpNumberSettings.ReadAsync(_store.Reads, CancellationToken.None);
        fromDefault.Pattern!.Text.Should().Be("F{yy}-{seq:3}", "the definition's default value, firm scope");
        fromDefault.Pattern.Scope.Should().Be(IpNumberScope.Firm);

        _store.AddRow(IpNumberSettings.ValueTable, Guid.NewGuid(),
            (IpNumberSettings.DefinitionIdColumn, new EntityReference(IpNumberSettings.DefinitionTable, definition)),
            (IpNumberSettings.ValueColumn, """{"pattern":"{client}-{seq:2}","scope":"Client"}"""));
        var fromValue = await IpNumberSettings.ReadAsync(_store.Reads, CancellationToken.None);
        fromValue.Pattern!.Text.Should().Be("{client}-{seq:2}");
        fromValue.Pattern.Scope.Should().Be(IpNumberScope.Client);
    }

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("[1]", "not a JSON object")]
    [InlineData("""{"pattern":"{seq:2}","scope":"galaxy"}""", "firm, client or type")]
    [InlineData("""{"scope":"firm"}""", "empty")]
    public void TheSetting_ThatDoesNotParse_IsAnErrorWithItsReason_NotADefault(string json, string reason)
    {
        var result = IpNumberSettings.Parse(json);

        result.Pattern.Should().BeNull();
        result.Error.Should().Contain(reason);
    }

    [Fact]
    public void TheSettingJson_RoundTripsThePatternAndScope()
    {
        var pattern = Parsed("{client}-{type}{yyyy}-{seq:4}", "client");

        var back = IpNumberSettings.Parse(IpNumberSettings.ToJson(pattern)).Pattern!;

        back.Text.Should().Be(pattern.Text);
        back.Scope.Should().Be(IpNumberScope.Client);
    }

    [Fact]
    public void AppendAlias_KeepsEveryEarlierNumberOnce_AndRefusesWhatWouldNotFit()
    {
        IpReferenceNumberAllocator.AppendAlias(null, "ACME-P2027-0012").Should().Be("ACME-P2027-0012");
        IpReferenceNumberAllocator.AppendAlias("A-1", "b-2").Should().Be("A-1; b-2");
        IpReferenceNumberAllocator.AppendAlias("A-1; b-2", "B-2").Should().Be("A-1; b-2", "no number twice, any case");
        IpReferenceNumberAllocator.AppendAlias(new string('x', IpReferenceNumberAllocator.MaxAliasLength), "A-1").Should().BeNull();
    }
}
