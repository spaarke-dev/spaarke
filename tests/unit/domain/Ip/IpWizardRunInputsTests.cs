using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run token item 3 and b1 review K2): THE inputs hash of a family wizard run
/// (<see cref="IpWizardRunInputs"/>). It changes with anything the run would commit differently (an office, a fact, an approver, the matter,
/// the filing type the server chose) and NOT with what depends on the caller's view or the run's progress (status, duplicate findings,
/// existing rights), so a retry after a partial commit binds and the hash is no probe of another person's view.
/// </summary>
public sealed class IpWizardRunInputsTests
{
    private static readonly Guid Family = Guid.Parse("037b2a00-0000-4000-8000-0000000000f1");
    private static readonly Guid Basis = Guid.Parse("037b2a00-0000-4000-8000-0000000000b0");
    private static readonly Guid FilingType = Guid.Parse("037b2a00-0000-4000-8000-0000000000e1");
    private static readonly Guid Approver = Guid.Parse("037b2a00-0000-4000-8000-0000000000a9");
    private static readonly Guid OfficeUs = Guid.Parse("037b2a00-0000-4000-8000-0000000000c1");
    private static readonly Guid Target = Guid.Parse("037b3a00-0000-4000-8000-0000000000d0");
    private static readonly Guid PriorityType = Guid.Parse("037b3a00-0000-4000-8000-0000000000d9");

    private static readonly DateOnly On = new(2026, 12, 1);

    private static IpFamilyWizardMemberRequest Member(
        string office = "US", Dictionary<string, string?>? facts = null, Guid? approver = null, bool confirm = false, Guid? contact = null,
        DateOnly? approvedOn = null, DateOnly? target = null) =>
        new(office, facts ?? new() { ["entitySize"] = "small" }, confirm, contact is null ? approver ?? Approver : null, contact,
            approvedOn ?? On, target ?? On.AddMonths(1));

    private static IpFamilyWizardRequest Request(
        string office = "US", Dictionary<string, string?>? facts = null, Guid? approver = null, Guid? matter = null, bool confirm = false) =>
        new(Basis, "pct-national-phase", [Member(office, facts, approver, confirm)], MatterId: matter);

    // Task 037b b3a: the office id is an input from version 2 (the job's member check), so the fixture's office id is fixed, not random.
    private static IpFamilyWizardMemberPreview Composed(
        string status = IpWizardMemberStatus.Ready, Guid? filingType = null, IpWizardDuplicate? duplicate = null, Guid? existing = null,
        int index = 0, string memberKey = "key|US", Guid? office = null, Guid? parent = null) =>
        new(index, "US", office ?? OfficeUs, status, null, null, filingType ?? FilingType, "US-PAT-NP", parent ?? Basis, "national-phase", memberKey, "run|" + memberKey, null,
            duplicate is not null, false, false, duplicate, existing, [], [], [], [], new Dictionary<string, string>(), Approver, null, null, null, []);

    private static string Hash(
        IpFamilyWizardRequest request, IpFamilyWizardMemberPreview member, Guid? family = null, string action = "pct-national-phase", Guid? basis = null) =>
        IpWizardRunInputs.InputsHash.Canonical.Of(family ?? Family, basis ?? Basis, action, request, [member]).Hash.Value;

    private static string Hash(IpFamilyWizardRequest request, params IpFamilyWizardMemberPreview[] members) =>
        IpWizardRunInputs.InputsHash.Canonical.Of(Family, Basis, "pct-national-phase", request, members).Hash.Value;

    [Fact]
    public void HashOf_TheSameInputs_IsTheSame_AndIsTheRunWritersHashOfTheCanonicalJson()
    {
        var hash = Hash(Request(), Composed());

        hash.Should().Be(Hash(Request(), Composed())).And.HaveLength(64);
        hash.Should().Be(IpWizardRunWriter.InputsHashOf(IpWizardRunInputs.InputsHash.Canonical.Of(Family, Basis, "pct-national-phase", Request(), [Composed()]).Json),
            "the token, the commit and the run row compare one hash");
    }

