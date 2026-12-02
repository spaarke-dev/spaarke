// -----------------------------------------------------------------------------
// EbillingIntakeRuleTests.cs — the optional ebillingEnabled intake value (#2232 / #1915): absent or 'false' = no
// eBilling; exactly 'true' or 'false'; 'true' on Model 1 only (Model 2: no Lighthouse path for the data-action role).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Models;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class EbillingIntakeRuleTests
{
    [Theory]
    [InlineData("Model1", null, false)]
    [InlineData("Model1", "", false)]
    [InlineData("Model1", "false", false)]
    [InlineData("Model1", "true", true)]
    [InlineData("Model2", null, false)]
    [InlineData("Model2", "false", false)]
    public void Valid(string tenancyModel, string? value, bool expected)
        => EbillingIntakeRule.Validate(tenancyModel, Parameters(value))
            .Should().Be(new EbillingIntakeOutcome.Valid(expected));

    [Theory]
    [InlineData("True")]
    [InlineData("TRUE")]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData(" true")]
    public void NotExactlyTrueOrFalse_IsInvalid(string value)
        => EbillingIntakeRule.Validate("Model1", Parameters(value)).Should().BeOfType<EbillingIntakeOutcome.Invalid>()
            .Which.RejectionCode.Should().Be(EbillingIntakeRule.InvalidRejectionCode);

    [Theory]
    [InlineData("Model2")]
    [InlineData(null)]
    [InlineData("model-x")]
    public void TrueOutsideModel1_IsRefused(string? tenancyModel)
    {
        var invalid = EbillingIntakeRule.Validate(tenancyModel, Parameters("true")).Should().BeOfType<EbillingIntakeOutcome.Invalid>().Subject;

        invalid.RejectionCode.Should().Be(EbillingIntakeRule.Model2UnsupportedRejectionCode);
        invalid.Diagnostic.Should().Contain("Lighthouse");
    }

    [Fact]
    public void TheKey_IsInTheIntakeCatalog()
        => IntakeParameterCatalog.EbillingEnabled.Should().Be("ebillingEnabled");

    [Fact]
    public void NoParameters_IsNoEbilling()
        => EbillingIntakeRule.Validate("Model1", null).Should().Be(new EbillingIntakeOutcome.Valid(false));

    private static Dictionary<string, string> Parameters(string? value)
    {
        var p = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value is not null) p[IntakeParameterCatalog.EbillingEnabled] = value;
        return p;
    }
}
