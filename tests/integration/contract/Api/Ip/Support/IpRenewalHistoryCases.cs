using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1: THE shared cases of a right's stored renewal rows (<see cref="IpRenewalHistory"/>), as Dataverse holds them. The fact
/// source, W3 and (for one row) W5 are driven from this one table, so the engine plans from the history W3 enforces
/// (<c>IpRenewalHistoryReadersTests</c>).
/// </summary>
/// <param name="Id">The case.</param>
/// <param name="Rows">Its rows, for a right.</param>
/// <param name="Reason">Why the history is unreadable (its last row); null when it is readable.</param>
/// <param name="LastPaid">Readable: the last paid period of the right as a whole.</param>
/// <param name="Open">Readable: its open period.</param>
/// <param name="AnyRow">Readable: whether a row counts for the right as a whole (else the document's <c>renewal</c> is null).</param>
/// <param name="W3">Readable: W3's code for period 4 and for period 5 (<see cref="IpRenewalPeriodRules.WrittenCode"/>: it would create it).</param>
/// <param name="ReportsPersonRow">Whether its last row is a person's that is ignored and reported (<see cref="IpRenewalRowKind.PersonWithApplication"/>).</param>
internal sealed record IpRenewalHistoryCase(
    string Id, Func<Guid, IReadOnlyList<Entity>> Rows, IpRenewalRowKind? Reason = null, int? LastPaid = null, int? Open = null, bool AnyRow = false,
    (string Four, string Five) W3 = default, bool ReportsPersonRow = false);

internal static class IpRenewalHistoryCases
{
    internal static readonly Guid Me = InMemoryEntityWorld.ApplicationIdentity;
    internal static readonly Guid Person = Guid.Parse("a0630000-0000-4000-8000-0000000000d1");
    internal static readonly Guid OtherApplication = Guid.Parse("a0630000-0000-4000-8000-0000000000e2");

    /// <summary>A user the world does not hold: the read completes and finds none.</summary>
    internal static readonly Guid MissingUser = Guid.Parse("a0630000-0000-4000-8000-0000000000e9");
    internal static readonly Guid OtherRight = IpFactsScenario.ReadableTarget;
    internal static readonly Guid Item = Guid.Parse("a0630000-0000-4000-8000-0000000000b1");
    private static readonly Guid AnotherId = Guid.Parse("a0630000-0000-4000-8000-0000000000b2");
    private const long Paid = 100000000;

    private static readonly (string, string) BothCreated = (IpRenewalPeriodRules.WrittenCode, IpRenewalPeriodRules.WrittenCode);

