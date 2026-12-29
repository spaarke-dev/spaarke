using System.Security.Claims;
using FluentAssertions;
using Sprk.Bff.Api.Api.Filters;
using Xunit;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// <see cref="AppOnlyRoleToken"/>: an application token is admitted only when it is app-only, of this tenant, for this API and
/// carries the role. Every case changes one thing about a token that is admitted (#1821).
/// </summary>
public class AppOnlyRoleTokenTests
{
    private const string Tenant = "10000000-0000-4000-8000-0000000000aa";
    private const string OtherTenant = "10000000-0000-4000-8000-0000000000bb";
    private const string Client = "20000000-0000-4000-8000-0000000000cc";
    private const string Role = "Test.Role";
    private const string LongTenantClaim = "http://schemas.microsoft.com/identity/claims/tenantid";
    private const string LongScopeClaim = "http://schemas.microsoft.com/identity/claims/scope";

    private static bool Admitted(string? tenantId, string? clientId, params (string Type, string Value)[] claims) =>
        AppOnlyRoleToken.IsAdmitted(
            new ClaimsPrincipal(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test")), tenantId, clientId, Role);

    /// <summary>An admitted token's claims, with <paramref name="without"/> left out and <paramref name="with"/> added.</summary>
    private static (string Type, string Value)[] Token(string? without = null, params (string Type, string Value)[] with) =>
        new[] { ("tid", Tenant), ("aud", Client), ("roles", Role), ("idtyp", "app") }
            .Where(c => c.Item1 != without).Concat(with).ToArray();

    [Fact]
    public void AnAppOnlyTokenOfThisTenantForThisApiWithTheRole_IsAdmitted() =>
        Admitted(Tenant, Client, Token()).Should().BeTrue();

    [Theory(DisplayName = "Each claim is read in every form Entra ID and the claim mapping give it")]
    [InlineData("idtyp", null, null)]
    [InlineData("aud", "aud", "api://" + Client)]
    [InlineData("tid", LongTenantClaim, Tenant)]
    [InlineData("roles", ClaimTypes.Role, Role)]
    public void AnotherFormOfOneClaim_IsAdmitted(string without, string? type, string? value) =>
        Admitted(Tenant, Client, type is null ? Token(without) : Token(without, (type, value!))).Should().BeTrue();

    [Fact]
    public void TheShortTenantClaim_WinsOverTheLongOne()
    {
        Admitted(Tenant, Client, Token(null, (LongTenantClaim, OtherTenant))).Should().BeTrue();
        Admitted(Tenant, Client, Token("tid", ("tid", OtherTenant), (LongTenantClaim, Tenant))).Should().BeFalse();
    }

    [Theory(DisplayName = "One wrong claim refuses, whatever the others say")]
    [InlineData(null, "scp", "access_as_user")]
    [InlineData(null, LongScopeClaim, "access_as_user")]
    [InlineData("idtyp", "idtyp", "user")]
    [InlineData("tid", "tid", OtherTenant)]
    [InlineData("tid", null, null)]
    [InlineData("aud", "aud", "api://another")]
    [InlineData("aud", null, null)]
    [InlineData("roles", "roles", "Another.Role")]
    [InlineData("roles", "groups", Role)]
    [InlineData("roles", null, null)]
    public void OneWrongClaim_IsRefused(string? without, string? type, string? value) =>
        Admitted(Tenant, Client, type is null ? Token(without) : Token(without, (type, value!))).Should().BeFalse();

    [Theory(DisplayName = "A missing tenant or client id in configuration refuses, even a token with the same blank value")]
    [InlineData(null, Client)]
    [InlineData("", Client)]
    [InlineData(" ", Client)]
    [InlineData(Tenant, null)]
    [InlineData(Tenant, "")]
    [InlineData(Tenant, " ")]
    public void AMissingTenantOrClientId_IsRefused(string? tenantId, string? clientId) =>
        Admitted(tenantId, clientId, ("tid", tenantId ?? ""), ("aud", clientId ?? ""), ("roles", Role), ("idtyp", "app")).Should().BeFalse();
}
