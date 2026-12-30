using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.SystemAlerts;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The e-mail of a Critical system alert (admin-monitoring-list-r1 FR-25, NFR-01, NFR-02), through the real
/// <see cref="CommunicationService"/> over a fake Graph transport: who gets it, once per opening, and that no mail holds up a bell or
/// another mail.
/// </summary>
public sealed class SystemAlertEmailTests
{
    private const string Mailbox = "alerts@sender.test";
    private const string RecipientDomain = "@example.test";
    private const string QueueName = "sdap-jobs";
    private const string Title = "Test <queue> stopped & waiting: ";
    private const string WhatToDo = "Start it again, then look at \"Times Seen\" <here>.";

    /// <summary>Only so that a broken time limit fails a test instead of blocking the run. No test waits for it.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly Guid Team = Guid.Parse("021a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid First = Person(1);
    private static readonly Guid Second = Person(2);
    private static readonly Guid Third = Person(3);

    private static readonly SystemAlertCode Critical = Code(SystemAlertSeverity.Critical);
    private static readonly AlertSubject Queue = AlertSubject.Queue(QueueName, [QueueName])!;

    private readonly InMemoryDataverse _rows = new();
    private readonly ConcurrentQueue<Entity> _bells = new();
    private readonly ConcurrentQueue<Entity> _records = new();
    private readonly Mock<ISystemUserIdentityResolver> _identities = new();
    private readonly Mock<ICommunicationEnrichmentService> _enrichment = new();
    private readonly CallerRecordAccessProbeDouble _probe = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 4, 5, 30, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider _logs = new();
    private readonly GraphDouble _graph = new();
    private readonly List<Entity> _members = [];

    /// <summary>The answer to the read of the receive-enabled communication accounts.</summary>
    private Func<Task<Entity[]>> _receiving = () => Task.FromResult(Array.Empty<Entity>());

    private int _receivingReads;

    /// <summary>Runs before a bell is written, with its recipient.</summary>
    private Action<Guid>? _beforeBell;

    /// <summary>Runs after a bell or a mail was recorded.</summary>
    private Action? _afterMessage;