    [Fact]
    public void HashOf_WhatDependsOnTheCallersViewOrProgress_DoesNotChangeIt()
    {
        var ready = Hash(Request(), Composed());

        Hash(Request(), Composed(IpWizardMemberStatus.AlreadyCreated, existing: Guid.NewGuid())).Should().Be(ready, "a retry after a partial commit");
        Hash(Request(), Composed(IpWizardMemberStatus.NeedsConfirmation, duplicate: new IpWizardDuplicate("ip_member_possible_duplicate", false, null, Guid.NewGuid())))
            .Should().Be(ready, "a duplicate the caller can see is not an input");
    }

    [Fact]
    public void HashOf_FactNamesInAnyCaseOrOrder_AndBlankFacts_HashTheSame()
    {
        var a = Hash(Request(facts: new() { ["entitySize"] = "small", ["register"] = "x" }), Composed());
        var b = Hash(Request(facts: new() { ["REGISTER"] = " x ", ["entitysize"] = "small", ["markForm"] = " " }), Composed());

        b.Should().Be(a);
    }

    public static TheoryData<string> Drifts() =>
        new()
    {"another office", "another fact value", "another approver", "a matter", "a confirmed duplicate", "another filing type", "another family", "another action",
        "another approval date", "another target filing date", "another member key", "another basis right",
    };

    [Theory]
    [MemberData(nameof(Drifts))]
    public void HashOf_AnInputTheCommitWouldWriteDifferently_ChangesIt(string because)
    {
        var baseline = Hash(Request(), Composed());

        var drifted = because switch
        {
            "another office" => Hash(Request(office: "EP"), Composed()),
            "another fact value" => Hash(Request(facts: new() { ["entitySize"] = "micro" }), Composed()),
            "another approver" => Hash(Request(approver: Guid.NewGuid()), Composed()),
            "a matter" => Hash(Request(matter: Guid.NewGuid()), Composed()),
            "a confirmed duplicate" => Hash(Request(confirm: true), Composed()),
            "another filing type" => Hash(Request(), Composed(filingType: Guid.NewGuid())),
            "another family" => Hash(Request(), Composed(), family: Guid.NewGuid()),
            "another action" => Hash(Request(), Composed(), action: "divisional"),
            "another approval date" => Hash(Request() with { Members = [Member(approvedOn: On.AddDays(1))] }, Composed()),
            "another target filing date" => Hash(Request() with { Members = [Member(target: On.AddMonths(2))] }, Composed()),
            "another member key" => Hash(Request(), Composed(memberKey: "key|US|2")),
            "another basis right" => Hash(Request(), Composed(), basis: Guid.NewGuid()),
            _ => throw new ArgumentOutOfRangeException(nameof(because)),
        };

        drifted.Should().NotBe(baseline, because);
    }

    [Fact]
    public void HashOf_AnotherContactApprover_ChangesIt()
    {
        // uac-r2 b2a review F3.2: the contact approver is an input of its own (the user approver is null in both).
        var a = Hash(Request() with { Members = [Member(contact: Guid.NewGuid())] }, Composed());
        var b = Hash(Request() with { Members = [Member(contact: Guid.NewGuid())] }, Composed());

        b.Should().NotBe(a);
    }

    [Fact]
    public void HashOf_TheSameMembersInAnotherOrder_ChangesIt()
    {
        // uac-r2 b2a review F3.2: the order is an input (members are written and keyed in request order).
        var us = Member("US");
        var ep = Member("EP");
        var first = Hash(new IpFamilyWizardRequest(Basis, "pct-national-phase", [us, ep]), Composed(index: 0, memberKey: "key|US"), Composed(index: 1, memberKey: "key|EP"));
        var swapped = Hash(new IpFamilyWizardRequest(Basis, "pct-national-phase", [ep, us]), Composed(index: 0, memberKey: "key|EP"), Composed(index: 1, memberKey: "key|US"));

        swapped.Should().NotBe(first);
    }

    // =====================================================================================
    // Task 037b b3a (uac-r2 b3a ruling 2): version 2 records each member's office id and parent and the run's carried claims
    // =====================================================================================

