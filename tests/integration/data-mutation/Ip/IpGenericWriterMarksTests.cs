using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-60 (#4666): the generic writers that send a dictionary mark an edited inventor link or ownership row local, as the
/// browser's and the record tools' updates do (<c>SecureChildOwnershipAiToolTests.IpEditMarks</c>, <c>IpEditMarksOfTheTool</c>): a confirmed
/// proposal through <see cref="ActionSeam"/>, a playbook's Update Record node, and <see cref="DataverseUpdateHandler"/>. The flag is cleared
/// in the caller's own write when an edited column follows the family, and in no other case; a payload that names the flag is refused; a
/// refused update writes nothing.
/// </summary>
/// <remarks>A party table is no ownership parent (<see cref="RecordOwnershipResolver.IsReparentableChild"/>), so an edit of a party row is
/// never written through the re-file; both writers send a plain update and a re-file through the one write that adds the mark.</remarks>
public sealed class IpGenericWriterMarksTests
{
    private const string Flag = "sprk_inheritedfromfamily";
    private const string Link = "sprk_ipinventorlink";
    private const string Ownership = "sprk_ipownership";

    /// <summary>The writers: a confirmed proposal as its person, one with no person, a playbook node, the handler without and with
    /// concurrency control.</summary>
    private static readonly string[] Writers = ["proposal", "proposal, no person", "playbook", "handler", "handler, versioned"];

    private static readonly Guid Row = Guid.Parse("a0600000-0000-4000-8000-0000000000c1");
    private static readonly Guid Person = Guid.Parse("a0600000-0000-4000-8000-0000000000ca");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    // ── An edit marks the row local ──

    public static TheoryData<string, string, string, string?> EditsThatFollowTheFamily()
    {
        var data = new TheoryData<string, string, string, string?>();
        foreach (var writer in Writers)
        {
            data.Add(writer, Link, "sprk_asfiledname", "A. Inventor");
            data.Add(writer, Link, "sprk_remunerationnotes", "Agreed in the letter");
            data.Add(writer, Ownership, "sprk_recordedatofficedate", "2026-01-15");
            data.Add(writer, Link, "sprk_asfiledname", null); // an emptied value is an edit as well
            data.Add(writer, "SPRK_IPInventorLink", "SPRK_AsFiledName", "A. Inventor");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EditsThatFollowTheFamily))]
    public async Task AnEditOfAColumnThatFollowsTheFamily_ClearsTheInheritedFlag_InTheSameWrite(string writer, string table, string column, string? value)
    {
        var refusal = await Write(writer, table, (column, value));

        refusal.Should().BeNull();
        TheOneWrite(writer, table).Should().BeEquivalentTo(new Dictionary<string, object?> { [column] = value, [Flag] = false });
    }

    [Fact]
    public async Task AnUpdateOfSeveralColumns_IsMarkedWhenOneOfThemFollowsTheFamily()
    {
        foreach (var writer in Writers)
        {
            _writes.Invocations.Clear();
            (await Write(writer, Link, ("sprk_name", "Renamed"), ("sprk_asfiledname", "A. Inventor"))).Should().BeNull();
            TheOneWrite(writer, Link).Keys.Should().BeEquivalentTo("sprk_name", "sprk_asfiledname", Flag);
        }
    }

    /// <summary>The answer names what the caller changed; the server's mark is not theirs.</summary>
    [Fact]
    public async Task TheAnswer_NamesTheCallersOwnColumns()
    {
        var result = await Seam().UpdateRecordAsync(Proposal(Link, Person, ("sprk_asfiledname", "A. Inventor")), CancellationToken.None);

        result.Success.Should().BeTrue(result.Error);
        result.FieldsUpdated.Should().Equal("sprk_asfiledname");
    }

    /// <summary>The shape a proposal is applied with (Job B): a typed mapping.</summary>
    [Fact]
    public async Task AConfirmedProposal_WithATypedMapping_ClearsTheInheritedFlag()
    {
        var result = await Seam().UpdateRecordAsync(
            new UpdateRecordRequest
            {
                EntityLogicalName = Link,
                RecordId = Row,
                FieldMappings = [new ActionFieldMapping("sprk_employeeinvention", ActionFieldType.Boolean, "yes")],
                ImpersonateSystemUserId = Person,
            },
            CancellationToken.None);

        result.Success.Should().BeTrue(result.Error);
        TheOneWrite("proposal", Link).Should().BeEquivalentTo(new Dictionary<string, object?> { ["sprk_employeeinvention"] = true, [Flag] = false });
    }

    // ── Nothing else is marked ──

    public static TheoryData<string, string, string> EditsThatDoNot()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var writer in Writers)
        {
            data.Add(writer, Link, "sprk_name");
            data.Add(writer, Ownership, "sprk_name");
            data.Add(writer, Ownership, "sprk_asfiledname"); // an inventor link's column, not an ownership row's
            data.Add(writer, "sprk_todo", "sprk_asfiledname"); // another table
            data.Add(writer, "sprk_ipinventor", "sprk_asfiledname");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EditsThatDoNot))]
    public async Task AColumnTheFamilyDoesNotSet_OrAnotherTable_IsWrittenAsItIs(string writer, string table, string column)
    {
        (await Write(writer, table, (column, "Renamed"))).Should().BeNull();

        TheOneWrite(writer, table).Should().BeEquivalentTo(new Dictionary<string, object?> { [column] = "Renamed" });
    }

    [Fact]
    public async Task TheHandlersCaller_KeepsItsOwnDictionary()
    {
        var fields = new Dictionary<string, object?> { ["sprk_asfiledname"] = "A. Inventor" };

        await Handler().UpdateAsync(Link, Row, fields, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        fields.Should().ContainSingle();
    }

    // ── A refused update writes no mark ──

    public static TheoryData<string, string, string, string> PayloadsThatNameTheFlag()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var writer in Writers)
        {
            foreach (var table in new[] { Link, Ownership })
            {
                data.Add(writer, table, Flag, "true");
                data.Add(writer, table, Flag, "false");
                data.Add(writer, table, "SPRK_InheritedFromFamily", "false");
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PayloadsThatNameTheFlag))]
    public async Task APayloadThatNamesTheFlag_IsRefused_AndNothingIsWritten(string writer, string table, string flag, string value)
    {
        (await Write(writer, table, (flag, value))).Should().Contain(RecordTableRules.FixedAfterCreateReasonCode);
        (await Write(writer, table, (flag, value), ("sprk_asfiledname", "x"), ("sprk_recordedatofficedate", "2026-01-15")))
            .Should().Contain(RecordTableRules.FixedAfterCreateReasonCode, "an ordinary edit beside it changes nothing");

        Sent().Should().BeEmpty();
    }

    public static TheoryData<string, string, string> EditsBesideAFixedColumn()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var writer in Writers)
        {
            data.Add(writer, Link, "sprk_sharepercent");
            data.Add(writer, Ownership, "sprk_sharepercent");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EditsBesideAFixedColumn))]
    public async Task AnUpdateRefusedForAnotherColumn_WritesNoMark(string writer, string table, string fixedColumn)
    {
        (await Write(writer, table, (fixedColumn, "50"), ("sprk_asfiledname", "x"), ("sprk_recordedatofficedate", "2026-01-15")))
            .Should().Contain(RecordTableRules.FixedAfterCreateReasonCode);

        Sent().Should().BeEmpty();
    }

    // ── The writers ──

    /// <summary>One update through <paramref name="writer"/>: the refusal's words, or null when it was written.</summary>
    private async Task<string?> Write(string writer, string table, params (string Column, string? Value)[] edits)
    {
        switch (writer)
        {
            case "proposal":
            case "proposal, no person":
                var applied = await Seam().UpdateRecordAsync(Proposal(table, writer == "proposal" ? Person : null, edits), CancellationToken.None);
                return applied.Success ? null : applied.Error;

            case "playbook":
                var output = await new UpdateRecordNodeExecutor(
                        new TemplateEngine(NullLogger<TemplateEngine>.Instance), _writes.Object, Scopes(), NullLogger<UpdateRecordNodeExecutor>.Instance)
                    .ExecuteAsync(Node(table, edits), CancellationToken.None);
                return output.Success ? null : output.ErrorMessage;

            default:
                try
                {
                    await Handler().UpdateAsync(
                        table, Row, edits.ToDictionary(e => e.Column, e => (object?)e.Value),
                        writer == "handler" ? ConcurrencyMode.None : ConcurrencyMode.Optimistic, maxRetries: 1, CancellationToken.None);
                    return null;
                }
                catch (RecordOwnerUnresolvedException refused)
                {
                    return refused.Message;
                }
        }
    }

    private static UpdateRecordRequest Proposal(string table, Guid? person, params (string Column, string? Value)[] edits) => new()
    {
        EntityLogicalName = table,
        RecordId = Row,
        LegacyFields = edits.ToDictionary(e => e.Column, e => e.Value),
        ImpersonateSystemUserId = person,
    };

    private static NodeExecutionContext Node(string table, (string Column, string? Value)[] edits)
    {
        var actionId = Guid.NewGuid();
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Update Record Node",
                ExecutionOrder = 1,
                OutputVariable = "updateResult",
                ConfigJson = JsonSerializer.Serialize(new
                {
                    entityLogicalName = table,
                    recordId = Row.ToString("D"),
                    fields = edits.ToDictionary(e => e.Column, e => e.Value),
                }),
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Update Record" },
            ExecutorType = ExecutorType.UpdateRecord,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "test-tenant",
            StartedBy = PlaybookRunStartedBy.System,
        };
    }

    private ActionSeam Seam() => new(
        Mock.Of<IGenericEntityService>(), _writes.Object, Scopes(), CoreAncestorResolverFixtures.Inert(), new RecordOwnershipResolverDouble(),
        IdentityNormalizationFixtures.NoLinkedContact(), Mock.Of<ICommunicationDataverseService>(), NullLogger<ActionSeam>.Instance,
        new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);

    private static IServiceScopeFactory Scopes() =>
        new ServiceCollection()
            .AddSingleton(EntitySetNameFixtures.Service())
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

    private DataverseUpdateHandler Handler()
    {
        var world = new StampWorld();
        foreach (var table in new[] { Link, Ownership, "SPRK_IPInventorLink", "sprk_todo", "sprk_ipinventor" })
            world.Row(table, Row);
        return new DataverseUpdateHandler(
            _writes.Object, world.Service, world.Restamper, new RecordOwnershipResolverDouble(), SecureRootFilingGateFixtures.NothingSecure(),
            NullLogger<DataverseUpdateHandler>.Instance, SecureChildReconcilerFixtures.OverEmptyWorld());
    }

    // ── What was sent ──

    private IReadOnlyList<(string Table, Guid Id, Dictionary<string, object?> Fields, Guid? Person)> Sent() =>
        _writes.Invocations.Where(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal))
            .Select(i => ((string)i.Arguments[0], (Guid)i.Arguments[1], (Dictionary<string, object?>)i.Arguments[2], i.Arguments[3] as Guid?))
            .ToList();

    /// <summary>The one update sent, to the row and as the person it runs for, without the row version a versioned one adds.</summary>
    private Dictionary<string, object?> TheOneWrite(string writer, string table)
    {
        var sent = Sent().Should().ContainSingle().Subject;
        (sent.Table, sent.Id, sent.Person).Should().Be((table, Row, writer == "proposal" ? Person : (Guid?)null));
        sent.Fields.ContainsKey("versionnumber").Should().Be(writer == "handler, versioned");
        return sent.Fields.Where(f => f.Key != "versionnumber").ToDictionary(f => f.Key, f => f.Value);
    }
}
