using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// ebilling-r1 DEF-057 (#2631): when <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> refused an UPDATE from the Update Record
/// node (<see cref="UpdateRecordActionCore"/>) or a playbook's output mapping (<see cref="DataverseUpdateHandler"/>), the thrown
/// <see cref="RecordOwnerUnresolvedException"/> said "No owner could be resolved for a new {table}, so it was not written", although
/// no record was being created. Only the writer-only column refusal (EB-D-207) had the update's own words. Now every refusal at
/// both sites says "The update was NOT written: {reason} ({code})." with the refusal's own code, and nothing is written.
/// Must not fire: the owner constructor a create uses keeps its own message.
/// </summary>
public class Issue2631_UpdateRefusalWordingTests
{
    private static readonly Guid Row = Guid.Parse("20570000-0000-0000-0000-00000000d001");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();

    /// <summary>Refusals other than the writer-only column one: a document's own access column, and a table name that is not one.</summary>
    public static TheoryData<string, string, string> Refused() => new()
    {
        { "sprk_document", InheritedAccessPermission.Column, InheritedAccessPermission.AppOnlyDocumentWriteReasonCode },
        { "sprk_matter;x", "sprk_name", InheritedAccessPermission.AppOnlyTableNameInvalidReasonCode },
    };

    [Theory(DisplayName = "DEF-057: a playbook output mapping refused by RefuseAppOnlyWrite says the update was not written, never 'a new' record")]
    [MemberData(nameof(Refused))]
    public async Task OutputMappingUpdate_RefusedColumn_SaysTheUpdateWasNotWritten(string table, string column, string code)
    {
        var mapping = () => Handler().UpdateAsync(
            table, Row, new Dictionary<string, object?> { [column] = "x" },
            ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

        var refusal = (await mapping.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        refusal.RefusalCode.Should().Be(code);
        AssertTheUpdatesWords(refusal.Message, code);
        _writes.Invocations.Should().BeEmpty("the refusal comes before any write");
    }

    [Theory(DisplayName = "DEF-057: the Update Record node refused by RefuseAppOnlyWrite says the update was not written, never 'a new' record")]
    [MemberData(nameof(Refused))]
    public async Task UpdateRecordNodeUpdate_RefusedColumn_SaysTheUpdateWasNotWritten(string table, string column, string code)
    {
        var update = () => Core().UpdateAsync(
            new UpdateRecordActionInput(table, Row, FieldMappings: null,
                LegacyFields: new Dictionary<string, string?> { [column] = "x" }, Lookups: null),
            CancellationToken.None);

        var refusal = (await update.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        refusal.RefusalCode.Should().Be(code);
        AssertTheUpdatesWords(refusal.Message, code);
        _writes.Invocations.Should().BeEmpty("the refusal comes before any write");
    }

    [Fact(DisplayName = "DEF-057 must-not-fire: a create's owner refusal keeps the owner message")]
    public void OwnerConstructor_CreateRefusal_KeepsTheOwnerMessage()
    {
        var refusal = new RecordOwnerUnresolvedException(
            "sprk_document", RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no parent names an owner"));

        refusal.Message.Should().StartWith("No owner could be resolved for a new sprk_document");
        refusal.RefusalCode.Should().Be(RecordOwnerRefusal.NoOwnerSource);
    }

    private static void AssertTheUpdatesWords(string message, string code)
    {
        message.Should().StartWith("The update was NOT written: ");
        message.Should().NotContain("for a new", "no record is being created");
        message.Should().NotContain("No owner could be resolved");
        message.Split(code).Length.Should().Be(2, "the code appears exactly once");
    }

    // ── Harness (as BillingExportClaimWriterOnlyTests): the refusals come before any read ─────────────────────────

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(Mock.Of<IGenericEntityService>())
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private DataverseUpdateHandler Handler() =>
        new(_writes.Object, Mock.Of<IGenericEntityService>(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());
}