    private static IpWizardLinkPreview Claim(Guid? to = null, Guid? office = null, string? number = null, string? date = null) =>
        new(PriorityType, "PRIORITY", to, office, number, date, true, Guid.NewGuid());

    private static IpWizardRunInputs.InputsHash.Canonical Canonical(IpFamilyWizardMemberPreview member, params IpWizardLinkPreview[] carried) =>
        IpWizardRunInputs.InputsHash.Canonical.Of(Family, Basis, "pct-national-phase", Request(), [member], carried);

    [Fact]
    public void Version2_IsWritten_AndReadBack_WithEachMembersOfficeAndParent_AndTheCarriedClaims()
    {
        var outside = Guid.Parse("037b3a00-0000-4000-8000-0000000000e9");
        var canonical = Canonical(Composed(), Claim(Target), Claim(office: outside, number: "US 62/123,456", date: "2025-03-14"));

        canonical.Json.Should().StartWith("{\"v\":2,");
        var read = IpWizardRunInputs.Read(canonical.Json)!;
        read.Version.Should().Be(IpWizardRunInputs.Version);
        read.Members.Should().Equal(new IpWizardRunInputs.RecordedMember(0, "key|US", OfficeUs, FilingType, Basis));
        read.Carried.Should().Equal(
            new IpWizardRunInputs.RecordedClaim(Target, null, null, null),
            new IpWizardRunInputs.RecordedClaim(null, outside, "US 62/123,456", "2025-03-14"));
    }

    [Fact]
    public void Version2_NoCarriedClaims_IsAnEmptyList_NotUnrecorded()
    {
        IpWizardRunInputs.Read(Canonical(Composed()).Json)!.Carried.Should().NotBeNull().And.BeEmpty();
    }

    [Theory]
    [InlineData("another office id")]
    [InlineData("another parent")]
    [InlineData("a carried claim")]
    [InlineData("another carried target")]
    [InlineData("another outside number")]
    public void HashOf_WhatTheJobWritesFromTheRow_ChangesIt(string because)
    {
        var baseline = Canonical(Composed(), Claim(Target)).Hash.Value;

        var drifted = because switch
        {
            "another office id" => Canonical(Composed(office: Guid.NewGuid()), Claim(Target)),
            "another parent" => Canonical(Composed(parent: Guid.NewGuid()), Claim(Target)),
            "a carried claim" => Canonical(Composed(), Claim(Target), Claim(Guid.NewGuid())),
            "another carried target" => Canonical(Composed(), Claim(Guid.NewGuid())),
            "another outside number" => Canonical(Composed(), Claim(office: OfficeUs, number: "1", date: "2025-03-14")),
            _ => throw new ArgumentOutOfRangeException(nameof(because)),
        };

        drifted.Hash.Value.Should().NotBe(baseline, because);
    }

    [Fact]
    public void Read_ARunRecordedBeforeVersion2_IsVersion1_WithNoOfficeParentOrCarriedClaims()
    {
        var v1 = $$$"""{"family":"{{{Family:D}}}","basis":"{{{Basis:D}}}","action":"pct-national-phase","matter":null,"members":[{"index":0,"office":"US","filingType":"{{{FilingType:D}}}","memberKey":"key|US","facts":{}}]}""";

        var read = IpWizardRunInputs.Read(v1)!;

        read.Version.Should().Be(1);
        read.Members.Should().Equal(new IpWizardRunInputs.RecordedMember(0, "key|US", null, FilingType, null));
        read.Carried.Should().BeNull("a version 1 run records no carried claims: the job writes none (coded, not guessed)");
    }

    [Theory]
    [InlineData("""{"v":3,"members":[],"carried":[]}""")]
    [InlineData("""{"v":2,"members":[]}""")]
    [InlineData("""{"v":2,"members":[{"index":0,"officeId":"not-a-guid"}],"carried":[]}""")]
    [InlineData("""{"v":2,"carried":[]}""")]
    [InlineData("""[]""")]
    [InlineData("""{"v":2,""")]
    [InlineData("")]
    public void Read_InputsThisBuildCannotRead_IsNull(string json)
    {
        IpWizardRunInputs.Read(json).Should().BeNull();
    }
}
