using System.Collections.Immutable;

namespace Sprk.Bff.Api.Infrastructure.Dataverse;

public sealed partial class RecordContainerResolver
{
    /// <summary>
    /// What the storage walk reads on one pair-carrying table (#3396, report-only; UAC-r2 conditions 1-3): data only. It
    /// is projected from the table's own <see cref="ChildAncestorLinks"/> entry (never a second list), has no method that
    /// resolves or decides anything, and changes nothing in the walk. Being in
    /// <see cref="ChildAncestorLinks.WalkedRegardingPairTables"/> is the "walked" flag.
    /// </summary>
    internal sealed class RegardingPairTable
    {
        internal RegardingPairTable(
            string table, ChildAncestorLinks links, ImmutableArray<(string Type, ChildAncestorLinks.RecordKind Kind)> classifiedTypes)
        {
            Table = table;
            HasPairTypeColumn = links.HasPairTypeColumn;

            // The order and content of ChildAncestorLinks.LinkColumns: followed, intermediate, carrier. These are the typed
            // links NextHopsAsync hands ResolvePolymorphicRegardingAsync (rules 3 and 4: the followed hops, every set
            // intermediate and every set carrier).
            ComparedLinks =
            [
                .. links.FollowedLinks.Select(l => (l.LinkColumn, l.Target)),
                .. links.IntermediateColumns,
                .. links.CarrierColumns,
            ];
            PartyColumns = [.. links.PartyRegardingColumns];
            ClassifiedTypes = classifiedTypes;
        }

        /// <summary>The table's logical name.</summary>
        public string Table { get; }

        /// <summary>The row carries the pair's type column (<c>sprk_document</c> does not).</summary>
        public bool HasPairTypeColumn { get; }

        /// <summary>
        /// The typed links the pair is compared with (rules 3 and 4): the pair naming one that is set agrees; any of them
        /// set while the pair names another id disagrees.
        /// </summary>
        public ImmutableArray<(string Column, string Target)> ComparedLinks { get; }

        /// <summary>The typed party regarding columns: identity witnesses for rule 3 only, never a disagreement.</summary>
        public ImmutableArray<string> PartyColumns { get; }

        /// <summary>
        /// Every record type the walk classifies, with its kind, in ordinal order: the resolver's own kind table
        /// (<see cref="ChildAncestorLinks.KindOf"/>), projected as data — the same on every table. A type not in it is one rule
        /// 5 refuses without a read.
        /// </summary>
        public ImmutableArray<(string Type, ChildAncestorLinks.RecordKind Kind)> ClassifiedTypes { get; }
    }
}
