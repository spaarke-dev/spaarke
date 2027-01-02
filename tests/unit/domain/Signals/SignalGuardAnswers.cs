using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Domain.Dataverse;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>A run for a test that compiles a rule and runs no query: no released batch, nothing to prove.</summary>
internal static class SignalTestRun
{
    public static SignalEvaluationRun NoBatches { get; } = new(new HashSet<Guid>(), _ => Task.CompletedTask);
}

/// <summary>
/// What Dataverse answers the proof of a run of Signal evaluation (<see cref="SignalEvaluationProbe"/>), for a fake
/// <see cref="IGenericEntityService"/>: by default everything is proven and there is no batch.
/// </summary>
internal sealed class SignalGuardAnswers
{
    private static readonly Guid Me = Guid.Parse("04100000-0000-4000-8000-000000000001");
    private static readonly TablePrivilege BatchRead = new(Guid.Parse("04100000-0000-4000-8000-000000000002"), "prvReadsprk_ImportBatch", "Read");

    private static readonly string[] BatchEnd = [ImportBatchStore.StatusColumn, ImportBatchStore.ReleasedByColumn, ImportBatchStore.RolledBackByColumn];

    /// <summary>The proof being answered: 1 is the start of the first run, 2 the next proof, and so on.</summary>
    public int Proof { get; private set; }

    /// <summary>The proofs the changes below hold for; null: every one.</summary>
    public Func<int, bool>? During { get; set; }

    /// <summary>Tables whose flag column no profile grants Read on.</summary>
    public HashSet<string> FlagNotGranted { get; } = new(StringComparer.Ordinal);

    /// <summary>Columns of the batch table no profile grants Read on.</summary>
    public HashSet<string> BatchColumnNotGranted { get; } = new(StringComparer.Ordinal);

