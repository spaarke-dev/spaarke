using System.Collections.Frozen;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Signals.Actions;

/// <summary>The two worklist lanes. Values are the live <c>sprk_signal.sprk_lane</c> option-set values.</summary>
public enum DecisionLane
{
    Decide = 100000000,
    Do = 100000001,
}

/// <summary>
/// The class of Decision Record an action produces when taken. Derived from the catalog, never chosen by the
/// user (reconciliation R-2; spec A-2). A <i>Dismissal</i> record (nothing taken) is not an action's class, so it
/// is not a member here. Any Next step on a decision makes the record <see cref="Judgement"/> (R-2).
/// </summary>
public enum DecisionRecordClass
{
    Routine,
    Judgement,
}

/// <summary>The input kinds a decision wizard step can render for an action parameter.</summary>
public enum DecisionParameterKind
{
    Text,
    TextArea,
    Choice,
    Money,
    Date,
    Person,
    Lookup,

    /// <summary>Task 168 (D-194): a yes/no checkbox. The value is <c>true</c> or <c>false</c>; an omitted value is the parameter's
    /// <see cref="DecisionActionParameter.DefaultValue"/>.</summary>
    Boolean,
}

/// <summary>
/// One input the wizard collects for an action. <see cref="LookupEntity"/> names the table when
/// <see cref="Kind"/> is <see cref="DecisionParameterKind.Lookup"/>. A <see cref="DecisionParameterKind.Choice"/> carries
/// EITHER a fixed <see cref="Options"/> list OR a named <see cref="OptionsSource"/> the wizard reads (never neither).
/// </summary>
/// <param name="OptionsSource">Task 167 (D-193): a named source the plan route resolves into <see cref="Options"/> from live data
/// (<c>metadata:{table}.{column}</c> for a picklist's current labels, <c>currency:active</c>), one resolver for every action
/// (<see cref="DecisionParameterSources"/>), so an owner's relabel shows up and nothing is hard-coded.</param>
/// <param name="DefaultSource">Task 167 (D-193): a named source of the parameter's starting value, resolved by the plan route (the
/// matter's business-unit currency). The wizard shows it as prefilled; the commit route resolves an omitted value to the same source.</param>
/// <param name="NotBefore">Task 167 (D-193): for a Date, the code of another Date of the same step it must not be earlier than.
/// The wizard flags it and the executor refuses it; equal dates are fine.</param>
/// <param name="MaxLength">Task 167 (D-193 review F4-4): for a Text, the most characters the target column holds. The wizard step flags a longer
/// value before Record decision, and the executor refuses it too. Null (every other parameter) means no declared limit.</param>
/// <param name="DefaultValue">Task 168 (D-194): a fixed starting value (Assign Task's Send email notification is <c>true</c>). The plan
/// route sends it as the parameter's default when no <see cref="DefaultSource"/> resolves one, and the action treats an omitted value the
/// same way.</param>
public sealed record DecisionActionParameter(
    string Code,
    string Label,
    DecisionParameterKind Kind,
    bool Required,
    string? Hint = null,
    string? LookupEntity = null,
    IReadOnlyList<DecisionParameterOption>? Options = null,
    string? OptionsSource = null,
    string? DefaultSource = null,
    string? NotBefore = null,
    int? MaxLength = null,
    string? DefaultValue = null);

/// <summary>One fixed choice: the stable <see cref="Value"/> the commit route receives and the <see cref="Label"/> the
/// user sees.</summary>
public sealed record DecisionParameterOption(string Value, string Label);

/// <summary>
/// One entry of the closed action catalog (spec FR-50; reconciliation S-8, S-9).
/// </summary>
/// <param name="Code">The stable code a decision plan names, e.g. <c>send-budget-inquiry</c>.</param>
/// <param name="Label">The wizard step title.</param>
/// <param name="PlanLane">The lane whose plans may name this code as an action; <c>null</c> when it is a Next-step
/// creator only. (assign-work is a Decide-lane plan action AND a Next step, D-51.)</param>
/// <param name="IsNextStep">True when a plan's Next-steps set may name this code.</param>
/// <param name="WorkType">The Decide-lane work type (ask, fund, chase); <c>null</c> for Do-lane actions, whose work type
/// the rule itself declares, and for Next-step creators.</param>
/// <param name="Parameters">The inputs, in step order.</param>
/// <param name="EffectLines">What taking the action does, one line each; the wizard shows them as "What it does".</param>
/// <param name="Excludes">Codes whose steps are removed when this action is taken before them (v4 Z-4).</param>
/// <param name="RecordClass">The class the action gives the Decision Record.</param>
public sealed record DecisionActionDefinition(
    string Code,
    string Label,
    DecisionLane? PlanLane,
    bool IsNextStep,
    string? WorkType,
    IReadOnlyList<DecisionActionParameter> Parameters,
    IReadOnlyList<string> EffectLines,
    IReadOnlyList<string> Excludes,
    DecisionRecordClass RecordClass)
{
    /// <summary>The declared risk the commit route turns into the record's gate tier (task 043, D-52), through the AI
    /// PublicContracts pure function <see cref="DecisionGateTier"/>. Every catalog action declares one; the commit route refuses
    /// an action that does not rather than defaulting it.</summary>
    public DecisionGateFactors? Gate { get; init; }

    /// <summary>False for an intermediate step that leaves the Work Item open when it is the only thing taken (D-119: the budget
    /// inquiry; D-128 Q18: the Do-lane reminder). The Signal becomes Acknowledged and linked to the record, and the nightly
    /// ConditionCleared closes it. Every other action resolves the Signal when taken.</summary>
    public bool ResolvesSignal { get; init; } = true;

    /// <summary>True for an action that sends a message: the commit route runs those after every Dataverse write and Next step
    /// (D-17, email last), the inquiry last of all.</summary>
    public bool SendsMessage { get; init; }

    /// <summary>True for an action no rule author may name (task 161, D-180): it is offered only when the server swaps it into a
    /// resolved plan for the item's context (<c>create-budget</c> replaces <c>revise-budget</c> on a matter with no active budget,
    /// <see cref="ResolvedDecisionPlan.WithCreateBudgetInsteadOfRevise"/>). <see cref="DecisionPlanService.Resolve"/> refuses a stored plan
    /// that names it and the authoring catalog does not list it, so a published plan can never carry it (D-14).</summary>
    public bool SubstitutionOnly { get; init; }

    /// <summary>How the wizard renders the step's message fields (task 160, D-179): <see cref="DecisionActionCatalog.EmailComposer"/> for the
    /// actions whose <c>to</c>, <c>subject</c> and <c>body</c> the shared EmailComposer edits (compose-only: it never sends; the commit route
    /// does). <c>null</c>: one field per parameter. A presentation hint only; the parameters and what is committed are unchanged.</summary>
    public string? Composer { get; init; }
}

/// <summary>One closed dismissal reason. The stored form on a Signal is <c>"code - detail"</c>.</summary>
/// <param name="Code">Stable code stored with the dismissal.</param>
/// <param name="Label">What the user sees.</param>
/// <param name="CountsTowardSuppression">False for a reason that must never count toward the 3-dismissals-in-30-days
/// suppression rule (R-10: a misresolved matter says nothing about the rule).</param>
/// <param name="RequiresDetail">True when the user must type detail (<c>Other</c>, R-8).</param>
public sealed record DecisionDismissalReason(
    string Code,
    string Label,
    bool CountsTowardSuppression,
    bool RequiresDetail);

/// <summary>
/// The CLOSED action catalog and dismissal-reason lists the decision wizard and the commit route share
/// (spec FR-50, D-19; reconciliation C-4). It is code on purpose: R1 has no Action Engine (spec section 2.2), the
/// record-class mapping is code not configuration (spec A-2), and adding an action is a reviewed code change.
/// </summary>
/// <remarks>
/// <para><b>Out of the catalog by owner decision D-20:</b> escalate, extend-sla, close-inquiry (the inquiry SLA is
/// not in R1). <b>Record class:</b> Routine for reassign and extend-response-date (D-45, reconciliation C-3), mark-complete
/// and reschedule (A-2); Judgement for everything else, and every Next-step creator.</para>
/// <para><b>Excludes are MUTUAL.</b> v4 (Z-4) states them one way: <c>approve-variance</c> removes <c>revise-budget</c>;
/// <c>mark-complete</c> removes <c>reschedule</c> and <c>reassign</c>; <c>record-the-response</c> removes <c>send-reminder</c>
/// and <c>extend-response-date</c>. They are declared once below and made symmetric when the catalog is built, so a
/// pair can never both be taken whichever order the plan lists them in (the seeded POL-COMMIT-BUDGET v2 lists
/// <c>revise-budget</c> before <c>approve-variance</c>). <see cref="FirstConflict"/> is the check the commit route runs.</para>
/// </remarks>
public static class DecisionActionCatalog
{
    /// <summary>The <see cref="DecisionActionDefinition.Composer"/> value for the shared EmailComposer (task 160, D-179).</summary>
    public const string EmailComposer = "email";

