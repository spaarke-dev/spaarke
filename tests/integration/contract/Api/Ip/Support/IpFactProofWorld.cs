using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Data;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: an environment in which <see cref="IpFactReadProof"/> proves everything (every column is there and not secured, Read for the whole organisation), but
/// for what a test changes. <see cref="OverAsync"/> gives a test the proof over rows of its own.
/// </summary>
internal sealed class IpFactProofWorld : IColumnReadPermissionSource
{
    internal static readonly Guid Me = Guid.Parse("a4143000-0000-4000-8000-000000000001");

    private readonly Dictionary<string, Guid> _readPrivileges = IpFactReadList.ByTable.Keys.ToDictionary(table => table, _ => Guid.NewGuid());

    /// <param name="entities">Holds the rows; its metadata and its privileges are set here. Without it a read of rows fails (strict).</param>
    internal IpFactProofWorld(Mock<IGenericEntityService>? entities = null)
    {
        Entities = entities ?? new Mock<IGenericEntityService>(MockBehavior.Strict);
        Entities.Setup(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => Columns(table));
        Entities.Setup(e => e.GetTablePrivilegesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => Privileges(table));
        Entities.Setup(e => e.GetHeldPrivilegesAsync(Me, It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, IReadOnlyCollection<string> names, CancellationToken _) => Held(names));
    }

    /// <summary>The proof over <paramref name="entities"/>, made as a run makes it. No row is read for it.</summary>
    internal static Task<IpFactReadProof> OverAsync(Mock<IGenericEntityService> entities) => new IpFactProofWorld(entities).ProveAsync();

    internal Mock<IGenericEntityService> Entities { get; }

    internal HashSet<(string Table, string Column)> Secured { get; } = [];

    internal HashSet<(string Table, string Column)> Granted { get; } = [];

    internal HashSet<(string Table, string Column)> Missing { get; } = [];

    internal HashSet<(string Table, string Column)> NotTold { get; } = [];

    /// <summary>What the user holds on a table instead of Read for the whole organisation; each line gets the table's own privilege id.</summary>
    internal Dictionary<string, HeldPrivilege[]> HeldOn { get; } = [];

    internal bool GrantsComeThroughATeam { get; init; }

    internal bool IsAdministrator { get; init; }

    internal string? Broken { get; init; }

    internal string? BrokenTable { get; init; }

    internal int AdministratorAsked { get; private set; }

    internal int HeldAsked { get; private set; }

    internal Task<IpFactReadProof> ProveAsync(CancellationToken ct = default) => IpFactReadProof.ProveWithAsync(Entities.Object, this, ct);

    private bool Breaks(string what, string? table = null) => Broken == what && BrokenTable == table;

    private IReadOnlyDictionary<string, ColumnMetadata> Columns(string table)
    {
        if (Breaks("the columns fail", table))
            throw new TimeoutException();
        return Breaks("the columns are null", table)
            ? null!
            : IpFactReadList.ByTable[table].Where(c => !Missing.Contains((table, c)))
                .ToDictionary(c => c, c => new ColumnMetadata(c, null, null, NotTold.Contains((table, c)) ? null : Secured.Contains((table, c)), null));
    }

    private IReadOnlyList<TablePrivilege> Privileges(string table)
    {
        if (Breaks("the privileges fail", table))
            throw new TimeoutException();
        if (Breaks("the privileges are null", table))
            return null!;
        var write = new TablePrivilege(Guid.NewGuid(), "prvWrite" + table, "Write");
        return Breaks("the privileges name no Read", table) ? [write] : [write, new(_readPrivileges[table], "prvRead" + table, "Read")];
    }

    private IReadOnlyList<HeldPrivilege> Held(IReadOnlyCollection<string> names)
    {
        HeldAsked++;
        if (Breaks("the held privileges fail"))
            throw new TimeoutException();
        return Breaks("the held privileges are null")
            ? null!
            : [.. _readPrivileges.Where(p => names.Contains("prvRead" + p.Key)).SelectMany(p =>
                (HeldOn.GetValueOrDefault(p.Key) ?? [new(p.Value, PrivilegeDepth.Global, false, Guid.NewGuid())]).Select(line => line with { Id = p.Value }))];
    }

    public Task<Guid?> ReadOwnUserIdAsync(CancellationToken ct) => Broken switch
    {
        "the own user is not known" => Task.FromResult<Guid?>(null),
        "the own user is empty" => Task.FromResult<Guid?>(Guid.Empty),
        "the own user fails" => throw new TimeoutException(),
        "a timeout" => throw new TaskCanceledException(),
        _ => Task.FromResult<Guid?>(Me),
    };

    public Task<bool> HoldsSystemAdministratorAsync(Guid user, CancellationToken ct)
    {
        AdministratorAsked++;
        return Task.FromResult(IsAdministrator);
    }

    public Task<IReadOnlyCollection<string>> ColumnsGrantingReadAsync(
        Guid user, string table, IReadOnlyCollection<string> columns, bool throughTeam, CancellationToken ct)
    {
        if (Breaks("the profiles fail"))
            throw new TimeoutException();
        user.Should().Be(Me);
        return Task.FromResult<IReadOnlyCollection<string>>(
            throughTeam == GrantsComeThroughATeam ? columns.Where(c => Granted.Contains((table, c))).ToList() : []);
    }
}
