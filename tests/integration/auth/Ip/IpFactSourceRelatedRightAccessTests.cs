using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061, fix round 1 after uac-r2's access review (pass 1, F1-1, K1-2, K1-3, K1-4 and ruling 2a). Four rules of the
/// caller-scoped fact read, each with a must-fire half (the reader who may read the related right sees it; the fault or the external flag
/// refuses) and a must-not-fire half (the reader who may not, does not):
/// <list type="number">
/// <item><b>Every related right is asked.</b> A parent, a child or designation and a link end are each held to the caller's own Read on THAT
/// right, in the subject's family or another (a right can have its inherited share removed per child), once per right.</item>
/// <item><b>Hidden looks like absent.</b> The outsider's document equals the document an insider reads in a world where the hidden rights do not
/// exist: same members, same values, same derived values, and nothing that appears only because something is hidden.</item>
/// <item><b>An external-flagged or disabled user has no access</b>, in code.</item>
/// <item><b>An unanswered question fails a whole batch</b> (a single read refuses whole); a definite "no" omits the right.</item>
/// </list>
/// </summary>
/// <remarks>
/// Scope (one justification line): the review's four defects and the ruling's equality, over the in-memory Dataverse boundary (ADR-038) and the
/// access probe double. <c>Walled</c> is a right of the subject's OWN family behind the wall; <c>WalledTarget</c> sits in another family.
/// </remarks>
public class IpFactSourceRelatedRightAccessTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private const string RightSet = "sprk_iprights";
    private static readonly Guid DesignationType = Guid.Parse("a0610000-0000-4000-8000-0000000000d9");

    // =====================================================================================
    // The related rights a scenario can be given: each is a right BEHIND THE WALL (Walled, same family as Open)
    // =====================================================================================

    /// <summary>The subject's parent is a right of its own family.</summary>
    private static void SameFamilyParent(IpFactsScenario s) =>
        s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Walled);

    /// <summary>A designation of the subject, filed under the subject's own family.</summary>
    private static void SameFamilyChild(IpFactsScenario s)
    {
        s.World.Add("sprk_ipfilingtype_ref", DesignationType, ("sprk_code", "XX-TM-MD"), ("sprk_route", InMemoryEntityWorld.Opt(659490008)),
            ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_iptype", InMemoryEntityWorld.Opt(659490003)), ("sprk_contentversion", "ip-ref-test.1"));
        var walled = s.World.Row("sprk_ipright", IpFactsScenario.Walled);
        walled["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open);
        walled["sprk_filingtypeid"] = InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", DesignationType);
    }

    /// <summary>A claimed priority link from the subject to a right of its own family, filed EARLIER than every other claim (so it would set earliestPriority).</summary>
    private static void SameFamilyLinkEnd(IpFactsScenario s)
    {
        s.World.Row("sprk_ipright", IpFactsScenario.Walled)["sprk_filingdate"] = InMemoryEntityWorld.Day("2023-05-01");
        s.World.Add("sprk_iprightlink", Guid.Parse("a0610000-0000-4000-8000-0000000000b3"),
            ("sprk_fromrightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)),
            ("sprk_torightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Walled)),
            ("sprk_linktypeid", InMemoryEntityWorld.Ref("sprk_iplinktype_ref", IpFactsScenario.PriorityType)), ("sprk_claimed", true));
    }

    /// <summary>A right of ANOTHER family is the subject's parent (the review's cross-family case, kept in the equality).</summary>
    private static void OtherFamilyParent(IpFactsScenario s) =>
        s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.WalledTarget);

    public static TheoryData<string> Cases => new() { nameof(SameFamilyParent), nameof(SameFamilyChild), nameof(SameFamilyLinkEnd), nameof(OtherFamilyParent) };

    private static Action<IpFactsScenario> Mutation(string name) => name switch
    {
        nameof(SameFamilyParent) => SameFamilyParent,
        nameof(SameFamilyChild) => SameFamilyChild,
        nameof(SameFamilyLinkEnd) => SameFamilyLinkEnd,
        nameof(OtherFamilyParent) => OtherFamilyParent,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    // =====================================================================================
    // 1. Every related right is asked, in the subject's family or another
    // =====================================================================================

    [Fact]
    public async Task ASameFamilyParent_TheCallerCannotRead_IsAbsent_AndTheInsiderSeesIt_AndAReaderGrantedItSeesItToo()
    {
        var insider = await ReadOpenAsync(SameFamilyParent, s => s.Insider());
        var outsider = await ReadOpenAsync(SameFamilyParent, s => s.Outsider());
        var granted = await ReadOpenAsync(SameFamilyParent, s => s.Outsider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, AccessRights.Read));

        insider.GetProperty("parent").ValueKind.Should().Be(JsonValueKind.Object, "must fire: the insider may read the parent");
        granted.GetProperty("parent").GetProperty("rightId").GetString().Should().Be(IpFactsScenario.Walled.ToString("D"), "must not over-hide: Read on the parent shows it");
        outsider.GetProperty("parent").ValueKind.Should().Be(JsonValueKind.Null, "the chain ends before a parent of the family that the caller cannot read");
        outsider.GetProperty("parentChain").GetArrayLength().Should().Be(0);
        outsider.GetRawText().Should().NotContain(IpFactsScenario.Walled.ToString("D"));
    }

    [Fact]
    public async Task ASameFamilyChild_TheCallerCannotRead_IsNotListed_AndTheInsiderSeesIt_AndAReaderGrantedItSeesItToo()
    {
        var insider = await ReadOpenAsync(SameFamilyChild, s => s.Insider());
        var outsider = await ReadOpenAsync(SameFamilyChild, s => s.Outsider());
        var granted = await ReadOpenAsync(SameFamilyChild, s => s.Outsider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, AccessRights.Read));

        insider.GetProperty("designations").GetArrayLength().Should().Be(1, "must fire: the insider may read the designation");
        granted.GetProperty("designations").GetArrayLength().Should().Be(1, "must not over-hide: Read on the child shows it");
        outsider.GetProperty("designations").GetArrayLength().Should().Be(0);
        outsider.GetRawText().Should().NotContain(IpFactsScenario.Walled.ToString("D"));
    }

    [Fact]
    public async Task ASameFamilyLinkEnd_TheCallerCannotRead_IsNotListed_NorDoesItSetEarliestPriority_AndAReaderGrantedItSeesBoth()
    {
        var insider = await ReadOpenAsync(SameFamilyLinkEnd, s => s.Insider());
        var outsider = await ReadOpenAsync(SameFamilyLinkEnd, s => s.Outsider());
        var granted = await ReadOpenAsync(SameFamilyLinkEnd, s => s.Outsider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, AccessRights.Read));

        OtherIds(insider).Should().Contain(IpFactsScenario.Walled.ToString("D"), "must fire: the insider sees the link");
        EarliestPriority(insider).Should().Be("2023-05-01");
        OtherIds(granted).Should().Contain(IpFactsScenario.Walled.ToString("D"), "must not over-hide: Read on the link end shows the link");
        EarliestPriority(granted).Should().Be("2023-05-01");
        OtherIds(outsider).Should().Equal(IpFactsScenario.ReadableTarget.ToString("D"));
        EarliestPriority(outsider).Should().Be("2024-01-15", "derived from the links the caller can see, never from the hidden one");
        outsider.GetRawText().Should().NotContain(IpFactsScenario.Walled.ToString("D"));
    }

    [Fact]
    public async Task EveryRelatedRight_IsAskedOnce_EvenWhenItIsAParentAndALinkEnd_AndTheSameFamilyIsNoShortcut()
    {
        var scenario = new IpFactsScenario();
        SameFamilyParent(scenario);
        SameFamilyLinkEnd(scenario);
        var (source, probe) = SourceFor(scenario, s => s.Outsider());

        var result = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());

        result.Status.Should().Be(IpFactReadStatus.Found);
        probe.AppOnlyCalls.Count(c => c.EntitySet == RightSet && c.RecordId == IpFactsScenario.Walled)
            .Should().Be(1, "a same-family right is asked (no shortcut), and once however many ways it relates to the subject");
        probe.AppOnlyCalls.Count(c => c.EntitySet == RightSet && c.RecordId == IpFactsScenario.ReadableTarget).Should().Be(1);
    }

    // =====================================================================================
    // 2. Hidden looks like absent (uac-r2 ruling 2a)
    // =====================================================================================

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AnOutsidersDocument_EqualsAnInsidersInAWorldWhereTheHiddenRightsDoNotExist_AndDiffersFromTheInsidersFullOne(string name)
    {
        var mutate = Mutation(name);
        var outsider = await ReadOpenAsync(mutate, s => s.Outsider());
        var insiderFull = await ReadOpenAsync(mutate, s => s.Insider());
        var insiderOfAbsentWorld = await ReadOpenAsync(s =>
        {
            mutate(s);
            RemoveHidden(s);
        }, s => s.Insider());

        Normal(outsider).Should().Be(Normal(insiderOfAbsentWorld),
            "hidden by access looks exactly like absent: same members, same values, same derived values, no flag, count or note of its own");
        Normal(outsider).Should().NotBe(Normal(insiderFull), "must fire: the insider's document does show the related right, so the equality above proves something");
        Members(outsider).Should().Equal(Members(insiderOfAbsentWorld));
        outsider.TryGetProperty("unavailableFacts", out _).Should().BeFalse("the unavailable list belongs to links-pending, never to a hidden item");
        outsider.GetProperty("linksPending").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AllRelationsHiddenAtOnce_StillEqualTheAbsentWorld_AndNoMemberNamesAHiddenRight()
    {
        void All(IpFactsScenario s) { SameFamilyLinkEnd(s); SameFamilyChild(s); OtherFamilyParent(s); }
        var outsider = await ReadOpenAsync(All, s => s.Outsider());
        var absent = await ReadOpenAsync(s => { All(s); RemoveHidden(s); }, s => s.Insider());

        Normal(outsider).Should().Be(Normal(absent));
        foreach (var hidden in new[] { IpFactsScenario.Walled, IpFactsScenario.WalledTarget, IpFactsScenario.WalledLink })
            outsider.GetRawText().Should().NotContain(hidden.ToString("D"));
    }

    [Fact]
    public async Task ARightWithNoRelations_ReadsTheSameForInsiderAndOutsider_NothingIsAddedByTheCheck()
    {
        var lone = Guid.Parse("a0610000-0000-4000-8000-0000000000a8");
        void Add(IpFactsScenario s) => s.AddRight(lone, IpFactsScenario.FamilyId, "2026-09-09");
        var (insiderSource, _) = SourceFor(Build(Add), s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, lone, AccessRights.Read));
        var (outsiderSource, _) = SourceFor(Build(Add), s => s.Outsider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, lone, AccessRights.Read));

        var insider = (await insiderSource.ReadAsync(lone, Now, UserCaller())).Document!.Value;
        var outsider = (await outsiderSource.ReadAsync(lone, Now, UserCaller())).Document!.Value;

        Normal(outsider).Should().Be(Normal(insider));
    }

    // =====================================================================================
    // 3. K1-2: an external or disabled user has no access, in code
    // =====================================================================================

    [Fact]
    public async Task AUserFlaggedExternal_HasNoAccess_OnEveryPath_AndAFlagOfFalseOrBlankDoesNot()
    {
        foreach (var flag in new bool?[] { false, null })
        {
            var open = new IpFactsScenario();
            if (flag is { } value)
                open.World.Row("systemuser", IpFactsScenario.CallerSystemUser)["sprk_isexternal"] = value;
            var (internalSource, _) = SourceFor(open, s => s.Insider());
            (await internalSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Found, $"must not fire: flag {flag?.ToString() ?? "blank"}");
            (await internalSource.ReadManyAsync([IpFactsScenario.Open], Now, UserCaller())).Should().HaveCount(1);
            (await internalSource.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status
                .Should().Be(IpFactReadStatus.Found);
        }

        var scenario = new IpFactsScenario();
        scenario.World.Row("systemuser", IpFactsScenario.CallerSystemUser)["sprk_isexternal"] = true;
        var (external, probe) = SourceFor(scenario, s => s.Insider());

        (await external.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden, "must fire: an external-flagged user, even holding Read");
        (await external.ReadManyAsync([IpFactsScenario.Open], Now, UserCaller())).Should().BeEmpty();
        (await external.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status
            .Should().Be(IpFactReadStatus.Forbidden, "the route path resolves the person too: the filter's Read alone is not enough");
        probe.AppOnlyCalls.Should().BeEmpty("a refused person is never asked about a right");
        scenario.World.Queried.Should().NotContain("sprk_ipright");
    }

    [Fact]
    public async Task ADisabledUser_HasNoAccess()
    {
        var scenario = new IpFactsScenario();
        scenario.World.Row("systemuser", IpFactsScenario.CallerSystemUser)["isdisabled"] = true;
        var (source, _) = SourceFor(scenario, s => s.Insider());

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
    }

    // =====================================================================================
    // 4. K1-3: the route's path requires the filter's own answer for this right
    // =====================================================================================

    [Fact]
    public async Task ReadAfterAccessCheck_RequiresTheFiltersPublishedReadForThisRight_ElseForbidden()
    {
        var (source, probe) = SourceFor(new IpFactsScenario(), s => s.Insider());

        var none = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, BareContext(), CancellationToken.None);
        var otherRight = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Walled), CancellationToken.None);
        var otherSet = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open, entitySet: "sprk_ipfamilies"), CancellationToken.None);
        var noRead = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open, AccessRights.Write), CancellationToken.None);
        var allowed = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open, AccessRights.Read | AccessRights.Write), CancellationToken.None);

        new[] { none, otherRight, otherSet, noRead }.Should().OnlyContain(r => r.Status == IpFactReadStatus.Forbidden && r.Document == null,
            "must fire: a request the filter did not decide on for THIS right, or on which Read was not held, is never answered");
        allowed.Status.Should().Be(IpFactReadStatus.Found, "must not fire: the filter's published Read for the right");
        probe.AppOnlyCalls.Should().NotBeEmpty();
    }

    // =====================================================================================
    // 5. K1-4: an unanswered question fails the whole batch
    // =====================================================================================

    public static TheoryData<string> Unanswered => new() { "the listed right", "its family", "a related right (a link end)", "a related right of its own family" };

    [Theory]
    [MemberData(nameof(Unanswered))]
    public async Task ABatch_WhoseAccessQuestionGetsNoAnswer_FailsWhole_NeverDroppingTheRight(string where)
    {
        var scenario = new IpFactsScenario();
        SameFamilyParent(scenario);
        var (source, _) = SourceFor(scenario, s => where switch
        {
            "the listed right" => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Open, null),
            "its family" => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", IpFactsScenario.FamilyId, null),
            "a related right (a link end)" => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.WalledTarget, null),
            _ => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, null),
        });

        var read = () => source.ReadManyAsync([IpFactsScenario.ReadableTarget, IpFactsScenario.Open], Now, UserCaller());

        await read.Should().ThrowAsync<IpFactAccessUnansweredException>("an unanswered question is not 'no': the batch is not answered partly");
    }

    [Fact]
    public async Task ABatch_WithADefiniteNo_OmitsTheRight_AndDoesNotFail()
    {
        var scenario = new IpFactsScenario();
        SameFamilyParent(scenario);
        var (source, _) = SourceFor(scenario, s => s.Outsider());

        var result = await source.ReadManyAsync([IpFactsScenario.Walled, IpFactsScenario.Open, IpFactsScenario.ReadableTarget], Now, UserCaller());

        // Must not fire: a definite 'none' omits the right, and the batch still answers.
        result.Select(d => d.RightId).Should().Equal(IpFactsScenario.Open, IpFactsScenario.ReadableTarget);
    }

    [Fact]
    public async Task ASingleRead_WhoseAccessQuestionGetsNoAnswer_IsStillForbidden_OnEveryPath()
    {
        var scenario = new IpFactsScenario();
        SameFamilyParent(scenario);
        var (source, _) = SourceFor(scenario, s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, IpFactsScenario.Walled, null));

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
        (await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status
            .Should().Be(IpFactReadStatus.Forbidden);
    }

    // =====================================================================================
    // 5. Task 037b b3a (uac-r2 b3a ruling 2c): a link the run job writes is no access path
    // =====================================================================================

    /// <summary>
    /// The world after the family wizard's run job wrote the subject's carried priority claim to <c>WalledTarget</c> (a right of another family
    /// the outsider cannot read) through the REAL link writer, as the application; the scenario's own link to that right is removed first, so
    /// the only link to it is the job's.
    /// </summary>
    private static async Task<IpFactsScenario> WithJobWrittenLinkAsync()
    {
        var s = new IpFactsScenario();
        var runId = Guid.Parse("037b3a00-0000-4000-8000-0000000000a1");
        var runRow = Guid.Parse("037b3a00-0000-4000-8000-0000000000ff");
        s.World.Remove("sprk_iprightlink", IpFactsScenario.WalledLink);
        s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_filingbatchid"] = runId.ToString("D");
        s.World.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
        s.World.Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) => s.World.Add(row.LogicalName, row.Id, [.. row.Attributes.Select(a => (a.Key, (object?)a.Value))]).Id);
        var inputs = $$"""{"v":2,"members":[],"carried":[{"to":"{{IpFactsScenario.WalledTarget:D}}","outsideOffice":null,"outsideNumber":null,"outsideDate":null}]}""";
        s.World.Add(IpWizardRunWriter.Table, runRow, (IpWizardRunWriter.RunIdColumn, runId.ToString("D")),
            (IpWizardRunWriter.FamilyColumn, InMemoryEntityWorld.Ref("sprk_ipfamily", IpFactsScenario.FamilyId)),
            (IpWizardRunWriter.BasisRightColumn, InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.ReadableTarget)),
            (IpWizardRunWriter.ActionColumn, "pct-national-phase"), (IpWizardRunWriter.InputsColumn, inputs),
            // The run's requester (follow-up: every job-written link records it; a row without one writes nothing).
            (IpWizardRunWriter.RequestedByColumn, InMemoryEntityWorld.Ref("systemuser", Guid.Parse("037b3a00-0000-4000-8000-00000000000a"))),
            (IpWizardRunWriter.InputsHashColumn, IpWizardRunWriter.InputsHashOf(inputs)),
            (IpWizardRunWriter.StatusColumn, InMemoryEntityWorld.Opt((int)IpWizardRunStatus.Completing)), ("versionnumber", 7L));
        var run = await new IpWizardRunWriter(s.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System,
            NullLogger<IpWizardRunWriter>.Instance).FindAsync(runId, default);

        var written = await new IpWizardLinkWriter(s.World.Entities.Object, new RecordOwnershipResolverDouble(),
                new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp, NullLogger<IpWizardLinkWriter>.Instance)
            .WriteAsync(run!, [IpFactsScenario.Open], default);

        written.Written.Should().Be(1, "the job's writer wrote the carried claim");
        // The run is done: its row and run key leave the read, so only the link differs from the scenario.
        s.World.Remove(IpWizardRunWriter.Table, runRow);
        s.World.Row("sprk_ipright", IpFactsScenario.Open).Attributes.Remove("sprk_filingbatchid");
        return s;
    }

    [Fact]
    public async Task ALinkTheRunJobWrote_ToATargetTheReaderCannotRead_DoesNotShowTheTarget_AndAnInsiderSeesIt()
    {
        var (outsiderSource, _) = SourceFor(await WithJobWrittenLinkAsync(), s => s.Outsider());
        var (insiderSource, _) = SourceFor(await WithJobWrittenLinkAsync(), s => s.Insider());
        var absentWorld = await WithJobWrittenLinkAsync();
        RemoveHidden(absentWorld);
        var (absentSource, _) = SourceFor(absentWorld, s => s.Insider());

        var outsider = (await outsiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;
        var insider = (await insiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;
        var absent = (await absentSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;

        OtherIds(insider).Should().Contain(IpFactsScenario.WalledTarget.ToString("D"), "must fire: a reader with Read on the target sees the job's link");
        OtherIds(outsider).Should().Equal(IpFactsScenario.ReadableTarget.ToString("D"));
        outsider.GetRawText().Should().NotContain(IpFactsScenario.WalledTarget.ToString("D"), "a link is never access: the reader trims by Read on its target");
        Normal(outsider).Should().Be(Normal(absent), "hidden looks like absent");
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static IpFactsScenario Build(Action<IpFactsScenario> mutate)
    {
        var scenario = new IpFactsScenario();
        mutate(scenario);
        return scenario;
    }

    private static async Task<JsonElement> ReadOpenAsync(Action<IpFactsScenario> mutate, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe)
    {
        var (source, _) = SourceFor(Build(mutate), probe);
        var result = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());
        result.Status.Should().Be(IpFactReadStatus.Found);
        return result.Document!.Value;
    }

    /// <summary>The world in which the wall's rights do not exist: the two rights behind it and every link that names either.</summary>
    private static void RemoveHidden(IpFactsScenario s)
    {
        var hidden = new[] { IpFactsScenario.Walled, IpFactsScenario.WalledTarget };
        foreach (var id in hidden)
            s.World.Remove("sprk_ipright", id);
        s.World.RemoveWhere("sprk_iprightlink", link =>
            hidden.Contains(link.GetAttributeValue<EntityReference>("sprk_fromrightid")?.Id ?? Guid.Empty)
            || hidden.Contains(link.GetAttributeValue<EntityReference>("sprk_torightid")?.Id ?? Guid.Empty));
    }

    private static string Normal(JsonElement document) => JsonNode.Parse(document.GetRawText())!.ToJsonString();

    /// <summary>Every member path of the document (objects and arrays walked), so an extra member shows by name.</summary>
    private static List<string> Members(JsonElement document)
    {
        var paths = new List<string>();
        void Walk(JsonNode? node, string path)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj)
                    {
                        paths.Add($"{path}.{key}");
                        Walk(value, $"{path}.{key}");
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                        Walk(array[i], $"{path}[{i}]");
                    break;
            }
        }

        Walk(JsonNode.Parse(document.GetRawText()), "$");
        return paths;
    }

    private static IEnumerable<string?> OtherIds(JsonElement document) => document.GetProperty("links").EnumerateArray().Select(l => l.GetProperty("otherRightId").GetString());

    private static string? EarliestPriority(JsonElement document) => document.GetProperty("dates").GetProperty("earliestPriority").GetString();
}
