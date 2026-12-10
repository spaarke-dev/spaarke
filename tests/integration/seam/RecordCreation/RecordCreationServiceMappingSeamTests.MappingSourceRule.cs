using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// field-mapping-server-write-path-r1 task 022 fix round 2 — the mapping-source rule, through the REAL service: values mapped
/// from a secure source are written only into a row owned by that source's secure owner. Step 3 narrows it early (a secure
/// source maps only into a create secure from creation, or one the caller files under that source); the owner check after
/// step 7, before the create, is the invariant and runs on every path. "Secure" is the 032b copy gate's predicate.
/// </summary>
/// <remarks>
/// Create surfaces covered here: the shared service as the child-records route reaches it (<c>RouteCreate</c>, the Project
/// wizard's create) and as the typed routes and Office quick-create reach it (an event filed by the caller's bind with a
/// named or inferred source). Office quick-create and the event/analysis routes call the same <c>CreateAsync</c>; their own
/// suites keep passing with their sources now stating owner and flag.
/// </remarks>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    /// <summary>A seeded answer of the owner step (the forced-mismatch case); <c>null</c> is the real resolver's.</summary>
    private Guid? _forcedOwnerTeam;

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MappingSourceRule_AChildFiledUnderASecureMatter_StillMaps_AndIsOwnedByTheSecureTeam()
    {
        MatterToEventProfile();

        var outcome = await Service().CreateAsync(EventUnder(SecureMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_description").Should().Be("From the matter", "(b): the caller files the row under the secure source");
        Owner(fields).Should().Be(Directory.SecureNamedTeam);
        outcome.MappingWarnings.Should().NotContain(w => w.Code == RecordCreationWarning.MappingSourceSecureCode);
    }

    [Fact]
    public async Task MappingSourceRule_AChildFiledUnderASecureMatter_NamingItAsTheSource_StillMaps()
    {
        MatterToEventProfile();

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter, mappingSource: ("sprk_matter", SecureMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_description").Should().Be("From the matter");
    }

    [Fact]
    public async Task MappingSourceRule_ANonSecureSource_IsUnchanged()
    {
        MatterToEventProfile();

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_description").Should().Be("From the matter");
        outcome.MappingWarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task MappingSourceRule_TheProjectWizardsCreate_FromAnOrdinaryMatter_Maps()
    {
        MatterToProjectProfile();

        var result = await RouteCreate("sprk_project", new() { ["sprk_projectname"] = "Phase 1" }, "sprk_matter", OrdinaryMatter.ToString("D"));

        StatusOf(result).Should().Be(StatusCodes.Status201Created, DetailOf(result));
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_description").Should().Be("From the matter");
    }

    // ── Must fire ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MappingSourceRule_ASecureSourceTheRowIsNotFiledUnder_IntoACreateNotSecureFromCreation_MapsNothing()
    {
        MatterToEventProfile();

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", SecureMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue("the create still proceeds; only the mapping is skipped");
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location").And.NotContainKey("sprk_AssignedTo@odata.bind");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing", "the caller's own values are created");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
        warning.Detail.Should().Be(RecordCreationService.MappingSourceSecureNotMapped).And.NotContain(SecureMatter.ToString("D"));
    }

    [Fact]
    public async Task MappingSourceRule_TheProjectWizardsCreate_FromASecureMatter_WithSecureOff_MapsNothing()
    {
        MatterToProjectProfile();

        var result = await RouteCreate("sprk_project", new() { ["sprk_projectname"] = "Phase 1" }, "sprk_matter", SecureMatter.ToString("D"));

        StatusOf(result).Should().Be(StatusCodes.Status201Created, DetailOf(result));
        _creates.Should().ContainSingle().Which.Fields.Should().NotContainKey("sprk_description");
        WarningsOf(result).Should().Contain(RecordCreationService.MappingSourceSecureNotMapped);
    }

    [Fact]
    public async Task MappingSourceRule_ASourceWhoseOwnerDoesNotComeBack_MapsNothing()
    {
        MatterToEventProfile();
        _sourcesWithNoOwner.Add(OrdinaryMatter);

        var outcome = await Service().CreateAsync(EventUnder(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle().Which.Fields.Should().NotContainKey("sprk_description");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
        warning.Detail.Should().Be(RecordCreationService.MappingSourceUndeterminedNotMapped, "an answer that cannot be told is not \"secure\"")
            .And.Contain("could not be checked").And.NotContain("because it is secure");
    }

    // ── The invariant: the owner check before the create ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task MappingSourceRule_WhenTheOwnerIsNotTheSecureSourcesOwner_EveryMappedValueIsRemoved_AndTheCallersValuesAreWritten()
    {
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;

        var outcome = await Service().CreateAsync(EventUnder(SecureMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        Owner(fields).Should().Be(Directory.ChildTeam, "the check never changes the owner");
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location").And.NotContainKey("sprk_AssignedTo@odata.bind");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
        StringOf(fields, "sprk_RegardingMatter@odata.bind").Should().Be($"/sprk_matters({SecureMatter:D})", "nor the filing");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
        warning.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped);
    }

    [Fact]
    public async Task MappingSourceRule_WhenTheSecureOwnerAnswerFaults_EveryMappedValueIsRemoved_AndTheCallersValuesAreWritten()
    {
        MatterToEventProfile();
        _shareWorld.FailingQueriesOf("businessunit").FailingQueriesOf("team");

        var outcome = await Service().CreateAsync(EventUnder(SecureMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
        warning.Detail.Should().Be(RecordCreationService.MappingSourceUndeterminedNotMapped).And.NotContain("because it is secure");
    }

    [Fact]
    public async Task MappingSourceRule_ASecureSourceThatMapsAFilingLookup_ButIsNotTheFilingParent_MapsNothing_AndFilesNothing()
    {
        // A secure project source whose profile maps the event's filing lookup: the row is not filed under the project, so
        // step 3 maps nothing, the lookup included; the row is created filed by the caller's values only.
        ProjectToEventProfile();
        _sources[("sprk_project", SourceProject)][Sprk.Bff.Api.Services.Access.AccessFollowsParent.SecureFlagColumn] = true;

        var outcome = await Service().CreateAsync(
            Event(new { sprk_eventname = "Hearing" }, mappingSource: ("sprk_project", SourceProject)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_RegardingMatter@odata.bind").And.NotContainKey("sprk_description");
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
    }

    // ── Fix round 3: the strip's own branches, on a work assignment filed under the secure matter (b) ─────────────────

    private const string WaAssignedToInternalBind = "sprk_AssignedToInternal@odata.bind";

    /// <summary>The secure matter → work assignment profile: a Copy rule for Assigned To Internal (the copied default's
    /// source) and a Default rule for the description; the owner forced to an ordinary team (the mismatch).</summary>
    private void SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam(params FieldMappingRuleEntity[] extra)
    {
        _user.Columns["sprk_workassignment"] = new()
        {
            ["sprk_name"] = ("String", true),
            ["sprk_description"] = ("Memo", true),
            ["sprk_notes"] = ("Memo", true),
            ["sprk_assignedto"] = ("Lookup", true),
            ["sprk_assignedtointernal"] = ("Lookup", true),
            ["sprk_regardingmatter"] = ("Lookup", true),
            ["sprk_regardingproject"] = ("Lookup", true),
        };
        Profile("sprk_matter", "sprk_workassignment",
            [
                Rule("sprk_assignedtointernal", "sprk_assignedtointernal", Lookup),
                Rule(null, "sprk_description", Memo, Default, "Set by the profile"),
                .. extra,
            ]);
        _forcedOwnerTeam = Directory.ChildTeam;
    }

    private RecordCreationRequest WorkAssignmentMappedUnderSecureMatter(IReadOnlyDictionary<string, object?>? postMappingDefaults = null) =>
        Request("sprk_workassignment", new Dictionary<string, object?>
        {
            ["sprk_name"] = "Review the lease",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({SecureMatter:D})",
        }) with
        {
            PostMappingDefaults = postMappingDefaults,
        };

    [Fact]
    public async Task MappingSourceRule_Strip_RemovesTheDefaultCopiedFromAMappedValue()
    {
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam();

        var outcome = await Service().CreateAsync(WorkAssignmentMappedUnderSecureMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey(WaAssignedToInternalBind, "a mapped value is removed")
            .And.NotContainKey("sprk_AssignedTo@odata.bind", "a default copied from a mapped value is a value from the source")
            .And.NotContainKey("sprk_description", "a Default rule's value is the profile's: removed with the rest");
        StringOf(fields, "sprk_name").Should().Be("Review the lease");
        StringOf(fields, "sprk_RegardingMatter@odata.bind").Should().Be($"/sprk_matters({SecureMatter:D})");
        Owner(fields).Should().Be(Directory.ChildTeam);
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
        warning.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped).And.Contain("because it is secure");
    }

    [Fact]
    public async Task MappingSourceRule_Strip_KeepsAPlainAdapterDefault_RebuiltOverTheCallersValues()
    {
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam();

        var outcome = await Service().CreateAsync(
            WorkAssignmentMappedUnderSecureMatter(new Dictionary<string, object?> { ["sprk_notes"] = "The adapter's own default" }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_notes").Should().Be("The adapter's own default", "a plain adapter default is not from the source");
        fields.Should().NotContainKey(WaAssignedToInternalBind).And.NotContainKey("sprk_AssignedTo@odata.bind")
            .And.NotContainKey("sprk_description");
        StringOf(fields, "sprk_name").Should().Be("Review the lease");
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(RecordCreationWarning.MappingSourceSecureCode);
    }

    [Fact]
    public async Task MappingSourceRule_Strip_RemovesTheCopiedDefault_WhenStepFiveDroppedItsMappedSource()
    {
        // The mapped Assigned To Internal is field-secured for the caller: step 5 drops it and keeps the copy it filled.
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam();
        _scripted.SecuredColumns.Add("sprk_assignedtointernal");

        var outcome = await Service().CreateAsync(WorkAssignmentMappedUnderSecureMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey(WaAssignedToInternalBind)
            .And.NotContainKey("sprk_AssignedTo@odata.bind", "the copy's source was mapped at step 3, whatever step 5 kept");
        outcome.MappingWarnings.Should().Contain(w => w.Code == RecordCreationWarning.MappingSourceSecureCode);
    }

    [Fact]
    public async Task MappingSourceRule_Strip_AMappedValueThatFilesTheRow_IsRefusedWithItsOwnCode_NotARetry()
    {
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam(Rule("sprk_primaryproject", "sprk_regardingproject", Lookup));
        _readable.Add(OtherProject);
        _stamps.Row("sprk_project", OtherProject);

        var outcome = await Service().CreateAsync(WorkAssignmentMappedUnderSecureMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.MappingSourceSecureFilingCode);
        outcome.Refusal.Kind.Should().Be(RecordCreationRefusalKind.Invalid);
        var problem = Problem(outcome, "sprk_workassignment");
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Extensions["reasonCode"].Should().Be(RecordCreationRefusal.MappingSourceSecureFilingCode);
        problem.Detail.Should().Contain("copied from a secure record").And.Contain("Create it as secure")
            .And.NotContainEquivalentOf("try again");
        _creates.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task MappingSourceRule_Strip_AMappedValueThatFilesTheRow_WhenTheAnswerCannotBeTold_IsACheckThatFailed()
    {
        // The same create, but whether the source is secure cannot be told for the decided owner (the Secure Record owner
        // team cannot be read): not the secure source's 400, a check that failed (503), which may be retried.
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam(Rule("sprk_primaryproject", "sprk_regardingproject", Lookup));
        _readable.Add(OtherProject);
        _stamps.Row("sprk_project", OtherProject);
        _shareWorld.FailingQueriesOf("businessunit").FailingQueriesOf("team");

        var outcome = await Service().CreateAsync(WorkAssignmentMappedUnderSecureMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.CheckFailedCode);
        outcome.Refusal.Kind.Should().Be(RecordCreationRefusalKind.Unavailable);
        var problem = Problem(outcome, "sprk_workassignment");
        problem.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        problem.Detail.Should().ContainEquivalentOf("try again").And.NotContain("secure record");
        _creates.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task MappingSourceRule_Strip_AsksThePreWriteRulesAgain_OnTheStrippedRow()
    {
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam();
        var asked = new List<PreWriteRow>();
        var rule = RecordTableRules.Get("sprk_workassignment") with
        {
            PreWriteRules =
            [
                new PreWriteRule(new NamedRule("SeamTestRule", "A fixture rule that needs the Assigned To Internal."),
                    (row, _) =>
                    {
                        asked.Add(row);
                        return Task.FromResult(PreWriteResult.Of(row.Item.Lookups.Any(l => l.Column == "sprk_assignedtointernal")
                            ? null
                            : PreWriteRefusal.Refused("seam.needs_assignee", "The work assignment needs an assignee.")));
                    }),
            ],
        };
        _tableRules = t => t == "sprk_workassignment" ? rule : RecordTableRules.Find(t);

        var outcome = await Service().CreateAsync(WorkAssignmentMappedUnderSecureMatter(), AsCaller(), CancellationToken.None);

        asked.Should().HaveCount(2, "step 5½ on the mapped row, then again on the row as it will be written");
        asked[1].Item.Lookups.Should().NotContain(l => l.Column == "sprk_assignedtointernal");
        outcome.Refusal!.Code.Should().Be("seam.needs_assignee", "the re-run's refusal stands");
        _creates.Should().BeEmpty();
    }

    // ── DI-024 (#2648; fix round 6, K4): an adapter default whose column a mapped value filled, after the strip removes that value ─

    [Fact]
    public async Task MappingSourceRule_Strip_AnAdapterDefaultAMappedValueShadowed_IsFilledAgain_OverTheStrippedColumn()
    {
        // The profile maps the matter's description into the work assignment's notes; the adapter also defaults the notes.
        // Step 3½ fills a default only where the row leaves its column unset, so the mapped value shadows the default. The
        // strip then removes the mapped value, and the defaults fill runs again over the stripped column: the default is written.
        SecureMatterToWorkAssignment_OwnedByAnOrdinaryTeam(Rule("sprk_matterdescription", "sprk_notes", Memo));

        var outcome = await Service().CreateAsync(
            WorkAssignmentMappedUnderSecureMatter(new Dictionary<string, object?> { ["sprk_notes"] = "The adapter's own default" }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_notes").Should().Be("The adapter's own default",
            "the mapped value is removed, and the default it shadowed at step 3½ is filled again after the strip");
        fields.Should().NotContainKey(WaAssignedToInternalBind).And.NotContainKey("sprk_AssignedTo@odata.bind")
            .And.NotContainKey("sprk_description", "the values from the source stay removed");
        outcome.MappingWarnings.Should().ContainSingle().Which.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped);
    }

    [Fact]
    public async Task MappingSourceRule_Strip_TheMakersContactDefaultAMappedAssigneeShadowed_IsFilledAgain_AfterTheCallersChecks()
    {
        // The Office To Do's shape: the matter maps an assignee, the adapter defaults the maker's own contact. The strip removes
        // the mapped assignee; the default is filled again, and asked AppendTo as the caller like any adapter default.
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter) with { PostMappingDefaults = MakersContactDefault() }, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_AssignedTo@odata.bind").Should().Be($"/contacts({CallersContact:D})",
            "the maker's contact the mapped assignee displaced is filled again after the strip");
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
        Owner(fields).Should().Be(Directory.ChildTeam, "the re-fill never changes the owner");
        outcome.MappingWarnings.Should().ContainSingle().Which.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped);
        _user.Paths.Should().Contain(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                                          && p.Contains(CallersContact.ToString("D"), StringComparison.Ordinal),
            "the re-filled default keeps the caller's AppendTo");
    }

    [Fact]
    public async Task MappingSourceRule_Strip_AReFilledDefaultTheCallerMayNotAppendTo_IsDroppedWithADefaultWarning_NotWritten()
    {
        // Negative control: the re-filled default keeps the caller's checks. AppendTo it fails: dropped with a warning naming it
        // as a default, never written, and never a refusal.
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;
        _scripted.NoAppendToIn.Add(("contacts", CallersContact));

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter) with { PostMappingDefaults = MakersContactDefault() }, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_AssignedTo@odata.bind", "a re-filled default is never written past a check it failed");
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
        outcome.MappingWarnings.Should().Contain(w => w.Detail == RecordCreationService.MappingSourceSecureStripped);
        var dropped = outcome.MappingWarnings.Should().ContainSingle(w => w.Code == RecordCreationWarning.DefaultValueDroppedCode).Subject;
        dropped.Column.Should().Be("sprk_assignedto");
        dropped.Detail.Should().StartWith("The default value for 'sprk_assignedto' was not written: ")
            .And.NotContain(CallersContact.ToString("D"), "ADR-019: nothing of the value");
        outcome.MappingWarnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task MappingSourceRule_Strip_ACallerSuppliedValue_IsNeverReplacedByTheReFill()
    {
        // The caller names the assignee; the profile maps the description and location (stripped), and the adapter defaults
        // both the assignee and the description. The caller's assignee stands; only the stripped description is filled again.
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter, assignedTo: NamedContact) with
            {
                PostMappingDefaults = new Dictionary<string, object?>
                {
                    ["sprk_assignedto"] = new Microsoft.Xrm.Sdk.EntityReference("contact", CallersContact),
                    ["sprk_description"] = "The adapter's own description",
                },
            },
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_AssignedTo@odata.bind").Should().Be($"/contacts({NamedContact:D})",
            "the caller's own value is never overwritten, by the defaults fill or its re-run");
        StringOf(fields, "sprk_description").Should().Be("The adapter's own description");
        fields.Should().NotContainKey("sprk_location");
        outcome.MappingWarnings.Should().ContainSingle().Which.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped);
    }

    private const string EventPrivilegesPath = "EntityDefinitions(LogicalName='sprk_event')?$select=LogicalName,Privileges";

    [Theory]
    [InlineData(true, "it could not be checked")]
    [InlineData(false, "it could not be checked")]
    public async Task MappingSourceRule_Strip_WhenTheReFilledDefaultsCheckFaultsOrIsRefused_EveryReFilledDefaultIsDropped_NamedOnce(
        bool faults, string why)
    {
        // Step 5 reads the event's privilege names once (its memo); the re-fill's checks read them again. From that second read
        // on the read faults (thrown) or fails (503), so the re-fill's check as a whole faults or refuses: every re-filled
        // default is dropped, each named once, and the stripped row is created.
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;
        var privilegeReads = 0;
        if (faults)
            _user.ThrowOn = path => path == EventPrivilegesPath && ++privilegeReads > 1 ? new TimeoutException("scripted fault") : null;
        else
        {
            _user.FailOn = path => path == EventPrivilegesPath && ++privilegeReads > 1 ? Busy : null;
        }

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter) with
            {
                PostMappingDefaults = new Dictionary<string, object?>
                {
                    ["sprk_assignedto"] = new Microsoft.Xrm.Sdk.EntityReference("contact", CallersContact),
                    ["sprk_description"] = "The adapter's own description",
                },
            },
            AsCaller(), CancellationToken.None);

        privilegeReads.Should().BeGreaterThan(1, "the re-fill's checks were asked");
        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_AssignedTo@odata.bind").And.NotContainKey("sprk_description")
            .And.NotContainKey("sprk_location");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
        outcome.MappingWarnings.Should().Contain(w => w.Detail == RecordCreationService.MappingSourceSecureStripped);
        var dropped = outcome.MappingWarnings.Where(w => w.Code == RecordCreationWarning.DefaultValueDroppedCode).ToArray();
        dropped.Select(w => w.Column).Should().BeEquivalentTo(["sprk_assignedto", "sprk_description"], "one warning per re-filled default");
        dropped.Should().OnlyContain(w => w.Detail.EndsWith(why + ".", StringComparison.Ordinal));
        outcome.MappingWarnings.Should().HaveCount(3);
    }

    [Fact]
    public async Task MappingSourceRule_Strip_ADisplacedDefaultThatWouldFileTheRow_IsNotFilledAgain_AndIsNamed()
    {
        // The mapped assignee (a contact) does not file the row; the adapter's default for the same column names a matter, which
        // would. The owner and filing were decided without it, so it is not filled again: dropped, named as a default.
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;

        var outcome = await Service().CreateAsync(
            EventUnder(SecureMatter) with
            {
                PostMappingDefaults = new Dictionary<string, object?>
                {
                    ["sprk_assignedto"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", OrdinaryMatter),
                },
            },
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_AssignedTo@odata.bind");
        StringOf(fields, "sprk_RegardingMatter@odata.bind").Should().Be($"/sprk_matters({SecureMatter:D})", "the filing is unchanged");
        Owner(fields).Should().Be(Directory.ChildTeam);
        var dropped = outcome.MappingWarnings.Should().ContainSingle(w => w.Code == RecordCreationWarning.DefaultValueDroppedCode).Subject;
        dropped.Column.Should().Be("sprk_assignedto");
        dropped.Detail.Should().Be("The default value for 'sprk_assignedto' was not written: it would file the record after its owner was decided.")
            .And.NotContain(OrdinaryMatter.ToString("D"));
        outcome.MappingWarnings.Should().HaveCount(2);
    }

    // ── Fix round 6: no Secure Record setup is not "cannot be told" ──────────────────────────────────────────────────

    /// <summary>The ordinary matter as a source owned by an ordinary team (every row is team-owned), unflagged.</summary>
    private void OrdinaryMatterOwnedByATeam()
    {
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_matter", OrdinaryMatter);
        foreach (var (column, value) in _sources[("sprk_matter", OrdinaryMatter)].Attributes)
            row[column] = value;
        row["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("team", Directory.ChildTeam);
        _sources[("sprk_matter", OrdinaryMatter)] = row;
    }

    [Fact]
    public async Task MappingSourceRule_NoSecureRecordSetUp_AnUnflaggedTeamOwnedSource_Maps()
    {
        MatterToEventProfile();
        OrdinaryMatterOwnedByATeam();
        _shareWorld.Remove("businessunit", SecureChildShareWorld.SecureBu);

        var outcome = await Service().CreateAsync(EventUnder(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_description").Should().Be("From the matter");
        outcome.MappingWarnings.Should().NotContain(w => w.Code == RecordCreationWarning.MappingSourceSecureCode);
    }

    [Fact]
    public async Task MappingSourceRule_NoSecureRecordSetUp_AFlaggedSource_IsStillStripped_ForARowNotIsolatedWithIt()
    {
        MatterToEventProfile();
        _forcedOwnerTeam = Directory.ChildTeam;
        _shareWorld.Remove("businessunit", SecureChildShareWorld.SecureBu);

        var outcome = await Service().CreateAsync(EventUnder(SecureMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_location");
        outcome.MappingWarnings.Should().ContainSingle().Which.Detail.Should().Be(RecordCreationService.MappingSourceSecureStripped,
            "a flagged source is secure whether or not the environment has a Secure Record owner team");
    }

    [Theory]
    [InlineData("set up, the team not found")]
    [InlineData("set up, the team lookup faults")]
    public async Task MappingSourceRule_SecureRecordSetUp_ButTheTeamCannotBeTold_MapsNothing_AsUndetermined(string state)
    {
        MatterToEventProfile();
        OrdinaryMatterOwnedByATeam();
        if (state == "set up, the team not found")
            _shareWorld.Remove("team", SecureChildShareWorld.SecureTeam);
        else
            _shareWorld.FailingQueriesOf("team");

        var outcome = await Service().CreateAsync(EventUnder(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle().Which.Fields.Should().NotContainKey("sprk_description");
        outcome.MappingWarnings.Should().ContainSingle().Which.Detail.Should().Be(RecordCreationService.MappingSourceUndeterminedNotMapped);
    }

    /// <summary>The owner step answers <paramref name="team"/> for every create (the mismatch the invariant must catch).</summary>
    private sealed class ForcedOwnerResolver(IRecordOwnershipResolver inner, Guid team) : IRecordOwnershipResolver
    {
        public Task<Guid?> ResolveOwningTeamAsync(RecordOwnershipContext context, CancellationToken ct) =>
            Task.FromResult<Guid?>(team);

        public Task<RecordOwnerResolution> ResolveOwnerAsync(RecordOwnershipContext context, CancellationToken ct) =>
            Task.FromResult(RecordOwnerResolution.Owned(team));

        public Task<RecordOwnerResolution> ReparentAsync(
            RecordReparent request, Func<CancellationToken, Task> applyChange, CancellationToken ct) =>
            inner.ReparentAsync(request, applyChange, ct);
    }
}
