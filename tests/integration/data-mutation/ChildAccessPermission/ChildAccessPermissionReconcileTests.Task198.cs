using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// unified-access-control-r2 task 198 Part D: when the record a message is filed under BECOMES Restricted, the job that keeps a
/// communication's Access Permission equal to what it inherits (this reconciler, inside <see cref="SecureChildReconciliationJob"/>)
/// also removes the shares of users flagged external on the message and its content rows — the same bar a re-file runs
/// (<see cref="RestrictedFilingShareBar"/>). Through the job exactly as the scheduler runs it.
/// </summary>
public partial class ChildAccessPermissionReconcileTests
{
    private static readonly Guid ExternalUser = Guid.Parse("e0000198-0000-4000-8000-0000000000e2");
    private static readonly Guid InternalUser = Guid.Parse("e0000198-0000-4000-8000-0000000000a2");

    /// <summary>A Standard matter with a message filed under it and one attachment, both shared with an external and an internal user.</summary>
    private static (Guid Matter, Guid Message, Guid Attachment) SharedMessageUnderAStandardMatter(Harness job)
    {
        job.LinkColumns.Users[ExternalUser] = true;
        job.LinkColumns.Users[InternalUser] = false;
        var matter = job.Root("sprk_matter", Standard);
        var message = job.Child("sprk_communication", Standard, ("sprk_regardingmatter", "sprk_matter", matter));
        var attachment = Guid.NewGuid();
        job.World.OrdinaryChild("sprk_communicationattachment", attachment, ("sprk_communication", "sprk_communication", message));
        foreach (var (table, id) in new[] { ("sprk_communication", message), ("sprk_communicationattachment", attachment) })
        {
            job.Shares.Seed(table, id, DataversePrincipalRef.User(ExternalUser), 1);
            job.Shares.Seed(table, id, DataversePrincipalRef.User(InternalUser), 1);
        }

        return (matter, message, attachment);
    }

    private static bool Holds(Harness job, string table, Guid id, Guid user) =>
        job.Shares.MaskOf(table, id, DataversePrincipalRef.User(user)) is > 0;

    [Fact(DisplayName = "198 D must-fire (job): a matter turning Restricted takes the external user's shares off its messages and their content rows")]
    public async Task Run_WhenAMatterTurnsRestricted_TheExternalUsersSharesOnItsMessagesAreRemoved()
    {
        var job = new Harness();
        var (matter, message, attachment) = SharedMessageUnderAStandardMatter(job);
        await job.RunAsync(); // settles under Standard: nothing removed
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue("the matter is not Restricted yet");

        job.World.Set("sprk_matter", matter, Column, new OptionSetValue(Restricted));
        job.World.Modified("sprk_matter", matter, job.Now.UtcDateTime);
        await job.RunAsync();

        job.World.AccessPermissionWrites.Should().Contain(("sprk_communication", message, Restricted));
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse("the message now inherits Restricted");
        Holds(job, "sprk_communicationattachment", attachment, ExternalUser).Should().BeFalse("content rows included");
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue("an internal user keeps it");
        Holds(job, "sprk_communicationattachment", attachment, InternalUser).Should().BeTrue();
        job.LastResult!.Success.Should().BeTrue();
    }

    [Fact(DisplayName = "198 D must-not-fire (job): a matter that stays Standard leaves every share on its messages")]
    public async Task Run_WhenAMatterStaysStandard_EveryShareOnItsMessagesIsKept()
    {
        var job = new Harness();
        var (matter, message, attachment) = SharedMessageUnderAStandardMatter(job);
        await job.RunAsync();
        job.World.Set("sprk_matter", matter, Column, new OptionSetValue(Limited));
        job.World.Modified("sprk_matter", matter, job.Now.UtcDateTime);
        await job.RunAsync();

        job.World.AccessPermissionWrites.Should().Contain(("sprk_communication", message, Limited));
        foreach (var user in new[] { ExternalUser, InternalUser })
        {
            Holds(job, "sprk_communication", message, user).Should().BeTrue("Limited is not Restricted");
            Holds(job, "sprk_communicationattachment", attachment, user).Should().BeTrue();
        }
    }

    [Fact(DisplayName = "198 D fail closed (job): a user that cannot be read is left, and the message is carried to the next run")]
    public async Task Run_WhenAShareHoldersFlagCannotBeRead_TheShareIsLeft_AndTheMessageIsCarried()
    {
        var job = new Harness();
        var (matter, message, _) = SharedMessageUnderAStandardMatter(job);
        job.LinkColumns.Users.Remove(ExternalUser); // the read returns no row for them
        await job.RunAsync();
        job.World.Set("sprk_matter", matter, Column, new OptionSetValue(Restricted));
        job.World.Modified("sprk_matter", matter, job.Now.UtcDateTime);
        await job.RunAsync();

        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue("unknown never removes");

        // The user becomes readable: the carried message is visited again and the bar completes, without a new change.
        job.LinkColumns.Users[ExternalUser] = true;
        await job.RunAsync();
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse("the carried row is barred on the next run");
    }

