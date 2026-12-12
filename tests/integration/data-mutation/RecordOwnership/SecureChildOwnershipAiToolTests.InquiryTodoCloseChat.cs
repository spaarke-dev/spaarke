using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ontology-platform-r1 task 234 (#3279, D-233; #1984, D-111): the chat update tool (<c>dataverse.update_record</c>) refuses
/// completing or dismissing the "Record the outcome" To Do of an OPEN budget inquiry with the browser route's own guard
/// (<see cref="ChildRecordEndpoints.InquiryTodoCloseRefusalAsync"/>), and writes nothing. The refusal is asked after the confirm dialog
/// (defence in depth) and, since DI-181 (#3291), also BEFORE it by the async pre-confirm validation; the synchronous validation still does no I/O. Driven through the REAL handler
/// over the scripted caller Dataverse of this harness, with the same world as the route's tests.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static (string Column, JsonElement Value)[] ChatItem(Dictionary<string, object?> body) =>
        body.Select(kv => (kv.Key, JsonSerializer.SerializeToElement(kv.Value))).ToArray();

    [Fact]
    public async Task ChatTool_CompletingAnOpenInquirysToDo_IsRefusedInPlainWords_AndWritesNothing()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();

        var result = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(DecisionCommitReasons.InquiryDispositionRequired);
        result.ErrorMessage.Should().Contain("NOT written")
            .And.Contain("record the outcome on the inquiry first")
            .And.Contain(ChildRecordEndpoints.InquiryDispositionRequiredDetail, "the route's own words");
        _user.Patches.Should().BeEmpty("nothing is written");
        InquiryReads.Should().ContainSingle().Which.Should().StartWith($"sprk_servicerequests({OpenInquiry:D})");
    }

    [Theory]
    [InlineData(1, 659490002)] // Dismiss
    [InlineData(null, 2)]      // statuscode Completed alone
    [InlineData(1, null)]      // statecode Inactive alone
    public async Task ChatTool_DismissingOrClosingAnOpenInquirysToDo_AnyOtherWay_IsRefusedToo(int? state, int? status)
    {
        InquiryTodoWorld(notes: "typed over by the user", InquiryMatter); // found through the matter's open inquiries
        ScriptInquiryReads();
        var body = new Dictionary<string, object?>();
        if (state is { } s) body["statecode"] = s;
        if (status is { } c) body["statuscode"] = c;

        var result = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(body));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(DecisionCommitReasons.InquiryDispositionRequired);
        _user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ChatTool_ALookupFault_FailsClosed_WithTheRoutesCode_AndWritesNothing()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads(_ => DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));

        var result = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(ChildRecordEndpoints.InquiryCheckUnavailableCode);
        _user.Patches.Should().BeEmpty("a fault never reads as 'no inquiry'");
    }

    /// <summary>Fix round 1 (K4): the write mapper trims column names (MapCoreAsync), so the check must too: a key with
    /// padding still closes the To Do and is still refused, on the chat tool and on the browser route.</summary>
    [Theory]
    [InlineData(" statecode", " statuscode")]
    [InlineData("statecode ", "\tstatuscode")]
    public async Task APaddedStatusKey_StillClosesTheToDo_AndIsRefused_OnTheChatToolAndTheRoute(string stateKey, string statusKey)
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();
        var body = new Dictionary<string, object?> { [stateKey] = 1, [statusKey] = 2 };

        var chat = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(body));
        var route = await RefileChild("sprk_todo", InquiryTodo, body);

        chat.Success.Should().BeFalse();
        chat.ErrorCode.Should().Be(DecisionCommitReasons.InquiryDispositionRequired);
        Status(route).Should().Be(Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict);
        _user.Patches.Should().BeEmpty("nothing is written on either path");
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ChatTool_CompletingAToDoWithNoInquiry_CompletesAsBefore_WithTheSameColumns()
    {
        InquiryTodoWorld(notes: null, matter: null);
        ScriptInquiryReads();

        var result = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        result.Success.Should().BeTrue(result.ErrorMessage);
        var patch = _user.Patches.Should().ContainSingle().Subject;
        patch.Path.Should().Be($"sprk_todos({InquiryTodo:D})");
        patch.Body.Should().Contain("\"statecode\":1").And.Contain("\"statuscode\":2");
        InquiryReads.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 100000001)] // the inquiry is closed
    [InlineData(0, 100000000)] // an inbound service request is not an inquiry
    public async Task ChatTool_CompletingTheToDoOfAClosedInquiry_OrOfANonInquiry_CompletesAsBefore(int state, int direction)
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", matter: null, inquiryState: state, direction: direction);
        ScriptInquiryReads();

        var result = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task ChatTool_AnUpdateThatDoesNotCloseTheToDo_IsNotChecked()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();

        var result = await UpdateRecord("sprk_todo", InquiryTodo,
            ("sprk_name", JsonSerializer.SerializeToElement("renamed")), ("statecode", JsonSerializer.SerializeToElement(0)));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Patches.Should().ContainSingle();
        InquiryReads.Should().BeEmpty("only a write that closes a To Do is checked");
    }

    // ── DI-181 (#3291): the ASYNC pre-confirm validation refuses an open inquiry's To Do BEFORE the dialog ─────────────

    private DataverseUpdateRecordHandler PreConfirmHandler() =>
        new(_user, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp,
            CreateLogger<DataverseUpdateRecordHandler>(), _world.Resolver(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure());

    private static ChatInvocationContext PreConfirmContext(string table, Guid id, Dictionary<string, object?> item) =>
        BuildChatInvocationContext(toolArgumentsJson: JsonSerializer.Serialize(new { tablename = table, recordId = id, item }));

    // Called THROUGH the interface, as the gate's adapter calls it: a default interface member has no `override`, so a signature
    // drift on the handler would compile and silently fall back to the no-op default. Calling the class directly would hide that.
    private Task<ToolValidationResult> PreConfirm(string table, Guid id, Dictionary<string, object?> item) =>
        ((IToolHandler)PreConfirmHandler())
            .ValidateChatBeforeConfirmAsync(
                PreConfirmContext(table, id, item), BuildAnalysisTool(nameof(DataverseUpdateRecordHandler)), CancellationToken.None)
            .AsTask();

    [Fact]
    public async Task PreConfirm_AnOpenInquirysToDoClose_IsRefusedBeforeTheDialog_InTheWordsOfThePostConfirmRefusal()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();

        var validation = await PreConfirm("sprk_todo", InquiryTodo, Completion());
        var afterConfirm = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        validation.IsValid.Should().BeFalse("the person is never asked to confirm a close that will be refused");
        afterConfirm.Success.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Be(afterConfirm.ErrorMessage, "only the timing changed");
        validation.Errors[0].Should().Contain("record the outcome on the inquiry first")
            .And.Contain(ChildRecordEndpoints.InquiryDispositionRequiredDetail)
            .And.Contain(DecisionCommitReasons.InquiryDispositionRequired);
        _user.Patches.Should().BeEmpty("nothing is written on either leg");
    }

    [Theory]
    [InlineData(1, 100000001)] // the inquiry is closed
    [InlineData(0, 100000000)] // an inbound service request is not an inquiry
    public async Task PreConfirm_TheToDoOfAClosedInquiry_OrOfANonInquiry_PassesToItsDialog_MustNotFire(int state, int direction)
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", matter: null, inquiryState: state, direction: direction);
        ScriptInquiryReads();

        (await PreConfirm("sprk_todo", InquiryTodo, Completion())).IsValid.Should().BeTrue();
        _user.Patches.Should().BeEmpty("the pre-confirm check writes nothing");
    }

    [Fact]
    public async Task PreConfirm_AToDoWithNoInquiry_PassesToItsDialog_MustNotFire()
    {
        InquiryTodoWorld(notes: null, matter: null);
        ScriptInquiryReads();

        (await PreConfirm("sprk_todo", InquiryTodo, Completion())).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task PreConfirm_AnUpdateThatDoesNotCloseTheToDo_OrAnotherTable_ReadsNothing_MustNotFire()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();
        var reads = new List<string>();
        var inner = _user.GetOverride;
        _user.GetOverride = path => { reads.Add(path); return inner?.Invoke(path); };

        (await PreConfirm("sprk_todo", InquiryTodo, new() { ["sprk_name"] = "renamed", ["statecode"] = 0 })).IsValid.Should().BeTrue();
        (await PreConfirm("sprk_event", InquiryTodo, Completion())).IsValid.Should().BeTrue();

        reads.Should().BeEmpty("only a close of a To Do is checked, and nothing else costs a read");
        InquiryReads.Should().BeEmpty();
    }

    [Fact]
    public async Task PreConfirm_AnInquiryLookupFault_PassesToTheDialog_AndThePostConfirmCheckStillFailsClosed()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads(_ => DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));

        (await PreConfirm("sprk_todo", InquiryTodo, Completion())).IsValid.Should().BeTrue("a fault is not proof the close is refused");
        var afterConfirm = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        afterConfirm.Success.Should().BeFalse();
        afterConfirm.ErrorCode.Should().Be(ChildRecordEndpoints.InquiryCheckUnavailableCode);
        _user.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task PreConfirm_TheToDoRowCannotBeRead_PassesToTheDialog()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();
        var inner = _user.GetOverride;
        _user.GetOverride = path => path.StartsWith("sprk_todos(", StringComparison.Ordinal)
            ? DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.BadRequest, "Scripted fault.")
            : inner?.Invoke(path);

        (await PreConfirm("sprk_todo", InquiryTodo, Completion())).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task PostConfirm_TheInquiryOpensBetweenTheDialogAndTheWrite_IsStillRefused_DefenceInDepth()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", matter: null, inquiryState: 1); // closed when the dialog is built
        ScriptInquiryReads();
        (await PreConfirm("sprk_todo", InquiryTodo, Completion())).IsValid.Should().BeTrue();

        _user.RowValues[OpenInquiry] = new() { ["statecode"] = 0, ["sprk_direction"] = 100000001 }; // reopened before the confirm
        var afterConfirm = await UpdateRecord("sprk_todo", InquiryTodo, ChatItem(Completion()));

        afterConfirm.Success.Should().BeFalse();
        afterConfirm.ErrorCode.Should().Be(DecisionCommitReasons.InquiryDispositionRequired);
        _user.Patches.Should().BeEmpty();
    }

    [Fact]
    public void ChatTool_TheSyncValidateChat_StillDoesNoIo_EvenForAnOpenInquirysToDo()
    {
        InquiryTodoWorld($"serviceRequestId={OpenInquiry:D}", InquiryMatter);
        ScriptInquiryReads();

        var validation = PreConfirmHandler().ValidateChat(
            PreConfirmContext("sprk_todo", InquiryTodo, Completion()), BuildAnalysisTool(nameof(DataverseUpdateRecordHandler)));

        validation.IsValid.Should().BeTrue("the synchronous ValidateChat does no I/O for every handler; the read lives in the async member");
        InquiryReads.Should().BeEmpty();
    }
}
