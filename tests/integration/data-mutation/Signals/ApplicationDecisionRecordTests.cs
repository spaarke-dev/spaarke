using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a (uac-r2 ruling, 2026-12-23): the shared check of a Decision Record the application wrote
/// (<see cref="ApplicationDecisionRecord"/>), one case per row of the ruling. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class ApplicationDecisionRecordTests
{
    private static readonly Guid Writer = Guid.Parse("a064e000-0000-4000-8000-0000000000a1");
    private static readonly Guid Registration = Guid.Parse("a064e000-0000-4000-8000-0000000000a2");
    private static readonly Guid Managed = Guid.Parse("a064e000-0000-4000-8000-0000000000a3");
    private static readonly Guid AnotherApplication = Guid.Parse("a064e000-0000-4000-8000-0000000000a4");
    private static readonly Guid Person = Guid.Parse("a064e000-0000-4000-8000-0000000000b1");
    private static readonly Guid RegistrationApp = Guid.Parse("a064e000-0000-4000-8000-0000000000c1");
    private static readonly Guid ManagedApp = Guid.Parse("a064e000-0000-4000-8000-0000000000c2");

    private static readonly IReadOnlySet<Guid> Both = RecordContainerResolver.BffApplicationIdsFrom(Configuration(RegistrationApp, ManagedApp));
    private static readonly IReadOnlySet<Guid> RegistrationOnly = RecordContainerResolver.BffApplicationIdsFrom(Configuration(RegistrationApp, null));
    private static readonly IReadOnlySet<Guid> None = RecordContainerResolver.BffApplicationIdsFrom(Configuration(null, null));

    /// <summary>What a look-up of an application id answers: its user, "absent", "fault", "no answer" or "two".</summary>
    private readonly Dictionary<Guid, string> _users = new() { [RegistrationApp] = "found", [ManagedApp] = "found" };
    private readonly List<Guid> _lookedUp = [];

    private static IConfiguration Configuration(Guid? registration, Guid? managed) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["API_APP_ID"] = registration?.ToString("D"),
            ["AzureAd:ClientId"] = registration?.ToString("D"),
            ["ManagedIdentity:ClientId"] = managed?.ToString("D"),
        })
        .Build();

    private static EntityReference User(Guid id) => new("systemuser", id);

    private static Entity Record(Guid? changedBy = null, Action<Entity>? change = null)
    {
        var record = new Entity("sprk_decisionrecord", Guid.NewGuid()) { ["createdby"] = User(Writer), ["modifiedby"] = User(changedBy ?? Writer) };
        change?.Invoke(record);
        return record;
    }

    private IGenericEntityService Directory()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                query.EntityName.Should().Be("systemuser");
                var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
                condition.AttributeName.Should().Be("applicationid");
                var application = (Guid)condition.Values.Single();
                _lookedUp.Add(application);
                var user = new Entity("systemuser", application == RegistrationApp ? Registration : Managed);
                return Task.FromResult(_users[application] switch
                {
                    "found" => QueriedColumns.Of(query, new EntityCollection([user])),
                    "absent" => new EntityCollection(),
                    "two" => QueriedColumns.Of(query, new EntityCollection([user, new Entity("systemuser", Guid.NewGuid())])),
                    "no answer" => null!,
                    _ => throw new TimeoutException("scripted"),
                });
            });
        return entities.Object;
    }

    private Task<ApplicationDecisionRecordAnswer> Check(
        Entity record, IReadOnlySet<Guid>? applications = null, Func<CancellationToken, Task<Guid>>? writer = null,
        Func<CancellationToken, Task<Guid>>? acceptedCreator = null, CancellationToken ct = default) =>
        ApplicationDecisionRecord.CheckAsync(record, Directory(), writer ?? (_ => Task.FromResult(Writer)), applications ?? Both, ct, acceptedCreator);

    // ── The creator ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the BFF", nameof(ApplicationDecisionRecordAnswer.OtherCreator))]
    [InlineData("a person", nameof(ApplicationDecisionRecordAnswer.OtherCreator))]
    [InlineData("nobody stated", nameof(ApplicationDecisionRecordAnswer.OtherCreator))]
    [InlineData("the writer for a person", nameof(ApplicationDecisionRecordAnswer.CreatedOnBehalf))]
    [InlineData("the writer", nameof(ApplicationDecisionRecordAnswer.Trusted))]
    public async Task OnlyTheOntologyWritersOwnRecord_OnBehalfOfNobody_IsTrusted(string creator, string expected) =>
        (await Check(Record(change: r =>
        {
            switch (creator)
            {
                case "the BFF": r["createdby"] = User(Registration); break;
                case "a person": r["createdby"] = User(Person); break;
                case "nobody stated": r.Attributes.Remove("createdby"); break;
                case "the writer for a person": r["createdonbehalfby"] = User(Person); break;
            }
        }))).ToString().Should().Be(expected);

    [Fact]
    public async Task AReadersOwnAcceptedCreator_IsAcceptedInPlaceOfTheWriter_AndOnlyThere()
    {
        static Task<Guid> Accepted(CancellationToken _) => Task.FromResult(AnotherApplication);
        var record = Record(change: r => r["createdby"] = User(AnotherApplication));

        (await Check(record, acceptedCreator: Accepted)).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
        (await Check(record)).Should().Be(ApplicationDecisionRecordAnswer.OtherCreator);
        (await Check(Record(), acceptedCreator: Accepted)).Should().Be(ApplicationDecisionRecordAnswer.OtherCreator, "it replaces the writer");
        (await Check(record, acceptedCreator: _ => Task.FromResult(Guid.Empty))).Should().Be(ApplicationDecisionRecordAnswer.Unavailable);
        record["modifiedby"] = User(AnotherApplication);
        (await Check(record, acceptedCreator: Accepted)).Should().Be(ApplicationDecisionRecordAnswer.ChangedByAnother, "as the creator only");
    }

    // ── The last change ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARecordTheWriterChangedLast_IsTrusted_WhateverItsModifiedTime_AndNoOneElseIsLookedUp()
    {
        (await Check(Record(change: r =>
        {
            r["createdon"] = new DateTime(2026, 12, 9);
            r["modifiedon"] = new DateTime(2026, 12, 10);
        }))).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
        _lookedUp.Should().BeEmpty();
        ApplicationDecisionRecord.Columns.Should().Equal("createdby", "createdonbehalfby", "modifiedby", "modifiedonbehalfby");
    }

    [Fact]
    public async Task ARecordEitherOfTheBffsApplicationUsersChangedLast_IsTrusted()
    {
        (await Check(Record(Registration))).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
        (await Check(Record(Managed))).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
    }

    [Theory]
    [InlineData("a person")]
    [InlineData("another application")]
    [InlineData("nobody stated")]
    [InlineData("the writer for a person")]
    [InlineData("the BFF for a person")]
    public async Task ARecordAnyoneElseChangedLast_IsNotTrusted(string changer) =>
        (await Check(Record(change: r =>
        {
            switch (changer)
            {
                case "a person": r["modifiedby"] = User(Person); break;
                case "another application": r["modifiedby"] = User(AnotherApplication); break;
                case "nobody stated": r.Attributes.Remove("modifiedby"); break;
                case "the writer for a person": r["modifiedonbehalfby"] = User(Person); break;
                default:
                    r["modifiedby"] = User(Registration);
                    r["modifiedonbehalfby"] = User(Person);
                    break;
            }
        }))).Should().Be(ApplicationDecisionRecordAnswer.ChangedByAnother);

    // ── An identity that is not known ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriterThatCannotBeLookedUp_IsNotDecidedNow(bool faults)
    {
        Task<Guid> Unknown(CancellationToken _) => faults ? throw new InvalidOperationException("scripted") : Task.FromResult(Guid.Empty);

        (await Check(Record(), writer: Unknown)).Should().Be(ApplicationDecisionRecordAnswer.Unavailable);
        (await Check(Record(Registration), writer: Unknown)).Should().Be(ApplicationDecisionRecordAnswer.Unavailable);
        (await Check(Record(change: r => r["createdonbehalfby"] = User(Person)), writer: Unknown))
            .Should().Be(ApplicationDecisionRecordAnswer.CreatedOnBehalf, "the row alone decides that");
    }

    /// <summary>None configured, or none with a user in the environment, is told apart from a look-up that failed; neither is ever trusted.</summary>
    [Theory]
    [InlineData("not configured", nameof(ApplicationDecisionRecordAnswer.NoBffIdentity))]
    [InlineData("fault", nameof(ApplicationDecisionRecordAnswer.Unavailable))]
    [InlineData("absent", nameof(ApplicationDecisionRecordAnswer.NoBffIdentity))]
    public async Task WithNoBffIdentityKnown_OnlyTheWritersLastChangeIsJudged(string why, string expected)
    {
        var applications = why == "not configured" ? None : Both;
        _users[RegistrationApp] = _users[ManagedApp] = why;

        (await Check(Record(), applications)).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
        (await Check(Record(Registration), applications)).ToString().Should().Be(expected);
        (await Check(Record(Person), applications)).ToString().Should().Be(expected);
    }

    [Fact]
    public async Task OneIdentityWithNoUser_AndOneNotLookedUp_IsAFailedLookUp()
    {
        _users[RegistrationApp] = "absent";
        _users[ManagedApp] = "fault";

        (await Check(Record(Person))).Should().Be(ApplicationDecisionRecordAnswer.Unavailable);
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("no answer")]
    [InlineData("two")]
    public async Task WithOneBffIdentityNotLookedUp_AnUnknownChangerIsNotDecidedNow_AndTheOtherIdentityStillCounts(string failure)
    {
        foreach (var (failing, known) in new[] { (RegistrationApp, Managed), (ManagedApp, Registration) })
        {
            _users[RegistrationApp] = _users[ManagedApp] = "found";
            _users[failing] = failure;

            (await Check(Record(Person))).Should().Be(ApplicationDecisionRecordAnswer.Unavailable);
            (await Check(Record(known))).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
            (await Check(Record())).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
        }
    }

    [Fact]
    public async Task AnIdentityThatIsNotConfiguredOrHasNoUser_IsNotAFailedLookUp()
    {
        (await Check(Record(Person), RegistrationOnly)).Should().Be(ApplicationDecisionRecordAnswer.ChangedByAnother);
        _users[ManagedApp] = "absent";
        (await Check(Record(Person))).Should().Be(ApplicationDecisionRecordAnswer.ChangedByAnother);
        (await Check(Record(Registration))).Should().Be(ApplicationDecisionRecordAnswer.Trusted);
    }

    [Fact]
    public async Task TheCallersOwnCancellation_IsRethrown()
    {
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await FluentActions.Awaiting(() => Check(Record(Person), ct: stopped.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
