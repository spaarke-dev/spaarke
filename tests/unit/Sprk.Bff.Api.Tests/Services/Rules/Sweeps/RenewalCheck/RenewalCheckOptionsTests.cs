using Microsoft.Extensions.Configuration;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405l: the settings of the daily renewal check, as configuration gives them.</summary>
public sealed class RenewalCheckOptionsTests
{
    [Fact]
    public void WithNoSettings_TheCheckIsOff_AndValid()
    {
        var options = Bind();

        Assert.Equal(RenewalCheckMode.Off, RenewalCheckOptions.ModeOf(options.Mode));
        Assert.Equal(20, options.MissingSealAlertThreshold);
        Assert.Equal(200, options.MaxStartsPerTick);
        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("reportonly", RenewalCheckMode.ReportOnly)]
    [InlineData("Raise", RenewalCheckMode.Raise)]
    public void AModeByItsName_IsValid(string mode, object expected)
    {
        var options = Bind(("Mode", mode), ("DailyStartUtc", "23:45"), ("MissingSealAlertThreshold", "0"), ("MaxStartsPerTick", "1"));

        Assert.True(Validate(options).Succeeded);
        Assert.Equal((RenewalCheckMode)expected, RenewalCheckOptions.ModeOf(options.Mode));
        Assert.Equal(new TimeOnly(23, 45), RenewalCheckOptions.DailyStartOf(options.DailyStartUtc));
    }

    [Theory]
    [InlineData("Mode", "On")]
    [InlineData("Mode", "100000002")]
    [InlineData("Mode", "")]
    [InlineData("DailyStartUtc", "25:00")]
    [InlineData("DailyStartUtc", "2 am")]
    [InlineData("MissingSealAlertThreshold", "-1")]
    [InlineData("MaxStartsPerTick", "0")]
    [InlineData("MaxStartsPerTick", "201")]
    public void AnotherValue_IsRefused_NamingTheSetting(string setting, string value)
    {
        var result = Validate(Bind(("Mode", "ReportOnly"), (setting, value)));

        Assert.True(result.Failed);
        Assert.StartsWith($"Rules:RenewalCheck:{setting} ", Assert.Single(result.Failures!), StringComparison.Ordinal);
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(RenewalCheckOptions options) => new RenewalCheckOptionsValidator().Validate(null, options);

    private static RenewalCheckOptions Bind(params (string Name, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (name, value) in settings)
            values[$"{RenewalCheckOptions.SectionName}:{name}"] = value;
        var options = new RenewalCheckOptions();
        new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection(RenewalCheckOptions.SectionName).Bind(options);
        return options;
    }
}
