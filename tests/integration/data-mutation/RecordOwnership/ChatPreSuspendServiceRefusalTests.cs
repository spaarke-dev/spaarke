using System.Text.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// field-mapping-server-write-path-r1 task 017 review round 1 (F-2): <c>dataverse.create_record</c> pre-checked only the
/// creator column, <c>sprk_document</c> and the server-written e-billing tables, so a chat create the service refuses at step
/// 2 for a column it owns (the autonumber, a root's container / secure business unit / Access Permission) suspended for the
/// user's confirmation and THEN refused (AIR2-034: a create that can never succeed is refused before it suspends).
/// <see cref="DataverseCreateRecordHandler.ValidateChat"/> — which the confirmation gate runs before it suspends — now asks
/// the service's own pure rule and words the refusal as the post-confirm refusal is, so only the timing changed. Driven
/// through the REAL handler over the scripted caller's Dataverse and the real service.
/// </summary>
/// <remarks>
/// An unregistered table (<c>table_unsupported</c>) is refused only when it is team- or user-owned; that is table metadata, which
/// <c>ValidateChat</c> does not read, so <c>ValidateChatBeforeConfirmAsync</c> reads it and refuses before the dialog (#2485).
/// </remarks>
[Trait("status", "new")]
public sealed class ChatPreSuspendServiceRefusalTests : TypedToolHandlerTestFixture
{
    private static readonly Guid Caller = Guid.Parse("a2460000-0000-4000-8000-0000000017f1");
    private static readonly Guid CallerOid = Guid.Parse("a2460000-0000-4000-8000-0000000017f2");

    private readonly Directory _world = Directory.Standard().WithUser(Caller, CallerOid, Directory.ChildBu);
    private readonly SecureChildOwnershipAiToolTests.ScriptedUserClient _user = new(Caller);
    private readonly Mock<IFieldMappingDataverseService> _appOnly = new(MockBehavior.Strict);
    private readonly List<string> _appCreates = new();
    private readonly List<string> _reads = new();

