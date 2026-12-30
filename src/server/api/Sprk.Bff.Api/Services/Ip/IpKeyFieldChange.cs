using System.Data;
using System.Globalization;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (owner 2026-12-08, E1; notes/decisions.md "Edits to existing IP records"): the ONE operation that
/// changes an IP record's key fields after create. Every generic update path refuses them (<c>RecordTableRules.Ip.cs</c>:
/// fixed after create, writer-only), so a right's office, IP type, filing type, application or international number, or family,
/// and a family's IP type, change only here, and every IP check runs on the row as it will be (the invoice-family pattern).
/// </summary>
/// <remarks>
/// <para><b>Shape</b> (<c>PATCH /api/ip/{table}/{id}/key-fields</c>): a JSON object of logical names. A lookup is the bare GUID it
/// names (ADR-044) or <c>null</c> to clear it; the IP type is its choice value; a number is printed text or <c>null</c>. The
/// lifecycle is refused with <see cref="IpErrorCodes.LifecycleWrittenDirectly"/>; any other column (the derived identity
/// columns, the reference number, anything else) with <see cref="IpErrorCodes.KeyChangeInvalid"/>; a family clear with
/// <see cref="IpErrorCodes.FamilyMissing"/>. A right's family is sent on its own: with any other field it is
/// <see cref="IpErrorCodes.KeyChangeInvalid"/>. Other columns are edited as before, through the generic paths.</para>
/// <para><b>As the caller.</b> The stored row is read and the change written through the caller's own client
/// (<see cref="IDataverseUserClient"/>), so Dataverse applies their Read, Write, Append and AppendTo; a row they cannot read and a
/// row that does not exist get one 404. The checks read the records the row names as the caller
/// (<see cref="OwnedChildWrite.CallerDisplayRecords"/>).</para>
/// <para><b>With another parent, filing type or filing date, as the application.</b> A change that gives the right another one of the three is one write of the application: the changed
/// fields, the derived columns, the date and the person (<see cref="IpKeyChangePerson"/>), a closed set of columns (<see cref="ApplicationColumns"/>), on the version
/// read before the checks, in one transaction with its change request. What Dataverse would ask of the person is asked as the person directly before it
/// (<see cref="CallerMayMakeChangeAsync"/>): a missing right is 403 <c>record_creation.denied</c>, a question without an answer 503, nothing written. A version that
/// moved is 409 <see cref="IpErrorCodes.ChangeConflict"/>, never sent again; a transaction Dataverse refused (<see cref="TransactionRefused"/>) is 500
/// <see cref="IpErrorCodes.CheckFailed"/>, nothing changed; any other fault is 503 <see cref="IpErrorCodes.SaveNotConfirmed"/>.
/// Any other change is the person's own conditional PATCH.</para>
/// <para><b>The stored base dates</b> are the application's read of them, after the person's own read of the right: for every comparison, for whether the right
/// holds a filing date, and for the date a change request names as replaced. One that is stored and is no date is 500 <see cref="IpErrorCodes.CheckFailed"/>.</para>
/// <para><b>A right's stored status is confirmed first (DEF-40 (c), uac-r2 2026-12-22).</b> Before any rule, the caller's Write on the right (and
/// Append when the change points a lookup at another record) is asked as the caller (<see cref="CallerWriteAsync"/>: 403
/// <c>record_creation.denied</c>, or 503 when a question got no answer), then the stage, lifecycle, closed reason, filing type and parent their read returned are compared with the application's read of them
/// (<see cref="StoredStatusRefusalAsync"/>). A family has none of them, so its change asks neither.</para>
/// <para><b>Identity.</b> The identity columns are derived again from the row as it will be (<see cref="IpIdentity.DeriveAsync"/>,
/// the same derive as the create). The write is conditional on the row's version as read: a write in between answers 412 and
/// nothing is written. A 412 with the row unchanged is the identity key (the change touches no other alternate key), refused with
/// <see cref="IpErrorCodes.IdentityDuplicate"/> (409); a changed row is <see cref="IpErrorCodes.ChangeConflict"/> (409).</para>
/// <para><b>A family move (task 030).</b> Moving a right to another family moves its access: the same write sets the family
/// stamp (<c>sprk_regardingipfamily</c>) with the family, inside the ONE reparent (<see cref="IRecordOwnershipResolver.ReparentAsync"/>,
/// which re-derives the owner from the new family and asks the caller's F3 limit on a move out of a secure family); then the
/// restamper carries the new stamp to every row filed under the right (ADR-034 one hop) — whenever the write was attempted,
/// so an unsettled owner or a fault after the write never leaves the rows on the old family's stamp — and the ONE after-re-file
/// step runs (<c>SecureChildReconciler.AfterRefileAsync</c>, #2091: the right's mirror and the descendants' pass into, out of or
/// between secure families). A move without those dependencies is refused (fail closed).</para>
/// <para><b>A new filing type on an active right (B4, owner rule 2026-12-17).</b> The right's stored dates must hold the base date the NEW
/// type's creating-Action code names (<see cref="IpStageChange.CallerBaseDateVerdictAsync"/>, read as the caller), with the filing date as the
/// next rule leaves it: else 400
/// <see cref="IpErrorCodes.BaseDateRequired"/>; a null, empty or unknown code is 500 <see cref="IpErrorCodes.CheckFailed"/>; <c>NONE</c> needs
/// none. The entry date is set first through the typed base-date change (<see cref="IpBaseDateChange"/>).</para>
/// <para><b>The filing date of a right on a phase route</b> (<see cref="Spaarke.Dataverse.Ip.IpInternationalFilingDate"/>). Asked only when the change
/// gives the right another parent or filing type; the filing types' routes and the parents are read as the caller
/// (<see cref="IpInternationalFilingDateRule.CallerReads"/>). A person who can't open the stored parent of a right on a phase route changes neither
/// (400 <see cref="IpErrorCodes.FilingDateFromPct"/>, before the other checks). On a phase route after the change, the date recorded on the PCT
/// application is set in the same write. A filing type change into or out of the phase routes, on a right that holds a filing date, with no
/// recorded date to set, names <c>sprk_filingdate</c> beside the type (a date or <c>null</c>): else 400
/// <see cref="IpErrorCodes.FilingDateRequiredWithType"/>. A validation and a unitary patent take the date of their European patent by the same rules, with
/// 400 <see cref="IpErrorCodes.FilingDateFromEuropean"/> for a stored parent the person can't open. The body takes that column only with a filing type or parent change.</para>
/// <para><b>A PCT application or a European patent</b> (<see cref="IpPctFilingDateCorrection"/>). A change that gives another filing date to a right that is
/// one before or after it is behind that setting: off, replacing or clearing a stored date is 503 <see cref="IpErrorCodes.PctFilingDateNotAvailable"/>, and the
/// first date of a right that holds none, on the version read, is saved like any other change and has no sentence of its own; on, a right that is one after it answers 200
/// with the two sentences of a corrected date, and the rights below it follow with the follow-up (<see cref="IpFactsChangedJob"/>).</para>
/// <para><b>The creating Action's date.</b> A validation that gets another European patent, and with it another filing date, takes its creating Action along in the
/// same transaction, when the parent is all that changes and its one Action may be moved (<see cref="ActionToTakeAlongAsync"/>). Any other
/// change that would give the right another filing date beside an Action that runs from it is 400 <see cref="IpErrorCodes.FilingDateHasAction"/>, unless the change
/// leaves that Action behind (the right's creating code after it is another one). A date that is the right's own is changed first on its own route, which writes both
/// in one transaction; for a right that takes it from its parent before the change, the refusal has a text of its own
/// (<see cref="IpInternationalFilingDateRule.HasActionFromParentDetail"/>).</para>
/// <para><b>A filing type with another creating code</b> (<c>NONE</c> included). The right's creating Action is read as the application before the
/// write (<see cref="IpCreatingActionWriter.ReadActionsOfAsync"/>; a fault is 500 and nothing is changed). With an Action of the earlier type there,
/// the change is saved and the answer says that it stays and isn't recalculated, or, with <see cref="RefusesTypeChangeBesideAction"/> on, it is 409
/// <see cref="IpErrorCodes.FilingTypeHasAction"/>. With none there, an active right raises CONFIRMED after the write
/// (<see cref="IpCreatingActionRaiser.AfterStageMoveHookAsync"/>), also after a write without a known outcome that may be saved
/// (<see cref="ChangeMayBeSavedAsync"/>), unless a person deleted the Action of the new code, which the answer says
/// (<see cref="KeyChangeNotices"/>). A filing type change that ends with an Action of the new type's own code on another date than the right has
/// after it (the type was changed back and the date in between) is saved, and the answer says so.</para>
/// <para><b>The change request.</b> A change of a right's parent, filing type or filing date has its row in <c>sprk_processingjob</c>, after every check, on every
/// route a right can be on, in the application's transaction (<see cref="IpBaseDateChange.ChangeRowAsync"/>). Without
/// the row nothing is written: 503 <see cref="IpErrorCodes.ChangeNotAvailable"/> without exactly one owner team, 500 otherwise.</para>
/// <para><b>Another parent</b> (<see cref="MoveParentAsync"/>). A change that sets, replaces or clears the parent sends that transaction inside the ONE reparent, so
/// the right's owner follows in the same request, and then runs the step after a re-file. Where the owner could not be settled after the write, the answer is 409
/// <see cref="RecordOwnerUnsettledException.ReasonCode"/> and says that the change may or may not be saved. A change that names no other parent runs no reparent.
/// The new parent is neither the right itself nor a right filed below it (<see cref="ParentChainRefusalAsync"/>): 400 <see cref="IpErrorCodes.ParentNotPossible"/>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the generic update paths (the child-records PATCH, the chat
/// update tool, the playbook writers), which now refuse these columns. Extension: none of them can run the IP checks without a new
/// update hook, which the owner rejected (E1, option A3). Cost of doing nothing: a right's office, number or family could never be
/// corrected after create (a Planned right could never receive its application number).</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers and codes are logged,
/// never a number or a title.</para>
/// </remarks>
internal static partial class IpKeyFieldChange
{
    /// <summary>Whether a filing type change is refused while the right has the Action of the earlier type. The delete route must be live first.</summary>
    internal const bool RefusesTypeChangeBesideAction = false;

    /// <summary>The refusal of a filing type change beside the Action of the earlier type: the whole text.</summary>
    internal const string FilingTypeHasActionDetail =
        "Delete the Action of the earlier filing type first. Its Tasks are deleted with it, after a warning. If you can't open or delete it, ask your administrator.";

    /// <summary>One sentence of a saved change's answer: its stable code and its words. Never an id, a name, a date, a number or a person.</summary>
    internal sealed record KeyChangeNotice(string Code, string Message)
    {
        internal const string ActionLeftCode = "ip_filing_type.action_left";
        internal const string ActionDeletedEarlierCode = "ip_filing_type.action_deleted_earlier";
        internal const string ActionOtherDateCode = "ip_filing_type.action_other_date";
        internal const string ActionNotCreatedCode = "ip_filing_type.action_not_created";

        private const string NotCreatedMessage = "No Action was created for the new filing type, so its Tasks are missing. Please check them.";

        /// <summary>The Action of the earlier type stays and the new type's is missing.</summary>
        internal static KeyChangeNotice ActionLeft { get; } = new(ActionLeftCode,
            "The Action and Tasks of the earlier filing type are still there and aren't recalculated. " + NotCreatedMessage);

        /// <summary>The change calls for the new type's Action and none was created; there is no other.</summary>
        internal static KeyChangeNotice ActionNotCreated { get; } = new(ActionNotCreatedCode, NotCreatedMessage);

        /// <summary>The Action of the earlier type stays and the new type needs none.</summary>
        internal static KeyChangeNotice ActionLeftNoneNeeded { get; } = new(ActionLeftCode,
            "The Action and Tasks of the earlier filing type are still there and aren't recalculated. Please check them.");

        /// <summary>A person deleted the Action of the new type's code, and it is not written again.</summary>
        internal static KeyChangeNotice ActionDeletedEarlier { get; } = new(ActionDeletedEarlierCode,
            "The Action for this filing type was deleted earlier. Please record it by hand.");

        /// <summary>The right's Action of the new type's code runs from another date than the right has.</summary>
        internal static KeyChangeNotice ActionOtherDate { get; } = new(ActionOtherDateCode,
            "The Action of this filing type runs from another date than the one on this record. Please set the date again, so that its Tasks can be checked.");
    }

    /// <summary>The answer of a saved change that has something to say (200); a change with nothing to say is 204.</summary>
    internal sealed record KeyChangeNotices(IReadOnlyList<KeyChangeNotice> Notices);

    /// <summary>The log code of a saved change that leaves an earlier type's Action and has none for the new one (Information, counted).</summary>
    internal const string LeftActionMissingCode = "ip_filing_type.left_action_missing";

    /// <summary>The log code of a saved change that leaves an earlier type's Action where no other is needed (Information, counted).</summary>
    internal const string LeftNoneNeededCode = "ip_filing_type.left_none_needed";

    /// <summary>The log code of a saved change whose own Action runs from another date than the right has (Information, counted).</summary>
    internal const string OwnActionOtherDateCode = "ip_filing_type.own_action_other_date";

