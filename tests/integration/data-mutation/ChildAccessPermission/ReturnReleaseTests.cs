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

        var plan = await PlanAsync([output]);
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

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([parented, parentless]), default);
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

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output]), default);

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

        var plan = await PlanAsync([document]);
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

        var plan = await PlanAsync([output]);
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

        var plan = await PlanAsync([readable, underMatter]);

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

        var plan = await PlanAsync([first, second]);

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
        var plan = await PlanAsync([first, second]);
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

        var execute = async () => await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([first, second]), default);

        await execute.Should().ThrowAsync<InvalidOperationException>();
        StoredLevel(first).Should().Be(Restricted, "the first update was rolled back with the failed one");
        StoredLevel(second).Should().Be(Restricted);

        _failWriteOf = null;
        var released = await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([first, second]), default);

        released.Should().Be(2);
        StoredLevel(first).Should().Be(Standard);
        StoredLevel(second).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnRelease_ReRunAfterARelease_CountsTheReleasedRowsAsDone_AndWritesNothing()
    {
        var first = HeldOutput();
        var second = HeldOutput();
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([first, second]), default);
        _transactions.Clear();

        var plan = await PlanAsync([first, second]);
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

        var plan = await PlanAsync(parentFirst ? [parent, child] : [child, parent]);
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

        var plan = await PlanAsync(parentFirst ? [parent, child] : [child, parent]);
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

        var plan = await PlanAsync(inThePlan ? [child, parent] : [child]);
        await Resolver().ExecuteReturnReleaseAsync(plan, default);

        StoredLevel(parent).Should().Be(Restricted);
        StoredLevel(child).Should().Be(Restricted, "the parent's own level counts");
        RecordOf(child).OwnPermission.Should().BeNull("its own hold is lifted; what it holds is inherited");
        RecordOf(child).FloorPermission.Should().Be(Restricted);
    }

    // ── The result of a review takes over the Access Permission of its source ───────────────────────────────────

    [Fact]
    public async Task ReturnRelease_WithALimitedSubject_ReleasesToLimited_WithItsOwnRecordInTheSameUpdate_AndTheReconcilerKeepsIt()
    {
        var matter = Root("sprk_matter", Standard);
        var parented = HeldOutput(("sprk_matter", "sprk_matter", matter));
        var parentless = HeldOutput();

        var plan = await PlanAsync([parented, parentless], Subject(Limited));
        (await Resolver().ExecuteReturnReleaseAsync(plan, default)).Should().Be(2);

        var updates = _transactions.Should().ContainSingle().Subject.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().ToList();
        updates.Should().HaveCount(2).And.OnlyContain(u => u.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches && u.Target.RowVersion == "1");
        foreach (var update in updates)
            update.Target.Attributes.Keys.Should().BeEquivalentTo([Column, AccessInheritance.Column]);
        foreach (var output in new[] { parented, parentless })
        {
            await Resolver().RefreshInheritedAccessPermissionAsync(Document, output);
            StoredLevel(output).Should().Be(Limited, "the level is the output's own, so the reconciler keeps it");
            RecordOf(output).OwnPermission.Should().Be(Limited);
            RecordOf(output).OwnUntilReturn.Should().BeFalse("a plain own narrowing: the system hold is gone");
        }
    }

    [Theory]
    [InlineData(Standard, Limited, Limited)]
    [InlineData(Limited, Standard, Limited)]
    [InlineData(Standard, Standard, Standard)]
    public async Task ReturnRelease_WithSeveralSubjects_TheStrictestCounts_ForEveryOutput(int first, int second, int expected)
    {
        var outputs = new[] { HeldOutput(), HeldOutput() };

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync(outputs, Subject(first), Subject(second)), default);

        outputs.Select(StoredLevel).Should().OnlyContain(level => level == expected);
    }

    [Theory]
    [InlineData(Limited, Restricted)]
    [InlineData(Restricted, Standard)]
    public async Task ReturnRelease_WithSeveralSubjects_OneRestricted_HoldsThePlan(int first, int second)
    {
        var plan = await PlanAsync([HeldOutput(), HeldOutput()], Subject(first), Subject(second));

        plan.Held.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        plan.Rows.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnRelease_ALevelASubjectOnlyInherits_DoesNotCount(bool recorded)
    {
        var matter = Root("sprk_matter", Limited);
        var subject = Row(Limited, ("sprk_matter", "sprk_matter", matter));
        if (recorded)
            _world.Set(Document, subject, AccessInheritance.Column, new AccessInheritance([], false, Limited, false, null).Serialize());
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);

        StoredLevel(output).Should().Be(Limited, "its own parent gives it");
        RecordOf(output).OwnPermission.Should().BeNull();
    }

    [Fact]
    public async Task ReturnRelease_ASubjectWithAnOwnLevelUnderAStricterParent_GivesItsOwnLevel()
    {
        var matter = Root("sprk_matter", Restricted);
        var subject = Row(Restricted, ("sprk_matter", "sprk_matter", matter));
        _world.Set(Document, subject, AccessInheritance.Column, new AccessInheritance([], false, Restricted, false, Limited).Serialize());
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);

        RecordOf(output).OwnPermission.Should().Be(Limited);
    }

    [Fact]
    public async Task ReturnRelease_WithALimitedSubject_AnOutputUnderARestrictedMatter_StaysRestricted_AndIsLimitedOnceTheMatterLoosens()
    {
        var matter = Root("sprk_matter", Restricted);
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], Subject(Limited)), default);

        StoredLevel(output).Should().Be(Restricted, "never below what its parent gives");
        RecordOf(output).OwnPermission.Should().Be(Limited);

        _world.Set("sprk_matter", matter, Column, new OptionSetValue(Standard));
        await Resolver().RefreshInheritedAccessPermissionAsync(Document, output);

        StoredLevel(output).Should().Be(Limited, "its own level stays when the parent loosens");
    }

    [Theory]
    [InlineData("no subject is named")]
    [InlineData("a subject that does not exist")]
    [InlineData("a subject that cannot be read")]
    [InlineData("a level that is no known level")]
    [InlineData("a record that cannot be read")]
    [InlineData("a record that cannot be read, on a Limited subject")]
    [InlineData("a Limited subject whose parent cannot be read")]
    public async Task ReturnRelease_WhenASubjectsLevelCannotBeTold_HoldsThePlan_AndTheRetryReleases(string shape)
    {
        var output = HeldOutput();
        var matter = Root("sprk_matter", Standard);
        var known = Subject(Standard);
        var subject = shape == "a Limited subject whose parent cannot be read"
            ? Row(Limited, ("sprk_matter", "sprk_matter", matter))
            : Subject(shape.EndsWith("on a Limited subject", StringComparison.Ordinal) ? Limited : Standard);
        switch (shape)
        {
            case "a subject that does not exist":
                _world.Remove(Document, subject);
                break;
            case "a subject that cannot be read":
                _world.FailingRowReadsOf(Document, subject);
                break;
            case "a level that is no known level":
                _world.Set(Document, subject, Column, new OptionSetValue(42));
                break;
            case "a record that cannot be read":
            case "a record that cannot be read, on a Limited subject":
                _world.Set(Document, subject, AccessInheritance.Column, "{not json");
                break;
            case "a Limited subject whose parent cannot be read":
                _world.FailingRowReadsOf("sprk_matter", matter).FailingQueriesOf("sprk_matter");
                break;
        }

        var plan = shape == "no subject is named"
            ? await Resolver().PlanReturnReleaseAsync([output], [], default)
            : await PlanAsync([output], known, subject);

        plan.Held.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown);
        plan.Rows.Should().BeEmpty();
        StoredLevel(output).Should().Be(Restricted);
        RecordOf(output).OwnUntilReturn.Should().BeTrue("the hold stands, so the next attempt can release");

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], known), default);
        StoredLevel(output).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnRelease_WithStandardSubjects_WritesWhatItAlwaysWrote()
    {
        var subject = Row(Standard, ("sprk_matter", "sprk_matter", Root("sprk_matter", Standard)));
        var output = HeldOutput();
        var expected = RecordOf(output).WithoutOwnNarrowing().Serialize();

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);

        StoredLevel(output).Should().Be(Standard);
        _world.ValueOf<string>(Document, output, AccessInheritance.Column).Should().Be(expected);
    }

    [Fact]
    public async Task ReturnRelease_WithAStandardSubjectUnderARecordThatCannotBeRead_HoldsThePlan()
    {
        var unreadable = Root("sprk_matter", Standard);
        var subject = Row(Standard, ("sprk_matter", "sprk_matter", unreadable));
        _world.FailingRowReadsOf("sprk_matter", unreadable).FailingQueriesOf("sprk_matter");
        var output = HeldOutput();

        (await PlanAsync([output], subject)).Held.Should().Be(SubjectLevelUnknown);
        StoredLevel(output).Should().Be(Restricted);
    }

    [Fact]
    public async Task ReturnRelease_WithARestrictedSubject_HoldsThePlan_AndALaterAttemptReleasesOnceTheSubjectIsLoosened()
    {
        var subject = Subject(Restricted);
        var output = HeldOutput();

        var plan = await PlanAsync([output], subject);

        plan.Held.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        _transactions.Should().BeEmpty();
        StoredLevel(output).Should().Be(Restricted);
        RecordOf(output).OwnUntilReturn.Should().BeTrue();

        SetOwn(subject, Limited);
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
        StoredLevel(output).Should().Be(Limited, "the level is read at the release");
    }

    [Fact]
    public async Task ReturnRelease_ReRunAfterALimitedRelease_WritesNothing_AndCountsTheRowAtItsLevel()
    {
        var subject = Subject(Limited);
        var output = HeldOutput();
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
        _transactions.Clear();

        var plan = await PlanAsync([output], subject);

        var row = plan.Rows.Should().ContainSingle().Subject;
        row.LevelAfter.Should().Be(Limited);
        row.Kind.Should().Be(CoreAncestorResolver.ReturnReleaseKind.AlreadyReleased, "it is what the first attempt left");
        row.Withheld.Should().BeFalse();
        (await Resolver().ExecuteReturnReleaseAsync(plan, default)).Should().Be(0);
        _transactions.Should().BeEmpty();
        StoredLevel(output).Should().Be(Limited);
    }

    [Theory]
    [InlineData("released at Standard", Limited)]
    [InlineData("released at Standard", Restricted)]
    [InlineData("released at Limited", Restricted)]
    [InlineData("released at Standard, Limited only by its parent", Limited)]
    [InlineData("set to Standard by hand", Limited)]
    public async Task ReturnRelease_AnOutputWithoutTheHold_LooserThanASubjectIsNow_HoldsThePlan_AndReleasesNoOther(string shape, int subjectNow)
    {
        var subject = Subject(shape == "released at Limited" ? Limited : Standard);
        var first = shape == "released at Standard, Limited only by its parent"
            ? HeldOutput(("sprk_matter", "sprk_matter", Root("sprk_matter", Limited)))
            : HeldOutput();
        if (shape == "set to Standard by hand")
            _world.Set(Document, first, Column, new OptionSetValue(Standard));
        else
            await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([first], subject), default);
        var before = StoredLevel(first);
        var second = HeldOutput();
        SetOwn(subject, subjectNow);

        var plan = await PlanAsync([second, first], subject);

        plan.Held.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserThanSubject);
        StoredLevel(first).Should().Be(before, "a row without the hold is never changed by the release");
        StoredLevel(second).Should().Be(Restricted);
    }

    [Theory]
    [InlineData(Standard, Limited, true)]
    [InlineData(Standard, Restricted, true)]
    [InlineData(Limited, Restricted, true)]
    [InlineData(Limited, Limited, false)]
    [InlineData(Standard, Standard, false)]
    public async Task ReturnRelease_ARowSetByHand_IsWithheld_OnlyWhenStricterThanTheSubjects(int subjectLevel, int setTo, bool withheld)
    {
        var output = HeldOutput();
        _world.Set(Document, output, AccessInheritance.Column, null);
        _world.Set(Document, output, Column, new OptionSetValue(setTo));

        var plan = await PlanAsync([output], Subject(subjectLevel));

        plan.Rows.Should().ContainSingle().Which.Withheld.Should().Be(withheld);
    }

    // ── Never looser than the subjects where each document is filed ──────────────────────────────────────────────

    private const string LooserWhereFiled = CoreAncestorResolver.ReturnReleaseHoldCodes.LooserWhereFiled;
    private const string SubjectLevelUnknown = CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown;

    [Theory]
    [InlineData(Limited, false)]
    [InlineData(Restricted, false)]
    [InlineData(Limited, true)]
    [InlineData(Restricted, true)]
    public async Task ReturnRelease_ASubjectLinkedToAStricterMatterThanTheOutputs_HoldsThePlan_AndTheRetryReleasesOnceItLoosened(int level, bool reconciled)
    {
        var request = Request(Root("sprk_matter", Standard));
        var stricter = Root("sprk_matter", level);
        var subject = Row(Standard, OnRequest(request));
        var output = HeldOutput(OnRequest(request));
        (await PlanAsync([output], subject)).IsHeld.Should().BeFalse("nobody linked the subject to a second record yet");
        _world.Set(Document, subject, "sprk_matter", new EntityReference("sprk_matter", stricter));
        if (reconciled)
            await Resolver().RefreshInheritedAccessPermissionAsync(Document, subject);

        var plan = await PlanAsync([output, HeldOutput(OnRequest(request))], subject);

        plan.Held.Should().Be(LooserWhereFiled);
        plan.Rows.Should().BeEmpty();
        _transactions.Should().BeEmpty();
        StoredLevel(output).Should().Be(Restricted);
        RecordOf(output).OwnUntilReturn.Should().BeTrue();

        _world.Set("sprk_matter", stricter, Column, new OptionSetValue(Standard));
        if (reconciled)
            await Resolver().RefreshInheritedAccessPermissionAsync(Document, subject);
        (await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default)).Should().Be(1);
        StoredLevel(output).Should().Be(Standard);
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Restricted)]
    public async Task ReturnRelease_SubjectAndOutputUnderTheSameStricterMatter_IsReleasedAsBefore(int level)
    {
        var request = Request(Root("sprk_matter", level));
        var output = HeldOutput(OnRequest(request));
        var expected = RecordOf(output).WithoutOwnNarrowing().Serialize();

        (await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], Row(Standard, OnRequest(request))), default)).Should().Be(1);

        StoredLevel(output).Should().Be(Standard, "the level written is the subjects' own, never one that a record above gives");
        _world.ValueOf<string>(Document, output, AccessInheritance.Column).Should().Be(expected);
    }

    [Fact]
    public async Task ReturnRelease_OneOutputFiledLooserThanTheSubject_HoldsThePlanForAll()
    {
        var strict = Request(Root("sprk_matter", Limited));

        var plan = await PlanAsync([HeldOutput(OnRequest(strict)), HeldOutput(OnRequest(Request(Root("sprk_matter", Standard))))], Row(Standard, OnRequest(strict)));

        plan.Held.Should().Be(LooserWhereFiled);
    }

    [Fact]
    public async Task ReturnRelease_TheStrictestSubjectWhereItIsFiled_Counts()
    {
        var request = Request(Root("sprk_matter", Standard));
        var linked = Row(Standard, OnRequest(request), ("sprk_matter", "sprk_matter", Root("sprk_matter", Limited)));

        (await PlanAsync([HeldOutput(OnRequest(request))], Row(Standard, OnRequest(request)), linked)).Held.Should().Be(LooserWhereFiled);
        (await PlanAsync([HeldOutput(OnRequest(request))], linked, Row(Standard, OnRequest(request)))).Held.Should().Be(LooserWhereFiled);
    }

    [Fact]
    public async Task ReturnRelease_AnOutputReleasedEarlier_IsComparedToo()
    {
        var request = Request(Root("sprk_matter", Standard));
        var subject = Row(Standard, OnRequest(request));
        var output = HeldOutput(OnRequest(request));
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
        _world.Set(Document, subject, "sprk_matter", new EntityReference("sprk_matter", Root("sprk_matter", Limited)));

        (await PlanAsync([output], subject)).Held.Should().Be(LooserWhereFiled);
        StoredLevel(output).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnRelease_ALevelAnEarlierOutputOnlyTookFromItsParent_CountsAsTheParentIsNow()
    {
        var matter = Root("sprk_matter", Limited);
        var subject = Row(Standard, ("sprk_matter", "sprk_matter", Root("sprk_matter", Limited)));
        var output = HeldOutput(("sprk_matter", "sprk_matter", matter));
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
        StoredLevel(output).Should().Be(Limited);
        _world.Set("sprk_matter", matter, Column, new OptionSetValue(Standard)); // the reconciler has not run yet

        (await PlanAsync([output], subject)).Held.Should().Be(LooserWhereFiled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnRelease_TheHoldOfTheOutputAbove_IsNoLevel_WhenThePlanLiftsIt(bool parentFirst)
    {
        var parent = HeldOutput();
        var child = HeldOutput(("sprk_parentdocument", Document, parent));
        var subject = Row(Standard, ("sprk_matter", "sprk_matter", Root("sprk_matter", Limited)));

        (await PlanAsync(parentFirst ? [parent, child] : [child, parent], subject)).Held.Should().Be(LooserWhereFiled);
        (await PlanAsync([child], subject)).IsHeld.Should().BeFalse("a hold the plan does not lift still closes the output below it");
    }

    [Theory]
    [InlineData("an event whose pair alone names a matter")]
    [InlineData("a record that does not exist")]
    [InlineData("a request whose pair is no id")]
    [InlineData("a request filed under a record that does not exist")]
    public async Task ReturnRelease_ASubjectNamesARecordThatWasNotRead_HoldsThePlan_AndTheRetryReleasesOnceItIsRead(string shape)
    {
        var matter = Root("sprk_matter", Standard);
        var request = Request(matter);
        var subject = Row(Standard, OnRequest(request));
        var output = HeldOutput(OnRequest(Request(matter)));
        var link = shape switch
        {
            "an event whose pair alone names a matter" => ("sprk_relatedevent", "sprk_event", EventWithPair(Root("sprk_matter", Standard))),
            "a record that does not exist" => ("sprk_matter", "sprk_matter", Guid.NewGuid()),
            _ => OnRequest(request),
        };
        _world.Set(Document, subject, link.Item1, new EntityReference(link.Item2, link.Item3));
        if (shape == "a request whose pair is no id")
            _world.Set("sprk_servicerequest", request, "sprk_regardingrecordid", "no id");
        if (shape == "a request filed under a record that does not exist")
            _world.Set("sprk_servicerequest", request, "sprk_regardingmatter", new EntityReference("sprk_matter", Guid.NewGuid()));

        var plan = await PlanAsync([output], Row(Standard, OnRequest(request)), subject);

        plan.Held.Should().Be(SubjectLevelUnknown);
        plan.Rows.Should().BeEmpty();
        StoredLevel(output).Should().Be(Restricted);

        _world.Set(Document, subject, link.Item1, link.Item1 == "sprk_relatedservicerequest" ? new EntityReference("sprk_servicerequest", Request(matter)) : null);
        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
        StoredLevel(output).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnRelease_OnARequestWhosePairNamesAContact_IsReleased()
    {
        var request = Request(Root("sprk_matter", Standard));
        var type = Guid.NewGuid();
        _world.Add("sprk_recordtype_ref", type, ("sprk_recordlogicalname", "contact"));
        _world.Set("sprk_servicerequest", request, "sprk_regardingrecordid", Guid.NewGuid().ToString("D"));
        _world.Set("sprk_servicerequest", request, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", type));
        var output = HeldOutput(OnRequest(request));

        await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], Row(Standard, OnRequest(request))), default);

        StoredLevel(output).Should().Be(Standard);
    }

    [Theory]
    [InlineData("a user's id and no type", null)]
    [InlineData("an id that is no user's and no type", SubjectLevelUnknown)]
    [InlineData("a type and no record", SubjectLevelUnknown)]
    public async Task ReturnRelease_ASubjectInAThreadWithAPair(string pair, string? held)
    {
        var (thread, email, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _world.Add("systemuser", user);
        _world.Add("sprk_communicationthread", thread, pair == "a type and no record"
            ? ("sprk_regardingrecordtype_ref", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()))
            : ("sprk_regardingrecordid", (pair == "a user's id and no type" ? user : Guid.NewGuid()).ToString("D")));
        _world.Add("sprk_communication", email, ("sprk_communicationthread", new EntityReference("sprk_communicationthread", thread)));

        (await PlanAsync([HeldOutput()], Row(Standard, ("sprk_relatedcommunication", "sprk_communication", email)))).Held.Should().Be(held);
    }

    [Theory]
    [InlineData("neither", null)]
    [InlineData("a type and no record", SubjectLevelUnknown)]
    [InlineData("a whole pair", null)]
    public async Task ReturnRelease_ASubjectUnderAProjectWithAPair(string pair, string? held)
    {
        var project = Root("sprk_project", Standard);
        var type = Guid.NewGuid();
        _world.Add("sprk_recordtype_ref", type, ("sprk_recordlogicalname", "sprk_matter"));
        if (pair != "neither")
            _world.Set("sprk_project", project, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", type));
        if (pair == "a whole pair")
            _world.Set("sprk_project", project, "sprk_regardingrecordid", Root("sprk_matter", Standard).ToString("D"));

        (await PlanAsync([HeldOutput()], Row(Standard, ("sprk_project", "sprk_project", project)))).Held.Should().Be(held);
    }

    [Theory]
    [InlineData("an event whose pair alone names a matter")]
    [InlineData("a request that does not exist")]
    public async Task ReturnRelease_AnOutputNamesARecordThatWasNotRead_HoldsThePlan(string shape)
    {
        var matter = Root("sprk_matter", Standard);
        var output = HeldOutput(shape == "a request that does not exist" ? OnRequest(Guid.NewGuid()) : ("sprk_relatedevent", "sprk_event", EventWithPair(matter)));

        (await PlanAsync([HeldOutput(), output])).Held.Should().Be(LooserWhereFiled);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ReturnRelease_AnOutputThatCannotBeReadWhereItIsFiled_HoldsThePlan()
    {
        var request = Request(Root("sprk_matter", Standard));
        var output = HeldOutput(OnRequest(request));
        _world.FailingQueriesOf("sprk_servicerequest");

        (await PlanAsync([output])).Held.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.ReadFailed);
        (await PlanAsync([output], Row(Standard, OnRequest(request)))).Held.Should().Be(SubjectLevelUnknown);
        StoredLevel(output).Should().Be(Restricted);
    }

    // ── A run that finishes without documents ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("held", Standard, null)]
    [InlineData("held", Restricted, null)]
    [InlineData("narrowed to Limited by hand", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("narrowed to Limited by hand", Limited, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("narrowed to Limited by hand", Restricted, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("the hold lowered to Limited by hand", Limited, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("narrowed to Restricted by hand", Restricted, null)]
    [InlineData("opened by hand", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("released", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("released", Limited, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("released under a Restricted parent", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned)]
    [InlineData("an unreadable record", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.RecordUnreadable)]
    [InlineData("an unknown level", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.StoredLevelUnknown)]
    [InlineData("a row that is gone", Standard, CoreAncestorResolver.ReturnReleaseHoldCodes.ReadFailed)]
    public async Task CheckNothingReturned_IsOkOnlyWhenEveryOutputIsStillClosed(string shape, int subjectLevel, string? expected)
    {
        var subject = Subject(subjectLevel);
        var closed = HeldOutput();
        var output = shape == "a row that is gone" ? Guid.NewGuid() : HeldOutput();
        switch (shape)
        {
            case "narrowed to Limited by hand":
                SetOwn(output, Limited);
                break;
            case "narrowed to Restricted by hand":
                SetOwn(output, Restricted);
                break;
            case "the hold lowered to Limited by hand":
                _world.Set(Document, output, Column, new OptionSetValue(Limited));
                break;
            case "opened by hand":
                SetOwn(output, Standard);
                break;
            case "released":
                await Resolver().ExecuteReturnReleaseAsync(await PlanAsync([output], subject), default);
                break;
            case "released under a Restricted parent":
                _world.Set(Document, output, AccessInheritance.Column, new AccessInheritance([], false, Restricted, false, null).Serialize());
                break;
            case "an unreadable record":
                _world.Set(Document, output, AccessInheritance.Column, "{not json");
                break;
            case "an unknown level":
                _world.Set(Document, output, Column, new OptionSetValue(42));
                break;
        }

        _transactions.Clear();

        (await Resolver().CheckNothingReturnedAsync([closed, output], default)).Should().Be(expected);

        _transactions.Should().BeEmpty();
        StoredLevel(closed).Should().Be(Restricted);
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The plan over the run's subject documents (none given: one Standard subject, as most runs have).</summary>
    private Task<CoreAncestorResolver.ReturnReleasePlan> PlanAsync(IReadOnlyCollection<Guid> outputs, params Guid[] subjects) =>
        Resolver().PlanReturnReleaseAsync(outputs, subjects.Length == 0 ? [Subject(Standard)] : subjects, default);

    /// <summary>A document the run reviewed, at a level of its own.</summary>
    private Guid Subject(int own)
    {
        var id = Row(own);
        SetOwn(id, own);
        return id;
    }

    private void SetOwn(Guid document, int own)
    {
        _world.Set(Document, document, Column, new OptionSetValue(own));
        _world.Set(Document, document, AccessInheritance.Column, own == Standard ? null : AccessInheritance.OwnNarrowing(own).Serialize());
    }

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

    /// <summary>A service request under the matter.</summary>
    private Guid Request(Guid matter)
    {
        var id = Guid.NewGuid();
        _world.Add("sprk_servicerequest", id, ("sprk_regardingmatter", new EntityReference("sprk_matter", matter)));
        return id;
    }

    private static (string Column, string Target, Guid Id) OnRequest(Guid request) => ("sprk_relatedservicerequest", "sprk_servicerequest", request);

    /// <summary>An event that names the matter in its regarding pair and in no lookup.</summary>
    private Guid EventWithPair(Guid matter)
    {
        var (id, type) = (Guid.NewGuid(), Guid.NewGuid());
        _world.Add("sprk_recordtype_ref", type, ("sprk_recordlogicalname", "sprk_matter"));
        _world.OrdinaryChild("sprk_event", id);
        _world.Set("sprk_event", id, "sprk_regardingrecordid", matter.ToString("D"));
        _world.Set("sprk_event", id, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", type));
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
