// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Mcp/Records/**`
//   - Justification: spaarkeai-mcp-bff-api-r3 task 043 (FR-12, FR-11 c). The world of spaarke_save_record_changes' tests (data-mutation and
//     auth): task 042's RecordUpdateHost for staging, the REAL RecordUpdateService over the caller's recorded Dataverse, and task 022's
//     StagedSaveRig (the REAL StagedDocumentPersistService) for each file save.

using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;
using Relocation = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records;

/// <summary>
/// Task 043's world: <see cref="RecordUpdateHost"/> (task 042) stages the proposal as the caller; the save runs
/// <see cref="SaveRecordChangesTool.RunAsync"/> over the REAL <see cref="RecordUpdateService"/> (as the host builds it) whose Dataverse is
/// <see cref="SaveUserClient"/>, the REAL <see cref="RecordDraftStore"/>, and a fresh <see cref="StagedSaveRig"/> per file save (as task 026's
/// CommitRig). The save's deadline runs on <see cref="Clock"/>.
/// </summary>
internal sealed class SaveRig : IAsyncDisposable
{
    private SaveRig(RecordUpdateHost host)
    {
        Host = host;
        User = new SaveUserClient(host.World.User);
        Updates = new RecordUpdateService(
            User,
            new StampWorld().AfterWriteRestamp,
            host.Services.GetRequiredService<ILogger<RecordUpdateService>>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
            requests: host.Services.GetRequiredService<IHttpContextAccessor>());
    }

    public RecordUpdateHost Host { get; }

    public SaveUserClient User { get; }

    public RecordUpdateService Updates { get; }

    public RecordDraftStore Drafts => Host.Drafts;

    public RecordDraftOwner Owner => RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;

    /// <summary>The save's clock: the deadline source is built on it, so a test passes the deadline with <c>Advance</c>, not by waiting.</summary>
    public FakeTimeProvider Clock { get; } = new();

    /// <summary>Every save the tool asked for, as asked.</summary>
    public List<StagedDocumentSaveRequest> SaveRequests { get; } = [];

    /// <summary>The 1-based positions of the files whose save fails (the service's upload-failed answer).</summary>
    public HashSet<int> FailSaveOf { get; } = [];

    /// <summary>The 1-based positions of the files that are saved but whose indexing could not be queued (the service's saved-with-warning answer).</summary>
    public HashSet<int> NotQueuedOf { get; } = [];

    /// <summary>One rig per file that was saved through the real service.</summary>
    public List<StagedSaveRig> Saves { get; } = [];

    /// <summary>Signalled when the first file save is reached (the fields are written by then).</summary>
    public TaskCompletionSource FileSaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private TaskCompletionSource? _saveGate;

    /// <summary>Holds every file save until <see cref="ReleaseFileSaves"/> (no sleeps).</summary>
    public void HoldFileSaves() => _saveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseFileSaves() => _saveGate!.TrySetResult();

    public static async Task<SaveRig> StartAsync() => new(await RecordUpdateHost.StartWithRecordsAsync());

    // ---- staging (task 042) ------------------------------------------------------------------------------------------------------

    public static object Change(string field, string value) => new { field, value };

    /// <summary>Stages an update of matter 2026-0142 (or project PRJ-0007) as the caller with spaarke_update_record; returns the draft id.</summary>
    public async Task<string> StageAsync(object[] changes, object[]? files = null, string recordType = "matter")
    {
        var record = recordType == "matter" ? "2026-0142" : "PRJ-0007";
        var arguments = files is null
            ? (object)new { recordType, record, changes, idempotencyKey = $"stage-{Guid.NewGuid():N}" }
            : new { recordType, record, changes, files, idempotencyKey = $"stage-{Guid.NewGuid():N}" };
        var staged = JsonOf(await Host.RunUpdateAsync(arguments));
        IsError(staged).Should().BeFalse(staged.GetRawText());
        Structured(staged).GetProperty("mode").GetString().Should().Be("confirm", staged.GetRawText());
        return Structured(staged).GetProperty("draftId").GetString()!;
    }

    public Task<RecordDraft?> ReadDraftAsync(string draftId) => Host.ReadDraftAsync(draftId);

    // ---- the tool ---------------------------------------------------------------------------------------------------------------

