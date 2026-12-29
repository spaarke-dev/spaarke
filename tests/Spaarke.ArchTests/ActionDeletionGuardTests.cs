using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405an: the mark "deleted by a person" is written only in the transaction that deletes the Action, and stays. Five pins on the compiled BFF,
/// with must-fire and must-not-fire controls:
/// <list type="number">
/// <item><b>Who builds the write.</b> <see cref="RunRecorder.DeletionMarkRequest"/> is used by <see cref="ActionDeletion.PrepareAsync"/> alone.</item>
/// <item><b>Who prepares a delete.</b> <see cref="ActionDeletion.PrepareAsync"/> has a closed list of callers (<see cref="Preparers"/>).</item>
/// <item><b>One transaction.</b> Who prepares a delete takes the marks (<see cref="ActionDeletionPart.Requests"/>), builds the deletes and sends them in one
/// <c>ExecuteTransactionAsync</c>, in the same method and by no other create; nobody else takes them. Its deletes are conditional: it gives each the version of its row
/// (<c>EntityReference.RowVersion</c>) and says how a changed one is handled (<c>DeleteRequest.ConcurrencyBehavior</c>).</item>
/// <item><b>No reconciler knows the run table.</b> No type of the access areas names it, so none owns, shares or reports a mark.</item>
/// <item><b>Nothing removes a run row.</b> No BFF type that names the run table also sends a delete, and nothing builds a bulk delete.</item>
/// </list>
/// </summary>
/// <remarks>
/// Known limits: a delete whose table is chosen at run time is seen by <see cref="WriterOnlyTablesDeleteGuardTests"/>, not here; a clean-up job set up in an environment is not
/// in the repository; that the behaviour set is <c>IfRowVersionMatches</c>, and that every delete of the method has both, is for the route's own tests. Enforced by: this guard (ArchTests, Stop hook and CI).
/// </remarks>
public sealed class ActionDeletionGuardTests
{
    private const string Rules = "Sprk.Bff.Api.Services.Rules.";
    private const string Request = Rules + "Evaluation.RunRecorder." + nameof(RunRecorder.DeletionMarkRequest);
    private const string Prepare = Rules + "Execution.Deletion.ActionDeletion." + nameof(ActionDeletion.PrepareAsync);