    /// <summary>What a filing type change needs for the creating Action: how it is raised after the write (<c>null</c>: not wired, nothing raised).
    /// Production sets nothing else.</summary>
    internal sealed record CreatingActionStep(IpStageChange.ConfirmedRaise? Raise)
    {
        internal bool RefusesBesideAction { get; init; } = RefusesTypeChangeBesideAction;
        internal IpDeletedActionMark DeletedMark { get; init; } = IpCreatingActionWriter.NoDeletedMark;
    }

    /// <summary>One key field: its column, its kind, and for a lookup the target table, entity set and navigation property.</summary>
    private sealed record KeyField(string Column, FieldKind Kind, string? Table = null, string? EntitySet = null, string? Navigation = null);

    private enum FieldKind { Lookup, Choice, Text }

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<KeyField>> FieldsByTable =
        new Dictionary<string, IReadOnlyList<KeyField>>(StringComparer.OrdinalIgnoreCase)
        {
            [IpFamilyInvariant.RightTable] =
            [
                new(IpIdentity.OfficeColumn, FieldKind.Lookup, "sprk_countryregion_ref", "sprk_countryregion_refs", "sprk_OfficeId"),
                new(IpIdentity.IpTypeColumn, FieldKind.Choice),
                new(IpIdentity.FilingTypeColumn, FieldKind.Lookup, IpIdentity.FilingTypeTable, "sprk_ipfilingtype_refs", "sprk_FilingTypeId"),
                new(IpIdentity.ApplicationNumberColumn, FieldKind.Text),
                new(IpIdentity.InternationalNumberColumn, FieldKind.Text),
                new(IpFamilyInvariant.FamilyColumn, FieldKind.Lookup, IpFamilyInvariant.FamilyTable, IpFamilyInvariant.FamilyEntitySet,
                    IpFamilyInvariant.FamilyNavigationProperty),
                // Task 023 (DEF-8, decided 2026-12-08 on the owner's E1 pattern): the procedural parent and the fact columns the
                // classification reads change here, so the classification runs on the row as it will be. Generic updates refuse them.
                new(IpClassificationRules.ParentColumn, FieldKind.Lookup, IpFamilyInvariant.RightTable, "sprk_iprights", "sprk_ParentRightId"),
                new("sprk_entitysize", FieldKind.Choice),
                new("sprk_markform", FieldKind.Choice),
                new("sprk_kindofmark", FieldKind.Choice),
                new("sprk_register", FieldKind.Text),
            ],
            [IpFamilyInvariant.FamilyTable] = [new(IpIdentity.IpTypeColumn, FieldKind.Choice)],
        };

    /// <summary>
    /// The columns of a right the IP checks read besides its key fields, read with the right and merged into the row the checks see;
    /// never written by this operation (the patch carries only the change and the derived columns): the stage (task 022: Planned or
    /// not), and for the status rules (task 023, acceptance criterion 10) the closed reason and the stored lifecycle. The fact columns
    /// and the parent are key fields since task 023 (a test pins <see cref="IpClassificationRules.FactColumns"/> to them).
    /// </summary>
    internal static readonly IReadOnlyList<(string Column, bool IsLookup, bool IsChoice)> RuleContext =
    [
        (IpClassificationRules.StageColumn, true, false),
        (IpStatusRules.ClosedReasonColumn, true, false),
        (IpStatusRules.LifecycleColumn, false, true),
    ];

    private static readonly IReadOnlyList<KeyField> ContextFields =
    [
        .. RuleContext.Select(c => new KeyField(
            c.Column, c.IsLookup ? FieldKind.Lookup : c.IsChoice ? FieldKind.Choice : FieldKind.Text)),
    ];

    /// <summary>The key-field columns of <paramref name="table"/>: the columns this operation changes (empty for another table).</summary>
    internal static IReadOnlyList<string> KeyColumns(string table) =>
        FieldsByTable.TryGetValue(table ?? string.Empty, out var fields) ? [.. fields.Select(f => f.Column)] : [];

