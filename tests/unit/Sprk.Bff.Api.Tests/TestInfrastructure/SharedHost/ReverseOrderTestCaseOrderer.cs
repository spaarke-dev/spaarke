// TEST-INFRASTRUCTURE LEAK CHECK — reverses the order of the test cases inside each test class on request.
//
// WHY (bff-test-host-sharing-r1, FR-08): when a test class shares one host between its tests, a test that
// leaves state behind (a cache entry, a mock setup, an idempotency mark) can make a later test pass or fail
// by accident. Run the class in its default order and in the opposite order: a test that depends on the
// ones before it gives a different result. scripts/quality/Invoke-TestLeakCheck.ps1 runs a class normally,
// reversed and each test alone, and compares the three; the nightly flake hunt uses the reversed leg for the
// whole suite.
//
// HOW: set SPRK_TEST_ORDER=reverse before `dotnet test`. Any other value, or none, keeps xUnit's own order.
//   SPRK_TEST_ORDER=reverse dotnet test ...        (bash)
//   $env:SPRK_TEST_ORDER = 'reverse'; dotnet test  (PowerShell)
// The orderer is registered for the whole assembly (the attribute below), so no test class changes.
//
// Unset (the default, and in CI's normal legs), the orderer hands every call to xUnit's DefaultTestCaseOrderer,
// so the order is exactly what it was before this file existed. It reads the variable of its own process and
// shares nothing with other runs or sessions.

using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestCaseOrderer(
    "Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost.ReverseOrderTestCaseOrderer",
    "Sprk.Bff.Api.Tests")]

namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// Orders the test cases of a test class like xUnit does by default, or in the reverse of that order when
/// <see cref="EnvVar"/> is <see cref="ReverseValue"/>. Used only to look for state that leaks between tests.
/// </summary>
public sealed class ReverseOrderTestCaseOrderer : ITestCaseOrderer
{
    /// <summary>The environment variable that selects the order.</summary>
    public const string EnvVar = "SPRK_TEST_ORDER";

    /// <summary>The value of <see cref="EnvVar"/> that reverses the order (compared without regard to case).</summary>
    public const string ReverseValue = "reverse";

    private readonly Func<string?> _readSetting;
    private readonly ITestCaseOrderer _default = new DefaultTestCaseOrderer(new NullMessageSink());

    /// <summary>Used by xUnit: reads <see cref="EnvVar"/> on every call.</summary>
    public ReverseOrderTestCaseOrderer()
        : this(() => Environment.GetEnvironmentVariable(EnvVar))
    {
    }

    /// <summary>Lets a control test choose the setting without touching the process environment.</summary>
    internal ReverseOrderTestCaseOrderer(Func<string?> readSetting)
    {
        _readSetting = readSetting;
    }

    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases)
        where TTestCase : ITestCase
    {
        var inDefaultOrder = _default.OrderTestCases(testCases);

        return string.Equals(_readSetting(), ReverseValue, StringComparison.OrdinalIgnoreCase)
            ? inDefaultOrder.Reverse()
            : inDefaultOrder;
    }
}
