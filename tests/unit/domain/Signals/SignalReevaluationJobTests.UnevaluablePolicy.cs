using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// ISS-064: a policy whose subject table or a named column is not in this environment's Dataverse schema is "not evaluable here", not a
/// failure of the whole nightly run. Before: the per-policy catch counted the Dataverse "attribute does not exist" fault as a policy
/// failure, every nightly run failed, <c>sprk:ontology:evaluator:last-success</c> was never written and the Worklist's "Last checked"
/// never advanced. Now that one fault, and only it, is reported as unevaluable (counted, logged at Warning with the policy code and reason,
/// listed in the result JSON and metered); every other fault still fails the run exactly as before (the must-not-fire controls).
/// </summary>
public partial class SignalReevaluationJobTests
{
    /// <summary>The fault Dataverse answers a query that names a column its table does not have (0x80041103, QueryBuilderNoAttribute).</summary>
    private static FaultException<OrganizationServiceFault> MissingColumnFault(string table, string column)
    {
        var message = $"'{table}' entity doesn't contain attribute with Name = '{column}' and NameMapping = 'Logical'.";
        return new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80041103), Message = message }, new FaultReason(message));
    }

    private static Harness HarnessWithATodoPolicyThatFaults(Func<Exception> fault)
    {
        var h = new Harness().WithPathBPolicy().WithTodoPolicy();
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? fault() : null;
        return h;
    }

    [Fact]
    public async Task Run_APolicyWhoseColumnIsNotInTheEnvironment_IsUnevaluable_AndTheRunStillSucceeds()
    {
        var h = HarnessWithATodoPolicyThatFaults(() => MissingColumnFault("sprk_todo", "sprk_intakestage"));

        using var metrics = new MetricCapture();
        var result = await h.RunAsync();

        result.Success.Should().BeTrue("the other policies were evaluated; one the environment cannot hold does not fail the run");
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().Be(RunAt.ToString("o"));

        var json = System.Text.Json.JsonDocument.Parse(result.ResultJson!).RootElement;
        json.GetProperty("outcome").GetString().Should().Be("succeeded");
        json.GetProperty("policyFailures").GetInt32().Should().Be(0);
        json.GetProperty("unevaluable").GetInt32().Should().Be(1);
        json.GetProperty("policiesEvaluated").GetInt32().Should().Be(1, "only the policy that could be evaluated counts as evaluated");
        var listed = json.GetProperty("unevaluablePolicies").EnumerateArray().Should().ContainSingle().Subject;
        listed.GetProperty("policyCode").GetString().Should().Be(TodoPolicyCode);
        listed.GetProperty("reason").GetString().Should().Contain("sprk_intakestage");

        h.Log.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.EventId.Id == OntologyWriterEvents.PolicyUnevaluableInEnvironment.Id
            && e.Message.Contains(TodoPolicyCode) && e.Message.Contains("sprk_intakestage"));
        h.Log.Should().NotContain(e => e.EventId.Id == OntologyWriterEvents.EvaluatorPolicyFailed.Id);
        metrics.Counter("ontology.evaluator.policies_unevaluable").Should().Be(1);
        metrics.Counter("ontology.evaluator.runs", "outcome", "succeeded").Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Run_AMissingColumnFaultThatArrivesWrapped_IsStillUnevaluable()
    {
        var h = HarnessWithATodoPolicyThatFaults(() =>
            new InvalidOperationException("The entity service failed.", MissingColumnFault("sprk_todo", "sprk_intakestage")));

        var result = await h.RunAsync();

        result.Success.Should().BeTrue();
        result.ResultJson.Should().Contain("\"unevaluable\":1");
    }

    [Fact]
    public async Task Run_APolicyThatThrowsAnyOtherException_StillFailsTheRun_AndWritesNoLastSuccess()
    {
        var h = HarnessWithATodoPolicyThatFaults(() => new InvalidOperationException("Dataverse said no for some other reason."));

        using var metrics = new MetricCapture();
        var result = await h.RunAsync();

        result.Success.Should().BeFalse("only the missing table/column fault is exempt");
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
        result.ResultJson.Should().Contain("\"policyFailures\":1").And.Contain("\"unevaluable\":0");
        h.Log.Should().Contain(e => e.Level == LogLevel.Error && e.EventId.Id == OntologyWriterEvents.EvaluatorPolicyFailed.Id);
        h.Log.Should().NotContain(e => e.EventId.Id == OntologyWriterEvents.PolicyUnevaluableInEnvironment.Id);
        metrics.Counter("ontology.evaluator.policies_unevaluable").Should().Be(0);
    }

    [Fact]
    public async Task Run_AFaultOnAnotherDataverseCode_ThatMentionsAColumn_StillFailsTheRun()
    {
        // A privilege refusal (0x80040220) that names the column is not "the column does not exist".
        var h = HarnessWithATodoPolicyThatFaults(() => new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Principal user is missing prvReadsprk_todo; sprk_intakestage" },
            new FaultReason("denied")));

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
    }

    [Fact]
    public async Task Run_AnUnevaluablePolicyBesideARealFailure_StillFailsTheRun()
    {
        var h = new Harness().WithPathBPolicy().WithTodoPolicy().WithMatterHit(MatterId);
        h.Org.SeedSignal($"{PolicyCode}|sprk_matter|{Lower(MatterId)}", SignalWriter.SignalStatusOpen, coreId: MatterId); // unparseable key: a real failure
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_intakestage") : null;

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        result.ResultJson.Should().Contain("\"unevaluable\":1").And.Contain("\"outcome\":\"failed\"");
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
    }

    [Theory]
    [InlineData("'sprk_todo' entity doesn't contain attribute with Name = 'sprk_intakestage' and NameMapping = 'Logical'.", true)]
    [InlineData("Could not find a property named 'sprk_intakestage' on type 'Microsoft.Dynamics.CRM.sprk_todo'.", true)]
    [InlineData("The entity with a name = 'sprk_gone' with namemapping = 'Logical' was not found in the MetadataCache.", true)]
    [InlineData("The operation has timed out.", false)]
    [InlineData("Principal user is missing prvReadsprk_todo.", false)]
    [InlineData("Generic SQL error.", false)]
    public void TryClassifyMissingSchema_IsPreciseOnTheFaultText(string message, bool expected)
    {
        SignalReevaluationJob.TryClassifyMissingSchema(new InvalidOperationException(message), out var reason).Should().Be(expected);
        reason.Should().Be(expected ? message : string.Empty);
    }

    [Fact]
    public void TryClassifyMissingSchema_CapsTheReason()
    {
        var message = "x doesn't contain attribute " + new string('a', 1000);

        SignalReevaluationJob.TryClassifyMissingSchema(new InvalidOperationException(message), out var reason).Should().BeTrue();

        reason.Length.Should().BeLessThanOrEqualTo(SignalReevaluationJob.MaxUnevaluableReasonLength + 3);
    }

    [Fact]
    public async Task ReevaluatePolicyAsync_OnAnUnevaluablePolicy_ReportsNotSuccessful()
    {
        // A publish that re-evaluates its own policy must not be told "success" when nothing could be evaluated.
        var h = new Harness().WithTodoPolicy();
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_intakestage") : null;
        var policyId = h.Sysadmin.PolicyIdOf(TodoPolicyCode);

        var result = await h.Job.ReevaluatePolicyAsync(policyId);

        result.Success.Should().BeFalse();
    }
}