    /// <summary>
    /// The callers that may prepare a delete: a route that checks the person's rights, puts each part into the transaction that deletes its Action, and sends it as the
    /// application, on behalf of nobody. None yet: the delete route (unified-access-control-r2) adds itself here.
    /// </summary>
    private static readonly IReadOnlyList<string> Preparers = [];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    private static IReadOnlyList<string> UsersOf(IEnumerable<Type> types, string member) =>
        [.. EngineRowSealGuardTests.UsesIn(types).Where(u => u.Member == member).Select(u => u.Method).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "405an: the write of a mark is built only where a delete is prepared, and only the listed routes prepare one")]
    public void TheMark_IsWrittenOnlyWithADelete()
    {
        Assert.Equal([Prepare], UsersOf(BffTypes.Value, Request));
        Assert.Equal(Preparers, UsersOf(BffTypes.Value, Prepare));
    }

    [Fact(DisplayName = "405an controls: another method that builds the write, or prepares a delete, is found; one that only reads a mark is not")]
    public void WhoWrites_MustFireAndMustNotFire()
    {
        var probes = IlCallScan.WithNested(typeof(MarkProbes)).ToList();

        Assert.Equal([nameof(MarkProbes.BuildsAMark)], UsersOf(probes, Request).Select(m => m.Split('.')[^1]));
        Assert.Equal([nameof(MarkProbes.PreparesADelete)], UsersOf(probes, Prepare).Select(m => m.Split('.')[^1]));
    }

    private const string Part = Rules + "Execution.Deletion." + nameof(ActionDeletionPart) + ".";
    private const string Dataverse = "Spaarke.Dataverse." + nameof(Spaarke.Dataverse.IGenericEntityService) + ".";

    private static readonly IReadOnlyList<string> OtherCreates =
        ["CreateAsync", "UpsertAsync", "CreateMultipleAsync", "UpsertMultipleAsync", "ExecuteMultipleContinueOnErrorAsync"];

    /// <summary>What is wrong with who takes the marks out of a part: only a preparer may, and it sends them with the deletes, in one transaction and nothing else.</summary>
    private static IReadOnlyList<string> TransactionProblems(IEnumerable<Type> types, IReadOnlyList<string> preparers)
    {
        var uses = EngineRowSealGuardTests.UsesIn(types);
        var takers = uses.Where(u => u.Member is Part + nameof(ActionDeletionPart.Requests) or Part + "Deconstruct" && !u.Method.StartsWith(Part, StringComparison.Ordinal))
            .Select(u => u.Method).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var problems = new List<string>();
        foreach (var taker in takers)
        {
            var asks = uses.Where(u => u.Method == taker).Select(u => u.Member).ToHashSet();
            if (!preparers.Contains(taker))
                problems.Add($"{taker}: takes the marks and is no listed preparer");
            if (!asks.Contains(typeof(DeleteRequest).FullName + "..ctor") || !asks.Contains(Dataverse + "ExecuteTransactionAsync"))
                problems.Add($"{taker}: does not send the marks and the deletes in one transaction");
            else if (!asks.Contains(typeof(DeleteRequest).FullName + ".set_" + nameof(DeleteRequest.ConcurrencyBehavior))
                     || !asks.Contains(typeof(EntityReference).FullName + ".set_" + nameof(EntityReference.RowVersion)))
                problems.Add($"{taker}: deletes without the version of the row");
            problems.AddRange(OtherCreates.Where(create => asks.Contains(Dataverse + create)).Select(create => $"{taker}: also creates by {create}"));
        }

        problems.AddRange(preparers.Except(takers).Select(preparer => $"{preparer}: prepares a delete and does not take its marks"));
        return problems;
    }

    [Fact(DisplayName = "405an: who prepares a delete sends its marks and the deletes in one transaction, and nobody else takes them")]
    public void TheMark_IsInTheDeletesOwnTransaction() => Assert.Empty(TransactionProblems(BffTypes.Value, Preparers));

    [Fact(DisplayName = "405an controls: marks sent alone, beside another create, with a delete that is not conditional, by an unlisted method or not taken at all are found; one transaction of marks and conditional deletes is not")]
    public void OneTransaction_MustFireAndMustNotFire()
    {
        var probes = IlCallScan.WithNested(typeof(TransactionProbes)).ToList();
        IReadOnlyList<string> found = [.. TransactionProblems(probes, UsersOf(probes, Prepare)).Select(p => p[(p.LastIndexOf('.', p.IndexOf(':', StringComparison.Ordinal)) + 1)..])];

        Assert.Equal(
            [
                "CreatesBeside: also creates by CreateAsync",
                "DeletesAnyVersion: deletes without the version of the row",
                "NamesNoBehaviour: deletes without the version of the row",
                "SendsTheMarksAlone: does not send the marks and the deletes in one transaction",
                "Unlisted: takes the marks and is no listed preparer",
                "DoesNotTakeThem: prepares a delete and does not take its marks",
            ],
            found);
    }

    [Fact(DisplayName = "405an: no type of the access areas names the run table, so no reconciler owns, shares or reports a mark; the control is found")]
    public void NoReconciler_NamesTheRunTable()
    {
        string[] areas = ["Sprk.Bff.Api.Services.Access", "Sprk.Bff.Api.Services.ExternalAccess"];
        var types = BffTypes.Value.Where(t => t.Namespace is { } n && areas.Any(a => n == a || n.StartsWith(a + ".", StringComparison.Ordinal))).ToList();

        Assert.Contains(typeof(Sprk.Bff.Api.Services.Access.SecureChildReconciler), types);
        Assert.Contains(typeof(Sprk.Bff.Api.Services.ExternalAccess.SecureRecordIsolationCensusJob), types);
        Assert.Empty(NamersOfTheRunTable(types));
        Assert.Equal([typeof(RunRowDeleteControlRead)], NamersOfTheRunTable([typeof(RunRowDeleteControlRead), typeof(RunRowDeleteControlOther)]));
    }

    private static IReadOnlySet<Type> NamersOfTheRunTable(IEnumerable<Type> types) =>
        IlCallScan.StringLoads(types).Where(s => s.Value.Contains(RunRecorder.RunEntity, StringComparison.OrdinalIgnoreCase)).Select(s => IlCallScan.Outermost(s.Caller)).ToHashSet();

    [Fact(DisplayName = "405an: nothing in the BFF removes a run row: no type that names the table sends a delete, and no bulk delete is built")]
    public void NothingRemovesARunRow()
    {
        Assert.Empty(RunRowDeleters(BffTypes.Value));
        Assert.Empty(BulkDeletersOf(BffTypes.Value));
    }

    [Fact(DisplayName = "405an controls: a clean-up of the run table is found, by a delete, a delete request or a bulk delete; a delete of another table and a read of this one are not")]
    public void WhoRemoves_MustFireAndMustNotFire()
    {
        Assert.Equal(
            [typeof(RunRowDeleteControl), typeof(RunRowDeleteControlNested)],
            RunRowDeleters(new[] { typeof(RunRowDeleteControl), typeof(RunRowDeleteControlNested), typeof(RunRowDeleteControlOther), typeof(RunRowDeleteControlRead) }
                .SelectMany(IlCallScan.WithNested)).OrderBy(t => t.Name, StringComparer.Ordinal));
        Assert.Equal([nameof(RunRowDeleteControl.InBulk)], BulkDeletersOf([typeof(RunRowDeleteControl), typeof(RunRowDeleteControlOther)]).Select(m => m.Split('.')[^1]));
    }

    /// <summary>The outermost types that name the run table (its logical or its entity set name) and send a delete or build the request of one, nested types included.</summary>
    private static IReadOnlyList<Type> RunRowDeleters(IEnumerable<Type> types)
    {
        var list = types.ToList();
        var naming = NamersOfTheRunTable(list);
        return
        [
            .. WriterOnlyTablesDeleteGuardTests.DeletersOf(list).Concat(WriterOnlyTablesDeleteGuardTests.DeleteRequestBuildersOf(list))
                .Select(d => d.Type).Where(naming.Contains).Distinct(),
        ];
    }

    private static IReadOnlyList<string> BulkDeletersOf(IEnumerable<Type> types) => UsersOf(types, "Microsoft.Crm.Sdk.Messages.BulkDeleteRequest..ctor");

    private static class MarkProbes
    {
        internal static CreateRequest BuildsAMark(ActionDeletionMark mark) => RunRecorder.DeletionMarkRequest(mark, ofPeriod: false, mark.ActionId);

        internal static Task<ActionDeletionPreparation> PreparesADelete(ActionDeletion deletion, ActionDeletionRead read) =>
            deletion.PrepareAsync(read, ActionDeletionChoice.ThisAction, null, CancellationToken.None);

        internal static async Task<bool> ReadsAMark(Spaarke.Dataverse.IGenericEntityService entities, Guid action) =>
            (await RunRecorder.ReadDeletedActionsAsync(entities, [action], CancellationToken.None))[action].State == ActionDeletedState.Found;
    }

    /// <summary>Never run; only their IL is read.</summary>
    private static class TransactionProbes
    {
        /// <summary>MUST NOT FIRE.</summary>
        internal static async Task InOneTransaction(ActionDeletion deletion, ActionDeletionRead read, Spaarke.Dataverse.IGenericEntityService dataverse)
        {
            foreach (var part in (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts!)
                await dataverse.ExecuteTransactionAsync([.. part.Requests, Conditional(new EntityReference("sprk_event", part.ActionId) { RowVersion = "1" })]);

            static DeleteRequest Conditional(EntityReference row) => new() { Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        }

        internal static async Task DeletesAnyVersion(ActionDeletion deletion, ActionDeletionRead read, Spaarke.Dataverse.IGenericEntityService dataverse)
        {
            foreach (var part in (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts!)
                await dataverse.ExecuteTransactionAsync([.. part.Requests, new DeleteRequest { Target = new EntityReference("sprk_event", part.ActionId) }]);
        }

        internal static async Task NamesNoBehaviour(ActionDeletion deletion, ActionDeletionRead read, Spaarke.Dataverse.IGenericEntityService dataverse)
        {
            foreach (var part in (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts!)
                await dataverse.ExecuteTransactionAsync([.. part.Requests, new DeleteRequest { Target = new EntityReference("sprk_event", part.ActionId) { RowVersion = "1" } }]);
        }

        internal static async Task SendsTheMarksAlone(ActionDeletion deletion, ActionDeletionRead read, Spaarke.Dataverse.IGenericEntityService dataverse)
        {
            foreach (var part in (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts!)
            {
                await dataverse.ExecuteTransactionAsync(part.Requests);
                await dataverse.DeleteAsync("sprk_event", part.ActionId);
            }
        }

        internal static async Task CreatesBeside(ActionDeletion deletion, ActionDeletionRead read, Spaarke.Dataverse.IGenericEntityService dataverse)
        {
            foreach (var (actionId, requests) in (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts!)
            {
                await dataverse.CreateAsync(requests[0].Target);
                await dataverse.ExecuteTransactionAsync(
                    [new DeleteRequest { Target = new EntityReference("sprk_event", actionId) { RowVersion = "1" }, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }]);
            }
        }

        internal static Task Unlisted(ActionDeletionPart part, Spaarke.Dataverse.IGenericEntityService dataverse) =>
            dataverse.ExecuteTransactionAsync(
            [
                .. part.Requests,
                new DeleteRequest { Target = new EntityReference("sprk_event", part.ActionId) { RowVersion = "1" }, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
            ]);

        internal static async Task<bool> DoesNotTakeThem(ActionDeletion deletion, ActionDeletionRead read) =>
            (await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, null, CancellationToken.None)).Parts is not null;
    }
}

// Compiled control fixtures for WhoRemoves_MustFireAndMustNotFire. Top-level types (the scan attributes a nested type to its outermost one). Never run; only their IL is read.

/// <summary>MUST FIRE: a delete of a run row for a transaction, and a bulk delete.</summary>
internal static class RunRowDeleteControl
{
    internal static DeleteRequest One(Guid id) => new() { Target = new EntityReference("sprk_processingjob", id) };

    internal static OrganizationRequest InBulk() => new Microsoft.Crm.Sdk.Messages.BulkDeleteRequest();
}

/// <summary>MUST FIRE: the table is named in a nested type, the delete is built in the outer one.</summary>
internal static class RunRowDeleteControlNested
{
    internal static DeleteRequest One(Guid id) => new() { Target = new EntityReference(Names.Table(), id) };

    private static class Names
    {
        internal static string Table() => "sprk_processingjob";
    }
}

/// <summary>MUST NOT FIRE: a delete of another table.</summary>
internal static class RunRowDeleteControlOther
{
    internal static DeleteRequest One(Guid id) => new() { Target = new EntityReference("sprk_event", id) };
}

/// <summary>MUST NOT FIRE: names the run table and deletes nothing.</summary>
internal static class RunRowDeleteControlRead
{
    internal static EntityReference One(Guid id) => new("sprk_processingjob", id);
}
