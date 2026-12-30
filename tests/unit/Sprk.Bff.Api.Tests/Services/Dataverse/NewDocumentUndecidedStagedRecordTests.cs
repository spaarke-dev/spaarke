// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: field-mapping-server-write-path-r1 #4315 (uac-r2 pass 2, F4-1) — when the new-document decision faults
//     after this environment's record column was confirmed, the staged own-narrowing record is still returned (no value), so the
//     create writes it and the refresh and the reconciler keep the caller's value as the row's own. Before the column is
//     confirmed, nothing is returned.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Dataverse;

public sealed class NewDocumentUndecidedStagedRecordTests
{
    private const string Document = "sprk_document";
    private static readonly Guid MatterId = Guid.Parse("43154315-0000-4000-8000-00000000d001");

    private static readonly string[] DocumentColumns = [InheritedAccessPermission.Column, AccessInheritance.Column];

    /// <summary>
    /// A resolver whose column probe answers for the document and fails for every other table (the parent's walk, which absorbs
    /// it as "cannot be decided"), with a logger that throws once, on the first warning. That warning is the decision's own
    /// "cannot be decided", logged after this environment's record column was probed, so the fault reaches the decision's
    /// catch, as any unexpected fault there would. Without the record column the probe's own warning throws first.
    /// </summary>
    private static CoreAncestorResolver ResolverFaultingAfterTheDocumentProbe(string[] documentColumns) =>
        new(
            new Mock<IGenericEntityService>(MockBehavior.Strict).Object,
            (table, _) => table == Document
                ? Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(documentColumns, StringComparer.OrdinalIgnoreCase))
                : throw new TimeoutException($"{table} probe timed out"),
            new FirstWarningThrows());

    private sealed class FirstWarningThrows : ILogger<CoreAncestorResolver>
    {
        private bool _thrown;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning || _thrown)
                return;
            _thrown = true;
            throw new InvalidOperationException("an unexpected fault in the decision");
        }
    }

    private static Dictionary<string, object> StagedFields() => new()
    {
        ["sprk_matter"] = new EntityReference("sprk_matter", MatterId),
        [AccessInheritance.Column] = AccessInheritance.OwnNarrowing(InheritedAccessPermission.Restricted).Serialize(),
    };

    [Fact]
    public async Task AFaultAfterTheRecordColumnIsConfirmed_KeepsTheStagedRecord_AndDecidesNoValue()
    {
        var decided = await ResolverFaultingAfterTheDocumentProbe(DocumentColumns)
            .DecideNewDocumentAccessPermissionAsync(Document, StagedFields(), InheritedAccessPermission.Restricted, CancellationToken.None);

        decided.Target.Should().BeNull("nothing was decided");
        decided.Write.Should().BeNull();
        AccessInheritance.Parse(decided.Record).Value!.OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "the staged own narrowing's record is kept, so the row's value is read as its own later");
    }

    [Fact]
    public async Task Control_WithoutTheRecordColumn_AFaultReturnsNothing()
    {
        var decided = await ResolverFaultingAfterTheDocumentProbe([InheritedAccessPermission.Column])
            .DecideNewDocumentAccessPermissionAsync(Document, StagedFields(), InheritedAccessPermission.Restricted, CancellationToken.None);

        decided.Should().Be(CoreAncestorResolver.NewDocumentAccessPermission.Undecided,
            "a column this environment does not have is never written");
    }

    [Fact]
    public async Task Control_NothingStaged_AFaultReturnsNothing()
    {
        var fields = StagedFields();
        fields.Remove(AccessInheritance.Column);

        var decided = await ResolverFaultingAfterTheDocumentProbe(DocumentColumns)
            .DecideNewDocumentAccessPermissionAsync(Document, fields, null, CancellationToken.None);

        decided.Should().Be(CoreAncestorResolver.NewDocumentAccessPermission.Undecided);
    }
}
