using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 (DEF-40; data-onboarding D-ON-25): the shared base-date map (<see cref="IpBaseDateMap"/>) and the registry's
/// <see cref="IpBaseDateRequiredCheck"/>, and the parity of that check with the BFF's <c>IpBaseDateRule</c> over one input matrix. The check is run
/// through the REAL registry (<see cref="RecordInvariantRegistry"/>), the REAL status derivation it follows, and the REAL fact loaders
/// (<see cref="IpRuleFactLoaders"/>) over an in-memory record reader; the BFF rule through its create core over the same reader.
/// </summary>
public class IpBaseDateRequiredCheckTests
{
    private const long Patent = 659490000;
    private const long Planned = 659490000;
    private const long Pending = 659490001;
    private const long ClosedLifecycle = 659490003;

    private static readonly Guid StagePlanned = Guid.Parse("a0400000-0000-4000-8000-000000000001");
    private static readonly Guid StageFiled = Guid.Parse("a0400000-0000-4000-8000-000000000002");
    private static readonly Guid StageClosed = Guid.Parse("a0400000-0000-4000-8000-000000000003");
    private static readonly Guid ClosedReason = Guid.Parse("a0400000-0000-4000-8000-000000000004");
    private static readonly Guid FilingTypeId = Guid.Parse("a0400000-0000-4000-8000-000000000010");
    private static readonly Guid RightId = Guid.Parse("a0400000-0000-4000-8000-000000000020");

    private static readonly InvariantWriteContext AsSystem = new(new InvariantPrincipal.SystemPrincipal("test"), "corr-basedate");

    // ── The world: one stage of each kind, one filing type whose creating Action code the case sets ───────────────────────

    private static Entity Stage(Guid id, string code, long lifecycle) =>
        new(IpStatus.StageTable, id)
        {
            ["sprk_ipstage_refid"] = id,
            ["sprk_code"] = code,
            ["sprk_iptype"] = new OptionSetValue((int)Patent),
            ["sprk_lifecycle"] = new OptionSetValue((int)lifecycle),
            [IpStatus.St27StateColumn] = new OptionSetValue(1),
            [IpStatus.St27StageColumn] = new OptionSetValue(1),
        };

    private static Entity FilingType(string? code, bool columnPresent = true)
    {
        var row = new Entity(IpNumbering.FilingTypeTable, FilingTypeId) { ["sprk_ipfilingtype_refid"] = FilingTypeId, ["sprk_code"] = "EP-APP" };
        if (columnPresent)
            row[IpBaseDateMap.CreatingActionCodeColumn] = code;
        return row;
    }

    /// <summary>What the reader answers for the filing type: a row, none (does not exist) or a row with no columns (cannot be read).</summary>
    public enum FilingTypeAnswer { Row, Missing, NoColumns, ColumnAbsent, NotText }

    private static IpRecordLookup Reader(string? code, FilingTypeAnswer answer = FilingTypeAnswer.Row) => (table, id, _, _) =>
    {
        if (table == IpStatus.StageTable)
        {
            return Task.FromResult<Entity?>(id switch
            {
                _ when id == StagePlanned => Stage(id, "DRAFT", Planned),
                _ when id == StageFiled => Stage(id, "FILED", Pending),
                _ when id == StageClosed => Stage(id, "CLOSED", ClosedLifecycle),
                _ => null,
            });
        }

        if (table == IpStatus.ClosedReasonTable && id == ClosedReason)
        {
            return Task.FromResult<Entity?>(new Entity(table, id)
            {
                ["sprk_ipclosedreason_refid"] = id,
                ["sprk_code"] = "EXPIRED",
                ["sprk_nonroutine"] = false,
                [IpStatus.St27StateColumn] = new OptionSetValue(2),
                ["sprk_continuedinlaterfilings"] = false,
            });
        }

        if (table == IpNumbering.FilingTypeTable && id == FilingTypeId)
        {
            return Task.FromResult(answer switch
            {
                FilingTypeAnswer.Missing => null,
                FilingTypeAnswer.NoColumns => new Entity(table, id),
                FilingTypeAnswer.ColumnAbsent => FilingType(null, columnPresent: false),
                FilingTypeAnswer.NotText => new Entity(table, id) { ["sprk_ipfilingtype_refid"] = id, [IpBaseDateMap.CreatingActionCodeColumn] = 42 },
                _ => (Entity?)FilingType(code),
            });
        }

        return Task.FromResult<Entity?>(null);
    };