    /// <summary>Tables whose flag column is not field-secured.</summary>
    public HashSet<string> FlagNotSecured { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether a column of the batch table is field-secured, by column and proof; null: the metadata does not say. Default: yes.</summary>
    public Func<string, int, bool?>? BatchColumnSecured { get; set; }

    /// <summary>Columns the batch table's metadata does not hold.</summary>
    public HashSet<string> BatchColumnMissing { get; } = new(StringComparer.Ordinal);

    /// <summary>The fault of the batch table's metadata read.</summary>
    public Exception? BatchMetadataFault { get; set; }

    /// <summary>The grants come from a team's profile, not from the user's own.</summary>
    public bool ThroughTeam { get; set; }

    /// <summary>The connection's own user is not answered.</summary>
    public bool NoOwnUser { get; set; }

    /// <summary>The fault of the field permission read.</summary>
    public Exception? PermissionFault { get; set; }

    /// <summary>How the connection holds Read on the batch table; null: not at all.</summary>
    public (PrivilegeDepth Depth, bool IsFiltered)? BatchReadHeld { get; set; } = (PrivilegeDepth.Global, false);

    /// <summary>The types of other columns the metadata states, by table and column; null: the metadata does not say.</summary>
    public Dictionary<(string Table, string Column), string?> ColumnTypes { get; } = new()
    {
        [("sprk_matter", "sprk_matterstatus")] = "Picklist",
        [("sprk_matter", "sprk_mattertype")] = "Lookup",
        [("sprk_event", "statuscode")] = "Status",
        [("sprk_matter", "sprk_opendate")] = "DateTime",
        [("sprk_communication", "sprk_receiveddate")] = "DateTime",
        [("sprk_event", "sprk_duedate")] = "DateTime",
    };

    /// <summary>The whole metadata of a column, by table, in place of its type above.</summary>
    public Dictionary<(string Table, string Column), ColumnMetadata> Columns { get; } = new();

    /// <summary>Columns of these that a field security profile of the user grants Read on.</summary>
    public HashSet<(string Table, string Column)> Granted { get; } = new();

    /// <summary>A reference table that a lookup of a subject points to.</summary>
    public ReferenceTable? Types { get; set; }

    public HashSet<string> WithoutBatchColumn { get; } = new(StringComparer.Ordinal);

    public List<Entity> Batches { get; } = new();

    public int BatchPageSize { get; set; } = 5000;

    public int? BatchFaultOnPage { get; set; }

    public int BatchPagesRead { get; private set; }

    /// <summary>Told before each page of the batches is answered.</summary>
    public Action? OnBatchPage { get; set; }

    /// <summary>The reads that exist only for the guard: the proofs, the batches and the left-out read.</summary>
    public int Reads { get; set; }

    /// <summary>How often the System Administrator role was asked for.</summary>
    public int AdministratorReads { get; private set; }

    public List<Guid> LeftOutAsked { get; } = new();

    private bool Applies => During?.Invoke(Proof) ?? true;

    public Guid Batch(ImportBatchStatus status, bool named = true)
    {
        var batch = new Entity(ImportBatchStore.EntityName, Guid.NewGuid());
        Batches.Add(batch);
        SetStatus(batch.Id, status, named);
        return batch.Id;
    }

    public void SetStatus(Guid batch, ImportBatchStatus status, bool named = true)
    {
        var row = Batches.Single(b => b.Id == batch);
        row[ImportBatchStore.StatusColumn] = new OptionSetValue((int)status);
        var person = named ? new EntityReference("systemuser", Me) : null;
        row[ImportBatchStore.ReleasedByColumn] = status == ImportBatchStatus.Released ? person : null;
        row[ImportBatchStore.RolledBackByColumn] = status == ImportBatchStatus.RolledBack ? person : null;
    }

    /// <summary>The answer to a query of the proof, of the batch read or of the left-out read; null for any other query.</summary>
    /// <param name="rows">The fake's rows of a table, for the left-out read.</param>
    public EntityCollection? Answer(QueryExpression query, Func<string, IEnumerable<Entity>> rows)
    {
        var answer = AnswerCore(query, rows);
        if (answer is not null) Reads++;
        return answer;
    }

    private EntityCollection? AnswerCore(QueryExpression query, Func<string, IEnumerable<Entity>> rows)
    {
        if (query.EntityName == "systemuser" && query.Criteria.Conditions.Any(c => c.Operator == ConditionOperator.EqualUserId))
        {
            Proof++;
            return Applies && NoOwnUser ? new EntityCollection() : new EntityCollection([new Entity("systemuser", Me)]);
        }

        if (query.EntityName == "role")
        {
            AdministratorReads++;
            return new EntityCollection([new Entity("role", Guid.NewGuid())]); // this identity is an administrator, and that proves nothing
        }

        if (query.EntityName == "fieldpermission")
        {
            if (Applies && PermissionFault is { } fault) throw fault;
            var throughTeam = query.LinkEntities.Any(l => l.LinkToEntityName == "teamprofiles");
            var granted = SignalGuardTerms.FlagTables.Where(t => throughTeam == ThroughTeam && !(Applies && FlagNotGranted.Contains(t)));
            return new EntityCollection(granted.Select(t => new Entity("fieldpermission", Guid.NewGuid())
            {
                ["entityname"] = t,
                ["attributelogicalname"] = SignalGuardTerms.FlagColumn,
            }).Concat(BatchEnd.Where(c => throughTeam == ThroughTeam && !(Applies && BatchColumnNotGranted.Contains(c)))
                .Select(c => new Entity("fieldpermission", Guid.NewGuid())
                {
                    ["entityname"] = ImportBatchStore.EntityName,
                    ["attributelogicalname"] = c,
                })).Concat(Granted.Where(_ => !throughTeam).Select(c => new Entity("fieldpermission", Guid.NewGuid())
                {
                    ["entityname"] = c.Table,
                    ["attributelogicalname"] = c.Column,
                })).ToList());
        }

        if (Types is not null && query.EntityName == ReferenceTable.Name)
        {
            return Types.Answer(query);
        }

        if (query.EntityName == ImportBatchStore.EntityName)
        {
            OnBatchPage?.Invoke();
            BatchPagesRead++;
            var page = query.PageInfo.PageNumber;
            if (page == BatchFaultOnPage) throw new TimeoutException("Dataverse timed out.");
            return new EntityCollection(Batches.Skip((page - 1) * BatchPageSize).Take(BatchPageSize).ToList())
            {
                MoreRecords = Batches.Count > page * BatchPageSize,
                PagingCookie = $"<cookie page=\"{page}\" />",
            };
        }

        if (query.ColumnSet.Columns.Contains(SignalGuardTerms.FlagColumn))
        {
            var ids = query.Criteria.Conditions.Single(c => c.Operator == ConditionOperator.In).Values.Cast<Guid>().ToHashSet();
            LeftOutAsked.AddRange(ids);
            // Only the columns the query asks for, as Dataverse answers.
            return new EntityCollection(rows(query.EntityName).Where(r => ids.Contains(r.Id)).Select(r =>
            {
                var answer = new Entity(r.LogicalName, r.Id);
                foreach (var column in query.ColumnSet.Columns.Where(r.Contains)) answer[column] = r[column];
                return answer;
            }).ToList());
        }

        return null;
    }

    public Task<IReadOnlyDictionary<string, ColumnMetadata>> ColumnsAsync(string table)
    {
        Reads++;
        var columns = new Dictionary<string, ColumnMetadata>();
        if (table == ImportBatchStore.EntityName)
        {
            if (Applies && BatchMetadataFault is { } fault) throw fault;
            foreach (var name in BatchEnd.Where(c => !(Applies && BatchColumnMissing.Contains(c))))
            {
                columns[name] = new(name, null, true, BatchColumnSecured is { } secured ? secured(name, Proof) : true, null);
            }

            return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(columns);
        }

        if (Types is not null && table == ReferenceTable.Name) return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(Types.Columns);

        foreach (var ((_, name), type) in ColumnTypes.Where(c => c.Key.Table == table)) columns[name] = new(name, type, true, false, null);
        foreach (var ((_, name), metadata) in Columns.Where(c => c.Key.Table == table)) columns[name] = metadata;
        columns[SignalGuardTerms.FlagColumn] = new(SignalGuardTerms.FlagColumn, "Boolean", true, !FlagNotSecured.Contains(table), null);
        if (!WithoutBatchColumn.Contains(table)) columns[SignalGuardTerms.BatchColumn] = new(SignalGuardTerms.BatchColumn, "Lookup", true, false, null);
        if (table == MigrationGuard.EventTable) columns[SignalGuardTerms.EventSourceColumn] = new(SignalGuardTerms.EventSourceColumn, "Picklist", true, false, null);
        return Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(columns);
    }

    public Task<IReadOnlyList<TablePrivilege>> TablePrivilegesAsync()
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<TablePrivilege>>([new(Guid.NewGuid(), "prvWritesprk_ImportBatch", "Write"), BatchRead]);
    }

    public Task<IReadOnlyList<HeldPrivilege>> HeldPrivilegesAsync(IReadOnlyCollection<string> names)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<HeldPrivilege>>(
            names.Contains(BatchRead.Name) && (Applies ? BatchReadHeld : (PrivilegeDepth.Global, false)) is { } held
                ? [new(BatchRead.Id, held.Depth, held.IsFiltered, Guid.Empty)]
                : []);
    }
}
