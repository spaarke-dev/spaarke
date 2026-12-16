using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// <see cref="CoreRecordTieBreak"/>: D-37 as amended by D-243 (owner, 2026-12-12; #4111). Maintain-class (ADR-038,
/// <c>tests/unit/domain/**</c>): pure logic over two delegates (the column probe and the row read), with must-fire and
/// must-not-fire cases for the new step (3).
/// </summary>
public sealed class CoreRecordTieBreakTests
{
    private static readonly Guid Matter = Guid.NewGuid();
    private static readonly Guid OtherMatter = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid ServiceRequest = Guid.NewGuid();
    private static readonly Guid WorkAssignment = Guid.NewGuid();

    private static CoreAncestorStamp MatterStamp => new("sprk_matter", "sprk_regardingmatter", Matter);
    private static CoreAncestorStamp ProjectStamp => new("sprk_project", "sprk_regardingproject", Project);
    private static CoreAncestorStamp ServiceRequestStamp => new("sprk_servicerequest", "sprk_regardingservicerequest", ServiceRequest);
    private static CoreAncestorStamp WorkAssignmentStamp => new("sprk_workassignment", "sprk_regardingworkassignment", WorkAssignment);

    /// <summary>A small world: per table the columns that exist, per record its lookups; every read is recorded.</summary>
    private sealed class World
    {
        private readonly Dictionary<string, HashSet<string>> _columns = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, Guid), Entity> _rows = new();

        public List<(string Table, Guid Id, string[] Columns)> Reads { get; } = new();

        public List<string> Probes { get; } = new();

        public Exception? ProbeFault { get; set; }

        public Exception? ReadFault { get; set; }

        public World Columns(string table, params string[] columns)
        {
            _columns[table] = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
            return this;
        }

        public World Row(string table, Guid id, params (string Column, string TargetTable, Guid Target)[] lookups)
        {
            var row = new Entity(table, id);
            foreach (var (column, targetTable, target) in lookups) row[column] = new EntityReference(targetTable, target);
            _rows[(table, id)] = row;
            return this;
        }

        public Task<IReadOnlySet<string>> Probe(string table, CancellationToken ct)
        {
            Probes.Add(table);
            if (ProbeFault is { } fault) return Task.FromException<IReadOnlySet<string>>(fault);
            return Task.FromResult<IReadOnlySet<string>>(
                _columns.TryGetValue(table, out var set) ? set : new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        public Task<Entity> Read(string table, Guid id, string[] columns, CancellationToken ct)
        {
            Reads.Add((table, id, columns));
            if (ReadFault is { } fault) return Task.FromException<Entity>(fault);
            var result = new Entity(table, id);
            if (_rows.TryGetValue((table, id), out var row))
            {
                foreach (var column in columns.Where(row.Contains)) result[column] = row[column];
            }

            return Task.FromResult(result);
        }

        public Task<CoreAncestorStamp?> PickAsync(IReadOnlyList<CoreAncestorStamp> stamps, Guid? direct = null) =>
            CoreRecordTieBreak.PickAsync(stamps, direct, Probe, Read, CancellationToken.None);
    }

    /// <summary>A test world, not a schema claim: the service request carries matter and project lookups, the work assignment a
    /// matter lookup, matter and project none. A test that needs another column adds it (the probe is what decides).</summary>
    private static World WithCoreLookups() =>
        new World()
            .Columns("sprk_servicerequest", "sprk_regardingmatter", "sprk_regardingproject")
            .Columns("sprk_matter")
            .Columns("sprk_project")
            .Columns("sprk_workassignment", "sprk_regardingmatter");

    [Fact]
    public async Task OneStamp_IsTheCore_WithNoRead()
    {
        var world = WithCoreLookups();

        (await world.PickAsync([ServiceRequestStamp])).Should().Be(ServiceRequestStamp);
        world.Probes.Should().BeEmpty();
        world.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task NoStamp_IsUndecided()
    {
        (await WithCoreLookups().PickAsync([])).Should().BeNull();
    }

    [Fact]
    public async Task TheDirectFiledUnderRecord_WinsFirst_EvenWhenItSitsUnderTheOther()
    {
        // Step (1) before step (3): an item directly filed under the service request groups under the service request.
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp], direct: ServiceRequest)).Should().Be(ServiceRequestStamp);
        world.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task MatterOverProject_DecidesWithNoRead()
    {
        var world = WithCoreLookups();

        (await world.PickAsync([ProjectStamp, MatterStamp])).Should().Be(MatterStamp);
        world.Reads.Should().BeEmpty("step (2) decides before step (3) reads anything");
    }

    [Fact]
    public async Task AServiceRequestFiledUnderTheMatter_YieldsToTheMatter_D243()
    {
        // Must-fire: the #4111 shape.
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().Be(MatterStamp);
        (await world.PickAsync([ServiceRequestStamp, MatterStamp])).Should().Be(MatterStamp, "the order of the stamps changes nothing");
        world.Reads.Should().OnlyContain(r => r.Table == "sprk_servicerequest" && r.Columns.SequenceEqual(new[] { "sprk_regardingmatter" }),
            "only the candidate whose table has another candidate's core lookup is read, and only that column");
    }

