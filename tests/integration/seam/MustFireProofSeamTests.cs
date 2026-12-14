using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.MustFireProof;

/// <summary>TEMPORARY: proves the blocking seam job turns CI / Router red. Reverted in the next commit.</summary>
public class MustFireProofSeamTests
{
    [Fact]
    public void Deliberately_Failing_SeamTest_TurnsRouterRed() => Assert.Fail("Deliberate must-fire failure.");
}
