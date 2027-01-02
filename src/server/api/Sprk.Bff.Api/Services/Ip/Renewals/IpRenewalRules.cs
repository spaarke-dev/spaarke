using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063b; FR-21; owner decision 2026-12-17, question A; uac-r2 ruling 2026-12-17 (3)): the user paths of
/// <c>sprk_iprenewal</c>. A renewal row comes only from the BFF's app-only writers (W3, <see cref="IpRenewalPeriodWriter"/>, and onboarding's
/// import writer, task 070), so a user never creates or deletes one through a generic path; a user's generic update may change only the
/// columns of four groups, and every other column is refused with <see cref="IpRefusalCodes.RenewalColumnNotUserEditable"/>.
/// </summary>
/// <remarks>
/// <para><b>The closed allow-list</b> (<see cref="UserEditableColumns"/>): the payer (<see cref="PayerColumns"/>), the money
/// (<see cref="MoneyColumns"/>: the three amounts, their basis, the currency and the payer's quote and order links, the data-model doc's
/// Money section without the invoice), the agent confirmation (<see cref="AgentConfirmationColumns"/>) and the basis facts
/// (<see cref="BasisFactColumns"/>: inputs to the engine's next run, which W3 never writes back). It is an allow-list, not a deny-list: a
/// column it does not name is refused, a new column of the table included, whatever <see cref="NotUserEditableColumns"/> says about it. That
/// classification documents why each other column is refused, and the guard <c>IpRenewalUserEditableColumnsGuardTests</c> fails the build on a
/// column of the table that is in neither, and on an allow-list that is not exactly the four groups.</para>
/// <para><b>Where it is asked.</b> In <see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>, FIRST, which every BFF generic update
/// path asks before it reads or writes (ArchTest <c>CoreRecordPairUpdateCheckGuardTests</c>): the chat update tool, the Update Record node and
/// the action seam, a playbook's output mapping, the field-mapping push and the child-record update core. So every refused renewal column,
/// <c>sprk_rightid</c> (fixed after create) included, is refused on those paths. It usually answers with this code; on the Update Record node,
/// RefuseAppOnlyWrite and RefuseWriterOnlyColumns answer first for the registry's writer-only columns. Shape only: it reads nothing, so it answers the
/// same for an unknown renewal and one the caller may not read.</para>
/// <para><b>The invoice citation (<c>sprk_invoiceid</c>) is refused here too, set or cleared.</b> uac-r2's invoice condition (Read and
/// AppendTo on the invoice as the caller; a secure, Restricted or walled invoice refused generically; clearing needs only Write) needs a
/// caller-checked path, and no BFF path updates a renewal as a checked caller today (task-063-notes.md, "063b and 063c", open item). Refusing
/// the column on every generic path fails closed until that path is decided.</para>
/// <para><b>Native Write (known limit, #4395).</b> Users hold native Write on the table (option (b)); an edit in Dataverse outside the BFF
/// is not checked here. Field security on the engine-only and W5-only columns closes it (#4395).</para>
/// <para>ADR-010: a static class; no DI registration. Pure: no I/O, no logging.</para>
/// </remarks>
internal static class IpRenewalRules
{
    /// <summary>The renewal table.</summary>
    internal const string Table = "sprk_iprenewal";

    /// <summary>The right a renewal belongs to: set by W3 at create, fixed after it.</summary>
    internal const string RightColumn = "sprk_rightid";

    /// <summary>The payer's invoice: a citation, refused on the generic update until a caller-checked path exists (see the remarks).</summary>
    internal const string InvoiceColumn = "sprk_invoiceid";

    /// <summary>The payer group.</summary>
    internal static readonly IReadOnlyList<string> PayerColumns = ["sprk_payerkind", "sprk_payerreference"];

    /// <summary>The money group: the amounts, their basis, the currency, and the payer's quote and order links.</summary>
    internal static readonly IReadOnlyList<string> MoneyColumns =
        ["sprk_officialfee", "sprk_servicefee", "sprk_surcharge", "sprk_amountbasis", "transactioncurrencyid", "sprk_quoteurl", "sprk_orderurl"];

    /// <summary>The agent confirmation group (R-07).</summary>
    internal static readonly IReadOnlyList<string> AgentConfirmationColumns = ["sprk_agentconfirmation", "sprk_agentconfirmedby", "sprk_agentconfirmedon"];