    [Fact]
    public async Task AServiceRequestFiledUnderAnotherMatter_StaysUndecided()
    {
        // Must-not-fire: the lookup names a different matter.
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", OtherMatter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().BeNull();
    }

    [Fact]
    public async Task AServiceRequestFiledUnderNothing_StaysUndecided()
    {
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest);

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().BeNull();
    }

    [Fact]
    public async Task ALookupNamingTheRightIdOnAnotherTable_DoesNotCount()
    {
        // Must-not-fire: same id, wrong table in the reference.
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_project", Matter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().BeNull();
    }

    [Fact]
    public async Task ATableWithoutTheLookupColumn_IsNeverRead_AndNeverYields()
    {
        // The probe says the service request has no sprk_regardingmatter: the column is never selected (a read of a column the
        // table lacks would fault), and nothing yields.
        var world = new World().Columns("sprk_servicerequest").Columns("sprk_matter")
            .Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().BeNull();
        world.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoCandidatesFiledUnderEachOther_StayUndecided()
    {
        // A loop decides nothing: both yield, none is left.
        var world = WithCoreLookups()
            .Columns("sprk_matter", "sprk_regardingservicerequest")
            .Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter))
            .Row("sprk_matter", Matter, ("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequest));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp])).Should().BeNull();
    }

    [Fact]
    public async Task TwoCandidatesFiledUnderEachOther_NeverLetAThirdWinByElimination()
    {
        // The matter and the service request name each other; the work assignment is under neither. Without the loop check both would
        // yield and the unrelated work assignment would be the one left.
        var world = WithCoreLookups()
            .Columns("sprk_matter", "sprk_regardingservicerequest")
            .Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter))
            .Row("sprk_matter", Matter, ("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequest))
            .Row("sprk_workassignment", WorkAssignment, ("sprk_regardingmatter", "sprk_matter", OtherMatter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp, WorkAssignmentStamp])).Should().BeNull();
    }

    [Fact]
    public async Task AChainOfCandidates_GroupsUnderTheTop()
    {
        // The work assignment is under the service request, which is under the matter: both yield, the matter is the one left.
        var world = WithCoreLookups()
            .Columns("sprk_workassignment", "sprk_regardingmatter", "sprk_regardingservicerequest")
            .Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter))
            .Row("sprk_workassignment", WorkAssignment, ("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequest));

        (await world.PickAsync([WorkAssignmentStamp, ServiceRequestStamp, MatterStamp])).Should().Be(MatterStamp);
    }

    [Fact]
    public async Task AThreeWayCycle_StaysUndecided()
    {
        // Matter -> service request -> work assignment -> matter: every candidate yields, none is left.
        var world = WithCoreLookups()
            .Columns("sprk_matter", "sprk_regardingservicerequest")
            .Columns("sprk_servicerequest", "sprk_regardingworkassignment")
            .Row("sprk_matter", Matter, ("sprk_regardingservicerequest", "sprk_servicerequest", ServiceRequest))
            .Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingworkassignment", "sprk_workassignment", WorkAssignment))
            .Row("sprk_workassignment", WorkAssignment, ("sprk_regardingmatter", "sprk_matter", Matter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp, WorkAssignmentStamp])).Should().BeNull();
    }

    [Fact]
    public async Task AThirdUnrelatedCandidate_KeepsItUndecided()
    {
        // The service request yields to the matter, but the work assignment is under neither: two remain.
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter))
            .Row("sprk_workassignment", WorkAssignment, ("sprk_regardingmatter", "sprk_matter", OtherMatter));

        (await world.PickAsync([MatterStamp, ServiceRequestStamp, WorkAssignmentStamp])).Should().BeNull();
    }

    [Fact]
    public async Task EveryOtherCandidateYieldingToOne_DecidesForIt()
    {
        var world = WithCoreLookups().Row("sprk_servicerequest", ServiceRequest, ("sprk_regardingmatter", "sprk_matter", Matter))
            .Row("sprk_workassignment", WorkAssignment, ("sprk_regardingmatter", "sprk_matter", Matter));

        (await world.PickAsync([WorkAssignmentStamp, MatterStamp, ServiceRequestStamp])).Should().Be(MatterStamp);
    }

    [Fact]
    public async Task AProbeFault_Propagates_NeverPicks()
    {
        var world = WithCoreLookups();
        world.ProbeFault = new InvalidOperationException("metadata unavailable");

        var act = () => world.PickAsync([MatterStamp, ServiceRequestStamp]);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task AReadFault_Propagates_NeverPicks()
    {
        var world = WithCoreLookups();
        world.ReadFault = new InvalidOperationException("simulated Dataverse read failure");

        var act = () => world.PickAsync([MatterStamp, ServiceRequestStamp]);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}
