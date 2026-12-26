using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1 task 034 (FR-20, rules engine D-DK-23; agreed 2026-12-08) — the purpose key through the REAL
/// <see cref="RecordCreationService"/>: a create that names a purpose reads the pair's purpose and blank profiles and applies the
/// purpose's profile only, or the blank one when the purpose has none; a create that names none reads the pair's blank profile as
/// before; an unknown purpose is the typed 400 refusal before anything is read or written, for the in-process caller (the rules
/// engine's <c>CreateFamilyMembers</c>) as for the route, and a purpose on a route create that copies nothing is the same 400.
/// </summary>
/// <remarks>The matter → event pair stands in for right → right: the selection is table-agnostic (its pure rule, with the
/// (sprk_ipright, sprk_ipright) profiles, is <c>FieldMappingPurposeKeyTests</c>), and this harness scripts event metadata.</remarks>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    /// <summary>The purpose read's answer per (source, target): the pair's profiles of any purpose (the read filters to the
    /// named purpose and blank; the double does too).</summary>
    private readonly Dictionary<(string Source, string Target), List<FieldMappingProfileEntity>> _purposeProfiles = new();

    private void PurposeProfile(string? purpose, params FieldMappingRuleEntity[] rules)
    {
        if (!_purposeProfiles.TryGetValue(("sprk_matter", "sprk_event"), out var list))
            _purposeProfiles[("sprk_matter", "sprk_event")] = list = [];
        list.Add(new FieldMappingProfileEntity
        {
            Name = $"matter to event ({purpose ?? "blank"})",
            SourceEntity = "sprk_matter",
            TargetEntity = "sprk_event",
            IsActive = true,
            PurposeKey = purpose,
            Rules = [.. rules.Select((r, i) => { r.ExecutionOrder = i; return r; })],
        });

        _appOnly
            .Setup(a => a.GetFieldMappingProfilesForPurposeWithRulesAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .Returns((string source, string target, string named, bool _, CancellationToken _) =>
            {
                _journal.Add($"purpose-profile:{named}");
                return Task.FromResult(_purposeProfiles.GetValueOrDefault((source, target), [])
                    .Where(p => p.PurposeKey is null || string.IsNullOrWhiteSpace(p.PurposeKey) || p.PurposeKey == named)
                    .ToArray());
            });
    }

    /// <summary>Two purposes and a blank profile for one pair, each copying a different column.</summary>
    private void NationalDivisionalAndBlankProfiles()
    {
        PurposeProfile("pct-national-entry", Rule("sprk_location", "sprk_location", Text));
        PurposeProfile("divisional", Rule("sprk_matterdescription", "sprk_description", Memo));
        PurposeProfile(null, Rule("sprk_assignedtointernal", "sprk_assignedto", Lookup));
    }

    private RecordCreationRequest EventUnderWithPurpose(Guid matter, string? purpose) =>
        EventUnder(matter) with { Mapping = RecordCreationMapping.ForCaller(_probe, CallerToken, purpose: purpose) };

    [Fact]
    public async Task CreateAsync_NamingDivisional_AppliesOnlyTheDivisionalProfile()
    {
        NationalDivisionalAndBlankProfiles();

        var outcome = await Service().CreateAsync(EventUnderWithPurpose(OrdinaryMatter, "divisional"), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_description").Should().Be("From the matter", "the divisional profile's rule is applied");
        fields.Should().NotContainKey("sprk_location", "the national-entry profile is not applied");
        fields.Should().NotContainKey("sprk_AssignedTo@odata.bind", "the blank profile is not applied when the purpose has one");
        _journal.Should().Contain("purpose-profile:divisional").And.NotContain("profile", "the pair-only read is not asked");
    }

    [Fact]
    public async Task CreateAsync_NamingAPurposeWithNoProfile_FallsBackToTheBlankProfile()
    {
        PurposeProfile("pct-national-entry", Rule("sprk_location", "sprk_location", Text));
        PurposeProfile(null, Rule("sprk_matterdescription", "sprk_description", Memo));

        var outcome = await Service().CreateAsync(EventUnderWithPurpose(OrdinaryMatter, " Divisional "), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_description").Should().Be("From the matter", "the pair's blank profile is the fallback");
        fields.Should().NotContainKey("sprk_location", "another purpose's profile is never the fallback");
        _journal.Should().Contain("purpose-profile:divisional", "the purpose is read as its code");
    }

    [Fact]
    public async Task CreateAsync_NamingNoPurpose_ReadsThePairsProfileAsBefore_AndNeverThePurposeRead()
    {
        // Must-not-fire: the no-purpose path is the pair read it always was (every existing mapping test pins its outcome).
        MatterToEventProfile();
        NationalDivisionalAndBlankProfiles();

        var outcome = await Service().CreateAsync(EventUnder(OrdinaryMatter), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_location").Should().Be("Courtroom 4");
        _journal.Should().Contain("profile").And.NotContain(j => j.StartsWith("purpose-profile", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not-a-purpose")]
    [InlineData("")]
    [InlineData("direct")]
    public async Task CreateAsync_AnUnknownPurpose_IsTheTyped400Refusal_BeforeAnythingIsReadOrWritten(string purpose)
    {
        NationalDivisionalAndBlankProfiles();

        // The in-process call (rules engine requirement, 2026-12-08): a refusal on the outcome, never an exception.
        var outcome = await Service().CreateAsync(EventUnderWithPurpose(OrdinaryMatter, purpose), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.Invalid);
        outcome.Refusal.Code.Should().Be(RecordCreationRefusal.MappingPurposeUnknownCode);
        var problem = Problem(outcome, "sprk_event");
        problem.Status.Should().Be(StatusCodes.Status400BadRequest, "the route renders the same refusal through the shared map");
        problem.Detail.Should().Contain("divisional").And.NotContain("not-a-purpose", "the detail lists the codes, never the value given");
        _journal.Should().BeEmpty("nothing is read");
        _creates.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task CreateAsync_AnUnknownPurposeOnARightWithNoFamily_IsRefusedBeforeTheOneMemberFamilyIsCreated()
    {
        var request = new RecordCreationRequest("sprk_ipright", new RecordCreationPayload.WebApi(
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_name"] = "Divisional of EP 1" })))
        {
            CorrelationId = FixedCorrelation,
            Mapping = RecordCreationMapping.ForCaller(_probe, CallerToken, "sprk_ipright", Guid.NewGuid(), purpose: "split"),
        };

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.MappingPurposeUnknownCode);
        _journal.Should().BeEmpty();
        _creates.Should().BeEmpty("no family is created and removed again");
    }

    [Fact]
    public async Task Route_APurposeOnACreateThatCopiesNoFields_IsThe400_NotIgnored()
    {
        var result = await ChildRecordEndpoints.CreateAsync(
            "sprk_todo", JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_name"] = "Docket it" }),
            _user, recordCreation: null!, new DefaultHttpContext(), NullLogger<Program>.Instance, CancellationToken.None,
            mappingPurpose: "divisional");

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(RecordCreationRefusal.MappingPurposeUnknownCode);
        _creates.Should().BeEmpty();
    }
}
