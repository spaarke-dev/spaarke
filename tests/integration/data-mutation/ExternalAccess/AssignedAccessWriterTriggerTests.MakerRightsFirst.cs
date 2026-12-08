using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Tests.Api.Office;
using Xunit;
using static Sprk.Bff.Api.Tests.AccessControl.AssignedAccessTestDoubles;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// Create-latency design 2026-12-07, item 4 (uac-r2 conditions): a create whose Assigned To is its maker's own contact first reads
/// the maker's effective rights on the new row (one app-only <see cref="IDataverseRecordShareService.GetPrincipalRightsOrUnknownAsync"/>).
/// The inline maker grant is skipped only when those rights include every right of the exact share the pass writes
/// (<see cref="AssignedAccessMaterializer.CollaborateMask"/>: Read, Write, Append, AppendTo, Share) AND the full pass was queued.
/// Every other answer grants inline, as before. Driven over the Office quick-create host and the REAL materializer.
/// </summary>
/// <remarks>The rights read is Dataverse's own evaluation (roles, teams, shares); here it is answered by a double. "The maker's rights
/// at return" (the 049b promise) is modelled as the answered role rights plus Read when the harness holds the maker's share; the skip
/// test answers from a role table and the harness's shares (<see cref="RightsFromTheTables"/>) and re-derives them at return.</remarks>
public sealed partial class AssignedAccessWriterTriggerTests
{
    private const AccessRights ShareRights =
        AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo | AccessRights.Share;

    /// <summary>Every maker-rights read the host made: principal, entity set, record.</summary>
    private readonly List<(Guid Principal, string EntitySet, Guid RecordId)> _makerRightsReads = new();

