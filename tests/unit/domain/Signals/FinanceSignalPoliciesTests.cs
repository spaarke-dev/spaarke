using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Services.Communication; // CapturingLogger<T> (internal, same assembly)
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// ebilling-r1 task 201 fix round 1 (ontology-r1): <see cref="FinanceSignalPolicies.ReadAsync"/> is the per-request read path of the finance alert
/// reader. A policy version the validator refuses is skipped without a <c>PolicyVersionInvalid</c> log (which carries a policy id and code), without
/// the <c>ontology.policy.invalid</c> meter (the nightly job already logs and meters it), and the read logs at most ONE aggregate line, at Debug
/// or Information, never Warning or Error, with a count and no id. Maintain-class (ADR-038): pure logic over a faked entity service.
/// </summary>
[Trait("status", "new")]
public class FinanceSignalPoliciesTests
{
    private const string SpendBody = """{"type":"Threshold","subject":"sprk_matter","threshold":{"field":"sprk_totalspendtodate","operator":">=","value":1000}}""";
    private const string InvalidBody = "{ not valid json";
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private static readonly AsyncLocal<Guid> MetricScope = new();

    private static (Entity Policy, Entity Version) Policy(string code, string body, DateTime? inForceTo = null, Guid? matterId = null)
    {
        var versionId = Guid.NewGuid();
        var policy = new Entity("sprk_policy", Guid.NewGuid())
        {
            ["sprk_policycode"] = code,
            ["sprk_shortname"] = "Finance rule",
            ["sprk_enabled"] = true,
            ["statecode"] = new OptionSetValue(0),
            ["sprk_currentversion"] = new EntityReference("sprk_policyversion", versionId),
        };
        var version = new Entity("sprk_policyversion", versionId)
        {
            ["sprk_ruletype"] = new OptionSetValue((int)RuleType.Threshold),
            ["sprk_rulebody"] = body,
            ["sprk_messagetemplate"] = null,
        };
        if (inForceTo is { } end) version["sprk_inforceto"] = end;
        if (matterId is { } matter) policy["sprk_matter"] = new EntityReference("sprk_matter", matter);
        return (policy, version);
    }

