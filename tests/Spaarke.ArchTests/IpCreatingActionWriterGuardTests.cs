using Mono.Cecil;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 062 (uac-r2 rulings 2026-12-15 Q1-4 and 2026-12-16 1a/1d): the fixed-body, app-only creating-Action writer is
/// pinned. Two rules, IL scan of <c>Sprk.Bff.Api</c> (task 023's scan reused, as <see cref="IpWizardRunJobWriterGuardTests"/>).
/// <list type="number">
/// <item><b>One caller.</b> <c>IpCreatingActionWriter.WriteAsync</c> is referenced only by <c>IpCreatingActionRaiser.RaiseAsync</c>, which
/// calls it after the acting user's AppendTo check on the right passed and with a spec built from its own app-only read of the right; no
/// endpoint, job or other service writes a creating Action as the application through it.</item>
/// <item><b>The raiser's entry points are pinned.</b> CREATED (<c>AfterCreateHookAsync</c> → <c>AfterCreateAsync</c>) is entered only from
/// <c>RecordCreationService.CreateAsync</c>, after the commit, for a caller's right on every create path (uac-r2 pass 1 on the dateless active
/// create: the chat create tool never raised it while the hook sat on the child-record route), CONFIRMED (<c>AfterStageMoveHookAsync</c> → <c>AfterConfirmAsync</c>) only from
/// <c>IpStageChange.ApplyAsync</c>, after a committed move out of Planned (contract §2.1), and from <c>IpStageChange.ReinstateAsync</c>, after a
/// recorded reinstatement of a lapsed right (task 064), and from <c>IpKeyFieldChange.ApplyAsync</c>, after a committed filing type change of an
/// active right that has no creating Action.</item>
/// <item><b>The reinstatement's raise has one caller.</b> The gateway's <c>RaiseReinstatementAsync</c> is called only by
/// <c>IpReinstatementRaise.AfterReinstatementAsync</c>, and that only by <c>IpStageChange.ReinstateAsync</c>, after the commit (task 064 slice R1a).</item>
/// <item><b>The reopen's raise has one caller.</b> The gateway's <c>RaiseReopenedAsync</c> is called only by <c>IpReopenRaise.AfterReopenAsync</c>, and that
/// only by <c>IpStageChange.ApplyAsync</c>, after the write of a routine move (rules-engine task 405d): never by the reinstatement.</item>
/// <item><b>Its Dataverse members are pinned.</b> The writer references only <c>RetrieveMultipleAsync</c>, <c>CreateAsync</c>,
/// <c>GetCurrentIdentityIdAsync</c> and <c>ExecuteTransactionAsync</c> of <c>IGenericEntityService</c> (it reads the rows at the right's ids, creates the
/// Action, asks who it is for the identity filter, and sends <c>BaseDateUpdate</c> for the Action it just created; never another update, an upsert or a delete; the family stamp is written by the shared after-create step it awaits, <c>CoreAncestorAfterWriteRestamp</c>, #4948), and the raiser only <c>RetrieveMultipleAsync</c> (it reads the right and
/// the filing type's code; its one write is the writer's).</item>
/// <item><b>B4 engine base-date sync: one update of an existing Action, its base date.</b> The one update of an existing creating Action
/// (<c>IpCreatingActionWriter.BaseDateUpdate</c>, <c>sprk_basedate</c> only) is built only by <c>IpBaseDateChange.ApplyAsync</c> and by the copy of a corrected
/// date (<c>IpPctFilingDateCorrection.ActionToMoveAsync</c>, the one decision whether an Action may be moved; its callers are pinned with their reasons in
/// <see cref="ActionToMoveCallers"/>), which each send it in the right's transaction or, after the right was saved, in one of its own, and by the writer's <c>FollowBaseDateAsync</c>, which sends it alone, on the Action's version, for the Action of the raise that is
/// under way: the right's date may change between the raiser's read and the create, by a change that finds no Action yet. Its one caller is the raiser, after
/// the create and before the engine is told. The Action's deterministic ids (<c>ActionIdOf</c>, <c>ActionIdsOf</c>) are computed only inside the writer, and the rows at
/// them are read (<c>ReadActionsOfAsync</c>) only by the writer, the base-date change's <c>ActionsToSyncAsync</c> and <c>EnsureHeldAsync</c> (which writes nothing), that decision, the late move, the look for a
/// late Action where none may move (<c>LateActionThereAsync</c>, which writes nothing), the last look after a parent change whose owner was not settled
/// (<c>ActionOnAnotherDateAsync</c>, which writes nothing) and the
/// key-field change's <c>CreatingActionAsync</c>, which writes none, and for many rights (<c>ReadActionsOfManyAsync</c>) only by the administrators' list
/// (<c>IpUnfinishedList.ActionsAsync</c>), which writes nothing, and by the follow-up, which looks for a late move that is still open, so no other code addresses an IP creating Action by id; and the base-date change references only
/// <c>UpdateIfRowVersionMatchesAsync</c>, <c>ExecuteTransactionAsync</c> and <c>GetCurrentIdentityIdAsync</c> of <c>IGenericEntityService</c> (its read of
/// the Action is the writer's <c>ReadActionsOfAsync</c>; its <c>EnsureHeldAsync</c> also reads the one right it wrote, <c>RetrieveAsync</c>, the only member it uses), and so does that copy, whose <c>CopyAsync</c> also reads the one right it copies to (<c>RetrieveAsync</c>).</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). Not covered: reflection and <c>dynamic</c> (code review).
/// </summary>
/// <remarks>
/// <b>Maintenance.</b> A new caller of the writer, or a new Dataverse member for either type, needs uac-r2's sign-off and the reason in a comment
/// here. The engine-backed gateway (<c>RulesEngineIpGateway</c>, IP task 062) calls the engine, never this writer.
/// </remarks>
public class IpCreatingActionWriterGuardTests
{
    private const string Ct = "System.Threading.CancellationToken";
    private const string Entities = "Spaarke.Dataverse.IGenericEntityService";
    private const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";
    internal const string Writer = "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionWriter";
    internal const string Raiser = "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser";

