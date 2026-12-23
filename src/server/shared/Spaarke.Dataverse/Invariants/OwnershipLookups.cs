using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Per onboarding R1 table, every lookup that can name an ownership parent: a record the row's owner, or its being Secure, is
/// decided from (contract rows 5 and 6). The one list (spaarke-data-onboarding-r1 task 015 slice 4e): the owner question, the
/// comparison with its answer, and the rules about a row's filing all read it.
/// </summary>
/// <remarks>
/// <para><b>What is in it.</b> The filing lookups (<see cref="RecordFilingLookups"/>), less the message's thread, whose table owns
/// nothing; the service request of an event, a communication and a document, which is an ownership parent the Secure lineage does
/// not list; and a contact's invoice, from which only the Secure decision is taken. A matter and a project have none.</para>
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

    private static (string Column, string Target)[] FilingAnd(string table, string serviceRequestColumn) =>
    [
        .. RecordFilingLookups.ByTable[table].Where(l => l.Target != RecordFilingLookups.ThreadTable),
        (serviceRequestColumn, ServiceRequest),
    ];
}