    /// <summary>The card's Save: <c>lookupPicks</c> and <c>saveFile</c> are sent only when given (as the card's buildSaveArguments).</summary>
    public Task<CallToolResult> SaveAsync(
        string draftId, string[] fields, string key = "press-1", Dictionary<string, string>? picks = null, bool? saveFile = null,
        HttpContext? http = null, Action<int>? onSaved = null)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["action"] = "save",
            ["fields"] = fields,
            ["lookupPicks"] = picks ?? new Dictionary<string, string>(),
            ["idempotencyKey"] = key,
        };
        if (saveFile is { } answer)
        {
            arguments["saveFile"] = answer;
        }

        return RunAsync(arguments, http, onSaved: onSaved);
    }

    public Task<CallToolResult> DiscardAsync(string draftId, string key = "cancel-1", HttpContext? http = null) =>
        RunAsync(new { draftId, action = SaveRecordChangesTool.DiscardAction, idempotencyKey = key }, http);

    public Task<CallToolResult> RunAsync(object arguments, HttpContext? http = null, CancellationToken ct = default, Action<int>? onSaved = null) =>
        SaveRecordChangesTool.RunAsync(
            Args(arguments), http ?? Host.DirectContext(), Host.World.Cache, Drafts, Updates, SaveFileAsync, User, RecordToolsHost.EnvironmentUrl,
            Host.Services.GetRequiredService<ILogger<SaveRecordChangesTool>>(), ct, time: Clock, onSaved: onSaved);

    /// <summary>Puts an entry under the proposal's key, as a save would have left it.</summary>
    public Task SeedEntryAsync(string draftId, SaveRecordChangesTool.RetryEntry entry)
    {
        var http = Host.DirectContext();
        return Host.World.Cache.SetAsync(
            McpIdempotency.TenantOf(http), SaveRecordChangesTool.RetryResource, McpIdempotency.RetryIdOf(http, Guid.Parse(draftId).ToString("D")),
            McpIdempotency.CacheVersion, entry, McpIdempotency.RetryWindow);
    }

    /// <summary>
    /// One file save: recorded as asked, then run by a fresh <see cref="StagedSaveRig"/> whose world holds the record (readable, AppendTo) as
    /// the rig's own caller. Its own caller tests (022) own the "as the caller" check; this pins the request the tool sends.
    /// </summary>
    private async Task<StagedDocumentSaveResult> SaveFileAsync(StagedDocumentSaveRequest request, HttpContext http, CancellationToken ct)
    {
        FileSaveEntered.TrySetResult();
        if (_saveGate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        SaveRequests.Add(request);
        if (FailSaveOf.Contains(SaveRequests.Count))
        {
            return new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.UploadFailed);
        }

        if (NotQueuedOf.Contains(SaveRequests.Count))
        {
            return new StagedDocumentSaveResult(Guid.NewGuid(), "document.index_not_queued");
        }

        var files = new StagedSaveRig();
        files.World.Rows[(request.RecordTable, request.RecordId)] = new Entity(request.RecordTable, request.RecordId)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", Relocation.CustomerA1),
        };
        files.Probe.Grant(request.RecordTable + "s", request.RecordId, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo);
        var result = await files.SaveAsync(
            request with { TenantId = StagedSaveRig.Tenant, CallerObjectId = Relocation.Creator }, files.Http(), ct);
        result.Saved.Should().BeTrue(result.WarningCode);
        Saves.Add(files);
        return result;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>
/// The caller's Dataverse for the save, at its module boundary: reads go to task 042's <see cref="UpdateUserClient"/> (the record and the
/// lookup tables), except the ones only a write needs, answered here: the table metadata <see cref="RecordUpdateService"/> and its item
/// mapper read, and the keyed read of one lookup row (from the same lookup tables: a row the caller cannot read is a 404). Every versioned
/// PATCH is recorded with its expected version and answered by <see cref="PatchResponse"/>; a written row is updated so the card read after
/// the save sees it. The unconditional PATCH, POST and DELETE throw: the Copilot save never sends them.
/// </summary>
internal sealed class SaveUserClient(UpdateUserClient reads) : IDataverseUserClient
{
    private static readonly Dictionary<string, (string EntitySet, string PrimaryId, (string Column, string Navigation, string Target)[] Lookups)> Tables = new()
    {
        ["sprk_matter"] = ("sprk_matters", "sprk_matterid",
        [
            ("sprk_mattertype", "sprk_MatterType", "sprk_mattertype_ref"),
            ("sprk_practicearea", "sprk_PracticeArea", "sprk_practicearea_ref"),
            ("sprk_assignedtointernal", "sprk_AssignedToInternal", "contact"),
        ]),
        ["sprk_project"] = ("sprk_projects", "sprk_projectid",
        [
            ("sprk_projecttype_ref", "sprk_ProjectType_Ref", "sprk_projecttype_ref"),
            ("sprk_practicearea", "sprk_PracticeArea", "sprk_practicearea_ref"),
            ("sprk_assignedtointernal", "sprk_AssignedToInternal", "contact"),
        ]),
    };

