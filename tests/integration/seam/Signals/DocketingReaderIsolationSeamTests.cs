using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Billing;
using Sprk.Bff.Api.Telemetry;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Seam.Signals;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (U-06 Q7, <c>projects/spaarke-rules-engine-r1/notes/policy-store-fit.md</c> 5-6): Docketing rows in the
/// shared policy store (the Official release-manifest <c>sprk_ruleset</c> row and the <c>DK-SETTINGS</c> policy) never reach a Signals,
/// Ontology or Billing reader. No reader code changed: each already filters by domain in its query and re-checks each row. These tests
/// seed Docketing rows and prove both layers; each fails when its filter is removed (seeding proofs in the task 302 notes).
/// </summary>
/// <remarks>
/// <para><b>Where each reader of the 009 inventory is proved</b> (files beside this one, partial parts of the reader's own test harness, so
/// no harness is duplicated): S1 in <see cref="PolicyDomainAllowlistSeamTests"/> (its DOCK-001 row); S2, S5 and S7 in
/// <c>tests/unit/domain/Signals/SignalReevaluationJobTests.BillingDomain.cs</c> (existing Docketing cases) and S3 in
/// <c>SignalReevaluationJobTests.DocketingIsolation.cs</c>; O1 / O3 in <c>tests/integration/auth/Ontology/OntologyAdminRulesServiceTests.cs</c>
/// (existing Docketing cases); B1 <c>BillingFactLoaderTests.DocketingIsolation.cs</c>; B2 <c>ProcedureResolverTests.DocketingIsolation.cs</c>;
/// B4 <c>RuleSetServiceTests.DocketingIsolation.cs</c>; B6 here; B8 <c>ProcedureAssignmentServiceTests.DocketingIsolation.cs</c>.</para>
/// <para>Doubles only the Dataverse boundary. The mocks return every seeded row whatever the query, so the per-row re-check is what the
/// result asserts, and the captured query proves the server-side filter.</para>
/// </remarks>
public sealed class DocketingReaderIsolationSeamTests
{
    private const int Docketing = RuleDomains.PolicyDomainDocketing;
    private const int ScopeOfficial = 100000004;

    private static DataverseEntity Row(string table, object? domain, params (string Column, object Value)[] columns)
    {
        var e = new DataverseEntity(table, Guid.NewGuid());
        if (domain is not null) e[RuleDomains.PolicyDomainColumn] = domain;
        foreach (var (column, value) in columns) e[column] = value;
        return e;
    }

    /// <summary>The Official release-manifest row and the settings policy, as the engine will write them.</summary>
    private static DataverseEntity DocketingReleaseRow() =>
        Row("sprk_ruleset", new OptionSetValue(Docketing), ("sprk_scope", new OptionSetValue(ScopeOfficial)), ("statuscode", new OptionSetValue(659490000)));

    private static DataverseEntity DocketingSettingsPolicy() =>
        Row("sprk_policy", new OptionSetValue(Docketing), ("sprk_policycode", "DK-SETTINGS"), ("sprk_enabled", true), ("statecode", new OptionSetValue(0)));

    // ── The shared helpers every reader calls ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void EveryOntologyAndBillingRowCheck_RefusesADocketingRow()
    {
        foreach (var row in new[] { DocketingReleaseRow(), DocketingSettingsPolicy() })
        {
            RuleDomains.IsOntologyPolicy(row).Should().BeFalse("the Ontology allowlist is null or Ontology only");
            RuleDomains.IsBillingRow(row).Should().BeFalse("a billing reader takes exactly Billing");
            RuleDomains.IsClosableOnRetirement(row).Should().BeFalse("a Docketing policy's retirement closes no Signal");
        }
    }

    [Fact]
    public void TheOntologyAllowlistAndTheBillingFilter_NeverAdmitTheDocketingValue()
    {
        var ontology = new QueryExpression("sprk_policy");
        RuleDomains.AddOntologyPolicyAllowlist(ontology);
        ontology.Criteria.Filters.Single().Conditions.SelectMany(c => c.Values).Should().NotContain(Docketing);

        var billing = new QueryExpression("sprk_ruleset");
        RuleDomains.AddBillingFilter(billing);
        billing.Criteria.Conditions.Should().ContainSingle()
            .Which.Values.Should().Equal(RuleDomains.PolicyDomainBilling);
    }

