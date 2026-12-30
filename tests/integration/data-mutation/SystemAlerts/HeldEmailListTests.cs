using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.SystemAlerts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.SystemAlerts;

/// <summary>
/// The list of held e-mails (admin-monitoring-list-r1 FR-27): one <c>communications:held-email</c> row per held e-mail, which a run of
/// <c>system-alert-sweep</c> keeps equal to the queue. The one alert that rings is in <see cref="HeldEmailAlertTests"/>.
/// </summary>
public sealed class HeldEmailListTests
{
    private const string Table = "sprk_systemalert";
    private const string KeyStart = "communications:held-email:";

    private const int Open = 100000000;
    private const int Acknowledged = 100000001;
    private const int Closed = 100000002;

    private static readonly Guid RingingRow = SystemAlertProblem.For(SystemAlertCode.CommunicationsHeld, null)!.RowId;

    private readonly HeldEmailSweepBed _bed = new();

    [Fact]
    public async Task Run_EmailHeldInTwoMessages_HasOneRowWithFixedTextsAndTechnicalIdsOnly()
    {
        var communication = Guid.NewGuid();
        var since = _bed.Time.GetUtcNow().AddHours(-3);
        var first = _bed.Hold("Mail-1", extra: Reason("StorageIncomplete", communication), enqueued: since);
        _bed.Hold("Mail-1", secret: "Kestrel exhibits from counsel@firm.example");

        (await _bed.RunAsync()).Success.Should().BeTrue();

        var row = ListRows().Should().ContainSingle().Which;
        StatusOf(row).Should().Be(Open);
        Text(row, "sprk_name").Should().Be("Inbound e-mail held: not all files are stored");
        Text(row, "sprk_reasoncode").Should().Be("StorageIncomplete");
        Text(row, "sprk_correlationid").Should().Be($"message:{first.SequenceNumber}|communication:{communication:D}");
        // Computed outside this code: SHA-256 of "Mail-1".
        Text(row, "sprk_key").Should().Be(KeyStart + "22c4f642eccfb9b409a9a97a45138413aebd0f615e153c2c40a53ac082f09d58");
        row.GetAttributeValue<int>("sprk_affected").Should().Be(2);
        row.GetAttributeValue<DateTime>("sprk_firstseen").Should().Be(since.UtcDateTime);
        row.GetAttributeValue<OptionSetValue>("sprk_severity").Value.Should().Be((int)SystemAlertSeverity.Information);
        row.Attributes.Values.OfType<string>().Should().NotContain(
            value => value.Contains("Mail-1") || value.Contains("Kestrel") || value.Contains("counsel"));
    }

    [Fact]
    public async Task Run_ThreeEmails_TellsPeopleOfTheOneAlertThatRingsOnly()
    {
        _bed.Hold("mail-1");
        _bed.Hold("mail-2");
        _bed.Hold("mail-3");

        await _bed.RunAsync();

        ListRows().Should().HaveCount(3);
        _bed.Logs.Entries.Select(entry => entry.Message).Where(message => message.Contains("bell", StringComparison.OrdinalIgnoreCase))
            .Should().NotBeEmpty().And.OnlyContain(message => !message.Contains(KeyStart));
        _bed.Logs.Entries.Select(entry => entry.Message).Where(message => message.Contains("e-mail sent", StringComparison.OrdinalIgnoreCase))
            .Should().OnlyContain(message => !message.Contains(KeyStart));
    }

    [Fact]
    public async Task Run_NothingChanged_WritesNoRowOfTheList()
    {
        _bed.Hold("mail-1");
        _bed.Hold("mail-2", reason: "SetByHand counsel@firm.example"); // not on the list of reasons
        await _bed.RunAsync();
        var before = ListWrites().Count();

        await _bed.RunAsync();

        before.Should().Be(2);
        ListWrites().Should().HaveCount(before);
        ListRows().Select(row => Text(row, "sprk_reasoncode")).Should().BeEquivalentTo("Poisoned", "Unknown");
    }

    [Fact]
    public async Task Run_OneEmailSettled_ClosesItsRowOnly_AndHeldAgainOpensTheSameRow()
    {
        _bed.Hold("mail-1");
        _bed.Hold("mail-2");
        await _bed.RunAsync();
        var settled = RowIdOf("mail-1");

        _bed.Bus.Reset();
        _bed.Hold("mail-2");
        await _bed.RunAsync();
        StatusOf(Row(settled)).Should().Be(Closed);
        StatusOf(Row(RowIdOf("mail-2"))).Should().Be(Open);

        _bed.Hold("mail-1");
        await _bed.RunAsync();
        StatusOf(Row(settled)).Should().Be(Open);
        ListRows().Should().HaveCount(2, "the same e-mail keeps its row");
    }

