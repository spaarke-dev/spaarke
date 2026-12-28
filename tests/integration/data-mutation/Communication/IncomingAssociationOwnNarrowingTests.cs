// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: #4311 (owner decision 2026-12-15): the inbound association engine files an EXISTING communication without
//     lowering its own narrowing (its value is decided after the write by the one document decision, with its record), and a
//     communication NOT yet created takes that decision in its create fields. Before #4311 it wrote the parents' bare value.
//
// The REAL IncomingAssociationResolver and the REAL CoreAncestorResolver over SecureChildShareWorld (an in-memory Dataverse that
// evaluates each query); the engine's own Dataverse writes land on the same world. Doubles are module boundaries only (ADR-038
// §4): the owner resolver and the auto-file options.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

public sealed class IncomingAssociationOwnNarrowingTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Restricted = InheritedAccessPermission.Restricted;
    private const string Column = InheritedAccessPermission.Column;

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();

    public IncomingAssociationOwnNarrowingTests() => _world.CommunicationsHaveAccessRecordColumn = true;

    [Fact]
    public async Task FilingAnExistingCommunication_WhoseOwnRestrictedIsUnderAStandardProject_ToAStandardMatter_KeepsIt()
    {
        // Must fire. Before #4311 the engine wrote the parents' Standard in the same update, over the communication's own Restricted.
        var target = Root("sprk_matter", Standard);
        var communication = Guid.NewGuid();
        _world.OrdinaryChild("sprk_communication", communication, ("sprk_regardingproject", "sprk_project", Root("sprk_project", Standard)));
        _world.Set("sprk_communication", communication, Column, new OptionSetValue(Restricted));
        _world.Set("sprk_communication", communication, AccessInheritance.Column,
            AccessInheritance.OwnNarrowing(Restricted).Serialize());

        await Resolver().ResolveAsync(communication, Message(), Regarding(target), CancellationToken.None);

        _world.ValueOf<EntityReference>("sprk_communication", communication, "sprk_regardingmatter")?.Id.Should().Be(target);
        _world.ValueOf<OptionSetValue>("sprk_communication", communication, Column)!.Value.Should().Be(Restricted,
            "the filing never lowers its own narrowing");
        _world.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication" && w.Value != Restricted);
        var (record, _) = AccessInheritance.Parse(_world.ValueOf<string>("sprk_communication", communication, AccessInheritance.Column));
        record!.OwnPermission.Should().Be(Restricted);
        record.Parents.Should().Contain($"sprk_matter:{target:D}", "its record follows the filing it holds now");
    }

    [Fact]
    public async Task FilingAnExistingStandardCommunication_UnderARestrictedMatter_RaisesIt()
    {
        // Must not fire (the control): an inherited value still follows the new parent up, after the write.
        var target = Root("sprk_matter", Restricted);
        var communication = Guid.NewGuid();
        _world.OrdinaryChild("sprk_communication", communication);
        _world.Set("sprk_communication", communication, Column, new OptionSetValue(Standard));

        await Resolver().ResolveAsync(communication, Message(), Regarding(target), CancellationToken.None);

        _world.ValueOf<OptionSetValue>("sprk_communication", communication, Column)!.Value.Should().Be(Restricted);
    }

    [Fact]
    public async Task FilingAnExistingStandardCommunication_UnderARestrictedMatter_CarriesTheValueAndRecord_InTheFilingUpdate()
    {
        // #4311 F4-1 must fire: the decided value and record ride the SAME update as the regarding (as on master), so a fault
        // between the filing and the refresh after it never leaves the row lower than its parents.
        var target = Root("sprk_matter", Restricted);
        var communication = Guid.NewGuid();
        _world.OrdinaryChild("sprk_communication", communication);
        _world.Set("sprk_communication", communication, Column, new OptionSetValue(Standard));

        await Resolver().ResolveAsync(communication, Message(), Regarding(target), CancellationToken.None);

        var filing = _engineUpdates.Should().ContainSingle(u => u.Id == communication && u.Fields.ContainsKey("sprk_regardingmatter"),
            "the engine files the communication in one update").Subject.Fields;
        filing.Should().ContainKey(Column);
        ((OptionSetValue)filing[Column]).Value.Should().Be(Restricted, "the value the filing gives travels with the regarding");
        var (record, unreadable) = AccessInheritance.Parse(filing[AccessInheritance.Column] as string);
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().BeNull("an inherited value is not its own");
        record.Parents.Should().Contain($"sprk_matter:{target:D}", "decided over the parents it has after this write");
    }

    [Fact]
    public async Task FilingAnExistingCommunication_WhoseOwnRestrictedIsUnderAStandardProject_CarriesItsOwnRestricted_InTheFilingUpdate()
    {
        // #4311 F4-1: the same update keeps the own narrowing (never the parents' Standard).
        var target = Root("sprk_matter", Standard);
        var communication = Guid.NewGuid();
        _world.OrdinaryChild("sprk_communication", communication, ("sprk_regardingproject", "sprk_project", Root("sprk_project", Standard)));
        _world.Set("sprk_communication", communication, Column, new OptionSetValue(Restricted));
        _world.Set("sprk_communication", communication, AccessInheritance.Column, AccessInheritance.OwnNarrowing(Restricted).Serialize());

        await Resolver().ResolveAsync(communication, Message(), Regarding(target), CancellationToken.None);

        var filing = _engineUpdates.Should().ContainSingle(u => u.Id == communication && u.Fields.ContainsKey("sprk_regardingmatter")).Subject.Fields;
        if (filing.TryGetValue(Column, out var value))
            ((OptionSetValue)value).Value.Should().Be(Restricted, "never the parents' Standard");
        var (record, _) = AccessInheritance.Parse(filing[AccessInheritance.Column] as string);
        record!.OwnPermission.Should().Be(Restricted);
        record.Parents.Should().Contain($"sprk_matter:{target:D}").And.Contain(p => p.StartsWith("sprk_project:", StringComparison.Ordinal),
            "the parents it already had count (the engine never clears one)");
    }

    [Fact]
    public async Task ANewCommunicationsFields_UnderARestrictedMatter_CarryTheDecidedValue_AndItsRecord()
    {
        // The create side: the fields an inbound create writes carry the value and the record of the one decision.
        var target = Root("sprk_matter", Restricted);
        var decision = await Resolver().EvaluateAsync(Message(), Regarding(target), CancellationToken.None);

        var fields = await Resolver().BuildNewRecordFieldsAsync(decision, CancellationToken.None);

        ((OptionSetValue)fields[Column]).Value.Should().Be(Restricted);
        var (record, unreadable) = AccessInheritance.Parse((string)fields[AccessInheritance.Column]);
        unreadable.Should().BeFalse();
        record!.OwnPermission.Should().BeNull("a new row's inherited value is not its own");
        record.FloorPermission.Should().Be(Restricted);
    }

    /// <summary>Every update the engine wrote through its own Dataverse (the filing write), as sent.</summary>
    private readonly List<(Guid Id, Dictionary<string, object> Fields)> _engineUpdates = new();

    private Guid Root(string table, int value)
    {
        var id = Guid.NewGuid();
        _world.OrdinaryRoot(table, id);
        _world.Set(table, id, Column, new OptionSetValue(value));
        return id;
    }

    private static NormalizedMessage Message() => new()
    {
        Direction = CommunicationDirection.Incoming,
        From = "sender@example.com",
        Subject = "No token in this subject",
    };

    private static AssociationContext Regarding(Guid matter) => new()
    {
        CallerSuppliedRegarding =
        [
            new CommunicationAssociation { EntityType = "sprk_matter", EntityId = matter, EntityName = "target" },
        ],
    };

    private IncomingAssociationResolver Resolver()
    {
        var dataverse = new Mock<IDataverseService>(MockBehavior.Loose);
        dataverse.Setup(d => d.UpdateAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _engineUpdates.Add((id, new Dictionary<string, object>(fields)));
                // The engine's filing write lands on the row as Dataverse would apply it (the world's strict Update models the
                // access writes only, which the refresh makes through the resolver).
                foreach (var (column, value) in fields)
                    _world.Set(table, id, column, value);
            })
            .Returns(Task.CompletedTask);
        dataverse.Setup(d => d.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) => _world.Retrieve(table, id, columns));

        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(_world.Retrieve(table, id, columns)));
        var probe = SecureChildShareWorld.ColumnProbe();
        var coreAncestors = new CoreAncestorResolver(entities.Object, async (table, ct) =>
        {
            var columns = new HashSet<string>(await probe(table, ct), StringComparer.OrdinalIgnoreCase);
            if (table == "sprk_communication")
                columns.Add(AccessInheritance.Column);
            return columns;
        }, NullLogger<CoreAncestorResolver>.Instance);

        var options = new AutoFileOptions { Enabled = true, Threshold = 0.85 };
        var mapper = new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m => m.CurrentValue == options)),
            NullLogger<AssociationStatusMapper>.Instance);
        return new IncomingAssociationResolver(
            new IAssociationRung[] { new ExplicitReferenceRung(dataverse.Object) },
            dataverse.Object,
            dataverse.Object,
            mapper,
            coreAncestors,
            new RecordOwnershipResolverDouble(),
            NullLogger<IncomingAssociationResolver>.Instance);
    }
}