    internal static readonly MemberSig WriteAsync = Sig(Writer, "WriteAsync", "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionSpec", Ct);

    /// <summary>The raiser's one method that checks, writes and raises.</summary>
    internal static readonly MemberSig RaiserRaise = Sig(Raiser, "RaiseAsync",
        "System.Guid", "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingTrigger", "System.Nullable`1<System.Guid>", "System.String", Ct,
        "System.Nullable`1<System.Guid>");

    private const string HttpContext = "Microsoft.AspNetCore.Http.HttpContext";
    private const string UserClient = "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient";
    private const string StageChange = "Sprk.Bff.Api.Services.Ip.IpStageChange";

    // The raiser's entry points (task 062 follow-up, contract §2.1): CREATED from the create service's tail (every create path), CONFIRMED from the stage
    // change that moves a right out of Planned and the reinstatement of a lapsed right (task 064), the two moves into an active stage, and from the
    // filing type change of an active right with no creating Action.
    internal static readonly MemberSig AfterCreateAsync = Sig(Raiser, "AfterCreateAsync", "System.Guid", "System.String", "System.Nullable`1<System.Guid>", Ct);
    internal static readonly MemberSig AfterConfirmAsync = Sig(Raiser, "AfterConfirmAsync", "System.Guid", "System.Guid", "System.String", Ct);
    internal static readonly MemberSig AfterCreateHook = Sig(Raiser, "AfterCreateHookAsync",
        HttpContext, "System.String", "System.Guid", "Sprk.Bff.Api.Services.Ip.Engine.IpCreatedRaiseCaller", "Microsoft.Extensions.Logging.ILogger");
    internal static readonly MemberSig AfterStageMoveHook = Sig(Raiser, "AfterStageMoveHookAsync",
        "System.Func`1<" + Raiser + ">", "System.Guid", "System.Guid", UserClient, "System.String", "Microsoft.Extensions.Logging.ILogger");

    // The gateway seam (uac-r2 pass 1 F3): the engine is reached only through the raiser's RaiseAsync, after the acting user's AppendTo check
    // and the Action write. The interface method and each implementation's own method are pinned (a call through a concrete type would not
    // reference the interface's).
    internal const string Gateway = "Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway";
    internal const string EngineGateway = "Sprk.Bff.Api.Services.Ip.Engine.RulesEngineIpGateway";
    internal const string NoEngine = "Sprk.Bff.Api.Services.Ip.Engine.NoEngineGateway";
    private const string Trigger = "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingTrigger";

    private static MemberSig RaiseCreatingAction(string type) =>
        Sig(type, "RaiseCreatingActionAsync", "System.Guid", "System.Guid", "System.Nullable`1<System.Guid>", Trigger, "System.Guid", Ct);

    /// <summary>The gateway's interface method and its two implementations' methods; each has the raiser's <c>RaiseAsync</c> as its ONE caller.</summary>
    internal static readonly IReadOnlyList<MemberSig> GatewayRaiseMembers =
        [RaiseCreatingAction(Gateway), RaiseCreatingAction(EngineGateway), RaiseCreatingAction(NoEngine)];

    /// <summary>The ONE server create (<c>RecordCreationService.CreateAsync</c>), whose tail raises a caller's right's CREATED after the commit.</summary>
    internal static readonly MemberSig RecordCreate = Sig("Sprk.Bff.Api.Services.RecordCreation.RecordCreationService", "CreateAsync",
        "Sprk.Bff.Api.Services.RecordCreation.RecordCreationRequest", "Sprk.Bff.Api.Services.RecordCreation.RecordCreationPrincipal", Ct);

    /// <summary>The typed stage change (<c>PATCH /api/ip/rights/{id}/stage</c>).</summary>
    internal static readonly MemberSig StageChangeApply = Sig(StageChange, "ApplyAsync",
        "System.Guid", "System.Text.Json.JsonElement", UserClient, Entities, "Sprk.Bff.Api.Services.Ip.IpBaseDateChange/WriteAccess",
        "Microsoft.Extensions.Logging.ILogger", "System.String", Ct,
        "System.TimeProvider", "Sprk.Bff.Api.Services.Signals.DecisionRecordWriter", StageChange + "/ConfirmedRaise",
        "System.Func`1<" + Gateway + ">");

    private const string KeyFieldChange = "Sprk.Bff.Api.Services.Ip.IpKeyFieldChange";

    /// <summary>The typed key-field change (<c>PATCH /api/ip/{table}/{id}/key-fields</c>).</summary>
    internal static readonly MemberSig KeyFieldChangeApply = Sig(KeyFieldChange, "ApplyAsync",
        "System.String", "System.Guid", "System.Text.Json.JsonElement", UserClient, Entities, Configuration,
        "Microsoft.Extensions.Logging.ILogger", "System.String", Ct, KeyFieldChange + "/FamilyMove", KeyFieldChange + "/CreatingActionStep",
        "System.TimeProvider");

    /// <summary>Each entry point and its allowed callers.</summary>
    internal static readonly IReadOnlyList<(MemberSig Target, IReadOnlySet<MemberSig> Callers)> EntryPoints =
    [
        (AfterCreateHook, new HashSet<MemberSig> { RecordCreate }),
        (AfterStageMoveHook, new HashSet<MemberSig> { StageChangeApply, Reinstate, KeyFieldChangeApply }),
        (AfterCreateAsync, new HashSet<MemberSig> { AfterCreateHook }),
        (AfterConfirmAsync, new HashSet<MemberSig> { AfterStageMoveHook }),
    ];

    // Task 064 slice R1a: the reinstatement's raise seam.
    private static MemberSig RaiseReinstatement(string type) =>
        Sig(type, "RaiseReinstatementAsync", "System.Guid", "System.Guid", "System.Guid", Ct);

    internal static readonly MemberSig AfterReinstatement = Sig("Sprk.Bff.Api.Services.Ip.Engine.IpReinstatementRaise", "AfterReinstatementAsync",
        "System.Func`1<" + Gateway + ">", "System.Guid", "System.Guid", "System.Guid", "Microsoft.Extensions.Logging.ILogger");

