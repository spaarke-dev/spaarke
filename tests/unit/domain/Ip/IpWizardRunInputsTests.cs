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

    private static IpFamilyWizardRequest Request(
        string office = "US", Dictionary<string, string?>? facts = null, Guid? approver = null, Guid? matter = null, bool confirm = false) =>
        new(Basis, "pct-national-phase",
            [new IpFamilyWizardMemberRequest(office, facts ?? new() { ["entitySize"] = "small" }, confirm, approver ?? Approver)], MatterId: matter);

    private static IpFamilyWizardMemberPreview Composed(
        string status = IpWizardMemberStatus.Ready, Guid? filingType = null, IpWizardDuplicate? duplicate = null, Guid? existing = null) =>
        new(0, "US", Guid.NewGuid(), status, null, null, filingType ?? FilingType, "US-PAT-NP", Basis, "national-phase", "key|US", "run|key|US", null,
            duplicate is not null, false, false, duplicate, existing, [], [], [], [], new Dictionary<string, string>(), Approver, null, null, null, []);

    private static string Hash(IpFamilyWizardRequest request, IpFamilyWizardMemberPreview member, Guid? family = null, string action = "pct-national-phase") =>
        IpWizardRunInputs.HashOf(family ?? Family, Basis, action, request, [member]);

    [Fact]
    public void HashOf_TheSameInputs_IsTheSame_AndIsTheRunWritersHashOfTheCanonicalJson()
    {
        var hash = Hash(Request(), Composed());

        hash.Should().Be(Hash(Request(), Composed())).And.HaveLength(64);
        hash.Should().Be(IpWizardRunWriter.InputsHashOf(IpWizardRunInputs.CanonicalJson(Family, Basis, "pct-national-phase", Request(), [Composed()])),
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
    {"another office", "another fact value", "another approver", "a matter", "a confirmed duplicate", "another filing type", "another family", "another action"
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
            _ => throw new ArgumentOutOfRangeException(nameof(because)),
        };

        drifted.Should().NotBe(baseline, because);
    }
}
