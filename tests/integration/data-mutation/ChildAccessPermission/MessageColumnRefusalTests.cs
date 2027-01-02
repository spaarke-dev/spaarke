// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ChildAccessPermission/**`
//   - Justification: a general record write that names a message column of a communication writes nothing. The real node core, output
//     mapping and push writer run; only the Dataverse write seam is substituted.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// The message columns of a communication (<see cref="RecordColumnSets.MessageColumns"/>) are written only by the services that own
/// message rows: <see cref="RecordTableRules.RefuseMessageColumns"/> refuses a general write that names one, in any key form, and
/// the Update Record node, the action seam's confirmed proposal, a playbook's output mapping and the field-mapping push each write
/// nothing. Must not fire: the record's label, its triage and association columns, and the same names on another table.
/// </summary>
public class MessageColumnRefusalTests
{
    private const string Table = "sprk_communication";
    private static readonly Guid Row = Guid.Parse("5e55a9e0-0000-4000-8000-000000000001");
    private static readonly Guid Caller = Guid.Parse("5e55a9e0-0000-4000-8000-0000000000ca");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    /// <summary>Each message column in each form a payload key can take, with the column it names.</summary>
    public static TheoryData<string, string> EveryForm()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in RecordColumnSets.MessageColumns.Order(StringComparer.Ordinal))
        {
            data.Add(column, column);
            data.Add(column.ToUpperInvariant(), column);
            data.Add($" {column} ", column);
            data.Add($"{column}@odata.bind", column);
            data.Add($"_{column}_value", column);
        }

        return data;
    }

    /// <summary>Columns of a communication that are no message column: its label, its triage and its association.</summary>
    public static TheoryData<string> OtherColumns => new()
    {
        "sprk_name", "sprk_triagepriority", "sprk_triagecategory", "sprk_associationstatus",
    };

    // ── The function ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryForm))]
    public void AMessageColumn_InAnyForm_IsRefused_WithTheOneCodeAndSentence(string key, string column)
    {
        foreach (var table in new[] { Table, "SPRK_Communication", $" {Table} " })
        {
            var refusal = RecordTableRules.RefuseMessageColumns(table, ["sprk_name", key]);

            refusal.Should().NotBeNull($"{key} on '{table}'");
            refusal!.RefusalCode.Should().Be("record_write.message_services_only");
            refusal.Reason.Should().StartWith(column + " ").And.EndWith("to draft an email, use email.draft");
        }
    }

    [Fact]
    public void AnotherColumn_OrAnotherTable_IsNotRefused()
    {
        foreach (var row in OtherColumns)
            RecordTableRules.RefuseMessageColumns(Table, [(string)row[0]]).Should().BeNull((string)row[0]);
        foreach (var neighbour in new[] { "sprk_subjectname", "xsprk_subject", "sprk_tox", "sprk_regardingmatter", "sprk_privilegeclassification" })
            RecordTableRules.RefuseMessageColumns(Table, [neighbour]).Should().BeNull(neighbour);
        foreach (var table in new[] { "sprk_event", "sprk_communicationthread", "sprk_document", "", null })
            RecordTableRules.RefuseMessageColumns(table, RecordColumnSets.MessageColumns).Should().BeNull(table);
    }

    [Theory]
    [InlineData("sprk_communication", true)]
    [InlineData("SPRK_Communication", true)]
    [InlineData(" sprk_communication ", true)]
    [InlineData("sprk_communicationthread", false)]
    [InlineData("sprk_event", false)]
    [InlineData(null, false)]
    public void ACreateOfACommunication_IsRefused_AndOfAnotherTableIsNot(string? table, bool refused)
    {
        var refusal = RecordTableRules.RefuseMessageCreate(table);

        (refusal is not null).Should().Be(refused);
        if (refused)
        {
            refusal!.RefusalCode.Should().Be(RecordTableRules.MessageServicesOnlyReasonCode);
            refusal.Reason.Should().Contain("email.draft");
        }
    }

    /// <summary>The shared create service does not ask it: the draft writers create their message through that service.</summary>
    [Fact]
    public void TheSharedCreatesColumnPolicy_AcceptsADraftsOwnColumns()
    {
        var rule = RecordTableRules.Find(Table)!;

        RecordCreationService.CallerBlockedColumnRefusal(
                rule, "communication", ["sprk_name", "sprk_subject", "sprk_body", "sprk_to", "sprk_bodyformat", "statuscode"])
            .Should().BeNull();
    }

    // ── Update Record node and action seam ────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, bool> EveryFormAndIdentity()
    {
        var data = new TheoryData<string, bool>();
        foreach (var row in EveryForm())
        {
            data.Add((string)row[0], false);
            data.Add((string)row[0], true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryFormAndIdentity))]
    public async Task TheUpdateRecordCore_NamingAMessageColumn_IsRefused_AndNothingIsWritten(string key, bool asAConfirmedPerson)
    {
        var act = () => Core().UpdateAsync(Input(key, asAConfirmedPerson), CancellationToken.None);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(
            asAConfirmedPerson ? RecordTableRules.MessageServicesOnlyReasonCode : AppOnlyCode(key));
        _writes.Invocations.Should().BeEmpty("nothing of the payload is written");
    }

    [Theory]
    [MemberData(nameof(OtherColumns))]
    public async Task TheUpdateRecordCore_OfAnotherColumn_IsWritten_AppOnlyAndAsThePerson(string column)
    {
        await Core().UpdateAsync(Input(column, asAConfirmedPerson: false, withName: false), CancellationToken.None);
        await Core().UpdateAsync(Input(column, asAConfirmedPerson: true, withName: false), CancellationToken.None);

        foreach (var person in new Guid?[] { null, Caller })
        {
            _writes.Verify(w => w.UpdateExistingRecordFieldsAsync(
                Table, Row, It.Is<Dictionary<string, object?>>(f => f.ContainsKey(column)), person, It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    /// <summary>The code an app-only writer answers: its own refusal of an access column and of a padded key comes first.</summary>
    private static string AppOnlyCode(string key) =>
        key.Contains("sprk_isinternalonly", StringComparison.OrdinalIgnoreCase) ? InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode
        : key != key.Trim() ? AppOnlyColumnRule.Codes.Malformed
        : RecordTableRules.MessageServicesOnlyReasonCode;

    private static UpdateRecordActionInput Input(string key, bool asAConfirmedPerson, bool withName = true)
    {
        var fields = new Dictionary<string, string?> { [key] = "1" };
        if (withName)
            fields["sprk_name"] = "x";
        return asAConfirmedPerson
            ? new UpdateRecordActionInput(Table, Row, FieldMappings: null, LegacyFields: fields, Lookups: null,
                ImpersonateSystemUserId: Caller, PayloadSource: UpdateRecordPayloadSource.ConfirmedProposal)
            : new UpdateRecordActionInput(Table, Row, FieldMappings: null, LegacyFields: fields, Lookups: null);
    }

    // ── Output mapping ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryForm))]
    public async Task AnOutputMapping_NamingAMessageColumn_IsRefused_AndNothingIsWritten(string key, string column)
    {
        var act = () => Handler().UpdateAsync(
            Table, Row, new Dictionary<string, object?> { ["sprk_name"] = "x", [key] = "1" },
            ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        _ = column;
        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(AppOnlyCode(key));
        _writes.Invocations.Should().BeEmpty("nothing of the payload is written");
    }

    [Theory]
    [MemberData(nameof(OtherColumns))]
    public async Task AnOutputMapping_OfAnotherColumn_IsWritten(string column)
    {
        await Handler().UpdateAsync(
            Table, Row, new Dictionary<string, object?> { [column] = "1" }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        _writes.Invocations.Should().Contain(i => i.Arguments.OfType<Dictionary<string, object?>>().Any(f => f.ContainsKey(column)));
    }

    // ── Field-mapping push: the per-child writer ──────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryForm))]
    public async Task APushWithARuleOnAMessageColumn_WritesNoChild_AndEachChildCarriesTheCode(string target, string column)
    {
        var (updated, failed, skipped, errors, _) = await Push(Rule("sprk_name", "sprk_description"), Rule("sprk_name", target));

        (updated, failed, skipped).Should().Be((0, 1, 0));
        var error = errors.Should().ContainSingle().Subject;
        error.RecordId.Should().Be(Row);
        error.ReasonCode.Should().Be(RecordTableRules.MessageServicesOnlyReasonCode);
        error.Error.Should().StartWith(column + " ");
        _writes.Invocations.Should().BeEmpty("no other column of the child is written either");
        FieldMappingEndpoints.PushMayWrite(Table, target).Should().BeFalse("the preview lists only what the writer would write");
    }

    [Theory]
    [MemberData(nameof(OtherColumns))]
    public async Task APushWithARuleOnAnotherColumn_IsWritten(string target)
    {
        var (updated, failed, _, errors, _) = await Push(Rule("sprk_name", target));

        (updated, failed).Should().Be((1, 0));
        errors.Should().BeEmpty();
        FieldMappingEndpoints.PushMayWrite(Table, target).Should().BeTrue();
    }

    // ── harness ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static FieldMappingRuleDto Rule(string source, string target) =>
        new() { SourceField = source, TargetField = target, SourceFieldType = "Text", TargetFieldType = "Text" };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Push(
        params FieldMappingRuleDto[] rules) =>
        FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, new StampWorld().Restamper, rules,
            new Dictionary<string, object?> { ["sprk_name"] = "A name" },
            Table, new[] { Row }, Caller, NullLogger.Instance, CancellationToken.None);

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection().AddSingleton(EntitySetNameFixtures.Service()).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private DataverseUpdateHandler Handler()
    {
        var world = new StampWorld();
        return new DataverseUpdateHandler(
            _writes.Object, world.Service, world.Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
    }
}
