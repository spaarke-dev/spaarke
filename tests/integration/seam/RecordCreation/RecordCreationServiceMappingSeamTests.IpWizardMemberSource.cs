using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 - the family wizard's member create (<see cref="IpWizardMemberWriter"/>, through the real create) and its basis right as
/// the mapping source.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static readonly Guid BasisRight = Guid.Parse("a0140000-0000-4000-8000-0000000000f3");
    private static readonly Guid MemberOffice = Guid.Parse("a0140000-0000-4000-8000-0000000000f4");
    private static readonly Guid MemberFilingType = Guid.Parse("a0140000-0000-4000-8000-0000000000f5");

    private sealed class RecordingMemberWriter(RecordCreationService creation, IDataverseUserClient user, CallerRecordAccessProbe probe)
        : IpWizardMemberWriter(creation, user, probe, null!, NullLogger<IpWizardMemberWriter>.Instance)
    {
        public RecordCreationOutcome? Outcome { get; private set; }

        internal override async Task<RecordCreationOutcome> CreateThroughPipelineAsync(
            RecordCreationRequest request, IpWizardCommitCaller caller, CancellationToken ct) =>
            Outcome = await base.CreateThroughPipelineAsync(request, caller, ct);
    }

    /// <summary>A member created from <see cref="BasisRight"/>, which the caller may read and which holds <paramref name="basis"/>.</summary>
    private async Task<(RecordCreationOutcome Outcome, CreatedRight Right)> CreateAMember(Dictionary<string, object?> basis)
    {
        var (_, right) = ARightUnderItsFamily([], []);
        _scripted.Held.UnionWith(["prvAppendTosprk_ipstage_ref", "prvAppendTosprk_countryregion_ref", "prvAppendTosprk_ipfilingtype_ref"]);
        _scripted.RowValues[MappedStage] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "PLANNED",
            ["sprk_iptype"] = 659490000L,
            ["sprk_lifecycle"] = 659490000L,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
        TheRow("sprk_countryregion_ref", MemberOffice, new() { ["sprk_st3code"] = "TT", ["sprk_officekind"] = 100000000, ["sprk_treatypct"] = true });
        TheRow(IpIdentity.FilingTypeTable, MemberFilingType, new()
        {
            ["sprk_code"] = "TEST-PAT-APP",
            ["sprk_iptype"] = 659490000,
            ["sprk_officecodes"] = null,
            ["sprk_treatygroup"] = 659490005,
            ["sprk_parentrule"] = 659490000,
            ["sprk_parentsameoffice"] = false,
            [IpIdentity.FilingTypeDiscriminatorColumn] = "UP",
        });
        var row = new Entity(RightTable, BasisRight) { ["sprk_issecure"] = false };
        foreach (var (column, value) in basis)
            row[column] = value;
        _sources[(RightTable, BasisRight)] = row;
        _readable.Add(BasisRight);
        Profile(RightTable, RightTable, Rule("sprk_title", "sprk_title", Text), Rule("sprk_goods", "sprk_goodsnotes", Memo));
        PurposeProfile("paris-filing"); // the read of a purpose's profiles
        _purposeProfiles[(RightTable, RightTable)] = [_profiles[(RightTable, RightTable)]!];

        var request = new IpFamilyWizardRequest(BasisRight, "paris-filing", []);
        var run = new IpWizardBoundRun(
            Guid.NewGuid(), RightsFamily, BasisRight, "paris-filing",
            IpWizardRunInputs.InputsHash.Canonical.Of(RightsFamily, BasisRight, "paris-filing", request, []).Hash, CallerOid, rowExists: true);
        var member = new IpWizardMemberSpec(
            "TT:APP:1", MemberOffice, 659490000, MemberFilingType, ParentRightId: null, MappedStage, "paris-filing", MatterId: null,
            ApprovedByUserId: null, ApprovedOn: null, TargetFilingDate: null, new Dictionary<string, string>(StringComparer.Ordinal), "Widget TT");
        var writer = new RecordingMemberWriter(Service(), _user, _probe);

        var result = await writer.CreateAsync(run, member, new IpWizardCommitCaller(CallerToken, CallerOid), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, "{0}", result.RefusalCode ?? writer.Outcome?.Refusal?.Detail);
        return (writer.Outcome!, right);

        // A reference row, as the caller and the application read it.
        void TheRow(string table, Guid id, Dictionary<string, object?> values)
        {
            _scripted.RowValues[id] = values;
            var read = new Entity(table, id);
            foreach (var (column, value) in values)
                read[column] = value is int choice ? new OptionSetValue(choice) : value;
            _sources[(table, id)] = read;
        }
    }

    [Fact]
    public async Task WizardMember_ItsBasisRightIsNoMappingSource_AndIsNeverAskedAboutOrRead()
    {
        var (outcome, right) = await CreateAMember(new() { ["sprk_title"] = "The basis right's" });

        right.Values.Should().BeEmpty();
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(RecordCreationWarning.MappingSourceUnavailableCode);
        _probe.Asked.Should().NotContain(a => a.Id == BasisRight);
        _sourceReads.Should().NotContain(r => r.Id == BasisRight);
    }
}
