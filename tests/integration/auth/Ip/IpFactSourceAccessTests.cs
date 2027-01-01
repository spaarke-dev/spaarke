using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061, uac-r2 conditions §1, §3c and §4 (<c>notes/engine-identity-uac-r2-conditions-2026-12.md</c>): the IP fact
/// source's access rules. A user caller is checked per right before anything is read; a right the caller cannot read is NOT returned with its
/// facts nulled, and nothing says whether it exists; a batch omits it and counts nothing; a related right of another family that the caller
/// cannot read is left out of <c>links</c>. A background caller reads the walled rights. Each rule has a must-fire half (the insider, or the
/// background run, gets the walled item) and a must-not-fire half (the outsider does not, and nothing in the answer names it).
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated access criteria (user per-right check, batch omission,
/// background read, absent-everywhere equality) and the port's "never a document with nulled facts" rule; the application's Dataverse is
/// the module boundary ADR-038 allows to mock (<see cref="InMemoryEntityWorld"/>), and the access question is the probe double.
/// </remarks>
public class IpFactSourceAccessTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);

    // =====================================================================================
    // A user caller: the right is checked before it is read
    // =====================================================================================

    [Fact]
    public async Task User_WhoCanReadTheRight_GetsItsDocument()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Insider());

        var result = await source.ReadAsync(IpFactsScenario.Walled, Now, UserCaller());

        result.Status.Should().Be(IpFactReadStatus.Found);
        result.Document!.Value.GetProperty("rightId").GetString().Should().Be(IpFactsScenario.Walled.ToString("D"));
    }

    [Fact]
    public async Task User_WhoCannotReadTheRight_GetsForbidden_NeverADocument_AndTheRightIsNeverRead()
    {
        var scenario = new IpFactsScenario();
        var (source, _) = SourceFor(scenario, s => s.Outsider());

        var result = await source.ReadAsync(IpFactsScenario.Walled, Now, UserCaller());

        result.Status.Should().Be(IpFactReadStatus.Forbidden);
        result.Document.Should().BeNull("a right the caller cannot read is never answered with a document with nulled facts");
        scenario.World.Queried.Should().NotContain("sprk_ipright", "the access check comes before any read of the right");
        scenario.World.Queried.Should().NotContain("sprk_iprightlink");
    }

    [Fact]
    public async Task User_AskingForARightThatDoesNotExist_GetsTheSameAnswerAsForAWalledRight()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        var walled = await source.ReadAsync(IpFactsScenario.Walled, Now, UserCaller());
        var missing = await source.ReadAsync(IpFactsScenario.Unknown, Now, UserCaller());

        missing.Status.Should().Be(walled.Status, "nothing shows whether a walled right exists (uac-r2 §3c)");
        missing.Document.Should().BeNull();
    }

    [Fact]
    public async Task User_WhoseAccessAnswerIsUnknown_OrWhoIsNotASystemUser_IsRefused_FailClosed()
    {
        var scenario = new IpFactsScenario();
        // The app-only question is answered "unknown" (null), which is not "Read".
        var (unanswered, _) = SourceFor(scenario, s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprights", IpFactsScenario.Open, null));
        (await unanswered.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);

        var (insider, _) = SourceFor(scenario, s => s.Insider());
        (await insider.ReadAsync(IpFactsScenario.Open, Now, UserCaller(Guid.NewGuid()))).Status
            .Should().Be(IpFactReadStatus.Forbidden, "an object id with no systemuser has no access");
        (await insider.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForUser(new ClaimsPrincipal(new ClaimsIdentity())))).Status
            .Should().Be(IpFactReadStatus.Forbidden, "a caller with no object id has no access");
    }

    [Fact]
    public async Task ARightWithoutAFamily_EndsForAUserAsAnUnansweredQuestion_BeforeAnythingElseIsRead_AndABackgroundRunGetsItsDocument()
    {
        var scenario = new IpFactsScenario();
        scenario.World.Row("sprk_ipright", IpFactsScenario.Open).Attributes.Remove("sprk_familyid");
        var log = new WarningLog();
        var (source, _) = SourceFor(scenario, s => s.Insider(), log);

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Should().BeSameAs(IpFactReadResult.Forbidden);
        log.Warnings.Should().Equal([$"IP facts refused | RightId: {IpFactsScenario.Open} | Code: ip_facts.no_family_named"], "the right and the code, and nothing about the person");
        (await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open), CancellationToken.None))
            .Should().BeSameAs(IpFactReadResult.Forbidden);
        scenario.World.Queried.Distinct().Should().BeEquivalentTo(["systemuser", "sprk_ipright"], "after who asks and the right itself nothing is read for the document");

        var batch = () => source.ReadManyAsync([IpFactsScenario.ReadableTarget, IpFactsScenario.Open], Now, UserCaller());
        await batch.Should().ThrowAsync<IpFactAccessUnansweredException>("it is the same as a question that got no answer, and not a 'no'");

        var candidates = new FactResolverCandidateAccess(
            new ServiceCollection().AddSingleton<IFactResolver>(new IpFactResolver(source, NullLogger<IpFactResolver>.Instance)).BuildServiceProvider(), TimeProvider.System);
        (await candidates.CanCallerReadAsync(IpFactsScenario.Open, UserPrincipal(), CancellationToken.None)).Should().BeFalse("a candidate of the right is not shown to them");

        log.Warnings.Clear();
        (await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Status.Should().Be(IpFactReadStatus.Found);
        log.Warnings.Should().BeEmpty();
    }

    private sealed class WarningLog : ILogger<IpFactSource>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    // =====================================================================================
    // Absent everywhere: the outsider's answer is the insider's minus the walled items
    // =====================================================================================

    [Fact]
    public async Task ALinkToAWalledRightOfAnotherFamily_IsInTheInsidersDocument_AndAbsentFromTheOutsiders_WhichIsTheInsidersMinusIt()
    {
        var insider = await ReadOpenAsync(s => s.Insider());
        var outsider = await ReadOpenAsync(s => s.Outsider());

        // Must fire: the insider's links name both targets.
        Links(insider).Select(l => l.GetProperty("otherRightId").GetString())
            .Should().BeEquivalentTo(IpFactsScenario.ReadableTarget.ToString("D"), IpFactsScenario.WalledTarget.ToString("D"));

        // Must not fire: the outsider's links name the readable target only, and the walled right is named nowhere in the document.
        Links(outsider).Select(l => l.GetProperty("otherRightId").GetString()).Should().Equal(IpFactsScenario.ReadableTarget.ToString("D"));
        var raw = outsider.GetRawText();
        raw.Should().NotContain(IpFactsScenario.WalledTarget.ToString("D"));
        raw.Should().NotContain(IpFactsScenario.WalledLink.ToString("D"));

        // The outsider's document is the insider's minus the walled link: nothing counts it, and every other fact is the same.
        var expected = WithoutLink(insider, IpFactsScenario.WalledLink);
        Normal(outsider).Should().Be(expected, "an outsider's result equals an insider's result minus the walled items");
    }

    // =====================================================================================
    // Batch: per right, omitted entirely, nothing counted
    // =====================================================================================

    [Fact]
    public async Task Batch_ForAnOutsider_OmitsTheWalledAndTheUnknownRightsEntirely_AndEqualsTheInsidersMinusTheWalledOnes()
    {
        var ids = new[] { IpFactsScenario.Open, IpFactsScenario.Walled, IpFactsScenario.Unknown, IpFactsScenario.ReadableTarget };
        var (insiderSource, _) = SourceFor(new IpFactsScenario(), s => s.Insider());
        var (outsiderSource, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        var insider = await insiderSource.ReadManyAsync(ids, Now, UserCaller());
        var outsider = await outsiderSource.ReadManyAsync(ids, Now, UserCaller());

        // Must fire: the insider reads every right that exists.
        insider.Select(d => d.RightId).Should().Equal(IpFactsScenario.Open, IpFactsScenario.Walled, IpFactsScenario.ReadableTarget);

        // Must not fire: the outsider's list lacks the walled and the unknown right, with no placeholder, count or gap.
        outsider.Select(d => d.RightId).Should().Equal(IpFactsScenario.Open, IpFactsScenario.ReadableTarget);
        outsider.Should().HaveCount(2);
        JsonSerializer.Serialize(outsider.Select(d => d.Document)).Should().NotContain(IpFactsScenario.Walled.ToString("D"));
        outsider.Select(d => Normal(d.Document)).Should().Equal(
            insider.Where(d => d.RightId != IpFactsScenario.Walled).Select(d => WithoutLink(d.Document, IpFactsScenario.WalledLink)));
    }

    [Fact]
    public async Task Batch_ForAUserWithNoSystemUser_IsEmpty()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Insider());

        var result = await source.ReadManyAsync([IpFactsScenario.Open], Now, UserCaller(Guid.NewGuid()));

        result.Should().BeEmpty();
    }

    // =====================================================================================
    // A background run: reads walled rights, by design (uac-r2 §4)
    // =====================================================================================

    [Fact]
    public async Task BackgroundRun_ReadsTheWalledRight_AndItsLinks_WithoutAskingAnyUsersAccess()
    {
        var scenario = new IpFactsScenario();
        var (source, probe) = SourceFor(scenario, s => s.Outsider());

        var result = await source.ReadAsync(IpFactsScenario.Walled, Now, FactCaller.ForBackgroundRun());
        var open = await source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());

        result.Status.Should().Be(IpFactReadStatus.Found, "a background fact read sees walled rights");
        Links(open.Document!.Value).Select(l => l.GetProperty("otherRightId").GetString())
            .Should().Contain(IpFactsScenario.WalledTarget.ToString("D"), "a background run sees the walled link too");
        probe.AppOnlyCalls.Should().BeEmpty("a background run asks no user's access");
    }

    [Fact]
    public async Task BackgroundRun_AskingForARightThatDoesNotExist_GetsNotFound_NeverADocument()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        var result = await source.ReadAsync(IpFactsScenario.Unknown, Now, FactCaller.ForBackgroundRun());

        result.Status.Should().Be(IpFactReadStatus.NotFound);
        result.Document.Should().BeNull();
    }

    [Fact]
    public async Task Batch_ForABackgroundRun_ReadsTheWalledRight_AndOmitsOnlyTheUnknownOne()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        var result = await source.ReadManyAsync(
            [IpFactsScenario.Open, IpFactsScenario.Walled, IpFactsScenario.Unknown], Now, FactCaller.ForBackgroundRun());

        result.Select(d => d.RightId).Should().Equal(IpFactsScenario.Open, IpFactsScenario.Walled);
    }

    // =====================================================================================
    // The route's path: the filter has already asked Read; the related-right check still applies
    // =====================================================================================

    [Fact]
    public async Task ReadAfterAccessCheck_KeepsTheRelatedRightCheck_ForTheOutsider()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        var result = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open), CancellationToken.None);

        result.Status.Should().Be(IpFactReadStatus.Found);
        Links(result.Document!.Value).Should().ContainSingle();
    }

    [Fact]
    public async Task ReadAfterAccessCheck_ForACallerWithNoSystemUser_IsForbidden()
    {
        var (source, _) = SourceFor(new IpFactsScenario(), s => s.Insider());

        var result = await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open, user: UserPrincipal(Guid.NewGuid())), CancellationToken.None);

        result.Status.Should().Be(IpFactReadStatus.Forbidden);
    }

    // =====================================================================================
    // A parent or child filed under ANOTHER family is held to the same Read check (the parent lookup is not a wall edge)
    // =====================================================================================

    [Fact]
    public async Task AParentOfAnotherFamily_IsShownToAnInsider_AndAbsentFromAnOutsiders_WhoseChainEndsThere()
    {
        Func<IpFactsScenario> scenario = () =>
        {
            var s = new IpFactsScenario();
            s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.WalledTarget);
            return s;
        };
        var (insiderSource, _) = SourceFor(scenario(), s => s.Insider());
        var (outsiderSource, _) = SourceFor(scenario(), s => s.Outsider());

        var insider = (await insiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;
        var outsider = (await outsiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;

        insider.GetProperty("parent").ValueKind.Should().Be(JsonValueKind.Object, "the insider may read the parent");
        insider.GetProperty("parentChain").GetArrayLength().Should().Be(1);
        outsider.GetProperty("parent").ValueKind.Should().Be(JsonValueKind.Null, "an outsider's chain ends before the walled parent");
        outsider.GetProperty("parentChain").GetArrayLength().Should().Be(0);
        outsider.GetRawText().Should().NotContain(IpFactsScenario.WalledTarget.ToString("D"));
    }

    [Fact]
    public async Task AChildOfAnotherFamily_IsShownToAnInsider_AndAbsentFromAnOutsiders_DesignationsList()
    {
        Func<IpFactsScenario> scenario = () =>
        {
            var s = new IpFactsScenario();
            // A Madrid designation of the open right, filed under another family and behind the wall.
            var designationType = Guid.Parse("a0610000-0000-4000-8000-0000000000d9");
            s.World.Add("sprk_ipfilingtype_ref", designationType, ("sprk_code", "XX-TM-MD"), ("sprk_route", InMemoryEntityWorld.Opt(659490008)),
                ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_iptype", InMemoryEntityWorld.Opt(659490003)), ("sprk_contentversion", "ip-ref-test.1"));
            var walled = s.World.Row("sprk_ipright", IpFactsScenario.WalledTarget);
            walled["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open);
            walled["sprk_filingtypeid"] = InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", designationType);
            return s;
        };
        var (insiderSource, _) = SourceFor(scenario(), s => s.Insider());
        var (outsiderSource, _) = SourceFor(scenario(), s => s.Outsider());

        var insider = (await insiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;
        var outsider = (await outsiderSource.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Document!.Value;

        insider.GetProperty("designations").GetArrayLength().Should().Be(1);
        outsider.GetProperty("designations").GetArrayLength().Should().Be(0);
        outsider.GetRawText().Should().NotContain(IpFactsScenario.WalledTarget.ToString("D"));
    }

    // =====================================================================================
    // The family is read too (uac-r2 section 1), and an unanswered question never turns into a partial document
    // =====================================================================================

    [Fact]
    public async Task User_WithReadOnTheRight_ButNotOnItsFamily_IsForbidden_AndTheInsiderIsNot()
    {
        var (blocked, _) = SourceFor(new IpFactsScenario(), s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", IpFactsScenario.FamilyId, AccessRights.None));
        var (open, _) = SourceFor(new IpFactsScenario(), s => s.Insider());

        var denied = await blocked.ReadAsync(IpFactsScenario.Open, Now, UserCaller());
        denied.Status.Should().Be(IpFactReadStatus.Forbidden);
        denied.Document.Should().BeNull("a right of a family the caller cannot read is never answered, with or without facts");
        (await blocked.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status.Should().Be(IpFactReadStatus.Forbidden);
        (await blocked.ReadManyAsync([IpFactsScenario.Open], Now, UserCaller())).Should().BeEmpty("a batch omits it");
        (await open.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Found);
    }

    [Fact]
    public async Task User_WhoseAccessAnswerAboutALinkedRightIsUnknown_GetsForbidden_NotADocumentMissingThatLink()
    {
        var (unknown, _) = SourceFor(new IpFactsScenario(), s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprights", IpFactsScenario.WalledTarget, null));
        var (none, _) = SourceFor(new IpFactsScenario(), s => s.Outsider());

        (await unknown.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden, "no answer is not no access: the read is refused whole");
        (await unknown.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status.Should().Be(IpFactReadStatus.Forbidden);
        (await none.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Found, "a definite 'none' omits the link and answers");
    }

    // =====================================================================================
    // The family is the right's own, now; one that cannot be read is neither "none" nor "not found" (rules engine task 405ag, slice 6)
    // =====================================================================================

    /// <summary>The family's row does not come back, or the query for it fails.</summary>
    private static IpFactsScenario WithUnreadableFamily(bool faults)
    {
        var scenario = new IpFactsScenario();
        if (faults)
        {
            scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(Moq.It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipfamily"), Moq.It.IsAny<CancellationToken>()))
                .Returns((Microsoft.Xrm.Sdk.Query.QueryExpression _, CancellationToken ct) => Task.FromException<Microsoft.Xrm.Sdk.EntityCollection>(
                    ct.IsCancellationRequested ? new OperationCanceledException(ct) : new TimeoutException("dataverse")));
        }
        else
        {
            scenario.World.Remove("sprk_ipfamily", IpFactsScenario.FamilyId);
        }

        return scenario;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableFamily_IsThrown_ToABackgroundRun_AndToAPersonWhoMayReadTheRightAndTheFamily(bool faults)
    {
        var scenario = WithUnreadableFamily(faults);
        var (source, _) = SourceFor(scenario, s => s.Insider());

        var reads = new Func<Task>[]
        {
            () => source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun()),
            () => source.ReadAsync(IpFactsScenario.Open, Now, UserCaller()),
            () => source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, IpFactHarness.RouteContext(IpFactsScenario.Open), CancellationToken.None),
            () => source.ReadManyAsync([IpFactsScenario.Open], Now, FactCaller.ForBackgroundRun()),
        };

        foreach (var read in reads)
            (await read.Should().ThrowAsync<IpFamilyUnreadException>()).Which.Message.Should().NotContain(IpFactsScenario.FamilyId.ToString("D"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableFamily_IsTheSameForbidden_ToAPersonWhoMayNotReadTheRightOrTheFamily(bool faults)
    {
        foreach (var answer in new AccessRights?[] { AccessRights.None, null })
        {
            foreach (var (set, id) in new[] { ("sprk_iprights", IpFactsScenario.Open), ("sprk_ipfamilies", IpFactsScenario.FamilyId) })
            {
                var (source, _) = SourceFor(WithUnreadableFamily(faults), s => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, set, id, answer));

                (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Should().BeSameAs(IpFactReadResult.Forbidden, "{0}, {1}", set, answer);
            }
        }
    }

    [Fact]
    public async Task AReadTheCallerCancels_IsCancelled_NotAnUnreadableFamily()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var (source, _) = SourceFor(WithUnreadableFamily(faults: true), s => s.Insider());

        var read = () => source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun(), cancelled.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task User_IsAskedAboutTheRightsFamilyNow_NotTheOneItWasIn()
    {
        var scenario = new IpFactsScenario();
        scenario.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_familyid"] = InMemoryEntityWorld.Ref("sprk_ipfamily", IpFactsScenario.OtherFamilyId);
        CallerRecordAccessProbeDouble Without(Guid family) =>
            scenario.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", family, AccessRights.None);

        (await SourceFor(scenario, _ => Without(IpFactsScenario.OtherFamilyId)).Source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
        var read = await SourceFor(scenario, _ => Without(IpFactsScenario.FamilyId)).Source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());
        read.Status.Should().Be(IpFactReadStatus.Found);
        read.Document!.Value.GetProperty("family").GetProperty("id").GetString().Should().Be(IpFactsScenario.OtherFamilyId.ToString("D"));
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static async Task<JsonElement> ReadOpenAsync(Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe)
    {
        var (source, _) = SourceFor(new IpFactsScenario(), probe);
        var result = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());
        result.Status.Should().Be(IpFactReadStatus.Found);
        return result.Document!.Value;
    }

    private static string Normal(JsonElement document) => System.Text.Json.Nodes.JsonNode.Parse(document.GetRawText())!.ToJsonString();

    private static IEnumerable<JsonElement> Links(JsonElement document) => document.GetProperty("links").EnumerateArray();

    /// <summary>The document's JSON with the link of <paramref name="linkId"/> removed from <c>links</c> (the outsider's expected answer).</summary>
    private static string WithoutLink(JsonElement document, Guid linkId)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(document.GetRawText())!.AsObject();
        var links = node["links"]!.AsArray();
        foreach (var link in links.Where(l => l!["linkId"]!.GetValue<string>() == linkId.ToString("D")).ToList())
            links.Remove(link);
        return node.ToJsonString();
    }

    private static (IpFactSource Source, CallerRecordAccessProbeDouble Probe) SourceFor(
        IpFactsScenario scenario, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe, ILogger<IpFactSource>? log = null)
    {
        var access = probe(scenario);
        var runs = new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System,
            NullLogger<IpWizardRunWriter>.Instance);
        return (new IpFactSource(scenario.World.Entities.Object, access, runs, IpReinstatementSamples.Reader(scenario.World.Entities.Object), log ?? NullLogger<IpFactSource>.Instance), access);
    }

    private static ClaimsPrincipal UserPrincipal(Guid? oid = null) =>
        new(new ClaimsIdentity([new Claim("oid", (oid ?? IpFactsScenario.CallerOid).ToString("D"))], "test"));

    private static FactCaller UserCaller(Guid? oid = null) => FactCaller.ForUser(UserPrincipal(oid));
}
