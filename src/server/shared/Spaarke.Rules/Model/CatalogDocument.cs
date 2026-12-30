namespace Spaarke.Rules.Model;

/// <summary>What kind of event an Action type is (catalog schema <c>actionType.kind</c>).</summary>
public enum CatalogActionKind
{
    /// <summary>An office or third-party event.</summary>
    [ContentSchemaName("office")]
    Office = 0,

    /// <summary>Something the firm filed.</summary>
    [ContentSchemaName("filing")]
    Filing = 1,

    /// <summary>Records a late-arriving asset date; anchors on that fact re-evaluate when it changes (FR-04).</summary>
    [ContentSchemaName("milestone")]
    Milestone = 2,

    /// <summary>Recorded by a Task outcome (FR-07).</summary>
    [ContentSchemaName("completion")]
    Completion = 3,

    /// <summary>A client instruction.</summary>
    [ContentSchemaName("instruction")]
    Instruction = 4,

    /// <summary>Engine-emitted (TaskMissed, RightDateReached).</summary>
    [ContentSchemaName("system")]
    System = 5,
}

/// <summary>Type of a fact an Action type declares (catalog schema <c>declaredFact.type</c>).</summary>
public enum CatalogFactType
{
    /// <summary>A calendar date.</summary>
    [ContentSchemaName("date")]
    Date = 0,

    /// <summary>A period.</summary>
    [ContentSchemaName("period")]
    Period = 1,

    /// <summary>A code.</summary>
    [ContentSchemaName("code")]
    Code = 2,

    /// <summary>A list of codes.</summary>
    [ContentSchemaName("codeList")]
    CodeList = 3,

    /// <summary>An integer.</summary>
    [ContentSchemaName("integer")]
    Integer = 4,

    /// <summary>A boolean.</summary>
    [ContentSchemaName("boolean")]
    Boolean = 5,
}

/// <summary>Category of a Task type (catalog schema <c>taskType.category</c>). Renewal, annuity and maintenance must declare a completion Action for Completed (FR-07).</summary>
public enum CatalogTaskCategory
{
    /// <summary>A response to an office communication.</summary>
    [ContentSchemaName("response")]
    Response = 0,

    /// <summary>A filing.</summary>
    [ContentSchemaName("filing")]
    Filing = 1,

    /// <summary>A fee.</summary>
    [ContentSchemaName("fee")]
    Fee = 2,

    /// <summary>A renewal.</summary>
    [ContentSchemaName("renewal")]
    Renewal = 3,

    /// <summary>An annuity.</summary>
    [ContentSchemaName("annuity")]
    Annuity = 4,

    /// <summary>A maintenance fee.</summary>
    [ContentSchemaName("maintenance")]
    Maintenance = 5,

    /// <summary>A report.</summary>
    [ContentSchemaName("report")]
    Report = 6,

    /// <summary>A review.</summary>
    [ContentSchemaName("review")]
    Review = 7,

    /// <summary>A watch.</summary>
    [ContentSchemaName("watch")]
    Watch = 8,

    /// <summary>A decision.</summary>
    [ContentSchemaName("decision")]
    Decision = 9,

    /// <summary>Anything else.</summary>
    [ContentSchemaName("other")]
    Other = 10,
}

/// <summary>A typed fact an Action carries (design 9.0 "facts to extract"; read by rules as <c>action.facts.{name}</c>).</summary>
/// <param name="Name">Fact name.</param>
/// <param name="Type">Fact type.</param>
/// <param name="Required">Whether an Action of this type is incomplete without the fact (design 8.7).</param>
public sealed record CatalogDeclaredFact(string Name, CatalogFactType Type, bool Required);

/// <summary>An Action type: an event that rules trigger on (identity is the <see cref="Code"/>, never the label; design 6.7).</summary>
/// <param name="Code">Dotted upper-case code, case-sensitive and ordinal (US.PAT.OA.NONFINAL.MAILED).</param>
/// <param name="Label">Display label. Firm-renamable and translatable; never read by evaluation.</param>
/// <param name="Kind">The kind of event.</param>
/// <param name="Scope">Offices and IP types the Action type applies to.</param>
/// <param name="RecordsFact">Milestone only: the asset date fact this Action records (FR-04); null otherwise.</param>
/// <param name="Facts">Declared facts, in file order (empty when none).</param>
/// <param name="MigratedFrom">Legacy rule ids this was assembled from (empty when none).</param>
public sealed record CatalogActionType(
    string Code,
    string Label,
    CatalogActionKind Kind,
    ContentScope Scope,
    string? RecordsFact,
    IReadOnlyList<CatalogDeclaredFact> Facts,
    IReadOnlyList<int> MigratedFrom)
{
    /// <summary>What a rule's trigger refers to when it names this Action type. Today every catalog entry is triggered by its code.</summary>
    public CatalogTriggerKind TriggerKind => CatalogTriggerKind.ActionTypeCode;

    /// <summary>The declared fact called <paramref name="name"/> (ordinal), or null.</summary>
    public CatalogDeclaredFact? FindFact(string name) => Facts.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}

