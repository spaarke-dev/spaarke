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
        after.Writes.Should().Equal(before.Writes, "every write is the same, in the same order ({0})", move);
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

        // The three questions the request's cache answers, each asked once; and "is this row owned by the Secure team", which takes
        // no cache (RecordOwnerLookupCacheTests.R3_IsNotCached_NoReaderTakesTheCache), asks the first two itself four times: before
        // and after the re-file of the email and of its document.
        const int isolationChecks = 4;
        after.Reads.Count(Filing.IsSecureUnitByName).Should().Be(1 + isolationChecks);
        after.Reads.Count(Filing.IsSecureOwnerTeam).Should().Be(1 + isolationChecks);
        after.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().Be(1);
        before.Reads.Count(Filing.IsSecureUnitByName).Should().Be(17, "a caller that passes no cache asks every time, as before");
        before.Reads.Count(Filing.IsSecureOwnerTeam).Should().Be(8);
        before.Reads.Count(Filing.IsDefaultTeamOfTheMattersUnit).Should().Be(6);

        // The pinned totals: a repeat that comes back fails here. A deliberate new read of this route changes them with a reason.
        (after.ReadsOf("businessunit"), after.ReadsOf("team"), after.Reads.Count).Should().Be((9, 11, 159));
        (before.ReadsOf("businessunit"), before.ReadsOf("team"), before.Reads.Count).Should().Be((21, 19, 179));
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task TheFilingPatch_WithTheRequestsCache_StillMakesEveryOtherRead(string move, Guid from, Guid to)
    {
        // Condition 3: no matter, communication, document or thread read, and no share, owner or version, is reused across steps.
        var before = new Filing(from);
        var after = new Filing(from);

        await before.ChangeToAsync(to, asTheRoute: false);
        await after.ChangeToAsync(to, asTheRoute: true);

        after.Reads.Where(r => !Filing.IsKeptQuestion(r)).Order(StringComparer.Ordinal).Should().Equal(
            before.Reads.Where(r => !Filing.IsKeptQuestion(r)).Order(StringComparer.Ordinal), move);
        after.Reads.Count.Should().BeLessThan(before.Reads.Count, move);
        after.ShareReads.Should().Equal(before.ShareReads, "every share is read each time ({0})", move);
    }

    /// <summary>
    /// The reconciler's pass keeps its own cache for its own run; the request's is never handed to it. Pinned exactly, because a
    /// pass given the request's cache would only read less: the reconciler side's reads of the Secure team, and the resolver's of
    /// the Secure unit and team.
    /// </summary>
    [Theory]
    [InlineData("into a Secure record", 9, 10, 1, 6)]
    [InlineData("out of a Secure record", 10, 10, 1, 4)]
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
    [InlineData("between ordinary records", 159)]
    [InlineData("into a Secure record", 220)]
    [InlineData("out of a Secure record", 226)]
    [InlineData("between Secure records", 225)]
    public async Task TheFilingPatch_OfEachKind_MakesThePinnedNumberOfReads(string move, int reads)
    {
        var (from, to) = Moves.Where(m => (string)m[0] == move).Select(m => ((Guid)m[1], (Guid)m[2])).Single();
        var filing = new Filing(from);

        await filing.ChangeToAsync(to, asTheRoute: true);

        filing.Reads.Count.Should().Be(reads, move);
    }

    /// <summary>
    /// The rarer places the request's cache reaches: the pinned total of each, and the total of a caller that passes no cache
    /// (more, so the place really is asked with it).
    /// </summary>
    [Theory]
    [InlineData("confirmed only", 60, 66)]
    [InlineData("unfiled", 133, 148)]
    [InlineData("without a thread", 144, 161)]
    [InlineData("to a matter with no default thread", 160, 182)]
    [InlineData("in a thread of its own", 151, 168)]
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
        cached.Writes.Should().Equal(plain.Writes, "every write is the same ({0})", path);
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
        var filing = new Filing(OldMatter);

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

        after.Reads.Count(Filing.IsSecureUnitByName).Should().Be(before.Reads.Count(Filing.IsSecureUnitByName)).And.BeGreaterThan(1);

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

        public int ReadsOf(string table) => Reads.Count(r => r.StartsWith(table + " where", StringComparison.Ordinal));

        // The questions a request's cache keeps an answer to, as Render spells them.
        public static bool IsSecureUnitByName(string read) =>
            read == $"businessunit where name Equal {OwnershipDirectory.SecureBuName}";

        public static bool IsSecureOwnerTeam(string read) =>
            read.StartsWith($"team where businessunitid Equal {OwnershipDirectory.SecureBu} and name Equal", StringComparison.Ordinal);

        public static bool IsDefaultTeamOfTheMattersUnit(string read) =>
            read.StartsWith($"team where businessunitid Equal {OwnershipDirectory.ChildBu} and isdefault Equal True", StringComparison.Ordinal);

        public static bool IsKeptQuestion(string read) =>
            IsSecureUnitByName(read) || IsSecureOwnerTeam(read) || IsDefaultTeamOfTheMattersUnit(read);

        public Filing(Guid filedTo)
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
                [ExternalTeamShareSynchronizer.WritesEnabledConfigKey] = "true",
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
                DirectTeamIdentity = _ => Task.FromResult(new DirectMessageOwnerTeamIdentity(Guid.NewGuid(), Guid.NewGuid(), null, null)),
            };
            children = SecureChildShareWorld.ReconcilerOver(
                () => World.Shares, shareStore, null!, threads: _threads = Threads(shareStore), externalTeam: external, configuration: configuration,
                noAccessGuard: KnownColleagues());
            _children = children;
        }

        /// <summary><paramref name="asTheRoute"/>: with the request's configuration cache and the family walk's parallel probes, as
        /// the mapped route passes them; else as an in-process caller that passes neither. A test that asks the same instance twice
        /// gives it in <paramref name="cache"/>.</summary>
        public Task<IResult> ChangeToAsync(Guid? matter, bool asTheRoute, RecordOwnerLookupCache? cache = null) =>
            PatchAsync(
                new() { ["sprk_RegardingMatter@odata.bind"] = matter is { } to ? $"/sprk_matters({to:D})" : null }, asTheRoute, cache);

        /// <summary>The status-only body of the route: the email's filing is confirmed.</summary>
        public Task<IResult> ConfirmAsync(bool asTheRoute) =>
            PatchAsync(new() { ["sprk_associationstatus"] = AssociationStatusCodes.Resolved }, asTheRoute);

        private Task<IResult> PatchAsync(Dictionary<string, object?> payload, bool asTheRoute, RecordOwnerLookupCache? cache = null)
        {
            var context = CallerContext(_scopes);
            return CommunicationEndpoints.RefileCommunicationAsync(
                CommunicationId, JsonSerializer.SerializeToElement(payload), _user, _resolver, World.Restamper, _children, _appOnly,
                signalTrigger: null, context, NullLogger<Program>.Instance, CancellationToken.None,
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
                decided[node] = SecureMatters.Contains(matter)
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
            (method.Name.StartsWith("Get", StringComparison.Ordinal) ? ShareReads : Writes)
                .Add(method.Name + " " + string.Join(" ", arguments.Where(a => a is not CancellationToken).Select(Render)));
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
