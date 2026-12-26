using System.Globalization;
using System.Net;
using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>Task 037b (b2b): one member right the commit creates. Every value is the server's re-composition of the request. The run id is
/// not here, nor are the family and the basis right: <see cref="IpWizardMemberWriter.CreateAsync"/> takes all three only from the bound run
/// (uac-r2 b2b pass 2, F4).</summary>
/// <param name="MemberKey">The wizard member key: <c>sprk_wizardmemberkey</c> (with the run id, the right's alternate key <c>sprk_ipright_wizardrun</c>).</param>
/// <param name="OfficeId">The member's office.</param>
/// <param name="IpType">The basis right's IP type.</param>
/// <param name="FilingTypeId">The filing type the server chose.</param>
/// <param name="ParentRightId">The procedural parent (the basis right), or none.</param>
/// <param name="PlannedStageId">The Planned stage of the IP type: every member is created Planned.</param>
/// <param name="Purpose">The field-mapping purpose key.</param>
/// <param name="MatterId">The request's matter (FR-28), or none.</param>
/// <param name="ApprovedByUserId">Approved to file by (a user; the gate re-checked them).</param>
/// <param name="ApprovedOn">Approved to file on.</param>
/// <param name="TargetFilingDate">The target filing date.</param>
/// <param name="Facts">The member's facts by name (<see cref="IpClassification.FactColumns"/>), trimmed, blanks dropped.</param>
/// <param name="Name">The right's <c>sprk_name</c> set by the server, or <c>null</c> when the purpose's mapping profile fills it.</param>
internal sealed record IpWizardMemberSpec(
    string MemberKey, Guid OfficeId, long IpType, Guid FilingTypeId, Guid? ParentRightId,
    Guid PlannedStageId, string Purpose, Guid? MatterId, Guid? ApprovedByUserId, DateOnly? ApprovedOn, DateOnly? TargetFilingDate,
    IReadOnlyDictionary<string, string> Facts, string? Name);

/// <summary>
/// Task 037b (uac-r2 b2b pass 1, F4 (b)): the member create's run key, the ONE channel past the writer-only refusal of the run-key columns
/// (<see cref="Columns"/>) on <c>sprk_ipright</c>. Carried only on <see cref="RecordCreationRequest.IpWizardRunKey"/>, which no HTTP body,
/// header or column can carry; only <see cref="IpWizardMemberWriter.CreateAsync"/> sets it (ArchTest <c>IpWizardRunKeyChannelGuardTests</c>).
/// The pipeline lifts the refusal for these two columns alone, for a caller's create of a right, and only when the body's values are
/// exactly this run key (<c>RecordCreationService.IpWizardRunKey.cs</c>).
/// </summary>
/// <param name="RunId">The bound run id the body writes to <c>sprk_filingbatchid</c>.</param>
/// <param name="MemberKey">The member key the body writes to <c>sprk_wizardmemberkey</c>.</param>
internal sealed record IpWizardRunKeyRoute(Guid RunId, string MemberKey)
{
    /// <summary>The run-key columns: writer-only and mapping-protected on <c>sprk_ipright</c> (<c>RecordTableRules.Ip.cs</c>).</summary>
    internal static IReadOnlyList<string> Columns { get; } = [IpWizardMemberWriter.FilingBatchColumn, IpWizardMemberWriter.MemberKeyColumn];

    /// <summary>Whether the route names a run and a member key (an unknown route is an argument error, never a lift).</summary>
    internal bool IsKnown => RunId != Guid.Empty && !string.IsNullOrWhiteSpace(MemberKey);
}

/// <summary>Task 037b (b2b): what one member create came to.</summary>
internal enum IpWizardMemberCreateOutcome
{
    /// <summary>The right was created by this call.</summary>
    Created,

    /// <summary>The run key's alternate key refused the create: a concurrent or earlier request of this run created the member. Nothing
    /// was written by this call; the commit re-reads the run's rights as the caller.</summary>
    AlreadyExists,

    /// <summary>Not written: a fact or the create pipeline refused it; <see cref="IpWizardMemberCreateResult.RefusalCode"/> says why.</summary>
    Refused,

    /// <summary>The create could not be decided or faulted (Dataverse unavailable, an upstream fault): not written, and the run is re-drivable.</summary>
    Faulted,
}