    public enum StageCase { None, Planned, Active, Closed }

    public enum Dates { None, FilingOnly, EntryOnly, Both, BlankFiling }

    private static Guid? StageId(StageCase stage) => stage switch
    {
        StageCase.Planned => StagePlanned,
        StageCase.Active => StageFiled,
        StageCase.Closed => StageClosed,
        _ => null,
    };

    // ── The two sides over one input ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The BFF's rule over the row as the create writes it (plain values, as the mapped body carries them).</summary>
    private static async Task<string> BffVerdictAsync(StageCase stage, bool hasFilingType, Dates dates, IpRecordLookup reader)
    {
        var values = new Dictionary<string, object?> { [IpIdentity.IpTypeColumn] = Patent };
        if (StageId(stage) is { } stageId)
            values[IpClassificationRules.StageColumn] = stageId;
        if (stage == StageCase.Closed)
            values[IpStatus.ClosedReasonColumn] = ClosedReason;
        if (hasFilingType)
            values[IpIdentity.FilingTypeColumn] = FilingTypeId;
        if (dates is Dates.FilingOnly or Dates.Both)
            values[IpBaseDateMap.FilingDateColumn] = "2024-03-01";
        if (dates is Dates.EntryOnly or Dates.Both)
            values[IpBaseDateMap.NationalPhaseEntryDateColumn] = "2024-09-01";
        if (dates == Dates.BlankFiling)
            values[IpBaseDateMap.FilingDateColumn] = "  ";

        var result = await IpBaseDateRule.CheckCreateAsync(
            new IpRuleRow(IpFamilyInvariant.RightTable, values), (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);

        if (result.Refusal is not { } refusal)
            return "admit";
        if (refusal.Code == IpErrorCodes.FilingTypeRequired)
            return "filing_type_required";
        if (refusal.Code == IpErrorCodes.BaseDateRequired)
        {
            var column = IpBaseDateRule.BaseDateColumns.Single(c =>
                refusal.Detail == IpBaseDateRule.BaseDateRequiredDetail(c, IpBaseDateRule.Occasion.ActiveCreate));
            return $"base_date_required:{column}";
        }

        return refusal.IsUndecided && refusal.Code == IpErrorCodes.CheckFailed ? "undecided" : $"other:{refusal.Code}";
    }

    private static Entity Right(StageCase stage, bool hasFilingType, Dates dates)
    {
        var right = new Entity(IpNumbering.RightTable) { [IpNumbering.IpTypeColumn] = new OptionSetValue((int)Patent) };
        if (StageId(stage) is { } stageId)
            right[IpClassification.StageColumn] = new EntityReference(IpStatus.StageTable, stageId);
        if (stage == StageCase.Closed)
            right[IpStatus.ClosedReasonColumn] = new EntityReference(IpStatus.ClosedReasonTable, ClosedReason);
        if (hasFilingType)
            right[IpNumbering.FilingTypeColumn] = new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId);
        if (dates is Dates.FilingOnly or Dates.Both)
            right[IpBaseDateMap.FilingDateColumn] = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        if (dates is Dates.EntryOnly or Dates.Both)
            right[IpBaseDateMap.NationalPhaseEntryDateColumn] = new DateTime(2024, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        if (dates == Dates.BlankFiling)
            right[IpBaseDateMap.FilingDateColumn] = "  ";
        return right;
    }

    /// <summary>
    /// The registry as a bulk host builds it for rights, from the SHARED list (<see cref="IpInvariantRegistration.Entries"/>, so a check missing
    /// from it is missing here): the status derivation (the check follows it) and the base-date check, over the real loaders. The other IP
    /// entries need facts this world does not load (numbering), and are not what is judged here.
    /// </summary>
    private static RecordInvariantRegistry Registry(IpRecordLookup reader) => new(
        IpInvariantRegistration.Entries.Where(e =>
            e.TableLogicalName == IpNumbering.RightTable && e.Invariant is IpStatusDerivation or IpBaseDateRequiredCheck),
        new IpRuleFactLoaders(reader, null).Loaders);

    private static async Task<InvariantRowDecision> SharedDecisionAsync(InvariantRow row, IpRecordLookup reader) =>
        (await Registry(reader).EvaluateAsync(IpNumbering.RightTable, [row], AsSystem, CancellationToken.None)).Single();

    private static string Verdict(InvariantRowDecision decision)
    {
        if (decision.IsAccepted)
            return "admit";
        return decision.Code switch
        {
            IpRefusalCodes.FilingTypeRequired => "filing_type_required",
            IpRefusalCodes.BaseDateRequired => $"base_date_required:{decision.Column}",
            IpRefusalCodes.CheckFailed => "undecided",
            _ => $"other:{decision.Code}",
        };
    }

    private static async Task<string> SharedVerdictAsync(StageCase stage, bool hasFilingType, Dates dates, IpRecordLookup reader) =>
        Verdict(await SharedDecisionAsync(new InvariantRow(Right(stage, hasFilingType, dates), InvariantOperation.Create), reader));

    // ── Parity: the BFF rule and the shared check give the same verdict over the matrix ──────────────────────────────────

    /// <summary>
    /// Stage (none, Planned, active, Closed) x filing type (none, each creating Action code, NONE, padded, wrong case, unknown, null, empty,
    /// blank, missing record, unreadable row, column absent, not text) x dates (none, filing only, entry only, both, blank filing).
    /// </summary>
    public static IEnumerable<object?[]> Matrix()
    {
        var filingTypes = new (string Name, bool Has, string? Code, FilingTypeAnswer Answer)[]
        {
            ("no filing type", false, IpBaseDateMap.FilingCode, FilingTypeAnswer.Row),
            ("filing code", true, IpBaseDateMap.FilingCode, FilingTypeAnswer.Row),
            ("entry code", true, IpBaseDateMap.NationalPhaseEntryCode, FilingTypeAnswer.Row),
            ("NONE", true, IpBaseDateMap.NoActionSentinel, FilingTypeAnswer.Row),
            ("NONE padded", true, "  NONE ", FilingTypeAnswer.Row),
            ("filing code padded", true, "  ASSET.FILING.RECORDED ", FilingTypeAnswer.Row),
            ("filing code wrong case", true, "asset.filing.recorded", FilingTypeAnswer.Row),
            ("none wrong case", true, "none", FilingTypeAnswer.Row),
            ("unknown code", true, "SOMETHING.ELSE", FilingTypeAnswer.Row),
            ("null code", true, null, FilingTypeAnswer.Row),
            ("empty code", true, "", FilingTypeAnswer.Row),
            ("blank code", true, "   ", FilingTypeAnswer.Row),
            ("filing type record missing", true, null, FilingTypeAnswer.Missing),
            ("filing type row unreadable", true, null, FilingTypeAnswer.NoColumns),
            ("code column absent", true, null, FilingTypeAnswer.ColumnAbsent),
            ("code not text", true, null, FilingTypeAnswer.NotText),
        };

        foreach (var stage in Enum.GetValues<StageCase>())
            foreach (var (name, has, code, answer) in filingTypes)
                foreach (var dates in Enum.GetValues<Dates>())
                    yield return [$"{stage} | {name} | {dates}", stage, has, code, answer, dates];
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task TheSharedCheck_GivesTheVerdictOfTheBffRule_OverTheMatrix(
        string label, StageCase stage, bool hasFilingType, string? code, FilingTypeAnswer answer, Dates dates)
    {
        var reader = Reader(code, answer);

        var bff = await BffVerdictAsync(stage, hasFilingType, dates, reader);
        var shared = await SharedVerdictAsync(stage, hasFilingType, dates, reader);

        shared.Should().Be(bff, label);
    }

    // The anchors of the matrix, so a parity that agrees on the wrong verdict still fails (must-fire and must-not-fire).

    [Theory]
    [InlineData(StageCase.Active, IpBaseDateMap.FilingCode, Dates.None, "base_date_required:sprk_filingdate")]
    [InlineData(StageCase.Active, IpBaseDateMap.FilingCode, Dates.EntryOnly, "base_date_required:sprk_filingdate")]
    [InlineData(StageCase.Active, IpBaseDateMap.FilingCode, Dates.BlankFiling, "base_date_required:sprk_filingdate")]
    [InlineData(StageCase.Active, IpBaseDateMap.NationalPhaseEntryCode, Dates.None, "base_date_required:sprk_nationalphaseentrydate")]
    [InlineData(StageCase.Active, IpBaseDateMap.NationalPhaseEntryCode, Dates.FilingOnly, "base_date_required:sprk_nationalphaseentrydate")]
    [InlineData(StageCase.Active, "SOMETHING.ELSE", Dates.Both, "undecided")]
    [InlineData(StageCase.Active, "asset.filing.recorded", Dates.Both, "undecided")]
    [InlineData(StageCase.Active, "", Dates.Both, "undecided")]
    [InlineData(StageCase.Active, IpBaseDateMap.FilingCode, Dates.FilingOnly, "admit")]
    [InlineData(StageCase.Active, IpBaseDateMap.FilingCode, Dates.Both, "admit")]
    [InlineData(StageCase.Active, IpBaseDateMap.NationalPhaseEntryCode, Dates.EntryOnly, "admit")]
    [InlineData(StageCase.Active, IpBaseDateMap.NoActionSentinel, Dates.None, "admit")]
    [InlineData(StageCase.Planned, IpBaseDateMap.FilingCode, Dates.None, "admit")]
    [InlineData(StageCase.Closed, IpBaseDateMap.FilingCode, Dates.None, "admit")]
    [InlineData(StageCase.None, IpBaseDateMap.FilingCode, Dates.None, "admit")]
    public async Task TheMatrixAnchors_AreAsTheOwnerDecided_OnBothSides(StageCase stage, string code, Dates dates, string expected)
    {
        var reader = Reader(code);

        (await BffVerdictAsync(stage, hasFilingType: true, dates, reader)).Should().Be(expected, "the BFF rule");
        (await SharedVerdictAsync(stage, hasFilingType: true, dates, reader)).Should().Be(expected, "the shared check");
    }

    [Theory]
    [InlineData(Dates.None)]
    [InlineData(Dates.Both)]
    public async Task AnActiveRight_WithNoFilingType_IsRefusedFilingTypeRequired_OnBothSides(Dates dates)
    {
        var reader = Reader(IpBaseDateMap.FilingCode);

        (await BffVerdictAsync(StageCase.Active, hasFilingType: false, dates, reader)).Should().Be("filing_type_required");
        (await SharedVerdictAsync(StageCase.Active, hasFilingType: false, dates, reader)).Should().Be("filing_type_required");
    }

    // ── What the refusal names ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AMissingBaseDate_IsRefused_NamingTheRuleFilingTypeActionCodeColumnAndStage_IdsAndCodesOnly()
    {
        var decision = await SharedDecisionAsync(
            new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.EntryOnly), InvariantOperation.Create),
            Reader(IpBaseDateMap.FilingCode));

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(IpRefusalCodes.BaseDateRequired, "the BFF's own code for the same refusal");
        decision.Column.Should().Be("sprk_filingdate");
        decision.Details.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [IpBaseDateRequiredCheck.RuleCodeKey] = "IpActiveCreateBaseDate",
            [IpBaseDateRequiredCheck.FilingTypeIdKey] = FilingTypeId.ToString("D"),
            [IpBaseDateRequiredCheck.CreatingActionCodeKey] = IpBaseDateMap.FilingCode,
            [IpBaseDateRequiredCheck.RequiredColumnKey] = "sprk_filingdate",
            [IpBaseDateRequiredCheck.StageIdKey] = StageFiled.ToString("D"),
        });
        IpBaseDateRequiredCheck.RuleCode.Should().Be(IpBaseDateRule.CreateRule.Rule.Name, "one name for the one rule on both paths");
        decision.Reason.Should().NotContain("2024", "a refusal never carries a date");
    }

    [Fact]
    public async Task ARefusalNamesWhatIsKnown_AndLeavesOutWhatIsNot()
    {
        var noFilingType = await SharedDecisionAsync(
            new InvariantRow(Right(StageCase.Active, hasFilingType: false, Dates.None), InvariantOperation.Create), Reader(IpBaseDateMap.FilingCode));
        noFilingType.Details.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [IpBaseDateRequiredCheck.RuleCodeKey] = IpBaseDateRequiredCheck.RuleCode,
            [IpBaseDateRequiredCheck.StageIdKey] = StageFiled.ToString("D"),
        }, "no filing type, no action code and no column to name");

        var unknown = await SharedDecisionAsync(
            new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.Both), InvariantOperation.Create), Reader(" SOMETHING.ELSE "));
        unknown.Code.Should().Be(IpRefusalCodes.CheckFailed);
        unknown.Details.Should().ContainKey(IpBaseDateRequiredCheck.CreatingActionCodeKey).WhoseValue.Should().Be("SOMETHING.ELSE");
        unknown.Details.Should().NotContainKey(IpBaseDateRequiredCheck.RequiredColumnKey);

        var noCode = await SharedDecisionAsync(
            new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.Both), InvariantOperation.Create), Reader("  "));
        noCode.Details.Should().NotContainKey(IpBaseDateRequiredCheck.CreatingActionCodeKey);
        noCode.Details.Should().ContainKey(IpBaseDateRequiredCheck.FilingTypeIdKey);
    }

    [Fact]
    public async Task AnAcceptedRow_CarriesNoDetails_AndACheckThatNamesNone_LeavesTheDecisionUnchanged()
    {
        var accepted = await SharedDecisionAsync(
            new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.FilingOnly), InvariantOperation.Create), Reader(IpBaseDateMap.FilingCode));
        accepted.IsAccepted.Should().BeTrue();
        accepted.Details.Should().BeNull();

        CheckResult.Reject("x", null, "why").Details.Should().BeNull();
        InvariantRowDecision.Reject("x", null, "why").Details.Should().BeNull();
        var details = new Dictionary<string, string> { ["k"] = "v" };
        var result = CheckResult.Reject("x", null, "why", details);
        details["k"] = "changed";
        result.Details.Should().Equal(new Dictionary<string, string> { ["k"] = "v" }, "the details are copied");
    }

    // ── Updates ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static InvariantRow Update(Entity stored, Entity payload) => new(payload, InvariantOperation.Update(stored));

    [Fact]
    public async Task AnUpdate_ThatNamesNeitherStageFilingTypeNorADate_IsNotJudged_EvenOnAStoredDatelessActiveRight()
    {
        var stored = Right(StageCase.Active, hasFilingType: true, Dates.None);
        var payload = new Entity(IpNumbering.RightTable) { ["sprk_name"] = "renamed" };

        var decision = await SharedDecisionAsync(Update(stored, payload), Reader(IpBaseDateMap.FilingCode));

        decision.IsAccepted.Should().BeTrue("a verdict that cannot have changed is not re-asked");
    }

    [Fact]
    public async Task AnUpdate_ThatMovesAPlannedRightIntoAnActiveStage_IsJudgedOnTheMergedRow()
    {
        var stored = Right(StageCase.Planned, hasFilingType: true, Dates.None);
        var move = new Entity(IpNumbering.RightTable) { [IpClassification.StageColumn] = new EntityReference(IpStatus.StageTable, StageFiled) };

        var refused = await SharedDecisionAsync(Update(stored, move), Reader(IpBaseDateMap.FilingCode));
        refused.Code.Should().Be(IpRefusalCodes.BaseDateRequired);
        refused.Column.Should().Be("sprk_filingdate");

        var withDate = Right(StageCase.Planned, hasFilingType: true, Dates.FilingOnly);
        (await SharedDecisionAsync(Update(withDate, move), Reader(IpBaseDateMap.FilingCode))).IsAccepted
            .Should().BeTrue("the stored date counts on the merged row");
    }

    [Fact]
    public async Task AnUpdate_ThatChangesTheFilingTypeOfAnActiveRight_IsJudgedOnTheNewFilingTypesCode()
    {
        var stored = Right(StageCase.Active, hasFilingType: true, Dates.FilingOnly);
        var change = new Entity(IpNumbering.RightTable) { [IpNumbering.FilingTypeColumn] = new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId) };

        var decision = await SharedDecisionAsync(Update(stored, change), Reader(IpBaseDateMap.NationalPhaseEntryCode));

        decision.Code.Should().Be(IpRefusalCodes.BaseDateRequired);
        decision.Column.Should().Be("sprk_nationalphaseentrydate");
    }

    [Fact]
    public async Task ARowOfAnotherTable_IsNotJudged_AndAFactTheHostDidNotLoad_IsUndecided_NeverAccepted()
    {
        // Another table: the check is registered for the right only, and answers for no other row.
        var otherTable = new InvariantRow(
            new Entity(IpNumbering.FamilyTable) { [IpClassification.StageColumn] = new EntityReference(IpStatus.StageTable, StageFiled) },
            InvariantOperation.Create);
        IpBaseDateRequiredCheck.Instance.Check(otherTable, AsSystem, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
        IpBaseDateRequiredCheck.Instance.FactsNeeded(otherTable, AsSystem).Should().BeEmpty();

        // A right in a stage whose fact was never loaded: refused, with the stage named.
        var right = new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.Both), InvariantOperation.Create);
        var result = IpBaseDateRequiredCheck.Instance.Check(right, AsSystem, ReferenceSnapshot.Empty);
        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(IpRefusalCodes.CheckFailed);
        result.Details.Should().ContainKey(IpBaseDateRequiredCheck.StageIdKey);
    }

    [Fact]
    public void TheCheck_AsksForTheStageAndTheFilingTypesCode_OnlyWhenTheRowNamesThem()
    {
        var full = new InvariantRow(Right(StageCase.Active, hasFilingType: true, Dates.None), InvariantOperation.Create);
        IpBaseDateRequiredCheck.Instance.FactsNeeded(full, AsSystem).Select(f => f.Kind).Should()
            .BeEquivalentTo(new ReferenceFactKind[] { IpRuleFacts.StageStatus, IpRuleFacts.FilingTypeCreatingAction });

        var stageless = new InvariantRow(Right(StageCase.None, hasFilingType: true, Dates.None), InvariantOperation.Create);
        IpBaseDateRequiredCheck.Instance.FactsNeeded(stageless, AsSystem).Should().BeEmpty("a right with no stage is not judged");
    }

    // ── The registry lists it ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheSharedRegistry_ListsTheCheck_OnTheRightTable_AfterTheClassificationCheck()
    {
        var onRight = IpInvariants.Entries.Where(e => e.TableLogicalName == IpNumbering.RightTable).ToList();

        onRight.Should().ContainSingle(e => e.Invariant is IpBaseDateRequiredCheck, "the check is registered once");
        var entry = onRight.Single(e => e.Invariant is IpBaseDateRequiredCheck);
        entry.Kind.Should().Be(InvariantKind.Check);
        entry.Order.Should().BeGreaterThan(onRight.Single(e => e.Invariant is IpClassificationCheck).Order);
        IpInvariantRegistration.Entries.Should().Contain(entry);
    }

    // ── The loader of the filing type's creating Action code ────────────────────────────────────────────────────────────

    private static async Task<IpCallerRead<IpCreatingActionCode>?> LoadCodeAsync(IpRecordLookup reader)
    {
        var loader = new IpRuleFactLoaders(reader, null).Loaders.Single(l => l.Kind == IpRuleFacts.FilingTypeCreatingAction);
        var builder = new ReferenceSnapshot.Builder();
        await loader.LoadIntoAsync([FilingTypeId], AsSystem, builder, CancellationToken.None);
        return builder.Build().Lookup(IpRuleFacts.FilingTypeCreatingAction, FilingTypeId).TryGetValue(out var value) ? value : null;
    }

    [Fact]
    public async Task TheCreatingActionLoader_ReadsTheCode_AndFailsClosedOnAnUnreadableAnswer()
    {
        (await LoadCodeAsync(Reader(IpBaseDateMap.FilingCode)))!.Value!.Code.Should().Be(IpBaseDateMap.FilingCode);
        (await LoadCodeAsync(Reader(null)))!.Value!.Code.Should().BeNull("a null column is a missing code");
        (await LoadCodeAsync(Reader(null, FilingTypeAnswer.ColumnAbsent)))!.Value!.Code.Should().BeNull("an app-only read leaves a null column out");
        (await LoadCodeAsync(Reader(null, FilingTypeAnswer.Missing))).Should().BeNull("a filing type that does not exist is not found");
        (await LoadCodeAsync(Reader(null, FilingTypeAnswer.NoColumns)))!.State.Should().Be(IpReadState.Unreadable);
        (await LoadCodeAsync(Reader(null, FilingTypeAnswer.NotText)))!.State.Should().Be(IpReadState.Unreadable);
        (await LoadCodeAsync(null!))!.State.Should().Be(IpReadState.Unreadable, "no reader");
    }
}

