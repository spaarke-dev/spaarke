using System.Reflection;
using System.Reflection.Emit;
using Sprk.Bff.Api.Services.Communication.Channels;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 407b (uac-r2 rulings D3/D4 and option A, 2026-12-13): the engine's email draft is a Draft-status
/// <c>sprk_communication</c> made through the one server create, create-only, and nothing in it can send.
/// </summary>
/// <remarks>
/// <para><b>Pins.</b> (1) <see cref="CreateOnlyRecordId.ForEngineDraft"/> and the <see cref="RecordCreationRequest.CreateOnlyId"/> setter are
/// called only by <see cref="EmailDraftHandler"/>. (2) The census ratchet of system creates of <c>sprk_communication</c> through the one
/// server create (<see cref="RecordCreationPrincipal.ForSystem"/>): exactly <see cref="EmailDraftHandler"/>; a new site fails the build. The
/// direct app-only creates of <c>sprk_communication</c> (<c>CommunicationService</c> 4, <c>EmailUploadCaptureService</c> 1,
/// <c>IncomingCommunicationProcessor</c> 1) are counted by <c>RecordOwnerAssignmentCensusTests</c>, whose census fails on a new one.
/// (3) Nothing else in the rules engine names <c>sprk_communication</c> (so no generic Create or Update Record outcome can target it), and
/// <see cref="FieldTarget"/>, the UpdateField outcome's closed target set, stays {EngineEvent, IpRight}. (4) The handler references no send
/// path. (5) The handler writes <c>statuscode</c> only as Draft (1).</para>
/// <para><b>Controls.</b> Every detector runs over the <c>EmailDraftControl*</c> fixtures below: each must-fire fires, each must-not-fire does
/// not. IL is read, never run; no DI resolution (ADR-038 ban B3).</para>
/// </remarks>
public class EmailDraftOutcomeGuardTests
{
    private const string CommunicationTable = "sprk_communication";
    private const string RulesNamespace = "Sprk.Bff.Api.Services.Rules";

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    // ── (1) the create-only id: each factory has one caller ───────────────────────────────────────────────────────

    [Fact(DisplayName = "407b option A, 500b: only EmailDraftHandler and CandidateActionRecorder make a CreateOnlyRecordId or set RecordCreationRequest.CreateOnlyId, each by its own factory")]
    public void OnlyTheTwoCreateOnlyCreates_MakeOrSetACreateOnlyId()
    {
        Assert.Equal([typeof(CandidateActionRecorder), typeof(EmailDraftHandler)], CreateOnlyIdUsers(BffTypes.Value));
        Assert.Equal([typeof(EmailDraftHandler)], FactoryUsers(BffTypes.Value, nameof(CreateOnlyRecordId.ForEngineDraft)));
        Assert.Equal([typeof(CandidateActionRecorder)], FactoryUsers(BffTypes.Value, nameof(CreateOnlyRecordId.ForCandidateAction)));
    }

    [Fact(DisplayName = "407b option A guard controls: a factory call or a setter outside fires; naming them does not")]
    public void CreateOnlyId_Detector_MustFireAndMustNotFire()
    {
        Assert.Equal([typeof(EmailDraftControlMakesAnId)], CreateOnlyIdUsers([typeof(EmailDraftControlMakesAnId)]));
        Assert.Equal([typeof(EmailDraftControlSetsTheId)], CreateOnlyIdUsers([typeof(EmailDraftControlSetsTheId)]));
        Assert.Equal([typeof(EmailDraftControlMakesACandidateActionsId)], CreateOnlyIdUsers([typeof(EmailDraftControlMakesACandidateActionsId)]));
        Assert.Empty(FactoryUsers([typeof(EmailDraftControlMakesACandidateActionsId)], nameof(CreateOnlyRecordId.ForEngineDraft)));
        Assert.Empty(CreateOnlyIdUsers([typeof(EmailDraftControlNamesOnly)]));
    }

    // ── (2) the census ratchet: system creates of sprk_communication through the one server create ───────────────

    /// <summary>The ratchet: every type that system-creates <c>sprk_communication</c> through the one server create. Add a row only with a uac-r2 review.</summary>
    private static readonly Type[] SystemCommunicationCreators = [typeof(EmailDraftHandler)];

    [Fact(DisplayName = "407b D4 census: the one server create system-creates sprk_communication only from EmailDraftHandler (ratchet)")]
    public void SystemCreatesOfCommunications_AreTheCensus()
    {
        var found = SystemCommunicationCreates(BffTypes.Value);
        Assert.True(found.SequenceEqual(SystemCommunicationCreators),
            "A system create of sprk_communication through RecordCreationService outside the census (uac-r2 D4: a new site needs a review " +
            "and a census row). Found: " + string.Join(", ", found.Select(t => t.FullName)));
    }

