using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The lookups that FILE an event, a communication or a document under another record: the records it takes its Access Permission
/// from. The one definition (spaarke-data-onboarding-r1 task 015 slice 4d-3): the BFF's <c>SecureChildLineage</c> builds its
/// entries for the three tables from it, and <c>ParentLineage.ChildFiling</c> follows; a BFF test pins the two equal.
/// </summary>
public static class RecordFilingLookups
{
    /// <summary>The thread a message belongs to. A thread with no regarding record files nothing
    /// (<see cref="InheritedPermission.NoParent"/>).</summary>
    public const string ThreadTable = "sprk_communicationthread";

    /// <summary>A document's current version: a filing lookup of the BFF's <c>SecureChildLineage</c> only, because a version is no
    /// record a document takes its Access Permission from, so it is not in <see cref="ByTable"/>.</summary>
    public const string DocumentCurrentVersionColumn = "sprk_currentversionid";

    /// <summary>The document links left out, by the table they name: identities and the email activity (relationships, not parents),
    /// and the service request, which IS an ordinary ownership and filing parent (the BFF's
    /// <c>RecordOwnershipResolver.FilingParentOf</c>) but a root of its own that the Secure lineage does not list.</summary>
    private static readonly FrozenSet<string> DocumentLinksThatAreNotFiling =
        new[] { "contact", "sprk_organization", "email", "sprk_servicerequest" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per table (in any case), its filing lookups in declaration order, each with the table it names.</summary>
    public static FrozenDictionary<string, IReadOnlyList<(string Column, string Target)>> ByTable { get; } =
        new Dictionary<string, IReadOnlyList<(string Column, string Target)>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_event"] = Regarding(
                "sprk_agreement", "sprk_analysis", "sprk_budget", "sprk_communication", "sprk_event", "sprk_invoice",
                "sprk_matter", "sprk_project", "sprk_reportcard", "sprk_workassignment",
                // spaarke-ip-module-r1 tasks 015 and 030: the IP family and the IP right. Last, so no earlier primary order changes.
                "sprk_ipfamily", "sprk_ipright"),
            ["sprk_communication"] =
            [
                ("sprk_communicationthread", ThreadTable),
                .. Regarding(
                    "sprk_analysis", "sprk_budget", "sprk_event", "sprk_invoice", "sprk_matter", "sprk_project",
                    "sprk_reportcard", "sprk_workassignment", "sprk_ipfamily", "sprk_ipright"),
            ],
            // The document's record links come from the one declaration of that vocabulary (DocumentLinkFields).
            [RecordColumnSets.DocumentTable] =
            [
                .. DocumentLinkFields.All
                    .Where(f => !DocumentLinksThatAreNotFiling.Contains(f.TargetEntityLogicalName))
                    .Select(f => (f.LogicalName, f.TargetEntityLogicalName)),
                ("sprk_canonicaldocument", RecordColumnSets.DocumentTable),
                ("sprk_parentdocument", RecordColumnSets.DocumentTable),
            ],
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static (string Column, string Target)[] Regarding(params string[] targets) =>
        targets.Select(target => ($"sprk_regarding{target["sprk_".Length..]}", target)).ToArray();
}
