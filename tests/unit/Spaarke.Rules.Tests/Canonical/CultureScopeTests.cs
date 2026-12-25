using System.Globalization;
using Xunit;

namespace Spaarke.Rules.Tests.Canonical;

/// <summary>Review finding K6: a culture test must run under the culture it names, or fail; never silently run under the invariant culture.</summary>
public class CultureScopeTests
{
    [Fact(DisplayName = "K6: a culture the host cannot create fails the run instead of falling back to the invariant culture")]
    public void AnUnknownCultureFails()
    {
        var ran = false;

        var error = Assert.Throws<InvalidOperationException>(() => CultureScope.Run("!!not a culture!!", () => ran = true));

        Assert.False(ran, "the action must not run under a different culture than the one asked for");
        Assert.Contains("!!not a culture!!", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "K6: a known culture is in force inside the scope and the previous one is restored after it")]
    public void AKnownCultureIsAppliedAndRestored()
    {
        var before = CultureInfo.CurrentCulture;

        var inside = CultureScope.Run("fr-FR", () => CultureInfo.CurrentCulture.Name);

        Assert.Equal("fr-FR", inside);
        Assert.Equal(before, CultureInfo.CurrentCulture);
    }
}