    [Fact(DisplayName = "407b D4 census controls: ForSystem plus sprk_communication fires; a caller create of it, or a system create of another table, does not")]
    public void Census_Detector_MustFireAndMustNotFire()
    {
        Assert.Equal([typeof(EmailDraftControlSystemCreatesACommunication)], SystemCommunicationCreates([typeof(EmailDraftControlSystemCreatesACommunication)]));
        Assert.Empty(SystemCommunicationCreates([typeof(EmailDraftControlCallerCreatesACommunication)]));
        Assert.Empty(SystemCommunicationCreates([typeof(EmailDraftControlSystemCreatesAnEvent)]));
    }

    // ── (2b) uac-r2 407b pass 1: the closed set of system-create sites, whatever table they build at run time ─────

    /// <summary>
    /// The ratchet: every type that makes the system principal (<see cref="RecordCreationPrincipal.ForSystem"/>, or the
    /// <see cref="RecordCreationPrincipal.SystemPrincipal"/> record directly). A system create skips the caller's checks (FR-07), so a new
    /// site, for any table, needs a uac-r2 review and a row here. Found by an IL scan on 2026-12-13: <c>EngineTaskOrigin</c> only names it in
    /// a doc comment and is not a caller. Task 500b: a docket candidate's create, which the office's data
    /// asks for and no caller, and the create of its Action, for the person whose right to make it was checked before their confirmation was stored.
    /// </summary>
    private static readonly Type[] SystemPrincipalMakers =
        [typeof(EngineEventCreator), typeof(EmailDraftHandler), typeof(CandidateEventCreator), typeof(CandidateActionRecorder)];

    [Fact(DisplayName = "407b uac-r2 pass 1: only the reviewed types make the system principal for the one server create (ratchet)")]
    public void OnlyTheReviewedTypes_MakeTheSystemPrincipal()
    {
        var found = SystemPrincipalUsers(BffTypes.Value);
        Assert.True(found.SequenceEqual(SystemPrincipalMakers.OrderBy(t => t.FullName, StringComparer.Ordinal)),
            "A system create skips the caller's checks (FR-07); a new site needs a uac-r2 review and a row in SystemPrincipalMakers. Found: "
            + string.Join(", ", found.Select(t => t.FullName)));
    }

    [Fact(DisplayName = "407b uac-r2 pass 1 controls: ForSystem with a run-time table, or the record built directly, fires; ForCaller and nameof do not")]
    public void SystemPrincipal_Detector_MustFireAndMustNotFire()
    {
        Assert.Equal([typeof(SystemPrincipalControlRunTimeTable)], SystemPrincipalUsers([typeof(SystemPrincipalControlRunTimeTable)]));
        Assert.Equal([typeof(SystemPrincipalControlDirectRecord)], SystemPrincipalUsers([typeof(SystemPrincipalControlDirectRecord)]));
        Assert.Empty(SystemPrincipalUsers([typeof(EmailDraftControlCallerCreatesACommunication)]));
        Assert.Empty(SystemPrincipalUsers([typeof(SystemPrincipalControlNameOnly)]));
    }

    // ── (3) the rules engine's generic outcomes cannot target sprk_communication ─────────────────────────────────

    [Fact(DisplayName = "407b D4: in the rules engine only EmailDraftHandler names sprk_communication, and UpdateField's target set stays closed")]
    public void NoOtherRulesOutcome_TargetsACommunication()
    {
        var naming = TypesNaming(BffTypes.Value.Where(t => t.Namespace?.StartsWith(RulesNamespace, StringComparison.Ordinal) == true), CommunicationTable);
        Assert.Equal([typeof(EmailDraftHandler)], naming);
        Assert.Equal(new[] { "EngineEvent", "IpRight" }, Enum.GetNames<FieldTarget>());
    }

    [Fact(DisplayName = "407b D4 controls: a type loading sprk_communication is found; one that does not is not")]
    public void Naming_Detector_MustFireAndMustNotFire()
    {
        Assert.Equal([typeof(EmailDraftControlSystemCreatesACommunication)], TypesNaming([typeof(EmailDraftControlSystemCreatesACommunication)], CommunicationTable));
        Assert.Empty(TypesNaming([typeof(EmailDraftControlSystemCreatesAnEvent)], CommunicationTable));
    }

    // ── (4) no send path ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b D4: EmailDraftHandler references no send path (no Communication service or channel, no Graph, no Send method)")]
    public void TheEmailDraftHandler_ReferencesNoSendPath()
    {
        var sends = SendReferences([typeof(EmailDraftHandler)]);
        Assert.True(sends.Length == 0, "A draft is never sent by the engine (D-DK-08). Found: " + string.Join(", ", sends));
    }