/// <summary>Task 037b (b2b): <see cref="IpWizardMemberWriter.CreateAsync"/>'s answer. Codes and ids only.</summary>
internal sealed record IpWizardMemberCreateResult(IpWizardMemberCreateOutcome Outcome, Guid? RightId, string? RefusalCode)
{
    internal static IpWizardMemberCreateResult Fault(string code) => new(IpWizardMemberCreateOutcome.Faulted, null, code);

    internal static IpWizardMemberCreateResult Refuse(string code) => new(IpWizardMemberCreateOutcome.Refused, null, code);
}

/// <summary>
/// Task 037b (b2b, decided 2026-12-11): the request's member facts written onto the right's own columns. Pure: the option values come in.
/// </summary>
/// <remarks>
/// <para><b>Columns.</b> <c>entitySize</c> → <c>sprk_entitysize</c>, <c>markForm</c> → <c>sprk_markform</c>, <c>kindOfMark</c> →
/// <c>sprk_kindofmark</c> (choices), <c>register</c> → <c>sprk_register</c> (text, at most 50 characters) (<see cref="IpClassification.FactColumns"/>,
/// the key-field change's column list).</para>
/// <para><b>Choices.</b> A value matches an option when it equals, ignoring case, the option's label (<c>Set-IpRecordSchema.ps1</c>) or its
/// code: the label in lower case with every run of non-letters and non-digits as one hyphen (<c>3D shape</c> → <c>3d-shape</c>), or the option
/// value as digits. No match refuses the member with <see cref="IpRefusalCodes.ClassificationUndecided"/> (the classification reads the fact
/// and cannot decide on a value it does not know).</para>
/// <para><b>Applicability.</b> <c>markForm</c>, <c>kindOfMark</c> and <c>register</c> are trademark facts; <c>entitySize</c> (fee entity size)
/// applies to every IP type but trademarks. A fact that does not apply refuses the member with <see cref="IpRefusalCodes.IpTypeMismatch"/>.</para>
/// </remarks>
internal static class IpWizardMemberFacts
{
    /// <summary>The longest <c>sprk_register</c> value (the column's length).</summary>
    internal const int RegisterMaxLength = 50;

    private static readonly HashSet<string> TrademarkFacts = new(StringComparer.OrdinalIgnoreCase) { "markForm", "kindOfMark", "register" };

    /// <summary>The fact columns that are choices (the rest are text).</summary>
    internal static readonly IReadOnlySet<string> ChoiceColumns = new HashSet<string>(StringComparer.Ordinal) { "sprk_entitysize", "sprk_markform", "sprk_kindofmark" };

    /// <summary>Whether fact <paramref name="name"/> applies to a right of IP type <paramref name="ipType"/>.</summary>
    internal static bool Applies(string name, long ipType) =>
        TrademarkFacts.Contains(name) ? ipType == IpClassDesign.TrademarkIpType : ipType != IpClassDesign.TrademarkIpType;

