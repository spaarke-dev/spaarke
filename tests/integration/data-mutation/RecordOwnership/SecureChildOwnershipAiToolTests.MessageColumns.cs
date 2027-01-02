using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// A person's general tools do not change a message column of a communication (<see cref="RecordTableRules.RefuseMessageColumns"/>):
/// the chat update refuses it before the confirmation and at the write, as do the record update service the MCP tools share, the
/// re-file core and the child-records update. A chat create of the table is refused altogether. Must not fire: the record's label
/// and its triage and association columns.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private const string MessageCode = RecordTableRules.MessageServicesOnlyReasonCode;

    /// <summary>Each message column in each form a person's item can name it.</summary>
    public static TheoryData<string> MessageColumnKeys()
    {
        var data = new TheoryData<string>();
        foreach (var column in RecordColumnSets.MessageColumns.Order(StringComparer.Ordinal))
        {
            data.Add(column);
            data.Add(column.ToUpperInvariant());
            data.Add($" {column} ");
            data.Add($"{column}@odata.bind");
            data.Add($"_{column}_value");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(MessageColumnKeys))]
    public void ChatValidate_AMessageColumn_IsRefused_BeforeTheConfirmDialog(string key)
    {
        foreach (var table in new[] { "sprk_communication", " SPRK_Communication " })
        {
            var validation = ChatValidateOf(table, PairRow, ("sprk_name", Text("Renamed")), (key, Text("x")));

            validation.IsValid.Should().BeFalse();
            validation.Errors.Should().ContainSingle().Which.Should().Contain($"({MessageCode})").And.Contain("email.draft");
        }
    }

    [Theory]
    [MemberData(nameof(MessageColumnKeys))]
    public async Task ChatUpdate_AMessageColumn_IsRefused_AndNothingIsReadOrWritten(string key)
    {
        var reads = TheReads();

        var result = await ChatUpdateOf("sprk_communication", PairRow, ("sprk_name", Text("Renamed")), (key, Text("x")));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(MessageCode);
        result.ErrorMessage.Should().StartWith("The update was NOT written:").And.Contain("email.draft");
        NothingWas(reads);
    }

    /// <summary>The MCP update tool asks <see cref="RecordUpdateService.CheckColumns"/> and the MCP save
    /// <see cref="RecordUpdateService.ApplyAsync"/>, which the chat update above runs.</summary>
    [Theory]
    [MemberData(nameof(MessageColumnKeys))]
    public void TheRecordUpdateServicesColumnCheck_RefusesAMessageColumn(string key)
    {
        var refusal = RecordUpdateService.CheckColumns("sprk_communication", JsonSerializer.SerializeToElement(
            new Dictionary<string, object?> { ["sprk_name"] = "Renamed", [key] = "x" }));

        refusal.Should().NotBeNull();
        JsonSerializer.Serialize(refusal).Should().Contain(MessageCode);
    }

    [Theory]
    [MemberData(nameof(MessageColumnKeys))]
    public async Task ChildRecordUpdateCore_AMessageColumn_IsRefused_BeforeAnyReadOrWrite(string key)
    {
        var reads = TheReads();

        var result = await UpdateCommunicationAsync(new Dictionary<string, object?> { ["sprk_name"] = "Renamed", [key] = "x" });

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(MessageCode);
        problem.ProblemDetails.Detail.Should().Contain("email.draft");
        NothingWas(reads);
    }

    [Theory]
    [MemberData(nameof(MessageColumnKeys))]
    public async Task TheRefileCore_AMessageColumn_IsInvalid_BeforeAnyReadOrWrite(string key)
    {
        var reads = TheReads();

        var outcome = await RefileOf("sprk_communication", "sprk_name", key);

        outcome.Invalid.Should().Contain($"({MessageCode})");
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        NothingWas(reads);
    }

    [Theory]
    [InlineData("sprk_name")]
    [InlineData("sprk_triagepriority")]
    [InlineData("sprk_triagecategory")]
    [InlineData("sprk_associationstatus")]
    public async Task AnotherColumnOfACommunication_PassesEveryDoor(string column)
    {
        ChatValidateOf("sprk_communication", PairRow, (column, Text("x"))).Errors.Should().NotContain(e => e.Contains(MessageCode));
        (await RefileOf("sprk_communication", column)).Invalid.Should().BeNull();

        var chat = await ChatUpdateOf("sprk_communication", PairRow, (column, Text("x")));
        chat.Success.Should().BeTrue(chat.ErrorMessage);
        _user.Patches.Should().ContainSingle().Which.Body.Should().Contain(column);

        await UpdateCommunicationAsync(new Dictionary<string, object?> { [column] = "x" });
        _user.Patches.Should().HaveCount(2);
        _user.Patches.Should().OnlyContain(p => p.Body.Contains(column));
    }

    [Theory]
    [InlineData("sprk_communication")]
    [InlineData("SPRK_Communication")]
    [InlineData(" sprk_communication ")]
    public async Task ChatCreate_OfACommunication_IsRefused_BeforeTheConfirmDialog_AndAtTheWrite(string table)
    {
        var reads = TheReads();
        var context = CreateContext(table, ("sprk_name", Text("Note")));
        var tool = BuildAnalysisTool(nameof(Sprk.Bff.Api.Services.Ai.Handlers.DataverseCreateRecordHandler));

        var validation = CreateRecordHandler().ValidateChat(context, tool);
        var result = await CreateRecord(table, ("sprk_name", Text("Note")));

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain($"({MessageCode})").And.Contain("email.draft");
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(validation.Errors[0]);
        _appCreates.Should().BeEmpty();
        NothingWas(reads);
    }

    private List<string> TheReads()
    {
        var reads = new List<string>();
        _user.GetOverride = path =>
        {
            reads.Add(path);
            return null;
        };
        return reads;
    }

    private void NothingWas(List<string> reads)
    {
        reads.Should().BeEmpty("the refusal is decided on the item's shape alone, before any read");
        _user.Patches.Should().BeEmpty();
        _user.Posts.Should().BeEmpty();
    }
}
