using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: an IP right is a field-mapping source only for the family wizard's member create. The choice
/// (<c>includeIpRight: true</c>) is made by its writer, and by the caller mask, which runs after the source check allowed the read. Another
/// place needs an access review first. Enforced by: this guard (CI and the Stop hook).
/// </summary>
/// <remarks><b>Limit.</b> A source scan for the named argument; the parameter follows other optional ones, so it is passed by name.</remarks>
public sealed class IpRightMappingSourceGuardTests
{
    private static readonly string[] Allowed =
    [
        "Services/Dataverse/FieldMapping/MappingSourceCallerMask.cs",
        "Services/Ip/IpWizardMemberWriter.cs",
    ];

    /// <summary>Any value but the two that only pass a choice on.</summary>
    private static readonly Regex Choice = new(
        @"\bincludeIpRight\s*:(?!\s*(false|includeIpRight|reader\.IncludeIpRight)\b)", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "IP right as a mapping source: chosen only by the wizard's member writer and the caller mask")]
    public void OnlyTheMemberWriterAndTheMaskChooseARight()
    {
        var choosing = SourceScan.ServerSourceFiles()
            .Where(f => Choice.IsMatch(SourceScan.ReadText(f)))
            .Select(f => f.Replace('\\', '/'))
            .ToList();

        Assert.Equal(Allowed.Length, choosing.Count);
        Assert.All(Allowed, a => Assert.Contains(choosing, f => f.EndsWith("/" + a, StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "IP right as a mapping source (controls): a choice fires; passing one on, and off, do not")]
    [InlineData("ForCaller(p, t, includeIpRight: true)", true)]
    [InlineData("ForCaller(p, t, includeIpRight : always)", true)]
    [InlineData("ForCaller(p, t, includeIpRight: includeIpRight)", false)]
    [InlineData("Check(p, includeIpRight: reader.IncludeIpRight)", false)]
    [InlineData("ForCaller(p, t, includeIpRight: false)", false)]
    [InlineData("bool includeIpRight = false", false)]
    public void Controls(string source, bool fires) => Assert.Equal(fires, Choice.IsMatch(source));
}