    /// <summary>The option code of <paramref name="label"/>: lower case, every run of other characters one hyphen.</summary>
    internal static string CodeOf(string label)
    {
        var builder = new System.Text.StringBuilder(label.Length);
        foreach (var c in label.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        return builder.ToString().TrimEnd('-');
    }

    /// <summary>
    /// The column values of <paramref name="facts"/> for a right of <paramref name="ipType"/>, or the refusal code of the first fact that
    /// does not apply or does not match an option. <paramref name="options"/> holds each choice column's options (value, label).
    /// </summary>
    internal static (IReadOnlyDictionary<string, object> Columns, string? RefusalCode) ColumnsOf(
        IReadOnlyDictionary<string, string> facts, long ipType, IReadOnlyDictionary<string, IReadOnlyList<(int Value, string Label)>> options)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(options);
        var columns = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, raw) in facts.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!IpClassification.FactColumns.TryGetValue(name, out var column))
                return (columns, IpRefusalCodes.ClassificationUndecided);
            if (!Applies(name, ipType))
                return (columns, IpRefusalCodes.IpTypeMismatch);
            var value = raw.Trim();
            if (!ChoiceColumns.Contains(column))
            {
                if (value.Length > RegisterMaxLength)
                    return (columns, IpRefusalCodes.ClassificationUndecided);
                columns[column] = value;
                continue;
            }

            var match = options.TryGetValue(column, out var known)
                ? known.Where(o => string.Equals(o.Label, value, StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(CodeOf(o.Label), value, StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(o.Value.ToString(CultureInfo.InvariantCulture), value, StringComparison.Ordinal))
                    .Select(o => (int?)o.Value).Distinct().ToList()
                : [];
            if (match.Count != 1)
                return (columns, IpRefusalCodes.ClassificationUndecided);
            columns[column] = match[0]!.Value;
        }

        return (columns, null);
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2b): the ONE writer of the family wizard's member rights. Each member goes through
/// <see cref="RecordCreationService"/> as the caller (every check asked as the caller, the one write as the application, the caller recorded as the
/// creator; ADR-002, ADR-028), with a body the server builds from its own re-composition (<see cref="BodyOf"/>).
/// </summary>
/// <remarks>
/// <para><b>What the body holds.</b> Family, office, IP type, filing type, parent, the Planned stage, the run id and member key (the run key's
/// alternate key <c>sprk_ipright_wizardrun</c>), the matter, the approver, the two dates, the member's facts on their own columns and, unless
/// the purpose's mapping profile fills it, the server's <c>sprk_name</c>. Never an owner, access, stamp, landing or writer-only column, never a
/// party row (owner 2026-12-11: rights inherit the family's inventors and owners at read time), never a value the server did not re-derive.</para>
/// <para><b>Idempotent per run key, no check-then-create.</b> A concurrent or earlier create of the same member is refused by Dataverse's
/// alternate key; the pipeline rethrows that fault for a right and this writer answers <see cref="IpWizardMemberCreateOutcome.AlreadyExists"/>
/// with nothing written. The commit then re-reads the run's rights as the caller.</para>
/// <para><b>Seams.</b> <see cref="CreateThroughPipelineAsync"/> and <see cref="ReadFactOptionsAsync"/> are virtual for the commit's tests (the
/// gate's <c>CallerWallAsync</c> idiom); <see cref="CreateAsync"/>'s classification is not.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="RecordCreationService"/> (the create pipeline, called
/// unchanged), <c>ChildRecordEndpoints</c> (a caller's own body) and <see cref="MetadataService"/> (option sets, app-only, cached). (2) Extension:
/// the route takes a client body, which the commit must never trust (uac-r2: the request carries inputs only); this builds the body on the
/// server and calls the same pipeline. (3) Cost of doing nothing: the commit's member creates would have no single writer, and the fact
/// mapping and run-key idempotency could not be tested without the whole create pipeline.</para>
/// </remarks>
internal class IpWizardMemberWriter
{
    internal const string RightTable = IpFamilyInvariant.RightTable;
    internal const string FilingBatchColumn = "sprk_filingbatchid";
    internal const string MemberKeyColumn = "sprk_wizardmemberkey";
    internal const string NameColumn = "sprk_name";

    /// <summary>The bind keys and plain columns <see cref="BodyOf"/> may write: a closed list (a test pins it).</summary>
    internal static readonly IReadOnlySet<string> BodyKeys = new HashSet<string>(
    [
        "sprk_FamilyId@odata.bind", "sprk_OfficeId@odata.bind", "sprk_iptype", "sprk_FilingTypeId@odata.bind", "sprk_ParentRightId@odata.bind",
        "sprk_StageId@odata.bind", FilingBatchColumn, MemberKeyColumn, "sprk_MatterId@odata.bind", "sprk_ApprovedByUserId@odata.bind",
        "sprk_approvedtofileon", "sprk_targetfilingdate", NameColumn, .. IpClassification.FactColumns.Values,
    ], StringComparer.Ordinal);

    private readonly RecordCreationService _creation;
    private readonly IDataverseUserClient _user;
    private readonly CallerRecordAccessProbe _probe;
    private readonly MetadataService _metadata;
    private readonly ILogger<IpWizardMemberWriter> _logger;

    public IpWizardMemberWriter(
        RecordCreationService creation, IDataverseUserClient user, CallerRecordAccessProbe probe, MetadataService metadata,
        ILogger<IpWizardMemberWriter> logger)
    {
        _creation = creation;
        _user = user;
        _probe = probe;
        _metadata = metadata;
        _logger = logger;
    }