/// <summary>One outcome a Task type can be closed with, and the completion Action it records (FR-07).</summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="CompletionActionCode">The Action this outcome records; null when the outcome starts nothing.</param>
public sealed record CatalogCompletionOutcome(ContentCompletionOutcome Outcome, string? CompletionActionCode);

/// <summary>A Task type: what members create (identity is the <see cref="Code"/>; design 6.7).</summary>
/// <param name="Code">Dotted upper-case code (PAT.RESP.OA).</param>
/// <param name="Label">Display label.</param>
/// <param name="Category">Category; drives static checks.</param>
/// <param name="CompletionOutcomes">Outcomes the Task can be closed with, in file order. Completed is always present; each outcome appears once.</param>
/// <param name="NotPayableActionCode">
/// The Action that says the fee of a period is not payable (task 405ad, rule 19); null when the Task type has none. It is the statement of a
/// settlement, never of an outcome: a Task closed as Not applicable records no Action.
/// </param>
/// <param name="MigratedFrom">Legacy rule ids (empty when none).</param>
public sealed record CatalogTaskType(
    string Code,
    string Label,
    CatalogTaskCategory Category,
    IReadOnlyList<CatalogCompletionOutcome> CompletionOutcomes,
    string? NotPayableActionCode,
    IReadOnlyList<int> MigratedFrom)
{
    /// <summary>
    /// Every Action the Task type can record, each once: the ones its outcomes record, in file order, then <see cref="NotPayableActionCode"/>.
    /// For "can this Action ever be recorded"; which Action an outcome records is <see cref="FindOutcome"/>'s answer.
    /// </summary>
    public IReadOnlyList<string> RecordedActionCodes =>
        CompletionOutcomes.Select(o => o.CompletionActionCode).Append(NotPayableActionCode).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The Actions that settle a fee of the Task type, the ones a next-fee rule answers (task 405ad, rules 18 and 20): the paid or filed Action,
    /// which Completed records, then <see cref="NotPayableActionCode"/>. The one place that says so.
    /// </summary>
    public IReadOnlyList<string> SettlingActionCodes =>
        new[] { FindOutcome(ContentCompletionOutcome.Completed)?.CompletionActionCode, NotPayableActionCode }.OfType<string>().ToList();

    /// <summary>The entry for <paramref name="outcome"/>, or null when the Task type cannot be closed that way.</summary>
    public CatalogCompletionOutcome? FindOutcome(ContentCompletionOutcome outcome) => CompletionOutcomes.FirstOrDefault(o => o.Outcome == outcome);
}

/// <summary>An IP reference code (stage or closed reason) the rules of an area use. A mirror of the IP module's rows, never a source of truth.</summary>
/// <param name="Code">Upper-case code.</param>
/// <param name="Label">Display label.</param>
public sealed record CatalogReferenceCode(string Code, string Label);

/// <summary>IP stage and closed-reason codes the rules in one catalog use (IP OQ-9; checked by static analysis, task 110).</summary>
/// <param name="ReferenceRelease">The IP reference-data release the codes were checked against (ip-ref-2027.1).</param>
/// <param name="Stages">Stage codes (empty when none).</param>
/// <param name="ClosedReasons">Closed-reason codes (empty when none).</param>
public sealed record CatalogReferenceCodes(
    string ReferenceRelease,
    IReadOnlyList<CatalogReferenceCode> Stages,
    IReadOnlyList<CatalogReferenceCode> ClosedReasons);

/// <summary>
/// One catalog file (<c>catalog/GENERIC.json</c> or <c>catalog/{JUR}-{AREA}.json</c>): the Action types rules trigger on and the
/// Task types members create (design 6.7, FR-06, FR-07). The type carries no domain in its name: a later domain is its own
/// catalog set, not a new type (notes/todo-rules-fit.md TF-1).
/// </summary>
/// <param name="CatalogId">Catalog id (GENERIC, US-PAT).</param>
/// <param name="Description">Display text, or null.</param>
/// <param name="Assurance">Assurance level.</param>
/// <param name="Gaps">Open gap ids that affect the file (empty when none).</param>
/// <param name="ActionTypes">Action types, in file order.</param>
/// <param name="TaskTypes">Task types, in file order.</param>
/// <param name="ReferenceCodes">IP reference codes, or null.</param>
public sealed record CatalogDocument(
    string CatalogId,
    string? Description,
    ContentAssurance Assurance,
    IReadOnlyList<string> Gaps,
    IReadOnlyList<CatalogActionType> ActionTypes,
    IReadOnlyList<CatalogTaskType> TaskTypes,
    CatalogReferenceCodes? ReferenceCodes);
