using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// What the owner rules of the bulk path share (contract rows 5 and 6; spaarke-data-onboarding-r1 task 015 slice 4e): the ownership
/// parents a row names, the question they make, and whether an answer may be used for the row. Pure: the row and the snapshot only.
/// </summary>
/// <remarks>
/// <para><b>Two rows.</b> The question is about the row as handed in, because facts are asked before derivations. The answer must
/// have been decided over the parents of the row as every derivation left it, or it says nothing about the row to be written.</para>
/// <para><b>A pair may name a party</b> (a contact, an organization, an account), which is no ownership parent: it is in the question, and
/// neither the row's parents nor the answer's list it.</para>
/// <para><b>A project's pair</b> has no lookup beside it, so its record is never among the row's parents. The question names the pair,
/// and its answer is read without comparing parents.</para>
/// <para><b>A message in a thread is not asked about</b>: the question carries neither the row's id nor its thread, so its owner is
/// undecided, and so is that of a message whose thread was not read.</para>
/// <para><b>A new row that names nothing is asked about too</b>, with or without a mapped creator, so the BFF alone says whether the batch's
/// fallback team owns it. That answer is used for such a row only, and for no table that takes no fallback team.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>RecordOwnershipResolver</c>, which decides.
/// Extension: it reads Dataverse and lives where the job cannot reference it. Cost of doing nothing: a load could write a row for an
/// owner decided about another one.</para>
/// </remarks>
internal sealed class OwnerJudgment
{
    internal const string OwnerColumn = "ownerid";

    private const string Contact = "contact";

    private const string Communication = "sprk_communication";

    private const string TypeColumn = RecordColumnSets.RegardingPairTypeColumn;

    private const string IdColumn = RecordColumnSets.RegardingPairIdColumn;

    /// <summary>The lookup to a message's thread; null on a table that has none.</summary>
    internal string? ThreadColumn { get; }

    private readonly bool _holdsPair;

    /// <summary>The judgment for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table.</exception>
    internal OwnerJudgment(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        Table = table.ToLowerInvariant();
        Lookups = OwnershipLookups.ByTable.TryGetValue(Table, out var lookups)
            ? lookups
            : throw new ArgumentException($"'{table}' is not a table whose owner a load asks for.", nameof(table));
        _holdsPair = RecordColumnSets.R1RegardingPairTables.Contains(Table);
        ThreadColumn = RecordFilingLookups.ByTable.TryGetValue(Table, out var filing)
            ? filing.FirstOrDefault(l => l.Target == RecordFilingLookups.ThreadTable).Column
            : null;
    }

    /// <summary>The table, lower case.</summary>
    internal string Table { get; }

    /// <summary>The table's ownership lookups.</summary>
    internal IReadOnlyList<(string Column, string Target)> Lookups { get; }

    /// <summary>Whether the batch's fallback team may own a row of the table. A contact belongs to the customer's own team, and a
    /// communication filed under nothing keeps its creator (<c>RecordTableRules</c>, <c>OwnershipException</c>; a BFF test holds the two
    /// together).</summary>
    internal bool TakesFallbackTeam => Table is not (Contact or Communication);

    /// <summary>Every column that says what the row is filed under: the lookups and, where the table has it, the pair.</summary>
    internal IEnumerable<string> FilingColumns =>
        Lookups.Select(l => l.Column).Concat(_holdsPair ? [TypeColumn, IdColumn] : []);

    /// <summary>The row as handed to the registry, before any derivation.</summary>
    internal static InvariantRow AsHandedIn(InvariantRow row) => row.HandedIn is { } handed ? row with { Row = handed } : row;

    /// <summary>The ownership parents of the merged row; a refusal when a lookup was not read, or does not name a record of its
    /// own table by id alone.</summary>
    internal CheckResult ReadParents(InvariantRow row, out List<OwnerQuestionParent> parents)
    {
        parents = [];
        foreach (var (column, target) in Lookups)
        {
            if (!InheritedAccessPermissionJudgment.TryMerge(row, column, out var value))
            {
                return Undecided(column, $"the stored value of '{column}' was not read");
            }

            if (value is null)
            {
                continue;
            }

            if (value is not EntityReference reference
                || !RegardingPair.NamesById(reference)
                || !string.Equals(reference.LogicalName, target, StringComparison.OrdinalIgnoreCase))
            {
                return CheckResult.Reject(ParentByIdCheck.NotByIdCode, column,
                    $"'{column}' decides who owns this {Table}, so it must name a record of '{target}' by id alone, without a key. Correct "
                    + "it in the staged row and load the row again.");
            }

            parents.Add(new OwnerQuestionParent(column, target, reference.Id));
        }

        return CheckResult.Accept;
    }