    // Rules-engine task 405d: the reopen's raise seam.
    private static MemberSig RaiseReopened(string type) => Sig(type, "RaiseReopenedAsync", "System.Guid", "System.Int64", "System.Guid", Ct);

    internal static readonly MemberSig AfterReopen = Sig("Sprk.Bff.Api.Services.Ip.Engine.IpReopenRaise", "AfterReopenAsync",
        "System.Func`1<" + Gateway + ">", "System.Guid", "System.Int64", "System.Guid", "Microsoft.Extensions.Logging.ILogger");

    // B4 engine base-date sync (uac-r2 constraint 3: writer-only): the one update of an existing Action and the Action's ids are pinned.
    internal const string BaseDateChange = "Sprk.Bff.Api.Services.Ip.IpBaseDateChange";
    private const string Logger = "Microsoft.Extensions.Logging.ILogger";

    /// <summary>The one update of an existing creating Action: <c>sprk_basedate</c> only.</summary>
    internal static readonly MemberSig BaseDateUpdate = Sig(Writer, "BaseDateUpdate", "System.Guid", "System.DateTime", "System.String");

    /// <summary>The Action's deterministic id from (right, trigger, code).</summary>
    internal static readonly MemberSig ActionIdOf = Sig(Writer, "ActionIdOf", "System.Guid", Trigger, "System.String");

    /// <summary>The four ids of a right, and the one read of the rows at them.</summary>
    internal static readonly MemberSig ActionIdsOf = Sig(Writer, "ActionIdsOf", "System.Guid");
    internal static readonly MemberSig ReadActionsOf = Sig(Writer, "ReadActionsOfAsync", Entities, "System.Guid", Ct);

    /// <summary>The typed base-date change (<c>PATCH /api/ip/rights/{id}/base-date</c>), which sends the Action's update in the right's transaction.</summary>
    internal static readonly MemberSig BaseDateChangeApply = Sig(BaseDateChange, "ApplyAsync",
        "System.Guid", "System.Text.Json.JsonElement", UserClient, Entities, Configuration, BaseDateChange + "/WriteAccess", Logger, "System.String", Ct,
        "System.TimeProvider");

    /// <summary>The base-date change's lookup of the right's creating Action at 062's ids.</summary>
    internal static readonly MemberSig BaseDateChangeFindActions = Sig(BaseDateChange, "ActionsToSyncAsync",
        "System.Guid", "Sprk.Bff.Api.Services.Ip.IpKeyFieldChange/StoredRow", BaseDateChange + "/Change",
        "System.Collections.Generic.IReadOnlyDictionary`2<System.String,System.Object>", UserClient, Entities, Logger, "System.String", Ct);

    /// <summary>The base-date change's look, after a write without a change request ended in a refusal, whether the right and its Actions hold what the write gives them.
    /// It writes nothing: the only member of the application's client it uses is <c>RetrieveAsync</c> (<see cref="BeyondReadingOneRow"/>).</summary>
    internal static readonly MemberSig BaseDateChangeHeld = Sig(BaseDateChange, "EnsureHeldAsync",
        "System.Exception", "System.Guid", Values,
        "System.Collections.Generic.IReadOnlyList`1<System.ValueTuple`4<System.Guid,System.DateTime,System.String,System.Boolean>>",
        Entities, "System.TimeProvider", Logger, "System.String");

    /// <summary>The key-field change's question which creating Action the right has. It refuses the change, words its answer, or takes the Action along
    /// (<see cref="ActionToMoveCallers"/>).</summary>
    internal static readonly MemberSig KeyFieldChangeAsksActions = Sig(KeyFieldChange, "CreatingActionAsync",
        "System.Guid", KeyFieldChange + "/StoredRow", "System.Collections.Generic.IReadOnlyDictionary`2<System.String,System.Object>",
        KeyFieldChange + "/PhaseChange", KeyFieldChange + "/FilingDateWrite", KeyFieldChange + "/CreatingActionStep",
        UserClient, Entities, Logger, "System.String", Ct);

    /// <summary>The writer's update of the Action it just created, when the right's date changed meanwhile.</summary>
    internal static readonly MemberSig FollowBaseDate = Sig(Writer, "FollowBaseDateAsync", "System.Guid", "System.Guid", "System.DateOnly", Ct);

    /// <summary>The raiser's step between the create and the engine: the right's date read again.</summary>
    internal static readonly MemberSig RaiserFollowsBaseDate = Sig(Raiser, "FollowBaseDateAsync", "System.Guid", "System.Guid", "System.String", "System.DateOnly", Ct);

    internal const string DateCorrection = "Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection";

    private const string Lookup = "Spaarke.Dataverse.Ip.Registration.IpRecordLookup";
    private const string TimeLimit = "Sprk.Bff.Api.Services.Dataverse.WriteTimeLimit";
    private const string Values = "System.Collections.Generic.IReadOnlyDictionary`2<System.String,System.Object>";

    /// <summary>The one decision whether a right's creating Action, looked for at 062's ids, may be moved to another date. It writes nothing.</summary>
    internal static readonly MemberSig DateCorrectionMovesAction = Sig(DateCorrection, "ActionToMoveAsync",
        Lookup, Entities, "System.Guid", "System.Guid", "System.String", "System.Nullable`1<System.DateOnly>", "System.DateTime", Ct);

    /// <summary>The move of an Action that was created between the read of the right's Actions and the write of its date.</summary>
    internal static readonly MemberSig MoveLateAction = Sig("Sprk.Bff.Api.Services.Ip.IpLateActionMove", "MoveLateActionAsync",
        Lookup, Entities, Configuration, "Sprk.Bff.Api.Services.Ip.IpSavedDate", TimeLimit, Logger, Ct);

    /// <summary>The look for such an Action where none may move: after a cleared date and after a key-field change with another date. It writes nothing.</summary>
    internal static readonly MemberSig LateActionThere = Sig("Sprk.Bff.Api.Services.Ip.IpLateActionMove", "LateActionThereAsync",
        Lookup, Entities, "System.Guid", "System.Guid", "System.String", "System.DateOnly", Logger);