    [Fact(DisplayName = "407b D4 controls: a channel send fires; naming it does not")]
    public void Send_Detector_MustFireAndMustNotFire()
    {
        Assert.NotEmpty(SendReferences([typeof(EmailDraftControlSends)]));
        Assert.Empty(SendReferences([typeof(EmailDraftControlNamesOnly)]));
    }

    // ── (5) Draft status only ─────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407b D4: EmailDraftHandler writes statuscode only as Draft (1), and writes it")]
    public void TheEmailDraftHandler_WritesOnlyTheDraftStatus()
    {
        var (writes, other) = StatusWrites([typeof(EmailDraftHandler)]);
        Assert.True(writes > 0, "The guard is armed: the handler's status write is found.");
        Assert.True(other.Length == 0, "Only Draft (1) may be written to statuscode. Found: " + string.Join(", ", other));
    }

    [Fact(DisplayName = "407b D4 controls: a Send status fires; the Draft status does not")]
    public void Status_Detector_MustFireAndMustNotFire()
    {
        Assert.NotEmpty(StatusWrites([typeof(EmailDraftControlWritesSendStatus)]).Other);
        var draft = StatusWrites([typeof(EmailDraftControlWritesDraftStatus)]);
        Assert.Equal(1, draft.Writes);
        Assert.Empty(draft.Other);
    }

    // ── detectors ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static Type[] CreateOnlyIdUsers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested))
            .Where(r => (r.Target.DeclaringType == typeof(CreateOnlyRecordId) && r.Target.IsStatic && r.Target.IsPublic)
                        || (r.Target.DeclaringType == typeof(RecordCreationRequest) && r.Target.Name == "set_" + nameof(RecordCreationRequest.CreateOnlyId)))
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    private static Type[] FactoryUsers(IEnumerable<Type> types, string factory) =>
        IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested))
            .Where(r => r.Target.DeclaringType == typeof(CreateOnlyRecordId) && r.Target.Name == factory)
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Distinct()
            .ToArray();

    private static Type[] TypesNaming(IEnumerable<Type> types, string value)
    {
        var outer = types.Select(IlCallScan.Outermost).Distinct().ToArray();
        return outer.Where(t => IlCallScan.StringLoads(IlCallScan.WithNested(t)).Any(s => s.Value == value))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    private static Type[] SystemCommunicationCreates(IEnumerable<Type> types)
    {
        var outer = types.Select(IlCallScan.Outermost).Distinct().ToArray();
        return outer
            .Where(t => IlCallScan.MethodReferences(IlCallScan.WithNested(t))
                .Any(r => r.Target.DeclaringType == typeof(RecordCreationPrincipal) && r.Target.Name == nameof(RecordCreationPrincipal.ForSystem)))
            .Where(t => IlCallScan.StringLoads(IlCallScan.WithNested(t)).Any(s => s.Value == CommunicationTable))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The outermost types (never <see cref="RecordCreationPrincipal"/> itself) that call ForSystem or build SystemPrincipal.</summary>
    private static Type[] SystemPrincipalUsers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested))
            .Where(r => (r.Target.DeclaringType == typeof(RecordCreationPrincipal) && r.Target.Name == nameof(RecordCreationPrincipal.ForSystem))
                        || r.Target.DeclaringType == typeof(RecordCreationPrincipal.SystemPrincipal) && r.Target.IsConstructor)
            .Select(r => IlCallScan.Outermost(r.Caller))
            .Where(t => t != typeof(RecordCreationPrincipal))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    private static string[] SendReferences(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.SelectMany(IlCallScan.WithNested))
            .Where(r => IsSendPath(r.Target))
            .Select(r => $"{r.Target.DeclaringType?.FullName}.{r.Target.Name}")
            .Distinct()
            .ToArray();

    private static bool IsSendPath(MethodBase target)
    {
        var ns = target.DeclaringType?.Namespace ?? string.Empty;
        return target.Name.StartsWith("Send", StringComparison.Ordinal)
               || ns.StartsWith("Microsoft.Graph", StringComparison.Ordinal)
               || (ns.StartsWith("Sprk.Bff.Api.Services.Communication", StringComparison.Ordinal)
                   && !ns.StartsWith("Sprk.Bff.Api.Services.Communication.Models", StringComparison.Ordinal));
    }

    /// <summary>Every <c>ldstr "statuscode"</c> in the types' bodies, and those not followed directly by <c>ldc.i4.1</c> (Draft).</summary>
    private static (int Writes, string[] Other) StatusWrites(IEnumerable<Type> types)
    {
        var writes = 0;
        var other = new List<string>();
        foreach (var type in types.SelectMany(IlCallScan.WithNested))
        {
            foreach (var method in IlCallScan.DeclaredBodies(type))
            {
                var il = IlCallScan.Instructions(method);
                for (var i = 0; i < il.Count; i++)
                {
                    if (il[i].OpCode != OpCodes.Ldstr || method.Module.ResolveString(il[i].Operand) != "statuscode")
                        continue;
                    writes++;
                    if (i + 1 >= il.Count || il[i + 1].OpCode != OpCodes.Ldc_I4_1)
                        other.Add($"{type.FullName}.{method.Name}@{il[i].Offset}");
                }
            }
        }

        return (writes, [.. other]);
    }
}

