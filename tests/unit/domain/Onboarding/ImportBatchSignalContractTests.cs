using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Contracts.Onboarding;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Onboarding.ImportBatchSignalTestData;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// The batch signal contract (spaarke-data-onboarding-r1 task 063, FR-18, NFR-07, ADR-004): the envelope has exactly the Job Contract
/// fields, the payload has exactly the allowlisted ids-only fields (v1, agreed with rules-engine-r1 2026-12-11), the key and job id are
/// deterministic, and <c>Validate</c> refuses what must never travel (a field outside the allowlist, a string over 64 characters, a bad
/// correlation id, a body over 4 KB), each with its own stable code. Pure: no I/O.
///
/// <para>Extension rule (task 056): a new payload field is one property, one <c>PayloadFields</c> entry and one <c>PayloadRules</c> entry;
/// the tests below enumerate all three and the built JSON, so a field added to one and not the others fails here.</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038: pure contract logic).
/// </summary>
public class ImportBatchSignalContractTests
{
    // Written out here, apart from the contract, so a seeded extra field in the contract's own list fails.
    private static readonly string[] ExpectedEnvelope =
        ["jobId", "jobType", "subjectId", "correlationId", "idempotencyKey", "attempt", "maxAttempts", "payload", "createdAt"];

    private static readonly string[] ExpectedPayload =
        ["contractVersion", "batchId", "customerId", "cutoverDate", "signalType", "triggerPolicyHash", "releaseId"];

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>The names of the public instance properties of <paramref name="type"/>, camelCased, that are not in <paramref name="allowlist"/>. The guard the contract test applies to the payload record.</summary>
    internal static List<string> PropertiesOutsideAllowlist(Type type, IReadOnlyCollection<string> allowlist) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => Camel(p.Name))
            .Where(n => !allowlist.Contains(n, StringComparer.Ordinal))
            .ToList();

    // ---- FR-18: exactly the fields -------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Types), MemberType = typeof(ImportBatchSignalTestData))]
    public void Envelope_PassesValidate_AndHasExactlyTheJobContractFields_AndAnIdsOnlyPayload(int typeValue)
    {
        var type = Type(typeValue);
        var json = EnvelopeFor(type).ToJson();

        ImportBatchSignalContract.Validate(json).IsValid.Should().BeTrue();

        var root = Parse(json);
        root.Select(p => p.Key).Should().Equal(ExpectedEnvelope, "the nine ADR-004 fields, in order, and nothing else");
        root["payload"]!.AsObject().Select(p => p.Key).Should().Equal(
            ExpectedPayload.Where(f => f != "releaseId"), "without a release the payload is the six required fields");
        root["subjectId"]!.GetValue<string>().Should().Be(BatchId.ToString("D"), "the subject is the batch id");
        root["payload"]!["signalType"]!.GetValue<string>().Should().Be(ImportBatchSignalContract.SignalTypeName(type));
        root["payload"]!["cutoverDate"]!.GetValue<string>().Should().Be("2027-01-15");
        root["payload"]!["triggerPolicyHash"]!.GetValue<string>().Should().Be(PolicyHash);
    }

    [Theory]
    [MemberData(nameof(Types), MemberType = typeof(ImportBatchSignalTestData))]
    public void Payload_WithAReleaseId_HasAllSevenFields(int typeValue)
    {
        var type = Type(typeValue);
        var json = EnvelopeFor(type, releaseId: "rel-2026.12-01").ToJson();

        ImportBatchSignalContract.Validate(json).IsValid.Should().BeTrue();
        Parse(json)["payload"]!.AsObject().Select(p => p.Key).Should().Equal(ExpectedPayload);
    }

    [Fact]
    public void TheJobContractFieldNames_AreTheEnvelopeFields()
    {
        // The BFF's JobContract serialises these nine plus the computed IsAtMaxAttempts (the optional field the contract accepts).
        var jobContract = typeof(JobContract).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)
            .Select(p => Camel(p.Name))
            .ToList();

        jobContract.Should().BeEquivalentTo(ExpectedEnvelope.Append(ImportBatchSignalContract.OptionalEnvelopeField));
        ImportBatchSignalContract.EnvelopeFields.Should().Equal(ExpectedEnvelope);
        ImportBatchSignalContract.MaxAttempts.Should().Be(JobContract.MaxDeliveryCount);
    }

    // ---- FR-18 no row data: the allowlist is the guard ---------------------------------------------------------------

    [Fact]
    public void PayloadFields_PayloadProperties_AndRules_AreTheSameSeven()
    {
        ImportBatchSignalContract.PayloadFields.Should().Equal(ExpectedPayload);
        typeof(ImportBatchSignalPayload).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.DeclaringType == typeof(ImportBatchSignalPayload) && p.Name != "EqualityContract")
            .Select(p => Camel(p.Name)).Should().BeEquivalentTo(ExpectedPayload, "one property per allowlisted field, no more");
        ImportBatchSignalContract.PayloadRules.Keys.Should().BeEquivalentTo(ExpectedPayload, "one rule per allowlisted field");
    }

    [Fact]
    public void EveryPayloadField_IsAnId_Hash_Version_Date_OrTheClosedSignalSet()
    {
        var kinds = ImportBatchSignalContract.PayloadRules.ToDictionary(r => r.Key, r => r.Value.Kind);

        kinds.Where(k => k.Value == PayloadFieldKind.Code).Select(k => k.Key).Should().Equal(new[] { "signalType" }, "the only closed-set field");
        kinds["contractVersion"].Should().Be(PayloadFieldKind.Version);
        kinds["cutoverDate"].Should().Be(PayloadFieldKind.Date);
        kinds["triggerPolicyHash"].Should().Be(PayloadFieldKind.Hash);
        new[] { "batchId", "customerId", "releaseId" }.Should().OnlyContain(f => kinds[f] == PayloadFieldKind.Id);
        ImportBatchSignalContract.PayloadRules.Where(r => r.Value.Required).Select(r => r.Key).Should().NotContain("releaseId");
    }

    private sealed record SeededPayloadWithRowData(int ContractVersion, Guid BatchId, string MatterName);

    [Fact]
    public void Guard_Fires_OnAPayloadPropertyOutsideTheAllowlist_AndNotOnTheRealPayload()
    {
        PropertiesOutsideAllowlist(typeof(SeededPayloadWithRowData), ImportBatchSignalContract.PayloadFields)
            .Should().Equal("matterName"); // must fire: a property that could carry row data

        PropertiesOutsideAllowlist(typeof(ImportBatchSignalPayload), ImportBatchSignalContract.PayloadFields)
            .Should().BeEmpty(); // must not fire: the real payload
    }

    // ---- Validate: each refusal has its own code -----------------------------------------------------------------

    public static IEnumerable<object[]> Refusals()
    {
        yield return Case("an envelope field outside the allowlist", ImportBatchSignalContract.Codes.UnknownField, r => r["matterName"] = "Smith v Jones");
        yield return Case("a payload field outside the allowlist (row data)", ImportBatchSignalContract.Codes.PayloadUnknownField, r => r["payload"]!["rowCount"] = 5);
        yield return Case("a payload field carrying a record id", ImportBatchSignalContract.Codes.PayloadUnknownField, r => r["payload"]!["rightIds"] = new JsonArray("a", "b"));
        yield return Case("a string over 64 characters", ImportBatchSignalContract.Codes.StringTooLong, r => r["payload"]!["customerId"] = new string('a', 65));
        yield return Case("a long release id", ImportBatchSignalContract.Codes.StringTooLong, r => r["payload"]!["releaseId"] = new string('r', 65));
        yield return Case("a long envelope string", ImportBatchSignalContract.Codes.StringTooLong, r => r["jobType"] = new string('j', 65));
        yield return Case("a correlation id with a space", ImportBatchSignalContract.Codes.BadCorrelationId, r => r["correlationId"] = "has space");
        yield return Case("a correlation id over 128 characters", ImportBatchSignalContract.Codes.BadCorrelationId, r => r["correlationId"] = new string('c', 129));
        yield return Case("a correlation id with text", ImportBatchSignalContract.Codes.BadCorrelationId, r => r["correlationId"] = "Smith v. Jones");
        yield return Case("a missing envelope field", ImportBatchSignalContract.Codes.MissingField, r => r.Remove("createdAt"));
        yield return Case("a missing payload field", ImportBatchSignalContract.Codes.PayloadMissingField, r => r["payload"]!.AsObject().Remove("triggerPolicyHash"));
        yield return Case("a wrong envelope type", ImportBatchSignalContract.Codes.WrongType, r => r["attempt"] = "1");
        yield return Case("a wrong payload type", ImportBatchSignalContract.Codes.PayloadWrongType, r => r["payload"]!["contractVersion"] = "1");
        yield return Case("a null release id", ImportBatchSignalContract.Codes.PayloadWrongType, r => r["payload"]!["releaseId"] = null);
        yield return Case("an unknown contract version", ImportBatchSignalContract.Codes.BadContractVersion, r => r["payload"]!["contractVersion"] = 2);
        yield return Case("an unknown signal type", ImportBatchSignalContract.Codes.BadSignalType, r => r["payload"]!["signalType"] = "Archived");
        yield return Case("a signal type in the wrong case", ImportBatchSignalContract.Codes.BadSignalType, r => r["payload"]!["signalType"] = "loaded");
        yield return Case("a batch id that is not a guid", ImportBatchSignalContract.Codes.BadBatchId, r => r["payload"]!["batchId"] = "not-a-guid");
        yield return Case("a batch id in the N format", ImportBatchSignalContract.Codes.BadBatchId, r => r["payload"]!["batchId"] = BatchId.ToString("N"));
        yield return Case("a customer id with a label", ImportBatchSignalContract.Codes.BadCustomerId, r => r["payload"]!["customerId"] = "Acme Corp");
        yield return Case("a cutover date with a time", ImportBatchSignalContract.Codes.BadCutoverDate, r => r["payload"]!["cutoverDate"] = "2027-01-15T00:00:00Z");
        yield return Case("a hash that is not 64 hex", ImportBatchSignalContract.Codes.BadTriggerPolicyHash, r => r["payload"]!["triggerPolicyHash"] = "abc");
        yield return Case("an upper-case hash", ImportBatchSignalContract.Codes.BadTriggerPolicyHash, r => r["payload"]!["triggerPolicyHash"] = PolicyHash.ToUpperInvariant());
        // review F2: a "$" anchor also matches before a final newline; every field's pattern ends with "\z", so a trailing newline is refused.
        yield return Case("a correlation id with a trailing newline", ImportBatchSignalContract.Codes.BadCorrelationId, r => r["correlationId"] = "corr-063\n");
        yield return Case("a customer id with a trailing newline", ImportBatchSignalContract.Codes.BadCustomerId, r => r["payload"]!["customerId"] = CustomerId + "\n");
        // The hash's newline case is TryPrepare's (below): 64 hex plus a newline is 65 characters, which Validate's 64-character cap refuses first.
        yield return Case("a release id with a trailing newline", ImportBatchSignalContract.Codes.BadReleaseId, r => r["payload"]!["releaseId"] = "rel-1\n");
        yield return Case("a release id with text", ImportBatchSignalContract.Codes.BadReleaseId, r => r["payload"]!["releaseId"] = "release for Smith");
        yield return Case("a job type of another signal", ImportBatchSignalContract.Codes.JobTypeMismatch, r => r["jobType"] = "ImportBatchReleased");
        yield return Case("a subject that is not the batch", ImportBatchSignalContract.Codes.SubjectMismatch, r => r["subjectId"] = Guid.NewGuid().ToString("D"));
        yield return Case("a key of another signal", ImportBatchSignalContract.Codes.KeyMismatch, r => r["idempotencyKey"] = ImportBatchSignalContract.KeyFor(BatchId, ImportBatchSignalType.Released));
        yield return Case("a job id that is not the key's", ImportBatchSignalContract.Codes.JobIdMismatch, r => r["jobId"] = Guid.NewGuid().ToString("D"));
        yield return Case("a job id that is not a guid", ImportBatchSignalContract.Codes.BadJobId, r => r["jobId"] = "job-1");
        yield return Case("attempt above maxAttempts", ImportBatchSignalContract.Codes.BadAttempt, r => r["attempt"] = 6);
        yield return Case("attempt zero", ImportBatchSignalContract.Codes.BadAttempt, r => r["attempt"] = 0);
        yield return Case("createdAt that is not a time", ImportBatchSignalContract.Codes.BadCreatedAt, r => r["createdAt"] = "yesterday");
    }

    private static object[] Case(string name, string code, Action<JsonObject> mutate) => [name, code, mutate];

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Validate_Refuses_EachCaseWithItsOwnCode(string name, string code, Action<JsonObject> mutate)
    {
        _ = name;
        var root = Parse(EnvelopeFor(ImportBatchSignalType.Loaded, releaseId: "rel-1").ToJson());
        mutate(root);

        var result = ImportBatchSignalContract.Validate(root.ToJsonString());

        result.IsValid.Should().BeFalse();
        result.Code.Should().Be(code);
    }

    [Fact]
    public void Validate_Refuses_ABodyOver4Kb_BeforeParsingIt()
    {
        var padded = Parse(EnvelopeFor(ImportBatchSignalType.Loaded).ToJson());
        padded["note"] = new string('x', ImportBatchSignalContract.MaxBodyBytes);

        var result = ImportBatchSignalContract.Validate(padded.ToJsonString());

        result.Code.Should().Be(ImportBatchSignalContract.Codes.BodyTooLarge, "the size is checked first, so an oversized body is never parsed");
        ImportBatchSignalContract.Validate(new string('{', ImportBatchSignalContract.MaxBodyBytes + 1)).Code
            .Should().Be(ImportBatchSignalContract.Codes.BodyTooLarge);
    }

    [Theory]
    [InlineData("", ImportBatchSignalContract.Codes.NotJson)]
    [InlineData("not json", ImportBatchSignalContract.Codes.NotJson)]
    [InlineData("[1,2]", ImportBatchSignalContract.Codes.NotObject)]
    [InlineData("\"text\"", ImportBatchSignalContract.Codes.NotObject)]
    public void Validate_Refuses_ABodyThatIsNotOneJsonObject(string body, string code)
    {
        ImportBatchSignalContract.Validate(body).Code.Should().Be(code);
    }

    [Fact]
    public void Validate_Refuses_ADuplicatedField()
    {
        var json = EnvelopeFor(ImportBatchSignalType.Loaded).ToJson().Replace("\"attempt\":1,", "\"attempt\":1,\"attempt\":1,", StringComparison.Ordinal);

        ImportBatchSignalContract.Validate(json).Code.Should().Be(ImportBatchSignalContract.Codes.DuplicateField);
    }

    [Fact]
    public void Validate_Accepts_TheOptionalIsAtMaxAttempts_ButOnlyAsABool()
    {
        var root = Parse(EnvelopeFor(ImportBatchSignalType.Loaded).ToJson());
        root["isAtMaxAttempts"] = false;
        ImportBatchSignalContract.Validate(root.ToJsonString()).IsValid.Should().BeTrue("JobSubmissionService serialises the JobContract's computed property");

        root["isAtMaxAttempts"] = "no";
        ImportBatchSignalContract.Validate(root.ToJsonString()).Code.Should().Be(ImportBatchSignalContract.Codes.WrongType);
    }

    [Fact]
    public void Validate_NeverEchoesAValueFromTheMessage()
    {
        var root = Parse(EnvelopeFor(ImportBatchSignalType.Loaded).ToJson());
        root["payload"]!["customerId"] = "SECRET-CUSTOMER-TEXT";

        var result = ImportBatchSignalContract.Validate(root.ToJsonString());

        result.Code.Should().NotContain("SECRET");
        ImportBatchSignalContract.Codes.BadCustomerId.Should().MatchRegex("^ONBOARDING_SIGNAL_[A-Z_]+$");
    }

    // ---- key, job id, determinism ---------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Types), MemberType = typeof(ImportBatchSignalTestData))]
    public void TheSameSignalBuiltTwice_HasTheSameJobIdKeyAndBody(int typeValue)
    {
        var type = Type(typeValue);
        var first = EnvelopeFor(type);
        var second = EnvelopeFor(type);

        second.JobId.Should().Be(first.JobId);
        second.IdempotencyKey.Should().Be(first.IdempotencyKey);
        second.ToJson().Should().Be(first.ToJson());
        first.IdempotencyKey.Length.Should().BeLessThanOrEqualTo(64);
        first.IdempotencyKey.Should().Be($"onb-sig:{BatchId:N}:{ImportBatchSignalContract.SignalTypeName(type).ToLowerInvariant()}");
        first.JobType.Should().Be("ImportBatch" + ImportBatchSignalContract.SignalTypeName(type));
    }

    [Fact]
    public void Keys_AndJobIds_DifferByTypeAndByBatch_AndTheLongestKeyFits64()
    {
        var keys = AllTypes.Select(t => ImportBatchSignalContract.KeyFor(BatchId, t)).ToList();
        keys.Should().OnlyHaveUniqueItems();
        AllTypes.Select(t => ImportBatchSignalContract.JobIdFor(ImportBatchSignalContract.KeyFor(BatchId, t))).Should().OnlyHaveUniqueItems();
        ImportBatchSignalContract.KeyFor(Guid.NewGuid(), ImportBatchSignalType.RolledBack).Length.Should().BeLessThanOrEqualTo(64);
        ImportBatchSignalContract.KeyFor(Guid.NewGuid(), ImportBatchSignalType.RolledBack).Should().HaveLength(51);
        FluentActions.Invoking(() => ImportBatchSignalContract.KeyFor(Guid.Empty, ImportBatchSignalType.Loaded)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheClaimHelper_BuildsTheSameKeyAsTheContract()
    {
        // Spaarke.Dataverse cannot reference the linked contract, so this pin is what keeps the sender's key and the consumer's claim equal.
        foreach (var type in AllTypes)
        {
            ImportBatchSignalClaim.KeyFor(BatchId, ImportBatchSignalContract.SignalTypeName(type)).Should().Be(ImportBatchSignalContract.KeyFor(BatchId, type));
        }

        ImportBatchSignalClaim.SignalTypes.Should().BeEquivalentTo(AllTypes.Select(ImportBatchSignalContract.SignalTypeName));
        ImportBatchSignalClaim.KeyPrefix.Should().Be(ImportBatchSignalContract.KeyPrefix);
    }

    // ---- status first (ADR-017) and the other refusals of TryPrepare ------------------------------------------------

    [Fact]
    public void TheStatusEachSignalNeeds_IsPinned()
    {
        ImportBatchSignalContract.RequiredBatchStatus(ImportBatchSignalType.Loaded).Should().Be(ImportBatchStatus.Verified);
        ImportBatchSignalContract.RequiredBatchStatus(ImportBatchSignalType.Released).Should().Be(ImportBatchStatus.Released);
        ImportBatchSignalContract.RequiredBatchStatus(ImportBatchSignalType.RolledBack).Should().Be(ImportBatchStatus.RolledBack);
    }

    [Fact]
    public void TheStatusesEachSignalAccepts_ArePinned_LoadedAlsoInBaselining()
    {
        // Owner, 2026-12-13: a Loaded send that failed can still be retried after baselining has started.
        ImportBatchSignalContract.AcceptedBatchStatuses(ImportBatchSignalType.Loaded).Should().Equal(ImportBatchStatus.Verified, ImportBatchStatus.Baselining);
        ImportBatchSignalContract.AcceptedBatchStatuses(ImportBatchSignalType.Released).Should().Equal(ImportBatchStatus.Released);
        ImportBatchSignalContract.AcceptedBatchStatuses(ImportBatchSignalType.RolledBack).Should().Equal(ImportBatchStatus.RolledBack);
        ImportBatchSignalContract.AcceptsBatch(ImportBatchSignalType.Loaded, FactsFor(ImportBatchSignalType.Loaded) with { Status = null }).Should().BeFalse();
    }

    [Fact]
    public void TryPrepare_RefusesReleasedAndRolledBack_WhenTheBatchNamesNoPersonForThatMove()
    {
        // uac-r2, 2026-12-25: the status counts only with its own person; the other move's person does not stand in for it.
        var released = FactsFor(ImportBatchSignalType.Released) with { ReleasedById = null };
        var rolledBack = FactsFor(ImportBatchSignalType.RolledBack) with { RolledBackById = Guid.Empty };

        ImportBatchSignalContract.TryPrepare(released, ImportBatchSignalType.Released, "c", null, Now, out var first)
            .Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);
        ImportBatchSignalContract.TryPrepare(rolledBack, ImportBatchSignalType.RolledBack, "c", null, Now, out var second)
            .Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);

        first.Should().BeNull();
        second.Should().BeNull();
    }

    [Fact]
    public void TryPrepare_BuildsLoaded_WhileTheBatchIsBaselining()
    {
        var facts = FactsFor(ImportBatchSignalType.Loaded) with { Status = ImportBatchStatus.Baselining };

        ImportBatchSignalContract.TryPrepare(facts, ImportBatchSignalType.Loaded, "c", null, Now, out var envelope).Should().BeNull();

        envelope.Should().NotBeNull();
        ImportBatchSignalContract.Validate(envelope!.ToJson()).IsValid.Should().BeTrue();
    }

    public static IEnumerable<object[]> WrongStatuses() =>
        from type in AllTypes
        from status in Enum.GetValues<ImportBatchStatus>()
        where !ImportBatchSignalContract.AcceptedBatchStatuses(type).Contains(status)
        select new object[] { (int)type, status };

    [Theory]
    [MemberData(nameof(WrongStatuses))]
    public void TryPrepare_RefusesWithStatusNotWritten_UnlessTheStatusMatches(int typeValue, ImportBatchStatus actual)
    {
        var type = Type(typeValue);
        var facts = FactsFor(type) with { Status = actual };

        var refusal = ImportBatchSignalContract.TryPrepare(facts, type, "c", null, Now, out var envelope);

        refusal.Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);
        envelope.Should().BeNull();
    }

    [Fact]
    public void TryPrepare_RefusesAnUnknownStatus_ANullBatch_AndMissingFacts()
    {
        var type = ImportBatchSignalType.Loaded;
        ImportBatchSignalContract.TryPrepare(FactsFor(type) with { Status = null }, type, "c", null, Now, out _).Should().Be(ImportBatchSignalContract.Codes.StatusNotWritten);
        ImportBatchSignalContract.TryPrepare(null, type, "c", null, Now, out _).Should().Be(ImportBatchSignalContract.Codes.BatchNotFound);
        foreach (var broken in new[]
                 {
                     FactsFor(type) with { CustomerId = null },
                     FactsFor(type) with { CustomerId = "Acme Corporation" },
                     FactsFor(type) with { CutoverDate = null },
                     FactsFor(type) with { TriggerPolicyHash = null },
                     FactsFor(type) with { TriggerPolicyHash = "not-a-hash" },
                     FactsFor(type) with { BatchId = Guid.Empty },
                 })
        {
            ImportBatchSignalContract.TryPrepare(broken, type, "c", null, Now, out var envelope).Should().Be(ImportBatchSignalContract.Codes.BatchFactsMissing);
            envelope.Should().BeNull();
        }

        ImportBatchSignalContract.TryPrepare(FactsFor(type), type, "c", "release with spaces", Now, out _).Should().Be(ImportBatchSignalContract.Codes.InvalidInput);
        ImportBatchSignalContract.TryPrepare(FactsFor(type), (ImportBatchSignalType)99, "c", null, Now, out _).Should().Be(ImportBatchSignalContract.Codes.InvalidInput);
    }

    [Fact]
    public void TryPrepare_RefusesATrailingNewline_InTheCustomerId_TheHash_AndTheReleaseId_AndReplacesOneInTheCorrelationId()
    {
        var type = ImportBatchSignalType.Released;

        ImportBatchSignalContract.TryPrepare(FactsFor(type) with { CustomerId = CustomerId + "\n" }, type, "c", null, Now, out _)
            .Should().Be(ImportBatchSignalContract.Codes.BatchFactsMissing);
        ImportBatchSignalContract.TryPrepare(FactsFor(type) with { TriggerPolicyHash = PolicyHash + "\n" }, type, "c", null, Now, out _)
            .Should().Be(ImportBatchSignalContract.Codes.BatchFactsMissing);
        ImportBatchSignalContract.TryPrepare(FactsFor(type), type, "c", "rel-1\n", Now, out _)
            .Should().Be(ImportBatchSignalContract.Codes.InvalidInput);
        ImportBatchSignalContract.TryPrepare(FactsFor(type), type, "corr-1\n", null, Now, out var replaced).Should().BeNull();
        replaced!.CorrelationId.Should().Be(BatchId.ToString("D"));
    }

    [Fact]
    public void TryPrepare_CarriesTheCallersCorrelationId_AndReplacesOneTheContractRefuses()
    {
        var type = ImportBatchSignalType.Released;
        ImportBatchSignalContract.TryPrepare(FactsFor(type), type, "run_42.a-b:c|d", null, Now, out var kept).Should().BeNull();
        kept!.CorrelationId.Should().Be("run_42.a-b:c|d");

        foreach (var bad in new[] { null, "", "has space", new string('c', 129), "text; drop" })
        {
            ImportBatchSignalContract.TryPrepare(FactsFor(type), type, bad, null, Now, out var replaced).Should().BeNull();
            replaced!.CorrelationId.Should().Be(BatchId.ToString("D"));
            ImportBatchSignalContract.Validate(replaced.ToJson()).IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public void Serialize_Throws_ForAnEnvelopeItsConsumerWouldRefuse()
    {
        var envelope = EnvelopeFor(ImportBatchSignalType.Loaded) with { CorrelationId = "has space" };

        FluentActions.Invoking(() => envelope.ToJson()).Should().Throw<ArgumentException>().WithMessage($"*{ImportBatchSignalContract.Codes.BadCorrelationId}*");
        Encoding.UTF8.GetByteCount(EnvelopeFor(ImportBatchSignalType.RolledBack, "rel-1").ToJson()).Should().BeLessThan(1024, "far under the 4 KB cap");
    }
}