    /// <summary>
    /// The question about <paramref name="row"/>. The mapped creator is in it when no lookup of the row decides its owner, so rows
    /// filed alike share one question; a contact's never holds it, because a contact belongs to the customer's own team. Accepted with
    /// a null question when there is none to ask: an Update of a row that names nothing. Refused when what the row names cannot be told.
    /// </summary>
    internal CheckResult Ask(InvariantRow row, out OwnerQuestion? question)
    {
        question = null;
        var asked = AsHandedIn(row);
        if (ReadParents(asked, out var parents) is { IsAccepted: false } fault)
        {
            return fault;
        }

        if (ThreadColumn is { } threadColumn)
        {
            if (!InheritedAccessPermissionJudgment.TryMerge(asked, threadColumn, out var thread))
            {
                return Undecided(threadColumn, $"the stored value of '{threadColumn}' was not read");
            }

            if (thread is not null)
            {
                return Undecided(threadColumn, $"it belongs to a thread ('{threadColumn}'), which a load cannot ask about");
            }
        }

        var pair = default(RegardingPair);
        if (_holdsPair)
        {
            if (!InheritedAccessPermissionJudgment.TryMerge(asked, TypeColumn, out var type))
            {
                return Undecided(TypeColumn, $"the stored value of '{TypeColumn}' was not read");
            }

            if (!InheritedAccessPermissionJudgment.TryMerge(asked, IdColumn, out var id))
            {
                return Undecided(IdColumn, $"the stored value of '{IdColumn}' was not read");
            }

            pair = RegardingPair.Of(type, id);

            // A type with no id names no record; row NEW-7 refuses one in the payload.
            if (pair.Shape is not (RegardingPairShape.None or RegardingPairShape.TypeOnly or RegardingPairShape.Whole))
            {
                return Undecided(TypeColumn, $"'{TypeColumn}' and '{IdColumn}' do not name one record by its type and id");
            }
        }

        var paired = pair.Shape == RegardingPairShape.Whole;
        var needsCreator = Table != Contact && parents.All(p => OwnershipLookups.IsSecureOnly(Table, p.Column));
        var creator = needsCreator && row.MappedCreatorId is { } given && given != Guid.Empty ? given : (Guid?)null;
        if (parents.Count > 0 || paired || row.Operation.Kind == InvariantOperationKind.Create)
        {
            question = new OwnerQuestion(Table, parents, paired ? pair.TypeId : null, paired ? pair.RecordId : null, creator);
        }

        return CheckResult.Accept;
    }

    /// <summary>The request for the answer; none when there is no question to ask.</summary>
    internal IEnumerable<ReferenceFactRequest> AnswerNeeded(InvariantRow row) =>
        Ask(row, out var question).IsAccepted && question is not null ? [OwnerAnswer.Fact.For(question)] : [];

