using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Office;
using Xunit;
using GraphDriveItem = Microsoft.Graph.Drives.Item.Items.Item.DriveItemItemRequestBuilder;
using GraphDriveItemPermanentDelete = Microsoft.Graph.Drives.Item.Items.Item.PermanentDelete.PermanentDeleteRequestBuilder;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 162 (#4105; uac-r2 2026-12-11): a permanent SPE delete skips the container's recycle bin, so it
/// can never be undone. Only the Office save's removal of ITS OWN unreferenced upload may reach it:
/// <c>OfficeService.DeleteOwnCopyUploadAsync</c> → <c>OfficeStorageUploader.PermanentDeleteFromSpeAsync</c> →
/// <c>SpeFileStore.PermanentDeleteAsync</c> → <c>DriveItemOperations.PermanentDeleteFileAsync</c>. Each hop is pinned to its one
/// caller, by type AND source method name (async state machines count as their method). A new caller fails here until it is
/// reviewed (UAC) and this pin is widened. Shape copied from <c>AuthenticationSchemeCensusTests</c>' only-caller guard.
/// </summary>
public class SpePermanentDeleteCallerPinTests
{
    /// <summary>Each permanent-delete hop and the ONE (type, source method) allowed to call it.</summary>
    private static readonly (Type Owner, string Member, Type AllowedCaller, string AllowedMethod)[] PermanentDeleteHops =
    {
        (typeof(DriveItemOperations), nameof(DriveItemOperations.PermanentDeleteFileAsync),
            typeof(SpeFileStore), nameof(SpeFileStore.PermanentDeleteAsync)),
        (typeof(SpeFileStore), nameof(SpeFileStore.PermanentDeleteAsync),
            typeof(OfficeStorageUploader), nameof(OfficeStorageUploader.PermanentDeleteFromSpeAsync)),
        (typeof(OfficeStorageUploader), nameof(OfficeStorageUploader.PermanentDeleteFromSpeAsync),
            typeof(OfficeService), "DeleteOwnCopyUploadAsync"),
    };

    [Fact(DisplayName = "Task 162: only the Office save's own-upload removal reaches the permanent SPE delete")]
    public void OnlyTheOwnUploadRemovalReachesThePermanentDelete()
    {
        var assembly = typeof(SpeFileStore).Assembly;
        var references = IlCallScan.MethodReferences(assembly.GetTypes()).ToList();

        foreach (var (owner, member, allowedCaller, allowedMethod) in PermanentDeleteHops)
        {
            var callers = CallersOf(references, owner, member);

            // Not vacuous: the scan sees the allowed caller (a scan that saw nothing would pass).
            Assert.True(callers.Contains((allowedCaller, allowedMethod)),
                $"{owner.Name}.{member}: the IL scan did not see {allowedCaller.Name}.{allowedMethod} call it — the guard would be vacuous.");

            var others = callers.Where(c => c != (allowedCaller, allowedMethod)).Select(c => $"{c.Type.FullName}.{c.Method}").ToList();
            Assert.True(others.Count == 0,
                $"{owner.Name}.{member} is reached from [{string.Join(", ", others)}]. Task 162 (#4105): a permanent SPE delete cannot "
                + "be undone, so only the Office save's removal of its own unreferenced upload may call it (ids from its own upload, "
                + "references re-checked immediately before). Route the new caller through that path, or review it (UAC) and widen this pin.");
        }
    }

    [Fact(DisplayName = "Task 162: the permanent-delete pin fires on a caller it does not allow")]
    public void ThePermanentDeletePin_SeesACallerItDoesNotAllow()
    {
        // Must fire: the seeded reference below is visible to the same scan and is not an allowed caller.
        var references = IlCallScan.MethodReferences(new[] { typeof(PermanentDeleteSeed) }).ToList();
        var callers = CallersOf(references, typeof(SpeFileStore), nameof(SpeFileStore.PermanentDeleteAsync));

        Assert.Equal(new[] { (typeof(SpePermanentDeleteCallerPinTests), "PermanentDeleteSeed.Seed") }, callers);
        Assert.DoesNotContain(PermanentDeleteHops, h => callers.Contains((h.AllowedCaller, h.AllowedMethod)));
    }

    [Fact(DisplayName = "Task 162: the permanent-delete pin does not fire on the recycle-bin delete")]
    public void ThePermanentDeletePin_IgnoresTheRecycleBinDelete()
    {
        // Must not fire: a call to the ordinary (recycle-bin) delete is not a permanent-delete caller.
        var references = IlCallScan.MethodReferences(new[] { typeof(RecycleBinDeleteSeed) }).ToList();

        foreach (var (owner, member, _, _) in PermanentDeleteHops)
        {
            Assert.Empty(CallersOf(references, owner, member));
        }

        Assert.NotEmpty(CallersOf(references, typeof(SpeFileStore), nameof(SpeFileStore.DeleteFileAsync)));
    }

    // ── Fix round 1 (item 9): the Graph hop under DriveItemOperations ─────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 162: only DriveItemOperations.PermanentDeleteFileAsync sends Graph's driveItem permanentDelete")]
    public void OnlyThePermanentDeleteFileHopSendsGraphsPermanentDelete()
    {
        // The pinned chain ends at DriveItemOperations.PermanentDeleteFileAsync; this pins the Graph request under it, so no other
        // BFF code can send POST /drives/{d}/items/{i}/permanentDelete through the SDK and bypass the chain. Every driveItem
        // permanentDelete builder of the SDK (any Drives path) counts, not only the one the hop uses.
        Assert.True(IsDriveItemPermanentDeletePost(typeof(GraphDriveItemPermanentDelete).GetMethod(nameof(GraphDriveItemPermanentDelete.PostAsync))!),
            "the predicate no longer recognises the SDK's driveItem permanentDelete builder — the guard would be vacuous.");

        var references = IlCallScan.MethodReferences(typeof(SpeFileStore).Assembly.GetTypes()).ToList();
        var callers = CallersOf(references, IsDriveItemPermanentDeletePost);

        Assert.True(callers.Contains((typeof(DriveItemOperations), nameof(DriveItemOperations.PermanentDeleteFileAsync))),
            "the IL scan did not see DriveItemOperations.PermanentDeleteFileAsync send the permanentDelete — the guard would be vacuous.");

        var others = callers
            .Where(c => c != (typeof(DriveItemOperations), nameof(DriveItemOperations.PermanentDeleteFileAsync)))
            .Select(c => $"{c.Type.FullName}.{c.Method}")
            .ToList();
        Assert.True(others.Count == 0,
            $"Graph's driveItem permanentDelete is sent from [{string.Join(", ", others)}]. Task 162 (#4105): a permanent SPE delete "
            + "cannot be undone, so only DriveItemOperations.PermanentDeleteFileAsync (behind the ownership guard, reached only from the "
            + "Office save's own-upload removal) may send it. Route the new caller through that path, or review it (UAC) and widen this pin.");
    }

    [Fact(DisplayName = "Task 162: the Graph permanentDelete pin fires on a sender it does not allow")]
    public void TheGraphPermanentDeletePin_SeesASenderItDoesNotAllow()
    {
        // Must fire: the seeded send below is visible to the same scan and is not the allowed hop.
        var references = IlCallScan.MethodReferences(new[] { typeof(GraphPermanentDeleteSeed) }).ToList();

        Assert.Equal(
            new[] { (typeof(SpePermanentDeleteCallerPinTests), "GraphPermanentDeleteSeed.Seed") },
            CallersOf(references, IsDriveItemPermanentDeletePost));
    }

    [Fact(DisplayName = "Task 162: the Graph permanentDelete pin does not fire on the driveItem DELETE (recycle bin)")]
    public void TheGraphPermanentDeletePin_IgnoresTheDriveItemDelete()
    {
        // Must not fire: Graph's ordinary driveItem DELETE (to the recycle bin) is not a permanentDelete send.
        var references = IlCallScan.MethodReferences(new[] { typeof(GraphRecycleBinDeleteSeed) }).ToList();

        Assert.Empty(CallersOf(references, IsDriveItemPermanentDeletePost));
        Assert.NotEmpty(CallersOf(references, t => t.DeclaringType == typeof(GraphDriveItem) && t.Name == nameof(GraphDriveItem.DeleteAsync)));
    }

    /// <summary>The Graph SDK's driveItem <c>permanentDelete</c> send: <c>PostAsync</c> on a <c>PermanentDeleteRequestBuilder</c> under <c>Microsoft.Graph.Drives</c>.</summary>
    private static bool IsDriveItemPermanentDeletePost(System.Reflection.MethodBase target) =>
        target.Name == "PostAsync"
        && target.DeclaringType is { Name: "PermanentDeleteRequestBuilder", Namespace: { } ns }
        && ns.StartsWith("Microsoft.Graph.Drives.", StringComparison.Ordinal);

    private static List<(Type Type, string Method)> CallersOf(
        IEnumerable<(Type Caller, System.Reflection.MethodBase CallerMethod, System.Reflection.MethodBase Target)> references,
        Type owner,
        string member) =>
        CallersOf(references, t => t.DeclaringType == owner && t.Name == member);

    private static List<(Type Type, string Method)> CallersOf(
        IEnumerable<(Type Caller, System.Reflection.MethodBase CallerMethod, System.Reflection.MethodBase Target)> references,
        Func<System.Reflection.MethodBase, bool> isTarget) =>
        references
            .Where(r => isTarget(r.Target))
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .Distinct()
            .ToList();

    /// <summary>A seeded disallowed Graph permanentDelete send for <see cref="TheGraphPermanentDeletePin_SeesASenderItDoesNotAllow"/>. Never run.</summary>
    private static class GraphPermanentDeleteSeed
    {
        internal static Task Seed(Microsoft.Graph.GraphServiceClient graph) => graph.Drives["drive"].Items["item"].PermanentDelete.PostAsync();
    }

    /// <summary>A seeded driveItem DELETE for <see cref="TheGraphPermanentDeletePin_IgnoresTheDriveItemDelete"/>. Never run.</summary>
    private static class GraphRecycleBinDeleteSeed
    {
        internal static Task Seed(Microsoft.Graph.GraphServiceClient graph) => graph.Drives["drive"].Items["item"].DeleteAsync();
    }

    /// <summary>A seeded disallowed caller for <see cref="ThePermanentDeletePin_SeesACallerItDoesNotAllow"/>. Never run.</summary>
    private static class PermanentDeleteSeed
    {
        internal static Task<bool> Seed(SpeFileStore store) => store.PermanentDeleteAsync("drive", "item", "\"{item},1\"");
    }

    /// <summary>A seeded recycle-bin delete for <see cref="ThePermanentDeletePin_IgnoresTheRecycleBinDelete"/>. Never run.</summary>
    private static class RecycleBinDeleteSeed
    {
        internal static Task<bool> Seed(SpeFileStore store) => store.DeleteFileAsync("drive", "item");
    }
}