/// <summary>
/// The shared map (<see cref="IpBaseDateMap"/>) and the BFF's readers of it: one copy, fail closed. The values below are the filing-type seed's
/// creating Action codes (<c>sprk_creatingactioncode</c>: <c>ASSET.FILING.RECORDED</c>, <c>ASSET.NATIONAL_PHASE_ENTRY.RECORDED</c>, and
/// <c>NONE</c> for EP-PAT-UP) and the right's two base-date columns.
/// </summary>
public class IpBaseDateMapTests
{
    [Fact]
    public void TheMap_IsExactlyTheThreeCodes_EachToItsColumn_NoneExempt()
    {
        IpBaseDateMap.ColumnByActionCode.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["ASSET.FILING.RECORDED"] = "sprk_filingdate",
            ["ASSET.NATIONAL_PHASE_ENTRY.RECORDED"] = "sprk_nationalphaseentrydate",
            ["NONE"] = null,
        });
        IpBaseDateMap.BaseDateColumns.Should().Equal("sprk_filingdate", "sprk_nationalphaseentrydate");
        IpBaseDateMap.CreatingActionCodeColumn.Should().Be("sprk_creatingactioncode");
    }

    [Fact]
    public void TheMap_CannotBeChanged()
    {
        var map = (IDictionary<string, string?>)IpBaseDateMap.ColumnByActionCode;

        FluentActions.Invoking(() => map["ASSET.FILING.RECORDED"] = "sprk_nationalphaseentrydate").Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => map.Add("NEW.CODE", "sprk_filingdate")).Should().Throw<NotSupportedException>();
        IpBaseDateMap.BaseDateColumns.Should().NotBeAssignableTo<List<string>>();
    }

    [Theory]
    [InlineData("ASSET.FILING.RECORDED", IpBaseDateMapKind.Column, "sprk_filingdate")]
    [InlineData("  ASSET.FILING.RECORDED\t", IpBaseDateMapKind.Column, "sprk_filingdate")]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", IpBaseDateMapKind.Column, "sprk_nationalphaseentrydate")]
    [InlineData("NONE", IpBaseDateMapKind.Exempt, null)]
    [InlineData(" NONE ", IpBaseDateMapKind.Exempt, null)]
    [InlineData("none", IpBaseDateMapKind.Unknown, null)]
    [InlineData("asset.filing.recorded", IpBaseDateMapKind.Unknown, null)]
    [InlineData("ASSET.FILING.RECORDED.", IpBaseDateMapKind.Unknown, null)]
    [InlineData("ASSET.FILING", IpBaseDateMapKind.Unknown, null)]
    [InlineData("SOMETHING.ELSE", IpBaseDateMapKind.Unknown, null)]
    [InlineData("N/A", IpBaseDateMapKind.Unknown, null)]
    [InlineData(null, IpBaseDateMapKind.NoCode, null)]
    [InlineData("", IpBaseDateMapKind.NoCode, null)]
    [InlineData("   ", IpBaseDateMapKind.NoCode, null)]
    public void Resolve_NamesTheColumn_ExemptsOnlyNone_AndRefusesEverythingElse(string? code, IpBaseDateMapKind kind, string? column)
    {
        var mapping = IpBaseDateMap.Resolve(code);

        mapping.Kind.Should().Be(kind);
        mapping.Column.Should().Be(column);
    }

    [Fact]
    public void TheEnginesBaseDateColumns_AgreeWithTheSharedMap_BothWays()
    {
        // Map to engine: every code, the exempt one included (no column on either side).
        foreach (var (code, column) in IpBaseDateMap.ColumnByActionCode)
        {
            IpCreatingActionBaseDate.RightDateColumnOf(code).Should().Be(column, code);
            IpCreatingActionBaseDate.RightDateColumnOf($" {code} ").Should().Be(column, "both sides trim");
        }

        // Engine to map: every code the engine names, and every column it reads.
        var engineCodes = typeof(IpCreatingActionBaseDate)
            .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        engineCodes.Should().BeEquivalentTo(IpBaseDateMap.ColumnByActionCode.Where(p => p.Value is not null).Select(p => p.Key));
        IpCreatingActionBaseDate.RightDateColumns.Should().BeEquivalentTo(IpBaseDateMap.BaseDateColumns);

        foreach (var other in new[] { null, "", "SOMETHING.ELSE", "asset.filing.recorded" })
            IpCreatingActionBaseDate.RightDateColumnOf(other).Should().BeNull();
    }

    [Fact]
    public void TheBffReadsTheSharedMap_NotACopyOfIt()
    {
        IpCreatingActionRaiser.FilingCode.Should().Be(IpBaseDateMap.FilingCode);
        IpCreatingActionRaiser.NationalPhaseEntryCode.Should().Be(IpBaseDateMap.NationalPhaseEntryCode);
        IpCreatingActionRaiser.NoActionSentinel.Should().Be(IpBaseDateMap.NoActionSentinel);
        IpCreatingActionRaiser.FilingDateColumn.Should().Be(IpBaseDateMap.FilingDateColumn);
        IpCreatingActionRaiser.NationalPhaseEntryDateColumn.Should().Be(IpBaseDateMap.NationalPhaseEntryDateColumn);
        IpCreatingActionRaiser.CreatingActionCodeColumn.Should().Be(IpBaseDateMap.CreatingActionCodeColumn);
        IpBaseDateRule.BaseDateColumns.Should().BeSameAs(IpBaseDateMap.BaseDateColumns);

        foreach (var code in new[] { "ASSET.FILING.RECORDED", " ASSET.NATIONAL_PHASE_ENTRY.RECORDED ", "NONE", "asset.filing.recorded", "", null, "X" })
        {
            IpCreatingActionRaiser.BaseDateColumnOf(code).Should().Be(IpBaseDateMap.Resolve(code).Column, $"code '{code}'");
        }
    }

    [Theory]
    [InlineData("ASSET.FILING.RECORDED", false, "BaseDateRequired", "sprk_filingdate")]
    [InlineData("ASSET.FILING.RECORDED", true, "Allowed", null)]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", false, "BaseDateRequired", "sprk_nationalphaseentrydate")]
    [InlineData("NONE", false, "Allowed", null)]
    [InlineData("SOMETHING.ELSE", true, "UnknownCode", null)]
    [InlineData("", true, "NoCode", null)]
    public void TheBffDecision_FollowsTheMap(string code, bool hasDate, string kind, string? column)
    {
        var verdict = IpBaseDateRule.Decide(code, _ => hasDate);

        verdict.Kind.ToString().Should().Be(kind);
        verdict.DateColumn.Should().Be(column);
    }
}