    internal static readonly IReadOnlyList<IpRenewalHistoryCase> All =
    [
        // Unreadable. A paid period 3 that counts is beside each: it is not reported alone.
        Unreadable("another application's row at a computed id", IpRenewalRowKind.OtherApplication, r => Row(r, 4, creator: OtherApplication)),
        Unreadable("another application's row at another id", IpRenewalRowKind.OtherApplication, r => Row(r, 4, creator: OtherApplication, id: AnotherId)),
        Unreadable("our row on behalf of a person", IpRenewalRowKind.ApplicationOnBehalfOf, r => With(Row(r, 4), "createdonbehalfby", User(Person))),
        Unreadable("another application's row on behalf of a person", IpRenewalRowKind.ApplicationOnBehalfOf,
            r => With(Row(r, 4, creator: OtherApplication), "createdonbehalfby", User(Person))),
        Unreadable("our row moved to another right", IpRenewalRowKind.IdMismatch, r => With(Row(r, 4), "sprk_rightid", Right(OtherRight))),
        Unreadable("another right's row moved here", IpRenewalRowKind.IdMismatch, r => With(Row(OtherRight, 4), "sprk_rightid", Right(r))),
        Unreadable("our row, its right cleared", IpRenewalRowKind.IdMismatch, r => With(Row(r, 4), "sprk_rightid", null)),
        Unreadable("our row, its design item set", IpRenewalRowKind.IdMismatch, r => With(Row(r, 4), "sprk_designitemid", new EntityReference("sprk_ipdesignitem", Item))),
        Unreadable("our row, its period number changed", IpRenewalRowKind.IdMismatch, r => With(Row(r, 4), "sprk_periodnumber", 9)),
        Unreadable("our row at another id", IpRenewalRowKind.IdMismatch, r => Row(r, 4, id: AnotherId)),
        Unreadable("a design item's row, its design item cleared", IpRenewalRowKind.IdMismatch, r => With(Row(r, 4, item: Item), "sprk_designitemid", null)),
        Unreadable("our row, its outcome not a known value", IpRenewalRowKind.UnknownOutcome, r => Row(r, 4, 100000007)),
        Unreadable("a row whose creator is not found", IpRenewalRowKind.CreatorNotFound, r => Row(r, 4, creator: MissingUser)),
        Unreadable("a row whose creator is not found, on behalf of a person", IpRenewalRowKind.CreatorNotFound,
            r => With(Row(r, 4, creator: MissingUser), "createdonbehalfby", User(Person))),

        // Readable.
        new("no row", _ => [], W3: BothCreated),
        new("a person's row at a computed id", r => [Row(r, 4, Paid, creator: Person)], W3: (IpRenewalPeriodRules.IdForeignCode, IpRenewalPeriodRules.WrittenCode)),
        new("a person's row at another id", r => [Row(r, 9, Paid, creator: Person, id: AnotherId)], W3: BothCreated),
        new("a person's row, created by an application for them", r => [With(Row(r, 9, Paid, creator: Person), "createdonbehalfby", User(OtherApplication))], W3: BothCreated,
            ReportsPersonRow: true),
        new("a person's row, on behalf of a user that is not found", r => [With(Row(r, 9, Paid, creator: Person), "createdonbehalfby", User(MissingUser))], W3: BothCreated,
            ReportsPersonRow: true),
        new("our not payable and cancelled rows", r => [Row(r, 3, Paid), Row(r, 4, 100000002), Row(r, 5, 100000004)], LastPaid: 3, AnyRow: true,
            W3: (IpRenewalPeriodRules.PeriodNotOpenCode, IpRenewalPeriodRules.PeriodNotOpenCode)),
        new("our abandoned row", r => [Row(r, 3, Paid), Row(r, 4, 100000003)], LastPaid: 3, AnyRow: true,
            W3: (IpRenewalPeriodRules.PeriodRecordedCode, IpRenewalPeriodRules.AfterAbandonCode)),
        new("our not paid row", r => [Row(r, 3, Paid), Row(r, 4, 100000006)], LastPaid: 3, AnyRow: true,
            W3: (IpRenewalPeriodRules.PeriodRecordedCode, IpRenewalPeriodRules.AfterAbandonCode)),
        new("our intact rows", r => [Row(r, 3, Paid), Row(r, 4)], LastPaid: 3, Open: 4, AnyRow: true,
            W3: (IpRenewalPeriodRules.UpdatedCode, IpRenewalPeriodRules.PeriodNotOpenCode)),
        new("our row on hold", r => [Row(r, 3, Paid), Row(r, 4, 100000005)], LastPaid: 3, Open: 4, AnyRow: true,
            W3: (IpRenewalPeriodRules.UpdatedCode, IpRenewalPeriodRules.PeriodNotOpenCode)),
        new("our paid block", r => [With(Row(r, 3, Paid), "sprk_periodscovered", 2)], LastPaid: 4, AnyRow: true,
            W3: (IpRenewalPeriodRules.PeriodRecordedCode, IpRenewalPeriodRules.WrittenCode)),
        new("a design item's rows alone", r => [Row(r, 3, Paid, item: Item), Row(r, 4, item: Item)], W3: BothCreated),
        new("a design item's rows beside the right's", r => [Row(r, 3, Paid), Row(r, 7, Paid, item: Item), Row(r, 8, item: Item)], LastPaid: 3, AnyRow: true, W3: BothCreated),
    ];

    internal static IpRenewalHistoryCase ById(string id) => All.Single(c => c.Id == id);

    /// <summary>Stores the case's rows for <paramref name="right"/>, and the users who created them.</summary>
    internal static IReadOnlyList<Entity> Store(InMemoryEntityWorld world, IpRenewalHistoryCase c, Guid right)
    {
        var rows = c.Rows(right);
        foreach (var row in rows)
            world.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        return rows;
    }

    /// <summary>The users the cases name, but the application itself (never looked up) and <see cref="MissingUser"/>.</summary>
    internal static void StoreUsers(InMemoryEntityWorld world)
    {
        world.Add("systemuser", Person);
        world.Add("systemuser", OtherApplication, ("applicationid", Guid.Parse("a0630000-0000-4000-8000-0000000000e3")));
    }

    /// <summary>A stored row as this application writes it, with what a case changes.</summary>
    internal static Entity Row(Guid right, int period, long? outcome = null, Guid? item = null, Guid? creator = null, Guid? id = null)
    {
        var row = new Entity("sprk_iprenewal", id ?? IpRenewalRowId.RowIdOf(right, item, period))
        {
            ["sprk_rightid"] = Right(right),
            ["sprk_periodnumber"] = period,
            ["createdby"] = User(creator ?? Me),
            ["modifiedby"] = User(creator ?? Me),
        };
        if (outcome is { } o)
            row["sprk_outcome"] = InMemoryEntityWorld.Opt(o);
        if (item is { } i)
            row["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", i);
        return row;
    }

    internal static Entity With(Entity row, string column, object? value)
    {
        if (value is null)
            row.Attributes.Remove(column);
        else
            row[column] = value;
        return row;
    }

    internal static EntityReference Right(Guid id) => new("sprk_ipright", id);

    private static EntityReference User(Guid id) => new("systemuser", id);

    private static IpRenewalHistoryCase Unreadable(string id, IpRenewalRowKind reason, Func<Guid, Entity> row) =>
        new(id, r => [Row(r, 3, Paid), row(r)], reason);
}
