// CONTROLS for the reverse-order leak-check orderer (ReverseOrderTestCaseOrderer.cs).
//
// Like TestHostReleaseTests, these are controls over test INFRASTRUCTURE, not over product behaviour,
// so they sit beside the orderer rather than under one of the ADR-038 KEEP paths: the orderer is the
// subject, and there is no product method to name.
//
// The setting is passed to the orderer directly, so no test changes the process environment (which every
// test in the run shares).

using System.Reflection;
using FluentAssertions;
using Moq;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

public sealed class ReverseOrderTestCaseOrdererTests
{
    // Enough cases that the default order and its reverse cannot be the same sequence.
    private static readonly string[] UniqueIds = ["case-a", "case-b", "case-c", "case-d", "case-e"];

    private static ITestCase[] Cases() =>
        UniqueIds.Select(id => Mock.Of<ITestCase>(c => c.UniqueID == id)).ToArray();

    private static string[] IdsInXunitDefaultOrder(ITestCase[] cases) =>
        new DefaultTestCaseOrderer(new NullMessageSink()).OrderTestCases(cases).Select(c => c.UniqueID).ToArray();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("forward")]
    public void OrderTestCases_WhenSettingIsNotReverse_KeepsXunitDefaultOrder(string? setting)
    {
        var cases = Cases();
        var orderer = new ReverseOrderTestCaseOrderer(() => setting);

        var ordered = orderer.OrderTestCases(cases).Select(c => c.UniqueID).ToArray();

        ordered.Should().Equal(IdsInXunitDefaultOrder(cases));
    }

    [Theory]
    [InlineData("reverse")]
    [InlineData("REVERSE")]
    public void OrderTestCases_WhenSettingIsReverse_ReturnsReverseOfXunitDefaultOrder(string setting)
    {
        var cases = Cases();
        var orderer = new ReverseOrderTestCaseOrderer(() => setting);

        var ordered = orderer.OrderTestCases(cases).Select(c => c.UniqueID).ToArray();

        ordered.Should().Equal(IdsInXunitDefaultOrder(cases).Reverse());
        ordered.Should().NotEqual(IdsInXunitDefaultOrder(cases), "five cases cannot read the same both ways");
    }

    [Fact]
    public void OrderTestCases_ReadsTheSettingOnEveryCall()
    {
        var cases = Cases();
        string? setting = null;
        var orderer = new ReverseOrderTestCaseOrderer(() => setting);
        var defaultOrder = IdsInXunitDefaultOrder(cases);

        var before = orderer.OrderTestCases(cases).Select(c => c.UniqueID).ToArray();
        setting = ReverseOrderTestCaseOrderer.ReverseValue;
        var during = orderer.OrderTestCases(cases).Select(c => c.UniqueID).ToArray();

        before.Should().Equal(defaultOrder);
        during.Should().Equal(defaultOrder.Reverse());
    }

    [Fact]
    public void TestAssembly_RegistersTheOrdererForEveryTestClass()
    {
        // Without this registration the variable would select nothing and the leak check would report
        // "identical" for a reason that proves nothing.
        var registration = typeof(ReverseOrderTestCaseOrderer).Assembly
            .GetCustomAttributesData()
            .Where(a => a.AttributeType == typeof(TestCaseOrdererAttribute))
            .Select(a => (Type: (string?)a.ConstructorArguments[0].Value, Assembly: (string?)a.ConstructorArguments[1].Value))
            .ToArray();

        registration.Select(r => r.Type).Should().Contain(typeof(ReverseOrderTestCaseOrderer).FullName);

        // xUnit loads the orderer by type name from the named assembly: with a wrong assembly name it is not loaded, and the
        // reversed leg of the leak check would run in the default order.
        registration.Should().Contain(r => r.Type == typeof(ReverseOrderTestCaseOrderer).FullName
            && r.Assembly == typeof(ReverseOrderTestCaseOrderer).Assembly.GetName().Name);
    }
}