    /// <summary>spaarke-intake-pipeline-r1 task 017: the intake approval actions. A plan that offers either is an intake decision plan
    /// (<see cref="IsIntakeDecisionPlan"/>), which the commit route never lets be dismissed or resolved alongside other items.</summary>
    public const string ApproveIntakeCode = "approve-intake";

    /// <inheritdoc cref="ApproveIntakeCode"/>
    public const string RejectIntakeCode = "reject-intake";

    /// <summary>spaarke-intake-pipeline-r1 task 016: the intake triage Work Item's one action (moves the request from Needs triage to In
    /// review). An intake decision code (<see cref="IsIntakeDecisionPlan"/>), and the one that leaves its Signal open
    /// (<see cref="DecisionActionDefinition.ResolvesSignal"/> false): the re-evaluation closes it ConditionCleared.</summary>
    public const string CompleteTriageCode = "complete-triage";

    /// <summary>Tasks 016/017: every intake decision code, the ONE list <see cref="IsIntakeDecisionPlan"/> reads. Only the intake policies'
    /// definition kind (<c>scripts/Apply-DoLanePolicies.ps1</c>, <c>intake-approval-policies</c>) may author them.</summary>
    public static readonly IReadOnlyList<string> IntakeDecisionCodes = [ApproveIntakeCode, RejectIntakeCode, CompleteTriageCode];

    /// <summary>
    /// True when <paramref name="actionCodes"/> names an intake decision action (task 017's approve/reject, task 016's complete-triage). THE
    /// one rule (ontology-r1, 2026-11-28) behind three refusals that must never drift apart: the plan offers no dismissal reason
    /// (<see cref="DecisionPlanService"/>), and the commit route refuses a dismissal and any Also resolve of such an item.
    /// </summary>
    public static bool IsIntakeDecisionPlan(IEnumerable<string> actionCodes) =>
        actionCodes.Any(code => IntakeDecisionCodes.Contains(code, StringComparer.Ordinal));

    private const string ApproveVarianceEffect = "The Decision Record is the approval; nothing else is written";

    private static readonly DecisionActionParameter[] MessageParameters =
    [
        new("to", "To", DecisionParameterKind.Text, Required: true),
        new("subject", "Subject", DecisionParameterKind.Text, Required: true),
        new("body", "Message", DecisionParameterKind.TextArea, Required: true),
    ];

    private static readonly DecisionActionDefinition[] Declared =
    [
        // ---- Decide lane ----------------------------------------------------------------------------------
        new("send-budget-inquiry", "Send budget inquiry", DecisionLane.Decide, IsNextStep: false, WorkType: "ask",
            [
                // Task 192 (D-224): the email opens with the standard default Subject and Message (the plan route's DefaultSource mechanism,
                // task 167); declared on THIS action's own parameters, so send-reminder keeps the shared ones with no default.
                MessageParameters[0],
                MessageParameters[1] with { DefaultSource = DecisionParameterSources.BudgetInquirySubjectDefault },
                MessageParameters[2] with { DefaultSource = DecisionParameterSources.BudgetInquiryBodyDefault },
                // Task 190 (D-222): Cc and Bcc are sent end to end on THIS action only; send-reminder keeps the shared To/Subject/Message.
                new("cc", "Cc", DecisionParameterKind.Text, Required: false,
                    Hint: "Copied recipients; each sees the other recipients"),
                new("bcc", "Bcc", DecisionParameterKind.Text, Required: false,
                    Hint: "Blind-copied recipients; hidden from the others"),
                // Task 043 / 070: which of the matter's outside firms the inquiry is to (sprk_regardingorganization).
                new("outsideFirm", "Addressee firm", DecisionParameterKind.Lookup, Required: false,
                    Hint: "The outside firm this inquiry is addressed to; replies are tracked per firm",
                    LookupEntity: "sprk_organization"),
            ],
            [
                "Sends the message to the recipient",
                "Records the inquiry against the matter",
                "The item stays open until the budget is revised or the variance approved",
            ],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true), ResolvesSignal = false, SendsMessage = true, Composer = EmailComposer },

        new("revise-budget", "Revise budget", DecisionLane.Decide, IsNextStep: false, WorkType: "fund",
            [
                new("budget", "Budget to revise", DecisionParameterKind.Lookup, Required: true,
                    Hint: "Chosen automatically when the matter has one budget; pick the budget to revise when it has several.",
                    LookupEntity: "sprk_budget"),
                new("amount", "New budget", DecisionParameterKind.Money, Required: true),
                new("reason", "Reason for revision", DecisionParameterKind.TextArea, Required: true),
            ],
            [
                "Records a budget revision on the matter",
                "Updates the amount of the budget you picked",
            ],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // Task 161 (D-180, UAT round 1): revise-budget on a matter with NO active budget. Never authored (SubstitutionOnly): the plan and
        // commit routes swap it in for revise-budget, in place, when the matter has none. Same lane, work type, class, gate and
        // resolution as revise-budget; no "budget to revise" because there is none. The amount becomes the new budget's total.
        // Task 167 (D-193, UAT round 2): the budget also collects Category, Year, Start date, End date, Period and Currency, all optional.
        // Category and Period read their options live (an owner relabel shows up); Currency defaults from the matter's business unit.
        new("create-budget", "Create budget", DecisionLane.Decide, IsNextStep: false, WorkType: "fund",
            [
                new("amount", "Budget amount", DecisionParameterKind.Money, Required: true),
                new("category", "Category", DecisionParameterKind.Choice, Required: false,
                    OptionsSource: "metadata:sprk_budget.sprk_budgetcategory"),
                new("year", "Year", DecisionParameterKind.Text, Required: false,
                    Hint: "The budget year, up to four characters, for example 2026",
                    MaxLength: CreateBudgetExecutor.BudgetYearMaxLength),
                new("startDate", "Start date", DecisionParameterKind.Date, Required: false),
                new("endDate", "End date", DecisionParameterKind.Date, Required: false, NotBefore: "startDate"),
                new("period", "Period", DecisionParameterKind.Choice, Required: false,
                    OptionsSource: "metadata:sprk_budget.sprk_budgetperiod"),
                new("currency", "Currency", DecisionParameterKind.Choice, Required: false,
                    Hint: "Defaults to the matter's business unit currency",
                    OptionsSource: DecisionParameterSources.ActiveCurrencies,
                    DefaultSource: DecisionParameterSources.MatterCurrencyDefault),
                new("reason", "Reason for the budget", DecisionParameterKind.TextArea, Required: true),
            ],
            [
                "Creates the matter's first budget",
                "Records the budget and your reason on the Decision Record",
            ],
            Excludes: ["approve-variance"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true), SubstitutionOnly = true },

        new("approve-variance", "Approve variance", DecisionLane.Decide, IsNextStep: false, WorkType: "fund",
            [
                new("amount", "Approved overage", DecisionParameterKind.Money, Required: true),
                new("note", "Approval note", DecisionParameterKind.TextArea, Required: false),
            ],
            [ApproveVarianceEffect],
            Excludes: ["revise-budget"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // spaarke-intake-pipeline-r1 task 017 (owner decision 2026-11-28, ontology-r1 condition (a)4): the intake approval Work Item's two
        // actions, about the request (sprk_servicerequest). Exactly one is taken (mutual Excludes). Approve releases the AI output to the
        // requester through the door's return, which cannot be called back (Tier4, external). WorkType is null on purpose: the Console's
        // card comes from the intake POLICY's work type (reviewIntake, task 019), not from this action's.
        new(ApproveIntakeCode, "Approve", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("note", "Approval note", DecisionParameterKind.TextArea, Required: false)],
            [
                "Records the approved version of each output document",
                "Continues the request: the output is returned to the requester",
            ],
            Excludes: [RejectIntakeCode],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true, RecordOfTruthImpact: true) },

        new(RejectIntakeCode, "Reject", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for rejecting", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint)],
            [
                "Ends this run without returning its output",
                "Moves the request back to In review",
            ],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true) },