    public SystemAlertEmailTests()
    {
        _rows.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection(query.EntityName switch
            {
                "team" =>
                [
                    new Entity("team", Team)
                    {
                        ["name"] = "System alerts",
                        ["teamtype"] = new OptionSetValue(1),
                        ["isdefault"] = false,
                        ["systemmanaged"] = false,
                    },
                ],
                "teamroles" or "principalobjectaccess" => [],
                "systemuser" => _members.ToList(),
                _ => throw new InvalidOperationException($"unexpected query on {query.EntityName}"),
            }));
        _rows.Mock.Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity bell, CancellationToken _) =>
            {
                _beforeBell?.Invoke(RecipientOf(bell));
                _bells.Enqueue(bell);
                _afterMessage?.Invoke();
                return Guid.NewGuid();
            });
        _rows.Mock.Setup(s => s.CreateAsync(It.Is<Entity>(e => e.LogicalName == "sprk_communication"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity record, CancellationToken _) =>
            {
                _records.Enqueue(record);
                return Guid.NewGuid();
            });
        _graph.AfterMail = () => _afterMessage?.Invoke();
        AddPeople(3);
    }

    // ── Who, and what ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_CriticalOpening_SendsEachMemberOneOwnMailWithTheFixedTextsAndTheLinkOfTheBell()
    {
        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().BeEquivalentTo([First, Second, Third]);
        MailedPeople().Should().BeEquivalentTo([First, Second, Third], "each mail has one person in To and nobody else");

        var bellLink = JsonDocument.Parse(_bells.First().GetAttributeValue<string>("data")).RootElement
            .GetProperty("actions")[0].GetProperty("data").GetProperty("url").GetString()!;
        _graph.Mails.Should().OnlyContain(mail => mail.Subject == Title + QueueName && mail.Body ==
            "<p>Test &lt;queue&gt; stopped &amp; waiting: sdap-jobs</p>"
            + "<p>Start it again, then look at &quot;Times Seen&quot; &lt;here&gt;.</p>"
            + "<p><a href=\"https://org.crm.test" + bellLink.Replace("&", "&amp;") + "\">Open the alert</a></p>"
            + "<p>Do not reply to this e-mail.</p>");
        LogsHoldNoAddress();
    }

    [Fact]
    public async Task RaiseAsync_CriticalOpening_LeavesNoCopyOfTheMail()
    {
        await Raise(Service(), Critical);

        _graph.Mails.Should().HaveCount(3).And.OnlyContain(mail => !mail.SavedToSentItems);
        _records.Should().BeEmpty("who may read communications is not who may read the list");
        _enrichment.Invocations.Should().BeEmpty("an alert is not indexed or triaged");
    }

    [Fact]
    public async Task RaiseAsync_CriticalRepeatsThenANewOpening_MailsOncePerOpening()
    {
        var service = Service();

        await Raise(service, Critical);
        await Raise(service, Critical);
        await Raise(service, Critical);
        _graph.Mails.Should().HaveCount(3, "each of the three people has one mail, however often the problem repeats");

        await service.ResolveAsync(Critical, Queue);
        await Raise(service, Critical);
        _graph.Mails.Should().HaveCount(6);
    }

    [Theory]
    [InlineData(SystemAlertSeverity.Warning, 3)]
    [InlineData(SystemAlertSeverity.Information, 0)]
    public async Task RaiseAsync_NotCritical_SendsNoMail(SystemAlertSeverity severity, int bells)
    {
        await Raise(Service(), Code(severity));

        _bells.Should().HaveCount(bells);
        _graph.Mails.Should().BeEmpty();
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("external")]
    [InlineData("no read")]
    public async Task RaiseAsync_OnePersonFailsACheck_OnlyThatPersonGetsNoMail(string check)
    {
        switch (check)
        {
            case "disabled": _members[1]["isdisabled"] = true; break;
            case "external": _identities.Setup(i => i.IsExternalAsync(Second, It.IsAny<CancellationToken>())).ReturnsAsync(true); break;
            case "no read": _probe.AppOnlyHeldPrivileges[(Second, SystemAlertRecipients.ReadPrivilege)] = false; break;
        }

        await Raise(Service(), Critical);

        MailedPeople().Should().BeEquivalentTo([First, Third]);
    }

    [Theory]
    [InlineData(null, "no-address")]
    [InlineData("two@example.test; other@example.test", "no-address")]
    [InlineData("person@elsewhere.test", "other-domain")]
    public async Task RaiseAsync_NoUsableAddress_BellButNoMailAndOneLogLineWithoutTheAddress(string? address, string reason)
    {
        SeedUser(Second, address);

        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().Contain(Second);
        MailedPeople().Should().BeEquivalentTo([First, Third]);
        _logs.Entries.Where(e => e.Message.Contains("no e-mail")).Should().ContainSingle()
            .Which.Message.Should().Contain(Second.ToString()).And.Contain(reason);
        _logs.AllText().Should().NotContain("elsewhere.test");
        LogsHoldNoAddress();
    }

    [Theory]
    [InlineData("second_home.test#EXT#@host.onmicrosoft.com", "second@home.test", true)]
    [InlineData("second_person_home.test#ext#@host.onmicrosoft.com", "second@HOME.test", true)]
    [InlineData("second_home.test#EXT#@host.onmicrosoft.com", "second@elsewhere.test", false)]
    [InlineData("second_home.test#EXT#@host.onmicrosoft.com", "second@host.onmicrosoft.com", false)]
    [InlineData("second#EXT#@host.onmicrosoft.com", "second@host.onmicrosoft.com", false)]
    public async Task RaiseAsync_Guest_GetsTheMailOnlyAtTheHomeDomain(string signInName, string address, bool mailed)
    {
        SeedUser(Second, address, signInName);

        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().Contain(Second);
        _graph.Mails.SelectMany(mail => mail.Recipients).Should()
            .BeEquivalentTo(mailed ? [AddressOf(First), address, AddressOf(Third)] : new[] { AddressOf(First), AddressOf(Third) });
        _logs.Entries.Count(e => e.Message.Contains("no e-mail") && e.Message.Contains("other-domain")).Should().Be(mailed ? 0 : 1);
        _logs.AllText().Should().NotContainEquivalentOf(address);
    }

    // ── Mailboxes that Spaarke reads ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_AddressIsAMailboxSpaarkeReads_BellButNoMailAndOneLogLine()
    {
        SeedUser(Second, "p02+alerts" + RecipientDomain);
        _receiving = () => Task.FromResult(new[]
        {
            new Entity("sprk_communicationaccount", Guid.NewGuid()) { ["sprk_emailaddress"] = AddressOf(Second).ToUpperInvariant() },
        });

        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().Contain(Second);
        _graph.Mails.SelectMany(mail => mail.Recipients).Should().BeEquivalentTo([AddressOf(First), AddressOf(Third)]);
        _logs.Entries.Where(e => e.Message.Contains("no e-mail")).Should().ContainSingle()
            .Which.Message.Should().Contain(Second.ToString()).And.Contain("read-by-spaarke");
        _receivingReads.Should().Be(1, "the accounts are read once per alert, not per person");
        LogsHoldNoAddress();
    }

    [Fact]
    public async Task RaiseAsync_AccountsCannotBeRead_EveryBellButNoMailAndOneLogLine()
    {
        _receiving = () => Task.FromException<Entity[]>(new InvalidOperationException("dataverse-fault"));

        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().BeEquivalentTo([First, Second, Third]);
        _graph.Mails.Should().BeEmpty();
        _logs.Entries.Where(e => e.Message.Contains("no e-mail")).Should().ContainSingle()
            .Which.Message.Should().Contain("accounts could not be read").And.Contain(nameof(InvalidOperationException));
        _receivingReads.Should().Be(1);
        _logs.AllText().Should().NotContain("dataverse-fault");
    }

    [Fact]
    public async Task RaiseAsync_ReadingTheAccountsNeverEnds_EveryBellArrivesAndTheCallEndsAtTheLimitOfTheBells()
    {
        AddPeople(20); // more than are handled at the same time
        var never = new TaskCompletionSource<Entity[]>();
        _receiving = () => never.Task;
        var bells = WhenSent(bells: 20, mails: 0);

        var call = Raise(Service(), Critical);
        await bells.WaitAsync(Guard);

        call.IsCompleted.Should().BeFalse("the mails still have time");
        _time.Advance(TimeSpan.FromSeconds(30));
        await call.WaitAsync(Guard);
        _graph.Mails.Should().BeEmpty();
        never.SetResult([]);
    }

    // ── Faults and time ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RaiseAsync_OneMailFails_TheOthersArriveAndItIsNotSentAgain()
    {
        _graph.Answer = to => Task.FromResult(to == AddressOf(Second) ? HttpStatusCode.InternalServerError : HttpStatusCode.Accepted);
        var service = Service();

        await Raise(service, Critical);
        _graph.Answer = _ => Task.FromResult(HttpStatusCode.Accepted);
        await Raise(service, Critical);

        _bells.Should().HaveCount(3);
        MailedPeople().Should().BeEquivalentTo([First, Third]);
        _logs.Entries.Where(e => e.Message.StartsWith("System alert", StringComparison.Ordinal) && e.Message.Contains("not sent"))
            .Should().ContainSingle().Which.Message.Should().Contain(Second.ToString()).And.Contain("GRAPH_SEND_FAILED");
        LogsHoldNoAddress();
    }

    [Fact]
    public async Task RaiseAsync_OneBellFails_ThatPersonStillGetsTheMail()
    {
        _beforeBell = user =>
        {
            if (user == Second)
            {
                throw new InvalidOperationException("dataverse-fault");
            }
        };

        await Raise(Service(), Critical);

        _bells.Select(RecipientOf).Should().BeEquivalentTo([First, Third]);
        MailedPeople().Should().BeEquivalentTo([First, Second, Third]);
    }

    [Fact]
    public async Task RaiseAsync_OneMailNeverEnds_TheOthersArriveAndTheCallEndsAtTheLimitOfTheBells()
    {
        var never = new TaskCompletionSource<HttpStatusCode>();
        _graph.Answer = to => to == AddressOf(Second) ? never.Task : Task.FromResult(HttpStatusCode.Accepted);
        var others = WhenSent(bells: 3, mails: 2);

        var call = Raise(Service(), Critical);
        await others.WaitAsync(Guard);
        _time.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromTicks(1));
        call.IsCompleted.Should().BeFalse();
        _time.Advance(TimeSpan.FromTicks(1));
        await call.WaitAsync(Guard);

        MailedPeople().Should().BeEquivalentTo([First, Third]);
        _logs.AllText().Should().Contain("not all bells and e-mails sent within 30 s: given up");
        never.SetResult(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task RaiseAsync_NoMailEnds_EveryBellStillArrives()
    {
        AddPeople(20); // more than are handled at the same time
        var never = new TaskCompletionSource<HttpStatusCode>();
        _graph.Answer = _ => never.Task;
        var bells = WhenSent(bells: 20, mails: 0);

        var call = Raise(Service(), Critical);
        await bells.WaitAsync(Guard);

        call.IsCompleted.Should().BeFalse("the mails still have time");
        _time.Advance(TimeSpan.FromSeconds(30));
        await call.WaitAsync(Guard);
        never.SetResult(HttpStatusCode.Accepted);
    }

    // ── Doubles ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The test needs a code of each severity, and the list of the product is closed: the constructor is private so that no producer can add texts of
    /// its own. The test reaches it here instead of opening it; the code does not get on <see cref="SystemAlertCode.All"/>.
    /// </summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern SystemAlertCode NewCode(
        SystemAlertArea area, string kind, SystemAlertSeverity severity, AlertSubjectKind subjectKind, string title, string whatToDo, string? link);

    private static SystemAlertCode Code(SystemAlertSeverity severity) => NewCode(
        SystemAlertArea.Queues, "test", severity, AlertSubjectKind.Queue, Title + SystemAlertCode.NamePlace, WhatToDo, link: null);

    private static Task Raise(SystemAlertService service, SystemAlertCode code) => service.RaiseAsync(code, Queue);

    private SystemAlertService Service()
    {
        var accounts = new Mock<ICommunicationDataverseService>();
        accounts.Setup(d => d.QueryCommunicationAccountsAsync(
                It.Is<string>(filter => filter.Contains("sprk_receiveenabled eq true")), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(ref _receivingReads);
                return _receiving();
            });
        var alertOptions = new SystemAlertOptions { Enabled = true, AdministratorTeamId = Team };
        var options = Mock.Of<IOptionsMonitor<SystemAlertOptions>>(monitor => monitor.CurrentValue == alertOptions);
        var scopes = new ServiceCollection()
            .AddTransient<CallerRecordAccessProbe>(_ => _probe)
            .AddSingleton(Communications())
            .AddSingleton(new CommunicationAccountService(
                accounts.Object, _rows.Object, Mock.Of<IDistributedCache>(), _logs.CreateLogger<CommunicationAccountService>()))
            .BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var recipients = new SystemAlertRecipients(
            _rows.Object, new ConfigurationBuilder().Build(), options, _identities.Object, scopes, _logs.CreateLogger<SystemAlertRecipients>());
        return new SystemAlertService(
            _rows.Object, options, recipients, new NotificationService(_rows.Object, _logs.CreateLogger<NotificationService>()), scopes,
            Options.Create(new DataverseOptions { EnvironmentUrl = "https://org.crm.test/" }), _time, _logs.CreateLogger<SystemAlertService>());
    }

    private CommunicationService Communications()
    {
        var options = Options.Create(new CommunicationOptions
        {
            ApprovedSenders = [new ApprovedSenderConfig { Email = Mailbox, DisplayName = "Spaarke", IsDefault = true }],
            DefaultMailbox = Mailbox,
        });
        var accounts = new CommunicationAccountService(
            Mock.Of<IDataverseService>(), Mock.Of<IDataverseService>(), Mock.Of<IDistributedCache>(),
            NullLogger<CommunicationAccountService>.Instance);
        var graph = new Mock<IGraphClientFactory>();
        graph.Setup(f => f.ForApp()).Returns(new GraphServiceClient(new HttpClient(_graph)));
        return new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(graph.Object),
            new ApprovedSenderValidator(options, accounts, Mock.Of<IDistributedCache>(), NullLogger<ApprovedSenderValidator>.Instance),
            Mock.Of<ICommunicationDataverseService>(),
            _rows.Object,
            Mock.Of<IDocumentDataverseService>(),
            accounts,
            null!, // JobSubmissionService: not reached by a mail without attachments
            _enrichment.Object,
            options,
            CoreAncestorResolverFixtures.Inert(),
            new RecordOwnershipResolverDouble(),
            _logs.CreateLogger<CommunicationService>());
    }

    private static Guid Person(int number) => Guid.Parse($"021a0000-0000-4000-8000-{number:D12}");

    private static string AddressOf(Guid person) => $"p{person.ToString()[^2..]}{RecipientDomain}";

    /// <summary>Fills the group up to <paramref name="count"/> people who pass every check and have an address.</summary>
    private void AddPeople(int count)
    {
        for (var number = _members.Count + 1; number <= count; number++)
        {
            var id = Person(number);
            _members.Add(new Entity("systemuser", id) { ["isdisabled"] = false, ["accessmode"] = new OptionSetValue(0) });
            _probe.HoldsAppOnly(id, SystemAlertRecipients.ReadPrivilege);
            SeedUser(id, AddressOf(id));
        }
    }

    private void SeedUser(Guid id, string? address, string? signInName = null) => _rows.Seed(new Entity("systemuser", id)
    {
        ["internalemailaddress"] = address,
        ["domainname"] = signInName ?? "sign-in" + AddressOf(id).ToUpperInvariant(),
    });

    /// <summary>Ends as soon as this many bells and mails have been sent.</summary>
    private Task WhenSent(int bells, int mails)
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _afterMessage = () =>
        {
            if (_bells.Count >= bells && _graph.Mails.Count >= mails)
            {
                sent.TrySetResult();
            }
        };
        return sent.Task;
    }

    private static Guid RecipientOf(Entity bell) => bell.GetAttributeValue<EntityReference>("ownerid").Id;

    /// <summary>The person of each mail that was sent. A mail with another number of recipients than one has no person.</summary>
    private IEnumerable<Guid> MailedPeople() => _graph.Mails.Select(mail =>
        _members.Select(member => member.Id).SingleOrDefault(id => mail.Recipients.SequenceEqual([AddressOf(id)])));

    private void LogsHoldNoAddress() => _logs.AllText().Should().NotContainEquivalentOf(RecipientDomain);

    private sealed record SentMail(IReadOnlyList<string> Recipients, string Subject, string Body, bool SavedToSentItems);

    /// <summary>The Graph transport: records each mail it accepts, with everybody in To, Cc and Bcc.</summary>
    private sealed class GraphDouble : HttpMessageHandler
    {
        public ConcurrentQueue<SentMail> Mails { get; } = new();

        /// <summary>The answer for the mail to this address. It may never come, and it does not listen to a cancellation.</summary>
        public Func<string, Task<HttpStatusCode>> Answer { get; set; } = _ => Task.FromResult(HttpStatusCode.Accepted);

        public Action? AfterMail { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.AbsolutePath.Should().EndWith($"/users/{Uri.EscapeDataString(Mailbox)}/sendMail");
            var root = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            var message = Property(root, "message")!.Value;
            var recipients = new[] { "toRecipients", "ccRecipients", "bccRecipients" }
                .SelectMany(kind => Property(message, kind) is { ValueKind: JsonValueKind.Array } people ? people.EnumerateArray().ToArray() : [])
                .Select(person => Property(Property(person, "emailAddress")!.Value, "address")!.Value.GetString()!)
                .ToList();

            var status = await Answer(recipients[0]);
            if (status == HttpStatusCode.Accepted)
            {
                Mails.Enqueue(new SentMail(
                    recipients,
                    Property(message, "subject")!.Value.GetString()!,
                    Property(Property(message, "body")!.Value, "content")!.Value.GetString()!,
                    Property(root, "saveToSentItems")!.Value.GetBoolean()));
                AfterMail?.Invoke();
            }

            return new HttpResponseMessage(status);
        }

        private static JsonElement? Property(JsonElement element, string name) => element.EnumerateObject()
            .Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
    }
}
