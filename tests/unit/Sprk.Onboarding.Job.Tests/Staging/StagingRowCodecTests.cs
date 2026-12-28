using System.Text;
using System.Xml;
using FluentAssertions;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Staging;

/// <summary>What the row format refuses to write (task 031): a text it could only write changed.</summary>
public class StagingRowCodecTests
{
    [Theory]
    [InlineData("Zq9Marker_xD83D_")] // escaped: an attribute cannot hold half of a pair
    [InlineData("_xDE00_Zq9Marker")]
    [InlineData("_xDE00__xD83D_Zq9Marker")]
    public void WriteLine_TextWithHalfASurrogatePair_Throws_WithoutTheValueOrTheColumn(string text)
    {
        var act = () => StagingRowCodec.WriteLine(new MemoryStream(), new Dictionary<string, object?> { ["Zq9Column"] = XmlConvert.DecodeName(text) });

        var error = act.Should().Throw<ArgumentException>().Which;
        error.ToString().Should().NotContain("Zq9").And.NotContain("\uD83D").And.NotContain("\uDE00");
    }

    [Fact]
    public void WriteLine_TextWithWholePairs_ComesBackUnchanged()
    {
        const string text = "\U0001F600 a\U0001F600\U0001F601\uFFFD";
        var line = new MemoryStream();

        StagingRowCodec.WriteLine(line, new Dictionary<string, object?> { ["c"] = text });

        StagingRowCodec.ReadLine(Encoding.UTF8.GetString(line.ToArray()))["c"].Should().Be(text);
    }
}