    private static Mock<IGenericEntityService> World(params (Entity Policy, Entity Version)[] rows)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(
                q.EntityName == "sprk_policy" ? rows.Select(r => r.Policy).ToList() : rows.Select(r => r.Version).ToList()));
        return entities;
    }

    private static PolicyVersionValidator Validator(ILogger<PolicyVersionValidator> logger) =>
        new(new RuleBodySchemaValidator(), new PredicateCompiler(new RuleBodySchemaValidator(), new FakeTimeProvider(Now)), logger);

    private static MeterListener ListenPolicyInvalid(Guid scope, out Func<int> count)
    {
        var seen = 0;
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == OntologyWriterTelemetry.MeterName && instrument.Name == "ontology.policy.invalid")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) =>
        {
            if (MetricScope.Value == scope) Interlocked.Increment(ref seen);
        });
        listener.Start();
        count = () => Volatile.Read(ref seen);
        return listener;
    }

    [Fact(DisplayName = "201 fix 1 (F2): a refused policy version is skipped silently on the read path: no PolicyVersionInvalid log, no meter, one Debug count, no id")]
    public async Task ARefusedVersion_IsSkipped_WithoutTheValidatorsLogOrMeter_AndOneDebugLineWithoutAnId()
    {
        var good = Policy("FIN-GOOD-CODE", SpendBody);
        var bad = Policy("FIN-BAD-CODE", InvalidBody);
        var expired = Policy("FIN-OLD-CODE", SpendBody, inForceTo: Now.UtcDateTime.AddDays(-1));
        var scope = Guid.NewGuid();
        MetricScope.Value = scope;
        using var listener = ListenPolicyInvalid(scope, out var meterCount);
        var validatorLog = new CapturingLogger<PolicyVersionValidator>();
        var readLog = new CapturingLogger<FinanceSignalPoliciesTests>();

        var found = await FinanceSignalPolicies.ReadAsync(
            World(good, bad, expired).Object, Validator(validatorLog), new FakeTimeProvider(Now), readLog, CancellationToken.None);

        found.Should().NotBeNull();
        found!.Keys.Should().Equal(good.Policy.Id);
        validatorLog.Entries.Should().BeEmpty("a read never logs the validator's PolicyVersionInvalid (it carries a policy id and code)");
        meterCount().Should().Be(0, "a read never counts ontology.policy.invalid");
        var line = readLog.Entries.Should().ContainSingle("at most one aggregate line per request").Subject;
        line.Level.Should().BeOneOf(LogLevel.Debug, LogLevel.Information);
        line.Field("Skipped").Should().Be(2);
        foreach (var secret in new[] { good.Policy.Id, bad.Policy.Id, expired.Policy.Id, good.Version.Id, bad.Version.Id, expired.Version.Id })
        {
            line.Message.Should().NotContain(secret.ToString());
        }

        line.Message.Should().NotContain("FIN-");
    }

    [Fact(DisplayName = "201b: each finance policy carries its compared column, its subject entity and the matter it is limited to (null: tenant-wide)")]
    public async Task EachFinancePolicy_CarriesItsColumn_Subject_AndMatterScope()
    {
        var onMatter = Policy("FIN-MATTER-CODE", SpendBody);
        var scoped = Policy("FIN-SCOPED-CODE", SpendBody, matterId: Guid.NewGuid());
        var onProject = Policy("FIN-PROJECT-CODE", SpendBody.Replace("sprk_matter", "sprk_project"));

        var found = await FinanceSignalPolicies.ReadAsync(
            World(onMatter, scoped, onProject).Object, Validator(new CapturingLogger<PolicyVersionValidator>()),
            new FakeTimeProvider(Now), new CapturingLogger<FinanceSignalPoliciesTests>(), CancellationToken.None);

        var matterId = scoped.Policy.GetAttributeValue<EntityReference>("sprk_matter").Id;
        found.Should().NotBeNull();
        found![onMatter.Policy.Id].Should().Be(new FinanceSignalPolicies.FinancePolicy("sprk_totalspendtodate", "sprk_matter", null));
        found[scoped.Policy.Id].Should().Be(new FinanceSignalPolicies.FinancePolicy("sprk_totalspendtodate", "sprk_matter", matterId));
        found[onProject.Policy.Id].Should().Be(new FinanceSignalPolicies.FinancePolicy("sprk_totalspendtodate", "sprk_project", null));
        found[onMatter.Policy.Id].AppliesToMatter(Guid.NewGuid()).Should().BeTrue("tenant-wide, on a matter");
        found[scoped.Policy.Id].AppliesToMatter(matterId).Should().BeTrue("limited to this matter");
        found[scoped.Policy.Id].AppliesToMatter(Guid.NewGuid()).Should().BeFalse("limited to another matter");
        found[onProject.Policy.Id].AppliesToMatter(matterId).Should().BeFalse("a project Threshold never raises a Signal on a matter");
    }

    [Fact(DisplayName = "201 fix 1 (F2): nothing skipped, nothing logged")]
    public async Task NothingSkipped_LogsNothing()
    {
        var readLog = new CapturingLogger<FinanceSignalPoliciesTests>();

        var found = await FinanceSignalPolicies.ReadAsync(
            World(Policy("FIN-GOOD-CODE", SpendBody)).Object, Validator(new CapturingLogger<PolicyVersionValidator>()),
            new FakeTimeProvider(Now), readLog, CancellationToken.None);

        found.Should().HaveCount(1);
        readLog.Entries.Should().BeEmpty();
    }

    [Fact(DisplayName = "201 fix 1 (F2) control: the nightly job's entry on the same refused version still logs PolicyVersionInvalid and meters")]
    public void TheEvaluationEntry_OnTheSameRefusedVersion_StillLogsAndMeters()
    {
        var scope = Guid.NewGuid();
        MetricScope.Value = scope;
        using var listener = ListenPolicyInvalid(scope, out var meterCount);
        var log = new CapturingLogger<PolicyVersionValidator>();
        var snapshot = new PolicyVersionSnapshot(Guid.NewGuid(), "FIN-BAD-CODE", ((int)RuleType.Threshold).ToString(), InvalidBody, null);

        Validator(log).TryPrepareForEvaluation(snapshot, subjectId: null, SignalTestRun.NoBatches, out _).Should().BeFalse();

        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.EventId.Id == OntologyWriterEvents.PolicyVersionInvalid.Id);
        meterCount().Should().Be(1);
    }
}
