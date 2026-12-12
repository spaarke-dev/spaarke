using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// ISS-064: a policy whose subject or related table, or a column ITS RULE names, is not in this environment's Dataverse schema is "not
/// evaluable here", not a failure of the whole nightly run. Before: the per-policy catch counted the Dataverse "attribute does not exist"
/// fault as a policy failure, every nightly run failed, <c>sprk:ontology:evaluator:last-success</c> was never written and the Worklist's
/// "Last checked" never advanced. Now that one fault, naming a table or column in the rule's own read set, is reported as unevaluable
/// (counted, logged at Warning with the policy code and reason, listed in the result JSON and metered); every other fault, INCLUDING a
/// missing column the rule does not own (a catalog display column, the due-date column), still fails the run (the must-not-fire controls),
/// so a BFF/solution skew can never file every policy as unevaluable and report a clean run with nothing evaluated.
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

    /// <summary>The overdue-To-Do policy's rule names <c>sprk_duedate</c> (its <c>when</c>), so a fault naming it is the rule's own column.</summary>
    private static Harness HarnessWithATodoPolicyThatFaults(Func<Exception> fault)
    {
        var h = new Harness().WithPathBPolicy().WithTodoPolicy();
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? fault() : null;
        return h;
    }

    private const string TodoStatusOnlyBody = """{"type":"Existence","subject":"sprk_todo","when":{"statuscode":[1,659490001]},"all":[]}""";

    [Fact]
    public async Task Run_APolicyWhoseRuleColumnIsNotInTheEnvironment_IsUnevaluable_AndTheRunStillSucceeds()
    {
        var h = HarnessWithATodoPolicyThatFaults(() => MissingColumnFault("sprk_todo", "sprk_duedate"));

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
        listed.GetProperty("reason").GetString().Should().Contain("sprk_duedate");

        h.Log.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.EventId.Id == OntologyWriterEvents.PolicyUnevaluableInEnvironment.Id
            && e.Message.Contains(TodoPolicyCode) && e.Message.Contains("sprk_duedate"));
        h.Log.Should().NotContain(e => e.EventId.Id == OntologyWriterEvents.EvaluatorPolicyFailed.Id);
        metrics.Counter("ontology.evaluator.policies_unevaluable").Should().Be(1);
        metrics.Counter("ontology.evaluator.runs", "outcome", "succeeded").Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Run_AMissingRuleColumnFaultThatArrivesWrapped_IsStillUnevaluable()
    {
        var h = HarnessWithATodoPolicyThatFaults(() =>
            new InvalidOperationException("The entity service failed.", MissingColumnFault("sprk_todo", "sprk_duedate")));

        var result = await h.RunAsync();

        result.Success.Should().BeTrue();
        result.ResultJson.Should().Contain("\"unevaluable\":1");
    }

    [Fact]
    public async Task Run_ARelatedTableOfTheRuleThatIsNotInTheEnvironment_IsUnevaluable()
    {
        // PathB's exists clause reads sprk_communication (its witnesses); a column of it the environment lacks is the rule's own.
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.FetchFaultOn = table => table == "sprk_communication" ? MissingColumnFault("sprk_communication", "sprk_triagecategory") : null;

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

        result.Success.Should().BeFalse("only a missing table/column of the rule is exempt");
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
        result.ResultJson.Should().Contain("\"policyFailures\":1").And.Contain("\"unevaluable\":0");
        h.Log.Should().Contain(e => e.Level == LogLevel.Error && e.EventId.Id == OntologyWriterEvents.EvaluatorPolicyFailed.Id);
        h.Log.Should().NotContain(e => e.EventId.Id == OntologyWriterEvents.PolicyUnevaluableInEnvironment.Id);
        metrics.Counter("ontology.evaluator.policies_unevaluable").Should().Be(0);
    }

    [Fact]
    public async Task Run_AFaultOnAnotherDataverseCode_ThatMentionsAColumn_StillFailsTheRun()
    {
        // A privilege refusal (0x80040220) that names the rule's column is not "the column does not exist".
        var h = HarnessWithATodoPolicyThatFaults(() => new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Principal user is missing prvReadsprk_todo; sprk_duedate" },
            new FaultReason("denied")));

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
    }

    [Fact]
    public async Task Run_AMissingCatalogColumn_NotInTheRule_StillFailsTheRun_AndWritesNoLastSuccess()
    {
        // The evaluator also reads the catalog's display and number columns on the subject query. A mistyped catalog field (or deploy
        // skew) is not "the policy cannot be evaluated here": it must not file every policy as unevaluable and report a clean run. The
        // fault's table name (sprk_matter) is also a column name in PathB's rule (the notExists path), the exactness case.
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.FetchFaultOn = table => table == "sprk_matter" ? MissingColumnFault("sprk_matter", "sprk_mattername") : null;

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
        result.ResultJson.Should().Contain("\"policyFailures\":1").And.Contain("\"unevaluable\":0");
        h.Log.Should().NotContain(e => e.EventId.Id == OntologyWriterEvents.PolicyUnevaluableInEnvironment.Id);
    }

    [Fact]
    public async Task Run_AMissingDueDateColumn_NotInTheRule_StillFailsTheRun_AndWritesNoLastSuccess()
    {
        // The subject query also selects the subject's due-date column (SignalWriter.DueDateColumnBySubject: sprk_duedate for a To Do).
        // This rule names only statuscode, so a fault about sprk_duedate is not the rule's own column.
        var h = new Harness();
        h.Sysadmin.AddPolicy(TodoPolicyCode, SignalWriter.LaneDo, true, TodoStatusOnlyBody, "This To Do is open.");
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_duedate") : null;

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
        result.ResultJson.Should().Contain("\"policyFailures\":1").And.Contain("\"unevaluable\":0");
    }

    [Fact]
    public async Task Run_AnUnevaluablePolicyBesideARealFailure_StillFailsTheRun()
    {
        var h = new Harness().WithPathBPolicy().WithTodoPolicy().WithMatterHit(MatterId);
        h.Org.SeedSignal($"{PolicyCode}|sprk_matter|{Lower(MatterId)}", SignalWriter.SignalStatusOpen, coreId: MatterId); // unparseable key: a real failure
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_duedate") : null;

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        result.ResultJson.Should().Contain("\"unevaluable\":1").And.Contain("\"outcome\":\"failed\"");
        (await h.Cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey)).Should().BeNull();
    }

    private static readonly (string Entity, string Column)[] TodoRuleColumns =
        { ("sprk_todo", "sprk_duedate"), ("sprk_communication", "sprk_regardingmatter") };

    [Theory]
    [InlineData("'sprk_todo' entity doesn't contain attribute with Name = 'sprk_duedate' and NameMapping = 'Logical'.", true)]
    [InlineData("Could not find a property named 'sprk_duedate' on type 'Microsoft.Dynamics.CRM.sprk_todo'.", true)]
    [InlineData("'sprk_communication' entity doesn't contain attribute with Name = 'sprk_regardingmatter'.", true)]
    [InlineData("The entity with a name = 'sprk_todo' with namemapping = 'Logical' was not found in the MetadataCache.", true)]
    [InlineData("The entity with a name = 'sprk_communication' with namemapping = 'Logical' was not found in the MetadataCache.", true)]
    [InlineData("'sprk_todo' entity doesn't contain attribute with Name = 'sprk_other'.", false)]                          // a column the rule does not own
    [InlineData("'sprk_todo' entity doesn't contain attribute with Name = 'sprk_duedatextra'.", false)]                    // a longer name
    [InlineData("The entity with a name = 'sprk_gone' with namemapping = 'Logical' was not found in the MetadataCache.", false)]
    [InlineData("The operation has timed out.", false)]
    [InlineData("Principal user is missing prvReadsprk_todo.", false)]
    [InlineData("Generic SQL error.", false)]
    public void TryClassifyMissingSchema_NamesATableOrColumnOfTheRule_AndNothingElse(string message, bool expected)
    {
        SignalEvaluator.TryClassifyMissingSchema(new InvalidOperationException(message), "sprk_todo", TodoRuleColumns, out var reason).Should().Be(expected);
        reason.Should().Be(expected ? message : string.Empty);
    }

    [Fact]
    public void TryClassifyMissingSchema_WithNoReadColumns_StillKnowsTheSubjectTable()
    {
        SignalEvaluator.TryClassifyMissingSchema(
            new InvalidOperationException("The entity with a name = 'sprk_todo' with namemapping = 'Logical' was not found in the MetadataCache."),
            "sprk_todo", null, out _).Should().BeTrue();
        SignalEvaluator.TryClassifyMissingSchema(
            new InvalidOperationException("'sprk_todo' entity doesn't contain attribute with Name = 'sprk_duedate'."), "sprk_todo", null, out _).Should().BeFalse();
    }

    [Fact]
    public void TryClassifyMissingSchema_CapsTheReason()
    {
        var message = "'sprk_todo' entity doesn't contain attribute with Name = 'sprk_duedate' " + new string('a', 1000);

        SignalEvaluator.TryClassifyMissingSchema(new InvalidOperationException(message), "sprk_todo", TodoRuleColumns, out var reason).Should().BeTrue();

        reason.Length.Should().BeLessThanOrEqualTo(SignalEvaluator.MaxUnevaluableReasonLength + 3);
    }

    [Theory]
    [InlineData("'sprk_matter' entity doesn't contain attribute with Name = 'sprk_mattername'", "sprk_matter", false)]      // the table's own name is not the column
    [InlineData("'sprk_matter' entity doesn't contain attribute with Name = 'sprk_mattername'", "sprk_mattername", true)]
    [InlineData("'sprk_matter' entity doesn't contain attribute with Name = 'sprk_matter'", "sprk_matter", true)]
    public void IsMissingColumnFault_TheNamedAttributeMustBeTheColumn_NotJustContainIt(string message, string column, bool expected) =>
        DataverseSchemaFaults.IsMissingColumnFault(new InvalidOperationException(message), column).Should().Be(expected);

    [Fact]
    public async Task ReevaluatePolicyAsync_OnAnUnevaluablePolicy_ReportsNotSuccessful()
    {
        // A publish that re-evaluates its own policy must not be told "success" when nothing could be evaluated.
        var h = new Harness().WithTodoPolicy();
        h.Sysadmin.FetchFaultOn = table => table == "sprk_todo" ? MissingColumnFault("sprk_todo", "sprk_duedate") : null;
        var policyId = h.Sysadmin.PolicyIdOf(TodoPolicyCode);

        var result = await h.Job.ReevaluatePolicyAsync(policyId);

        result.Success.Should().BeFalse();
        result.Unevaluable.Should().Be(1);
    }
}
