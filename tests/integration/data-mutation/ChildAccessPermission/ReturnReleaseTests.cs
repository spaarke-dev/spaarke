using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021b (uac-r2's release shape, <c>notes/021b-release-shape-uac-r2.md</c>): the Front Door
/// Return release, through the real <see cref="CoreAncestorResolver.PlanReturnReleaseAsync"/> and
/// <see cref="CoreAncestorResolver.ExecuteReturnReleaseAsync"/> over an in-memory Dataverse (<see cref="SecureChildShareWorld"/>).
/// The world's <c>ExecuteTransaction</c> models Dataverse's: each update is conditional on its row version, and a failure of any
/// one rolls back the ones before it (all or nothing).
/// </summary>
/// <remarks>
/// uac-r2's cases covered here: (a) no flip-flop (the reconciler's next decision writes nothing), (c) a person's narrowing stays,
/// (d) a Restricted parent keeps the document Restricted, (e) a parent walk that is not Found holds and writes nothing, (f) a
/// conflict or failure partway writes nothing; and the re-run (released rows count as done). (b) and (g) are at the door:
/// <c>FrontDoorReturnTests</c>.
/// </remarks>
public class ReturnReleaseTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Limited = InheritedAccessPermission.Limited;
    private const int Restricted = InheritedAccessPermission.Restricted;
    private const string Column = InheritedAccessPermission.Column;
    private const string Document = "sprk_document";

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly CapturingLogger _log = new();

    /// <summary>The transactions the world received (each a list of updates), committed or not.</summary>
    private readonly List<IReadOnlyList<OrganizationRequest>> _transactions = new();

    /// <summary>Set: the transaction fails when it reaches this document's update (after applying the ones before it).</summary>
    private Guid? _failWriteOf;

    [Fact]
    public async Task ReturnRelease_AParentlessHeldOutput_IsReleasedToStandard_ValueAndRecordInOneConditionalUpdate()
    {
        var output = HeldOutput();

        var plan = await Resolver().PlanReturnReleaseAsync([output], default);
        var released = await Resolver().ExecuteReturnReleaseAsync(plan, default);

        plan.IsHeld.Should().BeFalse();
        plan.Rows.Should().ContainSingle().Which.Kind.Should().Be(CoreAncestorResolver.ReturnReleaseKind.Release);
        released.Should().Be(1);
        StoredLevel(output).Should().Be(Standard, "the requester sees an output through the request once the hold is lifted");
        var record = RecordOf(output);
        record.OwnPermission.Should().BeNull("the system hold is gone");
        record.OwnUntilReturn.Should().BeFalse("the marker goes with the hold: the release is one way");
        var update = _transactions.Should().ContainSingle().Subject.Should().ContainSingle().Subject
            .Should().BeOfType<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().Be("1", "the version the plan read");
        update.Target.Attributes.Keys.Should().BeEquivalentTo([Column, AccessInheritance.Column]);
    }

    [Fact]
    public async Task ReturnRelease_AfterTheRelease_TheReconcilersNextDecisionWritesNothing()
    {
        // uac-r2 (a): no flip-flop. The release decides exactly what the reconciler would; its next pass is a no-op.
        var matter = Root("sprk_matter", Standard);
        var parented = HeldOutput(("sprk_matter", "sprk_matter", matter));
        var parentless = HeldOutput();

        await Resolver().ExecuteReturnReleaseAsync(await Resolver().PlanReturnReleaseAsync([parented, parentless], default), default);
        var writesAfterRelease = (_world.AccessPermissionWrites.Count, _world.AccessRecordWrites.Count);

        foreach (var document in new[] { parented, parentless })
        {
            await Resolver().RefreshInheritedAccessPermissionAsync(Document, document);
            var parents = document == parented ? new[] { ("sprk_matter", matter) } : Array.Empty<(string, Guid)>();
            var decision = InheritedAccessPermission.DecideDocument(
                StoredLevel(document), _world.ValueOf<string>(Document, document, AccessInheritance.Column), parents,
                document == parented ? Standard : null);
            decision.WriteValue.Should().BeFalse();
            decision.Record.Should().BeNull();
        }

        (_world.AccessPermissionWrites.Count, _world.AccessRecordWrites.Count).Should().Be(writesAfterRelease,
            "the reconciler's refresh of a released output writes neither its value nor its record");
        StoredLevel(parented).Should().Be(Standard);
        StoredLevel(parentless).Should().Be(Standard);
    }

    [Fact]
    public async Task ReconcilerRefresh_OfAHeldOutputFiledUnderAMatter_KeepsTheHoldAndItsMarker_ThenTheReleaseLiftsIt()
    {
        // Point 1: the reconciler treats the hold as a plain own narrowing (max(own, inherited)) and keeps the marker while the
        // stored value is untouched; otherwise its first rewrite (filling the record's parents) would make the hold unliftable.
        var matter = Root("sprk_matter", Limited);
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));

        await Resolver().RefreshInheritedAccessPermissionAsync(Document, output);

        StoredLevel(output).Should().Be(Restricted, "the own Restricted holds over the matter's Limited");
        var refreshed = RecordOf(output);
        refreshed.OwnUntilReturn.Should().BeTrue();
        refreshed.FloorPermission.Should().Be(Limited, "the record now carries the parents' floor");

        await Resolver().ExecuteReturnReleaseAsync(await Resolver().PlanReturnReleaseAsync([output], default), default);

        StoredLevel(output).Should().Be(Limited, "released to what the matter gives");
        RecordOf(output).OwnUntilReturn.Should().BeFalse();
    }

    [Theory]
    [InlineData("an own Restricted a person set (no marker)")]
    [InlineData("the marked hold, its value changed by hand")]
    [InlineData("no record, a stored Restricted")]
    public async Task ReturnRelease_APersonsNarrowing_IsKeptByHand_AndNothingIsWritten(string shape)
    {
        // uac-r2 (c), round 87: only the system hold is lifted; a narrowing a person made stays.
        var document = Row(Restricted);
        switch (shape)
        {
            case "an own Restricted a person set (no marker)":
                _world.Set(Document, document, AccessInheritance.Column, AccessInheritance.OwnNarrowing(Restricted).Serialize());
                break;
            case "the marked hold, its value changed by hand":
                _world.Set(Document, document, AccessInheritance.Column, Hold());
                _world.Set(Document, document, Column, new OptionSetValue(Limited));
                break;
        }

        var plan = await Resolver().PlanReturnReleaseAsync([document], default);
        var released = await Resolver().ExecuteReturnReleaseAsync(plan, default);

        plan.IsHeld.Should().BeFalse();
        plan.Rows.Should().ContainSingle().Which.Kind.Should().Be(CoreAncestorResolver.ReturnReleaseKind.KeptByHand);
        released.Should().Be(0);
        _transactions.Should().BeEmpty();
        StoredLevel(document).Should().Be(shape == "the marked hold, its value changed by hand" ? Limited : Restricted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnRelease_AHeldOutputUnderARestrictedMatter_StaysRestricted(bool reconciledFirst)
    {
        // uac-r2 (d): the hold is lifted, but the document keeps what its parent gives.
        var matter = Root("sprk_matter", Restricted);
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));
        if (reconciledFirst)
            await Resolver().RefreshInheritedAccessPermissionAsync(Document, output);

        var plan = await Resolver().PlanReturnReleaseAsync([output], default);
        await Resolver().ExecuteReturnReleaseAsync(plan, default);

        plan.Rows.Should().ContainSingle().Which.Target.Should().Be(Restricted);
        StoredLevel(output).Should().Be(Restricted);
        var record = RecordOf(output);
        record.OwnPermission.Should().BeNull("the hold is lifted; what remains is inherited");
        record.FloorPermission.Should().Be(Restricted);
    }

    [Fact]
    public async Task ReturnRelease_WhenAParentCannotBeRead_HoldsThePlan_AndNothingIsWrittenForAnyDocument()
    {
        // uac-r2 (e): a parent walk that is not Found holds the whole plan (fail closed), the readable output included.
        var matter = Root("sprk_matter", Standard);
        var readable = HeldOutput();
        var underMatter = HeldOutput(("sprk_matter", "sprk_matter", matter));
        _world.FailingRowReadsOf("sprk_matter", matter).FailingQueriesOf("sprk_matter");

        var plan = await Resolver().PlanReturnReleaseAsync([readable, underMatter], default);

        plan.IsHeld.Should().BeTrue();
        plan.Held.Should().BeOneOf(CoreAncestorResolver.ReturnReleaseHoldCodes.ParentsUndetermined, CoreAncestorResolver.ReturnReleaseHoldCodes.ReadFailed);
        var execute = () => Resolver().ExecuteReturnReleaseAsync(plan, default);
        await execute.Should().ThrowAsync<InvalidOperationException>("a held plan is never executed");
        _transactions.Should().BeEmpty();
        StoredLevel(readable).Should().Be(Restricted);
        StoredLevel(underMatter).Should().Be(Restricted);
        _log.Warnings.Should().OnlyContain(w => !w.Contains("planted"), "the log carries ids and codes only");
    }

    [Theory]
    [InlineData("a record that cannot be read", CoreAncestorResolver.ReturnReleaseHoldCodes.RecordUnreadable)]
    [InlineData("a stored value that is no known level", CoreAncestorResolver.ReturnReleaseHoldCodes.StoredLevelUnknown)]
    [InlineData("a document that does not exist", CoreAncestorResolver.ReturnReleaseHoldCodes.NotFound)]
    public async Task ReturnRelease_WhenOneDocumentCannotBeDecided_HoldsThePlan(string shape, string code)
    {
        var first = HeldOutput();
        var second = HeldOutput();
        switch (shape)
        {
            case "a record that cannot be read":
                _world.Set(Document, second, AccessInheritance.Column, "{not json");
                break;
            case "a stored value that is no known level":
                _world.Set(Document, second, Column, new OptionSetValue(42));
                break;
            case "a document that does not exist":
                _world.Remove(Document, second);
                break;
        }

        var plan = await Resolver().PlanReturnReleaseAsync([first, second], default);

        plan.Held.Should().Be(code);
        plan.Rows.Should().BeEmpty("a held plan carries nothing to write");
        StoredLevel(first).Should().Be(Restricted);
    }

    [Fact]
    public async Task ExecuteReturnRelease_WhenARowChangedSinceThePlan_ThrowsAndWritesNothing()
    {
        // uac-r2 (f), the version check: the reconciler (or a person) wrote the second output between the plan and the write.
        var first = HeldOutput();
        var second = HeldOutput();
        var plan = await Resolver().PlanReturnReleaseAsync([first, second], default);
        _world.Set(Document, second, "versionnumber", 2L);

        var execute = () => Resolver().ExecuteReturnReleaseAsync(plan, default);

        await execute.Should().ThrowAsync<System.Data.DBConcurrencyException>();
        StoredLevel(first).Should().Be(Restricted, "the transaction rolled the first update back");
        RecordOf(first).OwnUntilReturn.Should().BeTrue();
        StoredLevel(second).Should().Be(Restricted);
    }

    [Fact]
    public async Task ExecuteReturnRelease_WhenAWriteFailsPartway_ThrowsAndWritesNothing_AndTheReRunReleasesBoth()
    {
        // uac-r2 (f), all or nothing; then the re-run (the run re-driven) plans again from what is stored.
        var first = HeldOutput();
        var second = HeldOutput();
        _failWriteOf = second;

        var execute = async () => await Resolver().ExecuteReturnReleaseAsync(await Resolver().PlanReturnReleaseAsync([first, second], default), default);

        await execute.Should().ThrowAsync<InvalidOperationException>();
        StoredLevel(first).Should().Be(Restricted, "the first update was rolled back with the failed one");
        StoredLevel(second).Should().Be(Restricted);

        _failWriteOf = null;
        var released = await Resolver().ExecuteReturnReleaseAsync(await Resolver().PlanReturnReleaseAsync([first, second], default), default);

        released.Should().Be(2);
        StoredLevel(first).Should().Be(Standard);
        StoredLevel(second).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnRelease_ReRunAfterARelease_CountsTheReleasedRowsAsDone_AndWritesNothing()
    {
        var first = HeldOutput();
        var second = HeldOutput();
        await Resolver().ExecuteReturnReleaseAsync(await Resolver().PlanReturnReleaseAsync([first, second], default), default);
        _transactions.Clear();

        var plan = await Resolver().PlanReturnReleaseAsync([first, second], default);
        var released = await Resolver().ExecuteReturnReleaseAsync(plan, default);

        plan.IsHeld.Should().BeFalse();
        plan.Rows.Should().OnlyContain(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.AlreadyReleased);
        released.Should().Be(0);
        _transactions.Should().BeEmpty("nothing to write: no transaction is sent");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnRelease_AnOutputFiledUnderAnotherOutputOfThePlan_IsReleasedWithIt_WhateverTheOrder(bool parentFirst)
    {
        // The hold this plan lifts from the parent is not a level on the child's way; the reconciler has already filled both records.
        var matter = Root("sprk_matter", Standard);
        var parent = HeldOutput(("sprk_matter", "sprk_matter", matter));
        var child = HeldOutput(("sprk_parentdocument", Document, parent));
        await Resolver().RefreshInheritedAccessPermissionAsync(Document, parent);
        await Resolver().RefreshInheritedAccessPermissionAsync(Document, child);
        RecordOf(child).FloorPermission.Should().Be(Restricted, "until the Return, the parent's hold counts for the child");

        var plan = await Resolver().PlanReturnReleaseAsync(parentFirst ? [parent, child] : [child, parent], default);
        await Resolver().ExecuteReturnReleaseAsync(plan, default);

        plan.Rows.Should().HaveCount(2).And.OnlyContain(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.Release);
        StoredLevel(parent).Should().Be(Standard);
        StoredLevel(child).Should().Be(Standard);
        RecordOf(child).FloorPermission.Should().Be(Standard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnRelease_AnOutputUnderAParentlessOutputOfThePlan_IsReleasedWithIt_WhateverTheOrder(bool parentFirst)
    {
        var parent = HeldOutput();
        var child = HeldOutput(("sprk_parentdocument", Document, parent));

        var plan = await Resolver().PlanReturnReleaseAsync(parentFirst ? [parent, child] : [child, parent], default);
        await Resolver().ExecuteReturnReleaseAsync(plan, default);

        StoredLevel(parent).Should().Be(Standard);
        StoredLevel(child).Should().Be(Standard);
    }

    [Theory]
    [InlineData("a hold outside the plan")]
    [InlineData("an output of the plan kept by hand")]
    public async Task ReturnRelease_ANarrowingThePlanDoesNotLift_StillCountsForTheOutputBelowIt(string shape)
    {
        var matter = Root("sprk_matter", Standard);
        var parent = HeldOutput(("sprk_matter", "sprk_matter", matter));
        var child = HeldOutput(("sprk_parentdocument", Document, parent));
        var inThePlan = shape == "an output of the plan kept by hand";
        if (inThePlan)
            _world.Set(Document, parent, AccessInheritance.Column, AccessInheritance.OwnNarrowing(Restricted).Serialize());

        var plan = await Resolver().PlanReturnReleaseAsync(inThePlan ? [child, parent] : [child], default);
        await Resolver().ExecuteReturnReleaseAsync(plan, default);

        StoredLevel(parent).Should().Be(Restricted);
        StoredLevel(child).Should().Be(Restricted, "the parent's own level counts");
        RecordOf(child).OwnPermission.Should().BeNull("its own hold is lifted; what it holds is inherited");
        RecordOf(child).FloorPermission.Should().Be(Restricted);
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Hold() => AccessInheritance.OwnNarrowingUntilReturn(Restricted).Serialize();

    /// <summary>An output as the NDA harness creates it: own Restricted with the until-return hold (task 015a/021b).</summary>
    private Guid HeldOutput(params (string Column, string Target, Guid Id)[] lookups)
    {
        var id = Row(Restricted, lookups);
        _world.Set(Document, id, AccessInheritance.Column, Hold());
        return id;
    }

    private Guid Root(string table, int value)
    {
        var id = Guid.NewGuid();
        _world.OrdinaryRoot(table, id);
        _world.Set(table, id, Column, new OptionSetValue(value));
        return id;
    }

    private Guid Row(int stored, params (string Column, string Target, Guid Id)[] lookups)
    {
        var id = Guid.NewGuid();
        _world.OrdinaryChild(Document, id, lookups);
        _world.Set(Document, id, Column, new OptionSetValue(stored));
        return id;
    }

    private int? StoredLevel(Guid document) => _world.ValueOf<OptionSetValue>(Document, document, Column)?.Value;

    private AccessInheritance RecordOf(Guid document)
    {
        var (record, unreadable) = AccessInheritance.Parse(_world.ValueOf<string>(Document, document, AccessInheritance.Column));
        unreadable.Should().BeFalse();
        return record!;
    }

    private IGenericEntityService World()
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _transactions.Add(requests);
                ApplyAllOrNothing(requests);
                return Task.CompletedTask;
            });
        return entities.Object;
    }

    /// <summary>Dataverse's ExecuteTransaction over this world: each conditional update in order; a failure rolls back the ones before it.</summary>
    private void ApplyAllOrNothing(IReadOnlyList<OrganizationRequest> requests)
    {
        string[] columns = [Column, AccessInheritance.Column, "versionnumber"];
        var before = requests.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>()
            .Select(r => (r.Target.LogicalName, r.Target.Id, Values: columns.Select(c => _world.ValueOf<object>(r.Target.LogicalName, r.Target.Id, c)).ToArray()))
            .ToList();
        try
        {
            foreach (var request in requests.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>())
            {
                request.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
                if (request.Target.Id == _failWriteOf)
                    throw new InvalidOperationException("Test: Dataverse refused an update of the transaction.");
                var fields = request.Target.Attributes.ToDictionary(a => a.Key, a => a.Value);
                _world.UpdateIfVersion(request.Target.LogicalName, request.Target.Id, request.Target.RowVersion, fields);
            }
        }
        catch
        {
            foreach (var (table, id, values) in before)
                for (var i = 0; i < columns.Length; i++)
                    _world.Set(table, id, columns[i], values[i]);
            throw;
        }
    }

    private CoreAncestorResolver Resolver() => new(World(), SecureChildShareWorld.ColumnProbe(), _log);

    private sealed class CapturingLogger : ILogger<CoreAncestorResolver>
    {
        public List<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}
