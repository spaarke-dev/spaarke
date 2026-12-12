using FluentAssertions;
using Sprk.Bff.Api.Services.Communication.Channels;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ontology task 243 (D-239): the Sent Items filter for a send's tag, in the form Microsoft Learn documents for a single-value
/// extended property, with OData quoting (a quote is doubled). The property id and the tag are fixed in shape: the id is one named
/// property in one Spaarke namespace, the tag a random Guid.
/// </summary>
public class EmailChannelSenderSendTagFilterTests
{
    [Fact]
    public void TheFilter_NamesTheFixedPropertyId_AndTheTagValue()
    {
        var tag = EmailChannelSender.NewSendTag();

        EmailChannelSender.BuildSendTagFilter(tag).Should().Be(
            $"singleValueExtendedProperties/Any(ep: ep/id eq '{EmailChannelSender.SendTagPropertyId}' and ep/value eq '{tag}')");
        EmailChannelSender.SendTagPropertyId.Should().MatchRegex(@"^String \{[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\} Name SpaarkeSendTag$");
    }

    [Fact]
    public void AQuoteInTheValue_IsDoubled()
    {
        EmailChannelSender.BuildSendTagFilter("a'b").Should().EndWith("and ep/value eq 'a''b')");
    }

    [Fact]
    public void EachTag_IsAFreshGuid_AndNothingElse()
    {
        var tags = Enumerable.Range(0, 50).Select(_ => EmailChannelSender.NewSendTag()).ToList();

        tags.All(t => Guid.TryParse(t, out _) && t.Length == 36).Should().BeTrue();
        tags.Distinct().Should().HaveCount(50, "no value is reused");
    }
}