    /// <summary>The server's <c>sprk_name</c> of a member (deterministic; no title, name or number): filing type, office and run key ordinal.</summary>
    internal static string NameOf(string filingTypeCode, string officeCode, int? ordinal) =>
        $"{filingTypeCode} {officeCode}" + (ordinal is > 1 ? " " + ordinal.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);

    /// <summary>The create body of <paramref name="spec"/> under <paramref name="run"/>'s run id, with its mapped fact columns (pure). Keys are a
    /// subset of <see cref="BodyKeys"/>.</summary>
    internal static JsonElement BodyOf(IpWizardBoundRun run, IpWizardMemberSpec spec, IReadOnlyDictionary<string, object> factColumns)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(factColumns);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sprk_FamilyId@odata.bind"] = $"/sprk_ipfamilies({run.FamilyId:D})",
            ["sprk_OfficeId@odata.bind"] = $"/sprk_countryregion_refs({spec.OfficeId:D})",
            ["sprk_iptype"] = spec.IpType,
            ["sprk_FilingTypeId@odata.bind"] = $"/sprk_ipfilingtype_refs({spec.FilingTypeId:D})",
            ["sprk_StageId@odata.bind"] = $"/sprk_ipstage_refs({spec.PlannedStageId:D})",
            [FilingBatchColumn] = run.RunId.ToString("D"),
            [MemberKeyColumn] = spec.MemberKey,
        };
        if (spec.Name is { } name)
            body[NameColumn] = name;
        if (spec.ParentRightId is { } parent)
            body["sprk_ParentRightId@odata.bind"] = $"/sprk_iprights({parent:D})";
        if (spec.MatterId is { } matter)
            body["sprk_MatterId@odata.bind"] = $"/sprk_matters({matter:D})";
        if (spec.ApprovedByUserId is { } approver)
            body["sprk_ApprovedByUserId@odata.bind"] = $"/systemusers({approver:D})";
        if (spec.ApprovedOn is { } on)
            body["sprk_approvedtofileon"] = on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (spec.TargetFilingDate is { } target)
            body["sprk_targetfilingdate"] = target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var (column, value) in factColumns)
            body[column] = value;
        return JsonSerializer.SerializeToElement(body);
    }

    /// <summary>
    /// Creates the member as <paramref name="caller"/>. Never throws, except the caller's own cancellation: a refused fact or create is
    /// <see cref="IpWizardMemberCreateOutcome.Refused"/>, the run key already taken is <see cref="IpWizardMemberCreateOutcome.AlreadyExists"/>,
    /// anything else <see cref="IpWizardMemberCreateOutcome.Faulted"/>.
    /// </summary>
    /// <remarks>uac-r2 b2b pass 2 (F4): the run id (<c>sprk_filingbatchid</c> and the run-key route), the family the member joins and the
    /// basis right that is the field-mapping source come ONLY from <paramref name="run"/>,
    /// which only <c>IpWizardRunBinding.BindRunAsync</c> mints; this method is referenced only by <c>IpFamilyWizardService.CommitAsync</c>
    /// (both pinned by <c>IpWizardRunBindingGuardTests</c>).</remarks>
    internal async Task<IpWizardMemberCreateResult> CreateAsync(
        IpWizardBoundRun run, IpWizardMemberSpec spec, IpWizardCommitCaller caller, string traceId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(caller);
        var runRef = IpWizardRunTokenProtector.RunReference(run.RunId);
        try
        {
            var options = spec.Facts.Count == 0
                ? new Dictionary<string, IReadOnlyList<(int Value, string Label)>>(StringComparer.Ordinal)
                : await ReadFactOptionsAsync(ct).ConfigureAwait(false);
            var (factColumns, factRefusal) = IpWizardMemberFacts.ColumnsOf(spec.Facts, spec.IpType, options);
            if (factRefusal is not null)
            {
                _logger.LogWarning("[IP-WIZARD] member not created: a fact | Run: {RunRef} | Code: {Code} | traceId: {TraceId}", runRef, factRefusal, traceId);
                return IpWizardMemberCreateResult.Refuse(factRefusal);
            }

            var outcome = await CreateThroughPipelineAsync(
                    new RecordCreationRequest(RightTable, new RecordCreationPayload.WebApi(BodyOf(run, spec, factColumns)))
                    {
                        CorrelationId = traceId,
                        // The basis right is the source. Only this create may map from a right; its routes admit internal users only.
                        Mapping = RecordCreationMapping.ForCaller(
                            _probe, caller.BearerToken, RightTable, run.BasisRightId, purpose: spec.Purpose, includeIpRight: true),
                        IpWizardRunKey = new IpWizardRunKeyRoute(run.RunId, spec.MemberKey),
                    },
                    caller, ct)
                .ConfigureAwait(false);

            if (outcome.Succeeded)
                return new IpWizardMemberCreateResult(IpWizardMemberCreateOutcome.Created, outcome.CreatedId, null);
            if (outcome.Refusal is { } refusal)
            {
                // uac-r2 b2b pass 1 (K3) and pass 2 (K1): only the transient answers are Faulted (the run stays Failed and a retry re-drives
                // it): an unavailable service, an upstream fault, an unresolved principal, an undecided create, and an unavailable number
                // allocator (whatever its kind). Every other conflict is settled data, not transient: an identity duplicate or a number
                // collision is Refused with its own code, so a retry does not re-drive a member that can never be created.
                var faulted = refusal.Kind is RecordCreationRefusalKind.Unavailable or RecordCreationRefusalKind.Upstream
                    or RecordCreationRefusalKind.PrincipalUnresolved or RecordCreationRefusalKind.Undecided
                    || string.Equals(refusal.Code, RecordCreationRefusal.NumberUnavailableCode, StringComparison.Ordinal);
                _logger.LogWarning("[IP-WIZARD] member not created | Run: {RunRef} | Kind: {Kind} | Code: {Code} | traceId: {TraceId}",
                    runRef, refusal.Kind, refusal.Code, traceId);
                return new IpWizardMemberCreateResult(faulted ? IpWizardMemberCreateOutcome.Faulted : IpWizardMemberCreateOutcome.Refused, null, refusal.Code);
            }

            return IpWizardMemberCreateResult.Fault("no_outcome");
        }
        catch (Exception ex) when (IsRunKeyTaken(ex))
        {
            // The run key's alternate key: Dataverse rejected the create whole, so nothing landed. Another request of this run made it.
            _logger.LogInformation("[IP-WIZARD] member already created by this run | Run: {RunRef} | traceId: {TraceId}", runRef, traceId);
            return new IpWizardMemberCreateResult(IpWizardMemberCreateOutcome.AlreadyExists, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[IP-WIZARD] member create faulted | Run: {RunRef} | traceId: {TraceId}", runRef, traceId);
            return IpWizardMemberCreateResult.Fault("fault:" + ex.GetType().Name);
        }
    }

    /// <summary>The fault of an alternate key already held (the pipeline rethrows it for a right other than its identity key).</summary>
    internal static bool IsRunKeyTaken(Exception ex) =>
        ex is HttpRequestException { StatusCode: HttpStatusCode.PreconditionFailed } || DataverseServiceClientImpl.IsAlternateKeyDuplicate(ex);

    /// <summary>The create pipeline, as the caller (the seam the commit's tests replace).</summary>
    internal virtual Task<RecordCreationOutcome> CreateThroughPipelineAsync(RecordCreationRequest request, IpWizardCommitCaller caller, CancellationToken ct) =>
        _creation.CreateAsync(request, RecordCreationPrincipal.ForCaller(_user, caller.ObjectId), ct);

    /// <summary>
    /// The options of the right's fact choice columns, read as the application through <see cref="MetadataService"/> (Redis-cached, 6 h). A
    /// failure propagates: the member is Faulted and the run re-drivable, never written without its facts.
    /// </summary>
    internal virtual async Task<IReadOnlyDictionary<string, IReadOnlyList<(int Value, string Label)>>> ReadFactOptionsAsync(CancellationToken ct)
    {
        var metadata = await _metadata.GetMetadataAsync(RightTable, ct).ConfigureAwait(false);
        return metadata.Attributes
            .Where(a => IpWizardMemberFacts.ChoiceColumns.Contains(a.LogicalName) && a.OptionSet is not null)
            .ToDictionary(
                a => a.LogicalName,
                a => (IReadOnlyList<(int Value, string Label)>)a.OptionSet!.Options.Select(o => (o.Value, o.Label)).ToList(),
                StringComparer.Ordinal);
    }
}