    [Fact]
    public async Task Run_HeldAgainForAnotherReason_ChangesTheOpenRowAndKeepsItsStatus()
    {
        _bed.Hold("mail-1", extra: Reason("LookupFailed"));
        await _bed.RunAsync();
        await EditAsync(RowIdOf("mail-1"), "sprk_alertstatus", new OptionSetValue(Acknowledged));
        _bed.Bus.Reset();
        var again = _bed.Hold("mail-1", extra: Reason("IntakeIncomplete"));

        await _bed.RunAsync();

        var row = ListRows().Should().ContainSingle().Which;
        StatusOf(row).Should().Be(Acknowledged);
        Text(row, "sprk_name").Should().Be("Inbound e-mail held: its request is not complete");
        Text(row, "sprk_correlationid").Should().Be($"message:{again.SequenceNumber}");
        row.GetAttributeValue<DateTime>("sprk_firstseen").Should().Be(again.EnqueuedTime.UtcDateTime, "it is on the queue since then");
    }

    [Fact]
    public async Task Run_RowClosedByAPersonWhileTheEmailIsHeld_OpensItAgain()
    {
        _bed.Hold("mail-1");
        await _bed.RunAsync();
        await EditAsync(RowIdOf("mail-1"), "sprk_alertstatus", new OptionSetValue(Closed));

        await _bed.RunAsync();

        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Open);
    }

    // A row is known by its id only, and is closed only when its id is the one calculated from its key.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_AnotherAlertCarriesTheKeyOfTheList_LeavesItAlone(bool aHeldEmailsKey)
    {
        var other = SystemAlertProblem.For(SystemAlertCode.RulesRunStoppedOther, null)!.RowId;
        _bed.Hold("mail-1");
        await _bed.RunAsync();
        var key = aHeldEmailsKey ? Text(Row(RowIdOf("mail-1")), "sprk_key")! : KeyStart + "edited";
        _bed.Rows.Seed(new Entity(Table, other)
        {
            ["sprk_key"] = key,
            ["sprk_alertstatus"] = new OptionSetValue(Open),
            ["sprk_reasoncode"] = "Poisoned",
        });

        await _bed.RunAsync();
        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Open, "its e-mail is still held, whatever another row says");

        _bed.Bus.Reset();
        await _bed.RunAsync();

        StatusOf(Row(other)).Should().Be(Open);
        _bed.Rows.Writes.Should().NotContain(write => write.Id == other);
        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Closed, "the real row of that key is still handled");
    }

    [Fact]
    public async Task Run_EditedReasonAndNumber_AreWrittenBackAndCloseNothing()
    {
        _bed.Hold("mail-1");
        await _bed.RunAsync();
        await EditAsync(RowIdOf("mail-1"), "sprk_reasoncode", "MessageGone");

        await _bed.RunAsync();

        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Open);
        Text(Row(RowIdOf("mail-1")), "sprk_reasoncode").Should().Be("Poisoned");
    }

    [Theory]
    [InlineData("other:held-email:1")]
    [InlineData(KeyStart + "edited")]
    public async Task Run_KeyOfTheRowChanged_WritesItBackOnceAndTheRowStillCloses(string changed)
    {
        _bed.Hold("mail-1");
        await _bed.RunAsync();
        var key = Text(Row(RowIdOf("mail-1")), "sprk_key");
        await EditAsync(RowIdOf("mail-1"), "sprk_key", changed);

        await _bed.RunAsync();
        Text(Row(RowIdOf("mail-1")), "sprk_key").Should().Be(key);

        var writes = ListWrites().Count();
        await _bed.RunAsync();
        ListWrites().Should().HaveCount(writes);

        _bed.Bus.Reset();
        await _bed.RunAsync();
        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Closed);
    }

    // The count needs a hundred e-mails only, so a later page that cannot be read does not stop the alert that rings.
    [Fact]
    public async Task Run_AHundredHeldAndTheNextPageUnreadable_StillRaisesTheAlertThatRings()
    {
        for (var i = 0; i < 101; i++)
        {
            _bed.Hold($"mail-{i}");
        }

        _bed.Bus.PeekFault = from => from is null ? null : new ServiceBusException("unreachable", ServiceBusFailureReason.ServiceTimeout);

        (await _bed.RunAsync()).Success.Should().BeFalse("the list was not read to its end");

        Row(RingingRow).GetAttributeValue<int>("sprk_affected").Should().Be(100);
        ListRows().Should().BeEmpty();
    }

    // Another server opens a row between the two reads of this run: it is not among the rows read, so this run does not close it.
    [Fact]
    public async Task Run_ReadsTheRowsBeforeTheQueue()
    {
        var order = new List<string>();
        _bed.Rows.Mock.Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == Table), It.IsAny<CancellationToken>()))
            .Callback(() => { order.Add("rows"); _bed.Bus.ReceiverQueues.Clear(); })
            .ReturnsAsync(new EntityCollection());
        _bed.Hold("mail-1");

        await _bed.RunAsync();

        order.Should().ContainSingle();
        _bed.Bus.ReceiverQueues.Should().ContainSingle("the queue is opened after the rows were read");
    }

    [Theory]
    [InlineData("rows")]
    [InlineData("queue")]
    [InlineData("limit")]
    public async Task Run_NotReadToTheEnd_ClosesNothing(string unread)
    {
        _bed.Hold("mail-1");
        await _bed.RunAsync();
        _bed.Bus.Reset();
        switch (unread)
        {
            case "rows":
                _bed.Rows.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException());
                break;
            case "queue":
                _bed.Bus.ReceiverFault = _ => new ServiceBusException("unreachable", ServiceBusFailureReason.ServiceTimeout);
                break;
            default:
                for (var i = 0; i < DeadLetterQueueService.MaxHeldEmailMessages; i++)
                {
                    _bed.Hold("mail-2");
                }

                break;
        }

        var result = await _bed.RunAsync();

        result.Success.Should().Be(unread == "limit");
        StatusOf(Row(RowIdOf("mail-1"))).Should().Be(Open);
    }

    // More open rows than one page of Dataverse holds: all are read, so the settled ones still close.
    [Fact]
    public async Task Run_MoreOpenRowsThanOnePage_ClosesThemAll()
    {
        const int count = 5001;
        for (var i = 0; i < count; i++)
        {
            var problem = SystemAlertProblem.For(
                SystemAlertCode.CommunicationsHeldEmail, AlertSubject.HeldEmail(null, i, SystemAlertReason.HeldEmail("Unknown")))!;
            _bed.Rows.Seed(new Entity(Table, problem.RowId) { ["sprk_key"] = problem.Key, ["sprk_alertstatus"] = new OptionSetValue(Open) });
        }

        (await _bed.RunAsync()).Success.Should().BeTrue();

        ListRows().Should().HaveCount(count).And.OnlyContain(row => StatusOf(row) == Closed);
    }

    // The alert that rings does not depend on the list.
    [Fact]
    public async Task Run_RowsOfTheListUnreadable_StillRaisesTheAlertThatRings()
    {
        _bed.Hold("mail-1");
        _bed.Rows.Mock.Setup(s => s.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == Table), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        (await _bed.RunAsync()).Success.Should().BeFalse();

        StatusOf(Row(RingingRow)).Should().Be(Open);
        ListRows().Should().BeEmpty();
    }

    [Fact]
    public async Task Run_ManyEmails_OpensAHundredRowsAndTheNextRunTheRest()
    {
        for (var i = 0; i < 130; i++)
        {
            _bed.Hold($"mail-{i}");
        }

        await _bed.RunAsync();
        ListRows().Should().HaveCount(100);

        await _bed.RunAsync();
        ListRows().Should().HaveCount(130);
    }

    [Fact]
    public async Task Run_EmailsHeld_TheAlertThatRingsLinksToTheView()
    {
        _bed.Hold("mail-1");

        await _bed.RunAsync();

        Text(Row(RingingRow), "sprk_link").Should().Be(
            "https://org.example.test/main.aspx?appname=sprk_MatterManagement&pagetype=entitylist&etn=sprk_systemalert"
            + "&viewid=%7Bb522f53f-5161-2702-f13b-fa9c39f9314c%7D&viewtype=1039");
        Text(ListRows().Single(), "sprk_link").Should().BeNull();
    }

    private static Dictionary<string, object> Reason(string code, Guid? communication = null)
    {
        var properties = new Dictionary<string, object> { [HeldEmail.ReasonProperty] = code };
        if (communication is { } id)
        {
            properties[HeldEmail.CommunicationIdProperty] = id.ToString("D");
        }

        return properties;
    }

    private static Guid RowIdOf(string mailboxMessageId) => SystemAlertProblem.For(
        SystemAlertCode.CommunicationsHeldEmail,
        AlertSubject.HeldEmail(mailboxMessageId, 0, SystemAlertReason.HeldEmail("Unknown")))!.RowId;

    private Task EditAsync(Guid rowId, string column, object value) =>
        _bed.Rows.Object.UpdateAsync(Table, rowId, new Dictionary<string, object> { [column] = value }, CancellationToken.None);

    private Entity Row(Guid rowId) => _bed.Rows.Get(Table, rowId);

    private IReadOnlyList<Entity> ListRows() =>
        _bed.Rows.All(Table).Where(row => Text(row, "sprk_key")?.StartsWith(KeyStart, StringComparison.Ordinal) == true).ToList();

    private IEnumerable<object> ListWrites() => _bed.Rows.Writes.Where(write => write.Entity == Table && write.Id != RingingRow);

    private static string? Text(Entity row, string column) => row.GetAttributeValue<string>(column);

    private static int? StatusOf(Entity row) => row.GetAttributeValue<OptionSetValue>("sprk_alertstatus")?.Value;
}
