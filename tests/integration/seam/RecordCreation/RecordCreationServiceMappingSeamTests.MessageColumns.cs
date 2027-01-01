using FluentAssertions;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// Create-time mapping leaves the message columns of a communication alone, empty or not, and logs one line with the count. The
/// request's own values are written as given, and the other rules of the profile still apply. The send fills an empty subject
/// (<c>SendTimeFieldMappingTests.AnEmptySubject_IsFilledFromTheAnalysisMapping</c>).
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("My own subject")]
    public async Task CreateAsync_ACommunicationsMessageColumns_AreNotMapped_AndOneLineSaysSo_WithoutAValue(string? subject)
    {
        _user.Columns["sprk_communication"] = new()
        {
            ["sprk_subject"] = ("String", true),
            ["sprk_body"] = ("Memo", true),
            ["sprk_name"] = ("String", true),
            ["sprk_regardingmatter"] = ("Lookup", true),
        };
        Profile("sprk_matter", "sprk_communication",
            Rule("sprk_matterdescription", "sprk_subject", Text),
            Rule(null, "sprk_body", Memo, Default, "A default body"),
            Rule("sprk_matterdescription", "sprk_name", Text));
        var log = new SeamLog();
        _logger = log;
        var payload = new Dictionary<string, object?> { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})" };
        if (subject is not null)
            payload["sprk_subject"] = subject;

        var outcome = await Service().CreateAsync(
            Request("sprk_communication", payload, mapping: true, ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        if (subject is null)
            fields.Should().NotContainKey("sprk_subject");
        else
            StringOf(fields, "sprk_subject").Should().Be(subject, "the request's own value, empty or not, is written as given");
        fields.Should().NotContainKey("sprk_body");
        StringOf(fields, "sprk_name").Should().Be("From the matter", "another column of the profile is still mapped (must not fire)");
        outcome.MappingWarnings.Should().BeEmpty("the rule is valid: the send applies it");

        var line = log.Entries.Should().ContainSingle(e => e.Message.Contains("target a message column")).Subject;
        line.Level.Should().Be(LogLevel.Information);
        line.Values["Count"].Should().Be(2);
        line.Message.Should().NotContainAny("From the matter", "A default body", "My own subject");
    }

    [Fact]
    public async Task CreateAsync_ACommunicationWithNoRuleOnAMessageColumn_LogsNoSuchLine()
    {
        _user.Columns["sprk_communication"] = new()
        {
            ["sprk_subject"] = ("String", true),
            ["sprk_name"] = ("String", true),
            ["sprk_regardingmatter"] = ("Lookup", true),
        };
        Profile("sprk_matter", "sprk_communication", Rule("sprk_matterdescription", "sprk_name", Text));
        var log = new SeamLog();
        _logger = log;

        var outcome = await Service().CreateAsync(
            Request("sprk_communication", new Dictionary<string, object?>
            {
                ["sprk_subject"] = "Status",
                ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            }, mapping: true, ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        StringOf(_creates.Should().ContainSingle().Subject.Fields, "sprk_subject").Should().Be("Status");
        log.Entries.Should().NotContain(e => e.Message.Contains("target a message column"));
    }
}
