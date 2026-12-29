using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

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
    private async Task<(RecordCreationOutcome Outcome, CreatedRight Right)> CreateAMember(
        Dictionary<string, object?> basis, Guid? parentRight = null, bool mayRead = true, FieldMappingRuleEntity[]? rules = null)
    {
        var (_, right) = ARightUnderItsFamily([], []);
        _scripted.Held.UnionWith(["prvAppendTosprk_ipstage_ref", "prvAppendTosprk_countryregion_ref", "prvAppendTosprk_ipfilingtype_ref", "prvAppendTosprk_ipright"]);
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
            ["sprk_route"] = 659490000,
            ["sprk_parentrule"] = parentRight is null ? 659490000 : 659490001, // none, or optional
            ["sprk_parentsameoffice"] = false,
            [IpIdentity.FilingTypeDiscriminatorColumn] = "UP",
        });
        var row = new Entity(RightTable, BasisRight) { ["sprk_issecure"] = false };
        foreach (var (column, value) in basis)
            row[column] = value;
        _sources[(RightTable, BasisRight)] = row;
        if (mayRead)
            _readable.Add(BasisRight);
        if (parentRight is { } parent)
            _world.WithRecord(RightTable, parent, Directory.ChildBu, isSecure: false, owningTeam: Directory.IpOwnerTeam);
        Profile(RightTable, RightTable, rules ?? [Rule("sprk_title", "sprk_title", Text), Rule("sprk_goods", "sprk_goodsnotes", Memo)]);
        PurposeProfile("paris-filing"); // the read of a purpose's profiles
        _purposeProfiles[(RightTable, RightTable)] = [_profiles[(RightTable, RightTable)]!];

        var request = new IpFamilyWizardRequest(BasisRight, "paris-filing", []);
        var run = new IpWizardBoundRun(
            Guid.NewGuid(), RightsFamily, BasisRight, "paris-filing",
            IpWizardRunInputs.InputsHash.Canonical.Of(RightsFamily, BasisRight, "paris-filing", request, []).Hash, CallerOid, rowExists: true);
        var member = new IpWizardMemberSpec(
            "TT:APP:1", MemberOffice, 659490000, MemberFilingType, parentRight, MappedStage, "paris-filing", MatterId: null,
            ApprovedByUserId: null, ApprovedOn: null, TargetFilingDate: null, new Dictionary<string, string>(StringComparer.Ordinal), "Widget TT");
        var writer = new RecordingMemberWriter(Service(), _user, _probe);

        var result = await writer.CreateAsync(run, member, new IpWizardCommitCaller(CallerToken, CallerOid), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardMemberCreateOutcome.Created, "{0}", writer.Outcome?.Refusal?.Detail ?? result.RefusalCode);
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
    public async Task WizardMember_TakesTheMappedValuesOfItsBasisRight_ThatTheCallerCanRead()
    {
        _callerRead.Secured.Add("sprk_goods");

        var (outcome, right) = await CreateAMember(new() { ["sprk_title"] = "The basis right's", ["sprk_goods"] = "Bolts" });

        outcome.MappingWarnings.Should().BeEmpty();
        right.Values.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_title", "The basis right's"));
        right.Record.Should().BeNull("the record is of the family's values");
        _probe.Asked.Should().ContainSingle(a => a.Id == BasisRight).Which.Should().Be((CallerToken, "sprk_iprights", BasisRight));
        _callerRead.Paths.Should().Equal($"sprk_iprights({BasisRight:D})");
    }

    [Fact]
    public async Task WizardMember_WhoseBasisRightIsAlsoItsProceduralParent_TakesOnlyWhatTheCallerCanRead()
    {
        _callerRead.Secured.Add("sprk_goods");

        var (_, right) = await CreateAMember(new() { ["sprk_title"] = "The basis right's", ["sprk_goods"] = "Bolts" }, BasisRight);

        right.Values.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_title", "The basis right's"));
    }

    [Theory]
    [InlineData("sprk_stageid", false)]
    [InlineData("sprk_stageid", true)]
    [InlineData("sprk_keychangebyid", false)]
    public async Task WizardMember_AFieldSecuredColumnOfTheBasisRight_ThatTheCallerCanRead_IsNotCopied(string column, bool basisIsParent)
    {
        _scripted.SecuredColumns.Add(column);

        var (outcome, right) = await CreateAMember(
            new()
            {
                ["sprk_title"] = "The basis right's",
                [column] = new EntityReference(column == "sprk_stageid" ? "sprk_ipstage_ref" : "systemuser", Guid.NewGuid()) { Name = "Secured value" },
            },
            basisIsParent ? BasisRight : null,
            rules: [Rule("sprk_title", "sprk_title", Text), Rule(column, "sprk_goodsnotes", Memo)]);

        right.Values.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object>("sprk_title", "The basis right's"));
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappedValueDroppedCode);
        warning.Column.Should().Be("sprk_goodsnotes");
        warning.Detail.Should().Contain(RecordCreationService.SourceColumnFieldSecured).And.NotContain("Secured value");
    }

    public static TheoryData<string, FieldMappingRuleEntity> RulesThatReadAColumnNeverCopiedFromARight() => new()
    {
        { "copies the level", Rule("sprk_accesspermission", "sprk_markform", CreateTimeFieldMapping.FieldTypeOptionSet) },
        { "copies the flag, in another form", Rule(" SPRK_IsSecure ", "sprk_isdivisional", CreateTimeFieldMapping.FieldTypeBoolean) },
        { "concat", Expression("{sprk_title} {sprk_issecure}", "sprk_goodsnotes", CreateTimeFieldMapping.MappingTypeConcat) },
        { "template", Expression("{sprk_title}, {sprk_accesspermission}", "sprk_goodsnotes", CreateTimeFieldMapping.MappingTypeTemplate) },
    };

    /// <summary>The column is not field-secured in the environment, and the caller can read it. The rule beside it applies.</summary>
    [Theory]
    [MemberData(nameof(RulesThatReadAColumnNeverCopiedFromARight))]
    public async Task WizardMember_AColumnNeverCopiedFromARight_IsNotCopied_AndTheRulesTargetIsNamed(string what, FieldMappingRuleEntity rule)
    {
        var (outcome, right) = await CreateAMember(
            new()
            {
                ["sprk_title"] = "The basis right's",
                ["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Standard),
            },
            rules: [rule, Rule("sprk_title", "sprk_title", Text)]);

        right.Values.Should().ContainSingle(what).Which.Should().Be(new KeyValuePair<string, object>("sprk_title", "The basis right's"));
        outcome.MappingWarnings.Should().ContainSingle(what).Which.Should().Be(new RecordCreationWarning(
            RecordCreationWarning.MappingRuleSkippedCode, rule.TargetField, AccessModelSourceColumns.NotCopiedWarning(rule.TargetField)));
    }

    /// <summary>The same columns of a family are copied to its right as the caller reads them.</summary>
    [Fact]
    public async Task ARightUnderAFamily_TakesTheFamilysColumns_OfTheNamesNeverCopiedFromARight()
    {
        var (outcome, right) = await CreateRightUnderItsFamily(
            new() { ["sprk_accesspermission"] = new OptionSetValue(InheritedAccessPermission.Standard) },
            [
                Rule("sprk_accesspermission", "sprk_markform", CreateTimeFieldMapping.FieldTypeOptionSet),
                Rule("sprk_issecure", "sprk_isdivisional", CreateTimeFieldMapping.FieldTypeBoolean),
            ]);

        right.Values.Should().Contain("sprk_isdivisional", false).And.ContainKey("sprk_markform");
        outcome.MappingWarnings.Select(w => w.Detail).Should().BeEquivalentTo(
            AccessModelSourceColumns.ReadAsTheCallerWarning("sprk_markform"), AccessModelSourceColumns.ReadAsTheCallerWarning("sprk_isdivisional"));
    }

    [Fact]
    public async Task WizardMember_WithoutReadOnTheBasisRight_TakesNothing_AndTheRightIsNotRead()
    {
        var (outcome, right) = await CreateAMember(new() { ["sprk_title"] = "The basis right's" }, mayRead: false);

        right.Values.Should().BeEmpty();
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(RecordCreationWarning.MappingSourceUnavailableCode);
        _sourceReads.Should().NotContain(r => r.Id == BasisRight);
    }

    [Theory]
    [InlineData("secure", RecordCreationWarning.MappingSourceSecureCode)]
    [InlineData("restricted", RecordCreationWarning.MappingSourceRestrictedCode)]
    public async Task WizardMember_OfAnIsolatedOrRestrictedBasisRight_ThatIsNotItself_TakesNothing(string what, string code)
    {
        var basis = new Dictionary<string, object?> { ["sprk_title"] = "The basis right's" };
        if (what == "secure")
            basis["ownerid"] = new EntityReference("team", Directory.SecureNamedTeam);
        else
            basis[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);

        var (outcome, right) = await CreateAMember(basis);

        right.Values.Should().BeEmpty();
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(code);
    }
}