    public ChatPreSuspendServiceRefusalTests()
    {
        _user.GetOverride = path =>
        {
            _reads.Add(path);
            return null;
        };
        _appOnly
            .Setup(a => a.UpdateRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), null))
            .Callback<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>((t, _, _, _, _) => _appCreates.Add(t))
            .Returns(Task.CompletedTask);
    }

    public static TheoryData<string, string> TheServerOwnedColumnsTheServiceRefuses => new()
    {
        { "sprk_matter", "sprk_matternumber" },
        { "sprk_project", "sprk_projectnumber" },
        { "sprk_budget", "sprk_budgetnumber" },
        { "sprk_event", "sprk_eventnumber" }, // #2515: EVT-{SEQNUM:6}
        { "sprk_matter", "sprk_containerid" },
        { "sprk_matter", SecurableEntityRegistry.SecurityBusinessUnitAttribute },
        { "sprk_project", Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column },
        { "sprk_todo", "ownerid" },
    };

    [Theory]
    [MemberData(nameof(TheServerOwnedColumnsTheServiceRefuses))]
    public void ValidateChat_AColumnTheServiceOwns_IsRefusedBeforeTheConfirmation_InTheWordsOfThePostConfirmRefusal(
        string table, string column)
    {
        var args = Args(table, (column, JsonSerializer.SerializeToElement("x")));

        var validation = Handler().ValidateChat(Context(args), Tool());

        validation.IsValid.Should().BeFalse("a create the service will always refuse is refused before the dialog");
        string.Join(" ", validation.Errors).Should().Contain(column);
        _reads.Should().BeEmpty("the pre-check is pure: no Dataverse call");
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(TheServerOwnedColumnsTheServiceRefuses))]
    public async Task APreSuspendRefusal_IsExactlyThePostConfirmRefusal_CodeAndText(string table, string column)
    {
        var args = Args(table, (column, JsonSerializer.SerializeToElement("x")));

        var validation = Handler().ValidateChat(Context(args), Tool());
        var afterConfirm = await Handler().ExecuteChatAsync(Context(args), Tool(), CancellationToken.None);

        afterConfirm.Success.Should().BeFalse();
        afterConfirm.ErrorCode.Should().Be(DataverseUserClientErrorCodes.AccessDenied,
            "a BlockedColumn refusal keeps its tool code (NFR-07)");
        validation.IsValid.Should().BeFalse();
        string.Join(" ", validation.Errors).Should().Be(afterConfirm.ErrorMessage, "only the timing changed");
        _appCreates.Should().BeEmpty("nothing is created after the confirmation either");
    }

    [Fact]
    public void ValidateChat_AValidCreateOnTheSameTable_StillPassesToItsConfirmation_MustNotFire()
    {
        var args = Args("sprk_matter", ("sprk_mattername", JsonSerializer.SerializeToElement("Acme v. Beta")));

        Handler().ValidateChat(Context(args), Tool()).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_userpreferences", "sprk_matternumber")] // a per-user table: the run-as-user path never reaches the service
    [InlineData("sprk_communicationthread", "ownerid")] // unfiled, it keeps its creator: the run-as-user path
    [InlineData("phonecall", "sprk_matternumber")] // outside the registry: ownership is metadata, unknown to a pure validation
    public void ValidateChat_ATableThatMayTakeTheRunAsUserPath_IsNotPreRefusedByThisCheck_MustNotFire(string table, string column)
    {
        var args = Args(table, (column, JsonSerializer.SerializeToElement("x")));

        Handler().ValidateChat(Context(args), Tool()).IsValid.Should().BeTrue();
    }

    // ── #2485: a table the service does not create is refused before the dialog, by the check that may read ─────────────

    // Through the interface, as the gate's adapter calls it: a signature drift on the handler would fall back to the default.
    private Task<ToolValidationResult> BeforeConfirm(string argumentsJson) =>
        ((IToolHandler)Handler()).ValidateChatBeforeConfirmAsync(Context(argumentsJson), Tool(), CancellationToken.None).AsTask();

    private static readonly string PhoneCall = Args("phonecall", ("subject", JsonSerializer.SerializeToElement("Call back")));

    [Fact]
    public async Task BeforeConfirm_AnOwnedTableTheServiceDoesNotCreate_IsRefused_InTheWordsOfThePostConfirmRefusal()
    {
        var validation = await BeforeConfirm(PhoneCall);
        var afterConfirm = await Handler().ExecuteChatAsync(Context(PhoneCall), Tool(), CancellationToken.None);

        validation.IsValid.Should().BeFalse("the person is never asked to confirm a create that will be refused");
        afterConfirm.Success.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Be(afterConfirm.ErrorMessage, "only the timing changed");
        validation.Errors[0].Should().Contain("'phonecall' records are not created here");
        _appCreates.Should().BeEmpty();
        _user.Posts.Should().BeEmpty("nothing is written on either leg");
    }

    [Fact]
    public async Task BeforeConfirm_AnOrganisationOwnedTable_StillGetsItsDialog_MustNotFire()
    {
        _user.AlsoOrganizationOwned.Add("phonecall");

        (await BeforeConfirm(PhoneCall)).IsValid.Should().BeTrue("the user's own create is valid there");
    }

    [Theory]
    [InlineData(404)]
    [InlineData(503)]
    public async Task BeforeConfirm_ATableThatCannotBeRead_StillGetsItsDialog_MustNotFire(int status)
    {
        _user.GetOverride = _ => DataverseUserResponse.Fail(status, "TEST", "not read");

        (await BeforeConfirm(PhoneCall)).IsValid.Should().BeTrue("a failed read proves nothing; the post-confirm check decides");
    }

    [Theory]
    [InlineData("sprk_matter")] // the service creates it
    [InlineData("sprk_userpreferences")] // a per-user table
    [InlineData("sprk_communication")] // the service creates it too
    public async Task BeforeConfirm_ATableThatNeedsNoRead_PassesWithoutOne_MustNotFire(string table)
    {
        (await BeforeConfirm(Args(table, ("sprk_name", JsonSerializer.SerializeToElement("x"))))).IsValid.Should().BeTrue();

        _reads.Should().BeEmpty("an ordinary create costs no extra read before its dialog");
    }

    private static string Thread(object? matter) => matter is null
        ? Args("sprk_communicationthread", ("sprk_name", JsonSerializer.SerializeToElement("Notes")))
        : Args("sprk_communicationthread", ("sprk_name", JsonSerializer.SerializeToElement("Notes")),
            ("sprk_regardingmatter", JsonSerializer.SerializeToElement(matter)));

    [Fact]
    public async Task BeforeConfirm_AFiledThread_IsRefused_InTheWordsOfThePostConfirmRefusal()
    {
        var args = Thread(new { relatedTable = "sprk_matter", recordId = Guid.NewGuid() });

        var validation = await BeforeConfirm(args);
        var afterConfirm = await Handler().ExecuteChatAsync(Context(args), Tool(), CancellationToken.None);

        validation.IsValid.Should().BeFalse("filed, a thread takes the owned path, and the service does not create threads");
        afterConfirm.Success.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Be(afterConfirm.ErrorMessage, "only the timing changed");
        validation.Errors[0].Should().Contain("'sprk_communicationthread' records are not created here");
        _user.Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task BeforeConfirm_AnUnfiledThread_StillGetsItsDialog_MustNotFire() =>
        (await BeforeConfirm(Thread(matter: null))).IsValid.Should().BeTrue("unfiled, it keeps its creator and is created as the user");

    [Fact]
    public async Task BeforeConfirm_AThreadWhoseItemCannotBeMapped_StillGetsItsDialog_MustNotFire() =>
        (await BeforeConfirm(Thread(new { relatedTable = "sprk_matter", recordId = "not an id" }))).IsValid.Should()
            .BeTrue("where it is filed is not known, so the post-confirm check decides");

    // ── fm task 054b: a BFF-owned communication column is refused before the confirmation, on every create path ──────────

    public static TheoryData<string, string> TheBffOwnedCommunicationColumns => new()
    {
        { "sprk_communicationthread", "sprk_threadtype" },
        { "sprk_communicationthread", "sprk_isdefaultthread" },
    };

    [Theory]
    [MemberData(nameof(TheBffOwnedCommunicationColumns))]
    public void ValidateChat_ABffOwnedCommunicationColumn_IsRefusedBeforeTheConfirmation_054b(string table, string column)
    {
        // An unfiled thread keeps its creator (the run-as-user path), which the service-rule pre-check
        // exits on; the BFF-owned refusal is asked before that exit, so the gate never suspends (no confirm dialog).
        var args = Args(table, (column, JsonSerializer.SerializeToElement("x")));

        var validation = Handler().ValidateChat(Context(args), Tool());

        validation.IsValid.Should().BeFalse("every create path refuses the column, so the create is refused before the dialog");
        string.Join(" ", validation.Errors).Should().Contain(column.Replace("@odata.bind", string.Empty, StringComparison.Ordinal))
            .And.Contain("is set by the server");
        _reads.Should().BeEmpty("the pre-check is pure: no Dataverse call");
        _appCreates.Should().BeEmpty();
    }

    /// <summary>A create of a communication is refused altogether, before the confirmation and at the write, whatever column it names.</summary>
    [Theory]
    [InlineData("sprk_communicationthread")]
    [InlineData("sprk_communicationthread@odata.bind")]
    [InlineData("sprk_sentby")]
    [InlineData("sprk_directrecipient")]
    [InlineData("ownerid")]
    [InlineData("sprk_subject")]
    [InlineData("sprk_name")]
    public async Task ACommunicationCreate_IsRefusedBeforeTheConfirmation_AndAtTheWrite_WhateverItNames(string column)
    {
        var args = Args("sprk_communication", (column, JsonSerializer.SerializeToElement("x")));

        var validation = Handler().ValidateChat(Context(args), Tool());
        var afterConfirm = await Handler().ExecuteChatAsync(Context(args), Tool(), CancellationToken.None);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should()
            .Contain(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.MessageServicesOnlyReasonCode).And.Contain("email.draft");
        afterConfirm.Success.Should().BeFalse();
        afterConfirm.ErrorMessage.Should().Be(validation.Errors[0]);
        _reads.Should().BeEmpty("the refusal is decided on the table alone");
        _appCreates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_communicationthread", "sprk_name")]
    [InlineData("sprk_matter", "sprk_communicationthread")] // the same name on another table is not a BFF-owned column
    public void ValidateChat_AProposalWithoutTheFiveColumns_StillPassesToItsConfirmation_054b_MustNotFire(string table, string column)
    {
        var args = Args(table, (column, JsonSerializer.SerializeToElement("x")));

        Handler().ValidateChat(Context(args), Tool()).IsValid.Should().BeTrue();
    }

    private DataverseCreateRecordHandler Handler() =>
        new(_user, CreateLogger<DataverseCreateRecordHandler>(), new HandoffUrlBuilder("https://spaarkedev1.crm.dynamics.com"),
            _world.Resolver(), IdentityNormalizationFixtures.NoLinkedContact(),
            RouteRecordCreation.Default(_world.Resolver(), _appOnly.Object, SecureRootFilingGateFixtures.NothingSecure()));

    private static AnalysisTool Tool() => BuildAnalysisTool(nameof(DataverseCreateRecordHandler));

    private static ChatInvocationContext Context(string argumentsJson) =>
        BuildChatInvocationContext(toolArgumentsJson: argumentsJson) with { UserId = CallerOid.ToString() };

    private static string Args(string table, params (string Column, JsonElement Value)[] item) =>
        JsonSerializer.Serialize(new { tablename = table, item = item.ToDictionary(i => i.Column, i => i.Value) });
}
