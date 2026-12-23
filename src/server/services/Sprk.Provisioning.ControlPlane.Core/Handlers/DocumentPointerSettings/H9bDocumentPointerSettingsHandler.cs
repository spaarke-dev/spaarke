// -----------------------------------------------------------------------------
// H9bDocumentPointerSettingsHandler.cs
//
// L2 CONTROL-PLANE H9b — the two document-pointer settings of the stamp BFF (#4203 item 2; DocumentPointerSettingNames).
//
// WHY: a stamp redeploy (H2a) replaces the production site's app settings, so a value a person set there is lost, and a new
//   stamp never got one. H9b checks the stamp's documents on every run and writes each setting only when its check holds.
//
// WHAT, in this order:
//   1. The Worker can be relied on to read both columns. If not: refuse; no count is reported.
//   2. Read both settings on both slots.
//   3. Read and compare every document with an item id (active and inactive, all pages). Any empty or different copy: stop at
//      the manual gate h9b-document-copies-need-review. Nothing is written and nothing is turned off.
//   4. Make both names slot-sticky (names only, no value), so neither a swap nor H9's next staging rebuild moves or drops
//      a value; then write the backfill setting.
//   5. The container setting:
//        a slot holds an explicit value other than true  -> never overwritten; reported as owed;
//        on in at least one slot                         -> on in both (the decision was already made);
//        absent in both, no document has an item id      -> on;
//        absent in both, some do                         -> left alone; reported as owed (its own check needs a person).
//      The documents are read again before this write, so one created since step 3 is seen.
//   6. The BFF answers its health check.
//   "Owed" completes the run but never as a plain success: InterStepState.OwedItems and the gate evidence name the setting
//   and the next command, H13 repeats it in its completion log, and every later run reports it again.
//
// WRITES: only the value "true", only these two settings, never a removal, never a document. Slot-sticky names first
//   (ISlotStickyNameWriter), then both slots merged (IAppServiceSettingsWriter), then read back on both. H9's
//   ISlotStickyAppSettingWriter is not used: it rebuilds staging from production and drops what only staging holds.
// DAG: [H9b] = { H9 }: the columns exist (H6) and the deployed BFF keeps the copy itself. H13 names H9b directly.
// AUTH: Dataverse as the L2 Worker (H11b's identity); the settings through H4b's and H9's ARM client. No secret.
// IDEMPOTENCY: Level 3 key document-pointer-settings-{customerId}. A gate is not a completion: advancing it re-runs H9b.
//   A failure part-way leaves the run resumable, and a resume re-checks and writes only what is missing.
// DIAGNOSTICS: setting names, slot states and counts only.
// -----------------------------------------------------------------------------

using System.Text.Json;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.BffDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Codes = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingsRejectionCodes;
using Gates = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingsGates;
using Names = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingNames;
using State = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingState;

namespace Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H9bDocumentPointerSettingsHandler : IProvisioningHandler
{
    /// <summary>Handler identifier.</summary>
    public const string HandlerIdentifier = HandlerIds.H9b;