// Compiled control fixtures for EmailDraftOutcomeGuardTests. Never run; only their IL is read.

/// <summary>MUST FIRE (1): makes a create-only id outside the handler.</summary>
internal static class EmailDraftControlMakesAnId
{
    internal static CreateOnlyRecordId Make() => CreateOnlyRecordId.ForEngineDraft("k", Guid.NewGuid());
}

/// <summary>MUST FIRE (1), task 500b: makes the id of a docket candidate's Action outside its recorder.</summary>
internal static class EmailDraftControlMakesACandidateActionsId
{
    internal static CreateOnlyRecordId Make() => CreateOnlyRecordId.ForCandidateAction(Guid.NewGuid(), 1);
}

/// <summary>MUST FIRE (1): sets the create-only id outside the handler.</summary>
internal static class EmailDraftControlSetsTheId
{
    internal static RecordCreationRequest Build(RecordCreationPayload payload, CreateOnlyRecordId id) => new("sprk_communication", payload) { CreateOnlyId = id };
}

/// <summary>MUST NOT FIRE (1, 4): only names the factory, the setter and a send.</summary>
internal static class EmailDraftControlNamesOnly
{
    internal static string Name() =>
        nameof(CreateOnlyRecordId.ForEngineDraft) + nameof(RecordCreationRequest.CreateOnlyId) + nameof(ICommunicationChannelSender.SendAsync);
}

/// <summary>MUST FIRE (2, 3): a system create of sprk_communication through the one server create.</summary>
internal static class EmailDraftControlSystemCreatesACommunication
{
    internal static Task<RecordCreationOutcome> Run(RecordCreationService records, RecordCreationPayload payload) =>
        records.CreateAsync(new RecordCreationRequest("sprk_communication", payload), RecordCreationPrincipal.ForSystem(), CancellationToken.None);
}

/// <summary>MUST NOT FIRE (2): a CALLER's create of sprk_communication.</summary>
internal static class EmailDraftControlCallerCreatesACommunication
{
    internal static Task<RecordCreationOutcome> Run(RecordCreationService records, RecordCreationPayload payload, Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient user) =>
        records.CreateAsync(new RecordCreationRequest("sprk_communication", payload), RecordCreationPrincipal.ForCaller(user, null), CancellationToken.None);
}

/// <summary>MUST FIRE (2b): a system create whose table is chosen at run time (the census of a literal cannot see it; this ratchet does).</summary>
internal static class SystemPrincipalControlRunTimeTable
{
    internal static Task<RecordCreationOutcome> Run(RecordCreationService records, RecordCreationPayload payload, string table) =>
        records.CreateAsync(new RecordCreationRequest(table, payload), RecordCreationPrincipal.ForSystem(), CancellationToken.None);
}

/// <summary>MUST FIRE (2b): the system principal built directly, not through ForSystem.</summary>
internal static class SystemPrincipalControlDirectRecord
{
    internal static RecordCreationPrincipal Make() => new RecordCreationPrincipal.SystemPrincipal(null);
}

/// <summary>MUST NOT FIRE (2b): only names the factory.</summary>
internal static class SystemPrincipalControlNameOnly
{
    internal static string Name() => nameof(RecordCreationPrincipal.ForSystem);
}

/// <summary>MUST NOT FIRE (2, 3): a system create of another table.</summary>
internal static class EmailDraftControlSystemCreatesAnEvent
{
    internal static Task<RecordCreationOutcome> Run(RecordCreationService records, RecordCreationPayload payload) =>
        records.CreateAsync(new RecordCreationRequest("sprk_event", payload), RecordCreationPrincipal.ForSystem(), CancellationToken.None);
}

/// <summary>MUST FIRE (4): a channel send.</summary>
internal static class EmailDraftControlSends
{
    internal static Task<ChannelSendResult> Run(ICommunicationChannelSender sender, ChannelSendRequest request) => sender.SendAsync(request, CancellationToken.None);
}

/// <summary>MUST FIRE (5): writes the Send status.</summary>
internal static class EmailDraftControlWritesSendStatus
{
    internal static Dictionary<string, object?> Body() => new() { ["statuscode"] = 659490002 };
}

/// <summary>MUST NOT FIRE (5): writes the Draft status.</summary>
internal static class EmailDraftControlWritesDraftStatus
{
    internal static Dictionary<string, object?> Body() => new() { ["statuscode"] = 1 };
}