    private static readonly IReadOnlyDictionary<string, string> EntitySetByTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [IpFamilyInvariant.RightTable] = "sprk_iprights",
        [IpFamilyInvariant.FamilyTable] = IpFamilyInvariant.FamilyEntitySet,
    };

    /// <summary>The tables whose key fields this operation changes.</summary>
    internal static IReadOnlyCollection<string> Tables => FieldsByTable.Keys.ToArray();

    /// <summary>A refusal of the change's shape (no I/O): the code and the words.</summary>
    internal sealed record ShapeRefusal(string Code, string Detail);

    /// <summary>
    /// The change's shape: the parsed values by column (a lookup as a <see cref="Guid"/> or <c>null</c>, the IP type as a
    /// <see cref="long"/>, a number as text or <c>null</c>), or the refusal. Pure: it reads nothing.
    /// </summary>
    internal static (IReadOnlyDictionary<string, object?>? Change, ShapeRefusal? Refusal) ParseChange(string table, JsonElement body)
    {
        if (!FieldsByTable.TryGetValue(table ?? string.Empty, out var fields))
            return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{table}' has no key fields changed here."));
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "The change names no key field."));

        var change = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            if (column == "sprk_lifecycle")
            {
                return (null, new ShapeRefusal(IpErrorCodes.LifecycleWrittenDirectly,
                    "The lifecycle follows the stage and is never written directly."));
            }

            // The filing date rides along with a filing type or parent change only, and is read apart from the key fields (NamedFilingDate).
            if (column == IpBaseDateMap.FilingDateColumn && TakesFilingDate(table!, body))
            {
                if (NamedFilingDate(body).Refusal is { } dateRefusal)
                    return (null, dateRefusal);
                continue;
            }

            var field = fields.FirstOrDefault(f => f.Column == column);
            if (field is null || change.ContainsKey(column))
            {
                return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid,
                    $"'{property.Name}' is not a key field this operation changes (or is named twice)."));
            }

            var value = property.Value;
            switch (field.Kind)
            {
                case FieldKind.Lookup when value.ValueKind == JsonValueKind.Null:
                    if (column == IpFamilyInvariant.FamilyColumn)
                        return (null, new ShapeRefusal(IpErrorCodes.FamilyMissing, "Every IP right belongs to exactly one family; it cannot be cleared."));
                    // Task 022: a right that names no filing type has nothing to classify (IpClassificationRules admits it), so the
                    // filing type could not be cleared to step around the classification rules.
                    if (column == IpIdentity.FilingTypeColumn)
                        return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "A right keeps its filing type; it can be changed to another, not cleared."));
                    change[column] = null;
                    break;
                case FieldKind.Lookup when value.ValueKind == JsonValueKind.String
                                           && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty:
                    change[column] = id;
                    break;
                case FieldKind.Choice when value.ValueKind == JsonValueKind.Null && column != IpIdentity.IpTypeColumn:
                    // Task 023: a fact choice (entity size, mark form, kind of mark) may be cleared; the IP type may not.
                    change[column] = null;
                    break;
                case FieldKind.Choice when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var option):
                    change[column] = (long)option;
                    break;
                case FieldKind.Text when value.ValueKind == JsonValueKind.Null:
                    change[column] = null;
                    break;
                case FieldKind.Text when value.ValueKind == JsonValueKind.String:
                    var text = value.GetString()!.Trim();
                    change[column] = text.Length == 0 ? null : text;
                    break;
                default:
                    return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{property.Name}' does not hold a value of its kind."));
            }
        }

        // A right's family is changed on its own (uac-r2, 2026-12-22), the family it already holds included: decided on the shape, before any read.
        if (change.Count > 1 && change.ContainsKey(IpFamilyInvariant.FamilyColumn))
        {
            return (null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid,
                "The family is changed on its own. Send the family change by itself, then the other changes."));
        }

        return (change, null);
    }

    /// <summary>Whether the body may name the filing date: it names the right's filing type or parent too.</summary>
    private static bool TakesFilingDate(string table, JsonElement body) =>
        string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
        && body.EnumerateObject().Any(p => p.Name.Trim().ToLowerInvariant() is IpIdentity.FilingTypeColumn or IpClassificationRules.ParentColumn);

    /// <summary>The filing date the body names (a date, or <c>null</c> to clear it), or that it names none; or the refusal of its shape. Pure.</summary>
    private static (bool Named, DateOnly? Date, ShapeRefusal? Refusal) NamedFilingDate(JsonElement body)
    {
        var named = body.EnumerateObject().Where(p => p.Name.Trim().ToLowerInvariant() == IpBaseDateMap.FilingDateColumn).ToList();
        if (named.Count == 0)
            return (false, null, null);
        if (named.Count > 1)
            return (true, null, new ShapeRefusal(IpErrorCodes.KeyChangeInvalid, $"'{named[1].Name}' is named twice."));
        var (date, refusal) = IpBaseDateChange.ParseDate(named[0]);
        return (true, date, refusal);
    }

    /// <summary>
    /// Applies the key-field change to <paramref name="table"/> <paramref name="id"/> as the caller: shape, read, for a right the caller's
    /// Write (<see cref="CallerWriteAsync"/>) and the comparison of its stored status (<see cref="StoredStatusRefusalAsync"/>), the IP checks
    /// on the row as it will be, then one version-conditional write. The HTTP result (204, 200 with <see cref="KeyChangeNotices"/>, or ProblemDetails
    /// with an <c>ip_</c> code).
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        string table, Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, IConfiguration configuration, ILogger logger,
        string traceId, CancellationToken ct, FamilyMove? move = null, CreatingActionStep? creatingAction = null, TimeProvider? clock = null)
    {
        var entity = (table ?? string.Empty).Trim().ToLowerInvariant();
        var (change, shapeRefusal) = ParseChange(entity, body);
        if (shapeRefusal is not null)
        {
            return Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code, $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        var fields = FieldsByTable[entity];
        var entitySet = EntitySetByTable[entity];
        var path = $"{entitySet}({id:D})";

        // ── The stored row, as the caller (a row they cannot read and a missing row: one 404) ──────────────────────────
        // B4: a right's two base dates ride along on the row's JSON (never in the values the checks see), for the base-date rule on a new filing type.
        var (stored, readFailure) = await ReadStoredAsync(entity, id, user, logger, "[IP-KEY-CHANGE]", traceId, ct,
            entity == IpFamilyInvariant.RightTable ? IpBaseDateRule.BaseDateColumns : null).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;
        var storedRow = stored!.Row;
        var version = stored.Version;

        // ── A right: Write on it, asked as the caller, then its stored status compared with the application's read (DEF-40 (c)). Both come before
        // any rule: the rules decide on that status, and a caller who could not make the change is told nothing about it ──────────────────────
        var person = Guid.Empty;
        if (entity == IpFamilyInvariant.RightTable)
        {
            (person, var denied) = await CallerWriteAsync(id, change!, stored, user, logger, traceId, ct).ConfigureAwait(false);
            if (denied is not null)
                return denied;
            (var confirmed, var unconfirmed) = await StoredStatusRefusalAsync(id, stored, entities, logger, "[IP-KEY-CHANGE]", traceId, ct).ConfigureAwait(false);
            if (unconfirmed is not null)
                return unconfirmed;
            stored = confirmed!; // with the two base dates as the application reads them
            storedRow = stored.Row;
        }

        // ── A new parent or filing type can move the filing date; a person who can't open the stored parent the date comes from changes
        // neither, and is told so before any other check ──────────────────────────────────────────────────────────────────────
        PhaseChange? phase = null;
        WriteTimeLimit? limit = null;
        if (entity == IpFamilyInvariant.RightTable)
        {
            var named = NamedFilingDate(body);
            if (FilingTypeChanged(change!, stored.Values) || Changed(change!, stored.Values, IpClassificationRules.ParentColumn))
            {
                // From before the first read of a parent to the write, whatever the route: the change request row is stored before the write, and the
                // follow-up counts on the write not coming later than this after it (IpFactsChangedJob.LateAfter).
                limit = WriteTimeLimit.Starting(clock ?? TimeProvider.System, IpInternationalFilingDateRule.MaxParentAge);
                (phase, var phaseRefusal) = await PhaseBeforeAsync(id, stored, named.Named, named.Date, user, entities, logger, traceId, ct).ConfigureAwait(false);
                if (phaseRefusal is not null)
                    return phaseRefusal;
            }
            else if (named.Named)
            {
                return Problem(StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid,
                    $"Nothing was changed: '{IpBaseDateMap.FilingDateColumn}' is changed here only with another filing type or parent.", traceId);
            }
        }

        var values = new Dictionary<string, object?>(stored.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var (column, value) in change!)
            values[column] = value;
        var row = new IpRuleRow(entity, values)
        {
            FilingTypeSiblings = IpCallerFilingTypeReads.CallerSiblings(user),
            LinkTypeCodes = stored.LinkTypeCodes,
            StoredParentType = IpInternationalFilingDateRule.StoredTypeReads(entities),
            // Task 023 c4 slice C: the stage and closed reason are read as context (RuleContext) and never in a change, so the status
            // on this row is the stored one; a right the stage route closed non-routinely keeps its key fields editable.
            StatusIsStored = true,
        };

        // ── The IP checks on the row as it will be (the create's cores, in the create's order) ──────────────────────────
        var derived = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var read = OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user));
        foreach (var (_, check) in IpRightChecks.All)
        {
            PreWriteResult result;
            try
            {
                result = await check(row, read, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "[IP-KEY-CHANGE] a check of {Table} {Id} faulted; nothing was changed (traceId={TraceId})", entity, id, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            if (result.Refusal is { } refusal)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id} refused: {Code} (traceId={TraceId})", entity, id, refusal.Code ?? "not_found", traceId);
                return RefusalResult(refusal, traceId);
            }

            foreach (var (column, value) in result.AdditionalColumns)
            {
                // Task 023: the status is derived when the stage is set (create, stage change); this operation checks the stored status
                // and never writes it, so a key change touches no column it did not change.
                if (IpStatusRules.DerivedColumns.Contains(column))
                    continue;

                // This write carries a derived value as text or a clear only (the create's WithColumnsSet takes the same shapes,
                // plus a pair-type reference no right check adds): any other value fails closed rather than being dropped.
                if (value is not (null or string))
                {
                    logger.LogError("[IP-KEY-CHANGE] a check of {Table} {Id} derived {Column} as {Type}; nothing was changed (traceId={TraceId})",
                        entity, id, column, value.GetType().Name, traceId);
                    return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                        "A check could not be completed, so nothing was changed.", traceId);
                }

                derived[column] = value;
            }
        }

        // ── Task 023 (DEF-8): a change to a PARENT's filing type or office is checked on each child that names it ───────
        if (entity == IpFamilyInvariant.RightTable && ParentFacingChange(change, stored.Values) && await CheckChildrenAsync(
                id, row, user, entities, read, logger, traceId, ct).ConfigureAwait(false) is { } childRefusal)
        {
            return childRefusal;
        }

        // ── Task 051 (FR-12): a change to the right's office or IP type is checked against the class rows and design items on it ──
        if (entity == IpFamilyInvariant.RightTable && ClassFacingChange(change, stored.Values) && await CheckClassRowsAsync(
                id, row, user, read, traceId, ct).ConfigureAwait(false) is { } classRefusal)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id} refused by the class and design rules (traceId={TraceId})", entity, id, traceId);
            return classRefusal;
        }

        // ── The filing date with the new parent or filing type (IpInternationalFilingDate): kept, set, or the change refused ─────────
        var filingDate = FilingDateWrite.Kept;
        if (phase is not null)
        {
            (filingDate, var filingDateRefusal) = await FilingDateAfterAsync(id, values, phase, user, entities, logger, traceId, ct).ConfigureAwait(false);
            if (filingDateRefusal is not null)
                return filingDateRefusal;
        }

        // ── Another filing date of a right that is a PCT application or a European patent before or after the change: behind the setting, except a first date ──
        IReadOnlyList<KeyChangeNotice> dateNotices = [];
        if (filingDate.Changes)
        {
            (dateNotices, var correctionRefusal) = await SourceFilingDateAsync(
                id, stored.Values, values, IpPctFilingDateCorrection.IsFirstDate(phase!.StoredFilingDate, filingDate.Date), user, configuration, logger, traceId, ct)
                .ConfigureAwait(false);
            if (correctionRefusal is not null)
                return correctionRefusal;
        }

        // ── B4 (owner rule 2026-12-17): a new filing type on an ACTIVE right needs the base date the NEW type's code names ──────────
        // The dates as they will be: the filing date as decided above, the stored entry date (set first through PATCH /api/ip/rights/{id}/base-date).
        // A filing date this change clears is asked too, whatever else it changes.
        if (entity == IpFamilyInvariant.RightTable && !IpStageChange.StoredIsNotActive(stored.Values)
            && (FilingTypeChanged(change, stored.Values) || filingDate is { Changes: true, Date: null })
            && await BaseDateRefusalAsync(id, values, storedRow, filingDate, FilingTypeChanged(change, stored.Values), user, logger, traceId, ct)
                .ConfigureAwait(false) is { } baseDateRefusal)
        {
            return baseDateRefusal;
        }

        // ── The creating Action, read before the write: whether the change keeps it, leaves it behind or calls for one ───────────────
        var action = ActionAfterChange.Nothing;
        if (entity == IpFamilyInvariant.RightTable && (filingDate.Changes || FilingTypeChanged(change, stored.Values)))
        {
            (action, var actionRefusal) = await CreatingActionAsync(
                    id, stored, values, phase, filingDate, creatingAction ?? new CreatingActionStep(null), user, entities, logger, traceId, ct)
                .ConfigureAwait(false);
            if (actionRefusal is not null)
                return actionRefusal;
        }

        // ── A change that gives the right another parent, filing type or filing date is written as the application, in one transaction with its change request
        // and, where one moves with it, the creating Action. What the caller needs for it is asked as the caller first (CallerMayMakeChangeAsync) ───
        var changeId = Guid.NewGuid(); // once per request, before anything is written
        var secondChangeId = Guid.NewGuid(); // the same, for a parent change whose owner is not settled
        IReadOnlyList<IpFactsChangeKind> facts = entity == IpFamilyInvariant.RightTable ? ChangedFacts(change, stored.Values, filingDate) : [];
        List<OrganizationRequest>? asApplication = null;
        if (facts.Count > 0)
        {
            // The fields that get another value; the derived columns belong to the identity, which a move with its Action leaves as it is.
            var rightColumns = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (column, value) in change.Where(c => Changed(change, stored.Values, c.Key)))
                rightColumns[column] = value ?? DBNull.Value;
            if (action.Move is null)
            {
                foreach (var (column, value) in derived)
                    rightColumns[column] = value ?? DBNull.Value;
            }

            if (filingDate.Changes)
                rightColumns[IpBaseDateMap.FilingDateColumn] = filingDate.Date is { } day ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) : DBNull.Value;
            IpKeyChangePerson.Set(rightColumns, person);
            if (RowForApplication(id, version, rightColumns) is not { } right)
            {
                logger.LogError("[IP-KEY-CHANGE] {Id}: a column or value of the change is not one the application writes; nothing was changed | Columns: {Columns} (traceId={TraceId})",
                    id, string.Join(",", rightColumns.Keys), traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            if (await CallerMayMakeChangeAsync(id, change, stored.Values, rightColumns.Keys, person, user, logger, traceId, ct).ConfigureAwait(false) is { } notAllowed)
                return notAllowed;
            if (Changed(change, stored.Values, IpClassificationRules.ParentColumn) && change[IpClassificationRules.ParentColumn] is Guid newParent
                && await ParentChainRefusalAsync(id, newParent, entities, logger, traceId, ct).ConfigureAwait(false) is { } notPossible)
            {
                return notPossible;
            }

            var (changeRow, rowRefusal) = await IpBaseDateChange.ChangeRowAsync(
                "[IP-KEY-CHANGE]", id, changeId, facts, filingDate.Changes ? phase!.StoredFilingDate : null, person, entities, configuration, logger, traceId, ct)
                .ConfigureAwait(false);
            if (rowRefusal is not null)
                return rowRefusal;

            asApplication = [new UpdateRequest { Target = right, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }];
            if (action.Move is not null)
                asApplication.Add(action.Move);
            asApplication.Add(changeRow!);
        }

        // ── One write of any other change, as the caller, conditional on the version read ────────────────────────────
        var patch = new JsonObject();
        foreach (var (column, value) in change)
        {
            // Another parent or filing type is the application's to write (above). One the body names as it is stored is left out: the caller's write names neither.
            if (column is IpIdentity.FilingTypeColumn or IpClassificationRules.ParentColumn)
                continue;
            var field = fields.First(f => f.Column == column);
            switch (field.Kind)
            {
                case FieldKind.Lookup:
                    patch[$"{field.Navigation}@odata.bind"] = value is Guid target ? $"/{field.EntitySet}({target:D})" : null;
                    break;
                case FieldKind.Choice:
                    patch[column] = value is long option ? option : null;
                    break;
                default:
                    patch[column] = (string?)value;
                    break;
            }
        }

        foreach (var (column, value) in derived)
            patch[column] = (string?)value;

        // ── Task 030: a move to another family moves the right's access ─────────────────────────────────────────────
        // The family stamp is written in the same write as the family (the row never names one family and carries the other's
        // stamp); the owner is re-derived from the new family by the ONE reparent (RecordOwnershipResolver), which runs the
        // caller's write inside it; then the restamper carries the stamp to every row filed under the right.
        var movedTo = MovedToFamily(entity, change, storedRow, fields);
        DataverseUserResponse written;
        var writeSent = true;
        var anotherParent = asApplication is not null && Changed(change, stored.Values, IpClassificationRules.ParentColumn);
        if (anotherParent && move is null)
        {
            // Fail closed: another parent requires the reparent.
            logger.LogError("[IP-KEY-CHANGE] {Table} {Id}: a parent change has no reparent; nothing was changed (traceId={TraceId})", entity, id, traceId);
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }

        if (movedTo is { } newFamily)
        {
            patch[$"{IpFamilyInvariant.StampNavigationProperty}@odata.bind"] = $"/{IpFamilyInvariant.FamilyEntitySet}({newFamily:D})";
            if (move is null)
            {
                // Fail closed: without the reparent and the restamper the right would keep its old family's owner and stamps.
                logger.LogError("[IP-KEY-CHANGE] {Table} {Id}: a family move has no reparent or restamper; nothing was changed (traceId={TraceId})",
                    entity, id, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            var state = new MoveState();
            (IResult? Refused, DataverseUserResponse? Failure) moved;
            try
            {
                moved = await MoveFamilyAsync(id, path, patch.ToJsonString(), version, newFamily, user, move, state, logger, traceId, ct)
                    .ConfigureAwait(false);
            }
            finally
            {
                // Review (adversarial pass 1, F2): once the caller's write was attempted, the rows under the right are re-stamped
                // whatever followed — an unsettled owner (409) or a fault after the write can leave the move written. The
                // restamper derives from the right as it is NOW, so a write that did not land re-stamps nothing.
                if (state.WriteAttempted)
                    await RestampRowsUnderAsync(entity, id, move.Restamper, logger, traceId).ConfigureAwait(false);

                // The family was written and the owner step was not settled: the step after a re-file runs,
                // unless the right is known to be back in the family it had. The answer stays as it is.
                if (state is { Written: true, Resolution: null or { IsRefused: true } or { IsForbidden: true } }
                    && (await RightNowAsync(id, entities, clock ?? TimeProvider.System, logger, traceId).ConfigureAwait(false) is not { } now
                        || now.Family != stored.Values.GetValueOrDefault(IpFamilyInvariant.FamilyColumn) as Guid?))
                {
                    await AfterMoveAsync(id, OwningTeamOf(storedRow), move, state.SecureExitCaller, null).ConfigureAwait(false);
                }
            }

            if (moved.Refused is { } refused)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id}: the family move was refused by the owner decision (traceId={TraceId})",
                    entity, id, traceId);
                return refused;
            }

            if (moved.Failure is null)
            {
                // The rows filed under the right are re-stamped above; their Access Permission follows through the reconciliation pass.
                await AfterMoveAsync(id, OwningTeamOf(storedRow), move, state.SecureExitCaller, state.Resolution).ConfigureAwait(false);
                logger.LogInformation("[IP-KEY-CHANGE] {Table} {Id}: moved to family {Family}, {Count} key field(s) changed (traceId={TraceId})",
                    entity, id, newFamily, change.Count, traceId);
                return dateNotices.Count == 0 ? Results.NoContent() : Results.Ok(new KeyChangeNotices(dateNotices));
            }

            written = moved.Failure;
            writeSent = state.WriteAttempted;
        }
        else
        {
            // A change of the parent is not cut off by the request ending from here on, as a family move is not. Nor is one that calls for a creating Action: once
            // it is saved, the raise is made.
            if (anotherParent)
                ct.ThrowIfCancellationRequested();
            var token = anotherParent || action.Raises ? CancellationToken.None : ct;
            try
            {
                if (asApplication is null)
                {
                    using var send = limit?.StartSend(token);
                    written = await user.PatchAsync(path, patch.ToJsonString(), version, send?.Token ?? token).ConfigureAwait(false);
                }
                else
                {
                    if (!anotherParent)
                    {
                        using var send = limit?.StartSend(token);
                        await entities.ExecuteTransactionAsync(asApplication, send?.Token ?? token).ConfigureAwait(false);
                    }
                    else if (await MoveParentAsync(
                                 new(id, asApplication, change[IpClassificationRules.ParentColumn] as Guid?, facts, filingDate.Changes, filingDate.Changes ? phase!.StoredFilingDate : null,
                                     filingDate.Date, action.Move is not null,
                                     action.Raises ? change[IpIdentity.FilingTypeColumn] as Guid? : null, OwningTeamOf(storedRow), person, secondChangeId),
                                 move!, limit, user, entities, configuration, clock ?? TimeProvider.System, logger, traceId).ConfigureAwait(false) is { } notMoved)
                    {
                        return notMoved;
                    }

                    written = DataverseUserResponse.Ok(StatusCodes.Status204NoContent, null);
                }
            }
            catch (WriteTooLateException)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id}: not written, the parent was read too long ago | Code: {Code} (traceId={TraceId})",
                    entity, id, IpInternationalFilingDateRule.TooLateCode, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }
            catch (Exception ex) when (asApplication is not null
                                       && (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex) || DataverseServiceClientImpl.IsAlternateKeyDuplicate(ex)))
            {
                // The transaction names which of the two it was: the right or its Action changed since it was read, or the identity is taken.
                return RefusedAtTheWrite(entity, id, identityTaken: ex is not DBConcurrencyException && !SignalWriter.IsConcurrencyVersionMismatch(ex), logger, traceId);
            }
            catch (Exception ex) when (asApplication is not null && TransactionRefused(ex))
            {
                logger.LogError("[IP-KEY-CHANGE] {Table} {Id}: the write was refused ({ExceptionType}); nothing was changed (traceId={TraceId})",
                    entity, id, ex.GetType().Name, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                written = NoAnswer(ex, id, logger, traceId);
            }
        }

        if (written.IsSuccess)
        {
            logger.LogInformation("[IP-KEY-CHANGE] {Table} {Id}: {Count} key field(s) changed (traceId={TraceId})",
                entity, id, change.Count, traceId);
            if (action.LeftCode is { } left)
            {
                logger.LogInformation("[IP-KEY-CHANGE] the right's creating action is of an earlier filing type | RightId: {RightId} | Code: {Code} | CreatingCode: {CreatingCode} (traceId={TraceId})",
                    id, left, action.CreatingCode, traceId);
            }

            if (action.OnOtherDate.Count > 0)
            {
                logger.LogInformation("[IP-KEY-CHANGE] the right's creating action runs from another date than the right has | RightId: {RightId} | ActionId: {ActionId} | Code: {Code} | CreatingCode: {CreatingCode} (traceId={TraceId})",
                    id, string.Join(",", action.OnOtherDate), OwnActionOtherDateCode, action.CreatingCode, traceId);
            }

            // An Action that was created since the Actions were read, from the date this change replaced, stays on it: it is said, not moved. A first date replaced none.
            IReadOnlyList<KeyChangeNotice> late = filingDate.Changes && phase!.StoredFilingDate is { } replacedDate
                ? await LateActionNoticesAsync(id, stored.Values, values, replacedDate, action, user, entities, logger).ConfigureAwait(false)
                : [];

            // After the commit; the hook asks who the caller is and their AppendTo itself, and never throws. A raise that is refused for the
            // person is said: the write asks no AppendTo on the right, and under another parent the right can have another owner.
            IReadOnlyList<KeyChangeNotice> notRaised = [];
            if (action.Raises)
            {
                var raised = await IpCreatingActionRaiser.AfterStageMoveHookAsync(
                    creatingAction?.Raise?.ResolveRaiser, id, Guid.Empty, user, creatingAction?.Raise?.CallerBearerToken, logger).ConfigureAwait(false);
                if (raised?.Code == IpCreatingActionRaiser.NotAuthorizedCode)
                    notRaised = [KeyChangeNotice.ActionNotCreated];
            }

            IReadOnlyList<KeyChangeNotice> notices = [.. action.Notices, .. late, .. notRaised, .. dateNotices];
            return notices.Count == 0 ? Results.NoContent() : Results.Ok(new KeyChangeNotices(notices));
        }

        if (written.StatusCode == StatusCodes.Status412PreconditionFailed)
        {
            // The row's version as it is now: unchanged, the 412 was the identity key; changed, someone wrote in between.
            var now = await user.GetAsync($"{path}?$select=versionnumber", ct).ConfigureAwait(false);
            var unchanged = now is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } nowRow } && VersionOf(nowRow) == version;
            return RefusedAtTheWrite(entity, id, identityTaken: unchanged, logger, traceId);
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id}: the write failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
            entity, id, written.StatusCode, written.ErrorCode, traceId);
        if (written.StatusCode == StatusCodes.Status404NotFound)
            return NotFound(traceId);

        // A 5xx, a timeout, or no answer to a write that was sent may have landed: never "nothing was changed".
        if (!writeSent || WriteRefused(written.StatusCode))
            return CallerFailure(written, traceId);

        // A change that calls for a creating Action and may be saved: the raise is made, and this answer stays. A family is changed on its own
        // (ParseChange), so a move never calls for one.
        if (action.Raises && await ChangeMayBeSavedAsync(id, version, entities, logger, traceId).ConfigureAwait(false))
        {
            await IpCreatingActionRaiser.AfterStageMoveHookAsync(
                creatingAction?.Raise?.ResolveRaiser, id, Guid.Empty, user, creatingAction?.Raise?.CallerBearerToken, logger).ConfigureAwait(false);
        }

        return NotConfirmed(traceId);
    }

    /// <summary>
    /// What a saved change with another filing date says of a creating Action that runs from the date it replaced and that was not there before the write
    /// (<see cref="IpLateActionMove.LateActionThereAsync"/>): one of the filing type the right has now, and, after a filing type change, one of the type it had. What
    /// the answer says already is not said twice.
    /// </summary>
    private static async Task<IReadOnlyList<KeyChangeNotice>> LateActionNoticesAsync(
        Guid id, IReadOnlyDictionary<string, object?> stored, IReadOnlyDictionary<string, object?> values, DateOnly replaced, ActionAfterChange action,
        IDataverseUserClient user, IGenericEntityService entities, ILogger logger)
    {
        async Task<bool> ThereAsync(IReadOnlyDictionary<string, object?> right) =>
            right.GetValueOrDefault(IpIdentity.FilingTypeColumn) is Guid filingType
            && await IpLateActionMove.LateActionThereAsync(
                IpInternationalFilingDateRule.CallerReads(user), entities, id, filingType, IpBaseDateMap.FilingDateColumn, replaced, logger).ConfigureAwait(false);

        var notices = new List<KeyChangeNotice>();
        if (!action.Notices.Any(n => n.Code == KeyChangeNotice.ActionOtherDateCode) && await ThereAsync(values).ConfigureAwait(false))
            notices.Add(KeyChangeNotice.ActionOtherDate);
        else if (FilingTypeChanged(values, stored) && !action.Notices.Any(n => n.Code == KeyChangeNotice.ActionLeftCode) && await ThereAsync(stored).ConfigureAwait(false))
            notices.Add(KeyChangeNotice.ActionLeftNoneNeeded);
        return notices;
    }

    /// <summary>The 409 of a write that Dataverse refused as a whole: the identity key is taken, or a record was changed after it was read.</summary>
    private static IResult RefusedAtTheWrite(string entity, Guid id, bool identityTaken, ILogger logger, string traceId)
    {
        logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id} refused at the write: {Code} (traceId={TraceId})", entity, id,
            identityTaken ? IpErrorCodes.IdentityDuplicate : IpErrorCodes.ChangeConflict, traceId);
        return identityTaken
            ? Problem(StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate,
                "Another IP right already has this office, IP type, number and identity discriminator, so nothing was changed.", traceId)
            : Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
    }

    /// <summary>The log code of a change without a known outcome that was not saved: no creating Action is raised.</summary>
    internal const string RaiseNotSavedCode = "ip_key_change.not_saved_not_raised";

    /// <summary>The log code of a change without a known outcome that may be saved: its creating Action is raised.</summary>
    internal const string RaiseMayBeSavedCode = "ip_key_change.may_be_saved_raised";

    /// <summary>
    /// Whether a change whose write has no known outcome may be saved, by the application's read of the right. <c>false</c> only when the right is still at
    /// <paramref name="versionBefore"/>. Anything else, and a read that fails, is <c>true</c>: the raise reads the right and decides itself, and writes at most
    /// one Action. One log line either way.
    /// </summary>
    private static async Task<bool> ChangeMayBeSavedAsync(Guid id, long versionBefore, IGenericEntityService entities, ILogger logger, string traceId)
    {
        long? now = null;
        var fault = "none";
        try
        {
            now = (await StoredStatusAsApplicationAsync(id, entities, CancellationToken.None).ConfigureAwait(false))?.Version;
        }
        catch (Exception ex)
        {
            fault = ex.GetType().Name;
        }

        var mayBeSaved = now != versionBefore;
        logger.LogWarning("[IP-KEY-CHANGE] {Id}: a change that calls for a creating action got no answer | Code: {Code} | ExceptionType: {ExceptionType} (traceId={TraceId})",
            id, mayBeSaved ? RaiseMayBeSavedCode : RaiseNotSavedCode, fault, traceId);
        return mayBeSaved;
    }

    /// <summary>Whether the write's own answer says it was refused, so wrote nothing: a 4xx that is not a timeout (408).</summary>
    private static bool WriteRefused(int status) => status is >= 400 and < 500 and not StatusCodes.Status408RequestTimeout;

    /// <summary>
    /// Whether <paramref name="failure"/> says that Dataverse refused one request of a transaction, so that all of it was rolled back and nothing was changed: the
    /// fault names that request (<see cref="DataverseTransactionException.FailedRequestIndex"/>, or the SDK's own fault). Anything else, a fault that names none
    /// included, is not known: the change may be saved. Shared with the base-date change and the close.
    /// </summary>
    internal static bool TransactionRefused(Exception? failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is DataverseTransactionException transaction)
                return transaction is { OutcomeUnknown: false, FailedRequestIndex: not null };
            if (current is FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> { Detail: Microsoft.Xrm.Sdk.ExecuteTransactionFault { FaultedRequestIndex: >= 0 } })
                return true;
        }

        return false;
    }

    /// <summary>A write that got no answer (a fault or a timeout the caller did not cause), as the answer without a status the caller's client gives for
    /// a failed transport, so it ends as <see cref="NotConfirmed"/>.</summary>
    private static DataverseUserResponse NoAnswer(Exception ex, Guid id, ILogger logger, string traceId)
    {
        logger.LogError("[IP-KEY-CHANGE] {Id}: the write got no answer ({ExceptionType}) (traceId={TraceId})", id, ex.GetType().Name, traceId);
        return DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.ServiceError, "The write got no answer.");
    }

    /// <summary>A stored row, as read for a change: its JSON, version, the values the checks decide on, and a right's link-type codes.</summary>
    internal sealed record StoredRow(JsonElement Row, long Version, IReadOnlyDictionary<string, object?> Values, IReadOnlyList<string>? LinkTypeCodes);

    /// <summary>
    /// The stored <paramref name="entity"/> <paramref name="id"/> AS THE CALLER: its key fields, for a right the columns the IP checks
    /// read besides them (<see cref="RuleContext"/>; a null stage, closed reason or lifecycle is left out, so "names" is "has a value"),
    /// the row's version and owning team, and for a right its links (the required-link check asks for their link-type codes). Shared
    /// by the key-field change and the stage change (<see cref="IpStageChange"/>). The failure is the HTTP answer: a row the caller
    /// cannot read and a missing row are one 404; a read that did not answer is 500 <see cref="IpErrorCodes.CheckFailed"/>.
    /// A right with a stage but no readable lifecycle, or a lifecycle but no readable stage, is that same 500 (DEF-40 (c), uac-r2 rulings
    /// 2026-12-22): every writer sets the two together, so its status is not known and no change of it is decided (one Error line names the right
    /// and the column that was not read, under <paramref name="logTag"/>, never a value). A right with neither is read as
    /// one that has no stage yet; whether that is what is stored is <see cref="StoredStatusRefusalAsync"/>'s question, which every change of a right
    /// asks after this read, once the caller's rights on it are confirmed.
    /// <paramref name="extraColumns"/> (task 062): plain column names also selected and left on <see cref="StoredRow.Row"/> only.
    /// </summary>
    internal static async Task<(StoredRow? Stored, IResult? Failure)> ReadStoredAsync(
        string entity, Guid id, IDataverseUserClient user, ILogger logger, string logTag, string traceId, CancellationToken ct,
        IReadOnlyList<string>? extraColumns = null)
    {
        var fields = FieldsByTable[entity];
        var contextFields = entity == IpFamilyInvariant.RightTable ? ContextFields : [];
        var path = $"{EntitySetByTable[entity]}({id:D})";

        // Task 030: the owning team too, as read before the write — whether a moved right WAS isolated (the after-re-file step).
        // Task 062: extraColumns are plain columns a caller wants on StoredRow.Row only (the stage change reads the right's two base dates);
        // they are never merged into Values, so no rule check sees them.
        var select = string.Join(",", fields.Concat(contextFields).Select(SelectName).Concat(extraColumns ?? []));
        var stored = await user.GetAsync($"{path}?$select={select},versionnumber,{OwningTeamValue}", ct).ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return (null, stored.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? NotFound(traceId)
                : CallerFailure(stored, traceId));
        }

        if (stored.Body is not { ValueKind: JsonValueKind.Object } storedRow || VersionOf(storedRow) is not { } version)
        {
            return (null, Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The record could not be read, so nothing was changed.", traceId));
        }

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
            values[field.Column] = StoredValue(storedRow, field);
        foreach (var field in contextFields)
        {
            if (StoredValue(storedRow, field) is { } value)
                values[field.Column] = value;
        }

        if (entity != IpFamilyInvariant.RightTable)
            return (new StoredRow(storedRow.Clone(), version, values, null), null);

        // Every caller (stage, key-field, base-date) decides on whether the right is active: a stage without a lifecycle, or a lifecycle without a
        // stage, cannot say, so it stops here, before any rule. (A null stage or lifecycle is not in values at all; an unreadable one neither.)
        var hasStage = values.TryGetValue(IpClassificationRules.StageColumn, out var stage) && stage is Guid stageId && stageId != Guid.Empty;
        if (hasStage != values.ContainsKey(IpStatusRules.LifecycleColumn))
        {
            logger.LogError("{Tag} {Id}: the right's stage and lifecycle were not both read; nothing was changed | Missing: {Column} (traceId={TraceId})",
                logTag, id, hasStage ? IpStatusRules.LifecycleColumn : IpClassificationRules.StageColumn, traceId);
            return (null, Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                (hasStage ? "The record has a stage but its lifecycle could not be read" : "The record has a lifecycle but its stage could not be read")
                + ", so nothing was changed. Ask your administrator to check the record.", traceId));
        }

        var links = await user.GetAsync(
                $"sprk_iprightlinks?$select=_sprk_linktypeid_value&$expand=sprk_LinkTypeId($select=sprk_code)&$filter=_sprk_fromrightid_value eq {id:D}",
                ct)
            .ConfigureAwait(false);
        if (!links.IsSuccess)
            return (null, CallerFailure(links, traceId));
        if (links.Body is not { ValueKind: JsonValueKind.Object } linksBody || !linksBody.TryGetProperty("value", out var linkRows)
            || linkRows.ValueKind != JsonValueKind.Array)
        {
            return (null, Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The record's links could not be read, so nothing was changed.", traceId));
        }

        IReadOnlyList<string> linkCodes =
        [
            .. linkRows.EnumerateArray()
                .Select(l => l.TryGetProperty("sprk_LinkTypeId", out var type) && type.ValueKind == JsonValueKind.Object
                             && type.TryGetProperty("sprk_code", out var code) && code.ValueKind == JsonValueKind.String
                    ? code.GetString()
                    : null)
                .OfType<string>(),
        ];
        return (new StoredRow(storedRow.Clone(), version, values, linkCodes), null);
    }

    /// <summary>The stored status columns the rules decide on: a right's stage, lifecycle and closed reason.</summary>
    private static readonly IReadOnlyList<string> StoredStatusColumns = [.. RuleContext.Select(c => c.Column)];

    /// <summary>What the caller's read of a right must show as the application's does: the stored status, the filing type and the parent.</summary>
    private static readonly IReadOnlyList<string> ComparedColumns = [.. StoredStatusColumns, IpIdentity.FilingTypeColumn, IpClassificationRules.ParentColumn];

    private const string VersionColumn = "versionnumber";

    /// <summary>
    /// DEF-40 (c) (uac-r2, 2026-12-22): the ONE comparison of the stage, lifecycle, closed reason, filing type and parent the caller's read returned
    /// (<paramref name="stored"/>) with the same columns read AS THE APPLICATION. A column-secured value the caller may not read comes back empty,
    /// with no error, so the rules may run on the caller's read only when both reads agree. The stage change (inside its caller check), the
    /// key-field change and the base-date change all ask it AFTER the caller's rights on the right are confirmed and before any rule or write.
    /// </summary>
    /// <remarks>
    /// <para><b>Answers.</b> <c>null</c> when the versions and the five values are the same: from then on what every rule goes by is what is stored. A version that moved is the ordinary 409
    /// <see cref="IpErrorCodes.ChangeConflict"/>. The same version with a different value is 500 <see cref="IpErrorCodes.CheckFailed"/>: the caller is
    /// told only to ask an administrator to check the record, and the log names the right and the columns, never a value. The same holds for a base date that is
    /// in the caller's read and not in the application's. A read that fails, returns no
    /// row or returns no version is 500 <see cref="IpErrorCodes.CheckFailed"/> too. Nothing has been written when this answers.</para>
    /// <para>The status of the application's read reaches no rule and no answer. <b>The two base dates do:</b> the same read holds them
    /// (<see cref="IpBaseDateRule.BaseDateColumns"/>), and the row that is handed back (null with a refusal) carries them as stored. Every rule, every comparison and the date a
    /// change request names as replaced go by that row, never by the dates of the caller's read. The read requires the application to hold Read on all
    /// seven columns (its field-security profile; proved by the live step's <c>-Verify</c>).</para>
    /// </remarks>
    internal static async Task<(StoredRow? Stored, IResult? Refusal)> StoredStatusRefusalAsync(
        Guid id, StoredRow stored, IGenericEntityService entities, ILogger logger, string logTag, string traceId, CancellationToken ct)
    {
        Microsoft.Xrm.Sdk.Entity? asApplication = null;
        string? fault = null;
        try
        {
            asApplication = await entities.RetrieveAsync(
                IpFamilyInvariant.RightTable, id, [.. ComparedColumns, .. IpBaseDateRule.BaseDateColumns, VersionColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        if (asApplication is null || ApplicationVersionOf(asApplication) is not { } version)
        {
            logger.LogError("{Tag} {Id}: the application could not read the right's stored status and version ({Reason}); nothing was changed (traceId={TraceId})",
                logTag, id, fault ?? "no row or no version", traceId);
            return (null, Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId));
        }

        if (version != stored.Version)
        {
            logger.LogWarning("{Tag} {Id} refused before any rule: {Code} (traceId={TraceId})", logTag, id, IpErrorCodes.ChangeConflict, traceId);
            return (null, Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId));
        }

        // A base date the caller's read shows and the application's does not is not "no date" either.
        var different = ComparedColumns
            .Where(c => !Equals(stored.Values.TryGetValue(c, out var asCaller) ? asCaller : null, ApplicationValue(asApplication, c)))
            .Concat(IpBaseDateRule.BaseDateColumns.Where(c =>
                stored.Row.TryGetProperty(c, out var asCaller) && asCaller.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && ApplicationValue(asApplication, c) is null))
            .ToList();
        if (different.Count == 0)
            return (stored with { Row = WithStoredBaseDates(stored.Row, asApplication) }, null);

        logger.LogError("{Tag} {Id}: the caller's read of the right's stored status, filing type, parent or base dates is not the application's; nothing was changed | Columns: {Columns} (traceId={TraceId})",
            logTag, id, string.Join(",", different), traceId);
        return (null, Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "The record could not be checked, so nothing was changed. Ask your administrator to check the record.", traceId));
    }

    /// <summary>The row as read, with the two base dates of <paramref name="asApplication"/> in the caller's shape (<c>yyyy-MM-dd</c>, <c>null</c> when empty). What
    /// is not a date stays one that can't be read (<see cref="IpInternationalFilingDateRule.TryReadStoredDate"/>).</summary>
    private static JsonElement WithStoredBaseDates(JsonElement row, Microsoft.Xrm.Sdk.Entity asApplication)
    {
        var dated = JsonObject.Create(row)!;
        foreach (var column in IpBaseDateRule.BaseDateColumns)
        {
            dated[column] = asApplication.Attributes.TryGetValue(column, out var value) && value is not null
                ? Spaarke.Dataverse.Ip.IpInternationalFilingDate.TryReadDate(value, out var date) && date is { } day ? IpInternationalFilingDateRule.Text(day) : "not a date"
                : null;
        }

        return JsonSerializer.SerializeToElement(dated);
    }

    /// <summary>
    /// The right's version, stage and lifecycle now, by the application's read of <see cref="StoredStatusRefusalAsync"/>, for the one question whether a
    /// change whose write has no known outcome was saved (<see cref="IpStageChange"/>, <see cref="ChangeMayBeSavedAsync"/>). <c>null</c>: no row or no version. A fault is thrown. It
    /// reaches no answer to the caller.
    /// </summary>
    internal static async Task<(long Version, Guid? Stage, long? Lifecycle)?> StoredStatusAsApplicationAsync(
        Guid id, IGenericEntityService entities, CancellationToken ct)
    {
        var row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, id, [.. StoredStatusColumns, VersionColumn], ct).ConfigureAwait(false);
        return row is not null && ApplicationVersionOf(row) is { } version
            ? (version, ApplicationValue(row, IpClassificationRules.StageColumn) as Guid?, ApplicationValue(row, IpStatusRules.LifecycleColumn) as long?)
            : null;
    }

    /// <summary>
    /// The right's version and its base date in <paramref name="column"/> now, by the application's read, for a write that goes by the date the right holds
    /// (<see cref="IpPctFilingDateCorrection.CopyAsync"/>, <see cref="IpLateActionMove.MoveLateActionAsync"/>), and for whether a parent has a filing date
    /// (<see cref="IpInternationalFilingDateRule.ParentAsync"/>). <c>null</c>: no row, no version, or what is
    /// stored is not a date. A fault is thrown. It reaches no answer to the caller.
    /// </summary>
    internal static async Task<(long Version, DateOnly? Date)?> StoredBaseDateAsApplicationAsync(
        Guid id, string column, IGenericEntityService entities, CancellationToken ct)
    {
        var row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, id, [column, VersionColumn], ct).ConfigureAwait(false);
        return row is not null && ApplicationVersionOf(row) is { } version
               && Spaarke.Dataverse.Ip.IpInternationalFilingDate.TryReadDate(row.Attributes.TryGetValue(column, out var value) ? value : null, out var date)
            ? (version, date)
            : null;
    }

    /// <summary>An application-read status column in the shape <see cref="StoredRow.Values"/> holds it: a lookup's id, a choice as <see cref="long"/>,
    /// <c>null</c> when empty. Any other type is returned as it is, so it equals nothing the caller's read can hold (fail closed).</summary>
    private static object? ApplicationValue(Microsoft.Xrm.Sdk.Entity row, string column) =>
        !row.Attributes.TryGetValue(column, out var value) ? null : value switch
        {
            Microsoft.Xrm.Sdk.EntityReference { Id: var target } => target,
            Microsoft.Xrm.Sdk.OptionSetValue { Value: var option } => (long)option,
            _ => value,
        };

    /// <summary>The version of an application-read row (<see cref="Microsoft.Xrm.Sdk.Entity.RowVersion"/>, else its <c>versionnumber</c>), or <c>null</c>.</summary>
    internal static long? ApplicationVersionOf(Microsoft.Xrm.Sdk.Entity row) =>
        long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version
        : row.Attributes.TryGetValue(VersionColumn, out var value) && value is long number ? number
        : null;

    /// <summary>
    /// DEF-40 (c): Write on the right, asked AS THE CALLER before the comparison above and any rule, and Append too when the change points a lookup at
    /// another record (what Dataverse asks at the write). The caller's <c>systemuserid</c> when held. A right that is missing is 403
    /// <c>record_creation.denied</c>; a question that got no answer is 503, as in <see cref="CallerMayMakeChangeAsync"/>. AppendTo on the records named, and the write itself, stay Dataverse's to decide.
    /// </summary>
    private static async Task<(Guid Person, IResult? Refusal)> CallerWriteAsync(
        Guid id, IReadOnlyDictionary<string, object?> change, StoredRow stored, IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        var needed = AccessRights.Write;
        if (change.Any(c => c.Value is Guid && !Equals(c.Value, stored.Values.TryGetValue(c.Key, out var was) ? was : null)))
            needed |= AccessRights.Append;

        string? fault = null;
        var asked = new CallerQuestions(user);
        try
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(asked, ct).ConfigureAwait(false);
            if (me.Failure is null)
            {
                var rights = await CallerWriteAuthorization.RightsOnAsync(asked, me.SystemUserId, EntitySetByTable[IpFamilyInvariant.RightTable], id, ct)
                    .ConfigureAwait(false);
                if (rights.HasFlag(needed))
                    return (me.SystemUserId, null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        if (fault is not null || asked.OneWasNotAnswered)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the caller's rights were not answered; nothing was changed | Needed: {Needed} | Fault: {Fault} (traceId={TraceId})",
                id, needed, fault, traceId);
            return (Guid.Empty, CallerFailure(
                DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The caller's rights were not answered."), traceId));
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} | Needed: {Needed} (traceId={TraceId})", id, RecordCreationRefusal.DeniedCode, needed, traceId);
        return (Guid.Empty, Problem(StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode,
            "Your permission to make this change could not be confirmed, so nothing was changed.", traceId));
    }

    /// <summary>
    /// Task 051 (FR-12): whether <paramref name="change"/> alters the office or IP type the class and design rules read: one of the two
    /// is named with a value other than the stored one.
    /// </summary>
    private static bool ClassFacingChange(IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored) =>
        new[] { IpIdentity.OfficeColumn, IpIdentity.IpTypeColumn }
            .Any(c => change.TryGetValue(c, out var next) && !Equals(next, stored.TryGetValue(c, out var was) ? was : null));

    /// <summary>
    /// Task 051 (FR-12): the class rows and design items already on the right <paramref name="rightId"/>, read as the caller, checked
    /// against the right's office and IP type AS THEY WILL BE (<paramref name="row"/>): the shared core's
    /// <see cref="Spaarke.Dataverse.Ip.IpClassDesign.CheckRightChange"/>, so a stored row never ends up on the wrong kind of right, with a
    /// US filing basis at another office, or beside a second row at a one-class or one-design office. A right with no rows is not
    /// checked further. A list that did not answer, is malformed or is paged, and an office that cannot be read, fail closed
    /// (<see cref="IpErrorCodes.CheckFailed"/>). Rows the caller cannot see are not counted: the known limit of every caller-side IP
    /// list (class rows follow their right's access).
    /// </summary>
    internal static async Task<IResult?> CheckClassRowsAsync(
        Guid rightId, IpRuleRow row, IDataverseUserClient user, InvoiceFamilyCoreRecordGuard.RecordLookup read, string traceId, CancellationToken ct)
    {
        async Task<JsonElement[]?> ListAsync(string entitySet, string select)
        {
            var answer = await user.GetAsync($"{entitySet}?$select={select}&$filter=_{IpClassDesignRules.RightColumn}_value eq {rightId:D}", ct).ConfigureAwait(false);
            return answer is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body }
                   && body.TryGetProperty("value", out var rows) && rows.ValueKind == JsonValueKind.Array
                   && !body.TryGetProperty("@odata.nextLink", out _)
                ? [.. rows.EnumerateArray().Select(r => r.Clone())]
                : null;
        }

        var classes = await ListAsync(IpClassDesignRules.ClassEntitySet, $"sprk_iptrademarkclassid,{IpClassDesignRules.FilingBasisColumn}").ConfigureAwait(false);
        var designs = await ListAsync(IpClassDesignRules.DesignItemEntitySet, "sprk_ipdesignitemid").ConfigureAwait(false);
        if (classes is null || designs is null)
        {
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The classes and designs on this right could not all be read, so nothing was changed.", traceId);
        }

        if (classes.Length == 0 && designs.Length == 0)
            return null;

        Spaarke.Dataverse.Ip.IpOffice? office = null;
        if (row.Lookup(IpIdentity.OfficeColumn) is { } officeId)
        {
            var officeRead = await IpFilingTypeReader.ReadOfficeWithLimitsAsync(read.ToShared(), officeId, ct).ConfigureAwait(false);
            if (officeRead.State != IpRecordReadState.Read || officeRead.Value is null)
            {
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "The right's office could not be read, so nothing was changed.", traceId);
            }

            office = officeRead.Value;
        }

        var bases = classes
            .Select(c => c.TryGetProperty(IpClassDesignRules.FilingBasisColumn, out var basis) && basis.ValueKind == JsonValueKind.Number && basis.TryGetInt64(out var value)
                ? (long?)value
                : null)
            .ToList();
        var finding = Spaarke.Dataverse.Ip.IpClassDesign.CheckRightChange(row.Number(IpIdentity.IpTypeColumn), office, bases, designs.Length);
        return IpRuleFactAdapters.ToRefusal(finding) is { } refusal ? RefusalResult(refusal, traceId) : null;
    }
    /// <summary>B4: whether <paramref name="change"/> names a filing type other than the stored one.</summary>
    private static bool FilingTypeChanged(IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored) =>
        Changed(change, stored, IpIdentity.FilingTypeColumn);

    /// <summary>Whether <paramref name="change"/> names <paramref name="column"/> with a value other than the stored one.</summary>
    private static bool Changed(IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored, string column) =>
        change.TryGetValue(column, out var next) && !Equals(next, stored.TryGetValue(column, out var was) ? was : null);

    /// <summary>A parent or filing type change as the filing date rule needs it: the right before it, and the filing date it names.</summary>
    private sealed record PhaseChange(IpFilingDateOrigin OriginBefore, DateOnly? StoredFilingDate, DateOnly? EntryDate, bool NamesFilingDate, DateOnly? NamedDate);

    /// <summary>What the write does to the filing date: keeps it, or gives it another value (<c>null</c> clears it), and then whether the right
    /// took the earlier one from its parent.</summary>
    private sealed record FilingDateWrite(bool Changes, DateOnly? Date, bool CameFromParent = false)
    {
        internal static FilingDateWrite Kept { get; } = new(false, null);
    }

    /// <summary>Which of the facts a change request is about the write gives another value: the parent, the filing type and the filing date.</summary>
    private static List<IpFactsChangeKind> ChangedFacts(
        IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored, FilingDateWrite filingDate)
    {
        var facts = new List<IpFactsChangeKind>();
        if (Changed(change, stored, IpClassificationRules.ParentColumn))
            facts.Add(IpFactsChangeKind.Parent);
        if (FilingTypeChanged(change, stored))
            facts.Add(IpFactsChangeKind.FilingType);
        if (filingDate.Changes)
            facts.Add(IpFactsChangeKind.FilingDate);
        return facts;
    }

    /// <summary>
    /// The answer of a change whose change request row can't be made: nothing was changed. No owner team, or several, is 503
    /// <see cref="IpErrorCodes.ChangeNotAvailable"/>, which an administrator can settle; anything else is 500 <see cref="IpErrorCodes.CheckFailed"/>.
    /// Shared with the base-date change.
    /// </summary>
    internal static IResult ChangeNotRecorded(string logTag, Guid id, string code, ILogger logger, string traceId)
    {
        logger.LogError("{Tag} {Id}: the change request could not be recorded, so nothing was changed | Code: {Code} (traceId={TraceId})", logTag, id, code, traceId);
        return code is IpProcessingJobStore.NoOwnerTeam or IpProcessingJobStore.SeveralOwnerTeams
            ? Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.ChangeNotAvailable,
                "This change can't be saved right now, so nothing was changed. Try again later, or ask your administrator.", traceId)
            : Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
    }

    /// <summary>
    /// The right before a parent or filing type change. A right that takes its filing date from a stored parent the caller can't open refuses the
    /// change (<see cref="IpInternationalFilingDateRule.CantOpen"/>); a read that faults, or a stored date that is not one, is 500.
    /// </summary>
    private static async Task<(PhaseChange? Phase, IResult? Refusal)> PhaseBeforeAsync(
        Guid id, StoredRow stored, bool named, DateOnly? namedDate, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId,
        CancellationToken ct)
    {
        IpFilingDateOrigin? originBefore;
        IpPctParent? parent = IpPctParent.None;
        try
        {
            var read = IpInternationalFilingDateRule.CallerReads(user);
            originBefore = await IpInternationalFilingDateRule.OriginAsync(
                read, stored.Values.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
            if (originBefore is { } from and not IpFilingDateOrigin.Own)
            {
                parent = await IpInternationalFilingDateRule.ParentAsync(
                    read, IpInternationalFilingDateRule.ApplicationReads(entities), IpInternationalFilingDateRule.StoredTypeReads(entities), from, stored.Values.GetValueOrDefault(IpClassificationRules.ParentColumn) as Guid?, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, FilingDateUndecided(id, ex.GetType().Name, logger, traceId));
        }

        if (originBefore is { } origin && parent?.State == IpPctParentState.Unreadable)
        {
            var (code, detail) = IpInternationalFilingDateRule.CantOpen(origin);
            return (null, FilingDateRefused(id, code, detail, logger, traceId));
        }

        if (originBefore is not { } before || parent is null
            || !IpInternationalFilingDateRule.TryReadStoredDate(stored.Row, IpBaseDateMap.FilingDateColumn, out var filed)
            || !IpInternationalFilingDateRule.TryReadStoredDate(stored.Row, IpBaseDateMap.NationalPhaseEntryDateColumn, out var entered))
        {
            return (null, FilingDateUndecided(id, "not_read", logger, traceId));
        }

        return (new PhaseChange(before, filed, entered, named, namedDate), null);
    }

    /// <summary>
    /// Another filing date of a right whose filing type is the PCT application's or a European patent's before or after the change
    /// (<see cref="IpPctFilingDateCorrection"/>), the types read as the caller. The setting off: refused, except a <paramref name="firstDate"/>, which has neither
    /// a refusal nor a sentence. On: the two sentences for the answer when the right is one of these after the change; the rights below it follow with the
    /// follow-up. Any other right: neither.
    /// </summary>
    private static async Task<(IReadOnlyList<KeyChangeNotice> Notices, IResult? Refusal)> SourceFilingDateAsync(
        Guid id, IReadOnlyDictionary<string, object?> stored, IReadOnlyDictionary<string, object?> values, bool firstDate,
        IDataverseUserClient user, IConfiguration configuration, ILogger logger, string traceId, CancellationToken ct)
    {
        (bool Read, string? Code) before, after;
        try
        {
            var read = IpInternationalFilingDateRule.CallerReads(user);
            before = await IpPctFilingDateCorrection.SourceCodeAsync(
                read, stored.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
            after = await IpPctFilingDateCorrection.SourceCodeAsync(
                read, values.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return ([], FilingDateUndecided(id, ex.GetType().Name, logger, traceId));
        }

        if (!before.Read || !after.Read)
            return ([], FilingDateUndecided(id, "not_read", logger, traceId));
        if (before.Code is null && after.Code is null)
            return ([], null);
        if (!IpPctFilingDateCorrection.IsOn(configuration))
            return ([], firstDate ? null : IpPctFilingDateCorrection.NotAvailable("[IP-KEY-CHANGE]", id, logger, traceId));
        return (after.Code is not null ? IpPctFilingDateCorrection.Notices : [], null);
    }

    /// <summary>
    /// The filing date of the right as it will be (<paramref name="values"/>): the one decision (<see cref="IpInternationalFilingDate.Decide"/>) on
    /// the named date, or the stored one; and, with no recorded date, a filing type whose date comes from elsewhere than before
    /// (<see cref="IpFilingDateOrigin"/>) asks the change to name it.
    /// </summary>
    private static async Task<(FilingDateWrite Write, IResult? Refusal)> FilingDateAfterAsync(
        Guid id, IReadOnlyDictionary<string, object?> values, PhaseChange change, IDataverseUserClient user, IGenericEntityService entities, ILogger logger,
        string traceId, CancellationToken ct)
    {
        IpFilingDateOrigin? originAfter;
        IpPctParent? parent = IpPctParent.None;
        try
        {
            var read = IpInternationalFilingDateRule.CallerReads(user);
            originAfter = await IpInternationalFilingDateRule.OriginAsync(
                read, values.GetValueOrDefault(IpIdentity.FilingTypeColumn) as Guid?, ct).ConfigureAwait(false);
            if (originAfter is { } from and not IpFilingDateOrigin.Own)
            {
                parent = await IpInternationalFilingDateRule.ParentAsync(
                    read, IpInternationalFilingDateRule.ApplicationReads(entities), IpInternationalFilingDateRule.StoredTypeReads(entities), from, values.GetValueOrDefault(IpClassificationRules.ParentColumn) as Guid?, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (FilingDateWrite.Kept, FilingDateUndecided(id, ex.GetType().Name, logger, traceId));
        }

        if (originAfter is not { } after || parent is null)
            return (FilingDateWrite.Kept, FilingDateUndecided(id, "not_read", logger, traceId));

        var date = change.NamesFilingDate ? change.NamedDate : change.StoredFilingDate;
        var decision = IpInternationalFilingDate.Decide(after, parent, change.NamesFilingDate, date, change.EntryDate);
        if (decision.Kind == IpFilingDateDecisionKind.ParentUnreadable)
        {
            var (code, detail) = IpInternationalFilingDateRule.CantOpen(after);
            return (FilingDateWrite.Kept, FilingDateRefused(id, code, detail, logger, traceId));
        }

        if (change.OriginBefore != after && parent.RecordedDate(after) is null && change.StoredFilingDate is not null && !change.NamesFilingDate)
        {
            return (FilingDateWrite.Kept, FilingDateRefused(id, IpErrorCodes.FilingDateRequiredWithType,
                IpInternationalFilingDateRule.RequiredWithTypeDetail, logger, traceId));
        }

        if (decision.Kind == IpFilingDateDecisionKind.Refuse)
        {
            return (FilingDateWrite.Kept, FilingDateRefused(id, decision.Code!,
                $"{IpInternationalFilingDate.Detail(decision.Code!)} Nothing was changed.", logger, traceId));
        }

        var next = decision.Kind == IpFilingDateDecisionKind.Set ? decision.Date : date;
        return (next == change.StoredFilingDate ? FilingDateWrite.Kept : new FilingDateWrite(true, next, change.OriginBefore != IpFilingDateOrigin.Own), null);
    }

    /// <summary>What a change means for the right's creating Action, once it is saved: whether one is raised, what the answer says, the code an Action
    /// left behind is counted under (with the new filing type's creating code), and the ids of the right's own Actions on another date.</summary>
    internal sealed record ActionAfterChange(
        bool Raises, IReadOnlyList<KeyChangeNotice> Notices, string? LeftCode, string? CreatingCode, IReadOnlyList<Guid> OnOtherDate)
    {
        internal static ActionAfterChange Nothing { get; } = new(false, [], null, null, []);

        /// <summary>The update that gives the right's creating Action the right's new filing date, for the right's own transaction; <c>null</c>: none moves.</summary>
        internal UpdateRequest? Move { get; init; }
    }

    /// <summary>
    /// The right's creating Action against the change, before anything is written: the rows at its four ids, read as the application
    /// (<see cref="IpCreatingActionWriter.ReadActionsOfAsync"/>), and the creating codes of the filing type before and after, read as the caller. The
    /// refusals are 400 <see cref="IpErrorCodes.FilingDateHasAction"/>, 409 <see cref="IpErrorCodes.FilingTypeHasAction"/> and, for a read that
    /// faults, 500. A right that is not active and has no Action asks for no code. The one Action that takes the new filing date with the right is
    /// <see cref="ActionToTakeAlongAsync"/>'s.
    /// </summary>
    private static async Task<(ActionAfterChange Action, IResult? Refusal)> CreatingActionAsync(
        Guid id, StoredRow storedRight, IReadOnlyDictionary<string, object?> values, PhaseChange? phase, FilingDateWrite filingDate, CreatingActionStep step,
        IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        var stored = storedRight.Values;
        IReadOnlyList<Entity> held;
        IReadOnlyList<Entity> ours = [];
        try
        {
            held = await IpCreatingActionWriter.ReadActionsOfAsync(entities, id, ct).ConfigureAwait(false);
            if (held.Count > 0)
            {
                var me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
                if (me == Guid.Empty)
                    return (ActionAfterChange.Nothing, ActionUndecided(id, "no_identity", logger, traceId));
                ours = [.. held.Where(h => IpCreatingActionWriter.IsAppWrittenActionOf(h, id, me))];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (ActionAfterChange.Nothing, ActionUndecided(id, ex.GetType().Name, logger, traceId));
        }

        var active = !IpStageChange.StoredIsNotActive(stored);
        var typeChanged = FilingTypeChanged(values, stored);
        if (held.Count == 0 && !(typeChanged && active))
            return (ActionAfterChange.Nothing, null);

        // A right with no filing type before has no code before.
        var (_, after, afterFailure) = await IpStageChange.CallerCreatingActionCodeAsync(id, values, user, logger, "[IP-KEY-CHANGE]", traceId, ct)
            .ConfigureAwait(false);
        if (afterFailure is not null)
            return (ActionAfterChange.Nothing, afterFailure);
        after = after?.Trim();

        // The Action that runs from the filing date follows it only where a validation moves to another European patent. One the change leaves behind keeps its
        // own date; a row whose own code says nothing is taken for one that runs from the filing date.
        if (filingDate.Changes && held.Any(h => IpCreatingActionWriter.CodeOf(h) is var own
                && IpCreatingActionRaiser.BaseDateColumnOf(own) is var column
                && column != IpBaseDateMap.NationalPhaseEntryDateColumn
                && (column is null || string.Equals(own, after, StringComparison.Ordinal))))
        {
            var (move, undecided) = await ActionToTakeAlongAsync(id, stored, values, phase!, filingDate, held.Count, user, entities, logger, ct).ConfigureAwait(false);
            if (move is not null)
                return (ActionAfterChange.Nothing with { Move = move }, null);
            if (undecided)
                return (ActionAfterChange.Nothing, ActionUndecided(id, IpPctFilingDateCorrection.ActionNotReadCode, logger, traceId));
            return (ActionAfterChange.Nothing,
                FilingDateRefused(id, IpErrorCodes.FilingDateHasAction,
                    filingDate.CameFromParent ? IpInternationalFilingDateRule.HasActionFromParentDetail : IpInternationalFilingDateRule.HasActionDetail, logger, traceId));
        }

        if (!typeChanged)
            return (ActionAfterChange.Nothing, null);
        var (_, before, beforeFailure) = await IpStageChange.CallerCreatingActionCodeAsync(id, stored, user, logger, "[IP-KEY-CHANGE]", traceId, ct)
            .ConfigureAwait(false);
        if (beforeFailure is not null)
            return (ActionAfterChange.Nothing, beforeFailure);

        // The mark is asked only where the Action would be raised: an active right and a code that writes one.
        var deletedEarlier = false;
        if (active && IpCreatingActionRaiser.BaseDateColumnOf(after) is not null && !string.Equals(before?.Trim(), after, StringComparison.Ordinal))
        {
            try
            {
                deletedEarlier = await IpCreatingActionWriter.DeletedEarlierAsync(step.DeletedMark, entities, id, after!, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (ActionAfterChange.Nothing, ActionUndecided(id, ex.GetType().Name, logger, traceId));
            }
        }

        // The right's date after the change, in the column its code names. An own Action on another day, or with none on either side, is said.
        IReadOnlyList<Guid> onOtherDate = [];
        if (IpCreatingActionRaiser.BaseDateColumnOf(after) is { } dateColumn)
        {
            var date = filingDate.Changes && dateColumn == IpBaseDateMap.FilingDateColumn ? filingDate.Date
                : IpInternationalFilingDateRule.TryReadStoredDate(storedRight.Row, dateColumn, out var read) ? read : null;
            onOtherDate = [.. ours.Where(h => string.Equals(IpCreatingActionWriter.CodeOf(h), after, StringComparison.Ordinal)
                && (date is null || IpCreatingActionWriter.BaseDateOf(h) != date)).Select(h => h.Id)];
        }

        if (DecideAction(before, after, [.. ours.Select(IpCreatingActionWriter.CodeOf)], onOtherDate, active, deletedEarlier, step.RefusesBesideAction) is { } decided)
            return (decided, null);

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, IpErrorCodes.FilingTypeHasAction, traceId);
        return (ActionAfterChange.Nothing,
            Problem(StatusCodes.Status409Conflict, IpErrorCodes.FilingTypeHasAction, FilingTypeHasActionDetail, traceId));
    }

    /// <summary>
    /// The update of the right's creating Action, for the right's own transaction, where the change does one thing: it gives a right that takes its filing date
    /// from its European patent another parent, and with it another filing date. The filing type and every other key field stay. It needs exactly one row at the
    /// ids of the right's creating Actions (<paramref name="heldCount"/>), and that one to be an Action that may be moved from the date the right holds
    /// (<see cref="IpPctFilingDateCorrection.ActionToMoveAsync"/>, the one decision). Neither: the change is refused. <c>Undecided</c>: a read got no answer.
    /// </summary>
    private static async Task<(UpdateRequest? Move, bool Undecided)> ActionToTakeAlongAsync(
        Guid id, IReadOnlyDictionary<string, object?> stored, IReadOnlyDictionary<string, object?> values, PhaseChange phase, FilingDateWrite filingDate, int heldCount,
        IDataverseUserClient user, IGenericEntityService entities, ILogger logger, CancellationToken ct)
    {
        if (phase.OriginBefore != IpFilingDateOrigin.EuropeanPatent || filingDate.Date is not { } date || heldCount != 1
            || values.GetValueOrDefault(IpClassificationRules.ParentColumn) is not Guid
            || values.GetValueOrDefault(IpIdentity.FilingTypeColumn) is not Guid filingType
            || !KeyColumns(IpFamilyInvariant.RightTable).Where(c => Changed(values, stored, c)).SequenceEqual([IpClassificationRules.ParentColumn]))
        {
            return (null, false);
        }

        var (move, code) = await IpPctFilingDateCorrection.ActionToMoveAsync(IpInternationalFilingDateRule.CallerReads(user), entities, id, filingType,
            IpBaseDateMap.FilingDateColumn, phase.StoredFilingDate, date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), ct).ConfigureAwait(false);
        if (code is not null)
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the creating action can't take the new filing date | Code: {Code}", id, code);
        return (move, code == IpPctFilingDateCorrection.ActionNotReadCode);
    }

    /// <summary>
    /// A filing type change and the right's creating Action. <paramref name="before"/> and <paramref name="after"/> are the types' creating codes,
    /// <paramref name="held"/> the own codes of the application's Actions of the right, <paramref name="onOtherDate"/> those of the code after that run
    /// from another date than the right has. <c>null</c>: refused, an Action of the earlier type is there
    /// (<paramref name="refusesBesideAction"/>). Pure.
    /// </summary>
    internal static ActionAfterChange? DecideAction(
        string? before, string? after, IReadOnlyList<string?> held, IReadOnlyList<Guid> onOtherDate, bool active, bool deletedEarlier, bool refusesBesideAction)
    {
        before = before?.Trim();
        after = after?.Trim();
        IReadOnlyList<KeyChangeNotice> otherDate = onOtherDate.Count > 0 ? [KeyChangeNotice.ActionOtherDate] : [];
        if (string.Equals(before, after, StringComparison.Ordinal))
            return new ActionAfterChange(false, otherDate, null, after, onOtherDate);

        var hasOwn = held.Contains(after, StringComparer.Ordinal);
        var left = held.Any(code => !string.Equals(code, after, StringComparison.Ordinal));
        if (left && refusesBesideAction)
            return null;

        var notices = new List<KeyChangeNotice>();
        string? leftCode = null;
        if (left)
        {
            var noneNeeded = hasOwn || string.Equals(after, IpBaseDateMap.NoActionSentinel, StringComparison.Ordinal);
            notices.Add(noneNeeded ? KeyChangeNotice.ActionLeftNoneNeeded : KeyChangeNotice.ActionLeft);
            leftCode = noneNeeded ? LeftNoneNeededCode : LeftActionMissingCode;
        }

        if (deletedEarlier && !hasOwn)
            notices.Add(KeyChangeNotice.ActionDeletedEarlier);
        notices.AddRange(otherDate);
        var raises = active && held.Count == 0 && !deletedEarlier && IpCreatingActionRaiser.BaseDateColumnOf(after) is not null;
        return new ActionAfterChange(raises, notices, leftCode, after, onOtherDate);
    }

    private static IResult ActionUndecided(Guid id, string why, ILogger logger, string traceId)
    {
        logger.LogWarning("[IP-KEY-CHANGE] {Id}: the creating action could not be read ({Why}); nothing was changed (traceId={TraceId})", id, why, traceId);
        return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);
    }

    private static IResult FilingDateRefused(Guid id, string code, string detail, ILogger logger, string traceId)
    {
        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, code, traceId);
        return Problem(StatusCodes.Status400BadRequest, code, detail, traceId);
    }

    private static IResult FilingDateUndecided(Guid id, string why, ILogger logger, string traceId)
    {
        logger.LogWarning("[IP-KEY-CHANGE] {Id}: the filing date could not be checked ({Why}); nothing was changed (traceId={TraceId})", id, why, traceId);
        return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);
    }

    /// <summary>
    /// B4 (owner rule 2026-12-17: an active right has its filing type's base date): the base-date rule against the NEW filing type in
    /// <paramref name="values"/> (its code read as the caller, <see cref="IpStageChange.CallerBaseDateVerdictAsync"/>), over the right's dates as they
    /// will be: the stored ones, and the filing date as <paramref name="filingDate"/> leaves it. With the filing type unchanged, only a clear of the
    /// filing date it needs is refused.
    /// A missing matching date is 400 <see cref="IpErrorCodes.BaseDateRequired"/>; a null, empty or unknown code (or a failed read) 500
    /// <see cref="IpErrorCodes.CheckFailed"/>; <c>NONE</c> needs no date. <c>null</c> = allowed. Nothing has been written when this answers.
    /// </summary>
    private static async Task<IResult?> BaseDateRefusalAsync(
        Guid id, IReadOnlyDictionary<string, object?> values, JsonElement storedRow, FilingDateWrite filingDate, bool filingTypeChanged,
        IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        bool WillHaveDate(string column) =>
            filingDate.Changes && column == IpBaseDateMap.FilingDateColumn ? filingDate.Date is not null : HasDate(storedRow, column);

        var (verdict, failure) = await IpStageChange.CallerBaseDateVerdictAsync(id, values, WillHaveDate,
            filingTypeChanged ? IpBaseDateRule.Occasion.ChangingFilingType : IpBaseDateRule.Occasion.ClearingBaseDate,
            user, logger, "[IP-KEY-CHANGE]", traceId, ct).ConfigureAwait(false);
        if (failure is not null)
            return failure;
        if (verdict!.Kind == IpBaseDateRule.VerdictKind.Allowed
            || (!filingTypeChanged && verdict.DateColumn != IpBaseDateMap.FilingDateColumn))
        {
            return null;
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, IpErrorCodes.BaseDateRequired, traceId);
        return Problem(StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired,
            filingTypeChanged
                ? IpBaseDateRule.BaseDateRequiredDetail(verdict.DateColumn!, IpBaseDateRule.Occasion.ChangingFilingType)
                : IpBaseDateRule.BaseDateClearRefusedDetail(verdict.DateColumn!), traceId);
    }

    /// <summary>Whether <paramref name="column"/> is on the stored row with a value (not absent, null or blank text).</summary>
    private static bool HasDate(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value)
        && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
        && !(value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

    /// <summary>
    /// Whether <paramref name="change"/> alters the filing type or office a CHILD's parent rule reads: one of the two is named with a
    /// value other than the stored one.
    /// </summary>
    private static bool ParentFacingChange(IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored) =>
        new[] { IpIdentity.FilingTypeColumn, IpIdentity.OfficeColumn }
            .Any(c => change.TryGetValue(c, out var next) && !Equals(next, stored.TryGetValue(c, out var was) ? was : null));

    /// <summary>
    /// Task 023 (DEF-8): the PARENT rule on each right that names <paramref name="parent"/> as its parent, with the parent as it will
    /// be (<paramref name="parent"/>'s filing type and office; the check's reader is told them instead of reading the stored ones).
    /// The first child that fails refuses the change with its code. The children, their filing types and their offices are the application's list
    /// (<see cref="IpRightsBelow.ListAsync"/>); the caller's own read says which of them they can open. One they can't open refuses the change with one text, which
    /// says neither which nor how many. A list that is not complete, or a read that did not answer, fails closed (<see cref="IpErrorCodes.CheckFailed"/>).
    /// </summary>
    private static async Task<IResult?> CheckChildrenAsync(
        Guid parentId, IpRuleRow parent, IDataverseUserClient user, IGenericEntityService entities,
        InvoiceFamilyCoreRecordGuard.RecordLookup read, ILogger logger, string traceId, CancellationToken ct)
    {
        IReadOnlyList<IpRightBelow> children;
        IReadOnlySet<Guid> opened;
        try
        {
            children = await IpRightsBelow.ListAsync(entities, parentId, ct).ConfigureAwait(false);
            opened = await IpRightsBelow.OpenedAsync(user, [.. children.Select(c => c.Id)], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("[IP-KEY-CHANGE] {Id}: the rights below could not all be read ({ExceptionType}); nothing was changed (traceId={TraceId})",
                parentId, ex.GetType().Name, traceId);
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The rights filed under this one could not all be read, so nothing was changed.", traceId);
        }

        if (children.Any(c => !opened.Contains(c.Id)))
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: a child right the caller cannot read names it as parent; nothing was changed (traceId={TraceId})",
                parentId, traceId);
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "Some rights filed under this one could not be checked, so nothing was changed.", traceId);
        }

        // The parent as the children's check reads it: its filing type and office as they will be, never the stored ones.
        InvoiceFamilyCoreRecordGuard.RecordLookup readParentAsWillBe = async (table, recordId, columns, token) =>
        {
            if (!string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase) || recordId != parentId)
                return await read(table, recordId, columns, token).ConfigureAwait(false);

            var entity = new Microsoft.Xrm.Sdk.Entity(IpFamilyInvariant.RightTable, recordId);
            entity[IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn)] = parent.Lookup(IpIdentity.FilingTypeColumn);
            entity[IpFilingTypeReader.LookupSelect(IpIdentity.OfficeColumn)] = parent.Lookup(IpIdentity.OfficeColumn);
            return entity;
        };

        // Whether a parent without a filing type has one stored is asked of the row as it will be, too.
        IpFilingTypeReader.StoredFilingType typeAsWillBe = (rightId, token) => rightId == parentId
            ? Task.FromResult<bool?>(parent.Lookup(IpIdentity.FilingTypeColumn) is not null)
            : IpInternationalFilingDateRule.StoredTypeReads(entities)(rightId, token);
        foreach (var child in children)
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                [IpIdentity.FilingTypeColumn] = child.FilingTypeId,
                [IpIdentity.OfficeColumn] = child.OfficeId,
                [IpClassificationRules.ParentColumn] = parentId,
            };
            PreWriteResult result;
            try
            {
                result = await IpClassificationRules.CheckParentAsync(
                    new IpRuleRow(IpFamilyInvariant.RightTable, values) { StoredParentType = typeAsWillBe }, readParentAsWillBe, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "[IP-KEY-CHANGE] a child check of {Id} faulted; nothing was changed (traceId={TraceId})", parentId, traceId);
                return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "A check could not be completed, so nothing was changed.", traceId);
            }

            if (result.Refusal is { } refusal)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: a child right would no longer satisfy its parent rule, {Code} (traceId={TraceId})",
                    parentId, refusal.Code ?? "not_found", traceId);
                return RefusalResult(refusal, traceId);
            }
        }

        return null;
    }

    /// <summary>
    /// Task 030: what a move to another family or under another parent needs beyond the caller's client — the ONE reparent (the right's owner follows what it is
    /// filed under), the restamper (the rows filed under the right follow its family stamp; a family move only) and the step after a re-file — and the caller's
    /// object id for the reparent.
    /// </summary>
    internal sealed record FamilyMove(
        IRecordOwnershipResolver Ownership, CoreAncestorRestamper Restamper, Access.SecureChildReconciler Children, Guid? CallerObjectId);

    /// <summary>What a family move learned on the way: whether the caller's write was attempted (so the rows under the right are
    /// re-stamped whatever followed), whether Dataverse confirmed it, the reparent's answer and the caller the F3 check acted for (the
    /// after-re-file step).</summary>
    private sealed class MoveState
    {
        public bool WriteAttempted { get; set; }
        public bool Written { get; set; }
        public RecordOwnerResolution? Resolution { get; set; }
        public Access.SecureRemovalCaller? SecureExitCaller { get; set; }
    }

    /// <summary>The person a reparent asks about when the right leaves a secure record: their own rights, asked as them.</summary>
    private static Access.SecureRemovalCaller SecureExitCallerOf(IDataverseUserClient user, Guid person) => new(
        _ => Task.FromResult<Guid?>(person),
        (record, token) => CallerWriteAuthorization.RightsOnAsync(
            user, person, Access.SecureDesignationRemoval.EntitySetFor(record.EntityLogicalName), record.RecordId, token),
        (entitySet, recordId, token) => CallerWriteAuthorization.RightsOnAsync(user, person, entitySet, recordId, token));

    /// <summary>The Web API value name of the row's owning team.</summary>
    private const string OwningTeamValue = "_owningteam_value";

    private static Guid? OwningTeamOf(JsonElement row) =>
        row.TryGetProperty(OwningTeamValue, out var value) && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var team) ? team : null;

    /// <summary>Re-stamps every row filed under the moved right with its family (ADR-034 one hop). Never throws: an unfinished
    /// re-stamp is logged, and the reconciliation job repairs it, unless the table is held back there.</summary>
    private static async Task RestampRowsUnderAsync(
        string entity, Guid id, CoreAncestorRestamper restamper, ILogger logger, string traceId)
    {
        try
        {
            var restamp = await restamper.AfterWriteAsync(entity, id,
                    [IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.StampColumn], CancellationToken.None)
                .ConfigureAwait(false);
            if (!restamp.Complete)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Table} {Id}: the re-stamp of its rows did not finish (failures={Failures}); " +
                    "the reconciliation job repairs it, unless the table is held back there (traceId={TraceId})", entity, id, restamp.Failures.Count, traceId);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("[IP-KEY-CHANGE] {Table} {Id}: the re-stamp of its rows faulted ({ExceptionType}); the reconciliation job " +
                "repairs it, unless the table is held back there (traceId={TraceId})", entity, id, ex.GetType().Name, traceId);
        }
    }

    /// <summary>The family a right's change moves it to, or <c>null</c> when the change names no family or the one it holds.</summary>
    private static Guid? MovedToFamily(
        string entity, IReadOnlyDictionary<string, object?> change, JsonElement storedRow, IReadOnlyList<KeyField> fields)
    {
        if (!string.Equals(entity, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || !change.TryGetValue(IpFamilyInvariant.FamilyColumn, out var value) || value is not Guid target)
        {
            return null;
        }

        return StoredValue(storedRow, fields.First(f => f.Column == IpFamilyInvariant.FamilyColumn)) is Guid current && current == target
            ? null
            : target;
    }

    /// <summary>
    /// Task 030: the family move through the ONE reparent (<see cref="IRecordOwnershipResolver.ReparentAsync"/>, as the
    /// child re-file does): it decides the owner the new family gives, runs the caller's version-conditional write inside, then
    /// assigns and reads back the owner. A move out of a secure family asks the caller's F3 limit first. Returns the refusal
    /// (nothing written, or the write put back), the caller's own write failure (no owner assigned), or neither when moved.
    /// </summary>
    private static async Task<(IResult? Refused, DataverseUserResponse? Failure)> MoveFamilyAsync(
        Guid id, string path, string patchJson, long version, Guid newFamily, IDataverseUserClient user,
        FamilyMove move, MoveState state, ILogger logger, string traceId, CancellationToken ct)
    {
        var me = await CallerWriteAuthorization.WhoAmIAsync(user, ct).ConfigureAwait(false);
        if (me.Failure is { } whoAmIFailure)
            return (null, whoAmIFailure);

        // Adversarial review pass 2 (F1): AppendTo on the new family, AS THE CALLER, before the owner decision reads it app-only
        // (as the one re-file core does): a family the caller cannot see answers the uniform not-found, never the resolver's
        // reason, so no refusal tells a hidden family from a missing one. A fault here is the caller's check failing (500).
        OwnedChildWrite.Outcome appendTo;
        try
        {
            appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(user, me.SystemUserId,
                [new DataverseWriteItemMapper.MappedLookup(IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.FamilyTable,
                    IpFamilyInvariant.FamilyEntitySet, newFamily)], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "Nothing was changed: the permission check on the family could not be completed.", traceId), null);
        }

        if (appendTo.Denied is not null)
        {
            return (Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
                "A record this change names was not found, or you do not have permission to use it. Nothing was changed.", traceId), null);
        }

        var family = new Microsoft.Xrm.Sdk.EntityReference(IpFamilyInvariant.FamilyTable, newFamily);
        var secureExitCaller = SecureExitCallerOf(user, me.SystemUserId);
        state.SecureExitCaller = secureExitCaller;

        // The last point where a caller who has gone stops the move. From here it does not carry the request's token: once the family is written, the
        // owner is settled and the steps after the move run, whether the caller is still there or not.
        ct.ThrowIfCancellationRequested();
        try
        {
            var resolution = await move.Ownership.ReparentAsync(
                new RecordReparent
                {
                    // Only a right moves family (MovedToFamily); the literal keeps this call off sprk_document's single core
                    // (DocumentReparentSingleCoreGuardTests).
                    EntityLogicalName = "sprk_ipright",
                    RecordId = id,
                    ParentChanges = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase)
                    {
                        [IpFamilyInvariant.FamilyColumn] = family,
                        [IpFamilyInvariant.StampColumn] = family,
                    },
                    CallerObjectId = move.CallerObjectId,
                    CallerSystemUserId = me.SystemUserId,
                    SecureExitCaller = secureExitCaller,
                },
                async token =>
                {
                    state.WriteAttempted = true;
                    DataverseUserResponse written;
                    try
                    {
                        written = await user.PatchAsync(path, patchJson, version, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        written = NoAnswer(ex, id, logger, traceId);
                    }

                    if (!written.IsSuccess)
                    {
                        // Pass 2 (K4): a definite refusal (4xx: 403, 412, ...) wrote nothing, so nothing under the right needs
                        // a restamp; a 5xx, a timeout or no answer may have landed, so the restamp still runs.
                        if (WriteRefused(written.StatusCode))
                            state.WriteAttempted = false;
                        throw new OwnedChildWrite.CallerWriteFailedException(written);
                    }

                    state.Written = true;
                },
                CancellationToken.None).ConfigureAwait(false);
            state.Resolution = resolution;

            return resolution is { IsForbidden: true } or { IsRefused: true }
                ? (Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefused(resolution, "IP right", traceId), null)
                : (null, null);
        }
        catch (OwnedChildWrite.CallerWriteFailedException failed)
        {
            return (null, failed.Response);
        }
        catch (RecordOwnerUnsettledException)
        {
            return (Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerUnsettled("IP right", traceId), null);
        }
    }

    /// <summary>A pre-write refusal of a check, in this operation's contract (the create path's statuses).</summary>
    internal static IResult RefusalResult(PreWriteRefusal refusal, string traceId) => refusal switch
    {
        { ParentUnavailable: true } => Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
            "A record this change names was not found, or you do not have permission to use it. Nothing was changed.", traceId),
        { ClientFailure: { } failure } => CallerFailure(failure, traceId),
        { IsUndecided: true } => Problem(StatusCodes.Status500InternalServerError, refusal.Code!, $"Nothing was changed: {refusal.Detail}.", traceId),
        _ => Problem(StatusCodes.Status400BadRequest, refusal.Code!, $"Nothing was changed: {refusal.Detail}.", traceId),
    };

    /// <summary>The <c>$select</c> name of a key field: a lookup by its Web API value name.</summary>
    private static string SelectName(KeyField field) => field.Kind == FieldKind.Lookup ? $"_{field.Column}_value" : field.Column;

    private static object? StoredValue(JsonElement row, KeyField field)
    {
        if (!row.TryGetProperty(SelectName(field), out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return field.Kind switch
        {
            FieldKind.Lookup => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : null,
            FieldKind.Choice => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var option) ? option : null,
            _ => value.ValueKind == JsonValueKind.String ? value.GetString() : null,
        };
    }

    internal static long? VersionOf(JsonElement row)
    {
        if (!row.TryGetProperty("versionnumber", out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }

    internal static IResult NotFound(string traceId) =>
        Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound, "The record was not found.", traceId);

    /// <summary>The caller's own Dataverse failure: its status kept (401/403 as 403, a 5xx or no status as 503), never its text.</summary>
    internal static IResult CallerFailure(DataverseUserResponse failure, string traceId)
    {
        var status = failure.StatusCode switch
        {
            StatusCodes.Status400BadRequest => StatusCodes.Status400BadRequest,
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => StatusCodes.Status403Forbidden,
            StatusCodes.Status404NotFound => StatusCodes.Status404NotFound,
            StatusCodes.Status429TooManyRequests => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status503ServiceUnavailable,
        };
        return Problem(status, failure.ErrorCode ?? RecordCreationRefusal.UpstreamCode, status switch
        {
            StatusCodes.Status400BadRequest => "Dataverse refused the change as written, so nothing was changed.",
            StatusCodes.Status403Forbidden => "You do not have permission to make this change, so nothing was changed.",
            StatusCodes.Status404NotFound => "A record this change names was not found, so nothing was changed.",
            StatusCodes.Status429TooManyRequests => "Dataverse is busy, so nothing was changed. Try again in a moment.",
            _ => "Dataverse could not be reached, so nothing was changed. Try again in a few minutes.",
        }, traceId);
    }

    /// <summary>A write that was sent and whose outcome is not known: <see cref="CallerFailure"/>'s status, the code every such IP answer carries, and the
    /// base-date change's words.</summary>
    private static IResult NotConfirmed(string traceId) =>
        Problem(StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed,
            "The change could not be confirmed. Reload the record to see whether it was saved before trying again.", traceId);

    internal static IResult Problem(int status, string code, string detail, string traceId) =>
        Results.Problem(statusCode: status, title: status switch
        {
            StatusCodes.Status400BadRequest => "Invalid request",
            StatusCodes.Status403Forbidden => "Not permitted",
            StatusCodes.Status404NotFound => "Not found",
            StatusCodes.Status409Conflict => "Conflict",
            _ => "Record not saved",
        }, detail: detail, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["reasonCode"] = code,
            ["correlationId"] = traceId,
        });
}