    [Fact]
    public void TheEngineDomainFilter_IsATopLevelEquality_AndItsRowCheckFailsClosed()
    {
        var query = new QueryExpression("sprk_ruleset");
        RuleDomains.AddDomainFilter(query, Docketing);
        var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
        (condition.AttributeName, condition.Operator).Should().Be((RuleDomains.PolicyDomainColumn, ConditionOperator.Equal));
        condition.Values.Should().Equal(Docketing);
        query.Criteria.FilterOperator.Should().Be(LogicalOperator.And);

        RuleDomains.IsDomainRow(DocketingReleaseRow(), Docketing).Should().BeTrue();
        RuleDomains.IsDomainRow(Row("sprk_ruleset", null), Docketing).Should().BeFalse("empty is Ontology");
        RuleDomains.IsDomainRow(Row("sprk_ruleset", new OptionSetValue(RuleDomains.PolicyDomainBilling)), Docketing).Should().BeFalse();
        RuleDomains.IsDomainRow(Row("sprk_ruleset", new OptionSetValue(RuleDomains.PolicyDomainOntology)), Docketing).Should().BeFalse();
        RuleDomains.IsDomainRow(Row("sprk_ruleset", Docketing), Docketing).Should().BeFalse("a raw int, not an OptionSetValue, is not trusted");
    }

    [Fact]
    public void TheEngineDomainHelpers_RefuseTheOntologyDomain_WhoseEmptyValueEqualityWouldDrop()
    {
        // Must fire: equality on Ontology would skip every empty-domain (= Ontology) policy, so the helpers refuse it outright.
        var query = new QueryExpression("sprk_policy");
        FluentActions.Invoking(() => RuleDomains.AddDomainFilter(query, RuleDomains.PolicyDomainOntology))
            .Should().Throw<ArgumentOutOfRangeException>();
        query.Criteria.Conditions.Should().BeEmpty();
        FluentActions.Invoking(() => RuleDomains.IsDomainRow(Row("sprk_policy", null), RuleDomains.PolicyDomainOntology))
            .Should().Throw<ArgumentOutOfRangeException>();

        // Must not fire: Billing and Docketing still filter by equality.
        FluentActions.Invoking(() => RuleDomains.AddDomainFilter(new QueryExpression("sprk_ruleset"), RuleDomains.PolicyDomainBilling))
            .Should().NotThrow();
        RuleDomains.IsDomainRow(Row("sprk_ruleset", new OptionSetValue(RuleDomains.PolicyDomainBilling)), RuleDomains.PolicyDomainBilling)
            .Should().BeTrue();
    }

    // ── The DocketingSettings rule type is never authorable or evaluable through the Ontology or Billing validation ────────────────

    [Theory]
    [InlineData(null, OntologyWriterFailureReason.RuleTypeUnsupported)]
    [InlineData(RuleDomain.Ontology, OntologyWriterFailureReason.RuleTypeWrongDomain)]
    [InlineData(RuleDomain.Billing, OntologyWriterFailureReason.RuleTypeWrongDomain)]
    [InlineData(RuleDomain.Docketing, OntologyWriterFailureReason.RuleTypeUnsupported)]
    public void DocketingSettings_IsRefusedOnEverySaveAndAuthoringPath(RuleDomain? expectedDomain, string reason)
    {
        var schema = new RuleBodySchemaValidator();
        var validator = new PolicyVersionValidator(schema, new PredicateCompiler(schema, TimeProvider.System), NullLogger<PolicyVersionValidator>.Instance);

        var save = validator.ValidateForSave(nameof(RuleType.DocketingSettings), "{}", "x", expectedDomain);
        (save.IsValid, save.Reason).Should().Be((false, reason));

        var authoring = validator.ValidateForAuthoring(nameof(RuleType.DocketingSettings), "{}", "x").Validation;
        (authoring.IsValid, authoring.Reason).Should().Be((false, OntologyWriterFailureReason.RuleTypeWrongDomain));
    }

    // ── B6: the billing system-policy read of the submission after-steps ──────────────────────────────────────────

    [Fact]
    public async Task B6_SystemPolicyRead_NeverTakesADocketingPolicyThatHoldsTheSystemCode()
    {
        // Adversarial: a Docketing row carrying the billing system code (the alternate key makes it impossible beside the real one,
        // so here it is the only one). The read must answer "missing", never the Docketing row.
        QueryExpression? captured = null;
        var entity = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entity
            .Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_policy"), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => captured = q)
            .ReturnsAsync(new EntityCollection(new List<DataverseEntity>
            {
                Row("sprk_policy", new OptionSetValue(Docketing), ("sprk_policycode", BillingRuleCatalogue.SystemPolicyCode), ("sprk_enabled", true),
                    ("statecode", new OptionSetValue(0))),
            }));

        var (rule, state) = await InvoiceSubmissionAfterSteps.ReadSystemPolicyAsync(entity.Object, new DateOnly(2026, 4, 2), CancellationToken.None);

        rule.Should().BeNull();
        state.Should().Be("missing");
        captured!.Criteria.Conditions.Should().Contain(c => c.AttributeName == RuleDomains.PolicyDomainColumn
            && c.Operator == ConditionOperator.Equal && c.Values.Count == 1 && (int)c.Values[0] == RuleDomains.PolicyDomainBilling);
    }
}
