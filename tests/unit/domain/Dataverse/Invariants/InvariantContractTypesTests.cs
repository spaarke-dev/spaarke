using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Domain tests for the invariant contract types in <c>Spaarke.Dataverse/Invariants</c> (spaarke-data-onboarding-r1 task 015
/// step 1; contract <c>notes/invariant-registry-contract.md</c> §2.1–§2.4). The types are shared by the BFF single path, the
/// onboarding job and other projects' invariant cores (ip-module-r1 task 029), so their fail-closed rules are pinned here:
/// a principal never carries an empty id, a fact that was not loaded never reads as absent, a blank payload value never hides a
/// stored one, and an entry is exactly one of check or derivation.
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class InvariantContractTypesTests
{
    private static readonly Guid UserId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid ObjectId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid BatchId = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid ApproverId = Guid.Parse("40000000-0000-0000-0000-000000000004");

    private static readonly ReferenceFactKind<string, int> HeldNumbers = new("test.held-number", StringComparer.OrdinalIgnoreCase);
    private static readonly ReferenceFactKind<Guid, bool> SecureParents = new("test.secure-parent");

    private static InvariantWriteContext MigrationContext() =>
        new(new InvariantPrincipal.Migration("migration", BatchId, ApproverId, "v1"), "corr-1");

    // ---- Principals (contract §2.1) -------------------------------------------------------------------------------------

    [Fact]
    public void Person_WithEmptySystemUserId_Throws()
    {
        var act = () => new InvariantPrincipal.Person(Guid.Empty, ObjectId);

        act.Should().Throw<ArgumentException>().WithParameterName("SystemUserId");
    }

    [Fact]
    public void Person_WithEmptyObjectId_Throws()
    {
        var act = () => new InvariantPrincipal.Person(UserId, Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("ObjectId");
    }

    [Fact]
    public void SystemPrincipal_WithBlankName_Throws()
    {
        var act = () => new InvariantPrincipal.SystemPrincipal(" ");

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Migration_WithAnEmptyBatchOrApprover_Throws(bool emptyBatch, bool emptyApprover)
    {
        var act = () => new InvariantPrincipal.Migration(
            "migration", emptyBatch ? Guid.Empty : BatchId, emptyApprover ? Guid.Empty : ApproverId, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Migration_WithBlankIdentityProfile_Throws()
    {
        var act = () => new InvariantPrincipal.Migration("", BatchId, ApproverId, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Migration_WithValidValues_KeepsThem()
    {
        var principal = new InvariantPrincipal.Migration("migration", BatchId, ApproverId, "v3");

        principal.IdentityProfile.Should().Be("migration");
        principal.BatchId.Should().Be(BatchId);
        principal.BatchApproverSystemUserId.Should().Be(ApproverId);
        principal.MappingVersion.Should().Be("v3");
    }

    [Fact]
    public void EngineRun_DocketBuildWithBatchAndCutover_KeepsThem()
    {
        var cutover = new DateOnly(2027, 1, 4);

        var run = new InvariantPrincipal.EngineRun(
            "engine", EngineRunKind.DocketBuild, BatchId, ApproverId, null, "hash", BatchId, cutover);

        run.OnboardingBatchId.Should().Be(BatchId);
        run.CutoverDate.Should().Be(cutover);
    }

    [Theory]
    [InlineData(EngineRunKind.Recalculation, true, false)]
    [InlineData(EngineRunKind.ReleaseApply, false, true)]
    public void EngineRun_DocketBuildFieldsOnAnotherKind_Throws(EngineRunKind kind, bool setBatch, bool setCutover)
    {
        var act = () => new InvariantPrincipal.EngineRun(
            "engine", kind, BatchId, ApproverId, Guid.NewGuid(), "hash",
            setBatch ? BatchId : null, setCutover ? new DateOnly(2027, 1, 4) : null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EngineRun_WithUndefinedKind_Throws()
    {
        var act = () => new InvariantPrincipal.EngineRun(
            "engine", (EngineRunKind)99, BatchId, ApproverId, null, null, null, null);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EngineRun_WithAnEmptyRunOrApprover_Throws(bool emptyRun, bool emptyApprover)
    {
        var act = () => new InvariantPrincipal.EngineRun(
            "engine", EngineRunKind.Recalculation, emptyRun ? Guid.Empty : BatchId,
            emptyApprover ? Guid.Empty : ApproverId, null, null, null, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EngineRun_WithAnEmptyReleaseId_Throws()
    {
        var act = () => new InvariantPrincipal.EngineRun(
            "engine", EngineRunKind.ReleaseApply, BatchId, ApproverId, Guid.Empty, "hash", null, null);

        act.Should().Throw<ArgumentException>().WithParameterName("ReleaseId");
    }

    [Fact]
    public void EngineRun_DocketBuildWithAnEmptyOnboardingBatchId_Throws()
    {
        var act = () => new InvariantPrincipal.EngineRun(
            "engine", EngineRunKind.DocketBuild, BatchId, ApproverId, null, null, Guid.Empty, null);

        act.Should().Throw<ArgumentException>().WithParameterName("OnboardingBatchId");
    }

    // ---- Merged row (contract §2.1 rev. 4.1, §2.7) ----------------------------------------------------------------------

    [Fact]
    public void GetMergedValue_OnUpdateWithASuppliedPayloadValue_ReturnsThePayloadValue()
    {
        var row = UpdateRow(payload: ("sprk_name", "new"), stored: ("sprk_name", "old"));

        row.GetMergedValue("sprk_name").Should().Be("new");
    }

    [Fact]
    public void GetMergedValue_OnUpdateWithABlankPayloadValue_ReturnsTheStoredValue()
    {
        var row = UpdateRow(payload: ("sprk_name", "  "), stored: ("sprk_name", "old"));

        row.GetMergedValue("sprk_name").Should().Be("old");
    }

    [Fact]
    public void GetMergedValue_OnUpdateWithNoPayloadColumn_ReturnsTheStoredValue()
    {
        var stored = new EntityReference("sprk_matter", BatchId);
        var row = UpdateRow(payload: ("sprk_other", "x"), stored: ("sprk_parentid", stored));

        row.GetMergedValue("sprk_parentid").Should().Be(stored);
    }

    [Fact]
    public void GetMergedValue_OnUpdateWithABlankStoredValue_ReturnsNull()
    {
        var row = UpdateRow(payload: ("sprk_other", "x"), stored: ("sprk_name", ""));

        row.GetMergedValue("sprk_name").Should().BeNull();
    }

    [Fact]
    public void GetMergedValue_OnCreateWithoutTheColumn_ReturnsNull()
    {
        var row = new InvariantRow(new Entity("sprk_matter"), InvariantOperation.Create);

        row.GetMergedValue("sprk_name").Should().BeNull();
    }

    // ---- What was read of the stored row (slice 4d-1) ----------------------------------------------------------------

    [Fact]
    public void ReadStored_AColumnTheStoredRowHolds_IsKnown_WhateverWasDeclared()
    {
        var stored = new Entity("sprk_matter") { ["sprk_name"] = "old" };

        foreach (var operation in new[]
                 {
                     InvariantOperation.Update(stored),
                     InvariantOperation.Update(stored, StoredColumns.All),
                     InvariantOperation.Update(stored, StoredColumns.Of("sprk_other")),
                 })
        {
            operation.ReadStored("sprk_name").Should().Be(new StoredValue(StoredValueState.Known, "old"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ReadStored_AColumnPresentWithANullOrBlankValue_IsKnownEmpty_EvenUndeclared(string? value)
    {
        var stored = new Entity("sprk_matter") { ["sprk_name"] = value };

        InvariantOperation.Update(stored).ReadStored("sprk_name")
            .Should().Be(new StoredValue(StoredValueState.KnownEmpty, null));
    }

    [Fact]
    public void ReadStored_AnAbsentColumn_IsKnownEmptyOnlyWhenDeclaredRead()
    {
        var stored = new Entity("sprk_matter") { ["sprk_name"] = "old" };
        const string column = "sprk_description";

        InvariantOperation.Update(stored).ReadStored(column).State.Should().Be(StoredValueState.Unread, "not declared");
        InvariantOperation.Update(stored, StoredColumns.Of("sprk_name")).ReadStored(column).State
            .Should().Be(StoredValueState.Unread, "another column was declared");
        InvariantOperation.Update(stored, StoredColumns.Of()).ReadStored(column).State.Should().Be(StoredValueState.Unread);
        InvariantOperation.Update(stored, StoredColumns.All).ReadStored(column).State.Should().Be(StoredValueState.KnownEmpty);
        InvariantOperation.Update(stored, StoredColumns.Of("sprk_name", " SPRK_Description ")).ReadStored(column).State
            .Should().Be(StoredValueState.KnownEmpty, "names are trimmed and matched in any case");
        default(StoredValue).State.Should().Be(StoredValueState.Unread);
    }

    [Fact]
    public void ReadStored_OnACreate_EveryColumnIsKnownEmpty() =>
        InvariantOperation.Create.ReadStored("sprk_name").State.Should().Be(StoredValueState.KnownEmpty);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void StoredColumnsOf_ABlankName_Throws(string? name) =>
        FluentActions.Invoking(() => StoredColumns.Of("sprk_name", name!)).Should().Throw<ArgumentException>();

    [Fact]
    public void StoredColumns_IsNotChangedByItsCallersArray_AndRefusesNulls()
    {
        var names = new[] { "sprk_name" };
        var read = StoredColumns.Of(names);
        names[0] = "sprk_other";

        read.Includes("sprk_name").Should().BeTrue();
        read.Includes("sprk_other").Should().BeFalse();
        FluentActions.Invoking(() => StoredColumns.Of(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InvariantOperation.Update(new Entity("sprk_matter"), null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => InvariantOperation.Update(null!, StoredColumns.All)).Should().Throw<ArgumentNullException>();
    }

    // ---- Check and derivation results (contract §2.2, §2.3) ----------------------------------------------------------

    [Fact]
    public void CheckResultReject_WithBlankCode_Throws()
    {
        var act = () => CheckResult.Reject(" ", "sprk_name", "reason");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CheckResultReject_WithCode_IsNotAccepted()
    {
        var result = CheckResult.Reject("invariant.I-2.undecided", "sprk_parentid", "parent not loaded");

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be("invariant.I-2.undecided");
        result.Column.Should().Be("sprk_parentid");
        CheckResult.Accept.IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void DerivationResultPropose_ThenTheCallerChangesItsDictionary_KeepsTheProposedValues()
    {
        var values = new Dictionary<string, object?> { ["sprk_number"] = "MAT-1" };

        var result = DerivationResult.Propose(values);
        values["sprk_number"] = "changed";
        values["sprk_extra"] = 1;

        result.Proposed.Should().ContainSingle().Which.Value.Should().Be("MAT-1");
    }

    [Fact]
    public void DerivationResultPropose_WithNoValues_ReturnsNone()
    {
        var result = DerivationResult.Propose(new Dictionary<string, object?>());

        result.Should().BeSameAs(DerivationResult.None);
        result.IsRejected.Should().BeFalse();
    }

    [Fact]
    public void DerivationResultPropose_WithBlankColumn_Throws()
    {
        var act = () => DerivationResult.Propose(new Dictionary<string, object?> { [" "] = 1 });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void DerivationResultReject_WithCode_IsRejectedWithNoValues()
    {
        var result = DerivationResult.Reject("invariant.I-9.undecided", null, "reason");

        result.IsRejected.Should().BeTrue();
        result.Proposed.Should().BeEmpty();
    }

    // ---- Registration (contract §2.4) --------------------------------------------------------------------------------

    [Fact]
    public void InvariantEntry_ForACheck_HasKindCheck()
    {
        new InvariantEntry("sprk_matter", 1, new FakeCheck()).Kind.Should().Be(InvariantKind.Check);
    }

    [Fact]
    public void InvariantEntry_ForADerivation_HasKindDerivation()
    {
        new InvariantEntry("sprk_matter", 1, new FakeDerivation()).Kind.Should().Be(InvariantKind.Derivation);
    }

    [Fact]
    public void InvariantEntry_ForAnInvariantThatIsBoth_Throws()
    {
        var act = () => new InvariantEntry("sprk_matter", 1, new FakeBoth());

        act.Should().Throw<ArgumentException>().WithMessage("*both a check and a derivation*");
    }

    [Fact]
    public void InvariantEntry_ForAnInvariantThatIsNeither_Throws()
    {
        var act = () => new InvariantEntry("sprk_matter", 1, new FakeNeither());

        act.Should().Throw<ArgumentException>().WithMessage("*neither a check nor a derivation*");
    }

    [Fact]
    public void InvariantEntry_WithBlankTable_Throws()
    {
        var act = () => new InvariantEntry(" ", 1, new FakeCheck());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void FactsNeeded_NotOverridden_IsEmpty()
    {
        IRowInvariant check = new FakeCheck();

        check.FactsNeeded(new InvariantRow(new Entity("sprk_matter"), InvariantOperation.Create), MigrationContext())
            .Should().BeEmpty();
    }

    // ---- Reference snapshot (contract §2.1, §2.2 fail closed) -------------------------------------------------------

    [Fact]
    public void Lookup_KindNeverLoaded_IsNotLoaded()
    {
        ReferenceSnapshot.Empty.Lookup(HeldNumbers, "EP1").State.Should().Be(FactState.NotLoaded);
    }

    [Fact]
    public void Lookup_KeyNotRequestedOfALoadedKind_IsNotLoaded()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int>())
            .Build();

        snapshot.Lookup(HeldNumbers, "EP2").IsLoaded.Should().BeFalse();
    }

    [Fact]
    public void Lookup_RequestedKeyNotFound_IsAbsent()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int>())
            .Build();

        snapshot.Lookup(HeldNumbers, "EP1").State.Should().Be(FactState.Absent);
    }

    [Fact]
    public void Lookup_RequestedKeyFound_IsPresentWithItsValue()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int> { ["EP1"] = 7 })
            .Build();

        snapshot.Lookup(HeldNumbers, "EP1").Should().Be(FactLookup<int>.Present(7));
    }

    [Fact]
    public void Lookup_KeyDifferingOnlyByTheKindComparer_FindsTheFact()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["ep1"], new Dictionary<string, int> { ["EP1"] = 7 })
            .Build();

        snapshot.Lookup(HeldNumbers, "Ep1").State.Should().Be(FactState.Present);
    }

    [Fact]
    public void AddLoaded_FoundKeyThatWasNotRequested_IsNotRecorded()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int> { ["EP1"] = 1, ["EP9"] = 9 })
            .Build();

        snapshot.Lookup(HeldNumbers, "EP9").State.Should().Be(FactState.NotLoaded);
    }

    [Fact]
    public void AddLoaded_TwoLoadsThatDisagree_Throws()
    {
        var builder = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int> { ["EP1"] = 1 });

        var act = () => builder.AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int>());

        act.Should().Throw<InvalidOperationException>().WithMessage("*disagree*");
    }

    [Fact]
    public void AddLoaded_TwoLoadsThatAgree_Merge()
    {
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int> { ["EP1"] = 1 })
            .AddLoaded(HeldNumbers, ["EP1", "EP2"], new Dictionary<string, int> { ["EP1"] = 1 })
            .Build();

        snapshot.Lookup(HeldNumbers, "EP1").State.Should().Be(FactState.Present);
        snapshot.Lookup(HeldNumbers, "EP2").State.Should().Be(FactState.Absent);
    }

    [Fact]
    public void Lookup_TwoKindsWithTheSameName_DoNotCollide()
    {
        var other = new ReferenceFactKind<string, int>(HeldNumbers.Name);
        var snapshot = new ReferenceSnapshot.Builder()
            .AddLoaded(HeldNumbers, ["EP1"], new Dictionary<string, int> { ["EP1"] = 1 })
            .Build();

        snapshot.Lookup(other, "EP1").State.Should().Be(FactState.NotLoaded);
    }

    [Fact]
    public void AddLoaded_FoundKeysThatCollideUnderTheComparerWithDifferentValues_Throws()
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal) { ["EP1"] = 1, ["ep1"] = 2 };

        var act = () => new ReferenceSnapshot.Builder().AddLoaded(HeldNumbers, ["EP1"], found);

        act.Should().Throw<InvalidOperationException>().WithMessage("*compare equal*");
    }

    [Fact]
    public void Value_WhenNotLoaded_Throws()
    {
        var lookup = ReferenceSnapshot.Empty.Lookup(SecureParents, Guid.NewGuid());

        var act = () => lookup.Value;

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Value_WhenAbsent_Throws()
    {
        var parent = Guid.NewGuid();
        var lookup = new ReferenceSnapshot.Builder()
            .AddLoaded(SecureParents, [parent], new Dictionary<Guid, bool>())
            .Build()
            .Lookup(SecureParents, parent);

        var act = () => lookup.Value;

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TryGetValue_WhenPresent_ReturnsTheFact()
    {
        var parent = Guid.NewGuid();
        var lookup = new ReferenceSnapshot.Builder()
            .AddLoaded(SecureParents, [parent], new Dictionary<Guid, bool> { [parent] = true })
            .Build()
            .Lookup(SecureParents, parent);

        lookup.TryGetValue(out var secure).Should().BeTrue();
        secure.Should().BeTrue();
    }

    [Fact]
    public void TryGetValue_WhenNotLoaded_ReturnsFalse()
    {
        var lookup = ReferenceSnapshot.Empty.Lookup(SecureParents, Guid.NewGuid());

        lookup.TryGetValue(out _).Should().BeFalse();
        default(FactLookup<bool>).State.Should().Be(FactState.NotLoaded);
    }

    [Fact]
    public void Build_Twice_Throws()
    {
        var builder = new ReferenceSnapshot.Builder();
        builder.Build();

        var act = () => builder.Build();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void For_BuildsARequestWithTheKindAndKey()
    {
        var parent = Guid.NewGuid();

        var request = SecureParents.For(parent);

        request.Kind.Should().BeSameAs(SecureParents);
        request.Key.Should().Be(parent);
    }

    // ---- Fact loaders (task 015 "chunk-level lookup delegate") -------------------------------------------------------

    [Fact]
    public async Task LoadIntoAsync_DuplicateKeys_LoadsEachKeyOnceAndRecordsTheMissingAsAbsent()
    {
        var loader = new FakeHeldNumbersLoader(new Dictionary<string, int> { ["EP1"] = 1 });
        var builder = new ReferenceSnapshot.Builder();

        await ((IReferenceFactLoader)loader).LoadIntoAsync(
            ["EP1", "ep1", "EP2"], MigrationContext(), builder, CancellationToken.None);
        var snapshot = builder.Build();

        loader.Calls.Should().ContainSingle().Which.Should().HaveCount(2);
        snapshot.Lookup(HeldNumbers, "EP1").State.Should().Be(FactState.Present);
        snapshot.Lookup(HeldNumbers, "EP2").State.Should().Be(FactState.Absent);
    }

    [Fact]
    public async Task LoadIntoAsync_NoKeys_DoesNotRead()
    {
        var loader = new FakeHeldNumbersLoader(new Dictionary<string, int>());

        await ((IReferenceFactLoader)loader).LoadIntoAsync(
            [], MigrationContext(), new ReferenceSnapshot.Builder(), CancellationToken.None);

        loader.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task LoadIntoAsync_LoaderReturnsNull_Throws()
    {
        var loader = new FakeHeldNumbersLoader(null);

        var act = () => ((IReferenceFactLoader)loader).LoadIntoAsync(
            ["EP1"], MigrationContext(), new ReferenceSnapshot.Builder(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task LoadIntoAsync_KeyOfTheWrongType_Throws()
    {
        var loader = new FakeHeldNumbersLoader(new Dictionary<string, int>());

        var act = () => ((IReferenceFactLoader)loader).LoadIntoAsync(
            [Guid.NewGuid()], MigrationContext(), new ReferenceSnapshot.Builder(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidCastException>();
    }

    // ---- Fakes -------------------------------------------------------------------------------------------------------

    private static InvariantRow UpdateRow((string Column, object Value) payload, (string Column, object Value) stored)
    {
        var target = new Entity("sprk_matter") { [payload.Column] = payload.Value };
        var storedRow = new Entity("sprk_matter") { [stored.Column] = stored.Value };
        return new InvariantRow(target, InvariantOperation.Update(storedRow));
    }

    private sealed class FakeCheck : IRowCheck
    {
        public string Name => "I-test-check";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;
    }

    private sealed class FakeDerivation : IRowDerivation
    {
        public string Name => "I-test-derivation";

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.None;
    }

    private sealed class FakeBoth : IRowCheck, IRowDerivation
    {
        public string Name => "I-test-both";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.None;
    }

    private sealed class FakeNeither : IRowInvariant
    {
        public string Name => "I-test-neither";
    }

    private sealed class FakeHeldNumbersLoader(IReadOnlyDictionary<string, int>? result) : ReferenceFactLoader<string, int>
    {
        public List<IReadOnlyCollection<string>> Calls { get; } = [];

        public override ReferenceFactKind<string, int> Kind => HeldNumbers;

        protected override Task<IReadOnlyDictionary<string, int>> LoadAsync(
            IReadOnlyCollection<string> keys, InvariantWriteContext context, CancellationToken ct)
        {
            Calls.Add(keys.ToList());
            return Task.FromResult(result!);
        }
    }
}