    private static readonly Dictionary<string, string> RelatedSets = new()
    {
        ["contact"] = "contacts",
        ["sprk_mattertype_ref"] = "sprk_mattertype_refs",
        ["sprk_practicearea_ref"] = "sprk_practicearea_refs",
        ["sprk_projecttype_ref"] = "sprk_projecttype_refs",
    };

    /// <summary>Every versioned PATCH, in order: path, body, the version it was conditional on.</summary>
    public List<(string Path, string Body, long Version)> Patches { get; } = [];

    /// <summary>Every keyed lookup-row read (the pick checks), in order.</summary>
    public List<string> PickReads { get; } = [];

    /// <summary>What the versioned PATCH answers (204 by default).</summary>
    public DataverseUserResponse PatchResponse { get; set; } = DataverseUserResponse.Ok(204, body: null);

    /// <summary>When set, the versioned PATCH throws it after it is recorded (the write may have happened).</summary>
    public Exception? PatchFault { get; set; }

    /// <summary>Runs after a PATCH is recorded (a test advances the clock here).</summary>
    public Action? AfterPatch { get; set; }

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal))
        {
            var table = relativePath["EntityDefinitions(LogicalName='".Length..].Split('\'')[0];
            if (relativePath.EndsWith("?$select=EntitySetName,PrimaryIdAttribute", StringComparison.Ordinal) && Tables.TryGetValue(table, out var t))
            {
                return Ok(new { EntitySetName = t.EntitySet, PrimaryIdAttribute = t.PrimaryId });
            }

            if (relativePath.Contains("$expand=ManyToOneRelationships", StringComparison.Ordinal) && Tables.TryGetValue(table, out t))
            {
                return Ok(new
                {
                    LogicalName = table,
                    ManyToOneRelationships = t.Lookups.Select(l => new
                    {
                        ReferencingAttribute = l.Column,
                        ReferencingEntityNavigationPropertyName = l.Navigation,
                        ReferencedEntity = l.Target,
                    }).ToArray(),
                });
            }

            if (relativePath.EndsWith("?$select=EntitySetName", StringComparison.Ordinal) && RelatedSets.TryGetValue(table, out var related))
            {
                return Ok(new { EntitySetName = related });
            }

            return reads.GetAsync(relativePath, cancellationToken);
        }

        // A keyed read of one lookup row: "{set}({id})?$select={idcol},statecode".
        var open = relativePath.IndexOf('(', StringComparison.Ordinal);
        if (open > 0 && reads.Lookups.Tables.TryGetValue(relativePath[..open], out var rows))
        {
            PickReads.Add(relativePath);
            var id = Guid.Parse(relativePath[(open + 1)..relativePath.IndexOf(')', StringComparison.Ordinal)]);
            var select = relativePath[(relativePath.IndexOf("$select=", StringComparison.Ordinal) + "$select=".Length)..].Split(',');
            var row = rows.FirstOrDefault(r => r.Any(kv => kv.Key == select[0] && Guid.TryParse(kv.Value?.ToString(), out var v) && v == id));
            return row is null
                ? Task.FromResult(DataverseUserResponse.Fail(404, "not_found", "no such row for the caller"))
                : Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(
                    row.Where(kv => select.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))));
        }

        return reads.GetAsync(relativePath, cancellationToken);
    }

    public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
        reads.GetWithFormattedValuesAsync(relativePath, cancellationToken);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
    {
        Patches.Add((relativePath, jsonBody, expectedVersion));
        AfterPatch?.Invoke();
        if (PatchFault is { } fault)
        {
            throw fault;
        }

        if (PatchResponse.IsSuccess)
        {
            Apply(relativePath, jsonBody);
        }

        return Task.FromResult(PatchResponse);
    }

    /// <summary>A written text column shows on the record read after the save (the card's result).</summary>
    private void Apply(string relativePath, string jsonBody)
    {
        var open = relativePath.IndexOf('(', StringComparison.Ordinal);
        var key = (relativePath[..open], Guid.Parse(relativePath[(open + 1)..relativePath.IndexOf(')', StringComparison.Ordinal)]));
        if (reads.Records.Rows.TryGetValue(key, out var row))
        {
            foreach (var (column, value) in JsonNode.Parse(jsonBody)!.AsObject())
            {
                if (!column.Contains('@', StringComparison.Ordinal) && value is JsonValue text && text.TryGetValue<string>(out var s))
                {
                    row[column] = s;
                }
            }
        }
    }

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The Copilot save never sends an unconditional PATCH.");

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The save never POSTs as the caller.");

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The save never POSTs as the caller.");

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The save never DELETEs.");

    private static Task<DataverseUserResponse> Ok(object body) =>
        Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body)));
}