    /// <summary>The last look after a parent change whose owner was not settled: whether an Action runs from another date than the right has. It writes nothing.</summary>
    internal static readonly MemberSig ActionOnAnotherDate = Sig("Sprk.Bff.Api.Services.Ip.IpLateActionMove", "ActionOnAnotherDateAsync",
        Lookup, Entities, "System.Guid", "System.Guid", "System.String", "System.Nullable`1<System.DateOnly>", Logger, Ct);

    /// <summary>Who asks for that decision, each with the reason. Another one is a decision of its own.</summary>
    internal static readonly IReadOnlyList<(MemberSig Caller, string Reason)> ActionToMoveCallers =
    [
        (Sig(DateCorrection, "CopyAsync", Lookup, Entities, Configuration, "System.Guid", "Sprk.Bff.Api.Services.Ip.IpDateToCopy", TimeLimit, Logger, Ct, "System.Boolean"),
            "The copy of a corrected date to a validation: the validation and its Action are written in one transaction."),
        (Sig(KeyFieldChange, "ActionToTakeAlongAsync", "System.Guid", Values, Values, KeyFieldChange + "/PhaseChange", KeyFieldChange + "/FilingDateWrite", "System.Int32",
                UserClient, Entities, Logger, Ct),
            "A validation gets another European patent and with it another filing date, and nothing else of it changes: the right, its Action and the change request are "
            + "written in one transaction."),
        (MoveLateAction,
            "The right's date is saved, and an Action that was created in between runs from the replaced one: it is moved in a transaction of its own with its change "
            + "request, while the right holds the date that was saved."),
        (LateActionThere,
            "The right's date is saved and no Action moves for it: whether an Action that was created in between runs from the replaced date is said in the answer. "
            + "The update of the decision is not sent."),
        (ActionOnAnotherDate,
            "A parent change was written and the right's owner was not settled: whether an Action runs from another date than the right has by then is said in the answer. "
            + "The update of the decision is not sent."),
    ];

    /// <summary>The callers of <see cref="BaseDateUpdate"/>: the date change, the one decision whether an Action may be moved, and the writer for the Action of the
    /// raise that is under way.</summary>
    internal static readonly IReadOnlySet<MemberSig> BaseDateUpdateCallers = new HashSet<MemberSig> { BaseDateChangeApply, DateCorrectionMovesAction, FollowBaseDate };

    /// <summary>The one way to <see cref="FollowBaseDate"/>: the raiser's step, which only its <c>RaiseAsync</c> runs.</summary>
    internal static readonly IReadOnlyList<(MemberSig Target, IReadOnlySet<MemberSig> Callers)> FollowBaseDateCallers =
    [
        (FollowBaseDate, new HashSet<MemberSig> { RaiserFollowsBaseDate }),
        (RaiserFollowsBaseDate, new HashSet<MemberSig> { RaiserRaise }),
    ];

    /// <summary>Whether an Action was made for a right (rules-engine task 405ag): compares its id with the four ids of the right. It writes nothing.</summary>
    internal static readonly MemberSig IsActionOfRight = Sig(Writer, "IsActionOfRight", "System.Guid", "System.Guid");

    /// <summary>Whether an id is one of those an Action of one code has for a right. It writes nothing.</summary>
    internal static readonly MemberSig IsIdFor = Sig(Writer, "IsIdFor", "System.Guid", "System.Guid", "System.String");

    /// <summary>Whether a person deleted an Action of the right: asks the mark for both ids of a code. It writes nothing.</summary>
    internal static readonly MemberSig DeletedEarlier = Sig(Writer, "DeletedEarlierAsync",
        "Sprk.Bff.Api.Services.Ip.Engine.IpDeletedActionMark", Entities, "System.Guid", "System.String", Ct);

    /// <summary>The same read for many rights, for the administrators' list and for the follow-up, which looks for a late move that is still open. It writes
    /// nothing.</summary>
    internal static readonly MemberSig ReadActionsOfMany = Sig(Writer, "ReadActionsOfManyAsync", Entities, "System.Collections.Generic.IReadOnlyCollection`1<System.Guid>", Ct);

    private const string UnfinishedList = "Sprk.Bff.Api.Services.Ip.IpUnfinishedList";

    internal static readonly MemberSig UnfinishedListActions = Sig(UnfinishedList, "ActionsAsync", Entities,
        "System.Lazy`1<System.Threading.Tasks.Task`1<System.Collections.Generic.IReadOnlyList`1<" + UnfinishedList + "/FilingType>>>",
        "Sprk.Bff.Api.Services.Ip.Engine.IpDeletedActionMark", UnfinishedList + "/Findings", Ct);

    private const string FollowUp = "Sprk.Bff.Api.Services.Ip.IpFactsChangedJob";

    /// <summary>The follow-up's search for the rights below that still need the date or, with it, the move of their Action.</summary>
    internal static readonly MemberSig FollowUpTakers = Sig(FollowUp, "TakersBelowAsync",
        "System.Collections.Generic.IReadOnlyList`1<Sprk.Bff.Api.Services.Ip.IpDateToCopy>", FollowUp + "/LeftOver", FollowUp + "/Run", Ct);

    private static readonly MemberSig Judge = Sig(Writer, "Judge", "System.Collections.Generic.IReadOnlyList`1<Microsoft.Xrm.Sdk.Entity>",
        "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionSpec", "System.Guid", "System.Guid");

    private static readonly MemberSig ReportSecondAction = Sig(Writer, "ReportSecondActionAsync", "System.Guid", "System.Guid", "System.Guid", Ct);

