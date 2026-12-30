using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// Domain tests for the onboarding batch state model (spaarke-data-onboarding-r1 task 036b, spec FR-02, ADR-017): the pure state
/// machine, the store's conditional status writes and the stage runs' idempotency key.
///
/// <para>In scope: every allowed move is allowed and every other pair of the 11 x 11 matrix is refused with
/// <c>ONBOARDING_BATCH_WRONG_STATE</c> (the matrix is generated, and its expected set is written out below, apart from the
/// production table); Verified to Baselining to Released, with Verified to Released removed (D-ON-23); Failed to Loading only while
/// the approval (mapping version, report hash, trigger policy) still holds; Baselining to Released only after the baseline pass, with the
/// confirmed counts equal to the stored ones; the store writes status and
/// <c>sprk_statuschangedon</c> in ONE update conditioned on the row version it read, and a lost race is
/// <c>ONBOARDING_BATCH_CHANGED</c>, never an overwrite; a repeated completed transition with the same inputs is a no-op, a repeat with
/// no inputs is not; a re-map voids the approval; the BFF's stage-run creator (Queued, owned by the resolver's team, calling person
/// stamped, no owner parameter, a refusal writes nothing, a repeat creates no second row) and the job's adoption (ONE conditional
/// Queued to Running update, matching run id and batch id; every other case fails closed). The live Dataverse is not touched (ADR-038).</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportBatchStateMachineTests
{
    private static readonly Guid BatchId = Guid.Parse("03600000-0000-4000-8000-0000000000b1");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 30, 0, TimeSpan.Zero);
    private const string RowVersion = "7001";

    private static readonly ImportBatchStatus[] AllStatuses = Enum.GetValues<ImportBatchStatus>();

    // Written out here on purpose, apart from ImportBatchStateMachine's own table, so a seeded illegal move in the production table fails.
    private static readonly HashSet<string> ExpectedAllowed =
    [
        "Draft>Staged",
        "Staged>Staged", "Staged>Validated",
        // uac-r2 gate review: Validated>Approved and Approved>Loading are conditional on the approval (not listed here).
        "Validated>Staged", "Validated>Validated",
        "Approved>Staged",
        "Loading>Loaded",
        "Loaded>Verified",
        "Verified>Baselining",
        "Staged>Failed", "Validated>Failed", "Approved>Failed", "Loading>Failed", "Loaded>Failed", "Verified>Failed", "Baselining>Failed",
        "Loaded>RolledBack", "Verified>RolledBack", "Baselining>RolledBack", "Released>RolledBack",
    ];

    public static IEnumerable<object[]> Matrix() =>
        from source in AllStatuses
        from target in AllStatuses
        select new object[] { source, target, ExpectedAllowed.Contains($"{source}>{target}") };

    public static IEnumerable<object[]> AllowedPairs() =>
        from pair in ExpectedAllowed
        let parts = pair.Split('>')
        select new object[] { Enum.Parse<ImportBatchStatus>(parts[0]), Enum.Parse<ImportBatchStatus>(parts[1]) };

    public static IEnumerable<object[]> RefusedPairs() =>
        Matrix().Where(row => !(bool)row[2]).Select(row => new[] { row[0], row[1] });

    /// <summary>
    /// The self-pairs the machine refuses but the store answers as a repeat: an enterable status that is not a claim. A bare repeat
    /// (no inputs) of one is a no-op (ADR-017), not a wrong state. Failed is left out: its repeat compares the failure code.
    /// </summary>
    private static readonly ImportBatchStatus[] NoOpRepeats =
    [
        ImportBatchStatus.Approved, ImportBatchStatus.Loaded, ImportBatchStatus.Verified, ImportBatchStatus.Baselining,
        ImportBatchStatus.Released, ImportBatchStatus.RolledBack,
    ];

    public static IEnumerable<object[]> NoOpRepeatStatuses() => NoOpRepeats.Select(s => new object[] { s });

    /// <summary>The refused pairs whose store answer is a wrong state (the no-op repeats left out).</summary>
    public static IEnumerable<object[]> StoreRefusedPairs() =>
        RefusedPairs().Where(row => !((ImportBatchStatus)row[0] == (ImportBatchStatus)row[1] && NoOpRepeats.Contains((ImportBatchStatus)row[0])));

    // ── Choice values ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Statuses_MatchTheSchemaChoiceValues()
    {
        // The schema script is the one source of the choice: $BatchStatusLabels in scripts/dataverse/Setup-OnboardingBatchSchema.ps1,
        // assigned 100000000.. in label order. Parsed from the script, so the enum and the script cannot drift apart.
        var script = File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "scripts", "dataverse", "Setup-OnboardingBatchSchema.ps1"));

        StatusDifferences(script).Should().BeEmpty("the enum must carry exactly the values the schema script creates");
    }

    [Fact]
    public void Statuses_ThePinnedValuesStillHold()
    {
        // Written out on purpose, apart from the script: 100000000 to 100000009 are mirrored by deployed data and never change;
        // Baselining is appended at 100000010 (D-ON-23, task 011 amendment).
        var script = File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "scripts", "dataverse", "Setup-OnboardingBatchSchema.ps1"));

        ParseBatchStatusLabels(script).Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["Draft"] = 100000000,
            ["Staged"] = 100000001,
            ["Validated"] = 100000002,
            ["Approved"] = 100000003,
            ["Loading"] = 100000004,
            ["Loaded"] = 100000005,
            ["Verified"] = 100000006,
            ["Released"] = 100000007,
            ["Failed"] = 100000008,
            ["RolledBack"] = 100000009,
            ["Baselining"] = 100000010,
        });
    }

    [Fact]
    public void StatusDifferences_ReportAValueMissingFromTheScript()
    {
        // Must-fire control: the comparison is not vacuous. A script without Baselining, or with a value relabelled, is a difference.
        var withoutBaselining = "$BatchStatusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back')";
        StatusDifferences(withoutBaselining).Should().ContainSingle().Which.Should().Contain("Baselining");

        var relabelled = "$BatchStatusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Released', 'Failed', 'Rolled back', 'Baseline pass')";
        StatusDifferences(relabelled).Should().HaveCount(2, "Baselining is missing and 'BaselinePass' is unknown to the enum");

        var reordered = "$BatchStatusLabels = @('Draft', 'Staged', 'Validated', 'Approved', 'Loading', 'Loaded', 'Verified', 'Baselining', 'Released', 'Failed', 'Rolled back')";
        StatusDifferences(reordered).Should().NotBeEmpty("an inserted label moves every later value");
    }

    [Fact]
    public void ParseBatchStatusLabels_RefusesAScriptWithoutTheLabelList()
    {
        // Must-fire control: a renamed variable must break the test, never pass it with an empty list.
        var act = () => ParseBatchStatusLabels("$SomethingElse = @('Draft')");
        act.Should().Throw<InvalidOperationException>();
    }

    private static string[] StatusDifferences(string script)
    {
        var fromScript = ParseBatchStatusLabels(script);
        var fromEnum = Enum.GetValues<ImportBatchStatus>().ToDictionary(s => s.ToString(), s => (int)s);
        var differences = new List<string>();
        foreach (var (name, value) in fromEnum)
        {
            if (!fromScript.TryGetValue(name, out var scriptValue))
                differences.Add($"{name} ({value}) is in the enum but not in the script");
            else if (scriptValue != value)
                differences.Add($"{name} is {value} in the enum but {scriptValue} in the script");
        }

        differences.AddRange(fromScript.Keys.Where(k => !fromEnum.ContainsKey(k)).Select(k => $"{k} ({fromScript[k]}) is in the script but not in the enum"));
        return differences.ToArray();
    }

    /// <summary>The script's <c>$BatchStatusLabels</c> as name (words joined in Pascal case: "Rolled back" is RolledBack) to option value (100000000 plus the label's position).</summary>
    private static Dictionary<string, int> ParseBatchStatusLabels(string script)
    {
        var list = System.Text.RegularExpressions.Regex.Match(script, @"\$BatchStatusLabels\s*=\s*@\((?<labels>[^)]*)\)");
        if (!list.Success)
            throw new InvalidOperationException("$BatchStatusLabels was not found in the schema script.");

        var labels = System.Text.RegularExpressions.Regex.Matches(list.Groups["labels"].Value, "'(?<l>[^']+)'")
            .Select(m => string.Concat(m.Groups["l"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..])))
            .ToArray();
        if (labels.Length == 0)
            throw new InvalidOperationException("$BatchStatusLabels holds no labels.");

        return labels.Select((label, index) => (label, value: 100000000 + index)).ToDictionary(x => x.label, x => x.value);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = System.IO.Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void OnboardingJobType_IsEight_InTheBffEnumAndTheSharedConstant()
    {
        ((int)ProcessingJobType.OnboardingStage).Should().Be(8);
        ImportBatchStageRuns.JobType.Should().Be((int)ProcessingJobType.OnboardingStage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(99999999)]
    [InlineData(100000011)]
    public void TryFromOptionValue_AValueOutsideTheChoice_IsNotAStatus(int? value) =>
        ImportBatchStatuses.TryFromOptionValue(value, out _).Should().BeFalse();

    [Fact]
    public void TryFromOptionValue_Baselining_IsAStatus()
    {
        ImportBatchStatuses.TryFromOptionValue(100000010, out var status).Should().BeTrue();
        status.Should().Be(ImportBatchStatus.Baselining);
    }

    // ── The pure matrix ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Check_EveryPairOfTheMatrix_IsAllowedOnlyWhenListed(ImportBatchStatus from, ImportBatchStatus to, bool expected)
    {
        var check = ImportBatchStateMachine.Check(from, to);

        check.Allowed.Should().Be(expected, $"{from} to {to}");
        check.Code.Should().Be(expected ? null : "ONBOARDING_BATCH_WRONG_STATE");
    }

    [Fact]
    public void Matrix_HasAll121Pairs_And20AreAllowed_TheApprovalMovesAndBaseliningToReleasedAreTheConditionalElements()
    {
        Matrix().Count().Should().Be(121);
        ExpectedAllowed.Count.Should().Be(20);
        ImportBatchStateMachine.AllowedMoves.Select(m => $"{m.From}>{m.To}").Should().BeEquivalentTo(ExpectedAllowed);
    }

    [Fact]
    public void Check_TheReleaseOrderIsVerifiedBaseliningReleased_NewEdgesPass()
    {
        ImportBatchStateMachine.Check(ImportBatchStatus.Verified, ImportBatchStatus.Baselining).Allowed.Should().BeTrue();
        ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.Failed).Allowed.Should().BeTrue();
        ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.RolledBack).Allowed.Should().BeTrue();
        ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.Released, baselineConfirmed: true).Allowed.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Check_VerifiedToReleased_IsRemoved_NoFlagRestoresIt(bool approvedFieldsMatch, bool baselineConfirmed)
    {
        var check = ImportBatchStateMachine.Check(ImportBatchStatus.Verified, ImportBatchStatus.Released, approvedFieldsMatch, baselineConfirmed);

        check.Allowed.Should().BeFalse();
        check.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
    }

    [Fact]
    public void Check_BaseliningToReleased_IsRefusedUntilTheBaselineIsConfirmed()
    {
        var refused = ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.Released);

        refused.Allowed.Should().BeFalse();
        refused.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        // The approval flag never opens it.
        ImportBatchStateMachine.Check(ImportBatchStatus.Baselining, ImportBatchStatus.Released, approvedFieldsMatch: true).Allowed.Should().BeFalse();
    }

    [Fact]
    public void Check_ReleasedIsReachableOnlyFromBaselining_EvenWithEveryFlagTrue()
    {
        foreach (var from in AllStatuses.Where(s => s != ImportBatchStatus.Baselining))
        {
            ImportBatchStateMachine.Check(from, ImportBatchStatus.Released, approvedFieldsMatch: true, baselineConfirmed: true)
                .Allowed.Should().BeFalse($"{from} to Released");
        }
    }

    [Fact]
    public void Check_TheBaselineFlagOpensNoOtherMove()
    {
        foreach (var from in AllStatuses)
        {
            foreach (var to in AllStatuses.Where(t => !(from == ImportBatchStatus.Baselining && t == ImportBatchStatus.Released)))
            {
                ImportBatchStateMachine.Check(from, to, baselineConfirmed: true).Allowed
                    .Should().Be(ExpectedAllowed.Contains($"{from}>{to}"), $"{from} to {to}");
            }
        }
    }

    [Theory]
    [InlineData(true, 10, 10, 2, 2, true)]
    [InlineData(false, 10, 10, 2, 2, false)] // the pass has not completed
    [InlineData(true, 10, 11, 2, 2, false)] // N differs
    [InlineData(true, 10, 10, 2, 3, false)] // M differs
    [InlineData(true, 10, null, 2, 2, false)] // N not confirmed
    [InlineData(true, 10, 10, 2, null, false)] // M not confirmed
    [InlineData(true, null, null, 2, 2, false)] // N not stored
    [InlineData(true, 10, 10, null, null, false)] // M not stored
    public void BaselineConfirmed_NeedsACompletedPass_AndBothCountsEqual(
        bool passCompleted, int? storedN, int? confirmedN, int? storedM, int? confirmedM, bool expected)
    {
        DateTime? completedOn = passCompleted ? Now.UtcDateTime : null;

        ImportBatchStateMachine.BaselineConfirmed(completedOn, storedN, storedM, confirmedN, confirmedM).Should().Be(expected);
    }

    [Theory]
    [InlineData(ImportBatchStatus.Draft, ImportBatchStatus.Loading)]
    [InlineData(ImportBatchStatus.Validated, ImportBatchStatus.Loading)]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStatus.Loading)]
    public void Check_ALoadWithoutAnApproval_IsRefused_EvenWhenTheApprovalFlagIsTrue(ImportBatchStatus from, ImportBatchStatus to)
    {
        // The condition flag is read for Failed to Loading only; it never widens any other move.
        ImportBatchStateMachine.Check(from, to, approvedFieldsMatch: true).Allowed.Should().BeFalse();
    }

    [Fact]
    public void Check_FailedToLoading_IsAllowedOnlyWhileTheApprovalStillHolds()
    {
        ImportBatchStateMachine.Check(ImportBatchStatus.Failed, ImportBatchStatus.Loading, approvedFieldsMatch: true)
            .Allowed.Should().BeTrue();

        var refused = ImportBatchStateMachine.Check(ImportBatchStatus.Failed, ImportBatchStatus.Loading, approvedFieldsMatch: false);
        refused.Allowed.Should().BeFalse();
        refused.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
    }

    [Fact]
    public void Check_AValueOutsideTheEnum_IsRefused()
    {
        var bogus = (ImportBatchStatus)42;

        ImportBatchStateMachine.Check(bogus, ImportBatchStatus.Staged).Allowed.Should().BeFalse();
        ImportBatchStateMachine.Check(ImportBatchStatus.Draft, bogus).Allowed.Should().BeFalse();
    }

    private const string Policy = "{\"preset\":\"initial-import\",\"rules\":[]}";

    private static readonly string PolicyHash = ImportBatchStateMachine.PolicyHashOf(Policy);

    [Theory]
    [InlineData(3, 3, "aa", "aa", true)]
    [InlineData(3, 3, "AA", "aa", true)]
    [InlineData(3, 4, "aa", "aa", false)]
    [InlineData(3, 3, "aa", "bb", false)]
    [InlineData(null, null, "aa", "aa", false)]
    [InlineData(3, null, "aa", "aa", false)]
    [InlineData(null, 3, "aa", "aa", false)]
    [InlineData(3, 3, null, null, false)]
    [InlineData(3, 3, "", "", false)]
    [InlineData(3, 3, "aa", null, false)]
    public void ApprovedFieldsMatch_NeedsEveryValueSet_AndEqual(int? version, int? approvedVersion, string? hash, string? approvedHash, bool expected) =>
        ImportBatchStateMachine.ApprovedFieldsMatch(version, approvedVersion, hash, approvedHash, Policy, PolicyHash, ApprovalRecord, null, null).Should().Be(expected);

    [Fact]
    public void ApprovedFieldsMatch_AlsoNeedsTheStoredPolicyToStillHashToTheApprovedHash()
    {
        // Must pass: the policy hashes to the approved hash (the hash may differ in case).
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash.ToUpperInvariant(), ApprovalRecord, null, null).Should().BeTrue();

        // Must fire, each on its own: the policy changed after approval; no approved hash; no stored policy; an empty policy.
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy + " ", PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, null, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, "", ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", null, PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", "", PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
    }

    [Fact]
    public void ApprovedFieldsMatch_AlsoNeedsTheApprovalLinked()
    {
        // Must pass: every approved value equal and the approval's Decision Record linked.
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeTrue();

        // Must fire: everything else equal, but no approval (or an empty id) is linked.
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, null, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, Guid.Empty, null, null).Should().BeFalse();
    }

    private static readonly Guid ApprovalRecord = Guid.Parse("03600000-0000-4000-8000-0000000000a9");

    /// <summary>The compared pairs, and the three forms of a missing text value.</summary>
    public static TheoryData<string?, string?> MissingTexts()
    {
        string?[] missing = [null, "", "   ", " \t\r\n"];
        var data = new TheoryData<string?, string?>();
        foreach (var own in missing)
        {
            foreach (var approved in missing) data.Add(own, approved);
        }

        return data;
    }

    [Theory(DisplayName = "049 (must fire): a report hash that is null, empty or spaces, on the batch, on the approval or on both, never matches")]
    [MemberData(nameof(MissingTexts))]
    public void ApprovedFieldsMatch_AMissingReportHash_IsFalse(string? own, string? approved)
    {
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, own, "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse("the batch's own is missing");
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", approved, Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse("the approved one is missing");
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, own, approved, Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse("both are missing");
    }

    [Theory(DisplayName = "049 (must fire): a trigger policy or policy hash that is null, empty or spaces, on one side or both, never matches")]
    [MemberData(nameof(MissingTexts))]
    public void ApprovedFieldsMatch_AMissingPolicyOrPolicyHash_IsFalse(string? policy, string? approvedHash)
    {
        // The approved hash of the missing policy itself: only the missing policy can refuse it.
        var hashOfPolicy = ImportBatchStateMachine.PolicyHashOf(policy ?? string.Empty);

        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", policy, hashOfPolicy, ApprovalRecord, null, null).Should().BeFalse("the batch's policy is missing");
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, approvedHash, ApprovalRecord, null, null).Should().BeFalse("the approved policy hash is missing");
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", policy, approvedHash, ApprovalRecord, null, null).Should().BeFalse("both are missing");
    }

    [Fact(DisplayName = "049 (must fire): a missing mapping version, on one side or both, and a missing approval link never match")]
    public void ApprovedFieldsMatch_AMissingVersionOrApproval_IsFalse()
    {
        ImportBatchStateMachine.ApprovedFieldsMatch(null, 3, "aa", "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, null, "aa", "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(null, null, "aa", "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, null, null, null).Should().BeFalse();
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, Guid.Empty, null, null).Should().BeFalse();

        // Must not fire: the same call with every value set.
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, ApprovalRecord, null, null).Should().BeTrue();
    }

    [Fact]
    public void PolicyHashOf_IsTheLowercaseSha256OfTheUtf8Text()
    {
        // SHA-256("abc"), the FIPS 180 test vector.
        ImportBatchStateMachine.PolicyHashOf("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    // ── The store ────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class Rig
    {
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        public FakeTimeProvider Clock { get; } = new(Now);

        public List<(string Entity, Guid Id, string RowVersion, Dictionary<string, object> Fields)> Updates { get; } = [];

        public Func<Exception?>? UpdateFault { get; set; }

        public ImportBatchStore Store { get; }

        public Rig(Entity? row, Exception? readFault = null)
        {
            if (readFault is not null)
            {
                Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(readFault);
            }
            else
            {
                Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(row!);
            }

            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string entity, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Updates.Add((entity, id, version, fields));
                    return UpdateFault?.Invoke() is { } fault ? Task.FromException(fault) : Task.CompletedTask;
                });
            SetUpApprovals(Entities, () => ApprovalRegarding, () => (ApprovalActionCode, ApprovalOutcome), () => ApprovalFacts);
            Store = new ImportBatchStore(Entities.Object, Clock, NullLogger<ImportBatchStore>.Instance);
        }

        /// <summary>The approval record's <c>sprk_factsnapshot</c> (by default it states <see cref="Row"/>'s defaults and
        /// <see cref="ValidatedAt"/>, as the BFF's writer stores them); null: the record has no facts.</summary>
        public string? ApprovalFacts { get; set; } = StatedFacts();

        /// <summary>The batch every approval's Decision Record is regarding (this batch by default); null: the record does not exist.</summary>
        public Func<Guid, Guid?> ApprovalRegarding { get; set; } = _ => BatchId;

        /// <summary>The action code the approval's Decision Record carries (the batch approval's by default).</summary>
        public string? ApprovalActionCode { get; set; } = ImportBatchStore.ApprovalActionCode;

        /// <summary>The outcome the approval's Decision Record carries (Authorized by default; Denied is 100000001).</summary>
        public int? ApprovalOutcome { get; set; } = ImportBatchStore.ApprovalAuthorizedOutcome;
    }

    /// <summary>
    /// Answers the store's read of an approval's Decision Record: a record regarding the batch <paramref name="regarding"/> names, with the
    /// action code and outcome <paramref name="decision"/> gives, or the ObjectDoesNotExist fault when it names none.
    /// </summary>
    private static void SetUpApprovals(
        Mock<IGenericEntityService> entities, Func<Func<Guid, Guid?>> regarding, Func<(string? Code, int? Outcome)>? decision = null,
        Func<string?>? facts = null) =>
        entities.Setup(e => e.RetrieveAsync("sprk_decisionrecord", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] _, CancellationToken _) =>
            {
                if (regarding()(id) is not { } batch)
                {
                    return Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist")));
                }

                var (code, outcome) = decision?.Invoke() ?? (ImportBatchStore.ApprovalActionCode, ImportBatchStore.ApprovalAuthorizedOutcome);
                var record = new Entity("sprk_decisionrecord", id) { ["sprk_regardingimportbatch"] = new EntityReference("sprk_importbatch", batch) };
                if (code is not null) record["sprk_actioncode"] = code;
                if (outcome is { } value) record["sprk_decisionoutcome"] = new OptionSetValue(value);
                if ((facts is null ? StatedFacts() : facts()) is { } snapshot) record["sprk_factsnapshot"] = snapshot;
                return Task.FromResult(record);
            });

    /// <summary>When the batch entered Validated (<c>sprk_statuschangedon</c> on every <see cref="Row"/>): the cycle an approval states.</summary>
    private static readonly DateTime ValidatedAt = new(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// An approval record's <c>sprk_factsnapshot</c> in the BFF writer's shape (<c>{ "facts": { ... }, "decidedBy": ... }</c>), stating
    /// <see cref="Row"/>'s defaults (report hash "aaaa", mapping version 4, <see cref="PolicyHash"/>) and <see cref="ValidatedAt"/>
    /// unless told otherwise.
    /// </summary>
    private static string StatedFacts(
        string reportHash = "aaaa", object? mappingVersion = null, string? policyHash = null, DateTime? validatedOn = null,
        object? fallbackTeam = null) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            facts = new Dictionary<string, object?>
            {
                ["batchId"] = BatchId,
                [ImportBatchStore.ApprovalFactReportHash] = reportHash,
                [ImportBatchStore.ApprovalFactMappingVersion] = mappingVersion ?? 4,
                [ImportBatchStore.ApprovalFactTriggerPolicyHash] = policyHash ?? PolicyHash,
                [ImportBatchStore.ApprovalFactValidatedOn] = (validatedOn ?? ValidatedAt).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                [ImportBatchStore.ApprovalFactFallbackTeam] = fallbackTeam,
                ["fourEyes"] = "on",
            },
            decidedBy = new { role = "onboarding-batch-approver" },
            because = (string?)null,
        });

    /// <summary>The acting person a move into <paramref name="to"/> needs (Staged, Released, Rolled back); null for every other move.</summary>
    private static Guid? PersonFor(ImportBatchStatus to) => ImportBatchStore.PersonColumnFor(to) is null ? null : Person;

    /// <summary>
    /// A batch row. A row with an approved report hash was approved under <paramref name="policy"/> (the stored trigger policy) and
    /// its hash, unless <paramref name="policyHash"/> says otherwise (a stale or missing approved policy hash).
    /// </summary>
    private static Entity Row(
        ImportBatchStatus? status, int? mapping = 4, string? hash = "aaaa", int? approvedMapping = null, string? approvedHash = null,
        string? failureCode = null, Guid? approval = null, string? rowVersion = RowVersion,
        string? policy = Policy, string? policyHash = "<derive>", DateTime? baselinePassCompletedOn = null, int? baselined = null, int? willRaise = null,
        Guid? person = null, bool noStatusTime = false)
    {
        var row = new Entity("sprk_importbatch", BatchId) { RowVersion = rowVersion };
        if (status is { } s)
        {
            row["sprk_batchstatus"] = new OptionSetValue((int)s);
        }

        if (!noStatusTime) row["sprk_statuschangedon"] = ValidatedAt;

        if (mapping is { } m) row["sprk_mappingversion"] = m;
        if (hash is not null) row["sprk_reporthash"] = hash;
        if (approvedMapping is { } am) row["sprk_approvedmappingversion"] = am;
        if (approvedHash is not null) row["sprk_approvedreporthash"] = approvedHash;
        if (failureCode is not null) row["sprk_failurecode"] = failureCode;
        if (approval is { } a) row["sprk_approval"] = new EntityReference("sprk_decisionrecord", a);
        if (policy is not null) row["sprk_triggerpolicy"] = policy;
        var storedPolicyHash = policyHash == "<derive>" ? (approvedHash is null || policy is null ? null : ImportBatchStateMachine.PolicyHashOf(policy)) : policyHash;
        if (storedPolicyHash is not null) row["sprk_triggerpolicyhash"] = storedPolicyHash;
        if (baselinePassCompletedOn is { } done) row["sprk_baselinepasscompletedon"] = done;
        if (baselined is { } n) row["sprk_baselinedcount"] = n;
        if (willRaise is { } r) row["sprk_willraisecount"] = r;
        // The person the move into the row's status recorded (sprk_stagedby, sprk_releasedby, sprk_rolledbackby).
        if (person is { } p && status is { } recordedIn && ImportBatchStore.PersonColumnFor(recordedIn) is { } personColumn)
            row[personColumn] = new EntityReference("systemuser", p);
        return row;
    }

    private static string? CodeFor(ImportBatchStatus to) => to == ImportBatchStatus.Failed ? "LOAD_FAILED" : null;

    [Theory]
    [MemberData(nameof(AllowedPairs))]
    public async Task Store_EveryAllowedMove_PersistsStatusAndTimeInOneVersionConditionedUpdate(ImportBatchStatus from, ImportBatchStatus to)
    {
        var rig = new Rig(Row(from));

        var result = await rig.Store.TransitionAsync(BatchId, to, CodeFor(to), fields: null, PersonFor(to), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        result.Succeeded.Should().BeTrue();
        result.Code.Should().BeNull();
        rig.Updates.Should().ContainSingle();
        var update = rig.Updates[0];
        update.Entity.Should().Be("sprk_importbatch");
        update.Id.Should().Be(BatchId);
        update.RowVersion.Should().Be(RowVersion, "the write is conditioned on the version the read saw");
        update.Fields["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue((int)to));
        update.Fields["sprk_statuschangedon"].Should().Be(Now.UtcDateTime);
        rig.Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never,
            "an unconditional update would overwrite a concurrent writer");
    }

    [Theory]
    [MemberData(nameof(StoreRefusedPairs))]
    public async Task Store_EveryOtherPair_IsRefusedWithWrongState_AndNothingIsWritten(ImportBatchStatus from, ImportBatchStatus to)
    {
        // Failed to Loading is conditional: with no approved fields on the row it is refused here, and an allowed pair is not in this set.
        var rig = new Rig(Row(from));

        var result = await rig.Store.TransitionAsync(BatchId, to, CodeFor(to), fields: null, PersonFor(to), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, $"{from} to {to}");
        result.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        result.Succeeded.Should().BeFalse();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ALostRace_IsMappedToBatchChanged_NotAnOverwrite()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated, approvedMapping: null))
        {
            UpdateFault = () => new DBConcurrencyException("row changed"),
        };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);
        result.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
        result.Succeeded.Should().BeFalse();
        rig.Updates.Should().ContainSingle("the write was tried once, conditionally, and not retried");
    }

    [Fact]
    public async Task Store_AnyOtherUpdateFault_Propagates_ItIsNotMappedToAConflict()
    {
        var rig = new Rig(Row(ImportBatchStatus.Staged)) { UpdateFault = () => new TimeoutException("throttled") };

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Validated, null, null, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Store_TheSnapshotOverload_WritesOnTheVersionTheCallersDecisionWasMadeOn()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated, rowVersion: "9100"));
        var snapshot = (await rig.Store.ReadAsync(BatchId, TeamColumns, CancellationToken.None))!;

        var result = await rig.Store.TransitionAsync(snapshot, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().RowVersion.Should().Be("9100");
    }

    [Fact]
    public async Task Store_ARowWithNoVersion_IsNeverWrittenUnconditionally()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated, rowVersion: null));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_AnUnknownBatch_IsNotFound()
    {
        var fault = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist"));
        var rig = new Rig(null, readFault: fault);

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.NotFound);
        result.Code.Should().Be("ONBOARDING_BATCH_NOT_FOUND");
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_AReadFaultThatIsNotNotFound_Propagates_ItIsNotReportedAsAMissingBatch()
    {
        var rig = new Rig(null, readFault: new TimeoutException("throttled"));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(100000042)]
    public async Task Store_AStoredStatusOutsideTheChoice_RefusesEveryMove_NotTreatedAsDraft(int? stored)
    {
        var row = new Entity("sprk_importbatch", BatchId) { RowVersion = RowVersion };
        if (stored is { } value) row["sprk_batchstatus"] = new OptionSetValue(value);
        var rig = new Rig(row);

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        result.From.Should().BeNull();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_FailedToLoading_NeedsTheApprovedFieldsToStillMatch_AndClearsTheFailureCode()
    {
        var matching = new Rig(Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa", failureCode: "LOAD_FAILED", approval: ApprovalRecord));
        var moved = await matching.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);
        moved.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        matching.Updates.Single().Fields["sprk_failurecode"].Should().Be(DBNull.Value, "leaving Failed clears the code");

        foreach (var row in new[]
                 {
                     Row(ImportBatchStatus.Failed, mapping: 5, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord),
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "bbbb", approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord),
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approval: ApprovalRecord),
                     // D-ON-23: the stored policy no longer hashes to the approved policy hash, or no policy hash was approved.
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa", policy: Policy + " ", policyHash: PolicyHash, approval: ApprovalRecord),
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa", policyHash: null, approval: ApprovalRecord),
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa", policy: null, approval: ApprovalRecord),
                     // 036b review: every approved value equal, but no approval is linked.
                     Row(ImportBatchStatus.Failed, mapping: 4, hash: "aaaa", approvedMapping: 4, approvedHash: "aaaa"),
                 })
        {
            var drifted = new Rig(row);
            var refused = await drifted.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);
            refused.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
            drifted.Updates.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Store_AMoveToFailed_WritesTheStableCode()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, "LOAD_THROTTLED", null, CancellationToken.None);

        rig.Updates.Single().Fields["sprk_failurecode"].Should().Be("LOAD_THROTTLED");
    }

    [Fact]
    public async Task Store_ARemapVoidsTheApproval_ButAnotherMoveLeavesItAlone()
    {
        var remap = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: Guid.NewGuid()));
        await remap.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);
        var write = remap.Updates.Single().Fields;
        write["sprk_approvedmappingversion"].Should().Be(DBNull.Value);
        write["sprk_approvedreporthash"].Should().Be(DBNull.Value);
        write["sprk_approval"].Should().Be(DBNull.Value);
        write["sprk_triggerpolicyhash"].Should().Be(DBNull.Value, "D-ON-23: a re-map clears the approved policy hash with the other approved fields");
        write.Keys.Should().BeEquivalentTo(
            ["sprk_batchstatus", "sprk_statuschangedon", "sprk_stagedby", "sprk_approval", "sprk_approvedmappingversion", "sprk_approvedreporthash", "sprk_triggerpolicyhash",
                "sprk_approvedfallbackteam"],
            "a re-map clears exactly the five approval columns: the policy request and the chosen team stay as their authors wrote them");
        write["sprk_approvedfallbackteam"].Should().Be(DBNull.Value);

        var load = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: Guid.NewGuid()));
        await load.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);
        load.Updates.Single().Fields.Keys.Should().BeEquivalentTo(new[] { "sprk_batchstatus", "sprk_statuschangedon" });

        var revalidate = new Rig(Row(ImportBatchStatus.Validated));
        await revalidate.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);
        revalidate.Updates.Single().Fields.Should().NotContainKey("sprk_approval", "only Approved to Staged voids an approval");
    }

    [Fact]
    public async Task Store_ARemapCannotAlsoSupplyTheApprovalColumns()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa"));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null,
            new Dictionary<string, object> { ["sprk_approvedreporthash"] = "cccc" }, Person, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ARemapCannotSupplyTheApprovedPolicyHash_EitherAndNothingIsWritten()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa"));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null,
            new Dictionary<string, object> { ["sprk_triggerpolicyhash"] = "cccc" }, Person, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_TheApprovalSetsThePolicyHash_InTheSameUpdateAsTheStatus()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated));

        await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        var write = rig.Updates.Single().Fields;
        write["sprk_triggerpolicyhash"].Should().Be(PolicyHash);
        write["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue((int)ImportBatchStatus.Approved));
    }

    [Fact]
    public async Task Store_TheCallersFields_AreWrittenInTheSameUpdate()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated));
        var approval = Guid.NewGuid();

        await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, new Dictionary<string, object>
        {
            ["sprk_approvedmappingversion"] = 4,
            ["sprk_approvedreporthash"] = "aaaa",
            ["sprk_approval"] = new EntityReference("sprk_decisionrecord", approval),
            ["sprk_triggerpolicyhash"] = PolicyHash,
            ["sprk_approvedfallbackteam"] = DBNull.Value,
        }, CancellationToken.None);

        var write = rig.Updates.Single().Fields;
        write["sprk_approvedmappingversion"].Should().Be(4);
        write["sprk_approvedreporthash"].Should().Be("aaaa");
        write["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue((int)ImportBatchStatus.Approved));
    }

    // ── uac-r2 gate review: the approval must hold to approve and to load ───────────────────────────────────────

    /// <summary>A whole approval of <see cref="Row"/>'s defaults (mapping 4, report hash "aaaa", <see cref="Policy"/>, no fallback team).</summary>
    private static Dictionary<string, object> FullApproval() => new()
    {
        ["sprk_approvedmappingversion"] = 4,
        ["sprk_approvedreporthash"] = "aaaa",
        ["sprk_approval"] = new EntityReference("sprk_decisionrecord", ApprovalRecord),
        ["sprk_triggerpolicyhash"] = PolicyHash,
        ["sprk_approvedfallbackteam"] = DBNull.Value,
    };

    [Theory]
    [InlineData(null, null, null, null)] // no approval fields at all
    [InlineData(null, 4, "aaaa", "<policy>")] // no approval link
    [InlineData("<approval>", null, "aaaa", "<policy>")] // no approved mapping version
    [InlineData("<approval>", 4, null, "<policy>")] // no approved report hash
    [InlineData("<approval>", 4, "aaaa", null)] // no approved policy hash
    public async Task Store_ApprovedToLoading_WithoutAWholeApproval_IsRefused_AndNothingIsWritten(
        string? approval, int? approvedMapping, string? approvedHash, string? policyHash)
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: approvedMapping, approvedHash: approvedHash,
            approval: approval is null ? null : ApprovalRecord, policyHash: policyHash is null ? null : PolicyHash));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        result.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(5, "aaaa")] // the mapping changed after approval
    [InlineData(4, "bbbb")] // the report changed after approval
    public async Task Store_ApprovedToLoading_WhenTheBatchNoLongerMatchesItsApproval_IsRefused(int mapping, string hash)
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, mapping: mapping, hash: hash, approvedMapping: 4, approvedHash: "aaaa",
            approval: ApprovalRecord, policyHash: PolicyHash));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ApprovedToLoading_WithAWholeMatchingApproval_IsApplied()
    {
        // Must not fire.
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
    }

    public static IEnumerable<object[]> BrokenApprovals()
    {
        yield return ["the report hash differs from the batch's", (Action<Dictionary<string, object>>)(f => f["sprk_approvedreporthash"] = "bbbb")];
        yield return ["the mapping version differs from the batch's", (Action<Dictionary<string, object>>)(f => f["sprk_approvedmappingversion"] = 5)];
        yield return ["the policy hash differs from the stored policy's", (Action<Dictionary<string, object>>)(f => f["sprk_triggerpolicyhash"] = "ffff")];
        yield return ["no approval link", (Action<Dictionary<string, object>>)(f => f.Remove("sprk_approval"))];
        yield return ["an empty approval link", (Action<Dictionary<string, object>>)(f => f["sprk_approval"] = new EntityReference("sprk_decisionrecord", Guid.Empty))];
        yield return ["no approved mapping version", (Action<Dictionary<string, object>>)(f => f.Remove("sprk_approvedmappingversion"))];
        yield return ["no approved report hash", (Action<Dictionary<string, object>>)(f => f.Remove("sprk_approvedreporthash"))];
        yield return ["no approved policy hash", (Action<Dictionary<string, object>>)(f => f.Remove("sprk_triggerpolicyhash"))];
        yield return ["the approved team is not stated, not even as none", (Action<Dictionary<string, object>>)(f => f.Remove("sprk_approvedfallbackteam"))];
        yield return ["the approved team is one the batch does not hold", (Action<Dictionary<string, object>>)(f => f["sprk_approvedfallbackteam"] = Team(TeamA))];
        yield return ["the approved team is a person", (Action<Dictionary<string, object>>)(f => f["sprk_approvedfallbackteam"] = new EntityReference("systemuser", TeamA))];
    }

    [Theory]
    [MemberData(nameof(BrokenApprovals))]
    public async Task Store_ValidatedToApproved_WithAnApprovalThatDoesNotMatchTheBatch_IsRefused(string why, Action<Dictionary<string, object>> breakIt)
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated));
        var fields = FullApproval();
        breakIt(fields);

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, fields, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, why);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ValidatedToApproved_WithAWholeMatchingApproval_IsApplied()
    {
        // Must not fire.
        var rig = new Rig(Row(ImportBatchStatus.Validated));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields.Keys.Should().Contain(FullApproval().Keys);
    }

    // ── uac-r2 gate review: fields is a per-move allow-list; persons come only from the typed acting person ──────

    public static IEnumerable<object[]> PersonColumnSpellings() =>
    [
        ["sprk_releasedby"], ["SPRK_ReleasedBy"], ["sprk_stagedby"], ["sprk_rolledbackby"], ["sprk_createdbyperson"], ["Sprk_CreatedByPerson"],
        ["sprk_fallbackteamby"], ["Sprk_FallbackTeamBy"], ["OwnerId"], ["SPRK_BATCHSTATUS"],
    ];

    [Theory]
    [MemberData(nameof(PersonColumnSpellings))]
    public async Task Store_APersonOrReservedColumnInFields_IsRefused_InAnyCasing_BeforeAnyIo(string column)
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));
        var fields = Counts(10, 2);
        fields[column] = new EntityReference("systemuser", Person);

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, fields, Person, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_AnyColumnNoMoveAccepts_IsRefused()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, null,
            new Dictionary<string, object> { ["sprk_name"] = "renamed" }, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_AnAllowedColumnOnAMoveThatDoesNotOwnIt_IsRefused_InAnyCasing()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loaded));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Verified, null,
            new Dictionary<string, object> { ["SPRK_ReportHash"] = "bbbb" }, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_AMovesAllowedColumns_InAnyCasing_AreWrittenUnderTheirOwnName()
    {
        // Must not fire: the validate move's columns, supplied in odd casing, are written under the column's logical name.
        var rig = new Rig(Row(ImportBatchStatus.Staged));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Validated, null, new Dictionary<string, object>
        {
            ["SPRK_MappingVersion"] = 5,
            ["sprk_reporthash"] = "bbbb",
            ["Sprk_TriggerPolicy"] = Policy,
        }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields.Keys.Should().Contain(new[] { "sprk_mappingversion", "sprk_reporthash", "sprk_triggerpolicy" })
            .And.NotContain(new[] { "SPRK_MappingVersion", "Sprk_TriggerPolicy" });
    }

    [Fact]
    public async Task Store_ACaseVariantDuplicate_IsRefused()
    {
        var rig = new Rig(Row(ImportBatchStatus.Staged));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Validated, null,
            new Dictionary<string, object> { ["sprk_reporthash"] = "bbbb", ["SPRK_REPORTHASH"] = "cccc" }, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportBatchStatus.Draft, ImportBatchStatus.Staged, "sprk_stagedby")]
    [InlineData(ImportBatchStatus.Loaded, ImportBatchStatus.RolledBack, "sprk_rolledbackby")]
    public async Task Store_TheActingPerson_IsWrittenToTheMovesOwnPersonColumn(ImportBatchStatus from, ImportBatchStatus to, string column)
    {
        var rig = new Rig(Row(from));

        var result = await rig.Store.TransitionAsync(BatchId, to, null, null, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        var write = rig.Updates.Single().Fields;
        write[column].Should().BeEquivalentTo(new EntityReference("systemuser", Person));
        write.Keys.Where(k => k.EndsWith("by", StringComparison.Ordinal) || k.EndsWith("person", StringComparison.Ordinal))
            .Should().Equal(column);
    }

    [Fact]
    public async Task Store_TheReleasingPerson_IsWrittenWithTheRelease()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields["sprk_releasedby"].Should().BeEquivalentTo(new EntityReference("systemuser", Person));
    }

    [Fact]
    public async Task Store_AnActingPerson_OnAMoveThatRecordsNone_OrEmpty_IsRefused_BeforeAnyIo()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        foreach (var act in new Func<Task>[]
                 {
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, null, null, Person, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Guid.Empty, CancellationToken.None),
                 })
        {
            await act.Should().ThrowAsync<ArgumentException>();
        }

        rig.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Updates.Should().BeEmpty();
    }

    // ── uac-r2 second pass: a move that records a person requires it ───────────────────────────────────────────

    public static IEnumerable<object[]> PersonRecordingMoves() =>
    [
        [ImportBatchStatus.Draft, ImportBatchStatus.Staged],
        [ImportBatchStatus.Approved, ImportBatchStatus.Staged],
        [ImportBatchStatus.Staged, ImportBatchStatus.Staged],
        [ImportBatchStatus.Baselining, ImportBatchStatus.Released],
        [ImportBatchStatus.Loaded, ImportBatchStatus.RolledBack],
        [ImportBatchStatus.Released, ImportBatchStatus.RolledBack],
    ];

    [Theory]
    [MemberData(nameof(PersonRecordingMoves))]
    public async Task Store_AMoveThatRecordsAPerson_WithoutOne_IsRefused_BeforeAnyIo(ImportBatchStatus from, ImportBatchStatus to)
    {
        // Must fire: the person-less overloads and an explicit null person are both refused before the batch is read.
        var rig = new Rig(Row(from, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord,
            baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));
        var fields = to == ImportBatchStatus.Released ? Counts(10, 2) : null;
        var snapshot = (await rig.Store.ReadAsync(BatchId, null, CancellationToken.None))!;
        rig.Entities.Invocations.Clear();

        foreach (var act in new Func<Task>[]
                 {
                     () => rig.Store.TransitionAsync(BatchId, to, null, fields, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, to, null, fields, actingPersonId: null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(snapshot, to, null, fields, CancellationToken.None),
                     () => rig.Store.TransitionAsync(snapshot, to, null, fields, actingPersonId: null, CancellationToken.None),
                 })
        {
            (await act.Should().ThrowAsync<ArgumentException>($"{from} to {to}")).Which.ParamName.Should().Be("actingPersonId");
        }

        rig.Entities.Invocations.Should().BeEmpty("refused before any read or write");
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(PersonRecordingMoves))]
    public async Task Store_AMoveThatRecordsAPerson_WritesThePersonItWasGiven(ImportBatchStatus from, ImportBatchStatus to)
    {
        // Must not fire: with the person, each move is written with it, over whatever person the row recorded before.
        var row = Row(from, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord,
            baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2);
        row[ImportBatchStore.PersonColumnFor(to)!] = new EntityReference("systemuser", Person);
        var rig = new Rig(row);

        var result = await rig.Store.TransitionAsync(BatchId, to, null, to == ImportBatchStatus.Released ? Counts(10, 2) : null,
            OtherPerson, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, $"{from} to {to}");
        rig.Updates.Single().Fields[ImportBatchStore.PersonColumnFor(to)!].Should().BeEquivalentTo(new EntityReference("systemuser", OtherPerson));
    }

    [Fact]
    public async Task Store_ARemap_RecordsTheNewStager_NotTheEarlierOne()
    {
        // Must fire: Approved to Staged by another person replaces sprk_stagedby, so the earlier stager is no longer the recorded one.
        var row = Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord);
        row["sprk_stagedby"] = new EntityReference("systemuser", Person);
        var table = new BatchTable(row);

        var result = await table.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, OtherPerson, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        table.Stored.GetAttributeValue<EntityReference>("sprk_stagedby").Id.Should().Be(OtherPerson);
        table.Stored.Attributes.Keys.Should().NotContain("sprk_approval", "the re-map voids the approval in the same write");
    }

    [Theory]
    [InlineData(ImportBatchStatus.Released)]
    [InlineData(ImportBatchStatus.RolledBack)]
    public async Task Store_ARepeat_ByTheRecordedPerson_IsANoOp_ByAnotherPerson_IsRefused_AndTheRecordedPersonStays(ImportBatchStatus status)
    {
        var fields = status == ImportBatchStatus.Released ? Counts(10, 2) : null;
        Entity Stored(Guid? person) => Row(status, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2, person: person);

        // Must not fire: the same person's retry converges.
        var same = new Rig(Stored(Person));
        (await same.Store.TransitionAsync(BatchId, status, null, fields, Person, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        same.Updates.Should().BeEmpty();

        // Must fire: another person's repeat is not the completed move; nothing is written, so the recorded person stays.
        var other = new Rig(Stored(Person));
        (await other.Store.TransitionAsync(BatchId, status, null, fields, OtherPerson, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        other.Updates.Should().BeEmpty();

        // Must fire: a row with no recorded person is never answered as a completed repeat.
        var unrecorded = new Rig(Stored(null));
        (await unrecorded.Store.TransitionAsync(BatchId, status, null, fields, Person, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        unrecorded.Updates.Should().BeEmpty();
    }

    // ── uac-r2 second pass: an approval counts only for the batch its Decision Record is regarding ──────────────

    [Fact]
    public async Task Store_ValidatedToApproved_WithAnotherBatchsApproval_IsRefused_AndNothingIsWritten()
    {
        // Must fire: every approved value matches this batch, but the linked Decision Record is regarding another batch.
        var rig = new Rig(Row(ImportBatchStatus.Validated)) { ApprovalRegarding = _ => OtherBatchId };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ValidatedToApproved_WithAnApprovalThatDoesNotExist_IsRefused_AndNothingIsWritten()
    {
        // Must fire: the approval link names no Decision Record.
        var rig = new Rig(Row(ImportBatchStatus.Validated)) { ApprovalRegarding = _ => null };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    // ── uac-r2 re-check (036c item l): the linked Decision Record must record an APPROVAL of this batch ────────────

    [Theory]
    [InlineData("onboarding.batch.approve", 100000001)] // the same action, recorded as Denied (a rejection)
    [InlineData("onboarding.batch.approve", 100000002)] // the same action, Dismissed
    [InlineData("onboarding.batch.approve", null)]      // no outcome at all
    [InlineData("onboarding.batch.reject", 100000000)]  // another decision about the batch
    [InlineData("onboarding.match.confirm", 100000000)] // a person's confirmation of one of its matches (task 034)
    [InlineData(null, 100000000)]                       // no action code
    public async Task Store_ValidatedToApproved_WithADecisionRecordThatIsNotAnApproval_IsRefused_AndNothingIsWritten(string? code, int? outcome)
    {
        // Must fire: the record is regarding THIS batch and every approved value matches, but the record is not an approval.
        var rig = new Rig(Row(ImportBatchStatus.Validated)) { ApprovalActionCode = code, ApprovalOutcome = outcome };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Failed)]
    public async Task Store_ALoad_UnderARejectionRecordOfThisBatch_IsRefused_AndNothingIsWritten(ImportBatchStatus from)
    {
        // Must fire: the stored link names a rejection of this batch with matching values; a load never starts on it.
        var rig = new Rig(Row(from, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord,
            failureCode: from == ImportBatchStatus.Failed ? "LOAD_FAILED" : null))
        { ApprovalOutcome = 100000001 };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ValidatedToApproved_ReadsTheRecordsActionCodeAndOutcome()
    {
        // Must not fire: an Authorized batch approval of this batch passes; the store asked for the three columns it judges.
        var rig = new Rig(Row(ImportBatchStatus.Validated));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Entities.Verify(e => e.RetrieveAsync("sprk_decisionrecord", ApprovalRecord,
            It.Is<string[]>(c => c.Contains("sprk_regardingimportbatch") && c.Contains("sprk_actioncode") && c.Contains("sprk_decisionoutcome")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Store_ValidatedToApproved_WithItsOwnApproval_ReadsTheDecisionRecord_AndIsApplied()
    {
        // Must not fire: the batch's own approval passes; the store asked for the record's regarding batch.
        var rig = new Rig(Row(ImportBatchStatus.Validated));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Entities.Verify(e => e.RetrieveAsync("sprk_decisionrecord", ApprovalRecord,
            It.Is<string[]>(c => c.Contains("sprk_regardingimportbatch")), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── uac-r2 gate (2026-12-09) K-b: the approval record states what is approved ─────────────────────────────────

    public static TheoryData<string> RecordsThatDoNotStateTheApproval() => new()
    {
        "an-earlier-cycle", "another-report-hash", "another-mapping-version", "another-policy-hash", "mapping-version-as-text",
        "no-cycle-stated", "no-facts", "facts-not-json", "the-row-has-no-cycle",
    };

    [Theory(DisplayName = "uac-r2 K-b must-fire: Validated to Approved under a record of this batch (approve, Authorized) that does not state the approved values and cycle is refused")]
    [MemberData(nameof(RecordsThatDoNotStateTheApproval))]
    public async Task Store_ValidatedToApproved_UnderARecordThatDoesNotStateTheApproval_IsRefused_AndNothingIsWritten(string shape)
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated, noStatusTime: shape == "the-row-has-no-cycle"));
        rig.ApprovalFacts = shape switch
        {
            // An approval of THIS batch written in an earlier validation cycle, used after the batch was re-validated.
            "an-earlier-cycle" => StatedFacts(validatedOn: ValidatedAt.AddHours(-3)),
            "another-report-hash" => StatedFacts(reportHash: "bbbb"),
            "another-mapping-version" => StatedFacts(mappingVersion: 5),
            "another-policy-hash" => StatedFacts(policyHash: "ffff"),
            "mapping-version-as-text" => StatedFacts(mappingVersion: "4"),
            "no-cycle-stated" => StatedFacts().Replace(ImportBatchStore.ApprovalFactValidatedOn, "otherFact", StringComparison.Ordinal),
            "no-facts" => null,
            "facts-not-json" => "not json",
            _ => StatedFacts(),
        };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, shape);
        result.Code.Should().Be(ImportBatchStateMachine.WrongStateCode, "the existing refusal code");
        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "uac-r2 K-b must-not-fire: a record stating exactly the approved values and this cycle is accepted (hex case and a cycle read without a kind included)")]
    public async Task Store_ValidatedToApproved_UnderARecordStatingTheApproval_IsApplied_AndTheFactsAreRead()
    {
        var row = Row(ImportBatchStatus.Validated);
        row["sprk_statuschangedon"] = DateTime.SpecifyKind(ValidatedAt, DateTimeKind.Unspecified);
        var rig = new Rig(row) { ApprovalFacts = StatedFacts(reportHash: "AAAA", policyHash: PolicyHash.ToUpperInvariant()) };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Entities.Verify(e => e.RetrieveAsync("sprk_decisionrecord", ApprovalRecord,
            It.Is<string[]>(c => c.Contains("sprk_factsnapshot")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "uac-r2 K-b must-not-fire: a load (Approved to Loading) is not judged on the record's cycle, which the row's status time no longer shows")]
    public async Task Store_ApprovedToLoading_DoesNotCompareTheCycle()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord))
        {
            ApprovalFacts = StatedFacts(validatedOn: ValidatedAt.AddHours(-3)),
        };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
    }

    [Theory]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Failed)]
    public async Task Store_ALoad_UnderAnotherBatchsApproval_IsRefused_AndNothingIsWritten(ImportBatchStatus from)
    {
        // Must fire: the stored approval matches this batch's values but its Decision Record is regarding another batch, or is gone.
        foreach (var regarding in new Func<Guid, Guid?>[] { _ => OtherBatchId, _ => null })
        {
            var rig = new Rig(Row(from, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord,
                failureCode: from == ImportBatchStatus.Failed ? "LOAD_FAILED" : null))
            { ApprovalRegarding = regarding };

            var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

            result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
            rig.Updates.Should().BeEmpty();
        }
    }

    // ── The fallback team (035) ──────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid TeamA = Guid.Parse("03500000-0000-4000-8000-0000000000a1");
    private static readonly Guid TeamB = Guid.Parse("03500000-0000-4000-8000-0000000000b1");
    private static readonly string[] TeamColumns = ["sprk_fallbackteam", "sprk_approvedfallbackteam"];

    public static TheoryData<Guid?, Guid?, bool> TeamPairs() => new()
    {
        { null, null, true },
        { TeamA, TeamA, true },
        { TeamA, TeamB, false },
        { TeamA, null, false },
        { null, TeamA, false },
        // The empty id stands for a value that is no team reference: it matches nothing, itself included.
        { Guid.Empty, Guid.Empty, false },
        { Guid.Empty, null, false },
        { null, Guid.Empty, false },
        { Guid.Empty, TeamA, false },
        { TeamA, Guid.Empty, false },
    };

    [Theory(DisplayName = "035: the chosen and the approved team match when they are equal or both empty, and in no other case")]
    [MemberData(nameof(TeamPairs))]
    public void ApprovedFieldsMatch_ComparesTheFallbackTeams(Guid? chosen, Guid? approved, bool expected) =>
        ImportBatchStateMachine.ApprovedFieldsMatch(3, 3, "aa", "aa", Policy, PolicyHash, ApprovalRecord, chosen, approved).Should().Be(expected);

    private static Entity TeamRow(ImportBatchStatus status, object? chosen, object? approved, Guid? chosenBy = null)
    {
        var approvedBefore = status is ImportBatchStatus.Approved or ImportBatchStatus.Failed;
        var row = Row(status, approvedMapping: approvedBefore ? 4 : null, approvedHash: approvedBefore ? "aaaa" : null,
            approval: approvedBefore ? ApprovalRecord : null, failureCode: status == ImportBatchStatus.Failed ? "LOAD_FAILED" : null);
        if (chosen is not null) row["sprk_fallbackteam"] = chosen;
        if (approved is not null) row["sprk_approvedfallbackteam"] = approved;
        if (chosenBy is { } person) row["sprk_fallbackteamby"] = new EntityReference("systemuser", person);
        return row;
    }

    private static EntityReference Team(Guid id) => new("team", id);

    /// <summary>What a column may hold that is no reference to a team.</summary>
    public static TheoryData<string> NoTeams() => new() { "a person", "a team with the empty id", "text", "a bare id" };

    private static object NoTeam(string kind) => kind switch
    {
        "a person" => new EntityReference("systemuser", TeamA),
        "a team with the empty id" => Team(Guid.Empty),
        "text" => TeamA.ToString("D"),
        _ => TeamA,
    };

    [Theory(DisplayName = "035: a value that is no team reference is never read as empty, on one side or on both")]
    [MemberData(nameof(NoTeams))]
    public async Task Snapshot_AValueThatIsNoTeam_NeverMatches(string kind)
    {
        foreach (var (chosen, approved) in new (object?, object?)[]
                 {
                     (NoTeam(kind), null), (null, NoTeam(kind)), (NoTeam(kind), NoTeam(kind)), (NoTeam(kind), Team(TeamA)),
                 })
        {
            var rig = new Rig(TeamRow(ImportBatchStatus.Approved, chosen, approved));

            (await rig.Store.ReadAsync(BatchId, TeamColumns, CancellationToken.None))!.ApprovedFieldsMatch.Should().BeFalse();
            (await rig.Store.ReadWithLoaderAsync(BatchId, [], CancellationToken.None))!.Batch.ApprovedFieldsMatch.Should().BeFalse();
            (await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None))
                .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
            rig.Updates.Should().BeEmpty();
        }
    }

    [Theory(DisplayName = "035: the approval holds only on a snapshot that was read with both team columns")]
    [InlineData("", false)]
    [InlineData("sprk_fallbackteam", false)]
    [InlineData("sprk_approvedfallbackteam", false)]
    [InlineData("sprk_fallbackteam,sprk_approvedfallbackteam", true)]
    public async Task Snapshot_ReadWithoutATeamColumn_NeverMatches(string read, bool expected)
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Approved, null, null));

        var snapshot = (await rig.Store.ReadAsync(BatchId, read.Split(','), CancellationToken.None))!;

        snapshot.ApprovedFieldsMatch.Should().Be(expected);
        (await rig.Store.TransitionAsync(snapshot, ImportBatchStatus.Loading, null, null, CancellationToken.None))
            .Outcome.Should().Be(expected ? ImportBatchTransitionOutcome.Applied : ImportBatchTransitionOutcome.WrongState);
    }

    [Fact(DisplayName = "035: an approval on a snapshot read without the chosen team is refused, also when the batch has none")]
    public async Task Store_ValidatedToApproved_OnASnapshotReadWithoutTheChosenTeam_IsRefused()
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated));
        var snapshot = (await rig.Store.ReadAsync(BatchId, ["sprk_approvedfallbackteam"], CancellationToken.None))!;

        (await rig.Store.TransitionAsync(snapshot, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    private static List<string[]> BatchColumnsRead(Rig rig) =>
        rig.Entities.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && (string)i.Arguments[0] == "sprk_importbatch")
            .Select(i => (string[])i.Arguments[2]).ToList();

    [Theory(DisplayName = "035: only a move that needs the approval asks for the team columns, so every other move works without them")]
    [InlineData(ImportBatchStatus.Validated, ImportBatchStatus.Approved, true)]
    [InlineData(ImportBatchStatus.Approved, ImportBatchStatus.Loading, true)]
    [InlineData(ImportBatchStatus.Failed, ImportBatchStatus.Loading, true)]
    [InlineData(ImportBatchStatus.Draft, ImportBatchStatus.Staged, false)]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStatus.Validated, false)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStatus.Loaded, false)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStatus.Failed, false)]
    [InlineData(ImportBatchStatus.Loaded, ImportBatchStatus.RolledBack, false)]
    public async Task Store_AMoveById_ReadsTheTeamsOnlyWhenItNeedsTheApproval(ImportBatchStatus from, ImportBatchStatus to, bool reads)
    {
        var rig = new Rig(TeamRow(from, null, null));

        var result = await rig.Store.TransitionAsync(
            BatchId, to, CodeFor(to), to == ImportBatchStatus.Approved ? FullApproval() : null, PersonFor(to), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        BatchColumnsRead(rig).Should().ContainSingle().Which.Intersect(TeamColumns).Should().HaveCount(reads ? 2 : 0);
    }

    [Fact(DisplayName = "035: a read without extra columns names none of the three columns; the loader read names both teams")]
    public async Task Store_ReadAsync_DoesNotNameTheTeamColumns_ReadWithLoaderDoes()
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Approved, Team(TeamA), Team(TeamA)));

        await rig.Store.ReadAsync(BatchId, null, CancellationToken.None);
        var loader = await rig.Store.ReadWithLoaderAsync(BatchId, [], CancellationToken.None);

        BatchColumnsRead(rig)[0].Should().NotContain(ImportBatchSecuredColumns.FallbackTeam);
        BatchColumnsRead(rig)[1].Should().Contain(TeamColumns).And.OnlyHaveUniqueItems();
        loader!.Batch.ApprovedFieldsMatch.Should().BeTrue();
        loader.Batch.FallbackTeamId.Should().Be(TeamA);
    }

    [Theory(DisplayName = "035: a load needs the chosen team to be the approved one")]
    [InlineData(ImportBatchStatus.Approved)]
    [InlineData(ImportBatchStatus.Failed)]
    public async Task Store_ALoad_NeedsTheChosenTeamToBeTheApprovedOne(ImportBatchStatus from)
    {
        foreach (var (chosen, approved, applied) in new (EntityReference?, EntityReference?, bool)[]
                 {
                     (Team(TeamA), Team(TeamA), true), (null, null, true),
                     (Team(TeamB), Team(TeamA), false), (Team(TeamA), null, false), (null, Team(TeamA), false),
                 })
        {
            var rig = new Rig(TeamRow(from, chosen, approved));

            (await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None))
                .Outcome.Should().Be(applied ? ImportBatchTransitionOutcome.Applied : ImportBatchTransitionOutcome.WrongState);
            rig.Updates.Should().HaveCount(applied ? 1 : 0);
        }
    }

    private static string WithoutTheTeamFact(string facts) =>
        facts.Replace($"\"{ImportBatchStore.ApprovalFactFallbackTeam}\"", "\"otherFact\"", StringComparison.Ordinal);

    [Theory(DisplayName = "035: the approval's Decision Record must state the approved team")]
    [InlineData("the same team", true)]
    [InlineData("another team", false)]
    [InlineData("none", false)]
    [InlineData("upper case", false)]
    [InlineData("a number", false)]
    [InlineData("no fact", false)]
    public async Task Store_ValidatedToApproved_WithATeam_NeedsTheRecordToStateIt(string fact, bool applied)
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Validated, Team(TeamA), null));
        rig.ApprovalFacts = fact switch
        {
            "the same team" => StatedFacts(fallbackTeam: TeamA.ToString("D")),
            "another team" => StatedFacts(fallbackTeam: TeamB.ToString("D")),
            "none" => StatedFacts(),
            "upper case" => StatedFacts(fallbackTeam: TeamA.ToString("D").ToUpperInvariant()),
            "a number" => StatedFacts(fallbackTeam: 1),
            _ => WithoutTheTeamFact(StatedFacts(fallbackTeam: TeamA.ToString("D"))),
        };
        var fields = FullApproval();
        fields["sprk_approvedfallbackteam"] = Team(TeamA);

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, fields, CancellationToken.None);

        result.Outcome.Should().Be(applied ? ImportBatchTransitionOutcome.Applied : ImportBatchTransitionOutcome.WrongState, fact);
        rig.Updates.Should().HaveCount(applied ? 1 : 0);
        if (applied) rig.Updates[0].Fields["sprk_approvedfallbackteam"].Should().BeEquivalentTo(Team(TeamA));
    }

    [Theory(DisplayName = "035: an approval without a team needs the record to state that there is none")]
    [InlineData("none", true)]
    [InlineData("a team", false)]
    [InlineData("empty text", false)]
    [InlineData("no fact", false)]
    public async Task Store_ValidatedToApproved_WithoutATeam_NeedsTheRecordToStateNone(string fact, bool applied)
    {
        var rig = new Rig(Row(ImportBatchStatus.Validated))
        {
            ApprovalFacts = fact switch
            {
                "none" => StatedFacts(),
                "a team" => StatedFacts(fallbackTeam: TeamA.ToString("D")),
                "empty text" => StatedFacts(fallbackTeam: ""),
                _ => WithoutTheTeamFact(StatedFacts()),
            },
        };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, FullApproval(), CancellationToken.None);

        result.Outcome.Should().Be(applied ? ImportBatchTransitionOutcome.Applied : ImportBatchTransitionOutcome.WrongState, fact);
        rig.Updates.Should().HaveCount(applied ? 1 : 0);
        if (applied) rig.Updates[0].Fields["sprk_approvedfallbackteam"].Should().Be(DBNull.Value, "none is written, never left out");
    }

    [Fact(DisplayName = "035: a re-map clears the approved team and keeps the chosen one and its author")]
    public async Task Store_ARemap_KeepsTheChosenTeamAndItsAuthor()
    {
        var table = new BatchTable(TeamRow(ImportBatchStatus.Approved, Team(TeamA), Team(TeamA), chosenBy: OtherPerson));

        (await table.Move(ImportBatchStatus.Staged)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);

        table.Stored.Contains("sprk_approvedfallbackteam").Should().BeFalse();
        table.Stored.GetAttributeValue<EntityReference>("sprk_fallbackteam").Id.Should().Be(TeamA);
        table.Stored.GetAttributeValue<EntityReference>("sprk_fallbackteamby").Id.Should().Be(OtherPerson);
    }

    private static async Task<ImportBatchSnapshot> TeamSnapshotAsync(Rig rig) =>
        (await rig.Store.ReadAsync(BatchId, ImportBatchSecuredColumns.FallbackTeam, CancellationToken.None))!;

    [Fact(DisplayName = "035: choosing a team stores it with the person, in one update on the version that was read")]
    public async Task SetFallbackTeam_StoresTheTeamAndThePerson_InOneConditionalUpdate()
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Staged, Team(TeamB), null, chosenBy: OtherPerson));

        var result = await rig.Store.SetFallbackTeamAsync(await TeamSnapshotAsync(rig), TeamA, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        var update = rig.Updates.Should().ContainSingle().Subject;
        update.Entity.Should().Be("sprk_importbatch");
        update.RowVersion.Should().Be(RowVersion);
        update.Fields.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_fallbackteam"] = Team(TeamA),
            ["sprk_fallbackteamby"] = new EntityReference("systemuser", Person),
        });
    }

    [Fact(DisplayName = "035: clearing the team records the person who cleared it, not the one who chose it")]
    public async Task SetFallbackTeam_ClearedByAnotherPerson_RecordsThatPerson()
    {
        var table = new BatchTable(TeamRow(ImportBatchStatus.Staged, Team(TeamA), null, chosenBy: Person));
        var snapshot = (await table.Store.ReadAsync(BatchId, ["sprk_fallbackteam"], CancellationToken.None))!;

        (await table.Store.SetFallbackTeamAsync(snapshot, null, OtherPerson, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);

        table.Stored.Contains("sprk_fallbackteam").Should().BeFalse();
        table.Stored.GetAttributeValue<EntityReference>("sprk_fallbackteamby").Id.Should().Be(OtherPerson);
    }

    [Fact(DisplayName = "035: the stored value again writes nothing, so the recorded person stays")]
    public async Task SetFallbackTeam_WithTheStoredValue_WritesNothing()
    {
        var held = new Rig(TeamRow(ImportBatchStatus.Staged, Team(TeamA), null, chosenBy: Person));
        var none = new Rig(TeamRow(ImportBatchStatus.Staged, null, null, chosenBy: Person));

        (await held.Store.SetFallbackTeamAsync(await TeamSnapshotAsync(held), TeamA, OtherPerson, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        (await none.Store.SetFallbackTeamAsync(await TeamSnapshotAsync(none), null, OtherPerson, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);

        held.Updates.Should().BeEmpty();
        none.Updates.Should().BeEmpty();
    }

    [Theory(DisplayName = "035: a stored value that is no team is not taken for an empty one: clearing it is written")]
    [MemberData(nameof(NoTeams))]
    public async Task SetFallbackTeam_OverAValueThatIsNoTeam_IsWritten(string kind)
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Staged, NoTeam(kind), null));

        (await rig.Store.SetFallbackTeamAsync(await TeamSnapshotAsync(rig), null, Person, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);

        rig.Updates.Should().ContainSingle().Which.Fields["sprk_fallbackteam"].Should().Be(DBNull.Value);
    }

    public static IEnumerable<object?[]> StatusesOtherThanStaged() =>
        AllStatuses.Where(s => s != ImportBatchStatus.Staged).Select(s => new object?[] { s }).Append([null]);

    [Theory(DisplayName = "035: the team changes only while the batch is Staged, the stored value again included")]
    [MemberData(nameof(StatusesOtherThanStaged))]
    public async Task SetFallbackTeam_InAnyOtherStatus_IsRefused(ImportBatchStatus? status)
    {
        var row = TeamRow(status ?? ImportBatchStatus.Staged, Team(TeamA), null, chosenBy: Person);
        if (status is null) row.Attributes.Remove("sprk_batchstatus");
        var rig = new Rig(row);
        var snapshot = await TeamSnapshotAsync(rig);

        foreach (var team in new Guid?[] { TeamB, TeamA, null })
        {
            var result = await rig.Store.SetFallbackTeamAsync(snapshot, team, OtherPerson, CancellationToken.None);
            result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
            result.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        }

        rig.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "035: a lost race is Changed, and is not tried again")]
    public async Task SetFallbackTeam_ALostRace_IsChanged()
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Staged, null, null)) { UpdateFault = () => new DBConcurrencyException("row changed") };

        var result = await rig.Store.SetFallbackTeamAsync(await TeamSnapshotAsync(rig), TeamA, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);
        result.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
        rig.Updates.Should().ContainSingle();
    }

    [Fact(DisplayName = "035: no person, the empty team id, a team column that was not read and a missing row version are refused before any I/O")]
    public async Task SetFallbackTeam_BadInputs_AreRefusedBeforeAnyIo()
    {
        var rig = new Rig(TeamRow(ImportBatchStatus.Staged, Team(TeamB), null));
        var snapshot = await TeamSnapshotAsync(rig);
        var unread = (await rig.Store.ReadAsync(BatchId, null, CancellationToken.None))!;
        var noVersion = new Rig(Row(ImportBatchStatus.Staged, rowVersion: null));
        var unversioned = await TeamSnapshotAsync(noVersion);
        rig.Entities.Invocations.Clear();
        noVersion.Entities.Invocations.Clear();

        // No person: refused for the stored value too, which would write nothing.
        foreach (var team in new Guid?[] { TeamA, TeamB, null })
        {
            var act = () => rig.Store.SetFallbackTeamAsync(snapshot, team, Guid.Empty, CancellationToken.None);
            (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("chosenBy");
        }

        var emptyTeam = () => rig.Store.SetFallbackTeamAsync(snapshot, Guid.Empty, Person, CancellationToken.None);
        (await emptyTeam.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("teamId");
        var notRead = () => rig.Store.SetFallbackTeamAsync(unread, TeamA, Person, CancellationToken.None);
        (await notRead.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("snapshot");
        var unconditional = () => noVersion.Store.SetFallbackTeamAsync(unversioned, TeamA, Person, CancellationToken.None);
        await unconditional.Should().ThrowAsync<InvalidOperationException>();

        rig.Entities.Invocations.Should().BeEmpty();
        noVersion.Entities.Invocations.Should().BeEmpty();
    }

    // ── Repeats ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Store_ARepeatedApproval_WithTheSameInputs_IsANoOpSuccess_AndWritesNothing()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa"));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, new Dictionary<string, object>
        {
            ["sprk_approvedmappingversion"] = 4,
            ["sprk_approvedreporthash"] = "aaaa",
        }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        result.Succeeded.Should().BeTrue();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ARepeatedApproval_WithDifferentInputs_IsWrongState()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa"));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, new Dictionary<string, object>
        {
            ["sprk_approvedmappingversion"] = 4,
            ["sprk_approvedreporthash"] = "bbbb",
        }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ARepeatThatCarriesNoInputs_IsRefused_ASecondLoadingClaimMustNotSucceed()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ARepeatedFailure_IsANoOpOnlyForTheSameCode()
    {
        var same = new Rig(Row(ImportBatchStatus.Failed, failureCode: "LOAD_FAILED"));
        (await same.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, "LOAD_FAILED", null, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        same.Updates.Should().BeEmpty();

        var other = new Rig(Row(ImportBatchStatus.Failed, failureCode: "LOAD_FAILED"));
        (await other.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, "VERIFY_FAILED", null, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        other.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ASelfMoveTheMachineAllows_IsWritten_NotSkipped()
    {
        // Staged to Staged is a re-stage: a real move, so the status time is refreshed.
        var rig = new Rig(Row(ImportBatchStatus.Staged));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null, null, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Should().ContainSingle();
    }

    [Fact]
    public async Task Store_DraftToDraft_WithMatchingInputs_IsStillRefused_NothingMovesABatchIntoDraft()
    {
        // The row holds mapping version 4 (Row's default): the input equals what is stored.
        var rig = new Rig(Row(ImportBatchStatus.Draft));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Draft, null,
            new Dictionary<string, object> { ["sprk_mappingversion"] = 4 }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    // ── Release order (D-ON-23): Verified, Baselining, Released ──────────────────────────────────────────────────

    private static Dictionary<string, object> Counts(int n, int m) =>
        new() { ["sprk_baselinedcount"] = n, ["sprk_willraisecount"] = m };

    [Fact]
    public async Task Store_VerifiedToReleased_IsRefused_ReleaseGoesThroughBaselining()
    {
        var rig = new Rig(Row(ImportBatchStatus.Verified, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        result.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_VerifiedToBaselining_IsApplied()
    {
        var rig = new Rig(Row(ImportBatchStatus.Verified));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Baselining, null, null, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue(100000010));
    }

    [Fact]
    public async Task Store_BaseliningToReleased_WithACompletedPassAndEqualCounts_IsApplied()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        var update = rig.Updates.Single();
        update.RowVersion.Should().Be(RowVersion);
        update.Fields["sprk_batchstatus"].Should().BeEquivalentTo(new OptionSetValue(100000007));
    }

    [Fact]
    public async Task Store_BaseliningToReleased_WithNoCompletedPass_IsRefused_AndNothingIsWritten()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(11, 2)] // N differs
    [InlineData(10, 3)] // M differs
    [InlineData(0, 0)]
    public async Task Store_BaseliningToReleased_WithCountsThatDifferFromTheStoredOnes_IsRefused(int n, int m)
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(n, m), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_BaseliningToReleased_WithNoConfirmedCounts_OrOnlyOne_IsRefused()
    {
        var stored = Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2);

        foreach (var fields in new IReadOnlyDictionary<string, object>?[]
                 {
                     null,
                     new Dictionary<string, object> { ["sprk_baselinedcount"] = 10 },
                     new Dictionary<string, object> { ["sprk_willraisecount"] = 2 },
                     new Dictionary<string, object> { ["sprk_baselinedcount"] = "10", ["sprk_willraisecount"] = "2" },
                 })
        {
            var rig = new Rig(stored);
            var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, fields, Person, CancellationToken.None);
            result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
            rig.Updates.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Store_BaseliningToReleased_WhenTheStoredCountsAreNotSet_IsRefused_EvenForZero()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(0, 0), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_BaseliningToReleased_LosesToARowVersionChange_AsBatchChanged()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2))
        {
            UpdateFault = () => new DBConcurrencyException("row changed"),
        };

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);
        result.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
    }

    [Fact]
    public async Task Store_ARepeatedBaseliningWithEqualInputs_IsANoOp_ADifferentOneIsNot_AndNoInputsIsANoOpToo()
    {
        var same = new Rig(Row(ImportBatchStatus.Baselining, baselined: 10, willRaise: 2));
        (await same.Store.TransitionAsync(BatchId, ImportBatchStatus.Baselining, null, Counts(10, 2), CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        same.Updates.Should().BeEmpty();

        var other = new Rig(Row(ImportBatchStatus.Baselining, baselined: 10, willRaise: 2));
        (await other.Store.TransitionAsync(BatchId, ImportBatchStatus.Baselining, null, Counts(10, 3), CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        other.Updates.Should().BeEmpty();

        // 036b review: Baselining is not a claim, so a bare retry converges (ADR-017).
        var bare = new Rig(Row(ImportBatchStatus.Baselining, baselined: 10, willRaise: 2));
        (await bare.Store.TransitionAsync(BatchId, ImportBatchStatus.Baselining, null, null, CancellationToken.None))
            .Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        bare.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_ARepeatedRelease_WithEqualCounts_IsANoOp_ReleasedIsEnterable()
    {
        var rig = new Rig(Row(ImportBatchStatus.Released, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2, person: Person));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null, Counts(10, 2), Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
        rig.Updates.Should().BeEmpty();
    }

    // ── Inputs ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Store_BadInputs_ThrowBeforeAnyIo()
    {
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        foreach (var act in new Func<Task>[]
                 {
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, null, null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, " ", null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Failed, new string('x', 101), null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, "SURPRISE", null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, (ImportBatchStatus)7, null, null, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, null,
                         new Dictionary<string, object> { ["sprk_batchstatus"] = new OptionSetValue(100000007) }, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, null,
                         new Dictionary<string, object> { ["sprk_failurecode"] = "X" }, CancellationToken.None),
                     () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loaded, null,
                         new Dictionary<string, object> { ["sprk_statuschangedon"] = Now.UtcDateTime }, CancellationToken.None),
                 })
        {
            await act.Should().ThrowAsync<ArgumentException>();
        }

        rig.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Updates.Should().BeEmpty();
    }

    // ── 036b review fixes: the store ─────────────────────────────────────────────────────────────────────────────

    /// <summary>A batch row the store reads and conditionally updates, as Dataverse would (DBNull clears; the version moves on).</summary>
    private sealed class BatchTable
    {
        public Entity Stored { get; }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        public ImportBatchStore Store { get; }

        public BatchTable(Entity row)
        {
            Stored = row;
            Entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromResult(CopyOf(Stored)));
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    "sprk_importbatch", BatchId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    if (Stored.RowVersion != version) return Task.FromException(new DBConcurrencyException("row changed"));
                    foreach (var (column, value) in fields)
                    {
                        if (value is DBNull) Stored.Attributes.Remove(column);
                        else Stored[column] = value;
                    }

                    Stored.RowVersion = (long.Parse(Stored.RowVersion!) + 1).ToString();
                    return Task.CompletedTask;
                });
            SetUpApprovals(Entities, () => _ => BatchId);
            Store = new ImportBatchStore(Entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStore>.Instance);
        }

        public Task<ImportBatchTransitionResult> Move(ImportBatchStatus to, string? code = null, Dictionary<string, object>? fields = null) =>
            Store.TransitionAsync(BatchId, to, code, fields, PersonFor(to), CancellationToken.None);

        private static Entity CopyOf(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (key, value) in source.Attributes) copy[key] = value;
            return copy;
        }
    }

    [Fact]
    public async Task Store_AReRunAfterAFailure_StartsANewPass_AReleaseNeverConfirmsAgainstTheOldPass()
    {
        // A batch whose first baseline pass completed (N 10, M 2), then failed, and is loaded again under the same approval.
        var table = new BatchTable(Row(ImportBatchStatus.Baselining, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord,
            baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        (await table.Move(ImportBatchStatus.Failed, "BASELINE_FAILED")).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        (await table.Move(ImportBatchStatus.Loading)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        (await table.Move(ImportBatchStatus.Loaded)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        (await table.Move(ImportBatchStatus.Verified)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        (await table.Move(ImportBatchStatus.Baselining)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);

        table.Stored.Attributes.Keys.Should().NotContain(new[] { "sprk_baselinepasscompletedon", "sprk_baselinedcount", "sprk_willraisecount" },
            "Verified to Baselining starts a new pass from nothing");

        // Must fire: the old pass's counts no longer release the batch.
        (await table.Move(ImportBatchStatus.Released, fields: Counts(10, 2))).Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);

        // The new pass completes (its own write) with other counts.
        table.Stored["sprk_baselinepasscompletedon"] = Now.UtcDateTime.AddHours(1);
        table.Stored["sprk_baselinedcount"] = 7;
        table.Stored["sprk_willraisecount"] = 1;

        (await table.Move(ImportBatchStatus.Released, fields: Counts(10, 2))).Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        // Must not fire: the new pass's counts release it.
        (await table.Move(ImportBatchStatus.Released, fields: Counts(7, 1))).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
    }

    [Fact]
    public async Task Store_VerifiedToBaselining_CannotAlsoSupplyThePassColumns()
    {
        var rig = new Rig(Row(ImportBatchStatus.Verified));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Baselining, null, Counts(10, 2), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    public static IEnumerable<object[]> ApprovalColumnValues() =>
    [
        ["sprk_approvedmappingversion", 4],
        ["sprk_approvedreporthash", "aaaa"],
        ["sprk_approval", new EntityReference("sprk_decisionrecord", Guid.Parse("03600000-0000-4000-8000-0000000000aa"))],
        ["sprk_triggerpolicyhash", PolicyHash],
        ["sprk_approvedfallbackteam", DBNull.Value],
    ];

    [Theory]
    [MemberData(nameof(ApprovalColumnValues))]
    public async Task Store_DraftToStaged_CarryingAnApprovalColumn_IsRefused_AndNothingIsWritten(string column, object value)
    {
        var rig = new Rig(Row(ImportBatchStatus.Draft));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Staged, null,
            new Dictionary<string, object> { [column] = value }, Person, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(ApprovalColumnValues))]
    public async Task Store_ValidatedToApproved_CarryingAnApprovalColumn_IsWritten(string column, object value)
    {
        // Must not fire: the approval columns belong to the move that writes them (a whole, matching approval: the gate review).
        var rig = new Rig(Row(ImportBatchStatus.Validated));
        var fields = FullApproval();
        fields[column] = value;

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Approved, null, fields, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields.Should().ContainKey(column);
    }

    [Fact]
    public async Task Store_ApprovedToLoading_WithANewTriggerPolicy_IsRefused_AndNothingIsWritten()
    {
        var rig = new Rig(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord));

        foreach (var fields in new[]
                 {
                     new Dictionary<string, object> { ["sprk_triggerpolicy"] = "{\"preset\":\"delta\"}" },
                     new Dictionary<string, object> { ["sprk_triggerpolicyhash"] = "ffff" },
                     new Dictionary<string, object> { ["sprk_reporthash"] = "bbbb" },
                     new Dictionary<string, object> { ["sprk_mappingversion"] = 5 },
                 })
        {
            var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null, fields, CancellationToken.None);
            await act.Should().ThrowAsync<ArgumentException>();
        }

        rig.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Validated)]
    public async Task Store_TheValidateColumns_AreWrittenOnAMoveIntoValidated(ImportBatchStatus from)
    {
        // Must not fire: the job writes the mapping version, the report hash and the expanded policy at validate.
        var rig = new Rig(Row(from));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Validated, null, new Dictionary<string, object>
        {
            ["sprk_mappingversion"] = 5,
            ["sprk_reporthash"] = "bbbb",
            ["sprk_triggerpolicy"] = Policy,
        }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        rig.Updates.Single().Fields.Keys.Should().Contain(new[] { "sprk_mappingversion", "sprk_reporthash", "sprk_triggerpolicy" });
    }

    public static IEnumerable<object[]> AllPairs() => Matrix().Select(row => new[] { row[0], row[1] });

    [Theory]
    [MemberData(nameof(AllPairs))]
    public async Task Store_OwnerIdThePolicyRequestOrTheChosenTeam_InFields_IsRefusedOnEveryMove_BeforeAnyIo(ImportBatchStatus from, ImportBatchStatus to)
    {
        var rig = new Rig(Row(from));

        foreach (var fields in new[]
                 {
                     new Dictionary<string, object> { ["ownerid"] = new EntityReference("team", Guid.NewGuid()) },
                     new Dictionary<string, object> { ["sprk_triggerpolicyrequest"] = "{\"preset\":\"initial-import\"}" },
                     new Dictionary<string, object> { ["sprk_fallbackteam"] = Team(TeamA) },
                     new Dictionary<string, object> { ["sprk_fallbackteamby"] = new EntityReference("systemuser", Person) },
                 })
        {
            var act = () => rig.Store.TransitionAsync(BatchId, to, CodeFor(to), fields, PersonFor(to), CancellationToken.None);
            await act.Should().ThrowAsync<ArgumentException>($"{from} to {to}");
        }

        rig.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public void Snapshot_CannotBeBuiltOrChangedOutsideTheStore()
    {
        // `snapshot with { Status = Approved }` plus the real row version would bypass the state check. No public constructor and no
        // public or protected setter: only the store's read builds one (internals are visible to this test assembly only).
        var type = typeof(ImportBatchSnapshot);
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;

        type.GetConstructors(flags).Should().BeEmpty();
        type.GetProperties(flags).Where(p => p.SetMethod is not null).Should().NotBeEmpty()
            .And.OnlyContain(p => !p.SetMethod!.IsPublic && !p.SetMethod.IsFamily && !p.SetMethod.IsFamilyOrAssembly);
    }

    [Fact]
    public async Task Store_ARepeatedLoadingClaim_IsRefused_EvenWithEqualInputs()
    {
        // The row holds mapping version 4 (Row's default): the input equals what is stored.
        var rig = new Rig(Row(ImportBatchStatus.Loading));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Loading, null,
            new Dictionary<string, object> { ["sprk_mappingversion"] = 4 }, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, "a claim is never a no-op: two runners must not both own the load");
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_TwoRunnersClaimingTheLoad_OnlyOneSucceeds()
    {
        var table = new BatchTable(Row(ImportBatchStatus.Approved, approvedMapping: 4, approvedHash: "aaaa", approval: ApprovalRecord));

        var first = await table.Move(ImportBatchStatus.Loading);
        var second = await table.Move(ImportBatchStatus.Loading);

        first.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        second.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        second.Succeeded.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(NoOpRepeatStatuses))]
    public async Task Store_ABareRetryOfANonClaimMove_IsANoOp_NotAConflict(ImportBatchStatus status)
    {
        var rig = new Rig(Row(status, person: Person));

        var result = await rig.Store.TransitionAsync(BatchId, status, null, null, PersonFor(status), CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp, $"{status} to {status} with no inputs (ADR-017)");
        result.Succeeded.Should().BeTrue();
        rig.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Store_LoadingToLoaded_RetriedBare_IsANoOp()
    {
        var table = new BatchTable(Row(ImportBatchStatus.Loading));

        (await table.Move(ImportBatchStatus.Loaded)).Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        (await table.Move(ImportBatchStatus.Loaded)).Outcome.Should().Be(ImportBatchTransitionOutcome.NoOp);
    }

    [Fact]
    public async Task Store_ConfirmedCountsSuppliedAsLong_AreWrittenAsWholeNumbers()
    {
        var rig = new Rig(Row(ImportBatchStatus.Baselining, baselinePassCompletedOn: Now.UtcDateTime, baselined: 10, willRaise: 2));

        var result = await rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Released, null,
            new Dictionary<string, object> { ["sprk_baselinedcount"] = 10L, ["sprk_willraisecount"] = 2L }, Person, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied);
        var write = rig.Updates.Single().Fields;
        write["sprk_baselinedcount"].Should().BeOfType<int>().Which.Should().Be(10);
        write["sprk_willraisecount"].Should().BeOfType<int>().Which.Should().Be(2);
    }

    [Theory]
    [InlineData(2147483648L)]
    [InlineData(-1L)]
    public async Task Store_ACountOutsideTheWholeNumberRange_IsRefused_AndNothingIsWritten(long count)
    {
        var rig = new Rig(Row(ImportBatchStatus.Loaded));

        var act = () => rig.Store.TransitionAsync(BatchId, ImportBatchStatus.Verified, null,
            new Dictionary<string, object> { ["sprk_baselinedcount"] = count }, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Updates.Should().BeEmpty();
    }

    // ── Stage runs ───────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid OtherBatchId = Guid.Parse("03600000-0000-4000-8000-0000000000b2");
    private static readonly Guid Person = Guid.Parse("03600000-0000-4000-8000-0000000000c1");
    private static readonly Guid ApproverTeam = Guid.Parse("03600000-0000-4000-8000-0000000000d1");

    /// <summary>An in-memory <c>sprk_processingjob</c> table that models primary keys and row versions.</summary>
    private sealed class RunTable
    {
        public Dictionary<Guid, Entity> Rows { get; } = [];

        public Exception? CreateFault { get; set; }

        public Exception? ReadFault { get; set; }

        /// <summary>Runs just before an update is applied: lets a test play another writer that changed the row meanwhile.</summary>
        public Action<Guid>? BeforeUpdate { get; set; }

        public int Creates { get; private set; }

        public List<(Guid Id, string RowVersion, Dictionary<string, object> Fields)> Updates { get; } = [];

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        public FakeTimeProvider Clock { get; } = new(Now);

        public ImportBatchStageRuns Runs { get; }

        public RunTable()
        {
            Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .Returns((Entity row, CancellationToken _) =>
                {
                    if (CreateFault is not null) return Task.FromException<Guid>(CreateFault);
                    var stored = Copy(row);
                    stored.RowVersion = "1";
                    if (!Rows.TryAdd(row.Id, stored)) return Task.FromException<Guid>(new InvalidOperationException("duplicate key"));
                    Creates++;
                    return Task.FromResult(row.Id);
                });
            Entities.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string[] _, CancellationToken _) =>
                {
                    if (ReadFault is not null) return Task.FromException<Entity>(ReadFault);
                    return Rows.TryGetValue(id, out var row)
                        ? Task.FromResult(Copy(row))
                        : Task.FromException<Entity>(new FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist")));
                });
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    "sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    BeforeUpdate?.Invoke(id);
                    var row = Rows[id];
                    if (row.RowVersion != version) return Task.FromException(new DBConcurrencyException("row changed"));
                    foreach (var (column, value) in fields) row[column] = value;
                    row.RowVersion = (long.Parse(row.RowVersion) + 1).ToString();
                    Updates.Add((id, version, fields));
                    return Task.CompletedTask;
                });
            Runs = new ImportBatchStageRuns(Entities.Object, Clock, NullLogger<ImportBatchStageRuns>.Instance);
        }

        /// <summary>Seeds a run row as the BFF's creator would have written it (type 8), with the given status.</summary>
        public Guid Seed(Guid batchId, string stage = "load", int attempt = 1, int status = 0, int jobType = 8, string? rowVersion = "1")
        {
            var id = ImportBatchStageRuns.RunIdFor(batchId, stage, attempt);
            Rows[id] = new Entity("sprk_processingjob", id)
            {
                RowVersion = rowVersion,
                ["sprk_jobtype"] = new OptionSetValue(jobType),
                ["sprk_status"] = new OptionSetValue(status),
                ["sprk_importbatch"] = new EntityReference("sprk_importbatch", batchId),
                ["sprk_currentstage"] = stage,
                ["sprk_idempotencykey"] = ImportBatchStageRuns.IdempotencyKeyFor(batchId, stage, attempt),
            };
            return id;
        }

        public int Status(Guid id) => Rows[id].GetAttributeValue<OptionSetValue>("sprk_status").Value;

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (key, value) in source.Attributes) copy[key] = value;
            return copy;
        }
    }

    // ── Adoption (the job's side) ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void StageRun_StatusConstants_MatchTheProcessingJobChoice()
    {
        ImportBatchStageRuns.StatusQueued.Should().Be((int)ProcessingJobStatus.Pending);
        ImportBatchStageRuns.StatusRunning.Should().Be((int)ProcessingJobStatus.InProgress);
        ImportBatchStageRuns.StatusCompleted.Should().Be((int)ProcessingJobStatus.Completed);
        ImportBatchStageRuns.StatusFailed.Should().Be((int)ProcessingJobStatus.Failed);
    }

    [Fact]
    public async Task Adopt_TheMatchingRunAndBatch_MovesQueuedToRunning_InOneConditionalUpdate()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, "load");

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Code.Should().BeNull();
        result.Stage.Should().Be("load");
        table.Status(runId).Should().Be(1);
        var update = table.Updates.Should().ContainSingle().Which;
        update.Id.Should().Be(runId);
        update.RowVersion.Should().Be("1", "the write is conditioned on the version the read saw");
        update.Fields.Keys.Should().BeEquivalentTo(new[] { "sprk_status", "sprk_starteddate" }, "the job writes no person column");
        update.Fields["sprk_starteddate"].Should().Be(Now.UtcDateTime);
        table.Creates.Should().Be(0);
        table.Entities.Verify(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never,
            "an unconditional update would let two executions both adopt");
    }

    [Fact]
    public async Task Adopt_ASecondExecution_AdoptingTheSameRun_Fails_NothingIsCreatedOrChanged()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId);

        var first = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);
        var second = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        first.Succeeded.Should().BeTrue();
        second.Succeeded.Should().BeFalse();
        second.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().ContainSingle("only the first adoption wrote");
        table.Creates.Should().Be(0);
    }

    [Fact]
    public async Task Adopt_AnUnknownRunId_FailsClosed_AndCreatesNothing()
    {
        var table = new RunTable();
        table.Seed(BatchId);

        var result = await table.Runs.AdoptAsync(Guid.NewGuid(), BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().BeEmpty();
        table.Creates.Should().Be(0);
        table.Rows.Should().ContainSingle();
    }

    [Fact]
    public async Task Adopt_AMatchingRunIdWithADifferentBatchId_FailsClosed_AndLeavesTheRunQueued()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId);

        var result = await table.Runs.AdoptAsync(runId, OtherBatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Status(runId).Should().Be(0);
        table.Updates.Should().BeEmpty();
        table.Creates.Should().Be(0);
    }

    [Fact]
    public async Task Adopt_ARunAlreadyRunning_FailsClosed()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: ImportBatchStageRuns.StatusRunning);

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusCompleted)]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    public async Task Adopt_ARunThatAlreadyEnded_FailsClosed(int status)
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: status);

        (await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None)).Succeeded.Should().BeFalse();
        table.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Adopt_ARowThatIsNotAnOnboardingStageRun_FailsClosed()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, jobType: 7); // an intake run row

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Adopt_ARowVersionChangeBetweenReadAndUpdate_FailsClosed_TheRunStaysQueued()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId);
        // Another execution adopts the run between this one's read and its update: the version moves on.
        table.BeforeUpdate = id => table.Rows[id].RowVersion = "2";

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().BeEmpty("the conditional update was refused, so nothing was written");
        table.Status(runId).Should().Be(0);
        table.Creates.Should().Be(0);
    }

    [Fact]
    public async Task Adopt_ARowReadWithNoVersion_IsNeverAdoptedUnconditionally()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, rowVersion: null);

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        table.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Adopt_AReadFaultThatIsNotNotFound_Propagates_ItIsNotAMissingRun()
    {
        var table = new RunTable { ReadFault = new TimeoutException("throttled") };
        var runId = ImportBatchStageRuns.RunIdFor(BatchId, "load", 1);

        var act = () => table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        table.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Adopt_AnEmptyRunOrBatchId_FailsClosed_BeforeAnyRead()
    {
        var table = new RunTable();

        (await table.Runs.AdoptAsync(Guid.Empty, BatchId, "load", CancellationToken.None)).Succeeded.Should().BeFalse();
        (await table.Runs.AdoptAsync(ImportBatchStageRuns.RunIdFor(BatchId, "load", 1), Guid.Empty, "load", CancellationToken.None)).Succeeded.Should().BeFalse();
        table.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FindQueued_ReturnsTheQueuedRunOfTheBatch_AndNullForEveryOtherCase()
    {
        var table = new RunTable();
        var queued = table.Seed(BatchId, "load");
        var running = table.Seed(BatchId, "verify", status: ImportBatchStageRuns.StatusRunning);

        var found = await table.Runs.FindQueuedAsync(queued, BatchId, "load", CancellationToken.None);
        found.Should().NotBeNull();
        found!.Stage.Should().Be("load");
        found.BatchId.Should().Be(BatchId);
        found.RowVersion.Should().Be("1");

        (await table.Runs.FindQueuedAsync(running, BatchId, "verify", CancellationToken.None)).Should().BeNull("a running run is not queued");
        (await table.Runs.FindQueuedAsync(queued, OtherBatchId, "load", CancellationToken.None)).Should().BeNull("another batch's run is not found");
        (await table.Runs.FindQueuedAsync(Guid.NewGuid(), BatchId, "load", CancellationToken.None)).Should().BeNull("an unknown run is not found");
        table.Updates.Should().BeEmpty("finding writes nothing");
    }

    [Fact]
    public async Task Adopt_ARunOfAnotherStage_FailsClosed_AndLeavesItQueued()
    {
        // `--stage load --correlation-id <the validate run>`: the run id and batch match, the stage does not.
        var table = new RunTable();
        var validateRun = table.Seed(BatchId, "validate");

        var result = await table.Runs.AdoptAsync(validateRun, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Status(validateRun).Should().Be(0);
        table.Updates.Should().BeEmpty();
        (await table.Runs.FindQueuedAsync(validateRun, BatchId, "load", CancellationToken.None)).Should().BeNull();

        // Must not fire: the same run adopted for its own stage.
        (await table.Runs.AdoptAsync(validateRun, BatchId, "validate", CancellationToken.None)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task Adopt_ARunSetBackToPendingAfterItStarted_IsNeverAdoptedAgain()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, "load");
        table.Rows[runId]["sprk_starteddate"] = Now.UtcDateTime.AddMinutes(-5);

        var result = await table.Runs.AdoptAsync(runId, BatchId, "load", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_QUEUED");
        table.Updates.Should().BeEmpty();
        (await table.Runs.FindQueuedAsync(runId, BatchId, "load", CancellationToken.None)).Should().BeNull();
    }

    // ── Completion (the job's side) ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Complete_ARunningRun_IsCompleted_WithItsEndDate_AndNoPerson()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: ImportBatchStageRuns.StatusRunning);

        var result = await table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Completed, null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        table.Status(runId).Should().Be(2);
        var update = table.Updates.Should().ContainSingle().Which;
        update.Fields.Keys.Should().BeEquivalentTo(new[] { "sprk_status", "sprk_completeddate" });
    }

    [Fact]
    public async Task Complete_AFailedStage_RecordsTheStableCode()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: ImportBatchStageRuns.StatusRunning);

        var result = await table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Failed, "LOAD_THROTTLED", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        table.Status(runId).Should().Be(3);
        table.Updates.Single().Fields["sprk_errorcode"].Should().Be("LOAD_THROTTLED");
    }

    [Fact]
    public async Task Complete_ARunThatIsNotRunning_AnotherBatchsRun_OrAnUnknownRun_FailsClosed()
    {
        var table = new RunTable();
        var queued = table.Seed(BatchId, "load");
        var running = table.Seed(BatchId, "verify", status: ImportBatchStageRuns.StatusRunning);

        foreach (var (run, batch) in new[] { (queued, BatchId), (running, OtherBatchId), (Guid.NewGuid(), BatchId) })
        {
            var result = await table.Runs.CompleteAsync(run, batch, ImportBatchStageRunOutcome.Completed, null, CancellationToken.None);
            result.Succeeded.Should().BeFalse();
            result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_RUNNING");
        }

        table.Updates.Should().BeEmpty();
        table.Status(queued).Should().Be(0);
        table.Status(running).Should().Be(1);
    }

    [Fact]
    public async Task Complete_ARowVersionChangeBetweenReadAndUpdate_FailsClosed()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: ImportBatchStageRuns.StatusRunning);
        table.BeforeUpdate = id => table.Rows[id].RowVersion = "9";

        var result = await table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Completed, null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Code.Should().Be("ONBOARDING_STAGE_RUN_NOT_RUNNING");
        table.Updates.Should().BeEmpty();
        table.Status(runId).Should().Be(1);
    }

    [Fact]
    public async Task Complete_BadFailureInputs_ThrowBeforeAnyIo()
    {
        var table = new RunTable();
        var runId = table.Seed(BatchId, status: ImportBatchStageRuns.StatusRunning);

        foreach (var act in new Func<Task>[]
                 {
                     () => table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Failed, null, CancellationToken.None),
                     () => table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Failed, " ", CancellationToken.None),
                     () => table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Failed, new string('x', 101), CancellationToken.None),
                     () => table.Runs.CompleteAsync(runId, BatchId, ImportBatchStageRunOutcome.Completed, "SURPRISE", CancellationToken.None),
                 })
        {
            await act.Should().ThrowAsync<ArgumentException>();
        }

        table.Updates.Should().BeEmpty();
        table.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── The run's identity ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void StageRun_TheIdAndKey_AreKeyedOnBatchStageAndAttempt()
    {
        var id = ImportBatchStageRuns.RunIdFor(BatchId, "load", 1);

        id.Should().Be(ImportBatchStageRuns.RunIdFor(BatchId, "load", 1));
        new[] { ImportBatchStageRuns.RunIdFor(BatchId, "load", 2), ImportBatchStageRuns.RunIdFor(BatchId, "verify", 1), ImportBatchStageRuns.RunIdFor(OtherBatchId, "load", 1) }
            .Should().NotContain(id).And.OnlyHaveUniqueItems();
        ImportBatchStageRuns.IdempotencyKeyFor(BatchId, "load", 1).Length.Should().BeLessThanOrEqualTo(64, "the column holds 64 characters");
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("Load", 1)]
    [InlineData("1load", 1)]
    [InlineData("load stage", 1)]
    [InlineData("load", 0)]
    [InlineData("load", -1)]
    public void StageRun_ABadKey_Throws(string stage, int attempt) =>
        FluentActions.Invoking(() => ImportBatchStageRuns.RunIdFor(BatchId, stage, attempt)).Should().Throw<ArgumentException>();

    [Fact]
    public void StageRun_AnEmptyBatch_Throws() =>
        FluentActions.Invoking(() => ImportBatchStageRuns.RunIdFor(Guid.Empty, "load", 1)).Should().Throw<ArgumentException>();

    [Fact]
    public void StageRun_TheJobsStore_HasNoCreate_AndNoMemberThatTakesAnOwner()
    {
        var methods = typeof(ImportBatchStageRuns).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .ToList();

        methods.Select(m => m.Name).Should().NotContain(name => name.StartsWith("Create") || name.StartsWith("Start"));
        methods.SelectMany(m => m.GetParameters()).Select(p => p.Name!).Should().NotContain(
            name => name.Contains("owner", StringComparison.OrdinalIgnoreCase) || name.Contains("team", StringComparison.OrdinalIgnoreCase));
    }

    // ── The BFF's create (OnboardingStageRunCreator) ─────────────────────────────────────────────────────────────

    private sealed class CreatorRig
    {
        public RunTable Table { get; } = new();

        public Mock<IRecordOwnershipResolver> Resolver { get; } = new(MockBehavior.Strict);

        public List<RecordOwnershipContext> Asked { get; } = [];

        public RecordOwnerResolution Answer { get; set; } = RecordOwnerResolution.Owned(ApproverTeam);

        public OnboardingStageRunCreator Creator { get; }

        public CreatorRig()
        {
            Resolver.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .Returns((RecordOwnershipContext context, CancellationToken _) =>
                {
                    Asked.Add(context);
                    return Task.FromResult(Answer);
                });
            Creator = new OnboardingStageRunCreator(Table.Entities.Object, Resolver.Object, NullLogger<OnboardingStageRunCreator>.Instance);
        }
    }

    [Fact]
    public async Task Create_WritesOneQueuedOnboardingRun_OwnedByTheResolversTeam_WithTheCallingPersonInBothColumns()
    {
        var rig = new CreatorRig();

        var start = await rig.Creator.CreateRunAsync(BatchId, "validate", 1, Person, CancellationToken.None);

        start.Created.Should().BeTrue();
        var row = rig.Table.Rows.Should().ContainSingle().Which.Value;
        row.Id.Should().Be(start.RunId).And.Be(ImportBatchStageRuns.RunIdFor(BatchId, "validate", 1));
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(8);
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(ImportBatchStageRuns.StatusQueued);
        row.GetAttributeValue<EntityReference>("sprk_importbatch").Should().BeEquivalentTo(new EntityReference("sprk_importbatch", BatchId));
        row.GetAttributeValue<string>("sprk_currentstage").Should().Be("validate");
        row.GetAttributeValue<string>("sprk_idempotencykey").Should().Be(ImportBatchStageRuns.IdempotencyKeyFor(BatchId, "validate", 1));
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be(start.RunId.ToString("D"), "the run id is the job's --correlation-id");
        row.GetAttributeValue<string>("sprk_correlationid").Length.Should().BeLessThanOrEqualTo(ImportBatchStageRuns.MaxCorrelationIdLength);

        var owner = row.GetAttributeValue<EntityReference>("ownerid");
        owner.LogicalName.Should().Be("team");
        owner.Id.Should().Be(ApproverTeam, "the owner is the team the resolver gave, never one the caller named");

        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().BeEquivalentTo(new EntityReference("systemuser", Person));
        row.GetAttributeValue<EntityReference>("sprk_initiatedby").Should().BeEquivalentTo(new EntityReference("systemuser", Person));
    }

    [Fact]
    public async Task Create_AsksTheResolverOnce_OverTheRunsOwnImportBatchLookup()
    {
        var rig = new CreatorRig();

        await rig.Creator.CreateRunAsync(BatchId, "validate", 1, Person, CancellationToken.None);

        var asked = rig.Asked.Should().ContainSingle().Which;
        asked.ChildEntityLogicalName.Should().Be("sprk_processingjob");
        asked.TargetEntityLogicalName.Should().Be("sprk_importbatch");
        asked.TargetRecordId.Should().Be(BatchId);
    }

    [Fact]
    public async Task Create_AResolverRefusal_RaisesItsCode_AndWritesNoRow()
    {
        var rig = new CreatorRig
        {
            Answer = RecordOwnerResolution.Refused(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved, "the approver team does not resolve"),
        };

        var act = () => rig.Creator.CreateRunAsync(BatchId, "validate", 1, Person, CancellationToken.None);

        var thrown = (await act.Should().ThrowAsync<OnboardingStageRunOwnerRefusedException>()).Which;
        thrown.RefusalCode.Should().Be(RecordOwnerRefusal.ImportBatchApproverTeamUnresolved);
        thrown.RunId.Should().Be(ImportBatchStageRuns.RunIdFor(BatchId, "validate", 1));
        rig.Table.Rows.Should().BeEmpty();
        rig.Table.Creates.Should().Be(0);
        rig.Table.Entities.Verify(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_WithNoCallingPerson_Throws_BeforeTheResolverOrAnyWrite()
    {
        var rig = new CreatorRig();

        var act = () => rig.Creator.CreateRunAsync(BatchId, "validate", 1, Guid.Empty, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Asked.Should().BeEmpty();
        rig.Table.Rows.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("Load", 1)]
    [InlineData("load", 0)]
    public async Task Create_ABadKey_Throws_BeforeTheResolverOrAnyWrite(string stage, int attempt)
    {
        var rig = new CreatorRig();

        var act = () => rig.Creator.CreateRunAsync(BatchId, stage, attempt, Person, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Asked.Should().BeEmpty();
        rig.Table.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_TheSameCreateRepeated_WritesNoSecondRow()
    {
        var rig = new CreatorRig();

        var first = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);
        var second = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        first.Created.Should().BeTrue();
        second.Created.Should().BeFalse();
        second.RunId.Should().Be(first.RunId);
        rig.Table.Rows.Should().HaveCount(1);
        rig.Table.Creates.Should().Be(1);
    }

    [Fact]
    public async Task Create_ANewAttempt_AStage_OrABatch_IsAnotherRow()
    {
        var rig = new CreatorRig();

        await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);
        await rig.Creator.CreateRunAsync(BatchId, "load", 2, Person, CancellationToken.None);
        await rig.Creator.CreateRunAsync(BatchId, "verify", 1, Person, CancellationToken.None);
        await rig.Creator.CreateRunAsync(OtherBatchId, "load", 1, Person, CancellationToken.None);

        rig.Table.Rows.Should().HaveCount(4);
        rig.Table.Rows.Values.Select(r => r.GetAttributeValue<string>("sprk_idempotencykey")).Distinct().Should().HaveCount(4);
    }

    [Fact]
    public async Task Create_ARowAtTheRunsIdThatIsAnotherBatchs_IsNotTreatedAsTheRun()
    {
        var rig = new CreatorRig();
        var runId = ImportBatchStageRuns.RunIdFor(BatchId, "load", 1);
        rig.Table.Rows[runId] = new Entity("sprk_processingjob", runId)
        {
            RowVersion = "1",
            ["sprk_jobtype"] = new OptionSetValue(7),
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", Guid.NewGuid()),
            ["sprk_currentstage"] = "load",
        };

        var act = () => rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not stage run*");
    }

    public enum ExistingOwner
    {
        None,
        AnotherTeam,
        AUser,
    }

    [Theory]
    [InlineData(ExistingOwner.None)]
    [InlineData(ExistingOwner.AnotherTeam)]
    [InlineData(ExistingOwner.AUser)]
    public async Task Create_ARowAtTheRunsIdNotOwnedByTheResolvedTeam_IsNeverReused(ExistingOwner existing)
    {
        // The run's id, batch, stage and key match, but it was not written by this creator under the batch's team.
        var rig = new CreatorRig();
        var runId = rig.Table.Seed(BatchId, "load", 1);
        switch (existing)
        {
            case ExistingOwner.AnotherTeam:
                rig.Table.Rows[runId]["ownerid"] = new EntityReference("team", Guid.NewGuid());
                break;
            case ExistingOwner.AUser:
                rig.Table.Rows[runId]["ownerid"] = new EntityReference("systemuser", ApproverTeam);
                break;
        }

        var act = () => rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not owned by the batch's resolved owner team*");
        rig.Table.Creates.Should().Be(0);
    }

    [Fact]
    public async Task Create_ARowAtTheRunsIdOwnedByTheResolvedTeam_IsReused()
    {
        // Must not fire: the row this creator wrote earlier (same team, same person) is the repeated create.
        var rig = new CreatorRig();
        var runId = rig.Table.Seed(BatchId, "load", 1);
        rig.Table.Rows[runId]["ownerid"] = new EntityReference("team", ApproverTeam);
        rig.Table.Rows[runId]["sprk_createdbyperson"] = new EntityReference("systemuser", Person);

        var start = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        start.Created.Should().BeFalse();
        start.RunId.Should().Be(runId);
    }

    // uac-r2 gate review: a run is reused only by the person it records (four-eyes reads sprk_createdbyperson of every run).
    private static readonly Guid OtherPerson = Guid.Parse("03600000-0000-4000-8000-0000000000c2");

    [Fact]
    public async Task Create_TheSamePersonRepeatingTheCreate_ReusesTheRun()
    {
        // Must not fire.
        var rig = new CreatorRig();

        var first = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);
        var again = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        again.Created.Should().BeFalse();
        again.RunId.Should().Be(first.RunId);
    }

    [Fact]
    public async Task Create_AnotherPersonAskingForTheSameRun_IsRefused_TheRunKeepsItsPerson()
    {
        // Must fire: the run of this batch, stage and attempt was started by Person; OtherPerson is not handed it.
        var rig = new CreatorRig();
        var first = await rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        var act = () => rig.Creator.CreateRunAsync(BatchId, "load", 1, OtherPerson, CancellationToken.None);

        var thrown = (await act.Should().ThrowAsync<OnboardingStageRunStartedByAnotherPersonException>()).Which;
        thrown.RunId.Should().Be(first.RunId);
        rig.Table.Creates.Should().Be(1);
        rig.Table.Rows[first.RunId].GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Person);
    }

    [Fact]
    public async Task Create_ARunThatRecordsNoPerson_IsNotReused()
    {
        // Must fire: the run's team, batch, stage and key match, but it names nobody, so the caller would be recorded on no run.
        var rig = new CreatorRig();
        var runId = rig.Table.Seed(BatchId, "load", 1);
        rig.Table.Rows[runId]["ownerid"] = new EntityReference("team", ApproverTeam);

        var act = () => rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        await act.Should().ThrowAsync<OnboardingStageRunStartedByAnotherPersonException>();
    }

    [Fact]
    public async Task Create_AFaultWithNoExistingRow_IsNotSwallowed()
    {
        var rig = new CreatorRig();
        rig.Table.CreateFault = new TimeoutException("throttled");

        var act = () => rig.Creator.CreateRunAsync(BatchId, "load", 1, Person, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        rig.Table.Rows.Should().BeEmpty();
    }

    [Fact]
    public void Create_NoPublicMethodTakesAnOwnerOrATeam()
    {
        var methods = typeof(OnboardingStageRunCreator)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .ToList();

        methods.Should().Contain(m => m.Name == "CreateRunAsync");
        methods.SelectMany(m => m.GetParameters()).Select(p => p.Name!).Should().NotContain(
            name => name.Contains("owner", StringComparison.OrdinalIgnoreCase) || name.Contains("team", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ACreatedRun_IsAdoptableOnce_ByTheJob_AndTheJobWritesNoPerson()
    {
        var rig = new CreatorRig();
        var start = await rig.Creator.CreateRunAsync(BatchId, "validate", 1, Person, CancellationToken.None);

        var first = await rig.Table.Runs.AdoptAsync(start.RunId, BatchId, "validate", CancellationToken.None);
        var second = await rig.Table.Runs.AdoptAsync(start.RunId, BatchId, "validate", CancellationToken.None);

        first.Succeeded.Should().BeTrue();
        first.Stage.Should().Be("validate");
        second.Succeeded.Should().BeFalse();
        var row = rig.Table.Rows[start.RunId];
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Person, "adoption leaves the creator's person alone");
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(ApproverTeam, "adoption leaves the owner alone");
        rig.Table.Updates.Single().Fields.Keys.Should().NotContain(new[] { "sprk_createdbyperson", "sprk_initiatedby", "ownerid" });
    }
}
