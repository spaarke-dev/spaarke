// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 166 — PATCH /api/communications/{id}/filing reads the business-unit and team
//     configuration once per request. These tests hold what must NOT change with it: the owner, the shares, every write and its
//     order for a re-file into, out of and between Secure records; an answer that is not a found one is read again; and a caller
//     that does not pass the request's cache reads as before. One of them pins how many Dataverse reads the route makes.
//
// The REAL route handler, resolver, email-document mirror, reconciler, synchronizer, external-team engine, thread resolver and
// thread grants run over EmailFilingMirrorWorld. Doubles are module boundaries only (ADR-038 §4): Dataverse, the share store, the
// index queue, the caller's own client and the external-visibility predicate (task 191b's own tests hold its rules).

using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Communication.Threads;
using Sprk.Bff.Api.Services.Communication.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class FilingRouteOwnerLookupCacheTests
{
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Same owner, shares, writes and order, with and without the request's cache
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, Guid, Guid> Moves => new()
    {
        { "between ordinary records", OldMatter, NewMatter },
        { "into a Secure record", OldMatter, SecureMatter },
        { "out of a Secure record", SecureMatter, NewMatter },
        { "between Secure records", SecureMatter, Filing.SecondSecureMatter },
    };

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task TheFilingPatch_WithTheRequestsCacheAndParallelProbes_WritesTheSameOwnersAndSharesInTheSameOrder(
        string move, Guid from, Guid to)
    {
        var before = new Filing(from);
        var after = new Filing(from);

        var plain = await before.ChangeToAsync(to, asTheRoute: false);
        var cached = await after.ChangeToAsync(to, asTheRoute: true);

        Status(plain).Should().Be(StatusCodes.Status204NoContent, move + ": " + Body(plain));
        Status(cached).Should().Be(StatusCodes.Status204NoContent, move + ": " + Body(cached));
        before.Writes.Should().NotBeEmpty();
        SameWritesButTheMovedGrant(after, before, move);
        after.State().Should().Equal(before.State(), "every owner, filing and share is the same afterwards ({0})", move);

        // Anti-vacuous: the move really changed what it should have, on the email, its document and its thread.
        var secure = to == SecureMatter || to == Filing.SecondSecureMatter;
        foreach (var filing in new[] { before, after })
        {
            filing.OwningTeamOf("sprk_communication", CommunicationId).Should().Be(
                secure ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.ChildTeam);
            filing.World.Shares.OwnerOf("sprk_document", Eml).Should().Be(DataversePrincipalRef.Team(
                secure ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.ChildTeam));
            Held(filing.World.CommunicationRow, "sprk_regardingmatter").Should().Be(to);
            Held(filing.World.Row(Eml), "sprk_matter").Should().Be(to);
            Held(filing.World.CommunicationRow, ThreadResolver.ThreadLookupOnCommunication).Should().Be(Filing.ThreadOf[to]);
            foreach (var (table, id) in new[] { ("sprk_communication", CommunicationId), ("sprk_document", Eml) })
            {
                foreach (var (matter, colleague) in Filing.ColleagueOf)
                {
                    (filing.World.ShareTable.MaskOf(table, id, DataversePrincipalRef.User(colleague)) is not null)
                        .Should().Be(matter == to, "only the people of the Secure record it is filed to now hold {0}", table);
                }

                (filing.World.ShareTable.MaskOf(table, id, DataversePrincipalRef.Team(Filing.ExternalTeam)) is not null)
                    .Should().Be(!secure, "the external team holds {0} only outside a Secure record", table);
            }
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The reads
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TheFilingPatch_OfAnEmailWithOneDocument_MakesThePinnedNumberOfReads()
    {
        var before = new Filing(OldMatter);
        var after = new Filing(OldMatter);

        await before.ChangeToAsync(NewMatter, asTheRoute: false);
        await after.ChangeToAsync(NewMatter, asTheRoute: true);

        // The three questions the request's cache answers, each asked once; and "is this row owned by the Secure team", asked four
        // times (before and after the re-file of the email and of its document), which compares the owner with the Secure team once
        // the request has found it: only the first, before anything found it, asks for itself.
        const int isolationChecks = 1;
        after.Reads.Count(Filing.IsSecureUnitByName).Should().Be(1 + isolationChecks);
        after.Reads.Count(Filing.IsSecureOwnerTeam).Should().Be(1 + isolationChecks);
        after.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().Be(1);
        before.Reads.Count(Filing.IsSecureUnitByName).Should().Be(17, "a caller that passes no cache asks every time, as before");
        before.Reads.Count(Filing.IsSecureOwnerTeam).Should().Be(8);
        before.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().Be(6);

        // The pinned totals: a repeat that comes back fails here. A deliberate new read of this route changes them with a reason.
        (after.ReadsOf("businessunit"), after.ReadsOf("team"), after.Reads.Count).Should().Be((4, 7, 118));
        (before.ReadsOf("businessunit"), before.ReadsOf("team"), before.Reads.Count).Should().Be((21, 19, 169), "without the cache too, one check reads each row once");
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task TheFilingPatch_WithTheRequestsCache_StillMakesEveryOtherRead(string move, Guid from, Guid to)
    {
        // Condition 3: no matter, communication, document or thread read, and no share, owner or version, is reused across steps.
        // Task 166 step 2: the one difference is the document's family walk, which joins the email's: the walk's own list
        // questions about the document (every one an In) and the external step's preparation for that second pass.
        var before = new Filing(from);
        var after = new Filing(from);

        await before.ChangeToAsync(to, asTheRoute: false);
        await after.ChangeToAsync(to, asTheRoute: true);

        var dropped = Beyond(before.Reads, after.Reads);
        var added = Beyond(after.Reads, before.Reads);
        dropped.Where(r => !r.Contains(" In ", StringComparison.Ordinal) && !Filing.IsExternalTeamPreparation(r)).Should().BeEmpty(move);
        added.Where(r => !(r.Contains(" In ", StringComparison.Ordinal)
            && r.Contains(Eml.ToString(), StringComparison.Ordinal) && r.Contains(CommunicationId.ToString(), StringComparison.Ordinal)))
            .Should().BeEmpty("the email's walk asks about its document in the same questions ({0})", move);
        added.Select(TableOf).Should().BeSubsetOf(dropped.Select(TableOf), move);
        after.Reads.Count.Should().BeLessThan(before.Reads.Count, move);
        // Every share is read each time, and the route asks one more question: whether anyone holds the document. Between ordinary
        // records that takes the place of the read its own walk made; a Secure row's walk decides without one.
        var ofTheDocument = $"GetPrincipalAccessForRecordsOrThrowAsync sprk_document [{Eml}]";
        after.ShareReads.Where(r => r != ofTheDocument).Should().Equal(before.ShareReads.Where(r => r != ofTheDocument), move);
        (after.ShareReads.Count - before.ShareReads.Count).Should().Be(move is "into a Secure record" or "out of a Secure record" ? 1 : 0, move);

        static string TableOf(string read) => read[..read.IndexOf(' ')];
        static List<string> Beyond(IReadOnlyList<string> reads, IReadOnlyList<string> others) => reads
            .Where(r => !Filing.IsKeptQuestion(r)).GroupBy(r => r)
            .SelectMany(g => Enumerable.Repeat(g.Key, Math.Max(0, g.Count() - others.Count(o => o == g.Key)))).ToList();
    }

    /// <summary>
    /// The reconciler's pass keeps its own cache for its own run; the request's is never handed to it. Pinned exactly, because a
    /// pass given the request's cache would only read less: the reconciler side's reads of the Secure team, and the resolver's of
    /// the Secure unit and team.
    /// </summary>
    [Theory]
    [InlineData("into a Secure record", 6, 7, 1, 6)]
    [InlineData("out of a Secure record", 5, 5, 1, 4)]
    public async Task TheFilingPatch_ThePassOverWhatIsFiledUnderTheEmail_AsksTheConfigurationItself(
        string move, int reconcilerUnitReads, int reconcilerTeamReads, int resolverUnitReads, int resolverTeamReads)
    {
        var into = move == "into a Secure record";
        var filing = new Filing(into ? OldMatter : SecureMatter);

        await filing.ChangeToAsync(into ? SecureMatter : NewMatter, asTheRoute: true);

        (filing.World.Shares.Queries.Select(Filing.Render).Count(Filing.IsSecureUnitByName),
            filing.World.Shares.Queries.Select(Filing.Render).Count(Filing.IsSecureOwnerTeam),
            filing.ResolverReads.Count(Filing.IsSecureUnitByName),
            filing.ResolverReads.Count(Filing.IsSecureOwnerTeam))
            .Should().Be((reconcilerUnitReads, reconcilerTeamReads, resolverUnitReads, resolverTeamReads), move);
    }

    /// <summary>The pinned total of each move: a step that no longer reads through the request's cache reads more, and fails here.</summary>
    [Theory]
    [InlineData("between ordinary records", 118)]
    [InlineData("into a Secure record", 204)]
    [InlineData("out of a Secure record", 204)]
    [InlineData("between Secure records", 178)]
    public async Task TheFilingPatch_OfEachKind_MakesThePinnedNumberOfReads(string move, int reads)
    {
        var (from, to) = Moves.Where(m => (string)m[0] == move).Select(m => ((Guid)m[1], (Guid)m[2])).Single();
        var filing = new Filing(from);

        await filing.ChangeToAsync(to, asTheRoute: true);

        filing.Reads.Count.Should().Be(reads, move);
    }

    /// <summary>Task 166 (uac-r2 B3): the caller's client asks a table's schema once; every other read of theirs, their rights
    /// on a record included, is made each time.</summary>
    [Fact]
    public async Task TheFilingPatch_AsksTheCallersSchemaReadsOnce_AndEveryOtherReadOfTheirsEachTime()
    {
        var before = new Filing(OldMatter);
        var after = new Filing(OldMatter);

        // The pane's own body: the matter, and the record pair that names it.
        Status(await before.ChangeWithItsPairToAsync(NewMatter, asTheRoute: false)).Should().Be(StatusCodes.Status204NoContent);
        Status(await after.ChangeWithItsPairToAsync(NewMatter, asTheRoute: true)).Should().Be(StatusCodes.Status204NoContent);

        static bool IsSchema(string path) => path.StartsWith("EntityDefinitions(", StringComparison.Ordinal);
        before.CallerReads.Where(IsSchema).Should().NotBeEmpty().And.Subject.Should().Contain(
            path => before.CallerReads.Count(p => p == path) > 1, "without it a schema question is repeated");
        after.CallerReads.Where(IsSchema).Should().OnlyHaveUniqueItems();
        after.CallerReads.Where(IsSchema).Should().BeEquivalentTo(before.CallerReads.Where(IsSchema).Distinct());
        after.CallerReads.Where(p => !IsSchema(p)).Should().Equal(before.CallerReads.Where(p => !IsSchema(p)));
    }

    /// <summary>
    /// The rarer places the request's cache reaches: the pinned total of each, and the total of a caller that passes no cache
    /// (more, so the place really is asked with it).
    /// </summary>
    [Theory]
    [InlineData("confirmed only", 58, 66)]
    [InlineData("unfiled", 97, 143)]
    [InlineData("without a thread", 104, 152)]
    [InlineData("to a matter with no default thread", 119, 172)]
    [InlineData("in a thread of its own", 111, 159)]
    public async Task TheFilingPatch_OnARarerPath_MakesThePinnedNumberOfReads(string path, int asTheRoute, int withoutTheCache)
    {
        async Task<Filing> ChangeAsync(bool route)
        {
            var filing = new Filing(OldMatter);
            var before = filing.ThreadHeld();
            var result = path switch
            {
                "confirmed only" => await filing.SuggestedWithAnUnfiledDocument().ConfirmAsync(route),
                "unfiled" => await filing.ChangeToAsync(null, route),
                "without a thread" => await filing.WithoutAThread().ChangeToAsync(NewMatter, route),
                "to a matter with no default thread" => await filing.WithNoDefaultThreadOf(NewMatter).ChangeToAsync(NewMatter, route),
                _ => await filing.InAThreadOfItsOwn().ChangeToAsync(NewMatter, route),
            };
            Status(result).Should().BeOneOf([StatusCodes.Status200OK, StatusCodes.Status204NoContent], path + ": " + Body(result));

            // Anti-vacuous: the path was really taken.
            switch (path)
            {
                case "confirmed only":
                    Held(filing.World.Row(Eml), "sprk_matter").Should().Be(OldMatter, "the document follows the confirmed email");
                    break;
                case "unfiled":
                    Held(filing.World.CommunicationRow, "sprk_regardingmatter").Should().BeNull();
                    break;
                case "in a thread of its own":
                    filing.ThreadHeld().Should().Be(Filing.OwnThread);
                    filing.AnchoredOwnThread.Should().BeTrue("the thread follows its email whole");
                    break;
                default:
                    filing.CreatedThread.Should().NotBeNull();
                    filing.ThreadHeld().Should().Be(filing.CreatedThread, "it left {0}", before);
                    break;
            }

            return filing;
        }

        var cached = await ChangeAsync(route: true);
        var plain = await ChangeAsync(route: false);

        (cached.Reads.Count, plain.Reads.Count).Should().Be((asTheRoute, withoutTheCache), path);
        SameWritesButTheMovedGrant(cached, plain, path);
    }

    /// <summary>
    /// Task 166 step 2: the document, shared with nobody, joins the email's family walk, so ONE write may move: the external team's
    /// grant on it (a grant, never a removal) is made there, last. Every other write is the same, in the same place.
    /// </summary>
    private static void SameWritesButTheMovedGrant(Filing after, Filing before, string because)
    {
        after.Writes.Where(w => !Filing.IsExternalGrantOnTheDocument(w)).Should().Equal(
            before.Writes.Where(w => !Filing.IsExternalGrantOnTheDocument(w)), "every other write is the same, in the same order ({0})", because);
        after.Writes.Order(StringComparer.Ordinal).Should().Equal(before.Writes.Order(StringComparer.Ordinal), because);
    }

    /// <summary>A confirm alone re-files the email's document, and its family walk is asked together too, only as the route.</summary>
    [Theory]
    [InlineData(true, ExternalTeamShareSynchronizer.MaxParallelProbes)]
    [InlineData(false, 1)]
    public async Task TheFilingPatch_ThatOnlyConfirms_WalksItsDocumentsFamilyTogether_OnlyAsTheRoute(bool asTheRoute, int asked)
    {
        var filing = new Filing(OldMatter).SuggestedWithAnUnfiledDocument();

        var rounds = await filing.WalkRoundsAsync(() => filing.ConfirmAsync(asTheRoute));

        rounds.Exists(r => r.Below.SetEquals([Eml])).Should().BeTrue("the document's family is walked");
        rounds.Max(r => r.Asked).Should().Be(asked);
    }

    /// <summary>A family that cannot be walked: the changed row itself is still decided through the request's cache.</summary>
    [Fact]
    public async Task TheFamilyThatCannotBeWalked_SyncsTheChangedRow_ThroughTheRequestsCache()
    {
        (await ReadsOfTheSecureTeamAsync(cached: false)).Should().BeGreaterThan(0);
        (await ReadsOfTheSecureTeamAsync(cached: true)).Should().Be(0, "the request has already asked");

        static async Task<int> ReadsOfTheSecureTeamAsync(bool cached)
        {
            var filing = new Filing(OldMatter);
            var cache = RecordOwnerLookupCache.ForRequest(new DefaultHttpContext());
            await filing.External.SyncRowsAsync([("sprk_communication", CommunicationId)], "test", CancellationToken.None, cache);
            filing.World.Shares.FailingQueriesOf("sprk_analysisoutput").FailingQueriesOf("sprk_communicationattachment");
            var asked = SecureTeamReads();

            await filing.External.SyncFamilyAsync("sprk_communication", CommunicationId, "test", CancellationToken.None,
                ownerLookups: cached ? cache : null);
            return SecureTeamReads() - asked;

            int SecureTeamReads() => filing.Reads.Count(Filing.IsSecureOwnerTeam);
        }
    }

    /// <summary>Both places the route's family walk asks one level's queries together: after the document's re-file (the mirror)
    /// and after the email's own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFilingPatch_AsksTheFamilyWalksOfTheDocumentAndOfTheEmailTogether_OnlyAsTheRoute(bool asTheRoute)
    {
        // Held by the external team, so the document keeps its own walk.
        var filing = new Filing(OldMatter);
        filing.World.ShareTable.Seed("sprk_document", Eml, DataversePrincipalRef.Team(Filing.ExternalTeam), Filing.ReadAndAppendTo);

        var rounds = await filing.WalkRoundsOfAsync(NewMatter, asTheRoute);

        var email = rounds.FindIndex(r => r.Below.SetEquals([CommunicationId]));
        var document = rounds.FindIndex(r => r.Below.SetEquals([Eml]));
        document.Should().BeGreaterThanOrEqualTo(0, "the document's family is walked");
        email.Should().BeGreaterThan(document, "the email's family is walked after its document's");
        if (asTheRoute)
        {
            rounds[document].Asked.Should().Be(ExternalTeamShareSynchronizer.MaxParallelProbes);
            rounds[email].Asked.Should().Be(ExternalTeamShareSynchronizer.MaxParallelProbes);
        }
        else
        {
            rounds.Should().OnlyContain(r => r.Asked == 1);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Step 2: one family walk (a removal never waits; no document is left without a walk)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ADocumentSharedWithNobody_WithNothingUnderIt_IsWalkedOnce_WithTheEmailsFamily()
    {
        var rounds = await new Filing(OldMatter).WalkRoundsOfAsync(NewMatter, asTheRoute: true);

        rounds.Should().NotContain(r => r.Below.SetEquals(new[] { Eml }), "its own walk is not made");
        rounds.Should().Contain(r => r.Below.SetEquals(new[] { CommunicationId, Eml }), "the email's walk starts from it too");
    }

    public static TheoryData<string> KeepsItsOwnWalk =>
        new("the external team holds it", "a person holds it", "a to-do is filed under it", "its shares cannot be read",
            "what is filed under it cannot be read");

    /// <summary>Any share on the document, anything filed under it, or either question unanswered: its family is walked where it
    /// was, before the email's thread and shares are touched, exactly as without the option.</summary>
    [Theory]
    [MemberData(nameof(KeepsItsOwnWalk))]
    public async Task ADocumentThatMayLoseAccess_IsWalkedWhereItIsRefiled(string because)
    {
        var rounds = await Prepared().WalkRoundsOfAsync(NewMatter, asTheRoute: true);
        rounds.Should().Contain(r => r.Below.SetEquals(new[] { Eml }), because);

        var (before, after) = (Prepared(), Prepared());
        Status(await before.ChangeToAsync(SecureMatter, asTheRoute: false)).Should().Be(StatusCodes.Status204NoContent, because);
        Status(await after.ChangeToAsync(SecureMatter, asTheRoute: true)).Should().Be(StatusCodes.Status204NoContent, because);
        after.Writes.Should().Equal(before.Writes, "every write, each removal included, keeps its place ({0})", because);
        if (because == "the external team holds it")
        {
            var removed = after.Writes.FindIndex(w => w.StartsWith("RevokeAccessAsync sprk_documents", StringComparison.Ordinal)
                && w.Contains(Filing.ExternalTeam.ToString(), StringComparison.Ordinal));
            removed.Should().BeGreaterThanOrEqualTo(0, "filed to a Secure record, the external team loses the document");
            removed.Should().BeLessThan(after.Writes.FindIndex(w => w.StartsWith("UpdateAsync sprk_communication ", StringComparison.Ordinal)),
                "before the email itself is moved on");
        }

        Filing Prepared()
        {
            var filing = new Filing(OldMatter);
            switch (because)
            {
                case "the external team holds it":
                    filing.World.ShareTable.Seed("sprk_document", Eml, DataversePrincipalRef.Team(Filing.ExternalTeam), Filing.ReadAndAppendTo);
                    break;
                case "a person holds it":
                    filing.World.ShareTable.Seed("sprk_document", Eml, DataversePrincipalRef.User(Filing.ColleagueOf[SecureMatter]), 1);
                    break;
                case "a to-do is filed under it":
                    filing.World.Stamps.Add("sprk_todo", Guid.Parse("16616616-0000-4000-8000-000000000051"),
                        ("sprk_regardingdocument", new EntityReference("sprk_document", Eml)));
                    break;
                case "its shares cannot be read":
                    filing.World.ShareTable.FailBatchReadsOf = "sprk_document";
                    break;
                default:
                    filing.World.Stamps.FailingQueriesOf("sprk_todo");
                    break;
            }

            return filing;
        }
    }

    /// <summary>A step that throws after the document was left for the email's walk, and before that walk: the document is walked
    /// all the same, and the failure is the caller's as before.</summary>
    [Fact]
    public async Task AFaultBeforeTheEmailsWalk_StillWalksTheDocument()
    {
        var filing = new Filing(OldMatter) { LogFault = "[CHILD-RECORD] updated" };
        // Once the document's shares have been read (it joined the later walk), the email's own re-stamp cannot finish, which is logged.
        filing.OnShareRead = () => filing.World.Stamps.FailingQueriesOf("sprk_todo");

        await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true))
            .Should().ThrowAsync<TimeoutException>();

        filing.Writes.Should().NotContain(w => w.StartsWith("UpdateAsync sprk_communication ", StringComparison.Ordinal),
            "the email's own step never ran");
        filing.Writes.Should().ContainSingle(w => Filing.IsExternalGrantOnTheDocument(w));
    }

    /// <summary>The request is cancelled after the document was left for the later walk: it is walked all the same.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("[CHILD-RECORD] updated")]
    public async Task ACancelledRequest_StillWalksTheWaitingDocument(string? alsoFailsAt)
    {
        using var request = new CancellationTokenSource();
        var filing = new Filing(OldMatter) { LogFault = alsoFailsAt, Aborted = request.Token };
        filing.OnShareRead = () =>
        {
            request.Cancel(); // the first share read is the document's: the re-stamp before it is done, every walk is still to come
            if (alsoFailsAt is not null)
                filing.World.Stamps.FailingQueriesOf("sprk_todo");
        };

        var asked = await Record.ExceptionAsync(() => filing.ChangeToAsync(NewMatter, asTheRoute: true));

        request.IsCancellationRequested.Should().BeTrue();
        (asked is null or TimeoutException or OperationCanceledException).Should().BeTrue("the failure, if any, is the request's own: {0}", asked);
        filing.Writes.Should().ContainSingle(w => Filing.IsExternalGrantOnTheDocument(w));
    }

    /// <summary>Two documents wait, the change fails, and then one document's shares cannot be read: the caller still gets the
    /// first failure, the log names the document, and the other document is walked.</summary>
    [Fact]
    public async Task ADocumentThatCannotBeRead_DoesNotHoldBackTheOthers()
    {
        var second = Guid.Parse("16616616-0000-4000-8000-000000000071");
        var filing = new Filing(OldMatter) { LogFault = "[CHILD-RECORD] updated" };
        filing.WithAttachments(second);
        filing.OnShareRead = () => filing.World.Stamps.FailingQueriesOf("sprk_event");
        filing.OnLogFault = () => filing.SharesThatCannotBeRead.Add(second);

        (await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true))
            .Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Be(FaultingLogger.Fault, "the first failure is the caller's");

        filing.Writes.Should().ContainSingle(w => Filing.IsExternalGrantOnTheDocument(w), "the other document is walked");
        filing.Writes.Should().NotContain(w => w.StartsWith($"GrantAccessAsync sprk_documents {second}", StringComparison.Ordinal));
        filing.ReconcilerLog.Should().Contain(l => l.Contains(second.ToString(), StringComparison.Ordinal) && l.Contains("Incomplete", StringComparison.Ordinal));
        filing.ReconcilerLog.Should().NotContain(l => l.Contains(SharesFault, StringComparison.Ordinal), "never the fault's own text");
    }

    private static readonly Guid[] Attachments =
    [
        Guid.Parse("16616616-0000-4000-8000-000000000071"), Guid.Parse("16616616-0000-4000-8000-000000000072"),
        Guid.Parse("16616616-0000-4000-8000-000000000073"),
    ];

    /// <summary>Every waiting document faults (a fault of the service, not of one row): after the shared walk two are tried on their
    /// own, and the rest are the share job's, named by number in the log.</summary>
    [Fact]
    public async Task WhenEveryDocumentFaults_TheWalkStopsAtTheSecond()
    {
        var filing = new Filing(OldMatter) { LogFault = "[CHILD-RECORD] updated" }.WithAttachments(Attachments);
        var before = 0;
        filing.OnShareRead = () => filing.World.Stamps.FailingQueriesOf("sprk_event");
        filing.OnLogFault = () =>
        {
            before = filing.ShareReads.Count;
            filing.SharesThatCannotBeRead.UnionWith([Eml, .. Attachments]);
        };

        await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true)).Should().ThrowAsync<TimeoutException>();

        filing.ShareReads.Skip(before).Should().HaveCount(3, "the four together, then two on their own");
        var line = filing.ReconcilerLog.Should()
            .ContainSingle(l => l.Contains("2 document(s) were not walked on their own", StringComparison.Ordinal)).Subject;
        line.Should().StartWith("Warning ");
        Guid[] documents = [Eml, .. Attachments];
        var walkedAlone = documents.Where(d => filing.ShareReads.Skip(before + 1).Any(r => r.Contains(d.ToString(), StringComparison.Ordinal)));
        documents.Where(d => line.Contains(d.ToString(), StringComparison.Ordinal))
            .Should().BeEquivalentTo(documents.Except(walkedAlone), "the line names the ones that were not walked");
    }

    /// <summary>The external team's unit cannot be read: no document's own fault, so none is walked again.</summary>
    [Fact]
    public async Task WhenAPrerequisiteCannotBeRead_NoDocumentIsWalkedOnItsOwn()
    {
        var filing = new Filing(OldMatter) { LogFault = "[CHILD-RECORD] updated" }.WithAttachments(Attachments);
        var before = 0;
        filing.OnShareRead = () => filing.World.Stamps.FailingQueriesOf("sprk_event");
        filing.OnLogFault = () =>
        {
            before = filing.Reads.Count(Filing.IsExternalTeamPreparation);
            filing.World.Shares.FailingQueriesOf("businessunit");
        };

        await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true)).Should().ThrowAsync<TimeoutException>();

        (filing.Reads.Count(Filing.IsExternalTeamPreparation) - before).Should().Be(1, "one walk asked, and none followed");
        filing.Writes.Should().NotContain(w => w.StartsWith("GrantAccessAsync sprk_documents", StringComparison.Ordinal));
        filing.ReconcilerLog.Should().ContainSingle(l => l.Contains("4 document(s) were not walked on their own", StringComparison.Ordinal));
    }

    /// <summary>The shared walk granted one document and failed to grant the other: the walks after it grant only the other.</summary>
    [Fact]
    public async Task AfterAWalkThatWroteSomeRows_OnlyTheMissingGrantIsMade()
    {
        var second = Attachments[0];
        var filing = new Filing(OldMatter) { LogFault = "[CHILD-RECORD] updated" }.WithAttachments(second);
        filing.OnShareRead = () => filing.World.Stamps.FailingQueriesOf("sprk_event");
        filing.FailsOnce = $"GrantAccessAsync sprk_documents {second}";

        await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true)).Should().ThrowAsync<TimeoutException>();

        filing.Writes.Should().ContainSingle(w => Filing.IsExternalGrantOnTheDocument(w), "it was granted by the first walk");
        filing.Writes.Count(w => w.StartsWith($"GrantAccessAsync sprk_documents {second}", StringComparison.Ordinal))
            .Should().Be(2, "the one that failed, and the one that made it");
        filing.Writes.Should().NotContain(w => w.StartsWith("RevokeAccessAsync sprk_documents", StringComparison.Ordinal)
            || w.StartsWith("ModifyAccessAsync sprk_documents", StringComparison.Ordinal));
    }

    /// <summary>The email holds a share to remove, and the first document that waited for its walk cannot be read. The email's
    /// removal is made, and the walk of the email, which that document faults too, does not use up the documents' bound.</summary>
    [Fact]
    public async Task AFaultingDocument_NeitherHoldsBackTheEmailsRemoval_NorTheOtherDocuments()
    {
        var filing = new Filing(OldMatter).WithAttachments(Attachments[0], Attachments[1]);
        Guid[] documents = [Eml, Attachments[0], Attachments[1]];
        filing.HiddenFromTheExternalTeam.Add(CommunicationId);
        filing.World.ShareTable.Seed(
            "sprk_communication", CommunicationId, DataversePrincipalRef.Team(Filing.ExternalTeam), Filing.ReadAndAppendTo);
        filing.OnShareRead = () =>
        {
            // Each document's own share read, which let it wait, is done: from here the first of them cannot be read.
            var asked = documents.Select(d => filing.ShareReads.FindIndex(r => r.Contains(d.ToString(), StringComparison.Ordinal))).ToArray();
            if (filing.SharesThatCannotBeRead.Count == 0 && asked.All(at => at >= 0))
                filing.SharesThatCannotBeRead.Add(documents[Array.IndexOf(asked, asked.Min())]);
        };

        await filing.ChangeToAsync(NewMatter, asTheRoute: true);

        filing.Writes.Should().ContainSingle(w => w.StartsWith($"RevokeAccessAsync sprk_communications {CommunicationId}", StringComparison.Ordinal)
            && w.Contains(Filing.ExternalTeam.ToString(), StringComparison.Ordinal));
        var unread = filing.SharesThatCannotBeRead.Should().ContainSingle().Subject;
        documents.Where(d => filing.Writes.Any(w => w.StartsWith($"GrantAccessAsync sprk_documents {d}", StringComparison.Ordinal)))
            .Should().BeEquivalentTo(documents.Where(d => d != unread));
    }

    /// <summary>A hundred versions under a waiting document fill the shared walk: what is filed under the email is still brought
    /// into line in the same change, its removal included.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManyRowsUnderAWaitingDocument_DoNotHoldBackARemovalUnderTheEmail(bool asTheRoute)
    {
        var filing = new Filing(OldMatter);
        var todo = Row(1);
        filing.World.Shares.Add("sprk_todo", todo, ("sprk_regardingcommunication", new EntityReference("sprk_communication", CommunicationId)));
        filing.SharedButHidden("sprk_todo", todo);
        for (var i = 0; i < ExternalTeamShareSynchronizer.MaxInlineFamilyRows; i++)
            filing.World.Shares.Add("sprk_fileversion", Row(1000 + i), ("sprk_document", new EntityReference("sprk_document", Eml)));

        Status(await filing.ChangeToAsync(NewMatter, asTheRoute)).Should().Be(StatusCodes.Status204NoContent);

        filing.IsStillShared("sprk_todo", todo).Should().BeFalse();
        filing.ReconcilerLog.Should().NotContain(l => l.Contains("RowFaulted", StringComparison.Ordinal), "a cap is not a fault");
    }

    /// <summary>A hundred participants of the email fill the shared walk: a version under each document that waited still loses the
    /// share it must lose. Each document's own walk is capped too, as before, and that uses up nothing of the bound after a fault.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManyRowsUnderTheEmail_DoNotHoldBackARemovalUnderAWaitingDocument(bool asTheRoute)
    {
        var filing = new Filing(OldMatter).WithAttachments(Attachments);
        Guid[] documents = [Eml, .. Attachments];
        var under = documents.Select((document, i) => (Document: document, Version: Row(2 + i))).ToArray();
        foreach (var (document, version) in under)
        {
            filing.World.Shares.Add("sprk_fileversion", version, ("sprk_document", new EntityReference("sprk_document", document)));
            filing.SharedButHidden("sprk_fileversion", version);
            for (var i = 0; i < ExternalTeamShareSynchronizer.MaxInlineFamilyRows; i++)
                filing.World.Shares.Add("sprk_fileversion", Guid.NewGuid(), ("sprk_document", new EntityReference("sprk_document", document)));
        }

        for (var i = 0; i < ExternalTeamShareSynchronizer.MaxInlineFamilyRows; i++)
        {
            filing.World.Shares.Add("sprk_communicationparticipant", Row(2000 + i),
                ("sprk_communication", new EntityReference("sprk_communication", CommunicationId)));
        }

        Status(await filing.ChangeToAsync(NewMatter, asTheRoute)).Should().Be(StatusCodes.Status204NoContent);

        under.Where(u => filing.IsStillShared("sprk_fileversion", u.Version)).Should().BeEmpty();
    }

    /// <summary>The Direct-message team is only partly configured, so a flagged user's share under each document is withheld. That is a
    /// setting, not a fault: every document is still walked on its own after the cap, and each loses the share it must lose.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWithheldShareUnderEachDocument_DoesNotStopTheRemovalsUnderTheOthers(bool asTheRoute)
    {
        var filing = new Filing(OldMatter) { DirectTeam = DirectMessageOwnerTeamIdentity.PartiallyConfiguredFor("Test") }
            .WithAttachments(Attachments);
        var flagged = Row(70);
        filing.World.Shares.Add("systemuser", flagged, ("sprk_isexternal", true));
        for (var i = 0; i < ExternalTeamShareSynchronizer.MaxInlineFamilyRows; i++)
        {
            filing.World.Shares.Add("sprk_communicationparticipant", Row(2000 + i),
                ("sprk_communication", new EntityReference("sprk_communication", CommunicationId)));
        }

        Guid[] documents = [Eml, .. Attachments];
        var under = documents.Select((document, i) => (Document: document, Withheld: Row(10 + i), ToRemove: Row(20 + i))).ToArray();
        foreach (var (document, withheld, toRemove) in under)
        {
            foreach (var version in new[] { withheld, toRemove })
                filing.World.Shares.Add("sprk_fileversion", version, ("sprk_document", new EntityReference("sprk_document", document)));
            filing.World.ShareTable.Seed("sprk_fileversion", withheld, DataversePrincipalRef.User(flagged), 1);
            filing.HiddenFromTheExternalTeam.Add(withheld);
            filing.SharedButHidden("sprk_fileversion", toRemove);
        }

        Status(await filing.ChangeToAsync(NewMatter, asTheRoute)).Should().Be(StatusCodes.Status204NoContent);

        under.Where(u => filing.IsStillShared("sprk_fileversion", u.ToRemove)).Should().BeEmpty();
        under.Where(u => filing.World.ShareTable.MaskOf("sprk_fileversion", u.Withheld, DataversePrincipalRef.User(flagged)) is not > 0)
            .Should().BeEmpty("those revokes are withheld, as before");
        filing.ReconcilerLog.Should().NotContain(l => l.Contains("were not walked on their own", StringComparison.Ordinal));
    }

    /// <summary>A table under the documents cannot be read, so no walk can tell what is under any of them: that counts as a fault too.</summary>
    [Fact]
    public async Task ADocumentWhoseFamilyCannotBeRead_CountsTowardTheBound()
    {
        var filing = new Filing(OldMatter).WithAttachments(Attachments);
        filing.OnShareRead = () => filing.World.Shares.FailingQueriesOf("sprk_agreement");

        await filing.ChangeToAsync(NewMatter, asTheRoute: true);

        filing.ReconcilerLog.Should().ContainSingle(l =>
            l.Contains("document(s) were not walked on their own after RowFaulted", StringComparison.Ordinal));
    }

    /// <summary>A walk that is capped AND faults counts as a fault: two such documents still end the walking.</summary>
    [Fact]
    public async Task ADocumentWhoseWalkIsCappedAndFaults_CountsTowardTheBound()
    {
        var filing = new Filing(OldMatter).WithAttachments(Attachments);
        Guid[] documents = [Eml, .. Attachments];
        foreach (var document in documents)
        {
            for (var i = 0; i < ExternalTeamShareSynchronizer.MaxInlineFamilyRows; i++)
            {
                var version = Guid.NewGuid();
                filing.World.Shares.Add("sprk_fileversion", version, ("sprk_document", new EntityReference("sprk_document", document)));
                filing.SharesThatCannotBeRead.Add(version);
            }
        }

        await filing.ChangeToAsync(NewMatter, asTheRoute: true);

        filing.ReconcilerLog.Should().ContainSingle(l =>
            l.Contains("2 document(s) were not walked on their own after RowFaulted", StringComparison.Ordinal));
    }

    /// <summary>Known limit (uac-r2): a table under the document stops answering after the document's own step. The removal under it
    /// is not made in the change; a Warning names the document, and the share job's walk of it removes the share.</summary>
    [Fact]
    public async Task AFaultAfterTheDocumentsStep_LeavesARemovalUnderIt_ToTheShareJob_AndSaysSo()
    {
        var filing = new Filing(OldMatter);
        var version = Row(3);
        filing.World.Shares.Add("sprk_fileversion", version, ("sprk_document", new EntityReference("sprk_document", Eml)));
        filing.SharedButHidden("sprk_fileversion", version);
        filing.OnShareRead = () => filing.World.Shares.FailingQueriesOf("sprk_agreement");

        await filing.ChangeToAsync(NewMatter, asTheRoute: true);

        filing.IsStillShared("sprk_fileversion", version).Should().BeTrue("the limit: the change could not walk what is under the document");
        filing.ReconcilerLog.Should().Contain(l => l.StartsWith("Warning ", StringComparison.Ordinal)
            && l.Contains(Eml.ToString(), StringComparison.Ordinal) && l.Contains("the two-minute share job finishes them", StringComparison.Ordinal));

        filing.OnShareRead = null;
        filing.World.Shares.ClearQueryFaults();
        await filing.WalkAsTheShareJobAsync("sprk_document", Eml);
        filing.IsStillShared("sprk_fileversion", version).Should().BeFalse();
    }

    /// <summary>The email's removal fails once in the shared walk: the email is walked again on its own, and the share is gone.</summary>
    [Fact]
    public async Task TheEmailsFailedRemoval_IsMadeByItsOwnWalk()
    {
        var filing = new Filing(OldMatter).WithAttachments(Attachments);
        filing.SharedButHidden("sprk_communication", CommunicationId);
        filing.FailsOnce = $"RevokeAccessAsync sprk_communications {CommunicationId}";

        await filing.ChangeToAsync(NewMatter, asTheRoute: true);

        filing.FailsOnce.Should().BeNull("the first removal failed");
        filing.IsStillShared("sprk_communication", CommunicationId).Should().BeFalse();
    }

    /// <summary>A document whose shares cannot be read may hold one that must come off: it never waits for the email's walk.</summary>
    [Fact]
    public async Task ADocumentWhoseSharesCannotBeRead_NeverJoinsTheEmailsWalk()
    {
        var filing = new Filing(OldMatter);
        filing.World.ShareTable.FailBatchReadsOf = "sprk_document";

        var rounds = await filing.WalkRoundsOfAsync(NewMatter, asTheRoute: true);

        rounds.Should().NotContain(r => r.Below.SetEquals(new[] { CommunicationId, Eml }));
    }

    [Fact]
    public void ADocumentThatIsFiledTwice_WaitsOnce()
    {
        var waiting = new DeferredFamilyWalks();
        waiting.Add("sprk_document", Eml);
        waiting.Add("sprk_document", Eml);

        waiting.TakeAll().Should().Equal(("sprk_document", Eml));
        waiting.TakeAll().Should().BeEmpty();
    }

    /// <summary>The check that a change may leave a Secure record goes over the same rows more than once and keeps the ones it found.
    /// A row that was missing is not kept: each pass over the email's own former filing asks for it again.</summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_regardingmatter")]
    [InlineData("sprk_invoice", "sprk_regardinginvoice")]
    public async Task TheExitCheck_AsksAgainForARowThatWasMissing(string table, string column)
    {
        var missing = Row(77);
        var filing = new Filing(OldMatter);
        filing.World.Directory.Write("sprk_communication", CommunicationId, new() { [column] = new EntityReference(table, missing) });

        Status(await filing.ChangeToWithoutAnInvoiceAsync(NewMatter)).Should().Be(StatusCodes.Status204NoContent);

        filing.ResolverReads.Count(r => r.StartsWith($"{table} where {table}id Equal {missing}", StringComparison.Ordinal))
            .Should().Be(2, "once for all that files the email, once for the email's own lookups");
    }

    /// <summary>The email stays under an invoice of a Secure matter while a project is taken off it. The check reads what files the
    /// invoice once and uses it on both sides, so the Secure matter is still above the email: nobody's right to leave it is asked.</summary>
    [Fact]
    public async Task TheExitCheck_KeepsWhatFilesTheInvoice_AndDoesNotAskWhoMayLeaveASecureMatterThatStays()
    {
        var invoice = Row(78);
        var filing = new Filing(SecureMatter).UnderAnInvoiceAndAProject(invoice, SecureMatter);

        Status(await filing.TakeOffTheProjectAsync()).Should().Be(StatusCodes.Status204NoContent);

        filing.CallerReads.Should().NotContain(r => r.Contains(SecureMatter.ToString(), StringComparison.OrdinalIgnoreCase),
            "nobody's right on the Secure matter is asked");
    }

    /// <summary>What the later walk saves for an ordinary email with five attachments: each of its six documents had a walk of its
    /// own, and the email's went over them again.</summary>
    [Fact]
    public async Task TheFilingPatch_OfAnEmailWithFiveAttachments_WalksOnce()
    {
        (await Of(asTheRoute: false)).Should().Be((7, 449));
        (await Of(asTheRoute: true)).Should().Be((1, 243));

        static async Task<(int Walks, int Reads)> Of(bool asTheRoute)
        {
            var filing = new Filing(OldMatter).WithAttachments([.. Attachments, Row(8), Row(9)]);
            await filing.ChangeToAsync(NewMatter, asTheRoute);
            return (filing.Reads.Count(r => r == "businessunit where name Equal External Collaborators"), filing.Reads.Count);
        }
    }

    private static Guid Row(int n) => Guid.Parse($"16616616-0000-4000-9000-{n:D12}");

    private const string SharesFault = "Test: this document's shares could not be read.";

    /// <summary>A confirm alone moves no parent of the email, so no walk of the email's family follows: the document it files is
    /// walked at the end of the change.</summary>
    [Fact]
    public async Task AConfirmAlone_WalksTheDocumentItFiles()
    {
        var (before, after) = (new Filing(OldMatter).SuggestedWithAnUnfiledDocument(), new Filing(OldMatter).SuggestedWithAnUnfiledDocument());

        await before.ConfirmAsync(asTheRoute: false);
        await after.ConfirmAsync(asTheRoute: true);

        after.Writes.Should().Equal(before.Writes);
        after.Writes.Should().ContainSingle(w => Filing.IsExternalGrantOnTheDocument(w));
    }

    [Fact]
    public async Task WithTheExternalTeamStepOff_TheRouteReadsNoShareForIt()
    {
        var (before, after) = (new Filing(OldMatter, externalTeamWrites: false), new Filing(OldMatter, externalTeamWrites: false));

        await before.ChangeToAsync(NewMatter, asTheRoute: false);
        await after.ChangeToAsync(NewMatter, asTheRoute: true);

        after.ShareReads.Should().Equal(before.ShareReads, "there is no walk to save");
    }

    /// <summary>An empty re-stamp report also means "nothing was read": only one that went through the document's child tables
    /// says that nothing is filed under it.</summary>
    [Fact]
    public async Task TheRestampSaysNothingIsUnderTheDocument_OnlyWhenItLooked()
    {
        var filing = new Filing(OldMatter);

        (await filing.World.Restamper.AfterWriteAsync("sprk_document", Eml, ["sprk_matter"]))
            .FoundNothingUnder("sprk_document", Eml).Should().BeTrue();
        var notLooked = await filing.World.Restamper.AfterWriteAsync("sprk_document", Eml, ["sprk_relatedorganization"]);
        (notLooked.Complete, notLooked.Examined).Should().Be((true, 0));
        notLooked.FoundNothingUnder("sprk_document", Eml).Should().BeFalse();
        filing.World.Stamps.FailingQueriesOf("sprk_todo");
        (await filing.World.Restamper.AfterWriteAsync("sprk_document", Eml, ["sprk_matter"]))
            .FoundNothingUnder("sprk_document", Eml).Should().BeFalse("one table could not be read");
    }

    /// <summary>A pass's cache keeps "not found" and "is this email filed", which the filing change must never read from an earlier
    /// answer: every place that takes the cache refuses it, before a read or a write.</summary>
    [Fact]
    public async Task APassesCache_IsRefusedWhereverTheFilingChangeTakesOne_AndNothingIsReadOrWritten()
    {
        var pass = new RecordOwnerLookupCache();
        var filing = new Filing(OldMatter);
        var places = new Dictionary<string, Func<Task>>
        {
            ["the route's handler"] = () => filing.ChangeToAsync(NewMatter, asTheRoute: true, pass),
            ["the reparent"] = () => Task.FromResult(new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(),
                LookupCache = pass,
            }),
        };
        foreach (var (place, ask) in filing.PlacesThatTakeTheCache(pass))
            places[place] = ask;

        foreach (var (place, ask) in places)
            (await ask.Should().ThrowAsync<ArgumentException>(place)).Which.Message.Should().Contain("never a pass's");
        filing.Reads.Should().BeEmpty();
        filing.Writes.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Only a found answer is kept
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TheFilingPatch_WhenTheUnitsDefaultTeamWasMissing_IsRefusedAndAsksAgainOverTheSameCache()
    {
        var filing = new Filing(OldMatter);
        var cache = RecordOwnerLookupCache.ForRequest(new DefaultHttpContext())!;
        filing.Instead = q => Filing.IsDefaultTeamOfTheMattersUnit(Filing.Render(q)) ? Task.FromResult(new EntityCollection()) : null;

        var refused = await filing.ChangeToAsync(NewMatter, asTheRoute: true, cache);

        Status(refused).Should().Be(StatusCodes.Status409Conflict, Body(refused));
        filing.Writes.Should().BeEmpty();
        filing.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().BeGreaterThan(0);

        filing.Instead = null;
        var asked = filing.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit);
        var filed = await filing.ChangeToAsync(NewMatter, asTheRoute: true, cache);

        Status(filed).Should().Be(StatusCodes.Status204NoContent, Body(filed));
        filing.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().Be(asked + 1, "the refusal was not kept; the found team is");
    }

    [Fact]
    public async Task TheFilingPatch_WhenTheSecureUnitIsNotFound_AsksForItEveryTime()
    {
        // An environment without the Secure Record unit: "not found" is never kept, so each step asks again, as without the cache.
        var before = new Filing(OldMatter) { Instead = NoSecureUnit };
        var after = new Filing(OldMatter) { Instead = NoSecureUnit };
        before.World.Shares.Remove("businessunit", SecureChildShareWorld.SecureBu);
        after.World.Shares.Remove("businessunit", SecureChildShareWorld.SecureBu);

        Status(await before.ChangeToAsync(NewMatter, asTheRoute: false)).Should().Be(StatusCodes.Status204NoContent);
        Status(await after.ChangeToAsync(NewMatter, asTheRoute: true)).Should().Be(StatusCodes.Status204NoContent);

        after.Reads.Count(Filing.IsSecureUnitByName).Should().Be(before.Reads.Count(Filing.IsSecureUnitByName) - 1,
            "the document's own family walk, which asks once, is not made; every other step asks again").And.BeGreaterThan(1);

        static Task<EntityCollection>? NoSecureUnit(QueryExpression q) =>
            Filing.IsSecureUnitByName(Filing.Render(q)) ? Task.FromResult(new EntityCollection()) : null;
    }

    [Fact]
    public async Task TheFilingPatch_WhenTheSecureUnitCouldNotBeRead_WritesNothingAndAsksAgainOverTheSameCache()
    {
        var filing = new Filing(OldMatter);
        var cache = RecordOwnerLookupCache.ForRequest(new DefaultHttpContext())!;
        filing.Instead = q => Filing.IsSecureUnitByName(Filing.Render(q))
            ? Task.FromException<EntityCollection>(new TimeoutException("Test: the business unit could not be read."))
            : null;

        await FluentActions.Awaiting(() => filing.ChangeToAsync(NewMatter, asTheRoute: true, cache))
            .Should().ThrowAsync<TimeoutException>();
        filing.Writes.Should().BeEmpty();

        filing.Instead = null;
        var asked = filing.Reads.Count(Filing.IsSecureUnitByName);
        var filed = await filing.ChangeToAsync(NewMatter, asTheRoute: true, cache);

        Status(filed).Should().Be(StatusCodes.Status204NoContent, Body(filed));
        var clean = new Filing(OldMatter);
        await clean.ChangeToAsync(NewMatter, asTheRoute: true);
        (filing.Reads.Count(Filing.IsSecureUnitByName) - asked).Should().Be(
            clean.Reads.Count(Filing.IsSecureUnitByName), "the fault was not kept: the change asks exactly as one over a new cache");
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    /// <summary>
    /// One email with one document (its .eml), filed to one matter and in that matter's default thread, and everything the filing
    /// route composes in the host. Every Dataverse read and write of the re-file is recorded.
    /// </summary>
    private sealed class Filing
    {
        public static readonly Guid SecondSecureMatter = Guid.Parse("16616616-0000-4000-8000-000000000001");
        private static readonly Guid ExternalBu = Guid.Parse("16616616-0000-4000-8000-000000000011");
        public static readonly Guid ExternalTeam = Guid.Parse("16616616-0000-4000-8000-000000000012");
        private static readonly Guid SecureColleague = Guid.Parse("16616616-0000-4000-8000-000000000021");
        private static readonly Guid SecondSecureColleague = Guid.Parse("16616616-0000-4000-8000-000000000022");
        private static readonly Guid RecordMember = Guid.Parse("16616616-0000-4000-8000-000000000023");

        /// <summary>Each matter's default record thread.</summary>
        public static readonly IReadOnlyDictionary<Guid, Guid> ThreadOf = new Dictionary<Guid, Guid>
        {
            [OldMatter] = Guid.Parse("16616616-0000-4000-8000-000000000031"),
            [NewMatter] = Guid.Parse("16616616-0000-4000-8000-000000000032"),
            [SecureMatter] = Guid.Parse("16616616-0000-4000-8000-000000000033"),
            [SecondSecureMatter] = Guid.Parse("16616616-0000-4000-8000-000000000034"),
        };

        /// <summary>The external team's level on a row: Read and AppendTo.</summary>
        public const int ReadAndAppendTo = 17;

        /// <summary>The Collaborate level's mask, which a Secure record's sharees are mirrored with.</summary>
        private const int Collaborate = 262167;

        /// <summary>Each Secure matter's one sharee.</summary>
        public static readonly IReadOnlyDictionary<Guid, Guid> ColleagueOf = new Dictionary<Guid, Guid>
        {
            [SecureMatter] = SecureColleague,
            [SecondSecureMatter] = SecondSecureColleague,
        };

        private static readonly Guid[] SecureMatters = [SecureMatter, SecondSecureMatter];

        private readonly SecureChildOwnershipAiToolTests.ScriptedUserClient _user = new(OwnershipDirectory.CallerUserId);
        private readonly List<string> _calls = new();
        private readonly IGenericEntityService _appOnly;
        private readonly RecordOwnershipResolver _resolver;
        private readonly SecureChildReconciler _children;
        private readonly ExternalTeamShareSynchronizer _external;
        private readonly ThreadResolver _threads;
        private readonly ServiceProvider _scopes;
        private readonly List<(QueryExpression Query, TaskCompletionSource<EntityCollection> Answer)> _walking = new();
        private bool _holdWalks;

        public EmailFilingMirrorWorld World { get; } = new(KnownColleagues());


        /// <summary>Every write the re-file made to Dataverse and to the share store, in order, rendered.</summary>
        public List<string> Writes { get; } = new();

        /// <summary>Every Dataverse read of the re-file, rendered: the resolver's, the mirror's and the thread resolver's
        /// (<c>_calls</c>), the reconciler's, the synchronizer's and the external-team engine's (<c>Shares</c>) and the
        /// restamper's (<c>Stamps</c>).</summary>
        public IReadOnlyList<string> Reads =>
        [
            .. _calls,
            .. World.Shares.Queries.Select(Render),
            .. Enumerable.Repeat("row (reconciler)", World.Shares.RowReads),
            .. World.Stamps.Queries.Select(Render),
            .. Enumerable.Repeat("row (restamper)", World.Stamps.RowReads),
        ];

        /// <summary>The reads of the resolver, the mirror and the thread resolver alone.</summary>
        public IReadOnlyList<string> ResolverReads => _calls;

        /// <summary>The strict reads of the share store, in order.</summary>
        public List<string> ShareReads { get; } = new();

        /// <summary>A test's own answer to a business-unit or team question of the resolver, in place of the directory's (null:
        /// the directory answers).</summary>
        public Func<QueryExpression, Task<EntityCollection>?>? Instead { get; set; }

        /// <summary>The reads made as the caller, in order.</summary>
        public List<string> CallerReads { get; } = new();

        /// <summary>Run when the re-file reads shares strictly.</summary>
        public Action? OnShareRead { get; set; }

        /// <summary>Run just before that logger throws.</summary>
        public Action? OnLogFault { get; set; }

        /// <summary>The request's own token.</summary>
        public CancellationToken Aborted { get; init; }

        /// <summary>What the Direct-message owner team's lookup answers.</summary>
        public DirectMessageOwnerTeamIdentity DirectTeam { get; init; } = new(Guid.NewGuid(), Guid.NewGuid(), null, null);

        /// <summary>A share question that includes one of these records faults.</summary>
        public HashSet<Guid> SharesThatCannotBeRead { get; } = new();

        /// <summary>The first share write that starts with this faults, once.</summary>
        public string? FailsOnce { get; set; }

        /// <summary>Rows the external visibility decision hides, wherever they are filed.</summary>
        public HashSet<Guid> HiddenFromTheExternalTeam { get; } = new();

        /// <summary>What the reconciler logged, each line after its level, without the exceptions it attached.</summary>
        public List<string> ReconcilerLog { get; } = new();

        /// <summary>A warning with this text faults the route's logger: a step that throws there.</summary>
        public string? LogFault { get; init; }

        public int ReadsOf(string table) => Reads.Count(r => r.StartsWith(table + " where", StringComparison.Ordinal));

        public static bool IsExternalGrantOnTheDocument(string write) =>
            write.StartsWith($"GrantAccessAsync sprk_documents {Eml}", StringComparison.Ordinal)
            && write.Contains(ExternalTeam.ToString(), StringComparison.Ordinal);

        /// <summary>What the external step asks once per pass before it decides: its unit, the top unit and its team.</summary>
        public static bool IsExternalTeamPreparation(string read) =>
            read is "businessunit where name Equal External Collaborators" or "businessunit where parentbusinessunitid Null "
            || read.StartsWith($"team where businessunitid Equal {ExternalBu}", StringComparison.Ordinal);

        // The questions a request's cache keeps an answer to, as Render spells them.
        public static bool IsSecureUnitByName(string read) =>
            read == $"businessunit where name Equal {OwnershipDirectory.SecureBuName}";

        public static bool IsSecureOwnerTeam(string read) =>
            read.StartsWith($"team where businessunitid Equal {OwnershipDirectory.SecureBu} and name Equal", StringComparison.Ordinal);

        public static bool IsDefaultTeamOfTheMattersUnit(string read) =>
            read.StartsWith($"team where businessunitid Equal {OwnershipDirectory.ChildBu} and isdefault Equal True", StringComparison.Ordinal);

        public static bool IsKeptQuestion(string read) =>
            IsSecureUnitByName(read) || IsSecureOwnerTeam(read) || IsDefaultTeamOfTheMattersUnit(read);

        public Filing(Guid filedTo, bool externalTeamWrites = true)
        {
            var secure = SecureMatters.Contains(filedTo);
            var (bu, team) = secure
                ? (OwnershipDirectory.SecureBu, OwnershipDirectory.SecureNamedTeam)
                : (OwnershipDirectory.ChildBu, OwnershipDirectory.ChildTeam);

            // The records and their default threads.
            World.Directory.WithSecureRoot("sprk_matter", SecondSecureMatter);
            World.Shares.SecureRoot("sprk_matter", SecondSecureMatter);
            World.Shares.Add("businessunit", OwnershipDirectory.ChildBu, ("name", "Spaarke Business Unit 2"),
                ("parentbusinessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)));
            World.Shares.Team(OwnershipDirectory.ChildTeam, OwnershipDirectory.ChildBu, "Spaarke Business Unit 2", isDefault: true, teamType: 0);
            foreach (var matter in new[] { OldMatter, NewMatter })
            {
                World.Shares.OrdinaryRoot("sprk_matter", matter);
                World.Shares.MoveOwner("sprk_matter", matter, DataversePrincipalRef.Team(OwnershipDirectory.ChildTeam));
            }

            foreach (var (matter, thread) in ThreadOf)
            {
                var isolated = SecureMatters.Contains(matter);
                World.Stamps.Add("sprk_matter", matter, ("sprk_accesspermission", new OptionSetValue(Standard)));
                var threadOwner = isolated ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.ChildTeam;
                var columns = new Dictionary<string, object>
                {
                    ["sprk_regardingmatter"] = MatterRef(matter),
                    ["sprk_regardingrecordid"] = matter.ToString(),
                    ["sprk_threadtype"] = new OptionSetValue(100000000),
                    ["sprk_privacystate"] = new OptionSetValue(100000000),
                    ["sprk_isdefaultthread"] = true,
                    ["statecode"] = new OptionSetValue(0),
                };
                World.Directory.WithRecord(
                    "sprk_communicationthread", thread, isolated ? OwnershipDirectory.SecureBu : OwnershipDirectory.ChildBu,
                    owningTeam: threadOwner, extra: columns);
                World.Shares.Add("sprk_communicationthread", thread,
                    [.. columns.Select(c => (c.Key, c.Value)), ("owningteam", new EntityReference("team", threadOwner))]);
                World.Stamps.Add("sprk_communicationthread", thread, ("sprk_regardingmatter", MatterRef(matter)));
            }

            // The email, its one document, and where they are now.
            World.EmailCommunication(
                ("sprk_regardingmatter", MatterRef(filedTo)),
                (ThreadResolver.ThreadLookupOnCommunication, new EntityReference("sprk_communicationthread", ThreadOf[filedTo])));
            World.EmlArchive(("sprk_matter", MatterRef(filedTo)));
            foreach (var (table, id) in new[] { ("sprk_communication", CommunicationId), ("sprk_document", Eml) })
            {
                World.Directory.Write(table, id, new() { ["ownerid"] = new EntityReference("team", team) });
                World.Directory.Row(table, id)["owningbusinessunit"] = new EntityReference("businessunit", bu);
                World.Shares.Set(table, id, "owningteam", new EntityReference("team", team));
                if (filedTo == SecureMatter)
                    World.ShareTable.Seed(table, id, DataversePrincipalRef.User(SecureColleague), Collaborate);
            }

            World.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(SecureColleague), Collaborate);
            World.ShareTable.Seed("sprk_matter", SecondSecureMatter, DataversePrincipalRef.User(SecondSecureColleague), Collaborate);

            foreach (var colleague in new[] { SecureColleague, SecondSecureColleague, RecordMember })
            {
                World.Shares.Add("systemuser", colleague,
                    ("businessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)), ("sprk_isexternal", false));
            }

            // The External Collaborators unit: the reconciler's external-team step has something to share with.
            World.Shares.Add("businessunit", ExternalBu, ("name", "External Collaborators"),
                ("parentbusinessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)));
            World.Shares.Team(ExternalTeam, ExternalBu, "External Collaborators", isDefault: true, teamType: 0);

            // The caller: may leave a Secure record; an accepted PATCH is on the row for every module that reads it next.
            _user.OwningTeamOf[CommunicationId] = team;
            _user.OnGet = CallerReads.Add;
            foreach (var matter in SecureMatters)
                _user.FullAccessOn.Add(matter);
            _user.OnPatch = (path, body) =>
            {
                Writes.Add($"PATCH {path} {body}");
                World.Directory.ApplyPatch(path, body);
                var held = World.CommunicationRow.GetAttributeValue<EntityReference>("sprk_regardingmatter");
                World.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", held);
                World.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", held);
            };

            // ── The composition, as the host makes it ──
            World.AppOnly.AnsweringTheGuardFrom(q => World.Directory.Answer(q));
            World.AppOnly
                .Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "sprk_communicationthread"
                        && q.Criteria.Conditions.All(c => c.AttributeName != "sprk_communicationthreadid")),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => DefaultThreadOf(query));
            World.AppOnly
                .Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "businessunit" || q.EntityName == "team"), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                    Instead?.Invoke(query) ?? Task.FromResult(World.Directory.Answer(query)));
            // One Dataverse: the thread the thread resolver moves the email to is on the row the reconciler reads next.
            World.AppOnly
                .Setup(e => e.UpdateAsync(
                    "sprk_communication", CommunicationId,
                    It.Is<Dictionary<string, object>>(f => f.ContainsKey(ThreadResolver.ThreadLookupOnCommunication)), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    World.Directory.Update(table, id, fields);
                    World.Shares.Set(table, id, ThreadResolver.ThreadLookupOnCommunication, fields[ThreadResolver.ThreadLookupOnCommunication]);
                    return Task.CompletedTask;
                });
            AnswerThreadWrites();
            _appOnly = Recorder<IGenericEntityService>.Over(World.AppOnly.Object, Record);
            var shareStore = Recorder<IDataverseRecordShareService>.Over(World.ShareTable, RecordShare);
            World.Shares.Sequence = () => { Writes.Add("owner write by the reconciler"); return Writes.Count; };

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SecureRecord:BusinessUnitName"] = OwnershipDirectory.SecureBuName,
                ["SecureRecord:OwnerTeamName"] = OwnershipDirectory.SecureOwnerTeamName,
                ["TENANT_ID"] = "00000000-0000-4000-8000-0000000000aa",
                [ExternalTeamShareSynchronizer.WritesEnabledConfigKey] = externalTeamWrites ? "true" : "false",
            }).Build();
            RecordOwnershipResolver? resolver = null;
            SecureChildReconciler? children = null;
            _scopes = new ServiceCollection()
                .AddScoped(_ => new EmailDocumentFilingMirror(
                    resolver!, World.Restamper, children!, _appOnly, World.MirrorLog, World.Indexing.Object,
                    SecureChildShareWorld.SynchronizerOver(() => World.Shares, World.ShareTable, KnownColleagues())))
                .BuildServiceProvider();
            var scopes = _scopes.GetRequiredService<IServiceScopeFactory>();
            resolver = new RecordOwnershipResolver(_appOnly, configuration, NullLogger<RecordOwnershipResolver>.Instance, scopes: scopes);
            _resolver = resolver;

            // The family walk's queries (no column, one Or of lookups), which a test may hold to see how many are asked together.
            var walked = SecureChildShareWorld.EntitiesOver(() => World.Shares);
            walked
                .Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => _holdWalks && q.ColumnSet.Columns.Count == 0 && !q.ColumnSet.AllColumns
                        && q.Criteria.Conditions.Count == 0 && q.Criteria.Filters.Count == 1),
                    It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    var answer = new TaskCompletionSource<EntityCollection>();
                    _walking.Add((query, answer));
                    return answer.Task;
                });
            var external = _external = new ExternalTeamShareSynchronizer(
                walked.Object, shareStore, DecideAsync, configuration,
                NullLogger<ExternalTeamShareSynchronizer>.Instance, ownership: resolver)
            {
                DirectTeamIdentity = _ => Task.FromResult(DirectTeam),
            };
            children = SecureChildShareWorld.ReconcilerOver(
                () => World.Shares, shareStore, null!, threads: _threads = Threads(shareStore), externalTeam: external, configuration: configuration,
                noAccessGuard: KnownColleagues(), logger: new ListLogger(ReconcilerLog));
            _children = children;
        }

        /// <summary><paramref name="asTheRoute"/>: with the request's configuration cache and the family walk's parallel probes, as
        /// the mapped route passes them; else as an in-process caller that passes neither. A test that asks the same instance twice
        /// gives it in <paramref name="cache"/>.</summary>
        public Task<IResult> ChangeToAsync(Guid? matter, bool asTheRoute, RecordOwnerLookupCache? cache = null) =>
            PatchAsync(
                new() { ["sprk_RegardingMatter@odata.bind"] = matter is { } to ? $"/sprk_matters({to:D})" : null }, asTheRoute, cache);

        /// <summary>The change, taking the email off any invoice too.</summary>
        public Task<IResult> ChangeToWithoutAnInvoiceAsync(Guid matter) =>
            PatchAsync(
                new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({matter:D})", ["sprk_RegardingInvoice@odata.bind"] = null },
                asTheRoute: true);

        /// <summary>Files the email under an invoice of <paramref name="matter"/> and an ordinary project, in place of the matter
        /// itself. The caller may not leave a Secure record.</summary>
        public Filing UnderAnInvoiceAndAProject(Guid invoice, Guid matter)
        {
            World.Directory.WithRecord("sprk_invoice", invoice, OwnershipDirectory.SecureBu, owningTeam: OwnershipDirectory.SecureNamedTeam,
                extra: new() { ["sprk_matter"] = MatterRef(matter) });
            World.Shares.Add("sprk_invoice", invoice, ("sprk_matter", MatterRef(matter)),
                ("owningteam", new EntityReference("team", OwnershipDirectory.SecureNamedTeam)));
            var filedUnder = new Dictionary<string, object?>
            {
                ["sprk_regardingmatter"] = null,
                ["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", invoice),
                ["sprk_regardingproject"] = EmailFilingMirrorWorld.ProjectRef(EmailFilingMirrorWorld.Project),
            };
            World.Directory.Write("sprk_communication", CommunicationId, filedUnder);
            foreach (var (column, value) in filedUnder)
                World.Shares.Set("sprk_communication", CommunicationId, column, value);
            _user.FullAccessOn.Clear();
            return this;
        }

        public Task<IResult> TakeOffTheProjectAsync() =>
            PatchAsync(new() { ["sprk_RegardingProject@odata.bind"] = null }, asTheRoute: true);

        /// <summary>The change as the pane sends it: the matter with the record pair (its type and id) that names it.</summary>
        public Task<IResult> ChangeWithItsPairToAsync(Guid matter, bool asTheRoute)
        {
            var type = Guid.Parse("16616616-0000-4000-8000-000000000061");
            _user.RecordTypes[type] = "sprk_matter";
            return PatchAsync(
                new()
                {
                    ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({matter:D})",
                    ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({type:D})",
                    ["sprk_regardingrecordid"] = matter.ToString("D"),
                },
                asTheRoute);
        }

        /// <summary>The status-only body of the route: the email's filing is confirmed.</summary>
        public Task<IResult> ConfirmAsync(bool asTheRoute) =>
            PatchAsync(new() { ["sprk_associationstatus"] = AssociationStatusCodes.Resolved }, asTheRoute);

        private Task<IResult> PatchAsync(Dictionary<string, object?> payload, bool asTheRoute, RecordOwnerLookupCache? cache = null)
        {
            var context = CallerContext(_scopes);
            return CommunicationEndpoints.RefileCommunicationAsync(
                CommunicationId, JsonSerializer.SerializeToElement(payload), _user, _resolver, World.Restamper, _children, _appOnly,
                signalTrigger: null, context, LogFault is { } fault ? new FaultingLogger(fault, () => OnLogFault?.Invoke()) : NullLogger<Program>.Instance, Aborted,
                ownerLookups: asTheRoute ? cache ?? RecordOwnerLookupCache.ForRequest(context) : null,
                parallelFamilyProbes: asTheRoute);
        }

        /// <summary>The change, with the family walks held: each round is how many of their queries were waiting together, and the
        /// rows they asked below. Everything else answers at once and continues inline, so a round is exactly what the walk asked
        /// before it waited.</summary>
        public Task<List<(int Asked, HashSet<Guid> Below)>> WalkRoundsOfAsync(Guid matter, bool asTheRoute) =>
            WalkRoundsAsync(() => ChangeToAsync(matter, asTheRoute));

        public async Task<List<(int Asked, HashSet<Guid> Below)>> WalkRoundsAsync(Func<Task<IResult>> ask)
        {
            var rounds = new List<(int Asked, HashSet<Guid> Below)>();
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            Task<IResult> change;
            try
            {
                _holdWalks = true;
                change = ask();
                while (!change.IsCompleted)
                {
                    _walking.Should().NotBeEmpty("only a held query can keep the change waiting");
                    var round = _walking.ToList();
                    _walking.Clear();
                    rounds.Add((round.Count, round
                        .SelectMany(q => q.Query.Criteria.Filters[0].Conditions)
                        .SelectMany(c => c.Values)
                        .Select(v => Guid.Parse(v.ToString()!))
                        .ToHashSet()));
                    foreach (var (query, answer) in round)
                        answer.SetResult(World.Shares.Answer(query));
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }

            Status(await change).Should().BeOneOf(StatusCodes.Status200OK, StatusCodes.Status204NoContent);
            return rounds;
        }

        /// <summary>Each step of the change that takes the request's cache, asked with <paramref name="cache"/>.</summary>
        public IEnumerable<(string Place, Func<Task> Ask)> PlacesThatTakeTheCache(RecordOwnerLookupCache cache)
        {
            var ct = CancellationToken.None;
            static Task<bool> NotIsolated() => Task.FromResult(false);
            yield return ("the reconciler's step", () => _children.AfterRefileAsync(
                "sprk_communication", CommunicationId, NotIsolated, RefileThreadStep.Reconcile, null, null, ct, cache, false));
            yield return ("the share mirror's step", () => SecureChildShareWorld
                .SynchronizerOver(() => World.Shares, World.ShareTable, KnownColleagues())
                .AfterRefileAsync("sprk_communication", CommunicationId, NotIsolated, LogLevel.Error, ct, cache));
            yield return ("the found Secure team", () => _children.IsFoundSecureOwnerTeamAsync(Filing.ExternalTeam, cache, ct));
            yield return ("the external team's family", () => _external.SyncFamilyAsync(
                "sprk_communication", CommunicationId, "test", ct, ownerLookups: cache));
            yield return ("the external team's rows", () => _external.SyncRowsAsync(
                [("sprk_communication", CommunicationId)], "test", ct, cache));
            yield return ("the thread step", () => _threads.ReconcileThreadForFilingAsync(
                CommunicationId, FilingReconcileHost.AfterRefileStep, null, null, cache, ct));
            yield return ("the completion step", () => RefileCompletionStep.AfterWriteAsync(
                "sprk_communication", CommunicationId, [], new OwnedChildWrite.RefileOutcome { NotARefile = true }, NotIsolated, World.Restamper, _children,
                NullLogger<Program>.Instance, cache));
            yield return ("a document's re-file", () => Task.FromResult(new Sprk.Bff.Api.Services.Documents.DocumentRefileRequest
            {
                DocumentId = Eml,
                ParentChanges = new Dictionary<string, EntityReference?>(),
                Caller = null!,
                WriteAsync = _ => Task.CompletedTask,
                RestampColumns = [],
                LookupCache = cache,
            }));
        }

        // ── The rarer paths ──

        public static readonly Guid OwnThread = Guid.Parse("16616616-0000-4000-8000-000000000041");
        private readonly HashSet<Guid> _withoutDefaultThread = [];

        public ExternalTeamShareSynchronizer External => _external;

        /// <summary>The thread the change created (null: none).</summary>
        public Guid? CreatedThread { get; private set; }

        public bool AnchoredOwnThread { get; private set; }

        public Guid? ThreadHeld() => Held(World.CommunicationRow, ThreadResolver.ThreadLookupOnCommunication);

        public Filing SuggestedWithAnUnfiledDocument()
        {
            World.Directory.Write("sprk_communication", CommunicationId,
                new() { ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested) });
            World.Directory.Row("sprk_document", Eml).Attributes.Remove("sprk_matter");
            World.Shares.Set("sprk_document", Eml, "sprk_matter", null);
            return this;
        }

        /// <summary>The external team holds a share on this row, and the decision hides the row: the share must come off.</summary>
        public void SharedButHidden(string table, Guid id)
        {
            World.ShareTable.Seed(table, id, DataversePrincipalRef.Team(ExternalTeam), 1);
            HiddenFromTheExternalTeam.Add(id);
        }

        public bool IsStillShared(string table, Guid id) =>
            World.ShareTable.MaskOf(table, id, DataversePrincipalRef.Team(ExternalTeam)) is > 0;

        /// <summary>The walk the two-minute share job makes of a changed row: the same engine, with the job's own cap and no cache.</summary>
        public Task WalkAsTheShareJobAsync(string table, Guid id) => _external.SyncFamiliesAsync([(table, id)], "job", CancellationToken.None);

        /// <summary>More documents of the email, attachments of it, filed where it is.</summary>
        public Filing WithAttachments(params Guid[] documents)
        {
            foreach (var document in documents)
            {
                World.Document(document,
                    ("sprk_relatedcommunication", new EntityReference("sprk_communication", CommunicationId)),
                    ("sprk_sourcetype", new OptionSetValue(659490004)),
                    ("sprk_matter", new EntityReference("sprk_matter", OldMatter)));
            }

            return this;
        }

        public Filing WithoutAThread()
        {
            World.Directory.Row("sprk_communication", CommunicationId).Attributes.Remove(ThreadResolver.ThreadLookupOnCommunication);
            World.Shares.Set("sprk_communication", CommunicationId, ThreadResolver.ThreadLookupOnCommunication, null);
            return this;
        }

        public Filing WithNoDefaultThreadOf(Guid matter)
        {
            _withoutDefaultThread.Add(matter);
            return this;
        }

        /// <summary>The email alone in a person's Open thread that is no record's default.</summary>
        public Filing InAThreadOfItsOwn()
        {
            AddThread(OwnThread, new()
            {
                ["sprk_threadtype"] = new OptionSetValue(100000000),
                ["sprk_privacystate"] = new OptionSetValue(100000000),
                ["sprk_isdefaultthread"] = false,
                ["statecode"] = new OptionSetValue(0)
            }, owningTeam: null);
            World.AppOnly
                .Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == "sprk_communication" && q.Criteria.Conditions.Any(c =>
                        c.AttributeName == ThreadResolver.ThreadLookupOnCommunication && c.Values.Contains(OwnThread))),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new EntityCollection([World.CommunicationRow]));
            var held = new EntityReference("sprk_communicationthread", OwnThread);
            World.Directory.Row("sprk_communication", CommunicationId)[ThreadResolver.ThreadLookupOnCommunication] = held;
            World.Shares.Set("sprk_communication", CommunicationId, ThreadResolver.ThreadLookupOnCommunication, held);
            return this;
        }

        private void AddThread(Guid id, Dictionary<string, object> columns, Guid? owningTeam)
        {
            World.Directory.WithRecord("sprk_communicationthread", id, OwnershipDirectory.ChildBu,
                owningTeam: owningTeam, extra: columns);
            World.Shares.Add("sprk_communicationthread", id, columns.Select(c => (c.Key, c.Value))
                .Concat(owningTeam is { } team ? [("owningteam", (object)new EntityReference("team", team))] : []).ToArray());
        }

        /// <summary>The Dataverse the rarer paths write: a thread created, and the email's own thread anchored.</summary>
        private void AnswerThreadWrites()
        {
            World.AppOnly
                .Setup(e => e.CreateAsync(It.Is<Entity>(t => t.LogicalName == "sprk_communicationthread"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity thread, CancellationToken _) =>
                {
                    CreatedThread = Guid.Parse("16616616-0000-4000-8000-000000000042");
                    AddThread(CreatedThread.Value, thread.Attributes.Where(a => a.Key != "ownerid").ToDictionary(a => a.Key, a => a.Value),
                        OwnershipDirectory.ChildTeam);
                    return CreatedThread.Value;
                });
            World.AppOnly
                .Setup(e => e.UpdateAsync(
                    "sprk_communicationthread", OwnThread, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    AnchoredOwnThread |= fields.TryGetValue("sprk_regardingmatter", out var to) && to is EntityReference { Id: var id } && id == NewMatter;
                    return Task.CompletedTask;
                });
        }

        public Guid? OwningTeamOf(string table, Guid id) => Held(World.Directory.Row(table, id), "owningteam");

        /// <summary>Every row the re-file can change, and every share on it, as it stands now.</summary>
        public IReadOnlyList<string> State()
        {
            var rows = new List<(string Table, Guid Id)> { ("sprk_communication", CommunicationId), ("sprk_document", Eml) };
            rows.AddRange(ThreadOf.Values.Select(thread => ("sprk_communicationthread", thread)));
            var principals = new[]
            {
                DataversePrincipalRef.User(SecureColleague), DataversePrincipalRef.User(SecondSecureColleague),
                DataversePrincipalRef.User(RecordMember), DataversePrincipalRef.Team(ExternalTeam),
            };
            var state = new List<string>();
            foreach (var (table, id) in rows)
            {
                var row = World.Directory.Row(table, id);
                state.Add($"{table} {id}: " + string.Join("; ", row.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal)
                    .Select(a => $"{a.Key}={Render(a.Value)}")));
                state.Add($"{table} {id}: owned for the reconciler by {World.Shares.OwnerOf(table, id)}");
                state.AddRange(principals.Select(p => $"{table} {id}: {p} holds {World.ShareTable.MaskOf(table, id, p)}"));
            }

            state.AddRange(World.Stamps.StampWrites.Select(w => $"stamp {w.Table} {w.Id} {Render(w.Fields)}"));
            state.AddRange(World.Stamps.AccessPermissionWrites.Select(w => $"access {w.Table} {w.Id} {w.Value}"));
            return state;
        }

        /// <summary>The REAL No Access guard, which knows the Secure records' people and walls none of them.</summary>
        private static SecureShareNoAccessGuard KnownColleagues()
        {
            var identities = new InMemoryContactIdentityStore();
            identities.AddSystemUser(SecureColleague, oid: null, email: null);
            identities.AddSystemUser(SecondSecureColleague, oid: null, email: null);
            return new SecureShareNoAccessGuard(
                new GrantPolicyTestDoubles.FlagStubParticipationService(defaultFlags: new RootRecordFlags(IsSecure: true, IsRestricted: false)),
                new GrantPolicyTestDoubles.SeamNoAccessListReader(), identities, AssignedAccessTestDoubles.NoFilingRows(),
                NullLogger<SecureShareNoAccessGuard>.Instance);
        }

        /// <summary>The REAL thread resolver over the recorded Dataverse, with the REAL record-anchored grants: an ordinary
        /// matter's threads are shared with <see cref="RecordMember"/>.</summary>
        private ThreadResolver Threads(IDataverseRecordShareService shareStore)
        {
            var members = new Mock<IThreadMembershipDerivationService>();
            members
                .Setup(m => m.DeriveAnchorGranteeUserIdsAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid matter, Guid? _, CancellationToken _) =>
                    SecureMatters.Contains(matter) ? Array.Empty<Guid>() : new[] { RecordMember });
            var grants = new DirectThreadAccessService(
                SecureChildShareWorld.EntitiesOver(() => World.Shares).Object, shareStore,
                new Lazy<IThreadMembershipDerivationService>(() => members.Object), SecureChildShareWorld.Configuration(),
                NullLogger<DirectThreadAccessService>.Instance, new Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld().Sharing,
                DirectMessageOwnerTeamDouble.Unconfigured(), new UserFlagDirectoryDouble(),
                SecureChildShareWorld.CoreAncestorsOver(() => World.Shares));
            return new ThreadResolver(
                [new NoConversationYet()], _appOnly, _resolver, NullLogger<ThreadResolver>.Instance, grants, recordShares: shareStore);
        }

        private EntityCollection DefaultThreadOf(QueryExpression query)
        {
            var key = query.Criteria.Conditions
                .FirstOrDefault(c => c.AttributeName == "sprk_regardingrecordid")?.Values.FirstOrDefault()?.ToString();
            return Guid.TryParse(key, out var matter) && !_withoutDefaultThread.Contains(matter)
                && ThreadOf.TryGetValue(matter, out var thread)
                ? new EntityCollection([new Entity("sprk_communicationthread", thread)])
                : new EntityCollection();
        }

        /// <summary>The predicate's answer: a row filed under an ordinary matter is visible, under a Secure one hidden.</summary>
        private Task<ExternalVisibilityResult> DecideAsync(IReadOnlyCollection<(string Table, Guid Id)> rows, CancellationToken ct)
        {
            var decided = new Dictionary<ExternalVisibility.Node, ExternalVisibilityDecision>();
            var reached = new Dictionary<ExternalVisibility.Node, IReadOnlyCollection<ExternalVisibility.Node>>();
            foreach (var (table, id) in rows)
            {
                var matter = table == "sprk_matter" ? id
                    : (World.Shares.ValueOf<EntityReference>(table, id, "sprk_regardingmatter")
                        ?? World.Shares.ValueOf<EntityReference>(table, id, "sprk_matter"))?.Id ?? Guid.Empty;
                var node = new ExternalVisibility.Node(table, id);
                decided[node] = SecureMatters.Contains(matter) || HiddenFromTheExternalTeam.Contains(id)
                    ? new ExternalVisibilityDecision(ExternalVisibilityVerdict.Hidden, ExternalVisibilityReason.RootRestricted, table, id)
                    : new ExternalVisibilityDecision(ExternalVisibilityVerdict.Visible, ExternalVisibilityReason.Visible, table, id);
                reached[node] = [new ExternalVisibility.Node("sprk_matter", matter)];
            }

            return Task.FromResult(new ExternalVisibilityResult(decided, faulted: false)
            {
                RootsReached = reached,
                EffectivelySecureRoots = reached.Values.SelectMany(r => r).Where(r => SecureMatters.Contains(r.Id)).ToHashSet(),
            });
        }

        private void Record(MethodInfo method, object?[] arguments)
        {
            var isRead = method.Name.StartsWith("Retrieve", StringComparison.Ordinal) || method.Name.StartsWith("Get", StringComparison.Ordinal);
            (isRead ? _calls : Writes).Add(arguments.FirstOrDefault() is QueryExpression query
                ? Render(query)
                : method.Name + " " + string.Join(" ", arguments.Where(a => a is not CancellationToken).Select(Render)));
        }

        private void RecordShare(MethodInfo method, object?[] arguments)
        {
            if (method.Name.StartsWith("Get", StringComparison.Ordinal))
                OnShareRead?.Invoke();
            (method.Name.StartsWith("Get", StringComparison.Ordinal) ? ShareReads : Writes)
                .Add(method.Name + " " + string.Join(" ", arguments.Where(a => a is not CancellationToken).Select(Render)));
            // As the real client: a call made with a cancelled token does nothing.
            foreach (var token in arguments.OfType<CancellationToken>())
                token.ThrowIfCancellationRequested();
            if (arguments.OfType<IReadOnlyCollection<Guid>>().Any(ids => ids.Any(SharesThatCannotBeRead.Contains)))
                throw new InvalidOperationException(SharesFault);
            if (FailsOnce is { } write && Writes.Count > 0 && Writes[^1].StartsWith(write, StringComparison.Ordinal)
                && !method.Name.StartsWith("Get", StringComparison.Ordinal))
            {
                FailsOnce = null;
                throw new InvalidOperationException("Test: this share write failed.");
            }
        }

        /// <summary>A query as the question it asks: the table and its conditions.</summary>
        public static string Render(QueryExpression query) =>
            $"{query.EntityName} where " + string.Join(" and ", query.Criteria.Conditions
                .Concat(query.Criteria.Filters.SelectMany(f => f.Conditions))
                .Select(c => $"{c.AttributeName} {c.Operator} {string.Join(",", c.Values.Select(Render))}"));

        private static string Render(object? value) => value switch
        {
            null => "null",
            EntityReference reference => $"{reference.LogicalName}:{reference.Id}",
            OptionSetValue option => option.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string text => text,
            Entity entity => $"{entity.LogicalName}:{entity.Id}",
            IDictionary<string, object> fields =>
                "{" + string.Join("; ", fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={Render(f.Value)}")) + "}",
            System.Collections.IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Render)) + "]",
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        };

        private static HttpContext CallerContext(IServiceProvider services) => new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
                new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
            }, "test")),
        };
    }

    private sealed class ListLogger(List<string> lines) : ILogger<SecureChildReconciler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(level + " " + formatter(state, exception));
    }

    private sealed class FaultingLogger(string text, Action before) : ILogger
    {
        public const string Fault = "Test: a step after the re-file failed.";

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!formatter(state, exception).StartsWith(text, StringComparison.Ordinal))
                return;
            before();
            throw new TimeoutException(Fault);
        }
    }

    /// <summary>An email whose conversation has no thread yet: a new one is made (asked only for an email that has none).</summary>
    private sealed class NoConversationYet : IThreadKeyStrategy
    {
        public CommunicationType SupportedType => CommunicationType.Email;

        public Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct) =>
            Task.FromResult(ThreadKeyResolution.CreateNew);

        public Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Records each call of a module boundary before it runs, then lets the double answer it unchanged.</summary>
    private class Recorder<T> : DispatchProxy where T : class
    {
        private T _target = null!;
        private Action<MethodInfo, object?[]> _record = null!;

        public static T Over(T target, Action<MethodInfo, object?[]> record)
        {
            var proxy = Create<T, Recorder<T>>();
            var recorder = (Recorder<T>)(object)proxy;
            recorder._target = target;
            recorder._record = record;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            _record(targetMethod!, args ?? []);
            return targetMethod!.Invoke(_target, BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
        }
    }
}