        // spaarke-intake-pipeline-r1 task 016 (owner decision 2026-11-28; ontology-r1 guidance): the intake triage Work Item's one action,
        // about the request. ResolvesSignal = false, the non-resolving Decide semantics (D-119's inquiry, D-128's reminder): the Signal stays
        // open, Acknowledged and linked to the review's record, and the re-evaluation the executor queues closes it ConditionCleared once the
        // stage has left Needs triage. Never Acted, so a later Needs triage of the same request raises a NEW episode (no #3340 re-raise gap).
        // WorkType null for the same reason as the approval's (task 019).
        new(CompleteTriageCode, "Complete triage", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("note", "Triage note", DecisionParameterKind.TextArea, Required: false)],
            [
                "Moves the request from Needs triage to In review",
                "The item closes once the request has left Needs triage",
            ],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true), ResolvesSignal = false },

        // D-178 (task 159): the no-budget decision creates a Task (a sprk_event of type Task), not a Work Assignment. A Decide-lane plan
        // action only: Add To Do and Assign Work are what the plan offers as its Next steps.
        new("assign-task", "Assign Task", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("assignee", "Assign to", DecisionParameterKind.Person, Required: true),
                new("description", "What to do", DecisionParameterKind.TextArea, Required: true),
                new("dueDate", "Due", DecisionParameterKind.Date, Required: false),
                // Task 168 (D-194): ticked by default; an omitted value is on (AssignTaskNotice.From).
                new("notify", "Send email notification", DecisionParameterKind.Boolean, Required: false,
                    Hint: "Emails the person the task, and notifies them in Spaarke", DefaultValue: "true"),
            ],
            [
                "Creates a task (an event of type Task) linked to the record, assigned to the person you choose, when the decision is recorded",
                "With Send email notification on, emails the person the task and notifies them in Spaarke",
            ],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Do lane --------------------------------------------------------------------------------------
        new("mark-complete", "Mark complete", DecisionLane.Do, IsNextStep: false, WorkType: null,
            [new("note", "Completion note", DecisionParameterKind.TextArea, Required: false)],
            ["Sets the item to Completed"],
            Excludes: ["reschedule", "reassign"],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        new("reschedule", "Reschedule", DecisionLane.Do, IsNextStep: false, WorkType: null,
            [
                new("dueDate", "New due date", DecisionParameterKind.Date, Required: true),
                new("reason", "Reason", DecisionParameterKind.Text, Required: true),
            ],
            ["Moves the due date of the item"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, DeadlineImpact: true, RecordOfTruthImpact: true) },

        new("reassign", "Reassign", DecisionLane.Do, IsNextStep: false, WorkType: null,
            [
                new("assignee", "Reassign to", DecisionParameterKind.Person, Required: true),
                new("note", "Note to them", DecisionParameterKind.TextArea, Required: false),
            ],
            ["Assigns the item to the person you choose"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true) },

        new("send-reminder", "Send a reminder", DecisionLane.Do, IsNextStep: false, WorkType: null,
            MessageParameters,
            ["Sends the message to the recipient", "The response date is unchanged", "The item stays open until the work is done or its due date moves"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true), ResolvesSignal = false, SendsMessage = true, Composer = EmailComposer },

        new("extend-response-date", "Extend response date", DecisionLane.Do, IsNextStep: false, WorkType: null,
            [
                new("responseDate", "New response date", DecisionParameterKind.Date, Required: true),
                new("reason", "Reason", DecisionParameterKind.Text, Required: true),
            ],
            ["Moves the response date of the work assignment"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, DeadlineImpact: true, RecordOfTruthImpact: true) },

        new("record-the-response", "Record the response", DecisionLane.Do, IsNextStep: false, WorkType: null,
            [
                new("response", "Response", DecisionParameterKind.Choice, Required: true, Options:
                [
                    // D-58: the values of sprk_workassignment.sprk_responseoutcome (task 047).
                    new("received-outside-spaarke", "Received outside Spaarke"),
                    new("delivered-on-the-matter", "Delivered on the matter"),
                    new("no-longer-needed", "No longer needed"),
                ]),
                new("note", "Note", DecisionParameterKind.Text, Required: false),
            ],
            ["Records the response on the work assignment"],
            Excludes: ["send-reminder", "extend-response-date"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Next-step creators (any Next step makes the record Judgement, R-2) ---------------------------
        new("add-todo", "Add To Do", PlanLane: null, IsNextStep: true, WorkType: null,
            [
                new("title", "To Do", DecisionParameterKind.Text, Required: true),
                new("assignee", "Assigned to", DecisionParameterKind.Person, Required: true),
                new("dueDate", "Due", DecisionParameterKind.Date, Required: true),
            ],
            ["Creates a To Do linked to the record, created when the decision is recorded"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, DeadlineImpact: true, RecordOfTruthImpact: true) },

        new("create-event", "Create Event", PlanLane: null, IsNextStep: true, WorkType: null,
            [
                new("title", "Event", DecisionParameterKind.Text, Required: true),
                new("date", "Date", DecisionParameterKind.Date, Required: true),
                new("attendees", "Attendees", DecisionParameterKind.Text, Required: false),
            ],
            ["Creates an event linked to the record, created when the decision is recorded"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, DeadlineImpact: true, RecordOfTruthImpact: true) },

        new("send-email", "Send Notification Email", PlanLane: null, IsNextStep: true, WorkType: null,
            MessageParameters,
            ["Sends the message when the decision is recorded"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true), SendsMessage = true, Composer = EmailComposer },

        // assign-work is both: a Next step on any plan, and a Decide-lane plan action the Know-promotion rule offers (D-51).
        new("assign-work", "Assign Work", DecisionLane.Decide, IsNextStep: true, WorkType: null,
            [
                new("assignee", "Assign to", DecisionParameterKind.Person, Required: true),
                new("description", "What to do", DecisionParameterKind.TextArea, Required: true),
            ],
            ["Creates a work assignment linked to the record, created when the decision is recorded"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true) },
    ];

    /// <summary>The catalog proper: <see cref="Declared"/> with every exclusion made mutual.</summary>
    private static readonly DecisionActionDefinition[] Definitions = Mutualize(Declared);

    private const string ReasonHint = "Shown with the decision; required";

    /// <summary>
    /// ebilling-r1 task 074 (spec FR-30, FR-19, FR-35 to FR-37; D-75): the billing decisions, a closed set of their own. They are
    /// recorded by the eBilling endpoints, never taken through the Signals commit route, so they are NOT in <see cref="All"/> and
    /// <see cref="TryGet"/> does not know them: a Signals plan naming one is refused as an unknown action, the commit route refuses
    /// it as unresolved, and no executor can be registered for one (<see cref="DecisionActionExecutors"/> refuses a code outside
    /// <see cref="All"/>). Line decisions are about the invoice line itself and invoice decisions about the invoice (D-75).
    /// <see cref="DecisionActionDefinition.WorkType"/> is null: no Signals plan offers them.
    /// </summary>
    private static readonly DecisionActionDefinition[] DeclaredBilling =
    [
        // ---- Line decisions (subject: the invoice line) ------------------------------------------------------
        // ebilling-r1 095f-2d1 (EB-D-236; design 8, Q6): "note" declared optional on the three line decisions, the Values key the line decision
        // service writes on each line's own record when a note is given. The writer reads only required parameters, so declaring it changes no
        // behaviour. (Accepted in bulk writes accept-line records with no note.)
        new("accept-line", "Accept line", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [NoteParameter()],
            ["Accepts the line at its billed amount"],
            Excludes: ["reduce-line", "disallow-line"],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        new("reduce-line", "Reduce line", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("approvedAmount", "Approved amount", DecisionParameterKind.Money, Required: true),
                new("reason", "Reason for reduction", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint),
                NoteParameter(),
            ],
            ["Sets the line's approved amount below its billed amount", "Recomputes the invoice totals"],
            Excludes: ["disallow-line"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        new("disallow-line", "Disallow line", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for disallowing", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint), NoteParameter()],
            ["Sets the line's approved amount to zero", "Recomputes the invoice totals"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Invoice decisions (subject: the invoice) --------------------------------------------------------
        new("approve-invoice", "Approve invoice", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("note", "Approval note", DecisionParameterKind.TextArea, Required: false)],
            ["Approves the invoice as payable", "Freezes the approved total"],
            Excludes: ["reject-invoice", "return-to-firm"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, RecordOfTruthImpact: true) },

        // ebilling-r1 095f-2a (EB-D-236; design 8, Q6 answered by ontology-r1): "note" declared optional, the Values key the service writes when
        // a note is given. The writer reads only required parameters, so declaring it changes no behaviour.
        new("reject-invoice", "Reject invoice", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for rejection", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint), NoteParameter()],
            ["Rejects the whole invoice; the rejection is final", "The firm sees the reason"],
            Excludes: ["return-to-firm"],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true, RecordOfTruthImpact: true) },

        new("return-to-firm", "Return to firm", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for returning", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint), NoteParameter()],
            ["Returns the invoice to the firm to correct and resubmit", "The firm sees the reason"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true, RecordOfTruthImpact: true) },

        // ---- Override (D-24; subject: the invoice the accepted submission created) ----------------------------
        // ebilling-r1 095f-2c (EB-D-236; design 8, Q6): "note" declared optional, the Values key the Override service writes when a note is given.
        // The writer reads only required parameters, so declaring it changes no behaviour. (return-to-firm, the blocked return's code too, has it from 095f-2a.)
        new("override-submission", "Override blocking failure", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for overriding", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint), NoteParameter()],
            ["Accepts the submission despite its blocking failure", "The overridden finding stays visible to the reviewer"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Set firm (task 095d-1b, notes 095c 16.4; subject: the invoice submitted without a firm) ----------------
        // Not reversible: the no-firm tracking number is given up and never reused (095d-1a). Externally visible: the firm then sees the
        // invoice under its own number. Applied by InvoiceAssignFirmService before it is recorded (owner option 1, apply then record).
        new("assign-firm", "Set firm", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("firm", "Firm", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_organization"),
                new("note", "Note", DecisionParameterKind.TextArea, Required: false),
            ],
            ["Sets the firm on the invoice, its lines and its submission", "Gives the invoice a new tracking number in the firm's numbering",
                "Releases the hold for a missing firm"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier3, Reversible: false, ExternallyVisible: true, RecordOfTruthImpact: true) },

        // ---- Add line (task 164a, EB-D-188, EB-D-198; subject: the line the reviewer added, D-75) --------------------------
        // A line decision (the record is filed under the line it created). Recorded only by the Add line service, never through the
        // Signals commit route (BillingActions only). Reversible: a later disallow-line has its own record. Resolves no Signal and
        // excludes no other code; the writer is idempotent on the decision id, so a retry gives one line and one record.
        new("add-line", "Add line", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [new("reason", "Reason for adding the line", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint)],
            ["Adds a line the firm did not bill, marked as added by the reviewer", "Recomputes the invoice totals"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Invoice-level adjustments (ebilling-r1 095f-2b, EB-D-241; design 3 option A; subject: the invoice) --------------------------
        // Recorded only by the adjustment service, after the adjustment line and the totals land, never through the Signals commit route
        // (BillingActions only). The gates follow add-line: a reviewer-made change to the invoice's totals that a later decision can undo; the
        // firm sees the resulting totals, not the record. Each parameter code is its Values key. remove-adjustment declares no reason: the
        // remove route takes none.
        new("add-adjustment", "Add adjustment", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("method", "Method", DecisionParameterKind.Choice, Required: true,
                    Options: [new("percent", "Percent of fees after line adjustments"), new("fixed", "Fixed amount")]),
                new("value", "Value", DecisionParameterKind.Money, Required: true),
                new("rule", "Billing rule", DecisionParameterKind.Lookup, Required: false, LookupEntity: "sprk_policyversion"),
                new("reason", "Reason for the adjustment", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint),
                NoteParameter(),
            ],
            ["Adds an invoice-level adjustment (a percent of fees or a fixed amount)", "Recomputes the invoice totals"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        new("remove-adjustment", "Remove adjustment", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("adjustment", "Adjustment", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_billingevent"),
                NoteParameter(),
            ],
            ["Removes an invoice-level adjustment (the line is kept, inactive)", "Recomputes the invoice totals"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true) },

        // ---- Operator finish of a stranded decision (ebilling-r1 ISS-034 / iss034a, EB-D-244; subject: the invoice) ----------------------
        // Recorded only by SubmissionOverrideService's operator finish, never through the Signals commit route (BillingActions only). The
        // operator's own step when finishing ANOTHER person's recorded-but-unfinished override-submission or blocked return-to-firm exactly as
        // it was recorded: the finished record keeps its decider, reason, note and resolved Signals; this record names it ("finishedDecision",
        // the finished code; "finishedRecord", its Decision Record) with the operator's required reason and optional note. Not reversible (the
        // finish releases or returns the invoice), a record-of-truth change, and externally visible (a finished return reaches the firm, as
        // return-to-firm's does), so it gates Tier4 as the most serious decision it can finish (ontology-r1 review: Tier4 and Judgement confirmed).
        new("finish-stranded-decision", "Finish stranded decision", DecisionLane.Decide, IsNextStep: false, WorkType: null,
            [
                new("finishedDecision", "Finished decision", DecisionParameterKind.Choice, Required: true,
                    Options: [new("override-submission", "Override blocking failure"), new("return-to-firm", "Return to firm")]),
                new("finishedRecord", "Finished Decision Record", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_decisionrecord"),
                new("reason", "Reason for finishing it", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint),
                NoteParameter(),
            ],
            ["Finishes another person's recorded override or return exactly as it was recorded", "Records who finished it; the original decision and its decider are unchanged"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier4, Reversible: false, ExternallyVisible: true, RecordOfTruthImpact: true) },
    ];

    /// <summary>The billing set with every exclusion made mutual. Its codes never overlap <see cref="Definitions"/> (checked at static
    /// initialisation, so a code can never be both a Signals action and a billing action).</summary>
    private static readonly DecisionActionDefinition[] BillingDefinitions = Separate(Mutualize(DeclaredBilling), Definitions);

    /// <summary>Throws when a billing code is also a Signals catalog code.</summary>
    private static DecisionActionDefinition[] Separate(DecisionActionDefinition[] billing, DecisionActionDefinition[] signals)
    {
        foreach (var clash in billing.Where(b => signals.Any(s => s.Code == b.Code)))
        {
            throw new InvalidOperationException($"Action catalog: billing code '{clash.Code}' is also a Signals action.");
        }

        return billing;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> BillingByCode =
        BillingDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>ebilling-r1 task 074: every billing action, in declaration order. Not part of <see cref="All"/>.</summary>
    public static IReadOnlyList<DecisionActionDefinition> BillingActions => BillingDefinitions;

    /// <summary>Resolves a billing code, exactly as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetBilling(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && BillingByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>The first pair of billing codes in <paramref name="takenCodes"/> that exclude each other, or null. The same check as
    /// <see cref="FirstConflict"/>, over the billing set.</summary>
    public static (string First, string Second)? FirstBillingConflict(IEnumerable<string> takenCodes)
    {
        var taken = takenCodes.ToList();
        foreach (var code in taken)
        {
            if (TryGetBilling(code, out var action) && taken.FirstOrDefault(other => action.Excludes.Contains(other)) is { } clash)
            {
                return (code, clash);
            }
        }

        return null;
    }

    // ── ebilling-r1 task 084h-1 (EB-D-238; design notes/084h-procedure-change-decision-records-design.md section 8): per-record Procedure changes ──

    /// <summary>
    /// The ONE gate every per-record Procedure change declares (design section 8, OWNER PROPOSAL, open question Q7): Tier2b, reversible
    /// (another override undoes any override), record-of-truth impact, never externally visible (section 10: the record stays internal).
    /// It follows the reversible line-level billing entries. Change it here, and only here.
    /// </summary>
    private static readonly DecisionGateFactors RecordProcedureGate = new(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true);

    /// <summary>The record classes of the per-record Procedure changes (design section 8, OWNER PROPOSAL, open question Q7): Routine for
    /// assign, pin and unpin; Judgement for the two excludes, the rule change and the removal of an override. Change them here.</summary>
    private const DecisionRecordClass RecordProcedureRoutine = DecisionRecordClass.Routine;
    private const DecisionRecordClass RecordProcedureJudgement = DecisionRecordClass.Judgement;

    private static DecisionActionParameter ProcedureParameter(bool required) =>
        new("procedure", "Procedure", DecisionParameterKind.Lookup, required, LookupEntity: "sprk_procedure");

    private static DecisionActionParameter VersionParameter() =>
        new("version", "Procedure version", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_procedureversion");

    private static DecisionActionParameter RuleParameter(bool required) =>
        new("rule", "Rule", DecisionParameterKind.Lookup, required, LookupEntity: "sprk_policy");

    private static DecisionActionParameter FirmParameter() =>
        new("firm", "Firm", DecisionParameterKind.Lookup, Required: false, LookupEntity: "sprk_organization");

    private static DecisionActionParameter NoteParameter() =>
        new("note", "Note", DecisionParameterKind.TextArea, Required: false);

    /// <summary>
    /// ebilling-r1 task 084h-1 (EB-D-238): the per-record Procedure changes 089 makes on a matter, project or work assignment, a closed set
    /// of their own. They are recorded by <c>DecisionRecordWriter.WriteRecordProcedureDecisionAsync</c> only: they are NOT in
    /// <see cref="All"/> (a Signals plan or the commit route refuses them) nor in <see cref="BillingActions"/> (the billing entry refuses
    /// them). Each parameter code is also the <c>Values</c> key the caller writes (design section 4.1: one name each), because the writer
    /// checks a required parameter as <c>Values[parameter.Code]</c>. <see cref="DecisionActionDefinition.PlanLane"/> and
    /// <see cref="DecisionActionDefinition.WorkType"/> are null: no Signals plan offers them.
    /// </summary>
    private static readonly DecisionActionDefinition[] DeclaredRecordProcedure =
    [
        new("assign-procedure", "Assign Procedure", PlanLane: null, IsNextStep: false, WorkType: null,
            [ProcedureParameter(required: true), NoteParameter()],
            ["Applies the Procedure to the record, following its latest version"],
            Excludes: [],
            RecordProcedureRoutine)
        { Gate = RecordProcedureGate },

        new("pin-procedure", "Pin Procedure version", PlanLane: null, IsNextStep: false, WorkType: null,
            [ProcedureParameter(required: true), VersionParameter(), NoteParameter()],
            ["Applies the Procedure to the record at the version you choose"],
            Excludes: [],
            RecordProcedureRoutine)
        { Gate = RecordProcedureGate },

        new("unpin-procedure", "Unpin Procedure version", PlanLane: null, IsNextStep: false, WorkType: null,
            [ProcedureParameter(required: true), VersionParameter(), NoteParameter()],
            ["Removes the record's pin of the Procedure to the version you choose"],
            Excludes: [],
            RecordProcedureRoutine)
        { Gate = RecordProcedureGate },

        new("exclude-procedure", "Exclude Procedure", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                ProcedureParameter(required: true),
                new("reason", "Reason", DecisionParameterKind.TextArea, Required: false),
                NoteParameter(),
            ],
            ["Stops the Procedure from applying to the record"],
            Excludes: [],
            RecordProcedureJudgement)
        { Gate = RecordProcedureGate },

        new("exclude-rule", "Exclude rule for this record", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                RuleParameter(required: true),
                FirmParameter(),
                new("reason", "Reason for excluding", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint),
                NoteParameter(),
            ],
            ["Stops the rule from checking the record's invoices (one firm's, when a firm is set)"],
            Excludes: [],
            RecordProcedureJudgement)
        { Gate = RecordProcedureGate },

        new("change-rule", "Change rule for this record", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                RuleParameter(required: true),
                FirmParameter(),
                new("reason", "Reason for changing", DecisionParameterKind.TextArea, Required: true, Hint: ReasonHint),
                NoteParameter(),
            ],
            ["Replaces the rule for the record with a record rule based on the version in force"],
            Excludes: [],
            RecordProcedureJudgement)
        { Gate = RecordProcedureGate },

        new("remove-override", "Remove override", PlanLane: null, IsNextStep: false, WorkType: null,
            [ProcedureParameter(required: false), RuleParameter(required: false), FirmParameter(), NoteParameter()],
            ["Removes the record's override, so the record follows the Procedures it inherits"],
            Excludes: [],
            RecordProcedureJudgement)
        { Gate = RecordProcedureGate },
    ];

    /// <summary>The per-record Procedure set. Its codes never overlap <see cref="Definitions"/> nor <see cref="BillingDefinitions"/>
    /// (checked at static initialisation, so a code can never be in two sets).</summary>
    private static readonly DecisionActionDefinition[] RecordProcedureDefinitions =
        SeparateRecordProcedure(Mutualize(DeclaredRecordProcedure), Definitions, BillingDefinitions);

    /// <summary>Throws when a per-record Procedure code is also a Signals or a billing catalog code.</summary>
    private static DecisionActionDefinition[] SeparateRecordProcedure(
        DecisionActionDefinition[] procedure, DecisionActionDefinition[] signals, DecisionActionDefinition[] billing)
    {
        foreach (var clash in procedure.Where(p => signals.Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: per-record Procedure code '{clash.Code}' is also a Signals action.");
        }

        foreach (var clash in procedure.Where(p => billing.Any(b => b.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: per-record Procedure code '{clash.Code}' is also a billing action.");
        }

        return procedure;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> RecordProcedureByCode =
        RecordProcedureDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>ebilling-r1 task 084h-1: every per-record Procedure action, in declaration order. Not part of <see cref="All"/> nor of
    /// <see cref="BillingActions"/>.</summary>
    public static IReadOnlyList<DecisionActionDefinition> RecordProcedureActions => RecordProcedureDefinitions;

    /// <summary>Resolves a per-record Procedure code, exactly as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetRecordProcedure(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && RecordProcedureByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-data-onboarding-r1 task 036c (FR-03): the onboarding batch decisions ─────────────────────────────────────────

    /// <summary>The code of the one decision that states how many records an import batch created with monitoring off.</summary>
    public const string ImportBatchDontMonitorCode = "onboarding.batch.dontmonitor";

    /// <summary>The gate of a batch approval: a person approves the load of an import batch into the record of truth; reversible only by a
    /// rollback (task 062), so recorded as a record-of-truth change.</summary>
    private static readonly DecisionGateFactors OnboardingBatchGate = new(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true);

    /// <summary>
    /// spaarke-data-onboarding-r1 tasks 036c, 034 and 044: the onboarding batch decisions, a closed set of their own, recorded by
    /// <c>DecisionRecordWriter.WriteImportBatchDecisionAsync</c>, <c>WriteMatchConfirmationAsync</c> and
    /// <c>WriteImportBatchDontMonitorDecisionAsync</c> only. Not in <see cref="All"/>, <see cref="BillingActions"/> nor
    /// <see cref="RecordProcedureActions"/>: no Signals plan, billing or Procedure entry accepts them. The approval's code is the one the
    /// batch store requires of an approval's Decision Record (<see cref="Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode"/>).
    /// </summary>
    private static readonly DecisionActionDefinition[] DeclaredOnboarding =
    [
        new(Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode, "Approve import batch", PlanLane: null, IsNextStep: false, WorkType: null,
            [],
            ["Approves the validated import batch for loading, under the validation report, mapping version and trigger policy it names"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = OnboardingBatchGate },
        new(Spaarke.Dataverse.Onboarding.MatchPairs.ConfirmActionCode, "Confirm import match", PlanLane: null, IsNextStep: false, WorkType: null,
            [],
            ["Confirms that two named sides of an import batch are the same, for one map run and as they were shown"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = OnboardingBatchGate },
        new(ImportBatchDontMonitorCode, "Load rows with monitoring off", PlanLane: null, IsNextStep: false, WorkType: null,
            [],
            ["Leaves the rows that the import batch's trigger policy names out of every monitoring rule"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = OnboardingBatchGate },
    ];

    /// <summary>The onboarding set; its codes never overlap the Signals, billing or Procedure sets (checked at static initialisation).</summary>
    private static readonly DecisionActionDefinition[] OnboardingDefinitions = SeparateOnboarding(Mutualize(DeclaredOnboarding));

    private static DecisionActionDefinition[] SeparateOnboarding(DecisionActionDefinition[] onboarding)
    {
        foreach (var clash in onboarding.Where(o =>
                     Definitions.Any(s => s.Code == o.Code) || BillingDefinitions.Any(b => b.Code == o.Code)
                     || RecordProcedureDefinitions.Any(p => p.Code == o.Code)))
        {
            throw new InvalidOperationException($"Action catalog: onboarding code '{clash.Code}' is also in another action set.");
        }

        return onboarding;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> OnboardingByCode =
        OnboardingDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>spaarke-data-onboarding-r1 task 036c: every onboarding batch decision, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> OnboardingActions => OnboardingDefinitions;

    /// <summary>Resolves an onboarding batch decision code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetOnboarding(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && OnboardingByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-data-onboarding-r1 task 046: a person sets or clears Don't Monitor ───────────────────────────────────────────

    /// <summary>The code of a decision that turns monitoring of a record off.</summary>
    public const string SetDontMonitorCode = "monitoring.flag.set";

    /// <summary>The code of a decision that turns monitoring of a record on.</summary>
    public const string ClearDontMonitorCode = "monitoring.flag.clear";

    private static DecisionActionDefinition Monitoring(string code, string label, string effect) =>
        new(code, label, PlanLane: null, IsNextStep: false, WorkType: null, [], [effect], Excludes: [], DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: true) };

    /// <summary>The two monitoring decisions, a closed set of their own, recorded by <c>DecisionRecordWriter.WriteDontMonitorDecisionAsync</c> only:
    /// no Signals plan and no other entry accepts them. Their codes never overlap the Signals, billing, Procedure or onboarding sets (checked at static initialisation).</summary>
    private static readonly DecisionActionDefinition[] MonitoringDefinitions = SeparateMonitoring(Mutualize(
    [
        Monitoring(SetDontMonitorCode, "Turn monitoring off", "Leaves the record out of every monitoring rule"),
        Monitoring(ClearDontMonitorCode, "Turn monitoring on", "Lets the monitoring rules judge the record again"),
    ]));

    private static DecisionActionDefinition[] SeparateMonitoring(DecisionActionDefinition[] monitoring)
    {
        foreach (var clash in monitoring.Where(m =>
                     Definitions.Any(s => s.Code == m.Code) || BillingDefinitions.Any(b => b.Code == m.Code)
                     || RecordProcedureDefinitions.Any(p => p.Code == m.Code) || OnboardingDefinitions.Any(o => o.Code == m.Code)))
        {
            throw new InvalidOperationException($"Action catalog: monitoring code '{clash.Code}' is also in another action set.");
        }

        return monitoring;
    }

    /// <summary>The monitoring decisions, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> MonitoringActions => MonitoringDefinitions;

    /// <summary>Resolves a monitoring decision code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetMonitoring(string? code, out DecisionActionDefinition definition)
    {
        definition = MonitoringDefinitions.FirstOrDefault(d => d.Code == code)!;
        return definition is not null;
    }

    // ── spaarke-ip-module-r1 task 023 criterion 4 (FR-14; owner option a, 2026-12-09): the non-routine close of an IP right ──

    /// <summary>
    /// The gate of a non-routine IP close: Tier2b, NOT reversible (an abandoned or surrendered right may not be revivable, and reviving one
    /// is a new decision, not an undo), record-of-truth impact (the right's lifecycle and ST.27 state change). Change it here, and only here.
    /// </summary>
    private static readonly DecisionGateFactors IpCloseGate = new(GateRiskTier.Tier2b, Reversible: false, RecordOfTruthImpact: true);

    /// <summary>
    /// The closed-reason codes (<c>sprk_ipclosedreason_ref.sprk_code</c>) flagged non-routine in the seed
    /// (<c>scripts/seed-data/reference/sprk_ipclosedreason_ref.json</c>, <c>sprk_nonroutine = true</c>), each with the catalog code its
    /// Decision Record is written under. A firm-added reason flagged non-routine that is not listed here has no code, so the writer refuses
    /// it (fail closed) rather than record it under a guessed one; add a row here with the reference data.
    /// </summary>
    public static readonly FrozenDictionary<string, string> IpCloseActionCodeByClosedReason = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ABANDONED"] = "ip-close-abandoned",
        ["WITHDRAWN"] = "ip-close-withdrawn",
        ["SURRENDERED"] = "ip-close-surrendered",
        ["STOP_PROSECUTION"] = "ip-close-stop-prosecution",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static DecisionActionDefinition IpClose(string code, string label, string effect) =>
        new(code, label, PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("closedReason", "Closed reason", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipclosedreason_ref"),
                new("stage", "Stage", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipstage_ref"),
            ],
            [effect],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = IpCloseGate };

    /// <summary>
    /// The non-routine IP closes, a closed set of their own, recorded ONLY by <c>DecisionRecordWriter.BuildIpCloseDecisionAsync</c>: not in
    /// <see cref="All"/>, <see cref="BillingActions"/> or <see cref="RecordProcedureActions"/>, so no other entry accepts one. Judgement: a person
    /// decided to give the right up. Each parameter code is the <c>Values</c> key the writer records.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpCloseDefinitions = SeparateIpClose(
    [
        IpClose("ip-close-abandoned", "Abandon IP right", "Closes the right as abandoned"),
        IpClose("ip-close-withdrawn", "Withdraw IP right", "Closes the right as withdrawn"),
        IpClose("ip-close-surrendered", "Surrender IP right", "Closes the right as surrendered"),
        IpClose("ip-close-stop-prosecution", "Stop prosecution of IP right", "Closes the right: prosecution stopped"),
    ]);

    /// <summary>Throws when an IP close code is also a code of another set, or a mapped closed reason names a code that is not declared.</summary>
    private static DecisionActionDefinition[] SeparateIpClose(DecisionActionDefinition[] ipClose)
    {
        foreach (var clash in ipClose.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: IP close code '{clash.Code}' is also a code of another set.");
        }

        foreach (var mapped in IpCloseActionCodeByClosedReason.Values.Where(v => ipClose.All(d => d.Code != v)))
        {
            throw new InvalidOperationException($"Action catalog: closed reason maps to IP close code '{mapped}', which is not declared.");
        }

        return ipClose;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> IpCloseByCode =
        IpCloseDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>Task 023 criterion 4: every non-routine IP close action, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpCloseActions => IpCloseDefinitions;

    /// <summary>Resolves an IP close code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpClose(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && IpCloseByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-ip-module-r1 task 037a (FR-19; owner 2026-12-11): the commit of a family wizard run, a Decision with no Signal ──

    /// <summary>
    /// The gate of a family wizard commit: Tier2b (a system-of-record create on the family), reversible (each new right starts Planned and can
    /// be closed), record-of-truth impact (new rights). Change it here, and only here.
    /// </summary>
    private static readonly DecisionGateFactors IpFamilyWizardGate = new(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true);

    /// <summary>The one family wizard code: the commit of one wizard run on one family.</summary>
    public const string IpFamilyWizardCommitCode = "ip-family-wizard-commit";

    /// <summary>
    /// The family wizard commit, a closed set of its own, recorded ONLY by <c>DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync</c>: not in
    /// <see cref="All"/>, <see cref="BillingActions"/>, <see cref="RecordProcedureActions"/> or <see cref="IpCloseActions"/>, so no other entry
    /// accepts it, and no <c>SignalReadService.SignalLessKinds</c> read lists it. Judgement: a person chose the offices to file in. Each parameter
    /// code is the <c>Values</c> key the writer records; the created rights are the step's written rows.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpFamilyWizardDefinitions = SeparateIpFamilyWizard(
    [
        new(IpFamilyWizardCommitCode, "Create family members", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("basisRight", "Basis right", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipright"),
                new("action", "Filing action", DecisionParameterKind.Text, Required: true),
            ],
            ["Creates the family's new rights from the basis right, one for each office chosen"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = IpFamilyWizardGate },
    ]);

    /// <summary>Throws when a family wizard code is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpFamilyWizard(DecisionActionDefinition[] wizard)
    {
        foreach (var clash in wizard.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: family wizard code '{clash.Code}' is also a code of another set.");
        }

        return wizard;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> IpFamilyWizardByCode =
        IpFamilyWizardDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>Task 037a: the family wizard commit action, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpFamilyWizardActions => IpFamilyWizardDefinitions;

    /// <summary>Resolves a family wizard code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpFamilyWizard(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && IpFamilyWizardByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-ip-module-r1 task 064a (uac-r2 U7; owner O1, R5): a renewal decision on one renewal period ──
    // Agreed with rules-engine-r1 (2026-12-21): one code per decision. Pay is shared by a user's Pay (the engine's record, rules task 410)
    // and a standing PAY_AUTO; Abandon and Hold are a user's only; Do not renew is a standing DO_NOT_RENEW's only.

    /// <summary>A Pay decision on a period, a user's (engine record) or a standing "pay automatically" instruction's: the decision only, never
    /// the payment (owner O1).</summary>
    public const string IpRenewalPayCode = "ip-renewal-pay";

    /// <summary>A user's Abandon decision on a period, recorded by the engine (final; the right then waits to lapse, 064f).</summary>
    public const string IpRenewalAbandonCode = "ip-renewal-abandon";

    /// <summary>A user's Hold decision on a period, recorded by the engine: the period stays open for a later decision.</summary>
    public const string IpRenewalHoldCode = "ip-renewal-hold";

    /// <summary>A standing "do not renew" instruction applied to a period (final; the right then waits to lapse, 064f). Its own code, so a
    /// standing record can never stand for a user's Abandon or the reverse.</summary>
    public const string IpRenewalDoNotRenewCode = "ip-renewal-do-not-renew";

    /// <summary>An earlier standing decision on a period is taken back: the right's standing instruction no longer gives one for it (fact contract
    /// 1.13.0). The period is open again.</summary>
    public const string IpRenewalStandingWithdrawnCode = "ip-renewal-standing-withdrawn";

    private static DecisionActionParameter IpRenewalPeriodParameter =>
        new("renewal", "Renewal period", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_iprenewal");

    private static DecisionActionDefinition IpRenewal(string code, string label, string effect, bool reversible, bool dated = true) =>
        new(code, label, PlanLane: null, IsNextStep: false, WorkType: null,
            dated
                ?
                [
                    IpRenewalPeriodParameter,
                    new("dueDate", "Due date", DecisionParameterKind.Date, Required: true),
                    new("graceEnd", "Grace period end", DecisionParameterKind.Date, Required: false),
                ]
                : [IpRenewalPeriodParameter],
            [effect],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: reversible, RecordOfTruthImpact: true) };

    /// <summary>
    /// The renewal decisions, a closed set of their own. IP records only the standing ones (Pay, Do not renew, and the withdrawal of either), through
    /// <c>DecisionRecordWriter.WriteIpRenewalDecisionAsync</c> (W5's standing path); the engine records a user's (rules task 410). Not in <see cref="All"/>, <see cref="BillingActions"/>, <see cref="RecordProcedureActions"/>,
    /// <see cref="IpCloseActions"/> or <see cref="IpFamilyWizardActions"/>, so no other entry accepts one. Routine: the client's standing order
    /// decided it, or the user's decision is recorded as made. A Pay and a Hold are reversible (owner O8: Pay may become Abandon; Hold may
    /// become Pay or Abandon), and so is a withdrawal (a later instruction may decide again); an Abandon and a Do not renew are not.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpRenewalDefinitions = SeparateIpRenewal(
    [
        IpRenewal(IpRenewalPayCode, "Pay renewal", "Instructs payment of the renewal period", reversible: true),
        IpRenewal(IpRenewalAbandonCode, "Abandon renewal", "Abandons the renewal period; the right will lapse", reversible: false),
        IpRenewal(IpRenewalHoldCode, "Hold renewal", "Keeps the renewal period open for a later decision", reversible: true),
        IpRenewal(IpRenewalDoNotRenewCode, "Do not renew (standing instruction)", "Abandons the renewal period; the right will lapse", reversible: false),
        IpRenewal(IpRenewalStandingWithdrawnCode, "Withdraw a standing renewal decision", "Takes back the standing decision; the renewal period is open again",
            reversible: true, dated: false),
    ]);

    /// <summary>Throws when a standing renewal code is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpRenewal(DecisionActionDefinition[] renewal)
    {
        foreach (var clash in renewal.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Concat(IpFamilyWizardDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: standing renewal code '{clash.Code}' is also a code of another set.");
        }

        return renewal;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> IpRenewalByCode =
        IpRenewalDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>Task 064a: the renewal decision actions, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpRenewalActions => IpRenewalDefinitions;

    /// <summary>Resolves a renewal decision code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpRenewal(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && IpRenewalByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-ip-module-r1, close a renewal period by hand (slice S1): a person's close, the statement of a mistake, the true outcome ──

    /// <summary>A person closes an open renewal period because its fee was paid by another channel.</summary>
    public const string IpRenewalClosePaidOtherCode = "ip-renewal-close-paid-other";

    /// <summary>A person closes an open renewal period because no fee is due for it.</summary>
    public const string IpRenewalCloseNotPayableCode = "ip-renewal-close-not-payable";

    /// <summary>A person states that a renewal period was closed by mistake.</summary>
    public const string IpRenewalClosedByMistakeCode = "ip-renewal-closed-by-mistake";

    /// <summary>A person records the true outcome of a renewal period that is stated as closed by mistake.</summary>
    public const string IpRenewalTrueOutcomeCode = "ip-renewal-true-outcome";

    /// <summary>A person changes the decision on a renewal period without closing a Task.</summary>
    public const string IpRenewalDecisionChangedCode = "ip-renewal-decision-changed";

    private static DecisionActionDefinition IpPeriodClose(string code, string label, string effect, params DecisionActionParameter[] parameters) =>
        new(code, label, PlanLane: null, IsNextStep: false, WorkType: null,
            [new("renewal", "Renewal period", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_iprenewal"), .. parameters],
            [effect],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: false, RecordOfTruthImpact: true) };

    /// <summary>
    /// What a person records about a renewal period by hand, a closed set of its own, recorded ONLY by
    /// <c>DecisionRecordWriter.WriteIpPeriodCloseAsync</c> (the two closes), <c>DecisionRecordWriter.WriteIpPeriodCorrectionAsync</c> (the statement of a
    /// mistake and the true outcome) and <c>DecisionRecordWriter.WriteIpPeriodDecisionChangeAsync</c> (a change of the decision). It is not part of
    /// <see cref="IpRenewalActions"/>, so the standing entry and the rules engine's user decisions accept none of these codes; and it is in no other set, so no
    /// other entry does. Judgement: a person states what happened, or decides. Not reversible: a record stands, and a mistake is stated in a record of its own.
    /// Each parameter code is the <c>Values</c> key the writer records.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpPeriodCloseDefinitions = SeparateIpPeriodClose(
    [
        IpPeriodClose(IpRenewalClosePaidOtherCode, "Close period: paid by another channel", "Closes the renewal period as paid by another channel",
            new("dueDate", "Due date", DecisionParameterKind.Date, Required: true),
            new("lastPayableDate", "Last payable date", DecisionParameterKind.Date, Required: true)),
        IpPeriodClose(IpRenewalCloseNotPayableCode, "Close period: not payable", "Closes the renewal period: no fee is due for it",
            new("dueDate", "Due date", DecisionParameterKind.Date, Required: true),
            new("lastPayableDate", "Last payable date", DecisionParameterKind.Date, Required: true)),
        IpPeriodClose(IpRenewalClosedByMistakeCode, "State that the period was closed by mistake", "The period counts as not settled until its true outcome is recorded"),
        IpPeriodClose(IpRenewalTrueOutcomeCode, "Record the true outcome of the period", "Replaces the outcome of a period stated as closed by mistake",
            new("statement", "Statement of the mistake", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_decisionrecord"),
            new("outcome", "Outcome", DecisionParameterKind.Text, Required: true),
            new("paidOn", "Paid on", DecisionParameterKind.Date, Required: false),
            new("reference", "Reference", DecisionParameterKind.Text, Required: false)),
        IpPeriodClose(IpRenewalDecisionChangedCode, "Change the decision on the period", "Replaces the decision on the renewal period",
            new("dueDate", "Due date", DecisionParameterKind.Date, Required: true),
            new("lastPayableDate", "Last payable date", DecisionParameterKind.Date, Required: true),
            new("decision", "Decision", DecisionParameterKind.Text, Required: true)),
    ]);

    /// <summary>Throws when a period-close code is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpPeriodClose(DecisionActionDefinition[] closes)
    {
        foreach (var clash in closes.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Concat(IpFamilyWizardDefinitions).Concat(IpRenewalDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: period-close code '{clash.Code}' is also a code of another set.");
        }

        return closes;
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> IpPeriodCloseByCode =
        IpPeriodCloseDefinitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    /// <summary>The actions of closing a renewal period by hand, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpPeriodCloseActions => IpPeriodCloseDefinitions;

    /// <summary>Resolves a period-close code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpPeriodClose(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && IpPeriodCloseByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    // ── spaarke-ip-module-r1 task 064 slice R1a: the reinstatement of a lapsed IP right, a Decision with no Signal ──

    /// <summary>The one reinstatement code: a right closed as lapsed is put back in an active stage after the office's decision.</summary>
    public const string IpReinstateCode = DecisionRecordRow.IpReinstateCode;

    /// <summary>
    /// The reinstatement, a closed set of its own, recorded ONLY by <c>DecisionRecordWriter.BuildIpReinstateDecisionAsync</c>: not in
    /// <see cref="All"/>, <see cref="BillingActions"/>, <see cref="RecordProcedureActions"/>, <see cref="IpCloseActions"/>,
    /// <see cref="IpFamilyWizardActions"/>, <see cref="IpRenewalActions"/> or <see cref="IpPeriodCloseActions"/>, so no other entry accepts it. Judgement: a person states what the
    /// office decided and whether the fee was paid. Not reversible: the record stands, and a right that was put back in error is reviewed by a
    /// person. Each parameter code is the <c>Values</c> key the writer records.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpReinstateDefinitions = SeparateIpReinstate(
    [
        new(IpReinstateCode, "Reinstate IP right", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("stage", "Stage", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipstage_ref"),
                new("reinstatedOn", "Reinstated on", DecisionParameterKind.Date, Required: true),
                new("fee", "Fee", DecisionParameterKind.Text, Required: true),
            ],
            ["Puts the lapsed right back in an active stage"],
            Excludes: [],
            DecisionRecordClass.Judgement)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: false, RecordOfTruthImpact: true) },
    ]);

    /// <summary>Throws when the reinstatement code is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpReinstate(DecisionActionDefinition[] reinstate)
    {
        foreach (var clash in reinstate.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Concat(IpFamilyWizardDefinitions).Concat(IpRenewalDefinitions).Concat(IpPeriodCloseDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: reinstatement code '{clash.Code}' is also a code of another set.");
        }

        return reinstate;
    }

    /// <summary>Task 064 slice R1a: the reinstatement action.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpReinstateActions => IpReinstateDefinitions;

    /// <summary>Resolves the reinstatement code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpReinstate(string? code, out DecisionActionDefinition definition)
    {
        definition = IpReinstateDefinitions.FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.Ordinal))!;
        return definition is not null;
    }

    // ── spaarke-ip-module-r1: the lapse of an IP right by a renewal period that was not paid, a Decision of the system ──

    /// <summary>The one lapse code: a right lapsed because a renewal period's last payable day passed without a payment.</summary>
    public const string IpRenewalLapsedCode = "ip-renewal-lapsed";

    /// <summary>
    /// The lapse, a closed set of its own: in no other set, so no entry that takes an action code from a person or a tool accepts it. Nothing writes a record
    /// of it yet. Routine: the system records it, and no person decides. Its parameters are facts of the record
    /// (<c>IpLapseRecordFacts</c>): "renewal" is the fact renewalId, "finalDate" has the same name there.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpLapseDefinitions = SeparateIpLapse(
    [
        new(IpRenewalLapsedCode, "Lapse: renewal period not paid", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("renewal", "Renewal period", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_iprenewal"),
                new("finalDate", "Last payable date", DecisionParameterKind.Date, Required: true),
            ],
            ["Records that the right lapsed by a renewal period that was not paid"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = new DecisionGateFactors(GateRiskTier.Tier2b, Reversible: false, RecordOfTruthImpact: true) },
    ]);

    /// <summary>Throws when the lapse code is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpLapse(DecisionActionDefinition[] lapse)
    {
        foreach (var clash in lapse.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Concat(IpFamilyWizardDefinitions).Concat(IpRenewalDefinitions).Concat(IpPeriodCloseDefinitions).Concat(IpReinstateDefinitions)
                     .Concat(OnboardingDefinitions).Concat(MonitoringDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: lapse code '{clash.Code}' is also a code of another set.");
        }

        return lapse;
    }

    /// <summary>The lapse action.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpLapseActions => IpLapseDefinitions;

    /// <summary>Resolves the lapse code, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpLapse(string? code, out DecisionActionDefinition definition)
    {
        definition = IpLapseDefinitions.FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.Ordinal))!;
        return definition is not null;
    }

    // ── spaarke-ip-module-r1: a close of an IP right for a routine reason and a reopening of a closed right, Decisions with no Signal ──

    /// <summary>A right is closed for a routine reason, or the closed reason or closing stage of a closed right is changed.</summary>
    public const string IpRightClosedCode = "ip-right-closed";

    /// <summary>A closed right is put back in a stage that does not close.</summary>
    public const string IpRightReopenedCode = "ip-right-reopened";

    /// <summary>
    /// The routine close and the reopening, a closed set of their own, recorded ONLY by <c>DecisionRecordWriter.BuildIpRightStateDecisionAsync</c>: in no other
    /// set, so no entry that takes an action code from a person or a tool accepts one. Routine: a person states a status that follows from what happened to
    /// the right. Each parameter code is the <c>Values</c> key the writer records; the reason before is empty for a right that was not closed.
    /// </summary>
    private static readonly DecisionActionDefinition[] IpRightStateDefinitions = SeparateIpRightState(
    [
        new(IpRightClosedCode, "Close IP right", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("closedReasonBefore", "Closed reason before", DecisionParameterKind.Lookup, Required: false, LookupEntity: "sprk_ipclosedreason_ref"),
                new("closedReason", "Closed reason", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipclosedreason_ref"),
                new("stage", "Stage", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipstage_ref"),
            ],
            ["Closes the right"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = IpRightStateGate },
        new(IpRightReopenedCode, "Reopen IP right", PlanLane: null, IsNextStep: false, WorkType: null,
            [
                new("closedReasonBefore", "Closed reason before", DecisionParameterKind.Lookup, Required: false, LookupEntity: "sprk_ipclosedreason_ref"),
                new("stage", "Stage", DecisionParameterKind.Lookup, Required: true, LookupEntity: "sprk_ipstage_ref"),
            ],
            ["Puts the closed right back in a stage that does not close"],
            Excludes: [],
            DecisionRecordClass.Routine)
        { Gate = IpRightStateGate },
    ]);

    /// <summary>A routine close or reopening changes a system-of-record row, and the other of the two undoes it.</summary>
    private static DecisionGateFactors IpRightStateGate => new(GateRiskTier.Tier2b, Reversible: true, RecordOfTruthImpact: true);

    /// <summary>Throws when a code of this set is also a code of another set.</summary>
    private static DecisionActionDefinition[] SeparateIpRightState(DecisionActionDefinition[] rightState)
    {
        foreach (var clash in rightState.Where(p => Definitions.Concat(BillingDefinitions).Concat(RecordProcedureDefinitions).Concat(IpCloseDefinitions)
                     .Concat(IpFamilyWizardDefinitions).Concat(IpRenewalDefinitions).Concat(IpPeriodCloseDefinitions).Concat(IpReinstateDefinitions)
                     .Concat(OnboardingDefinitions).Concat(MonitoringDefinitions).Concat(IpLapseDefinitions).Any(s => s.Code == p.Code)))
        {
            throw new InvalidOperationException($"Action catalog: IP right state code '{clash.Code}' is also a code of another set.");
        }

        return rightState;
    }

    /// <summary>The routine close and the reopening.</summary>
    public static IReadOnlyList<DecisionActionDefinition> IpRightStateActions => IpRightStateDefinitions;

    /// <summary>Resolves a code of this set, as <see cref="TryGet"/> resolves a Signals code: case-sensitive, never guessed.</summary>
    public static bool TryGetIpRightState(string? code, out DecisionActionDefinition definition)
    {
        definition = IpRightStateDefinitions.FirstOrDefault(d => string.Equals(d.Code, code, StringComparison.Ordinal))!;
        return definition is not null;
    }

    /// <summary>
    /// Makes every declared exclusion mutual. Throws (at static initialisation, so the catalog cannot load) when an exclusion
    /// names a code that is not declared: a typo would otherwise silently drop the exclusion.
    /// </summary>
    internal static DecisionActionDefinition[] Mutualize(DecisionActionDefinition[] declared)
    {
        var codes = declared.Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var action in declared)
        {
            foreach (var excluded in action.Excludes.Where(e => !codes.Contains(e)))
            {
                throw new InvalidOperationException(
                    $"Action catalog: '{action.Code}' excludes '{excluded}', which is not a declared action.");
            }
        }

        return declared
            .Select(a => a with
            {
                Excludes = declared
                    .Where(b => b.Code != a.Code && (a.Excludes.Contains(b.Code) || b.Excludes.Contains(a.Code)))
                    .Select(b => b.Code)
                    .ToArray(),
            })
            .ToArray();
    }

    private static readonly FrozenDictionary<string, DecisionActionDefinition> ByCode =
        Definitions.ToFrozenDictionary(d => d.Code, StringComparer.Ordinal);

    private static readonly DecisionDismissalReason[] DecideReasons =
    [
        new("already-approved-offline", "Already approved offline", true, false),
        new("not-material", "Not material", true, false),
        // R-10: a misresolved matter says nothing about whether the rule is noisy, so it never counts.
        new("wrong-matter-misresolved", "Wrong matter - misresolved", false, false),
        new("duplicate", "Duplicate", true, false),
        new("handled-outside-spaarke", "Handled outside Spaarke", true, false),
        new("other", "Other", true, true),
    ];

    private static readonly DecisionDismissalReason[] DoReasons =
    [
        new("already-done-outside-spaarke", "Already done outside Spaarke", true, false),
        new("not-mine", "Not mine", true, false),
        new("no-longer-needed", "No longer needed", true, false),
        new("duplicate", "Duplicate", true, false),
        new("other", "Other", true, true),
    ];

    /// <summary>Every action in the catalog, in declaration order.</summary>
    public static IReadOnlyList<DecisionActionDefinition> All => Definitions;

    /// <summary>Resolves a plan code. Codes are case-sensitive and exact: a near-miss is unknown, never guessed.</summary>
    public static bool TryGet(string? code, out DecisionActionDefinition definition)
    {
        if (code is not null && ByCode.TryGetValue(code, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>
    /// The first pair in <paramref name="takenCodes"/> that excludes each other, or null. Excludes are mutual, so the order
    /// the codes are given in does not matter. An unknown code is not a conflict here (the plan resolver refuses it).
    /// </summary>
    public static (string First, string Second)? FirstConflict(IEnumerable<string> takenCodes)
    {
        var taken = takenCodes.ToList();
        foreach (var code in taken)
        {
            if (TryGet(code, out var action) && taken.FirstOrDefault(other => action.Excludes.Contains(other)) is { } clash)
            {
                return (code, clash);
            }
        }

        return null;
    }

    /// <summary>The closed dismissal-reason list for a lane.</summary>
    public static IReadOnlyList<DecisionDismissalReason> DismissalReasons(DecisionLane lane) =>
        lane == DecisionLane.Decide ? DecideReasons : DoReasons;
}