    /// <summary>
    /// The callers of the ids and of the reads at them, each in the writer but nine: the base-date change's lookup and its look after a refusal, the one decision about a move, the late move, the
    /// two looks that write nothing, the key-field change's question, the administrators' list and the follow-up.
    /// </summary>
    internal static readonly IReadOnlyList<(MemberSig Target, IReadOnlySet<MemberSig> Callers)> ActionIdCallers =
    [
        (ActionIdOf, new HashSet<MemberSig> { WriteAsync, ActionIdsOf, DeletedEarlier }),
        (ActionIdsOf, new HashSet<MemberSig> { IsActionOfRight, IsIdFor, Judge, ReadActionsOf, ReadActionsOfMany }),
        (ReadActionsOf, new HashSet<MemberSig> { WriteAsync, ReportSecondAction, FollowBaseDate, BaseDateChangeFindActions, BaseDateChangeHeld, DateCorrectionMovesAction, MoveLateAction, LateActionThere, ActionOnAnotherDate, KeyFieldChangeAsksActions }),
        (ReadActionsOfMany, new HashSet<MemberSig> { UnfinishedListActions, FollowUpTakers }),
        (DateCorrectionMovesAction, ActionToMoveCallers.Select(c => c.Caller).ToHashSet()),
    ];

    /// <summary>uac-r2 ruling Q1-4: the writer's only caller is the raiser.</summary>
    internal static readonly IReadOnlySet<MemberSig> WriterCallers = new HashSet<MemberSig> { RaiserRaise };

    /// <summary>uac-r2 pass 1 F3: the gateway's only caller is the same method.</summary>
    internal static readonly IReadOnlySet<MemberSig> GatewayCallers = new HashSet<MemberSig> { RaiserRaise };