    /// <summary>The basis facts: inputs to the engine's next run, never written by W3.</summary>
    internal static readonly IReadOnlyList<string> BasisFactColumns = ["sprk_entitysizeapplied", "sprk_claimscount", "sprk_classordesigncount"];

    /// <summary>The ONLY columns a user's generic update may name (the four groups).</summary>
    internal static readonly IReadOnlySet<string> UserEditableColumns = new HashSet<string>(
        [.. PayerColumns, .. MoneyColumns, .. AgentConfirmationColumns, .. BasisFactColumns], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The table's own columns outside the allow-list, each with why it is refused. Documentation and the guard's input only: the refusal
    /// reads <see cref="UserEditableColumns"/> alone, so a column missing here is still refused. The server stamps, onboarding's landing
    /// columns (<c>IpLanding.Columns</c>) and the platform columns are classified by the guard itself
    /// (<c>IpRenewalUserEditableColumnsGuardTests</c>), so that this type names none of them (the landing and creator-person guards).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> NotUserEditableColumns = BuildNotUserEditable();

    private static Dictionary<string, string> BuildNotUserEditable()
    {
        const string engine = "engine-only (W3 writes it from the engine's intent)";
        const string engineRule = "engine-owned (R-07: the engine owns pinning and grant-fee anchoring)";
        const string w5 = "decision, outcome or pipeline: changed only through the renewal's tasks and W5 (task 064)";
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [RightColumn] = "the right: set by W3 at create and fixed after it",
            [IpFamilyInvariant.StampColumn] = "the family stamp: server-owned, fixed after create",
            ["sprk_designitemid"] = engine,
            ["sprk_name"] = "the period's title: written by W3 (at create; on an update it follows the period number and periods covered)",
            ["sprk_periodnumber"] = engine,
            ["sprk_periodscovered"] = engine,
            ["sprk_basisdate"] = engine,
            ["sprk_basiskind"] = engine,
            ["sprk_duedate"] = engine,
            ["sprk_graceperiodend"] = engine,
            ["sprk_instructiondeadline"] = engine,
            ["sprk_originalduedate"] = engine,
            ["sprk_engineruleref"] = engine,
            ["sprk_engineruleversion"] = engine,
            ["sprk_officetimezone"] = engine + ": the office's IANA time zone, from the engine's trusted release data (task 064h); W5 reads it for the office-local lapse date",
            ["sprk_classesrenewed"] = "classes renewed: not a user-editable group (owner decision 2026-12-17)",
            ["sprk_manuallypinned"] = engineRule,
            ["sprk_duewithgrantfee"] = engineRule,
            ["sprk_decision"] = w5,
            ["sprk_decisionactor"] = w5,
            ["sprk_decidedbyid"] = w5 + "; server-written from the deciding caller (uac-r2 060 condition 2)",
            ["sprk_decidedon"] = w5,
            ["sprk_decisionreason"] = w5,
            ["sprk_outcome"] = w5,
            ["sprk_pipeline"] = w5,
            ["sprk_paidon"] = w5,
            [InvoiceColumn] = "the invoice citation: needs a caller-checked path (Read and AppendTo; no secure, Restricted or walled invoice), not built",
        };
    }

    /// <summary>
    /// The refusal when an UPDATE of <paramref name="table"/> (a renewal) names any column outside <see cref="UserEditableColumns"/>, or
    /// <c>null</c> when the update may proceed or the table is not a renewal. A key is matched in any form a writer sends (<c>col</c>,
    /// <c>col@odata.bind</c>, <c>_col_value</c>, any case); the table is matched trimmed and in any case. Shape only: reads nothing.
    /// </summary>
    /// <param name="table">The table the update names.</param>
    /// <param name="keys">The payload's keys.</param>
    internal static RecordOwnerResolution? RefuseNotUserEditable(string? table, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!string.Equals(table?.Trim(), Table, StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var key in keys)
        {
            var column = Spaarke.Dataverse.Invariants.ServerOwnedColumnRule.NormalizeColumn(key).Trim();
            if (!UserEditableColumns.Contains(column))
            {
                return RecordOwnerResolution.Refused(IpRefusalCodes.RenewalColumnNotUserEditable,
                    $"{(column.Length == 0 ? "that field" : column)} of a renewal is not changed here: only its payer, money, agent " +
                    "confirmation and basis facts are");
            }
        }

        return null;
    }
}
