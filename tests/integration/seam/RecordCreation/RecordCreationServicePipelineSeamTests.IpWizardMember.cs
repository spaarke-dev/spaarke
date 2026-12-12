using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 037b (uac-r2 b2b pass 1, F4 (b) and F3 (1)): the family wizard's member create through the REAL
/// <see cref="RecordCreationService"/>, with the REAL IP table rules, driven by the REAL <see cref="IpWizardMemberWriter"/>. A PARTIAL of
/// the pipeline seam fixture: the same service, doubles and journal.
/// </summary>
/// <remarks>
/// <para><b>F4 (b): the run key is the member writer's alone.</b> <c>sprk_filingbatchid</c> and <c>sprk_wizardmemberkey</c> on
/// <c>sprk_ipright</c> are writer-only and mapping-protected (<c>RecordTableRules.Ip.cs</c>). The one channel past the refusal is the
/// typed <see cref="RecordCreationRequest.IpWizardRunKey"/>, set only by <see cref="IpWizardMemberWriter.CreateAsync"/> (ArchTest
/// <c>IpWizardRunKeyChannelGuardTests</c>), and it lifts the refusal only for a caller's right whose body holds exactly that run key.</para>
/// </remarks>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly Guid IpStagePlanned = Guid.Parse("a037b000-0000-4000-8000-0000000000a1");
    private static readonly Guid WizardRun = Guid.Parse("a037b000-0000-4000-8000-0000000000b1");
    private static readonly Guid WizardBasisRight = Guid.Parse("a037b000-0000-4000-8000-0000000000b2");
    private const string WizardMemberKey = "TT:TEST-PAT-APP:1";

    /// <summary>The IP world plus the Planned stage the wizard creates every member at.</summary>
    private void WizardMemberWorld()
    {
        IpWorld();
        _scripted.RowValues[IpStagePlanned] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "PLANNED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490000,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
    }

    /// <summary>The bound run the member is created under: the run id comes only from it (uac-r2 b2b pass 2, F4).</summary>
    private static IpWizardBoundRun WizardBound() => new(
        WizardRun, IpExistingFamily, WizardBasisRight, "paris-filing",
        IpWizardRunInputs.InputsHash.Canonical.Of(IpExistingFamily, WizardBasisRight, "paris-filing", new IpFamilyWizardRequest(WizardBasisRight, "paris-filing", []), []).Hash,
        CallerOid, rowExists: true);

    private static IpWizardMemberSpec WizardMember(Guid? matter = null) => new(
        WizardMemberKey, IpOffice, Patent, IpFilingType, ParentRightId: null,
        IpStagePlanned, "paris-filing", matter, ApprovedByUserId: null, ApprovedOn: null, TargetFilingDate: null,
        new Dictionary<string, string>(StringComparer.Ordinal), "TEST-PAT-APP TT");

    private static IpWizardCommitCaller WizardCaller() => new("seam-bearer", CallerOid);

    /// <summary>The REAL member writer over the REAL service; records each request it hands the pipeline (the base call still runs).</summary>
    private SeamMemberWriter MemberWriter() => new(
        Service(), _user,
        new CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance));

    private sealed class SeamMemberWriter(RecordCreationService creation, Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient user, CallerRecordAccessProbe probe)
        : IpWizardMemberWriter(creation, user, probe, null!, NullLogger<IpWizardMemberWriter>.Instance)
    {
        public List<RecordCreationRequest> Requests { get; } = [];

        public List<RecordCreationOutcome> Outcomes { get; } = [];

        internal override async Task<RecordCreationOutcome> CreateThroughPipelineAsync(
            RecordCreationRequest request, IpWizardCommitCaller caller, CancellationToken ct)
        {
            Requests.Add(request);
            var outcome = await base.CreateThroughPipelineAsync(request, caller, ct);
            Outcomes.Add(outcome);
            return outcome;
        }
    }

    /// <summary>A generic caller's right create (no route) carrying <paramref name="extra"/>.</summary>
    private static RecordCreationRequest RightNaming(IReadOnlyDictionary<string, object?> extra)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_OfficeId_bind"] = $"/sprk_countryregion_refs({IpOffice:D})",
            ["sprk_FilingTypeId_bind"] = $"/sprk_ipfilingtype_refs({IpFilingType:D})",
            ["sprk_FamilyId_bind"] = $"/sprk_ipfamilies({IpExistingFamily:D})",
            ["sprk_StageId_bind"] = $"/sprk_ipstage_refs({IpStagePlanned:D})",
        };
        foreach (var (key, value) in extra)
            body[key] = value;
        return WebApiRequest(IpFamilyInvariant.RightTable, body);
    }

    // =====================================================================================
    // F4 (b): the run-key columns are writer-only and mapping-protected
    // =====================================================================================

    [Fact(DisplayName = "037b F4 (b): the run-key columns are writer-only and mapping-protected on the right, in any case, and only there")]
    public void TheRunKeyColumns_AreWriterOnly_AndMappingProtected_OnTheRightOnly()
    {
        var right = RecordTableRules.Get(IpFamilyInvariant.RightTable);
        foreach (var column in new[] { "sprk_filingbatchid", "sprk_wizardmemberkey" })
        {
            right.WriterOnlyColumns.Should().Contain(column);
            right.MappingProtectedColumns.Should().Contain(column);
            RecordTableRules.RefuseWriterOnlyColumns(IpFamilyInvariant.RightTable, [column]).Should().NotBeNull(
                "every generic update asks this refusal (must fire)");
            RecordTableRules.RefuseWriterOnlyColumns(IpFamilyInvariant.RightTable, [column.ToUpperInvariant()]).Should().NotBeNull();
            RecordCreationService.ProtectedFromMapping(IpFamilyInvariant.RightTable, right, null).Should().Contain(column,
                "a mapping rule aimed at it is skipped (must fire)");
            RecordTableRules.RefuseWriterOnlyColumns(IpFamilyInvariant.FamilyTable, [column]).Should().BeNull("only the right carries the run key");
        }

        RecordTableRules.RefuseWriterOnlyColumns(IpFamilyInvariant.RightTable, ["sprk_name", "sprk_targetfilingdate"]).Should().BeNull(
            "the member's other columns stay writable (must not fire)");
    }

    [Theory(DisplayName = "037b F4 (b): a generic caller's right create naming a run-key column is refused (the writer-only code), nothing created")]
    [InlineData("sprk_filingbatchid", "a037b000-0000-4000-8000-0000000000b1")]
    [InlineData("sprk_wizardmemberkey", WizardMemberKey)]
    [InlineData("SPRK_WIZARDMEMBERKEY", WizardMemberKey)]
    public async Task CreateAsync_AGenericRightNamingARunKeyColumn_IsRefused(string column, string value)
    {
        WizardMemberWorld();

        var outcome = await Service().CreateAsync(RightNaming(new Dictionary<string, object?> { [column] = value }), AsCaller(), CancellationToken.None);

        outcome.Refusal.Should().NotBeNull("the run key is the member writer's alone (must fire)");
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        _createAttempts.Should().BeEmpty();
    }

    [Fact(DisplayName = "037b F4 (b): a run-key route whose run key is not the body's lifts nothing (refused, nothing created)")]
    public async Task CreateAsync_ARouteThatDoesNotMatchTheBody_IsRefused()
    {
        WizardMemberWorld();
        var request = RightNaming(new Dictionary<string, object?>
        {
            ["sprk_filingbatchid"] = WizardRun.ToString("D"),
            ["sprk_wizardmemberkey"] = "TT:TEST-PAT-APP:2",
        }) with
        {
            IpWizardRunKey = new IpWizardRunKeyRoute(WizardRun, WizardMemberKey),
        };

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode, "the member key differs from the route's (must fire)");
        _createAttempts.Should().BeEmpty();
    }

    [Fact(DisplayName = "037b F4 (b): a run-key route on a system create, another table or with no run is an argument error, before anything is read")]
    public async Task CreateAsync_ARouteOutsideACallersRightCreate_IsAnArgumentError()
    {
        WizardMemberWorld();
        var route = new IpWizardRunKeyRoute(WizardRun, WizardMemberKey);

        var asSystem = () => Service().CreateAsync(RightNaming(new Dictionary<string, object?>()) with { IpWizardRunKey = route },
            RecordCreationPrincipal.ForSystem(Sprk.Bff.Api.Services.Dataverse.RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);
        var onAFamily = () => Service().CreateAsync(FamilyRequest() with { IpWizardRunKey = route }, AsCaller(), CancellationToken.None);
        var noRun = () => Service().CreateAsync(RightNaming(new Dictionary<string, object?>()) with
        {
            IpWizardRunKey = new IpWizardRunKeyRoute(Guid.Empty, WizardMemberKey),
        }, AsCaller(), CancellationToken.None);

        await asSystem.Should().ThrowAsync<ArgumentException>();
        await onAFamily.Should().ThrowAsync<ArgumentException>();
        await noRun.Should().ThrowAsync<ArgumentException>();
        _createAttempts.Should().BeEmpty();
        _journal.Should().BeEmpty("nothing is read");
    }

    [Fact(DisplayName = "037b F4 (b): a post-mapping default aimed at a run-key column is an argument error (field mapping never writes it)")]
    public async Task PostMappingDefault_ARunKeyColumn_IsAnArgumentError()
    {
        WizardMemberWorld();

        var act = () => Service().CreateAsync(
            RightNaming(new Dictionary<string, object?>()) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { ["sprk_wizardmemberkey"] = "x" },
            },
            AsCaller(), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("field mapping never writes it");
        _createAttempts.Should().BeEmpty();
    }

    [Fact(DisplayName = "037b F4 (b) must-not-fire: the wizard member create still writes both run-key columns, through the typed route")]
    public async Task MemberWriter_TheWizardMemberCreate_WritesBothRunKeyColumns()
    {
        WizardMemberWorld();
        var writer = MemberWriter();

        var result = await writer.CreateAsync(WizardBound(), WizardMember(), WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, result.RefusalCode);
        writer.Requests.Should().ContainSingle().Which.IpWizardRunKey.Should().Be(new IpWizardRunKeyRoute(WizardRun, WizardMemberKey));
        var (table, _, fields) = _creates.Should().ContainSingle().Subject;
        table.Should().Be(IpFamilyInvariant.RightTable);
        Text(fields, "sprk_filingbatchid").Should().Be(WizardRun.ToString("D"));
        Text(fields, "sprk_wizardmemberkey").Should().Be(WizardMemberKey);
    }

    [Fact(DisplayName = "037b pass 2: the member's family bind and field-mapping source are the bound run's, never the spec's")]
    public async Task MemberWriter_TheFamilyAndTheBasis_AreTheBoundRuns()
    {
        WizardMemberWorld();
        var otherFamily = Guid.Parse("a037b000-0000-4000-8000-0000000000c1");
        var otherBasis = Guid.Parse("a037b000-0000-4000-8000-0000000000c2");
        var bound = new IpWizardBoundRun(
            WizardRun, otherFamily, otherBasis, "paris-filing", WizardBound().InputsHash, CallerOid, rowExists: true);
        var writer = MemberWriter();

        await writer.CreateAsync(bound, WizardMember(), WizardCaller(), FixedCorrelation, CancellationToken.None);

        var request = writer.Requests.Should().ContainSingle().Subject;
        var body = request.Payload.Should().BeOfType<RecordCreationPayload.WebApi>().Subject.Body;
        body.GetProperty("sprk_FamilyId@odata.bind").GetString().Should().Be($"/sprk_ipfamilies({otherFamily:D})");
        request.Mapping!.SourceId.Should().Be(otherBasis);
        request.Mapping.SourceTable.Should().Be(IpWizardMemberWriter.RightTable);
        IpWizardMemberWriter.BodyOf(bound, WizardMember(), new Dictionary<string, object>())
            .GetProperty("sprk_FamilyId@odata.bind").GetString().Should().Be($"/sprk_ipfamilies({otherFamily:D})");
    }

    // =====================================================================================
    // F3 (1): the member create through the REAL pipeline: as the caller, idempotent per run key, refused without AppendTo
    // =====================================================================================

    [Fact(DisplayName = "037b F3 (1): the member create runs as the caller (the caller's checks before the one app-only write) with the closed body")]
    public async Task MemberWriter_CreatesAsTheCaller_WithTheClosedBody()
    {
        WizardMemberWorld();
        var writer = MemberWriter();

        var result = await writer.CreateAsync(WizardBound(), WizardMember(OrdinaryMatter), WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, result.RefusalCode);
        result.RightId.Should().Be(_creates.Should().ContainSingle().Subject.Id);

        // The principal: the caller's own client answered WhoAmI and the caller checks, before the one app-only create.
        var journal = Journal();
        journal.Should().Contain("user:whoami").And.Contain("user:check");
        journal.IndexOf("user:whoami").Should().BeLessThan(journal.IndexOf("create"));
        journal.LastIndexOf("user:check").Should().BeLessThan(journal.IndexOf("create"), "every caller question is asked before the write");
        Steps(writer.Outcomes.Should().ContainSingle().Subject).Should().Contain((RecordCreationStep.CallerChecks, RecordCreationStepState.Ran));

        // The closed body: the writer sent only its own keys, and the matter rode as the caller's lookup (AppendTo asked, not lifted).
        var request = writer.Requests.Should().ContainSingle().Subject;
        var body = request.Payload.Should().BeOfType<RecordCreationPayload.WebApi>().Subject.Body;
        body.EnumerateObject().Select(p => p.Name).Should().BeSubsetOf(IpWizardMemberWriter.BodyKeys);
        request.RouteAuthorizedLookups.Should().BeNull("no lookup skips its AppendTo");
        request.ServerSetLookupColumns.Should().BeNull();
        Text(_creates.Single().Fields, "sprk_MatterId@odata.bind").Should().Be($"/sprk_matters({OrdinaryMatter:D})");
    }

    [Fact(DisplayName = "037b F3 (1): a second create of the same run key is AlreadyExists, through the identity catch, matched by IsRunKeyTaken; nothing more written")]
    public async Task MemberWriter_ASecondCreateOfTheSameRunKey_IsAlreadyExists()
    {
        WizardMemberWorld();
        var first = await MemberWriter().CreateAsync(WizardBound(), WizardMember(), WizardCaller(), FixedCorrelation, CancellationToken.None);
        first.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, first.RefusalCode);

        // The same member's reference number is the first member's (family, office, filing type), so the first attempt collides on the
        // number: the allocator finds it held and moves to the next. Dataverse's alternate key sprk_ipright_wizardrun then refuses the
        // retry whole; the allocator finds that number not held and the identity probe finds no right with this identity, so the pipeline
        // rethrows the duplicate (the identity catch) and the writer reads it as the run key.
        var runKeyTaken = NumberTaken();
        _createFaults.Enqueue(NumberTaken());
        _createFaults.Enqueue(runKeyTaken);
        var writer = MemberWriter();

        var second = await writer.CreateAsync(WizardBound(), WizardMember(), WizardCaller(), FixedCorrelation, CancellationToken.None);

        IpWizardMemberWriter.IsRunKeyTaken(runKeyTaken).Should().BeTrue();
        second.Should().Be(new IpWizardMemberCreateResult(IpWizardMemberCreateOutcome.AlreadyExists, null, null));
        writer.Outcomes.Should().BeEmpty("the pipeline threw the duplicate rather than answering an outcome");
        _creates.Should().ContainSingle("the second create landed nothing");
        _createAttempts.Should().HaveCount(3, "one create, then the number retry and the run key's refusal");
        _logger.Entries.Should().Contain(e => e.Message.Contains("faulted on an alternate key other than the identity", StringComparison.Ordinal),
            "the identity catch ran and confirmed the identity was not the key that refused it");
    }

    [Fact(DisplayName = "037b F3 (1): with no AppendTo on the matter the member is Refused (ip_check_failed to the commit), nothing written")]
    public async Task MemberWriter_WithNoAppendToOnTheMatter_IsRefused_IpCheckFailed()
    {
        WizardMemberWorld();
        _scripted.NoAppendTo.Add(OrdinaryMatter);

        var result = await MemberWriter().CreateAsync(WizardBound(), WizardMember(OrdinaryMatter), WizardCaller(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Refused);
        IpFamilyWizardService.MemberErrorCodeOf(result.RefusalCode).Should().Be(IpErrorCodes.CheckFailed,
            "an access refusal is never a storable code: the caller sees the generic member code");
        _createAttempts.Should().BeEmpty();
    }
}