    /// <summary>
    /// The answer to <paramref name="question"/>, when it may be used for <paramref name="row"/>: loaded, decided, no refusal, and
    /// decided over exactly the ownership parents the row will hold (not compared for a project's pair, which no lookup holds). One given
    /// by the batch's fallback team: only for a new row that names nothing, neither as handed in nor as the derivations left it.
    /// <see cref="OwnerAnswerState.Owned"/> or <see cref="OwnerAnswerState.Secure"/> when accepted.
    /// </summary>
    internal CheckResult Use(InvariantRow row, OwnerQuestion question, IReferenceSnapshot refs, out OwnerAnswer answer)
    {
        if (!refs.Lookup(OwnerAnswer.Fact, question).TryGetValue(out answer) || answer.State == OwnerAnswerState.Undecided)
        {
            return Undecided(OwnerColumn, "Spaarke has not answered who owns it");
        }

        if (answer.State == OwnerAnswerState.Refused)
        {
            return CheckResult.Reject(OwnerCheck.RefusedCode, OwnerColumn,
                $"Spaarke gives this {Table} no owner ({answer.RefusalCode}). {WhatToDoAbout(answer.RefusalCode, question)} and load the row "
                + "again.");
        }

        if (ReadParents(row, out var parents) is { IsAccepted: false } fault)
        {
            return fault;
        }

        if (answer.FallbackReason is not null && !MayTakeFallback(row, question))
        {
            return Undecided(OwnerColumn, "the batch's fallback team owns only a new row that is filed under nothing, and no contact "
                + "or communication");
        }

        var isProjectsPair = Table == ProjectPairCheck.TableName && question.PairRecordId is not null;
        if (!isProjectsPair && !parents.Select(p => (p.Table, p.Id)).ToHashSet().SetEquals(answer.Parents))
        {
            return Undecided(OwnerColumn, "the owner was decided over other records than the row is filed under");
        }

        return answer.State is OwnerAnswerState.Owned or OwnerAnswerState.Secure
            ? CheckResult.Accept
            : Undecided(OwnerColumn, "Spaarke has not answered who owns it");
    }

    private bool MayTakeFallback(InvariantRow row, OwnerQuestion question) =>
        TakesFallbackTeam
        && row.Operation.Kind == InvariantOperationKind.Create
        && !question.NamesARecord
        && FilingColumns.All(column => InheritedAccessPermissionJudgment.TryMerge(row, column, out var value) && value is null);

    /// <summary>What the operator does about a refusal. The refusals of a row that names nothing are told by the question, and by the code
    /// only when it holds a creator: <c>record_owner_no_source</c> is the code of other refusals too. The same refusal is given without a
    /// fallback team and with one that may not own rows, so the advice names both.</summary>
    private string WhatToDoAbout(string code, OwnerQuestion question)
    {
        var namesNobody = question.ActingUserId is null;
        if (Table == Contact || question.NamesARecord || !(namesNobody || code == OwnerAnswersContract.ActingUserRefusedCode))
        {
            return "Correct what that code names in the staged row";
        }

        return $"It is filed under nothing and {(namesNobody ? "names no creator" : "its creator may not own it")}. Map its legacy creator to a "
               + "Spaarke user who may own it, "
               + (TakesFallbackTeam
                   ? "name the record it is filed under, choose a fallback team for the batch before it is approved, or check that the "
                     + "chosen one may still own rows,"
                   : "or name the record it is filed under,");
    }

    /// <summary>The refusal of a row whose owner cannot be told.</summary>
    internal CheckResult Undecided(string column, string why) =>
        CheckResult.Reject(OwnerCheck.UndecidedCode, column,
            $"Who owns this {Table} could not be told: {why}. It is not written; load the row again when it can be told.");

    /// <summary>The refusal of a Secure row.</summary>
    internal CheckResult Secure(string column) =>
        CheckResult.Reject(SecureSinglePathCheck.SecureCode, column,
            $"This {Table} is Secure, or is filed under a Secure record, and a bulk load writes no Secure row. The Secure pass takes the "
            + "row through Spaarke.");

    /// <summary>The refusal of a row whose filing or Secure state cannot be told.</summary>
    internal CheckResult SecureUndecided(string column, string why) =>
        CheckResult.Reject(FilingNotMovedCheck.UndecidedCode, column,
            $"Whether a load may write this {Table} could not be told: {why}. It is not written; load the row again when it can be told.");

    /// <summary>The team a value names by its id alone; null when it names none.</summary>
    internal static Guid? TeamOf(object? owner) =>
        owner is EntityReference reference
        && string.Equals(reference.LogicalName, "team", StringComparison.OrdinalIgnoreCase)
        && RegardingPair.NamesById(reference)
            ? reference.Id
            : null;

    /// <summary>The first refusal with <paramref name="definiteCode"/>, else the first refusal, else accepted: what is known is
    /// reported before what could not be told.</summary>
    internal static CheckResult DefiniteFirst(string definiteCode, IEnumerable<CheckResult> results)
    {
        var refused = results.Where(r => !r.IsAccepted).ToList();
        return refused.Find(r => r.Code == definiteCode) ?? refused.FirstOrDefault() ?? CheckResult.Accept;
    }
}
