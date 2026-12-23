using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 (one renewal history, D6): the one renewal row-id formula (<see cref="IpRenewalRowId"/>). Domain-logic tests (ADR-038):
/// no mocks, no I/O.
/// </summary>
public class IpRenewalRowIdTests
{
    private static readonly Guid Right = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid Design = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");

    /// <summary>Ids computed with the formula as it stood in the BFF before it moved to the shared library. Stored rows have such ids.</summary>
    [Theory]
    [InlineData(false, 1, "78ea6e37-db1e-87e5-a691-e4abfb09a0dd")]
    [InlineData(false, 4, "b14f79d3-8280-89ce-a046-8f92cccd2b3c")]
    [InlineData(false, 200, "a18c24d8-7231-8c6c-a5bd-85e9fe48ee5d")]
    [InlineData(true, 1, "9e5923b2-8ee6-8af7-a579-a7b33781a359")]
    [InlineData(true, 4, "d836c8b6-7281-8780-ac6e-a20b4943ce99")]
    [InlineData(true, 200, "26393ac7-8316-8c94-9943-1f7b582c6e83")]
    public void TheRowId_IsThePinnedOne(bool withDesignItem, int period, string expected) =>
        IpRenewalRowId.RowIdOf(Right, withDesignItem ? Design : null, period).Should().Be(Guid.Parse(expected));

    [Fact]
    public void TheHighestPeriod_Is200() => IpRenewalRowId.MaxPeriod.Should().Be(200);
}
