using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag slice 4: which accepted changes the lock hands to the writer to look at again after its write
/// (<see cref="EngineEventAcceptedChange"/>). What the writers do with it is in <c>EngineEventRegardingLockPathTests.Signal.cs</c>.
/// </summary>
public partial class EngineEventRegardingLockTests
{
    private readonly EngineEventAcceptedChange _accepted = new();

    private Task<RecordOwnerResolution?> ChangeBy(Guid action, params KeyValuePair<string, object?>[] fields) =>
        EngineEventRegardingLock.RefuseUpdateAsync(
            _app.Object, Event, action, fields, null, NullLogger.Instance, CancellationToken.None, _wayBack, _accepted);

    [Theory(DisplayName = "405ag slice 4: an accepted change of the right, family or type of a person's Action without engine rows is handed to the writer")]
    [MemberData(nameof(Columns))]
    public async Task AnAcceptedChange_IsHandedToTheWriter(string column)
    {
        APersonsAction();

        (await ChangeBy(Row, ARealChangeOf(column))).Should().BeNull();

        _accepted.Change.Should().Be((_app.Object, Row));
    }

    [Fact(DisplayName = "405ag slice 4: the right's own family written after a run, on an Action without engine rows, is handed to the writer")]
    public async Task ARestampAfterARun_IsHandedToTheWriter()
    {
        APersonsAction(family: MovedFamily);
        _stored.ARun(Row, Old);

        (await ChangeBy(Row, Set(FamilyKey, new EntityReference("sprk_ipfamily", OldFamily)))).Should().BeNull();

        _accepted.Change.Should().Be((_app.Object, Row));
    }

    [Theory(DisplayName = "405ag slice 4 must not fire: nothing is handed over for no change, a refusal, a change that found engine rows, or one of IP's own Actions")]
    [InlineData("the same value", true)]
    [InlineData("another column", true)]
    [InlineData("refused, a row", false)]
    [InlineData("refused, a run", false)]
    [InlineData("rows not readable", false)]
    [InlineData("a restamp beside rows", true)]
    [InlineData("the way back", true)]
    [InlineData("IP's Action to its own right", true)]
    [InlineData("IP's Action to its right's own family", true)]
    public async Task NothingElse_IsHandedToTheWriter(string kind, bool allowed)
    {
        var action = Row;
        KeyValuePair<string, object?> field = ARealChangeOf(CodeKey);
        switch (kind)
        {
            case "the same value":
                APersonsAction();
                field = Set(CodeKey, "US-PAT-OA");
                break;
            case "another column":
                APersonsAction();
                field = Set("sprk_description", "client called");
                break;
            case "refused, a row":
                APersonsAction();
                _stored.AnEngineRow(Row, Old);
                break;
            case "refused, a run":
                APersonsAction();
                _stored.ARun(Row, Old);
                break;
            case "rows not readable":
                APersonsAction();
                _stored.AnyRowFault = new TimeoutException("Test: down.");
                break;
            case "a restamp beside rows":
                APersonsAction(family: MovedFamily);
                _stored.AnEngineRow(Row, Old);
                field = Set(FamilyKey, new EntityReference("sprk_ipfamily", OldFamily));
                break;
            case "the way back":
                APersonsAction(right: Moved);
                _stored.AnEngineRow(Row, Old);
                field = Set(RightKey, new EntityReference("sprk_ipright", Old));
                break;
            case "IP's Action to its right's own family":
                TheRights();
                action = CreatedOfOld;
                _stored.AnAction(action, Old, MovedFamily, "US-PAT-OA", TypeId, createdBy: ActionLockReads.App);
                field = Set(FamilyKey, new EntityReference("sprk_ipfamily", OldFamily));
                break;
            default:
                TheRights();
                action = CreatedOfOld;
                _stored.AnAction(action, Moved, MovedFamily, "US-PAT-OA", TypeId, createdBy: ActionLockReads.App);
                field = Set(RightKey, new EntityReference("sprk_ipright", Old));
                break;
        }

        ((await ChangeBy(action, field)) is null).Should().Be(allowed);

        _accepted.Change.Should().BeNull();
    }
}
