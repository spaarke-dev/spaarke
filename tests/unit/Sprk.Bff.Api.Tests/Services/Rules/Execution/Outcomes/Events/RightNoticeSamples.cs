using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: kinds of notice for tests (production's own are <see cref="RightNoticeKinds.Declared"/>), a release that has the notice's Task type, and
/// <see cref="RightNotice"/> over the in-memory docket of <see cref="MissWorld"/>.
/// </summary>
internal static class RightNoticeSamples
{
    /// <summary>A person closes it as Completed or Not applicable.</summary>
    internal static readonly RightNoticeKind Open = new("SYS.NOTICE.SAMPLE-A", "sample-a", "Look at this right", "Open the right and check it.",
        new RightNoticeCloseRule(new HashSet<ContentCompletionOutcome> { ContentCompletionOutcome.Completed, ContentCompletionOutcome.NotApplicable },
            "rules.closure.sample_outcome", "This task is closed as completed or not applicable."));

    /// <summary>No person closes it here: it ends by itself.</summary>
    internal static readonly RightNoticeKind Never = new("SYS.NOTICE.SAMPLE-B", "sample-b", "Something is to be corrected", "It closes when it is corrected.",
        new RightNoticeCloseRule(new HashSet<ContentCompletionOutcome>(), "rules.closure.sample_never", "This task closes by itself when it is corrected."));

    /// <summary>A kind of no list.</summary>
    internal static readonly RightNoticeKind Unlisted = Open with { RuleKey = "SYS.NOTICE.SAMPLE-C", Kind = "sample-c" };

    internal static readonly RightNoticeKinds Kinds = new(Open, Never);

    internal const string Subject = "s1";

    internal static string Member(RightNoticeKind kind, string subject = Subject, int attempt = 1) => RightNotice.MemberKeyOf(kind, subject, attempt)!;

    /// <summary>Makes <paramref name="row"/> a notice of <paramref name="kind"/> under the Action it names, as the engine's create leaves it.</summary>
    internal static Entity AsNotice(this Entity row, RightNoticeKind kind, string subject = Subject, int attempt = 1)
    {
        var action = row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id;
        row[EngineEventColumns.RuleKey] = kind.RuleKey;
        row[EngineEventColumns.RuleVersion] = RightNotice.RuleVersion;
        row[EngineEventColumns.MemberKey] = Member(kind, subject, attempt);
        row[EngineEventColumns.IntentKey] = Spaarke.Rules.Plans.IntentId.Compute(
            action.ToString("D"), kind.RuleKey, 1, Spaarke.Rules.Plans.IntentKind.CreateTask, Member(kind, subject, attempt));
        row[CreateTaskHandler.TypeCodeColumn] = RightNoticeKinds.TypeCode;
        row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        row.Attributes.Remove(EngineEventColumns.BlockId);
        row.Attributes.Remove(EngineEventColumns.ClosureGroup);
        return row.Sealed();
    }

    internal static Entity AddNotice(
        this MissWorld world, DateOnly due, RightNoticeKind? kind = null, string subject = Subject, int attempt = 1, int status = EventStatusCode.Open,
        Guid? right = null, Guid? source = null, string? zone = MissWorld.NewYork) =>
        world.AddTask(due, zone, status: status, right: right, source: source).AsNotice(kind ?? Open, subject, attempt);

    /// <summary>The release in force: the committed one with the repository's own generic catalog, which has the notice's Task type.</summary>
    internal static readonly Lazy<ReleaseContentRead> InForce = new(() => Found(new ReleaseBundleContent
    {
        ReleaseId = MissWorld.Release.Value.ReleaseId,
        VersionLabel = MissWorld.Release.Value.VersionLabel,
        Rules = MissWorld.Release.Value.Rules,
        Calendars = MissWorld.Release.Value.Calendars,
        Parameters = MissWorld.Release.Value.Parameters,
        SignalMaps = MissWorld.Release.Value.SignalMaps,
        Catalog = GenericCatalog(),
    }));

    internal static ReleaseContentRead Found(ReleaseBundleContent content) => new(ReleaseContentState.Found, content,
        new ReleaseRow(Guid.NewGuid(), content.ReleaseId, content.VersionLabel, EventOutcomeTestData.ContentHash, null, 0, 1, null, null, null));

    internal static CatalogSet GenericCatalog()
    {
        var file = Path.Combine(RepositoryRoot(), "content", "docketing", "catalog", "GENERIC.json");
        var loaded = CatalogSet.Load([new CatalogSource("catalog/GENERIC.json", File.ReadAllText(file))]);
        return loaded.Value ?? throw new InvalidOperationException("The generic catalog did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "content", "docketing", "catalog", "GENERIC.json")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>The real class over <paramref name="world"/>.</summary>
    internal static RightNotice Notice(
        this MissWorld world, Func<CancellationToken, Task<ReleaseContentRead>>? release = null, IEngineEventCreator? creator = null, ILogger<RightNotice>? logger = null,
        RightNoticeKinds? kinds = null, TimeSpan? afterWriteLimit = null)
    {
        var access = world.Access();
        var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new RightNotice(
            world.Dataverse.Object, creator ?? world.Creator, world.Writer(), new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
            AssignedAccessTestDoubles.Representation(world.Links, world.ContactStore.Object), scopes, logger ?? NullLogger<RightNotice>.Instance)
        {
            Kinds = kinds ?? Kinds,
            ReleaseSource = release ?? (_ => Task.FromResult(InForce.Value)),
            AfterWriteLimit = afterWriteLimit ?? TimeSpan.FromSeconds(60),
        };
    }

    /// <summary>The real class with production's kinds over another rig's rows, for a test that looks for notices and ends them and makes none.</summary>
    internal static RightNotice EndsOnly(IGenericEntityService dataverse, EngineEventWriter writer) => new(
        dataverse, Mock.Of<IEngineEventCreator>(MockBehavior.Strict), writer, new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
        AssignedAccessTestDoubles.Representation(new AssignedAccessTestDoubles.FakeAssignedAccessStore(), Mock.Of<Sprk.Bff.Api.Infrastructure.ExternalAccess.IContactIdentityStore>()),
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<RightNotice>.Instance);
}