    /// <summary>The app-only share service of the Office host: only the effective-rights read is answered; any other use fails.</summary>
    private Mock<IDataverseRecordShareService> MakerRightsReads(Func<Guid, string, Guid, CancellationToken, Task<AccessRights?>> answer)
    {
        var shares = new Mock<IDataverseRecordShareService>(MockBehavior.Strict);
        shares.Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid principal, string set, Guid id, CancellationToken ct) =>
            {
                lock (_makerRightsReads)
                    _makerRightsReads.Add((principal, set, id));
                return answer(principal, set, id, ct);
            });
        return shares;
    }

    private static Func<Guid, string, Guid, CancellationToken, Task<AccessRights?>> Answers(AccessRights? rights) =>
        (_, _, _, _) => Task.FromResult(rights);

    /// <summary>The maker's role-depth rights on <c>sprk_matter</c>, by the systemuser the read asks about (Dataverse's role table).</summary>
    private readonly Dictionary<Guid, AccessRights> _roleRights = new();

    /// <summary>The Dataverse share-mask bits and the rights they carry.</summary>
    private static readonly (string Name, AccessRights Right)[] ShareBits =
    [
        ("ReadAccess", AccessRights.Read), ("WriteAccess", AccessRights.Write), ("AppendAccess", AccessRights.Append),
        ("AppendToAccess", AccessRights.AppendTo), ("ShareAccess", AccessRights.Share), ("DeleteAccess", AccessRights.Delete),
    ];

    /// <summary>
    /// A principal's effective rights on a matter as the tables stand when called: the role table plus the rights of any share the
    /// harness holds for <paramref name="linkedUser"/>. In this host the caller's systemuser (the read's principal) and the maker's
    /// contact's linked user (the share's principal) are separate ids that stand for one person.
    /// </summary>
    private AccessRights RightsFromTheTables(Guid principal, Guid linkedUser, Guid id) =>
        _roleRights.GetValueOrDefault(principal)
        | ShareBits.Where(b => ((_h.Shares.MaskOf("sprk_matter", id, DataversePrincipalRef.User(linkedUser)) ?? 0)
                & RecordShareLevels.MaskForRightsCsv(b.Name)) != 0)
            .Aggregate(AccessRights.None, (rights, b) => rights | b.Right);

    /// <summary>The maker's rights when the create returns: the role rights Dataverse answered, plus Read when the maker holds a
    /// share of the new row (the harness's share table).</summary>
    private AccessRights RightsAtReturn(AccessRights roleRights, string table, Guid id, Guid makerUser) =>
        roleRights | (_h.Shares.MaskOf(table, id, DataversePrincipalRef.User(makerUser)) is { } mask && RecordShareLevels.CanRead(mask)
            ? AccessRights.Read
            : AccessRights.None);

    private async Task<(Guid CreatedId, int ShareWritesForMaker)> CreateMatterForItsMakerAsync(
        Guid makersContact, Guid makerUser, Func<Guid, string, Guid, CancellationToken, Task<AccessRights?>> rights, bool queueFails = false,
        Microsoft.Extensions.Logging.ILoggerProvider? logs = null, Action<ExternalGrantRootType, Guid>? alsoAssign = null)
    {
        var created = new List<(string Table, Guid Id)>();
        using var factory = new OfficeQuickCreateTestWebAppFactory();
        using var host = OfficeHost(factory, makersContact, created, queueFails: queueFails, logs: logs, alsoAssign: alsoAssign, makerRights: rights);

        var response = await host.CreateClient().PostAsJsonAsync("/api/office/quickcreate/matter", new QuickCreateRequest { Name = "Quick" });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var createdId = created.Should().ContainSingle().Subject.Id;
        return (createdId, _h.Shares.WriteLog.Count(w => w.Principal == DataversePrincipalRef.User(makerUser)));
    }

    /// <summary>
    /// Skip: the maker already holds every right of the share (a superset: Delete too) and the full pass was queued. No inline pass
    /// runs, nothing is written for the maker in the request, one Information line records the skip (record, maker, rights; no
    /// contact or name), and the maker can open the row when the create returns. The queued pass writes the share as before.
    /// </summary>
    [Fact]
    public async Task MakerGrant_IsSkipped_WhenTheMakerHoldsEveryShareRight_AndThePassWasQueued()
    {
        var (makersContact, makerUser) = _h.LinkedContact();
        var logs = new Sprk.Bff.Api.Tests.Auth.SpeAdmin.RecordingLoggerProvider();
        var maker = OfficeQuickCreateWorld.FieldsCaller;
        var held = ShareRights | AccessRights.Delete;
        _roleRights[maker] = held; // role depth: the maker's roles already give a superset of the share

        var (createdId, makerWrites) = await CreateMatterForItsMakerAsync(
            makersContact, makerUser, (principal, _, id, _) => Task.FromResult<AccessRights?>(RightsFromTheTables(principal, makerUser, id)),
            logs: logs);

        _makerRightsReads.Should().ContainSingle().Which.Should().Be(
            (maker, "sprk_matters", createdId), "one app-only read, for the maker, on the new row");
        _inlinePasses.Should().Be(0, "the maker already holds the share's rights and the full pass is queued");
        makerWrites.Should().Be(0);
        _h.Store.RowsOf(createdId, makersContact).Should().BeEmpty("the queued pass writes the maker's ledger row");
        // 049b, derived from the tables as they stand at return (role table and written shares), not from the answer given.
        RightsFromTheTables(maker, makerUser, createdId).Should().HaveFlag(AccessRights.Read, "the maker can open the row when the create returns");

        var skip = logs.Lines.Where(l => l.Message.Contains("MakerGrantSkipped", StringComparison.Ordinal)).Should().ContainSingle().Subject;
        skip.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Information);
        skip.Message.Should().Contain(createdId.ToString()).And.Contain(OfficeQuickCreateWorld.FieldsCaller.ToString())
            .And.Contain(held.ToString()).And.NotContain(makersContact.ToString());

        await RunQueuedGrantAsync(_queued.Should().ContainSingle().Subject);
        _h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser)).Should().NotBeNull("the queued pass shares as before");
        _h.Store.RowsOf(createdId, makersContact).Should().ContainSingle().Which.State.Should().Be(AssignedAccessState.Shared);
    }

    /// <summary>
    /// A right of the share is missing (Read and Write through role depth, no Share, no AppendTo; or every right but Share): the maker
    /// is granted in the request, before the create returns, and can open the row.
    /// </summary>
    [Theory]
    [InlineData(AccessRights.Read | AccessRights.Write)]
    [InlineData(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo | AccessRights.Delete)]
    [InlineData(AccessRights.Write | AccessRights.Append | AccessRights.AppendTo | AccessRights.Share)]
    public async Task MakerGrant_Runs_WhenARightOfTheShareIsMissing(AccessRights held)
    {
        var (makersContact, makerUser) = _h.LinkedContact();

        var (createdId, makerWrites) = await CreateMatterForItsMakerAsync(makersContact, makerUser, Answers(held));

        _inlinePasses.Should().Be(1, "the maker's own subject is granted in the request");
        makerWrites.Should().BeGreaterThan(0);
        RecordShareLevels.CanRead(_h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser))!.Value).Should().BeTrue(
            "049b: the share written in the request carries Read, whatever the role rights were");
        _queued.Should().ContainSingle("the full pass is still queued");
    }

    /// <summary>What the rights read answers when it does not prove the maker holds the share.</summary>
    public enum UnprovenRights
    {
        /// <summary>Dataverse gave no answer (a request-level 403 the service reports as unknown).</summary>
        Unknown,

        /// <summary>The read faulted.</summary>
        Faulted,

        /// <summary>No rights: a 403 0x80048306 (the service answers <see cref="AccessRights.None"/>), or a 404.</summary>
        Refused,
    }

    /// <remarks>A secure record owned by the Secure Record Owners team, with a maker who is not a member, is driven through the real
    /// isolated-create path in <c>SecureRootInheritanceWriterTests.MakerRightsFirst</c>.</remarks>
    [Theory]
    [InlineData(UnprovenRights.Unknown)]
    [InlineData(UnprovenRights.Faulted)]
    [InlineData(UnprovenRights.Refused)]
    public async Task MakerGrant_Runs_WhenTheRightsAreNotProven(UnprovenRights answer)
    {
        var (makersContact, makerUser) = _h.LinkedContact();
        Func<Guid, string, Guid, CancellationToken, Task<AccessRights?>> rights = answer switch
        {
            UnprovenRights.Unknown => Answers(null),
            UnprovenRights.Faulted => (_, _, _, _) => Task.FromException<AccessRights?>(new HttpRequestException("Simulated fault.")),
            _ => Answers(AccessRights.None),
        };

        var (createdId, _) = await CreateMatterForItsMakerAsync(makersContact, makerUser, rights);

        _makerRightsReads.Should().ContainSingle();
        _inlinePasses.Should().Be(1, "an unproven answer is not held: the maker is granted in the request");
        _h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser)).Should().NotBeNull();
        RightsAtReturn(AccessRights.None, "sprk_matter", createdId, makerUser).Should().HaveFlag(AccessRights.Read, "049b: the maker can open the row");
    }

    /// <summary>
    /// Review K2: the rights read has its own short timeout (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.MakerRightsReadTimeout"/>,
    /// 2 s) and fails closed: a read that does not answer in time is cancelled and the maker is granted in the request.
    /// </summary>
    [Fact]
    public async Task MakerGrant_Runs_WhenTheRightsReadTimesOut()
    {
        var (makersContact, makerUser) = _h.LinkedContact();
        TimeSpan? cancelledAfter = null;

        var (createdId, makerWrites) = await CreateMatterForItsMakerAsync(makersContact, makerUser, async (_, _, _, ct) =>
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct); // Dataverse does not answer
                return ShareRights;
            }
            catch (OperationCanceledException)
            {
                cancelledAfter = waited.Elapsed;
                throw;
            }
        });

        cancelledAfter.Should().NotBeNull("the read is cancelled, not waited out");
        cancelledAfter!.Value.Should().BeGreaterThan(TimeSpan.FromSeconds(1.5)).And.BeLessThan(TimeSpan.FromSeconds(4.5),
            "the read's own 2 s timeout, not the 5 s enqueue timeout");
        _inlinePasses.Should().Be(1, "a timed-out read is not held: the maker is granted in the request");
        makerWrites.Should().BeGreaterThan(0);
        _h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser)).Should().NotBeNull();
        _queued.Should().ContainSingle("the full pass is still queued");
    }

    /// <summary>
    /// The maker holds every share right but the full pass could not be queued: the maker is granted in the request after the failed
    /// send, then the inline full pass runs as before (queue-down fallback unchanged).
    /// </summary>
    [Fact]
    public async Task MakerGrant_Runs_WhenTheRightsAreHeld_ButTheSubmitFailed()
    {
        var (makersContact, makerUser) = _h.LinkedContact();
        var logs = new Sprk.Bff.Api.Tests.Auth.SpeAdmin.RecordingLoggerProvider();

        var (createdId, _) = await CreateMatterForItsMakerAsync(makersContact, makerUser, Answers(ShareRights), queueFails: true, logs: logs);

        _queued.Should().BeEmpty();
        _inlinePasses.Should().Be(2, "the maker's own grant, then the full pass");
        _h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser)).Should().NotBeNull();
        _h.Store.RowsOf(createdId, makersContact).Should().ContainSingle().Which.State.Should().Be(AssignedAccessState.Shared);
        logs.Lines.Should().NotContain(l => l.Message.Contains("MakerGrantSkipped", StringComparison.Ordinal));
        logs.Lines.Should().ContainSingle(l => l.Message.Contains("QueueDownInlinePass", StringComparison.Ordinal));
    }

    /// <summary>
    /// Must not fire (uac-r2 ruling on 4e, option a: a skip never grants and eligibility still decides). A maker flagged external on a
    /// Restricted record gets no share on either path: not from the inline pass when the rights are unproven, not from a skip when
    /// they are held, and not from the queued pass afterwards. The BFF's own access check (the accessible-record composition for the
    /// maker's contact) gives the maker nothing on the row.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakerGrant_ForAMakerFlaggedExternal_OnARestrictedRecord_NoShareOnEitherPath_AndTheBffAccessCheckGivesNothing(bool rightsHeld)
    {
        var (makersContact, makerUser) = _h.LinkedContact(isExternal: true);
        _h.SystemUser(isExternal: true, id: makerUser);
        Action<ExternalGrantRootType, Guid> restricted = (_, id) =>
            _h.Participations.Flags[id] = new RootRecordFlags(IsSecure: false, IsRestricted: true);

        var (createdId, makerWrites) = await CreateMatterForItsMakerAsync(
            makersContact, makerUser, Answers(rightsHeld ? ShareRights : null), alsoAssign: restricted);

        makerWrites.Should().Be(0, "an external maker on a Restricted record is never shared in the request, inline or skipped");
        _inlinePasses.Should().Be(rightsHeld ? 0 : 1, rightsHeld ? "the skip ran no pass" : "the unproven rights ran the inline pass");
        if (rightsHeld)
            _h.Store.RowsOf(createdId, makersContact).Should().BeEmpty("a skip writes nothing");

        await RunQueuedGrantAsync(_queued.Should().ContainSingle("the full pass is queued on both paths").Subject);

        _h.Shares.WriteLog.Should().NotContain(w => w.Principal == DataversePrincipalRef.User(makerUser), "no share to the flagged maker on either path");
        _h.Shares.MaskOf("sprk_matter", createdId, DataversePrincipalRef.User(makerUser)).Should().BeNull();
        _h.Grants.WriteCount.Should().Be(0, "no external grant either");
        _h.Store.RowsOf(createdId, makersContact).Should().NotContain(r => r.State == AssignedAccessState.Shared,
            "the Restricted rule decided: no share for an external maker");
        var access = await _h.AccessibleRecords.ComposeForCiamContactAsync(makersContact, "sprk_matter", CancellationToken.None);
        access.RightsFor(createdId).Should().Be(AccessRights.None, "the BFF's own access check gives the maker nothing on the row");
    }
}
