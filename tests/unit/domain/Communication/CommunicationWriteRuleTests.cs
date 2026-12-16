using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Access;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 156 (part 156a, uac-r2 ruling Q1): Write on a communication C is ONE rule
/// (<see cref="CommunicationWriteRule"/>) over a rights source. The same rights matrix runs through the token source (the
/// endpoint filter's form, over <see cref="CallerRecordAccessProbe"/>) and a second, fake source, and must decide alike: Write
/// allowed, anything less denied, unknown denied, an empty id denied before any question is asked. Doubles: the probe (module
/// boundary) and the fake source.
/// </summary>
public class CommunicationWriteRuleTests
{
    private const string Token = "caller-token";
    private static readonly Guid C = Guid.Parse("15615615-0000-4000-8000-0000000000c1");

    /// <summary>(rights held, or null for "could not be answered"; expected Write-on-C decision).</summary>
    public static TheoryData<AccessRights?, bool> RightsMatrix => new()
    {
        { AccessRights.Write, true },
        { AccessRights.Read | AccessRights.Write | AccessRights.AppendTo, true },
        { AccessRights.Read, false },
        { AccessRights.Read | AccessRights.AppendTo | AccessRights.Append, false },
        { AccessRights.None, false },
        { null, false },
    };

    [Theory]
    [MemberData(nameof(RightsMatrix))]
    public async Task WriteOnC_SameDecision_ThroughTheTokenSourceAndASecondSource(AccessRights? held, bool expected)
    {
        // The token form cannot say "unknown" separately: the probe answers None for a question it could not answer.
        var probe = Probe(held ?? AccessRights.None);
        var token = new CallerTokenRightsSource(() => probe.Object, Token);
        var fake = new FakeRightsSource(held);

        var byToken = await CommunicationWriteRule.MayWriteCommunicationAsync(token, C, CancellationToken.None);
        var byFake = await CommunicationWriteRule.MayWriteCommunicationAsync(fake, C, CancellationToken.None);

        byToken.Should().Be(expected);
        byFake.Should().Be(expected);
        byToken.Should().Be(byFake);
        probe.Verify(p => p.GetCallerRightsAsync(Token, "sprk_communications", C, It.IsAny<CancellationToken>()), Times.Once);
        fake.Asked.Should().Equal(("sprk_communications", C));
    }

    [Fact]
    public async Task WriteOnC_ReadOnlyCaller_IsDenied()
    {
        var fake = new FakeRightsSource(AccessRights.Read);

        (await CommunicationWriteRule.MayWriteCommunicationAsync(fake, C, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task WriteOnC_UnknownAnswer_IsDenied()
    {
        var fake = new FakeRightsSource(null);

        (await CommunicationWriteRule.MayWriteCommunicationAsync(fake, C, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task WriteOnC_EmptyId_IsDenied_WithoutResolvingTheProbeOrAskingAnything()
    {
        var resolved = 0;
        var token = new CallerTokenRightsSource(() =>
        {
            resolved++;
            throw new InvalidOperationException("the probe must not be resolved for an empty id");
        }, Token);
        var fake = new FakeRightsSource(AccessRights.Write);

        (await CommunicationWriteRule.MayWriteCommunicationAsync(token, Guid.Empty, CancellationToken.None)).Should().BeFalse();
        (await CommunicationWriteRule.MayWriteCommunicationAsync(fake, Guid.Empty, CancellationToken.None)).Should().BeFalse();

        resolved.Should().Be(0);
        fake.Asked.Should().BeEmpty();
    }

    [Fact]
    public async Task SourceFault_Propagates_SoTheCallerLogsAndDeniesIt()
    {
        // The filter wraps the rule in its own fail-closed Safely (unchanged log code); the rule itself never swallows a fault.
        var token = new CallerTokenRightsSource(() => throw new InvalidOperationException("no probe registered"), Token);

        var act = () => CommunicationWriteRule.MayWriteCommunicationAsync(token, C, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(AccessRights.AppendTo, true)]
    [InlineData(AccessRights.Read | AccessRights.Write, false)]
    public async Task HoldsAsync_IsTheSameTestForAnyRightOnAnyRecord(AccessRights held, bool expected)
    {
        var target = Guid.NewGuid();
        var fake = new FakeRightsSource(held);

        (await CommunicationWriteRule.HoldsAsync(fake, "sprk_matters", target, AccessRights.AppendTo, CancellationToken.None))
            .Should().Be(expected);
        fake.Asked.Should().Equal(("sprk_matters", target));
    }

    private static Mock<CallerRecordAccessProbe> Probe(AccessRights rights)
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);
        return probe;
    }

    /// <summary>A second rights source (the shape task 156c's named-principal form plugs in as).</summary>
    private sealed class FakeRightsSource(AccessRights? held) : IRecordRightsSource
    {
        public List<(string EntitySet, Guid RecordId)> Asked { get; } = new();

        public Task<AccessRights?> GetRightsAsync(string entitySet, Guid recordId, CancellationToken ct)
        {
            Asked.Add((entitySet, recordId));
            return Task.FromResult(held);
        }
    }
}