    /// <summary>Non-secret parameter key carrying the stamp's Entra tenant id.</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Non-secret parameter key carrying the customer's subscription id.</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    private readonly IProvisioningRunRepository _repository;
    private readonly IDocumentPointerDataverseReader _documents;
    private readonly ISlotStickyNameWriter _stickyNames;
    private readonly IAppServiceSettingsWriter _writer;
    private readonly IAppServiceSettingsReader _reader;
    private readonly IHealthProbe _healthProbe;
    private readonly BffDeployOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<H9bDocumentPointerSettingsHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>Constructs the handler.</summary>
    public H9bDocumentPointerSettingsHandler(
        IProvisioningRunRepository repository,
        IDocumentPointerDataverseReader documents,
        ISlotStickyNameWriter stickyNames,
        IAppServiceSettingsWriter writer,
        IAppServiceSettingsReader reader,
        IHealthProbe healthProbe,
        IOptions<BffDeployOptions> options,
        TimeProvider timeProvider,
        ILogger<H9bDocumentPointerSettingsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(stickyNames);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(healthProbe);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _repository = repository;
        _documents = documents;
        _stickyNames = stickyNames;
        _writer = writer;
        _reader = reader;
        _healthProbe = healthProbe;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary><c>document-pointer-settings-{customerId}</c>.</summary>
    internal static string BuildIdempotencyKey(string customerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        return $"document-pointer-settings-{customerId}";
    }

    /// <inheritdoc/>
    public async Task<HandlerResult> HandleAsync(HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.CustomerId);
        if (!string.Equals(envelope.HandlerId, HandlerIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"H9bDocumentPointerSettingsHandler invoked with mismatched HandlerId '{envelope.HandlerId}' (expected '{HandlerIdentifier}').");
        }

        var read = await _repository.ReadRunAsync(envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, Codes.RunNotFound,
                $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }
        var run = read.Run;
        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId);
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation("H9b idempotent no-op: runId={RunId}", envelope.RunId);
            return new HandlerResult.Success(idempotencyKey);
        }

        var pass = new Pass();
        try
        {
            return await RunPassAsync(run, read.ETag, idempotencyKey, Target.From(run), pass, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RefusalException refusal)
        {
            return await FailAsync(run, read.ETag, refusal.Code, refusal.Message, pass, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "H9b infrastructure fault: runId={RunId}", envelope.RunId);
            return await FailAsync(run, read.ETag, Codes.InfrastructureError,
                $"Document-pointer settings infrastructure error: {ex.GetType().Name}. Resuming re-checks everything and writes " +
                "only what is missing.", pass, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HandlerResult> RunPassAsync(
        ProvisioningRun run, string etag, string idempotencyKey, Target target, Pass pass, CancellationToken ct)
    {
        // (1) Can the Worker read the copy at all?
        switch (await _documents.ConfirmAccessAsync(target.EnvironmentUrl, target.TenantId, ct).ConfigureAwait(false))
        {
            case DocumentPointerAccessOutcome.Confirmed:
                break;
            case DocumentPointerAccessOutcome.NotConfirmed no:
                throw new RefusalException(Codes.CannotReadBoundCopy,
                    $"Cannot read the bound copy: {no.Reason}. No document was counted and nothing was written.");
            case DocumentPointerAccessOutcome.Failure failure:
                throw new RefusalException(Codes.DataverseReadFailed, $"{failure.Diagnostic} Nothing was written.");
            default:
                throw new System.Diagnostics.UnreachableException("DocumentPointerAccessOutcome union changed — update H9b.");
        }

        // (2) Both settings, both slots.
        pass.Slots = await ReadSlotsAsync(target, ct).ConfigureAwait(false);

        // (3) Every document.
        pass.Counts = await CountAsync(target, ct).ConfigureAwait(false);
        if (!pass.Counts.AllEqual)
        {
            return await GateAsync(run, etag, idempotencyKey, pass, ct).ConfigureAwait(false);
        }

        // (4) Both names sticky, then the backfill setting.
        var sticky = await _stickyNames.EnsureStickyNamesAsync(
            target.SubscriptionId, target.ResourceGroupName, target.AppServiceName, Names.All, ct).ConfigureAwait(false);
        if (sticky is not SlotStickyAppSettingResult.Success)
        {
            throw WriteRefusal(string.Join(" and ", Names.All), (sticky as SlotStickyAppSettingResult.Failure)?.Diagnostic
                ?? "a slot swap is in flight on the BFF.", pass);
        }
        await WriteAsync(target, Names.BackfillComplete, pass, ct).ConfigureAwait(false);

        // (5) The container setting.
        var strict = pass.Slots.Of(Names.StrictContainer);
        OwedItem? owed = null;
        if (strict.Contains(State.SetNotTrue))
        {
            owed = new OwedItem(Names.StrictContainer, Gates.StrictExplicitNext);
        }
        else if (strict.All(s => s == State.Absent) && pass.Counts.WithItemId > 0)
        {
            owed = new OwedItem(Names.StrictContainer, Gates.StrictOwedNext);
        }
        else
        {
            var decided = strict.Contains(State.On);
            if (strict.Any(s => s != State.On))
            {
                // A document can have been created since step 3 (the write above restarts the BFF, which takes a while).
                pass.Counts = await CountAsync(target, ct).ConfigureAwait(false);
                if (!pass.Counts.AllEqual)
                {
                    return await GateAsync(run, etag, idempotencyKey, pass, ct).ConfigureAwait(false);
                }
            }
            if (decided || pass.Counts.WithItemId == 0)
            {
                await WriteAsync(target, Names.StrictContainer, pass, ct).ConfigureAwait(false);
            }
            else
            {
                owed = new OwedItem(Names.StrictContainer, Gates.StrictOwedNext);
            }
        }

        // (6) Always, not only after a write: a resume after a failed probe has nothing left to write.
        var probe = await _healthProbe.ProbeAsync(
            new HealthProbeRequest(
                TargetUrl: $"{target.BffApiUrl.TrimEnd('/')}/{_options.DefaultHealthCheckPath.TrimStart('/')}",
                MaxRetries: _options.HealthProbeMaxRetries,
                Interval: _options.HealthProbeInterval,
                RequestTimeout: _options.HealthProbeRequestTimeout),
            ct).ConfigureAwait(false);
        if (probe is HealthProbeResult.Failure unhealthy)
        {
            throw new RefusalException(Codes.BffUnhealthy,
                $"The BFF did not answer its health check after {unhealthy.AttemptsUsed} attempt(s). Settings written in this " +
                $"pass: {pass.WrittenText}. Resuming checks again.");
        }

        return await CompleteAsync(run, etag, idempotencyKey, pass, owed, ct).ConfigureAwait(false);
    }

    private async Task<DocumentPointerCounts> CountAsync(Target target, CancellationToken ct)
        => await _documents.CountAsync(target.EnvironmentUrl, target.TenantId, ct).ConfigureAwait(false) switch
        {
            DocumentPointerCountOutcome.Counted counted => counted.Counts,
            DocumentPointerCountOutcome.Failure failure => throw new RefusalException(Codes.DataverseReadFailed,
                $"{failure.Diagnostic} A partial read is never a pass. Resuming reads every document again."),
            _ => throw new System.Diagnostics.UnreachableException("DocumentPointerCountOutcome union changed — update H9b."),
        };

    private async Task<SlotStates> ReadSlotsAsync(Target target, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(
            new AppServiceSettingsReadRequest(target.SubscriptionId, target.ResourceGroupName, target.AppServiceName, Names.All), ct)
            .ConfigureAwait(false);
        if (read is not AppServiceSettingsReadResult.Read ok)
        {
            throw new RefusalException(Codes.SettingsReadFailed,
                $"The BFF's settings could not be read: {((AppServiceSettingsReadResult.Failure)read).Diagnostic}");
        }
        string[] required = [ArmAppServiceSettingsWriter.ProductionSlotName, ArmAppServiceSettingsWriter.StagingSlotName];
        if (required.FirstOrDefault(slot => !ok.Slots.ContainsKey(slot)) is { } missing)
        {
            throw new RefusalException(Codes.SettingsReadFailed, $"The BFF's settings read did not include the {missing} slot.");
        }
        return new SlotStates(ok.Slots[required[0]], ok.Slots[required[1]]);
    }

    /// <summary>Turns one setting on, on both slots, and reads it back. Writes nothing where it is already in place.</summary>
    private async Task WriteAsync(Target target, string name, Pass pass, CancellationToken ct)
    {
        var before = pass.Slots!;
        var merge = await _writer.MergeAsync(
            new AppServiceSettingsWriteRequest(target.SubscriptionId, target.ResourceGroupName, target.AppServiceName,
                new Dictionary<string, string>(StringComparer.Ordinal) { [name] = Names.OnValue }), ct).ConfigureAwait(false);
        if (merge is AppServiceSettingsWriteResult.Failure mergeFailure)
        {
            throw WriteRefusal(name, mergeFailure.Diagnostic, pass);
        }
        pass.Written.AddRange(((AppServiceSettingsWriteResult.Success)merge).SlotsWritten.Select(slot =>
            before.In(slot, name) == State.SetNotTrue
                ? $"{name} ({slot}, replaced an explicit value other than true)"
                : $"{name} ({slot})"));

        pass.Slots = await ReadSlotsAsync(target, ct).ConfigureAwait(false);
        if (pass.Slots.Of(name).Any(s => s != State.On))
        {
            throw new RefusalException(Codes.ReadBackMismatch,
                $"{name} does not read back as true on both slots ({pass.Slots.Text(name)}). Resuming checks and writes again.");
        }
    }

    private static RefusalException WriteRefusal(string name, string diagnostic, Pass pass)
        => new(Codes.SettingsWriteFailed,
            $"Writing {name} failed: {diagnostic} Settings written before that in this pass: {pass.WrittenText}. Resuming " +
            "checks again and writes only what is missing.");

    private static object Evidence(Pass pass, string outcome, IReadOnlyList<OwedItem> owed, string? remedy = null) => new
    {
        outcome,
        documentsWithItemId = pass.Counts?.WithItemId,
        copiesEqual = pass.Counts?.Equal,
        copiesEmpty = pass.Counts?.Empty,
        copiesDifferent = pass.Counts?.Different,
        slots = pass.Slots is { } slots ? Names.All.ToDictionary(n => n, slots.Text, StringComparer.Ordinal) : null,
        written = pass.Written,
        owedItems = owed,
        remedy,
    };

    private async Task<HandlerResult> GateAsync(
        ProvisioningRun run, string etag, string idempotencyKey, Pass pass, CancellationToken ct)
    {
        run.Status = RunStatus.WaitingOnGate;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = null;
        run.GateStates[Gates.DocumentsNeedReview] = new GateEntry
        {
            Status = GateState.Pending,
            VerifierHandler = HandlerIdentifier,
            Evidence = JsonSerializer.SerializeToElement(
                Evidence(pass, "documents with an empty or different copy", [], Gates.DocumentsNeedReviewRemedy)),
        };
        _logger.LogWarning("H9b stopped at a manual gate: runId={RunId} empty={Empty} different={Different}",
            run.RunId, pass.Counts!.Empty, pass.Counts.Different);
        return await SaveAsync(run, etag, idempotencyKey, ct).ConfigureAwait(false);
    }

    private async Task<HandlerResult> CompleteAsync(
        ProvisioningRun run, string etag, string idempotencyKey, Pass pass, OwedItem? owed, CancellationToken ct)
    {
        IReadOnlyList<OwedItem> owedItems = owed is null ? [] : [owed];
        var evidence = JsonSerializer.SerializeToElement(Evidence(pass,
            owedItems.Count == 0 ? "completed" : $"completed, {owedItems.Count} item owed", owedItems));
        var now = _timeProvider.GetUtcNow();
        run.MarkPhaseSucceeded(HandlerIdentifier, now);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = now - TimeSpan.FromMilliseconds(1),
            CompletedAt = now,
            IdempotencyKey = idempotencyKey,
            JobId = run.RunId,
        });
        run.ErrorDetail = null;
        run.InterStepState.OwedItems = owedItems.Count == 0 ? null : [.. owedItems];
        if (run.GateStates.TryGetValue(Gates.DocumentsNeedReview, out var review) && review.Status == GateState.Pending)
        {
            review.Status = GateState.Verified;
            review.VerifiedAt = now;
            review.Evidence = evidence;
        }
        run.GateStates[Gates.Completed] = new GateEntry
        {
            Status = GateState.Verified,
            VerifiedAt = now,
            VerifierHandler = HandlerIdentifier,
            Evidence = evidence,
        };
        if (owed is null)
        {
            _logger.LogInformation("H9b completed: runId={RunId} documents={Documents} written={Written}",
                run.RunId, pass.Counts!.WithItemId, pass.WrittenText);
        }
        else
        {
            _logger.LogWarning("H9b completed, 1 item owed: runId={RunId} setting={Setting} slots={Slots} written={Written}",
                run.RunId, owed.Item, pass.Slots!.Text(owed.Item), pass.WrittenText);
        }
        return await SaveAsync(run, etag, idempotencyKey, ct).ConfigureAwait(false);
    }

    private async Task<HandlerResult> SaveAsync(ProvisioningRun run, string etag, string idempotencyKey, CancellationToken ct)
        => await _repository.ReplaceRunAsync(run, etag, ct).ConfigureAwait(false) switch
        {
            ReplaceRunResult.Conflict conflict => new HandlerResult.Failure(FailureClass.Resumable, Codes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H9b's read and write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resuming re-runs H9b."),
            ReplaceRunResult.NotFound => new HandlerResult.Failure(FailureClass.Resumable, Codes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H9b was in flight."),
            _ => new HandlerResult.Success(idempotencyKey),
        };

    private async Task<HandlerResult> FailAsync(
        ProvisioningRun run, string etag, string code, string diagnostic, Pass pass, CancellationToken ct)
    {
        _logger.LogWarning("H9b refused: runId={RunId} code={Code} written={Written}", run.RunId, code, pass.WrittenText);
        run.MarkPhaseFailed(HandlerIdentifier, RunStatus.Failed, $"[{code}] {diagnostic}");
        run.RecordFailureGate($"h9b-{code}", HandlerIdentifier, JsonSerializer.SerializeToElement(Evidence(pass, "refused", [])));
        if (await _repository.ReplaceRunAsync(run, etag, ct).ConfigureAwait(false) is not ReplaceRunResult.Success)
        {
            _logger.LogWarning("H9b failure state was not saved (another writer, or the run was deleted): runId={RunId}", run.RunId);
        }
        return new HandlerResult.Failure(FailureClass.Resumable, code, diagnostic);
    }

    /// <summary>Where the stamp's BFF and Dataverse environment are.</summary>
    private sealed record Target(
        string EnvironmentUrl, string TenantId, string SubscriptionId, string ResourceGroupName, string AppServiceName, string BffApiUrl)
    {
        public static Target From(ProvisioningRun run)
        {
            var parameters = run.Parameters.NonSecret;
            var state = run.InterStepState;
            if (!Guid.TryParse(parameters.TryGetValue(TenantIdParameterKey, out var t) ? t : null, out var tenant) || tenant == Guid.Empty)
            {
                throw new RefusalException(Codes.MissingInput, $"Run parameter '{TenantIdParameterKey}' must be the stamp's directory id.");
            }
            return new Target(
                Required(state.DataverseEnvUrl, "InterStepState.dataverseEnvUrl (H5)"),
                tenant.ToString("D"),
                Required(parameters.TryGetValue(SubscriptionIdParameterKey, out var s) ? s : null, $"Run parameter '{SubscriptionIdParameterKey}'"),
                Required(state.ResourceGroupName, "InterStepState.resourceGroupName (H2a)"),
                Required(state.AppServiceName, "InterStepState.appServiceName (H2a)"),
                Required(state.BffApiUrl, "InterStepState.bffApiUrl (H9)"));
        }

        private static string Required(string? value, string name)
            => string.IsNullOrWhiteSpace(value)
                ? throw new RefusalException(Codes.MissingInput, $"{name} is absent. Nothing was read or written.")
                : value.Trim();
    }

    /// <summary>The state of both settings on both slots, never a raw value.</summary>
    private sealed class SlotStates(IReadOnlyDictionary<string, string> production, IReadOnlyDictionary<string, string> staging)
    {
        public IReadOnlyList<State> Of(string name) => [Get(production, name), Get(staging, name)];

        public State In(string slot, string name)
            => Get(slot == ArmAppServiceSettingsWriter.StagingSlotName ? staging : production, name);

        public string Text(string name)
            => $"{ArmAppServiceSettingsWriter.ProductionSlotName}: {Word(Get(production, name))}; " +
               $"{ArmAppServiceSettingsWriter.StagingSlotName}: {Word(Get(staging, name))}";

        private static State Get(IReadOnlyDictionary<string, string> slot, string name)
            => Names.StateOf(slot.TryGetValue(name, out var value) ? value : null);

        private static string Word(State state) => state switch
        {
            State.On => "true",
            State.Absent => "absent",
            _ => "set, not true",
        };
    }

    /// <summary>What one pass read and wrote.</summary>
    private sealed class Pass
    {
        public SlotStates? Slots { get; set; }
        public DocumentPointerCounts? Counts { get; set; }
        public List<string> Written { get; } = [];
        public string WrittenText => Written.Count == 0 ? "none" : string.Join(", ", Written);
    }

    private sealed class RefusalException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