    /// <summary>The <c>IGenericEntityService</c> members each type may reference (by name).</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> DataverseMembers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        // ExecuteTransactionAsync: only FollowBaseDateAsync, with BaseDateUpdate alone, so the Action just created runs from the date the right has.
        [Writer] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync", "CreateAsync", "GetCurrentIdentityIdAsync", "ExecuteTransactionAsync" },
        [Raiser] = new HashSet<string>(StringComparer.Ordinal) { "RetrieveMultipleAsync" },
        // RetrieveAsync: only EnsureHeldAsync, the right it wrote, to answer whether the write is stored.
        [BaseDateChange] = new HashSet<string>(StringComparer.Ordinal) { "UpdateIfRowVersionMatchesAsync", "ExecuteTransactionAsync", "GetCurrentIdentityIdAsync", "RetrieveAsync" },
        // RetrieveAsync: only CopyAsync, the right it copies to, whose version must be the one the person opened.
        [DateCorrection] = new HashSet<string>(StringComparer.Ordinal) { "UpdateIfRowVersionMatchesAsync", "ExecuteTransactionAsync", "GetCurrentIdentityIdAsync", "RetrieveAsync" },
    };

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpCreatingActionWriterGuardControlFixtures).Assembly.Location);

    private const string Fixtures = "Spaarke.ArchTests.IpCreatingActionWriterGuardControlFixtures";

    // =====================================================================================
    // The real assembly (must not fire)
    // =====================================================================================

    [Fact(DisplayName = "IP creating Action: the app-only writer is called only by the raiser")]
    public void TheWriterIsCalledOnlyByTheRaiser()
    {
        using var module = Bff();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(References(module), WriteAsync, WriterCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, WriteAsync, "pinned target"));
        problems.AddRange(DeclarationProblems(module, RaiserRaise, "pinned caller"));

        Assert.True(problems.Count == 0, "uac-r2 ruling Q1-4: a right's creating Action is written as the application only by the raiser:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP creating Action: the rules engine gateway is called only by the raiser's RaiseAsync")]
    public void TheGatewayIsCalledOnlyByTheRaiser()
    {
        using var module = Bff();
        var references = References(module);

        var problems = new List<string>();
        foreach (var member in GatewayRaiseMembers)
        {
            problems.AddRange(DeclarationProblems(module, member, "pinned target"));
            // Only the interface method is called by the raiser (callvirt through the interface); a call through a concrete type must not exist.
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
                references, member, GatewayCallers, callers: member.Type == Gateway ? module : null));
        }

        problems.AddRange(DeclarationProblems(module, RaiserRaise, "pinned caller"));
        Assert.True(problems.Count == 0,
            "uac-r2 pass 1 F3: the gateway hands an Action to the rules engine, so it is called only after the acting user's AppendTo check and the "
            + "Action write, that is, only by IpCreatingActionRaiser.RaiseAsync:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP creating Action guard control (must fire): a gateway call outside the raiser, through the interface and through a concrete type")]
    public void FiresOnAGatewayCallOutsideTheRaiser()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var viaInterface = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseCreatingAction(Gateway), GatewayCallers);
        var viaConcrete = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseCreatingAction(EngineGateway), GatewayCallers);

        Assert.Contains(viaInterface, p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignGatewayCall)}(", StringComparison.Ordinal));
        Assert.Contains(viaConcrete, p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignConcreteGatewayCall)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): the allowed gateway caller passes; a method that only names the gateway does not fire")]
    public void AnAllowedGatewayCallerPasses_AndANameOnlyDoesNotFire()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignGatewayCall), Gateway, "System.Guid"),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseCreatingAction(Gateway), allowed, callers: module));
        Assert.DoesNotContain(
            IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseCreatingAction(Gateway), new HashSet<MemberSig>()),
            p => p.Contains(nameof(IpCreatingActionWriterGuardControlFixtures.NameOnly), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action: the writer and the raiser use only their pinned Dataverse members")]
    public void TheWriterAndTheRaiserUseOnlyTheirPinnedDataverseMembers()
    {
        using var module = Bff();
        var references = References(module);

        var problems = IpWizardRunJobWriterGuardTests.DataverseProblems(references, DataverseMembers);
        foreach (var type in DataverseMembers.Keys)
        {
            if (module.GetType(type) is null)
                problems.Add($"{type} is gone (renamed? update the guard)");
        }

        // Must-fire sanity on the real assembly: the writer does create, and the raiser does read, so the scan sees them.
        if (!references.Any(r => r.Outer == Writer && r.TargetType == Entities && r.TargetName == "CreateAsync"))
            problems.Add($"{Writer} never references {Entities}.CreateAsync (the scan no longer sees the writer? update the guard)");
        if (!references.Any(r => r.Outer == Raiser && r.TargetType == Entities && r.TargetName == "RetrieveMultipleAsync"))
            problems.Add($"{Raiser} never references {Entities}.RetrieveMultipleAsync (the scan no longer sees the raiser? update the guard)");
        if (!references.Any(r => r.Outer == BaseDateChange && r.TargetType == Entities && r.TargetName == "ExecuteTransactionAsync"))
            problems.Add($"{BaseDateChange} never references {Entities}.ExecuteTransactionAsync (the scan no longer sees the base-date change? update the guard)");
        problems.AddRange(ReadsOutside(references, DateCorrection, "CopyAsync"));
        problems.AddRange(ReadsOutside(references, BaseDateChange, "EnsureHeldAsync"));
        problems.AddRange(BeyondReadingOneRow(references, BaseDateChangeHeld));
        if (!references.Any(r => r.Source == BaseDateChangeHeld.ToString() && r.TargetType == Entities && r.TargetName == "RetrieveAsync"))
            problems.Add($"{BaseDateChangeHeld} never references {Entities}.RetrieveAsync (the scan no longer sees it? update the guard)");
        problems.AddRange(WritesOf(references, LateActionThere));
        problems.AddRange(WritesOf(references, ActionOnAnotherDate));

        Assert.True(problems.Count == 0, "uac-r2 ruling Q1: the creating-Action writer is fixed-body:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>A read of one row in <paramref name="type"/> outside its method <paramref name="reader"/>.</summary>
    private static IEnumerable<string> ReadsOutside(IEnumerable<Reference> references, string type, string reader) =>
        references.Where(r => r.Outer == type && r.TargetType == Entities && r.TargetName == "RetrieveAsync" && !r.Source.Contains($"::{reader}(", StringComparison.Ordinal))
            .Select(r => $"{r.Source} reads a row; only {reader} of {type} may");

    /// <summary>What <paramref name="reader"/>, which writes nothing, itself asks of the application's client.</summary>
    private static IEnumerable<string> WritesOf(IEnumerable<Reference> references, MemberSig reader) =>
        references.Where(r => r.Source == reader.ToString() && r.TargetType == Entities).Select(r => $"{r.Source} uses {r.TargetName}; it hands the client to its two reads only");

    /// <summary>What <paramref name="reader"/>, which only reads one row, uses of the application's client beside <c>RetrieveAsync</c>.</summary>
    private static IEnumerable<string> BeyondReadingOneRow(IEnumerable<Reference> references, MemberSig reader) =>
        references.Where(r => r.Source == reader.ToString() && r.TargetType == Entities && r.TargetName != "RetrieveAsync")
            .Select(r => $"{r.Source} uses {r.TargetName}; its only member of the client is RetrieveAsync");

    [Fact(DisplayName = "IP creating Action guard control (must fire): a method that only reads one row uses another member of the client")]
    public void FiresOnAnotherMemberInAMethodThatOnlyReadsOneRow()
    {
        using var module = Controls();

        Assert.Single(BeyondReadingOneRow(References(module), Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.Update), Entities)));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): a method whose only member of the client is RetrieveAsync passes")]
    public void AMethodThatOnlyReadsOneRowPasses()
    {
        using var module = Controls();
        var references = References(module);
        var reader = Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignRowRead), Entities, "System.Guid");

        Assert.Contains(references, r => r.Source == reader.ToString() && r.TargetType == Entities && r.TargetName == "RetrieveAsync");
        Assert.Empty(BeyondReadingOneRow(references, reader));
    }

    [Fact(DisplayName = "IP creating Action guard controls (must fire): a read of one row outside the method that may, and a use of the client in the look for a late Action")]
    public void FiresOnAReadOutsideTheCopy_AndOnAUseOfTheClientInTheLook()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var foreign = Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignRowRead), Entities, "System.Guid");

        Assert.Single(ReadsOutside(references, Fixtures, "CopyAsync"));
        Assert.Empty(ReadsOutside(references, Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignRowRead)));
        Assert.Single(WritesOf(references, foreign));
        Assert.Empty(ReadsOutside(references, DateCorrection, "CopyAsync"));
    }

    [Fact(DisplayName = "IP creating Action: an existing Action's base date is updated only by the typed base-date change, the copy of a corrected date and the raise that just created it, and only the pinned callers address the Action's ids")]
    public void AnExistingActionsBaseDate_IsWrittenOnlyByTheBaseDateChange()
    {
        using var module = Bff();
        var references = References(module);

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BaseDateUpdate, BaseDateUpdateCallers, callers: module);
        problems.AddRange(DeclarationProblems(module, BaseDateUpdate, "pinned target"));
        if (references.Where(r => r.Outer == Writer && r.TargetType == Entities && r.TargetName == "ExecuteTransactionAsync")
            .Any(r => !r.Source.Contains("::FollowBaseDateAsync(", StringComparison.Ordinal)))
        {
            problems.Add($"{Writer} sends a transaction outside FollowBaseDateAsync");
        }

        foreach (var (target, callers) in ActionIdCallers.Concat(FollowBaseDateCallers))
        {
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, callers, callers: module));
            problems.AddRange(DeclarationProblems(module, target, "pinned target"));
        }

        Assert.True(problems.Count == 0, "B4 engine base-date sync (uac-r2): only IpBaseDateChange and IpPctFilingDateCorrection, in the right's transaction, and the raise that just created the Action "
                                         + "write sprk_basedate on an existing creating Action, and only these, the key-field change and the writer address an Action by its deterministic id:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP creating Action guard control (must fire): the Action's base-date update or its id used outside the pinned callers")]
    public void FiresOnABaseDateUpdateOrAnActionIdOutsideThePinnedCallers()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BaseDateUpdate, BaseDateUpdateCallers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignBaseDateUpdate)}(", StringComparison.Ordinal));
        foreach (var (target, callers) in ActionIdCallers)
        {
            Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, callers),
                p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignBaseDateUpdate)}(", StringComparison.Ordinal));
        }

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, FollowBaseDate, FollowBaseDateCallers[0].Callers),
            p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignFollow)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): an allowed caller of the base-date update and of the id passes")]
    public void AnAllowedBaseDateUpdateCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignBaseDateUpdate), Entities, "System.Guid"),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, BaseDateUpdate, allowed, callers: module));
        foreach (var (target, _) in ActionIdCallers)
            Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed, callers: module));
    }

    [Fact(DisplayName = "IP creating Action: the raiser is entered only from the right's create and the move out of Planned")]
    public void TheRaiserIsEnteredOnlyFromItsTwoHooks()
    {
        using var module = Bff();
        var references = References(module);

        var problems = new List<string>();
        foreach (var (target, callers) in EntryPoints)
        {
            problems.AddRange(DeclarationProblems(module, target, "pinned entry point"));
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, callers, callers: module));
        }

        Assert.True(problems.Count == 0, "Task 062 (contract §2.1): CREATED is raised from the child-record create of a right and CONFIRMED from "
                                         + "the stage change that leaves Planned, the reinstatement or a filing type change, nowhere else:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP reinstatement: the raise to the rules engine is called only by the reinstatement route's step after its commit")]
    public void TheReinstatementRaiseIsCalledOnlyByTheReinstatement()
    {
        using var module = Bff();
        var references = References(module);

        var problems = new List<string>();
        foreach (var type in new[] { Gateway, EngineGateway, NoEngine })
        {
            problems.AddRange(DeclarationProblems(module, RaiseReinstatement(type), "pinned target"));
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
                references, RaiseReinstatement(type), new HashSet<MemberSig> { AfterReinstatement }, callers: type == Gateway ? module : null));
        }

        problems.AddRange(DeclarationProblems(module, AfterReinstatement, "pinned target"));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            references, AfterReinstatement, new HashSet<MemberSig> { Reinstate }, callers: module));

        Assert.True(problems.Count == 0, "Task 064 slice R1a: a reinstatement is raised only after its Decision Record is written, by the route that wrote it:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP reinstatement guard control (must fire): the raise called from elsewhere, through the interface, a concrete type and the step")]
    public void FiresOnAReinstatementRaiseFromElsewhere()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var foreign = $"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignReinstatementRaise)}(";

        foreach (var type in new[] { Gateway, EngineGateway })
        {
            Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseReinstatement(type), new HashSet<MemberSig> { AfterReinstatement }),
                p => p.StartsWith(foreign, StringComparison.Ordinal));
        }

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AfterReinstatement, new HashSet<MemberSig> { Reinstate }),
            p => p.StartsWith(foreign, StringComparison.Ordinal));
    }

    // =====================================================================================
    // Controls
    // =====================================================================================

    [Fact(DisplayName = "IP reopen: the raise to the rules engine is called only by the stage change's step after its write")]
    public void TheReopenRaiseIsCalledOnlyByTheStageChange()
    {
        using var module = Bff();
        var references = References(module);

        var problems = new List<string>();
        foreach (var type in new[] { Gateway, EngineGateway, NoEngine })
        {
            problems.AddRange(DeclarationProblems(module, RaiseReopened(type), "pinned target"));
            // Only the interface's method is called; a call through a concrete type must not exist.
            problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
                references, RaiseReopened(type), new HashSet<MemberSig> { AfterReopen }, callers: type == Gateway ? module : null));
        }

        problems.AddRange(DeclarationProblems(module, AfterReopen, "pinned target"));
        problems.AddRange(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(
            references, AfterReopen, new HashSet<MemberSig> { StageChangeApply }, callers: module));

        Assert.True(problems.Count == 0, "Rules-engine task 405d: a reopen is raised only after the write of a routine stage change, by that stage change:\n  "
                                         + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP reopen guard control (must fire): the raise called from elsewhere, through the interface, a concrete type and the step")]
    public void FiresOnAReopenRaiseFromElsewhere()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var foreign = $"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignReopenRaise)}(";

        foreach (var type in new[] { Gateway, EngineGateway })
        {
            Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseReopened(type), new HashSet<MemberSig> { AfterReopen }),
                p => p.StartsWith(foreign, StringComparison.Ordinal));
        }

        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AfterReopen, new HashSet<MemberSig> { StageChangeApply }),
            p => p.StartsWith(foreign, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP reopen guard control (must not fire): an allowed caller, and a method that only names the raise")]
    public void DoesNotFireOnAnAllowedReopenRaise()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignReopenRaise), Gateway, EngineGateway, "System.Guid"),
        };

        foreach (var target in new[] { RaiseReopened(Gateway), RaiseReopened(EngineGateway), AfterReopen })
            Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, allowed, callers: module));
        Assert.DoesNotContain(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, RaiseReopened(Gateway), new HashSet<MemberSig>()),
            p => p.Contains(nameof(IpCreatingActionWriterGuardControlFixtures.NamesTheReopenOnly), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must fire): a raiser entry point called from elsewhere")]
    public void FiresOnAnEntryPointCalledFromElsewhere()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        foreach (var (target, callers) in EntryPoints.Where(e => e.Target == AfterConfirmAsync || e.Target == AfterStageMoveHook))
        {
            Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, target, callers),
                p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignRaise)}(", StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): an entry point's allowed caller passes")]
    public void AnEntryPointsAllowedCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignRaise), Raiser, UserClient),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AfterConfirmAsync, allowed, callers: module));
        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, AfterStageMoveHook, allowed, callers: module));
    }

    [Fact(DisplayName = "IP creating Action guard control (must fire): a writer call outside the raiser")]
    public void FiresOnAWriterCallOutsideTheRaiser()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();

        var problems = IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, WriterCallers);

        Assert.Contains(problems, p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ForeignWrite)}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): the allowed caller passes")]
    public void AnAllowedWriterCallerPasses()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new HashSet<MemberSig>
        {
            Sig(Fixtures, nameof(IpCreatingActionWriterGuardControlFixtures.ForeignWrite), Writer, "Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionSpec"),
        };

        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, WriteAsync, allowed, callers: module));
    }

    [Theory(DisplayName = "IP creating Action guard control (must fire): a Dataverse member outside the pinned set")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Update), "UpdateAsync")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Upsert), "UpsertAsync")]
    [InlineData(nameof(IpCreatingActionWriterGuardControlFixtures.Delete), "DeleteAsync")]
    public void FiresOnAnUnpinnedDataverseMember(string fixture, string member)
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[Writer] };

        Assert.Contains(IpWizardRunJobWriterGuardTests.DataverseProblems(references, allowed),
            p => p.StartsWith($"{Fixtures}::{fixture}(", StringComparison.Ordinal) && p.Contains($"::{member}(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "IP creating Action guard control (must not fire): the pinned Dataverse members pass")]
    public void ThePinnedDataverseMembersPass()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == Fixtures).ToList();
        var allowed = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Fixtures] = DataverseMembers[Writer] };
        Assert.Contains(references, r => r.Source.Contains("::" + nameof(IpCreatingActionWriterGuardControlFixtures.ReadAndCreate) + "(", StringComparison.Ordinal)
                                         && r.TargetType == Entities);

        Assert.DoesNotContain(IpWizardRunJobWriterGuardTests.DataverseProblems(references, allowed),
            p => p.StartsWith($"{Fixtures}::{nameof(IpCreatingActionWriterGuardControlFixtures.ReadAndCreate)}(", StringComparison.Ordinal));
    }
}

