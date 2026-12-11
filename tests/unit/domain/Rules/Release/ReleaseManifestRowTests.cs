using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Rules.Release;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (U-06.4, ebilling-r1 review 10.3): the Official release-manifest row's deterministic id lives in the
/// rules engine's own namespace, and a content hash read fails closed (a null read never passes for "unchanged").
/// </summary>
public sealed class ReleaseManifestRowTests
{
    private const int Docketing = RuleDomains.PolicyDomainDocketing;

    [Fact]
    public void RuleSetIdFor_IsAStableVersion5Uuid_PinnedSoAnImportAlwaysFindsItsRow()
    {
        var id = ReleaseManifestRow.RuleSetIdFor(Docketing, "2027.Q1");

        ReleaseManifestRow.RuleSetIdFor(Docketing, "2027.Q1").Should().Be(id);
        var bytes = id.ToByteArray(bigEndian: true);
        (bytes[6] >> 4).Should().Be(5, "a version-5 (SHA-1) UUID");
        (bytes[8] & 0xC0).Should().Be(0x80, "the RFC 9562 variant");
        id.Should().Be(Guid.Parse(PinnedDocketing2027Q1), "changing the namespace or the name format would orphan every applied rules release");
    }

    // Cross-checked against Python uuid.uuid5(RowIdNamespace, "rules-release-100000002-2027.Q1") (RFC 9562), not only this implementation.
    private const string PinnedDocketing2027Q1 = "1e7318e7-6d1b-5b13-9a8d-5f1c1680f100";

    [Fact]
    public void RuleSetIdFor_DiffersByDomainAndReleaseId_AndItsNamespaceIsNotBillings()
    {
        var id = ReleaseManifestRow.RuleSetIdFor(Docketing, "2027.Q1");

        ReleaseManifestRow.RuleSetIdFor(Docketing, "2027.Q2").Should().NotBe(id);
        ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainBilling, "2027.Q1").Should().NotBe(id);
        ReleaseManifestRow.RuleSetIdFor(Docketing, "2027.q1").Should().NotBe(id, "release ids are case-sensitive, as the bundle manifest is");
        ReleaseManifestRow.RowIdNamespace.Should().NotBe(ProcedureAssignmentService.RowIdNamespace, "the engine never derives ids in billing's namespace");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" 2027.Q1")]
    [InlineData("2027.Q1 ")]
    public void RuleSetIdFor_RefusesABlankOrPaddedReleaseId(string releaseId)
    {
        var act = () => ReleaseManifestRow.RuleSetIdFor(Docketing, releaseId);

        act.Should().Throw<ArgumentException>().WithParameterName("releaseId");
    }

    [Fact]
    public void RuleSetIdFor_AcceptsTheMaximumLength_AndRefusesOneMore()
    {
        ReleaseManifestRow.RuleSetIdFor(Docketing, new string('a', ReleaseManifestRow.ReleaseIdMaxLength)).Should().NotBeEmpty();

        var act = () => ReleaseManifestRow.RuleSetIdFor(Docketing, new string('a', ReleaseManifestRow.ReleaseIdMaxLength + 1));

        act.Should().Throw<ArgumentException>().WithParameterName("releaseId");
    }

    private static readonly string WellFormed = "sha256:" + new string('0', 32) + new string('a', 32);

    [Fact]
    public void TryReadContentHash_ReturnsAWellFormedHash()
    {
        var row = new Entity("sprk_ruleset", Guid.NewGuid()) { [ReleaseManifestRow.ContentHashColumn] = WellFormed };

        ReleaseManifestRow.TryReadContentHash(row, out var hash).Should().BeTrue();
        hash.Should().Be(WellFormed);
    }

    public static TheoryData<object?> NotAHash => new()
    {
        null,
        "",
        WellFormed.ToUpperInvariant(),
        "sha256:" + new string('a', 63),
        "md5:" + new string('a', 64),
        new string('a', 64),
        42,
    };

    [Theory]
    [MemberData(nameof(NotAHash))]
    public void TryReadContentHash_FailsClosed_OnANullEmptyMalformedOrNonStringValue(object? value)
    {
        var row = new Entity("sprk_ruleset", Guid.NewGuid()) { [ReleaseManifestRow.ContentHashColumn] = value };

        ReleaseManifestRow.TryReadContentHash(row, out var hash).Should().BeFalse();
        hash.Should().BeEmpty();
    }

    [Fact]
    public void TryReadContentHash_FailsClosed_WhenTheColumnWasNotReturned()
    {
        // What a caller without the field-security read grant gets: the column is simply absent.
        ReleaseManifestRow.TryReadContentHash(new Entity("sprk_ruleset", Guid.NewGuid()), out var hash).Should().BeFalse();
        hash.Should().BeEmpty();
    }
}
