// CONTROLS for the test-host ledger (TestHostStartLedger.cs), bff-test-host-sharing-r1 task 008 fix round 1.
//
// Like TestHostReleaseTests, these are controls over test INFRASTRUCTURE, not over product behaviour, so
// they sit beside the ledger rather than under one of the ADR-038 KEEP paths.
//
// Why they exist: xUnit runs a test class's constructor (and InitializeAsync) before it calls
// BeforeAfterTestAttribute.Before, so a host built in a test-class constructor starts with no test named.
// The ledger therefore names the test on the host's STOP line too (the class is disposed after the test),
// and Compare-TestHostBudget.ps1 charges such a host to that class. That only works if After() leaves the
// test's name in place. Whether the ledger is on is passed to the marker directly, so no test changes the
// process environment (which every test in the run shares). Each test starts from "no test named" and puts
// back what the real marker set, so the controls also pass in a run with SPRK_TEST_HOST_LEDGER set.

using System.Globalization;
using System.Reflection;
using FluentAssertions;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

public sealed class TestHostStartLedgerTests
{
    private static readonly MethodInfo First = typeof(TestHostStartLedgerTests).GetMethod(nameof(After_KeepsTheTestNamedForTheTestClassDispose))!;
    private static readonly MethodInfo Second = typeof(TestHostStartLedgerTests).GetMethod(nameof(Before_ReplacesThePreviousTestsName))!;

    [Fact]
    public void After_KeepsTheTestNamedForTheTestClassDispose()
    {
        WithNoTestNamed(() =>
        {
            var marker = new TestHostStartLedgerTestMarker(() => true);
            marker.Before(First);
            marker.After(First);

            // The test class (and a host its constructor built) is disposed after After(): its stop line must still name the test.
            TestHostStartLedger.RunningTest().Should().Be($"{typeof(TestHostStartLedgerTests).FullName}\t{First.Name}");
        });
    }

    [Fact]
    public void Before_ReplacesThePreviousTestsName()
    {
        WithNoTestNamed(() =>
        {
            var marker = new TestHostStartLedgerTestMarker(() => true);
            marker.Before(First);
            marker.After(First);
            marker.Before(Second);

            TestHostStartLedger.RunningTest().Should().Be($"{typeof(TestHostStartLedgerTests).FullName}\t{Second.Name}");
        });
    }

    [Fact]
    public void Before_WhenTheLedgerIsOff_NamesNothing()
    {
        WithNoTestNamed(() =>
        {
            new TestHostStartLedgerTestMarker(() => false).Before(First);

            TestHostStartLedger.RunningTest().Should().Be("-\t-");
        });
    }

    [Fact]
    public void StopLine_NamesTheTestRunningWhenTheHostWasDisposed()
    {
        var utc = new DateTime(2026, 12, 9, 14, 48, 16, DateTimeKind.Utc);

        var columns = TestHostStartLedger.StopLine(7, utc, 3, "Ns.ClassTests\tMethod_A").Split('\t');

        columns.Should().Equal("stop", "7", utc.ToString("O", CultureInfo.InvariantCulture), "3", "Ns.ClassTests", "Method_A");
    }

    [Fact]
    public void StopLine_OutsideATest_SaysDashForClassAndMethod()
    {
        WithNoTestNamed(() =>
        {
            var columns = TestHostStartLedger.StopLine(1, DateTime.UtcNow, 0, TestHostStartLedger.RunningTest()).Split('\t');

            columns.Should().HaveCount(6);
            columns[4].Should().Be("-");
            columns[5].Should().Be("-");
        });
    }

    // A WebApplicationFactory<Program> host's services are disposed by whichever comes first: the factory's Dispose (the
    // test's flow) or Program's own app.Run() thread (the flow the host was built in: a constructor's, with no test named).
    // So the stop line takes the test from the moment the host was told to stop, which happens in the disposing test's flow.
    [Fact]
    public void StopLine_NamesTheTestThatStoppedTheHost_EvenWhenDisposedInAnotherFlow()
    {
        WithNoTestNamed(() =>
        {
            var record = new TestHostStartLedger.HostRecord(0);
            TestHostStartLedgerTestMarker.Current.Value = "Ns.ClassTests\tMethod_A";
            record.OnStopping();

            TestHostStartLedgerTestMarker.Current.Value = null; // the disposing thread carries no test
            record.TestAtStop.Should().Be("Ns.ClassTests\tMethod_A");
        });
    }

    [Fact]
    public void StopLine_KeepsTheFirstStop_AndWithoutOneNamesTheTestRunningAtDispose()
    {
        WithNoTestNamed(() =>
        {
            var stopped = new TestHostStartLedger.HostRecord(0);
            stopped.OnStopping(); // stopped outside every test (a class fixture's host)
            TestHostStartLedgerTestMarker.Current.Value = "Ns.ClassTests\tMethod_B";
            stopped.OnStopping(); // a second stop request changes nothing
            stopped.TestAtStop.Should().Be("-\t-");

            var neverStopped = new TestHostStartLedger.HostRecord(0);
            neverStopped.TestAtStop.Should().Be("Ns.ClassTests\tMethod_B");
        });
    }

    private static void WithNoTestNamed(Action body)
    {
        var saved = TestHostStartLedgerTestMarker.Current.Value;
        TestHostStartLedgerTestMarker.Current.Value = null;
        try
        {
            body();
        }
        finally
        {
            TestHostStartLedgerTestMarker.Current.Value = saved;
        }
    }
}