/// <summary>NEGATIVE CONTROLS for <see cref="IpCreatingActionWriterGuardTests"/>: never called. They live in the test assembly, so they are not
/// violations (the rules scan <c>Sprk.Bff.Api</c>).</summary>
internal static class IpCreatingActionWriterGuardControlFixtures
{
    internal static Task<IpCreatingActionWriteResult> ForeignWrite(IpCreatingActionWriter writer, IpCreatingActionSpec spec) =>
        writer.WriteAsync(spec, CancellationToken.None);

    internal static Task<bool> ForeignFollow(IpCreatingActionWriter writer, System.Guid right) =>
        writer.FollowBaseDateAsync(right, right, System.DateOnly.MinValue, CancellationToken.None);

    internal static async Task ForeignRaise(IpCreatingActionRaiser raiser, Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient user)
    {
        await raiser.AfterConfirmAsync(System.Guid.Empty, System.Guid.Empty, null, CancellationToken.None);
        await IpCreatingActionRaiser.AfterStageMoveHookAsync(() => raiser, System.Guid.Empty, System.Guid.Empty, user, null,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }

    internal static Task<IpRaiseOutcome> ForeignGatewayCall(IIpRulesEngineGateway gateway, System.Guid right) =>
        gateway.RaiseCreatingActionAsync(right, right, null, IpCreatingTrigger.Created, right, CancellationToken.None);

    internal static Task<IpRaiseOutcome> ForeignConcreteGatewayCall(RulesEngineIpGateway gateway, System.Guid right) =>
        gateway.RaiseCreatingActionAsync(right, right, null, IpCreatingTrigger.Confirmed, right, CancellationToken.None);

    internal static async Task ForeignReinstatementRaise(IIpRulesEngineGateway gateway, RulesEngineIpGateway concrete, System.Guid right)
    {
        await gateway.RaiseReinstatementAsync(right, right, right, CancellationToken.None);
        await concrete.RaiseReinstatementAsync(right, right, right, CancellationToken.None);
        await IpReinstatementRaise.AfterReinstatementAsync(() => gateway, right, right, right, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }

    internal static async Task ForeignReopenRaise(IIpRulesEngineGateway gateway, RulesEngineIpGateway concrete, System.Guid right)
    {
        await gateway.RaiseReopenedAsync(right, 7, right, CancellationToken.None);
        await concrete.RaiseReopenedAsync(right, 7, right, CancellationToken.None);
        await IpReopenRaise.AfterReopenAsync(() => gateway, right, 7, right, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }

    internal static string NamesTheReopenOnly() => nameof(IIpRulesEngineGateway.RaiseReopenedAsync);

    internal static string NameOnly() => nameof(IIpRulesEngineGateway.RaiseCreatingActionAsync);

    internal static Task<Microsoft.Xrm.Sdk.Entity> ForeignRowRead(Spaarke.Dataverse.IGenericEntityService entities, System.Guid right) =>
        entities.RetrieveAsync("sprk_ipright", right, ["sprk_filingdate"], CancellationToken.None);

    internal static async Task<Microsoft.Xrm.Sdk.Messages.UpdateRequest> ForeignBaseDateUpdate(Spaarke.Dataverse.IGenericEntityService entities, System.Guid right)
    {
        await IpCreatingActionWriter.ReadActionsOfAsync(entities, right, CancellationToken.None);
        await IpCreatingActionWriter.ReadActionsOfManyAsync(entities, [right], CancellationToken.None);
        _ = IpCreatingActionWriter.ActionIdsOf(right);
        await Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection.ActionToMoveAsync(
            (_, _, _, _) => Task.FromResult<Microsoft.Xrm.Sdk.Entity?>(null), entities, right, right, "sprk_filingdate", null, System.DateTime.MinValue, CancellationToken.None);
        return IpCreatingActionWriter.BaseDateUpdate(
            IpCreatingActionWriter.ActionIdOf(right, IpCreatingTrigger.Created, "ASSET.FILING.RECORDED"), System.DateTime.MinValue, "1");
    }

    internal static Task Update(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpdateAsync("sprk_event", System.Guid.Empty, [], CancellationToken.None);

    internal static Task Upsert(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.UpsertAsync(new Microsoft.Xrm.Sdk.Entity("sprk_event"), CancellationToken.None);

    internal static Task Delete(Spaarke.Dataverse.IGenericEntityService entities) =>
        entities.DeleteAsync("sprk_event", System.Guid.Empty, CancellationToken.None);

    internal static async Task ReadAndCreate(Spaarke.Dataverse.IGenericEntityService entities)
    {
        await entities.RetrieveMultipleAsync(new Microsoft.Xrm.Sdk.Query.QueryExpression("sprk_event"), CancellationToken.None);
        await entities.CreateAsync(new Microsoft.Xrm.Sdk.Entity("sprk_event"), CancellationToken.None);
        await entities.GetCurrentIdentityIdAsync(CancellationToken.None);
    }
}
