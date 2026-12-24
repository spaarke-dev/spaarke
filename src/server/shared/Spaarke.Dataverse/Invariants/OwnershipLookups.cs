using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Per onboarding R1 table, every lookup that can name an ownership parent: a record the row's owner, or its being Secure, is
/// decided from (contract rows 5 and 6). The one list (spaarke-data-onboarding-r1 task 015 slice 4e): the owner question, the
/// comparison with its answer, and the rules about a row's filing all read it.
/// </summary>
/// <remarks>
/// <para><b>What is in it.</b> The filing lookups (<see cref="RecordFilingLookups"/>), less the message's thread; the service request
/// of an event, a communication and a document, which is an ownership parent the Secure lineage does not list; and a contact's
/// invoice. A matter and a project have none.</para>
/// <para><b>The thread.</b> Its table owns nothing, so it is no parent; but the record it is filed under is one of the message's. The
/// owner question carries neither the row's id nor its thread, so the owner of a message that holds a thread, or whose thread was not
/// read, is undecided (<see cref="OwnerCheck.UndecidedCode"/>) and no question is asked.</para>
/// <para><b>Secure-only lookups</b> (<see cref="IsSecureOnly"/>): the row is Secure when the record is, but the record never decides
/// whose the row is.</para>
/// <para><b>Enforced by:</b> a BFF test, which reads the schema and <c>RecordOwnershipResolver</c>: a new lookup to an
/// ownership-parent table fails it.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="RecordFilingLookups"/>, which this extends. Extension:
/// that list is the Secure lineage and is pinned equal to the BFF's, so it cannot gain the service request. Cost of doing nothing:
/// a document under a service request would get an owner decided without it.</para>
/// </remarks>
public static class OwnershipLookups
{
    private const string ServiceRequest = "sprk_servicerequest";

    /// <summary>Per table (in any case), its lookups in declaration order, each with the table it names. Every R1 table is a key.</summary>
    public static FrozenDictionary<string, IReadOnlyList<(string Column, string Target)>> ByTable { get; } =
        new Dictionary<string, IReadOnlyList<(string Column, string Target)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["contact"] = [("sprk_invoice", "sprk_invoice")],
            ["sprk_matter"] = [],
            ["sprk_project"] = [],
            ["sprk_event"] = FilingAnd("sprk_event", "sprk_regardingservicerequest"),
            ["sprk_communication"] = FilingAnd("sprk_communication", "sprk_regardingservicerequest"),
            [RecordColumnSets.DocumentTable] = FilingAnd(RecordColumnSets.DocumentTable, "sprk_relatedservicerequest"),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Secure-only lookups: a document's canonical document, and the invoice of a contact, which belongs to the
    /// customer's own team.</summary>
    private static readonly FrozenSet<(string Table, string Column)> SecureOnly =
        new[] { (RecordColumnSets.DocumentTable, "sprk_canonicaldocument"), ("contact", "sprk_invoice") }.ToFrozenSet();

    /// <summary>Whether only the Secure decision is taken from <paramref name="column"/> of <paramref name="table"/>, in any case.</summary>
    public static bool IsSecureOnly(string table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        return SecureOnly.Contains((table.ToLowerInvariant(), column.ToLowerInvariant()));
    }

    private static (string Column, string Target)[] FilingAnd(string table, string serviceRequestColumn) =>
    [
        .. RecordFilingLookups.ByTable[table].Where(l => l.Target != RecordFilingLookups.ThreadTable),
        (serviceRequestColumn, ServiceRequest),
    ];
}