    // ── Fix round 1, R3: the bar runs on EVERY Restricted communication the job examines ──────────────────────────────────

    [Fact(DisplayName = "198 R3 must-fire (finding 9): a message filed under nothing whose OWN value is Restricted loses its external participant's share in the sweep")]
    public async Task Run_AParentlessMessageWhoseOwnValueIsRestricted_LosesTheExternalShare_InTheSweep()
    {
        var job = new Harness();
        job.LinkColumns.Users[ExternalUser] = true;
        job.LinkColumns.Users[InternalUser] = false;
        var message = job.Child("sprk_communication", Restricted); // no filing: its own value is the user's (round 81)
        foreach (var user in new[] { ExternalUser, InternalUser })
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(user), 1);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("rowsChanged").GetInt32().Should().Be(0, "nothing marks it changed: only the sweep finds it");
        report.GetProperty("sweep").GetProperty("rows").GetInt32().Should().BeGreaterThan(0);
        report.GetProperty("parentless").GetInt32().Should().Be(1);
        job.World.AccessPermissionWrites.Should().BeEmpty("a parentless row's own value is never written");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse("its own value is Restricted");
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue();
    }

    [Fact(DisplayName = "198 R3 must-not-fire: a message filed under nothing whose own value is Standard keeps its external participant")]
    public async Task Run_AParentlessStandardMessage_KeepsTheExternalShare()
    {
        var job = new Harness();
        job.LinkColumns.Users[ExternalUser] = true;
        var message = job.Child("sprk_communication", Standard);
        job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(ExternalUser), 1);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue();
    }

    [Fact(DisplayName = "198 unknown own value (must-fire, #3707): a message filed under nothing whose own value is no known level is counted undetermined, and the bar runs on it")]
    public async Task Run_AParentlessMessageWhoseOwnValueIsNoKnownLevel_IsUndetermined_AndIsBarred()
    {
        var job = new Harness();
        job.LinkColumns.Users[ExternalUser] = true;
        job.LinkColumns.Users[InternalUser] = false;
        var message = job.Child("sprk_communication", 100000099);
        foreach (var user in new[] { ExternalUser, InternalUser })
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(user), 1);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("parentless").GetInt32().Should().Be(1);
        report.GetProperty("undetermined").GetInt32().Should().Be(1, "an unknown own option is reported, not read as Standard");
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1, "#3705: an unknown own value ranks as Restricted");
        report.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should()
            .ContainSingle(p => p!.Contains(message.ToString("D")) && p.Contains("not Standard, Limited or Restricted"));
        job.World.AccessPermissionWrites.Should().BeEmpty("a parentless row's own value is never written");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse("the bar removes the external user's share");
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue();
    }

    [Fact(DisplayName = "#3707 / #4311 must-not-fire: a FILED message whose stale stored Restricted was INHERITED (its record says so) under a Standard matter is not due for the bar, and follows its matter")]
    public async Task Run_AFiledMessageWhoseStaleRestrictedWasInherited_UnderAStandardMatter_IsNotBarred()
    {
        // #4311: the effective value of a filed message is max(own, inherited). A stored Restricted left by its old Restricted
        // parent (its record: floor Restricted, no own narrowing) is not its own, so it follows its matter's Standard.
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = true;
        var (matter, message, attachment) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_communication", message, Column, new OptionSetValue(Restricted));
        job.World.Set("sprk_communication", message, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{matter:D}"], false, Restricted, false, null).Serialize());

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        job.World.AccessPermissionWrites.Should().Contain(("sprk_communication", message, Standard), "it follows its matter");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue("its effective value is the matter's Standard");
        Holds(job, "sprk_communicationattachment", attachment, ExternalUser).Should().BeTrue();
    }

    [Theory(DisplayName = "#4311 must-fire: a FILED message whose OWN Restricted (recorded, or a legacy row stricter than its parents) sits under a Standard matter keeps it, is not written, and is barred")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_AFiledMessagesOwnRestricted_UnderAStandardMatter_IsKept_AndBarred(bool recorded)
    {
        // Before #4311 the run wrote the matter's Standard over it and did not bar it (D7: a filed message equals its roots).
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = true;
        var (matter, message, attachment) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_communication", message, Column, new OptionSetValue(Restricted));
        if (recorded)
        {
            job.World.Set("sprk_communication", message, AccessInheritance.Column,
                new AccessInheritance([$"sprk_matter:{matter:D}"], false, Standard, false, Restricted).Serialize());
        }

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        job.World.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication" && w.Id == message,
            "its own Restricted is never lowered to the matter's Standard");
        AccessInheritance.Parse(job.World.ValueOf<string>("sprk_communication", message, AccessInheritance.Column)).Value!
            .OwnPermission.Should().Be(Restricted, "the narrowing is (or stays) recorded as its own");
        report.GetProperty("ownKept").GetInt32().Should().Be(1);
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1, "its effective value is Restricted");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse();
        Holds(job, "sprk_communicationattachment", attachment, ExternalUser).Should().BeFalse();
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue();
    }

    [Theory(DisplayName = "#4311 the sweep: an existing filed communication with no record gets its first record, and its value is not changed")]
    [InlineData(Standard, Restricted, Restricted)] // stricter than its parents: recorded as its own (fail closed, as task 189)
    [InlineData(Standard, Limited, Limited)]
    [InlineData(Standard, Standard, null)] // at its parents' value: inherited, nothing of its own
    [InlineData(Restricted, Restricted, null)]
    public async Task Run_AnExistingFiledCommunicationWithNoRecord_GetsItsFirstRecord_WithoutAValueChange(
        int matterLevel, int communicationLevel, int? expectedOwn)
    {
        // Piece C: the column is new on sprk_communication, so every existing row starts with no record. The run's first pass
        // writes one per row (the backfill rule: AccessInheritance.OwnPermissionOf with no record) and writes no value, since
        // each stored value is already max(own, inherited). A row BELOW its parents' value is not in this set: it is raised,
        // as it was before #4311.
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = true;
        var matter = job.Root("sprk_matter", matterLevel);
        var message = job.Child("sprk_communication", communicationLevel, ("sprk_regardingmatter", "sprk_matter", matter));

        await job.RunAsync();

        job.World.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication",
            "a value at or above its parents' is never changed by the first record");
        job.World.ValueOf<OptionSetValue>("sprk_communication", message, Column)!.Value.Should().Be(communicationLevel);
        job.World.AccessRecordWrites.Should().ContainSingle(w => w.Table == "sprk_communication" && w.Id == message);
        var record = AccessInheritance.Parse(job.World.ValueOf<string>("sprk_communication", message, AccessInheritance.Column)).Value!;
        record.OwnPermission.Should().Be(expectedOwn);
        record.FloorPermission.Should().Be(matterLevel);
        record.Parents.Should().Equal($"sprk_matter:{matter:D}");
    }

    [Fact(DisplayName = "#4311 fail closed: where communications lack the record column, a FILED message above its Standard matter is never lowered, one below a Restricted matter is raised, and no record is asked for or written")]
    public async Task Run_WhenCommunicationsLackTheRecordColumn_AMessageIsOnlyRaised()
    {
        // Before #4311 the first message was written Standard. The world refuses any read or write of a communication that names
        // the missing column (CommunicationsHaveAccessRecordColumn is off, as on DEV today).
        var job = new Harness();
        var open = job.Root("sprk_matter", Standard);
        var closed = job.Root("sprk_matter", Restricted);
        var above = job.Child("sprk_communication", Restricted, ("sprk_regardingmatter", "sprk_matter", open));
        var below = job.Child("sprk_communication", Standard, ("sprk_regardingmatter", "sprk_matter", closed));

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.TryGetProperty("failure", out var failure).Should().BeTrue();
        failure.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "the run never asks for the missing column");
        job.World.AccessPermissionWrites.Should().BeEquivalentTo(new[] { ("sprk_communication", below, Restricted) });
        job.World.AccessRecordWrites.Should().BeEmpty();
        job.World.ValueOf<OptionSetValue>("sprk_communication", above, Column)!.Value.Should().Be(Restricted);
        report.GetProperty("raisedOnly").GetInt32().Should().Be(1);
        report.GetProperty("tablesWithoutColumn").EnumerateArray().Select(t => t.GetString()).Should().Contain("sprk_communication");
    }

    [Fact(DisplayName = "#4311 fail closed: a FILED message whose stored value is no known level under a Standard matter is undetermined, not written, and barred")]
    public async Task Run_AFiledMessageHoldingAnUnknownLevel_IsNotWritten_AndIsBarred()
    {
        // Before #4311 the run wrote the matter's Standard over it. Now it is decided as a document is: an unknown stored
        // level decides nothing (it is not written), and its effective value ranks as Restricted for the bar (#3705).
        var job = new Harness();
        var (_, message, _) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_communication", message, Column, new OptionSetValue(100000099));

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        job.World.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication" && w.Id == message);
        report.GetProperty("undetermined").GetInt32().Should().Be(1);
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1);
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse();
    }

    [Theory(DisplayName = "#3705 must-fire: a FILED message under a matter whose value is no known level (alone or beside a Restricted project) is barred, still undetermined, and nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_AFiledMessage_UnderAnUnknownMatter_AloneOrBesideARestrictedProject_IsBarred_AndWritesNothing(bool besideRestricted)
    {
        var job = new Harness();
        var (matter, message, attachment) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_matter", matter, Column, new OptionSetValue(100000099));
        if (besideRestricted)
            job.World.Set("sprk_communication", message, "sprk_regardingproject",
                new EntityReference("sprk_project", job.Root("sprk_project", Restricted)));

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("undetermined").GetInt32().Should().BeGreaterThan(0, "the inherited value is still not decided");
        job.World.AccessPermissionWrites.Should().BeEmpty("an undecided inherited value writes nothing");
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().BeGreaterThan(0,
            "every top was read and one ranks as Restricted");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse();
        Holds(job, "sprk_communicationattachment", attachment, ExternalUser).Should().BeFalse("content rows included");
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue();
    }

    [Theory(DisplayName = "#3705 must-not-fire: a FILED message whose own value is Restricted under a matter that cannot be read, or is missing, is not barred and writes nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_AFiledOwnRestrictedMessage_UnderAMatterThatFaultsOrIsMissing_IsNotBarred(bool faults)
    {
        var job = new Harness();
        var (matter, message, _) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_communication", message, Column, new OptionSetValue(Restricted));
        if (faults)
        {
            job.World.Set("sprk_matter", matter, Column, new OptionSetValue(Restricted)); // a fault hides even a Restricted value
            job.World.FailingRowReadsOf("sprk_matter", matter).FailingIdListReadsOf("sprk_matter", matter);
        }
        else
        {
            job.World.Set("sprk_communication", message, "sprk_regardingmatter", new EntityReference("sprk_matter", Guid.NewGuid()));
        }

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("undetermined").GetInt32().Should().BeGreaterThan(0, "the inherited value cannot be decided");
        job.World.AccessPermissionWrites.Should().BeEmpty("an undecided inherited value writes nothing");
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue("an undecided effective value removes nothing");
    }

    /// <summary>#3707: a shared message on a Direct thread (typed Direct); the thread is filed under <paramref name="anchorMatter"/>
    /// when given, is the per-user master thread (default flag set) when <paramref name="master"/>, and the message stamps two
    /// distinct users ("valid"), nobody ("none") or one user as both ("same") per <paramref name="pair"/>.</summary>
    private static (Guid Message, Guid Thread) SharedThreadedDirectMessage(
        Harness job, int own, Guid? anchorMatter = null, bool master = false, string pair = "valid")
    {
        job.LinkColumns.Users[ExternalUser] = true;
        job.LinkColumns.Users[InternalUser] = false;
        var thread = Guid.NewGuid();
        if (anchorMatter is { } anchor)
            job.World.OrdinaryChild("sprk_communicationthread", thread, ("sprk_regardingmatter", "sprk_matter", anchor));
        else
            job.World.OrdinaryChild("sprk_communicationthread", thread);
        job.World.Set("sprk_communicationthread", thread, "sprk_threadtype", new OptionSetValue(100000001));
        job.World.Set("sprk_communicationthread", thread, "sprk_isdefaultthread", master);
        var message = job.Child("sprk_communication", own, ("sprk_communicationthread", "sprk_communicationthread", thread));
        if (pair != "none")
        {
            job.World.Set("sprk_communication", message, "sprk_sentby", new EntityReference("systemuser", InternalUser));
            job.World.Set("sprk_communication", message, "sprk_directrecipient",
                new EntityReference("systemuser", pair == "same" ? InternalUser : ExternalUser));
        }

        foreach (var user in new[] { ExternalUser, InternalUser })
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(user), 1);
        return (message, thread);
    }

    [Theory(DisplayName = "#3707 must-fire: a message on a thread with no regarding (an unanchored Direct thread with any pair, or the per-user master thread) is parentless — its own Restricted or unknown value bars, and Standard is not written over it")]
    [InlineData(Restricted, false, "valid")]
    [InlineData(100000099, false, "valid")]
    [InlineData(Restricted, true, "valid")]
    [InlineData(100000099, true, "none")]
    [InlineData(Restricted, false, "none")]
    [InlineData(100000099, false, "same")]
    public async Task Run_AMessageOnAnUnanchoredDirectThread_OwnRestrictedOrUnknown_IsBarred_AndItsValueIsKept(
        int own, bool master, string pair)
    {
        var job = new Harness();
        var (message, _) = SharedThreadedDirectMessage(job, own, master: master, pair: pair);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("parentless").GetInt32().Should().Be(1, "an unanchored Direct thread is no parent");
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1);
        job.World.AccessPermissionWrites.Should().BeEmpty("the thread's Standard is never written over the message's own value");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeFalse();
        Holds(job, "sprk_communication", message, InternalUser).Should().BeTrue();
    }

    [Fact(DisplayName = "#3707 must-not-fire: a message on a Direct thread ANCHORED under a Standard matter follows the matter: no bar, and Standard is written as today")]
    public async Task Run_AMessageOnAThreadAnchoredUnderAStandardMatter_FollowsTheMatter()
    {
        // #4311: its stored Restricted was inherited (its record: floor Restricted, no own narrowing), so it follows the matter.
        var job = new Harness();
        job.World.CommunicationsHaveAccessRecordColumn = true;
        var (message, thread) = SharedThreadedDirectMessage(job, Restricted, job.Root("sprk_matter", Standard));
        job.World.Set("sprk_communication", message, AccessInheritance.Column,
            new AccessInheritance([$"sprk_communicationthread:{thread:D}"], false, Restricted, false, null).Serialize());

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        job.World.AccessPermissionWrites.Should().Contain(("sprk_communication", message, Standard), "it follows the matter");
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue();
    }

    [Theory(DisplayName = "#3707 fail closed: when whether a message is filed under nothing cannot be read (the message query, or the thread read), nothing is written or removed, and the row is carried and counted undetermined")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_WhenWhetherAMessageIsFiledUnderNothingCannotBeRead_WritesAndRemovesNothing_AndCarriesIt(bool messageQueryFaults)
    {
        var job = new Harness();
        var (message, thread) = SharedThreadedDirectMessage(job, Restricted, master: true);
        if (messageQueryFaults)
            job.World.FailingRowReadsOf("sprk_communication", message); // the query by id; the sweep's listing still answers
        else
            job.World.FailingRowReadsOf("sprk_communicationthread", thread); // the thread's RetrieveAsync

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("undetermined").GetInt32().Should().Be(1);
        report.GetProperty("carriedRows").GetInt32().Should().Be(1, "a failed read is carried");
        report.GetProperty("parentless").GetInt32().Should().Be(0);
        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        report.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should()
            .ContainSingle(p => p!.Contains(message.ToString("D")) && p.Contains("filed under nothing could not be read"));
        job.World.AccessPermissionWrites.Should().BeEmpty();
        job.Shares.WriteLog.Where(w => w.Action.StartsWith("Revoke", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue();
    }

    [Theory(DisplayName = "#3707 must-not-fire: a FILED message whose own value is Standard, Limited or blank under a Standard matter is not barred")]
    [InlineData(100000000)]
    [InlineData(100000001)]
    [InlineData(null)]
    public async Task Run_AFiledMessageWhoseOwnValueDoesNotBar_UnderAStandardMatter_IsNotBarred(int? own)
    {
        var job = new Harness();
        var (_, message, attachment) = SharedMessageUnderAStandardMatter(job);
        job.World.Set("sprk_communication", message, Column, own is { } v ? new OptionSetValue(v) : null);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(0);
        Holds(job, "sprk_communication", message, ExternalUser).Should().BeTrue();
        Holds(job, "sprk_communicationattachment", attachment, ExternalUser).Should().BeTrue();
    }

    [Fact(DisplayName = "198 unknown own value (scope): a parentless To Do with an unknown own value is display-only and not reported")]
    public async Task Run_AParentlessToDoWhoseOwnValueIsNoKnownLevel_IsNotUndetermined()
    {
        var job = new Harness();
        job.Child("sprk_todo", 100000099);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("parentless").GetInt32().Should().Be(1);
        report.GetProperty("undetermined").GetInt32().Should().Be(0);
    }

    [Fact(DisplayName = "198 unknown own value (must-not-fire): a parentless Standard or blank message is not undetermined")]
    public async Task Run_AParentlessStandardOrBlankMessage_IsNotUndetermined()
    {
        var job = new Harness();
        job.Child("sprk_communication", Standard);
        job.Child("sprk_communication", null);

        var report = (await job.RunAsync()).GetProperty("accessPermission");

        report.GetProperty("parentless").GetInt32().Should().Be(2);
        report.GetProperty("undetermined").GetInt32().Should().Be(0);
    }

    [Fact(DisplayName = "198 R3 bounds: many Restricted messages — each run bars at most the write cap, logs the capped run, and carries the rest until all are barred")]
    public async Task Run_WithMoreRestrictedMessagesThanTheBudget_IsCapped_Carried_AndConverges()
    {
        var job = new Harness(maxWritesPerRun: 2);
        job.LinkColumns.Users[ExternalUser] = true;
        var matter = job.Root("sprk_matter", Restricted);
        var messages = Enumerable.Range(0, 5)
            .Select(_ => job.Child("sprk_communication", Restricted, ("sprk_regardingmatter", "sprk_matter", matter)))
            .ToArray();
        foreach (var message in messages)
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(ExternalUser), 1);

        var first = (await job.RunAsync()).GetProperty("accessPermission");
        var heldAfterFirst = messages.Count(m => Holds(job, "sprk_communication", m, ExternalUser));
        var second = (await job.RunAsync()).GetProperty("accessPermission");
        var third = (await job.RunAsync()).GetProperty("accessPermission");

        var bar = first.GetProperty("restrictedBar");
        bar.GetProperty("ran").GetInt32().Should().Be(2, "at most the write cap per run");
        bar.GetProperty("capped").GetInt32().Should().Be(3);
        bar.GetProperty("capReached").GetBoolean().Should().BeTrue();
        bar.GetProperty("left").GetInt32().Should().Be(0, "sweep rows past the cap are carried, not dropped");
        first.GetProperty("carriedRows").GetInt32().Should().Be(3);
        first.GetProperty("problems").EnumerateArray().Select(p => p.GetString())
            .Should().Contain(p => p!.Contains("reached its cap of 2", StringComparison.Ordinal), "a capped run says so");
        heldAfterFirst.Should().Be(3);

        second.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(2, "the carried rows, still within the cap");
        second.GetProperty("restrictedBar").GetProperty("capped").GetInt32().Should().Be(1);
        third.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1);
        third.GetProperty("restrictedBar").GetProperty("capReached").GetBoolean().Should().BeFalse();
        third.GetProperty("carriedRows").GetInt32().Should().Be(0);
        messages.Should().OnlyContain(m => !Holds(job, "sprk_communication", m, ExternalUser), "every one is barred in the end");
        job.World.AccessPermissionWrites.Should().BeEmpty("every value was already right; the bar is bounded on its own");
    }

    // ── Pass 2, F2: the carry cap. Every path into the carry respects it; a row neither handled nor carried is counted, and the
    // sweep cursor stays before it (or the sweep starts again), so no row is lost ────────────────────────────────────────────

    private static async Task<List<System.Text.Json.JsonElement>> RunsAsync(Harness job, int count)
    {
        var reports = new List<System.Text.Json.JsonElement>();
        for (var i = 0; i < count; i++)
            reports.Add((await job.RunAsync()).GetProperty("accessPermission"));
        return reports;
    }

    [Fact(DisplayName = "198 pass 2 F2 must-fire: sweep rows the capped bar cannot carry are counted left, the cursor stays before them, and every one is barred in the end")]
    public async Task F2_BarRowsPastTheCarryCap_AreCounted_TheSweepCursorHolds_AndNoneIsLost()
    {
        var job = new Harness(maxWritesPerRun: 1, maxCarriedRows: 2);
        job.LinkColumns.Users[ExternalUser] = true;
        var messages = Enumerable.Range(0, 5).Select(_ => job.Child("sprk_communication", Restricted)).ToArray(); // parentless: only the sweep finds them
        foreach (var message in messages)
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(ExternalUser), 1);

        var reports = await RunsAsync(job, 6);

        var first = reports[0];
        first.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1);
        first.GetProperty("restrictedBar").GetProperty("capped").GetInt32().Should().Be(4);
        first.GetProperty("restrictedBar").GetProperty("left").GetInt32().Should().Be(2, "two capped rows did not fit the carry: counted");
        first.GetProperty("carriedRows").GetInt32().Should().Be(2);
        first.GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeFalse(
            "the sweep cursor does not pass a row that was neither barred nor carried");
        reports.Should().OnlyContain(r => r.GetProperty("carriedRows").GetInt32() <= 2, "the carry never exceeds its cap");
        messages.Should().OnlyContain(m => !Holds(job, "sprk_communication", m, ExternalUser), "no row is lost: every one is barred");
        reports[^1].GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeTrue("the sweep finishes once nothing is left");
    }

    [Fact(DisplayName = "198 pass 2 F2 must-not-fire: capped rows that all fit the carry are carried, nothing is left, and the sweep completes in one run")]
    public async Task F2_CappedRowsThatFitTheCarry_LeaveNothing_AndTheSweepCompletes()
    {
        var job = new Harness(maxWritesPerRun: 1, maxCarriedRows: 4);
        job.LinkColumns.Users[ExternalUser] = true;
        var messages = Enumerable.Range(0, 5).Select(_ => job.Child("sprk_communication", Restricted)).ToArray();
        foreach (var message in messages)
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(ExternalUser), 1);

        var first = (await job.RunAsync()).GetProperty("accessPermission");

        first.GetProperty("restrictedBar").GetProperty("capped").GetInt32().Should().Be(4);
        first.GetProperty("restrictedBar").GetProperty("left").GetInt32().Should().Be(0);
        first.GetProperty("carriedRows").GetInt32().Should().Be(4, "exactly at the cap");
        first.GetProperty("carryOverflow").GetInt32().Should().Be(0);
        first.GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeTrue("nothing was lost, so the cursor is not held");
    }

    [Fact(DisplayName = "198 pass 2 F2 must-fire: undecidable sweep rows past the carry cap are not dropped: the cursor stays before them, and they are written once their parent reads")]
    public async Task F2_UndecidableRowsPastTheCarryCap_AreNotDropped_AndAreWrittenLater()
    {
        var job = new Harness(maxCarriedRows: 2);
        var matter = job.Root("sprk_matter", Restricted);
        var todos = Enumerable.Range(0, 3)
            .Select(_ => job.Child("sprk_todo", Standard, ("sprk_regardingmatter", "sprk_matter", matter)))
            .ToArray(); // never modified: only the sweep finds them
        job.World.FailingIdListReadsOf("sprk_matter", matter);

        var first = (await job.RunAsync()).GetProperty("accessPermission");
        job.World.ClearQueryFaults();
        var later = await RunsAsync(job, 3);

        first.GetProperty("undetermined").GetInt32().Should().Be(3);
        first.GetProperty("carriedRows").GetInt32().Should().Be(2, "the carry never exceeds its cap");
        job.World.AccessPermissionWrites.Select(w => w.Id).Should().BeEquivalentTo(todos, "no row is lost");
        first.GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeFalse(
            "the sweep cursor does not pass a row that was neither decided nor carried");
        later[^1].GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeTrue();
        first.GetProperty("carryOverflow").GetInt32().Should().Be(1, "the row past the cap is counted, never silently dropped");
    }

    // ── Pass 2, item 4: projection pins. The world honours a query's column set, so a column the reconciler stops asking for
    // reads as null. These pin the columns the reconciler's listing reads ask for (ColumnSetAsync): the document's value and
    // own-narrowing record, and the communication's value, which R3's parentless own-value read depends on ─────────────────

    /// <summary>The reconciler alone (no other pass) over a world: every query in <see cref="SecureChildShareWorld.Queries"/> is its own.</summary>
    private static async Task<(SecureChildShareWorld World, List<Guid> Barred)> ReconcilerRunAsync(
        Action<SecureChildShareWorld>? arrange = null, bool writes = false, params string[] tablesWithoutAccessPermission)
    {
        var world = SecureChildShareWorld.Standard();
        arrange?.Invoke(world);
        var probe = SecureChildShareWorld.CoreAncestorsOver(() => world, tablesWithoutAccessPermission);
        var barred = new List<Guid>();
        var reconciler = new ChildAccessPermissionReconciler(
            SecureChildShareWorld.EntitiesOver(() => world).Object, (table, token) => probe.ProbeColumnsAsync(table, token),
            NullLogger.Instance, _ => Task.FromResult(true),
            (communication, _) => { barred.Add(communication); return Task.FromResult(true); });
        world.Queries.Clear();
        await reconciler.RunAsync(Start.AddHours(-1),
            [("sprk_document", Guid.NewGuid()), ("sprk_communication", Guid.NewGuid())], // the by-id read of carried rows
            ChildAccessPermissionReconciler.SweepFromStart, 100, writes, maxWrites: 10, CancellationToken.None);
        return (world, barred);
    }

    /// <summary>The reconciler's three listing reads of a table: changed since the window, carried rows by id, the sweep.</summary>
    private static List<QueryExpression> ListingReadsOf(SecureChildShareWorld world, string table)
    {
        var reads = world.Queries.Where(q => q.EntityName == table).ToList();
        var changed = reads.Where(q => q.Criteria.Conditions.Any(c => c.AttributeName == "modifiedon")).ToList();
        var byId = reads.Where(q => q.Criteria.Conditions.Any(c => c.AttributeName == table + "id" && c.Operator == ConditionOperator.In)).ToList();
        var sweep = reads.Where(q => q.Orders.Any(o => o.AttributeName == table + "id")).ToList();
        changed.Should().NotBeEmpty($"the reconciler lists {table} rows changed since the window");
        byId.Should().NotBeEmpty($"the reconciler reads carried {table} rows by id");
        sweep.Should().NotBeEmpty($"the reconciler sweeps {table}");
        return [.. changed, .. byId, .. sweep];
    }

    private static bool Asks(QueryExpression query, string column) =>
        query.ColumnSet.AllColumns || query.ColumnSet.Columns.Contains(column, StringComparer.OrdinalIgnoreCase);

    [Fact(DisplayName = "198 pass 2 pin (must-fire): every listing read of sprk_document asks for its value and its own-narrowing record")]
    public async Task Pin_TheDocumentListingReads_AskForTheValueAndTheRecord()
    {
        var (world, _) = await ReconcilerRunAsync();

        ListingReadsOf(world, "sprk_document").Should().OnlyContain(
            q => Asks(q, InheritedAccessPermission.Column) && Asks(q, AccessInheritance.Column),
            "DecideDocument reads both from the listed row; a column not asked for reads as null");
    }

    [Fact(DisplayName = "198 pass 2 pin (must-not-fire): documents without the record column are listed with the value only")]
    public async Task Pin_DocumentsWithoutTheRecordColumn_AreListedWithTheValueOnly()
    {
        var (world, _) = await ReconcilerRunAsync(w => w.DocumentsLackAccessRecordColumn = true);

        ListingReadsOf(world, "sprk_document").Should().OnlyContain(
            q => Asks(q, InheritedAccessPermission.Column) && !Asks(q, AccessInheritance.Column));
    }

    [Fact(DisplayName = "198 pass 2 pin (must-fire): every listing read of sprk_communication asks for its value, and a parentless Restricted message is barred")]
    public async Task Pin_TheCommunicationListingReads_AskForTheValue_AndTheParentlessOwnValueIsRead()
    {
        var message = Guid.NewGuid();
        var (world, barred) = await ReconcilerRunAsync(
            w => w.OrdinaryChild("sprk_communication", message).Set("sprk_communication", message, Column, new OptionSetValue(Restricted)),
            writes: true);

        ListingReadsOf(world, "sprk_communication").Should().OnlyContain(q => Asks(q, InheritedAccessPermission.Column),
            "R3 reads a parentless message's own value from the listed row");
        barred.Should().Equal([message], "its own value, read from the listing, is Restricted");
    }

    [Fact(DisplayName = "198 pass 2 pin (must-not-fire): a table without the column is listed without it, and a parentless Standard message is not barred")]
    public async Task Pin_ACommunicationTableWithoutTheColumn_IsListedWithoutIt_AndAStandardMessageIsNotBarred()
    {
        var standard = Guid.NewGuid();
        var (_, barredStandard) = await ReconcilerRunAsync(
            w => w.OrdinaryChild("sprk_communication", standard).Set("sprk_communication", standard, Column, new OptionSetValue(Standard)),
            writes: true);
        barredStandard.Should().BeEmpty("its own value is Standard");

        var restricted = Guid.NewGuid();
        var (world, barred) = await ReconcilerRunAsync(
            w => w.OrdinaryChild("sprk_communication", restricted).Set("sprk_communication", restricted, Column, new OptionSetValue(Restricted)),
            writes: true, "sprk_communication");
        world.Queries.Where(q => q.EntityName == "sprk_communication")
            .Should().OnlyContain(q => !Asks(q, InheritedAccessPermission.Column), "the column does not exist here");
        barred.Should().BeEmpty("a table without the column is not reconciled");
    }

    [Fact(DisplayName = "198 pass 2 F2 must-fire: rows the capped bar leaves (listed only under a change) are found again by a restarted sweep, without holding the watermark")]
    public async Task F2_RowsTheCappedBarLeaves_AreFoundAgainByARestartedSweep()
    {
        var job = new Harness(maxWritesPerRun: 1);
        job.LinkColumns.Users[ExternalUser] = true;
        var matter = job.Root("sprk_matter", Restricted);
        var messages = Enumerable.Range(0, 3)
            .Select(_ => job.Child("sprk_communication", Restricted, ("sprk_regardingmatter", "sprk_matter", matter)))
            .ToArray();
        var settle = await RunsAsync(job, 4); // the sweep finishes and its carried rows drain (nothing to remove yet)
        settle[^1].GetProperty("sweep").GetProperty("complete").GetBoolean().Should().BeTrue();
        settle[^1].GetProperty("carriedRows").GetInt32().Should().Be(0);

        foreach (var message in messages)
            job.Shares.Seed("sprk_communication", message, DataversePrincipalRef.User(ExternalUser), 1);
        job.World.Modified("sprk_matter", matter, job.Now.UtcDateTime); // its messages are listed only under this change
        var changed = (await job.RunAsync()).GetProperty("accessPermission");
        var after = await RunsAsync(job, 5);

        changed.GetProperty("restrictedBar").GetProperty("ran").GetInt32().Should().Be(1);
        changed.GetProperty("restrictedBar").GetProperty("left").GetInt32().Should().Be(2, "rows listed only under a change are not carried");
        after[0].GetProperty("rowsChanged").GetInt32().Should().Be(0, "the watermark moved past the change: it is not held for left rows");
        messages.Should().OnlyContain(m => !Holds(job, "sprk_communication", m, ExternalUser),
            "the sweep starts again and finds the rows the bar left, so none is lost");
    }
}
