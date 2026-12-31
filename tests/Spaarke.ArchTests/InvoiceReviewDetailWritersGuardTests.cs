using System.Reflection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 082c-2 (ontology D-205; uac-r2 2026-11-04, binding): <c>sprk_invoice.sprk_reviewdetail</c> is DERIVED
/// (<see cref="InvoiceReviewDetail.ReviewDetailOf"/>) and written only by the named writers, each recomputing it in the same write as the change it
/// follows. A new method that names the column fails here until it is reviewed and listed.
/// </summary>
/// <remarks>
/// <para><b>How.</b> Over the compiled IL (<see cref="IlCallScan.StringLoads"/>): the column name is a <c>const</c>
/// (<see cref="InvoiceReviewDetail.Column"/>), so every use compiles to an <c>ldstr</c> in the method that uses it (lambdas and state machines
/// count for the method they were written in). The set of (type, source method) pairs that load it is exactly <see cref="Writers"/> plus
/// <see cref="NonWriters"/>.</para>
/// <para><b>Writers</b> (ontology D-205 numbering): (1) the submission persister's held create; (3) the 095d-1 Set firm apply; (6) every exit from
/// In Review and (7) the correction's Superseded close, both in <see cref="InvoiceLifecycleService"/>, the one home of the invoice status.
/// The supersede undo (fix round 1, F2) is the other half of (7): <c>SubmissionCommitGate.ReopenSupersededAsync</c> derives the detail from the
/// reopened invoice's remaining holds with <see cref="InvoiceReviewDetail.ReviewDetailOf"/> and hands it to
/// <see cref="IInvoiceLifecycleService.BuildSupersedeUndoRequest"/>, which writes it in <c>BuildConditionalTransition</c> (listed below). The gate
/// names no column literal, so <see cref="TheCommitGateUndoDerivesTheDetail"/> pins that it derives one.</para>
/// <para><b>Pending writers</b> (each must recompute from the invoice's REMAINING reasons in its own transaction, and be added here): (2) the
/// re-check that clears a gap or unresolved (no 082c-2 path clears one: 082d / 101's correction re-evaluation and the ebilling-r2 explicit
/// re-check). (4), the 095d-2 re-run, is built (<c>InvoiceSubmissionRerun.InvoiceAfter</c>, listed in <see cref="Writers"/>;
/// <see cref="TheRerunDerivesThroughOpenHolds"/> pins its derivation). (5), the 114 Override release, is built (<c>SubmissionOverrideService.BuildReleaseTransaction</c>, listed
/// in <see cref="Writers"/>; <see cref="TheOverrideReleaseDerivesThroughOpenHolds"/> pins its derivation). The 089e chain close is NOT a pending writer (8): C19 found it writes
/// <c>sprk_signal</c> only and never an invoice status, so it never needs the detail.</para>
/// <para><b>Enforced by this test</b> (CLAUDE.md section 16 ladder): a type cannot say "only these methods write this column", so the rule is an
/// ArchTest with must-fire and must-not-fire controls. <b>Not covered:</b> a writer that builds the column name at run time; the generic paths
/// (app-only generic writes, field mappings and the Update Record node), which refuse the column through <c>ParentLineage</c>' <c>AccessColumns</c>
/// (app-only generic writes) AND <c>RecordTableRules</c>' <c>MappingProtectedColumns</c> (field mappings, the Update Record node).</para>
/// </remarks>
public sealed class InvoiceReviewDetailWritersGuardTests
{
    private const string Column = InvoiceReviewDetail.Column;

    /// <summary>The reviewed writers: (outermost type, source method).</summary>
    internal static readonly (Type Type, string Method)[] Writers =
    [
        // (1) the held create: ReviewDetailOf(HoldReasonsOf(outcome)), In Review only, in the create of the one persist transaction.
        (typeof(InvoiceSubmissionPersister), "PersistCoreAsync"),
        // (3) Set firm (095d-1): firm_missing lifts; recomputed from the Procedure reasons the findings still name, in the renumber transaction.
        (typeof(InvoiceAssignFirmService), "ApplyPlan.Build"),
        // (6) every TransitionAsync move (out of In Review, or onwards from Approved): blank, in the status write.
        (typeof(InvoiceLifecycleService), "TransitionAsync"),
        // (7) the correction's Superseded close: blank, in the status request the correction's transaction carries (never on the undo).
        (typeof(InvoiceLifecycleService), "BuildConditionalTransition"),
        // (5) the 114 Override release (task 114): the detail re-derived from the holds that remain (InvoiceOpenHolds.ReasonsAfterAsync), in the
        // release transaction with the submission's state. The derivation is pinned by TheOverrideReleaseDerivesThroughOpenHolds.
        (typeof(SubmissionOverrideService), "BuildReleaseTransaction"),
        // (4) the 095d-2 re-run (task 095d-2a-2): the detail re-derived from the holds that remain after its commit (InvoiceOpenHolds.ReasonsOf over
        // every linked submission with this one's new state, the invoice's own hold cleared by the same write), in the re-run's one transaction.
        (typeof(InvoiceSubmissionRerun), "InvoiceAfter"),
    ];

    /// <summary>Types and methods that name the column without writing a row value: the definition, the probe and the two registrations.</summary>
    internal static readonly (Type Type, string Method)[] NonWriters =
    [
        (typeof(InvoiceReviewDetail), "NamesTheColumn"), // the column-missing fault match
        (typeof(ReviewDetailColumnProbe), "IsPresentAsync"), // the one-row read that probes the column
        (typeof(ReviewDetailColumnProbe), "MarkMissing"), // the log-once warning
        (typeof(Sprk.Bff.Api.Infrastructure.DI.ExternalAccessModule), "AddExternalAccess"), // ReadableColumns of sprk_invoice (uac-r2)
        (typeof(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules), ".cctor"), // MappingProtectedColumns of sprk_invoice (uac-r2)
        (typeof(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission), ".cctor"), // AccessColumns of sprk_invoice: refused to app-only generic writes (uac-r2 F4)
        (typeof(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission), "RefuseAppOnlyWrite"), // the refusal's reason text for the column
        // 082c-2 fix round 3 (uac-r2 U1): the external invoice reads null the column outside In Review (a projection of a READ response, never a row write).
        (typeof(Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalInvoiceReviewDetail), "IsDetail"), // the column-name match Project uses to null the value and label in the response copy
        (typeof(Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalInvoiceReviewDetail), "NeedsStatusRead"), // whether a $select names the column (to add the status)
        // 082c-2 fix round 4 (R4-1): the fetch guard refuses a condition or an order on the column (the set UnfilterableColumns hands it; a refusal of a READ request).
        (typeof(Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalInvoiceReviewDetail), ".cctor"), // the one-name set of columns a partner may read but not filter or sort on
    ];

    private static readonly Assembly[] Scanned = [typeof(InvoiceSubmissionPersister).Assembly, typeof(IGenericEntityService).Assembly, OnboardingJobHostAssembly.Value, RulesDataLibrary.Assembly];

    [Fact(DisplayName = "414c control: the scan reads the library Spaarke.Rules.Data too")]
    public void TheLibrary_IsScanned() => Assert.Contains(typeof(IpRenewalHistorySource), Scanned.SelectMany(a => a.GetTypes()));

    [Fact(DisplayName = "082c-2: only the reviewed writers (and the definition and registrations) name sprk_invoice.sprk_reviewdetail")]
    public void OnlyTheReviewedMethodsNameTheColumn()
    {
        var naming = MethodsNamingTheColumn(Scanned.SelectMany(a => a.GetTypes()));
        var reviewed = Writers.Concat(NonWriters).Select(Key).ToHashSet(StringComparer.Ordinal);

        var unreviewed = naming.Except(reviewed).ToList();
        var stale = reviewed.Except(naming).ToList();
        Assert.True(unreviewed.Count == 0,
            $"These methods name {Column} but are not reviewed: {string.Join(", ", unreviewed)}. The review detail is derived (ontology D-205): a writer "
            + "recomputes it with InvoiceReviewDetail.ReviewDetailOf from the invoice's remaining hold reasons in its own write, and blanks it on every "
            + "exit from In Review (uac-r2 (b)). Review it, then add it to Writers.");
        Assert.True(stale.Count == 0, $"These reviewed methods no longer name {Column}; remove them: {string.Join(", ", stale)}");
    }

    [Fact(DisplayName = "082c-2 fix round 1 (F2): the supersede undo derives the review detail (ReviewDetailOf) in SubmissionCommitGate.ReopenSupersededAsync")]
    public void TheCommitGateUndoDerivesTheDetail()
    {
        var derivers = MethodsCallingReviewDetailOf(IlCallScan.WithNested(typeof(SubmissionCommitGate)));

        Assert.True(derivers.Contains($"{typeof(SubmissionCommitGate).FullName}::ReopenSupersededAsync"),
            "The supersede undo reopens the old invoice In Review, so it must carry the detail the invoice's remaining holds derive (D-205 writer 7). "
            + $"SubmissionCommitGate no longer calls InvoiceReviewDetail.ReviewDetailOf in ReopenSupersededAsync; it calls it in: {string.Join(", ", derivers)}");

        // Controls: a method that calls ReviewDetailOf is seen; one that does not, is not.
        Assert.Contains(Key((typeof(ReviewDetailDeriverControlFixture), nameof(ReviewDetailDeriverControlFixture.Derive))),
            MethodsCallingReviewDetailOf(IlCallScan.WithNested(typeof(ReviewDetailDeriverControlFixture))));
        Assert.Empty(MethodsCallingReviewDetailOf(IlCallScan.WithNested(typeof(ReviewDetailUnrelatedControlFixture))));
    }

    [Fact(DisplayName = "114 (D-205 writer 5): the Override release derives the review detail through InvoiceOpenHolds.ReasonsAfterAsync and ReviewDetailOf in SubmissionOverrideService.DecideLockedAsync")]
    public void TheOverrideReleaseDerivesThroughOpenHolds()
    {
        var types = IlCallScan.WithNested(typeof(SubmissionOverrideService));
        var service = typeof(SubmissionOverrideService).FullName;
        var key = $"{service}::DecideLockedAsync";
        // 095f-2c re-check F2: the release retry (ReReadInvoiceForReleaseAsync) derives the detail again, so both the first attempt and the retry go
        // through the ONE derivation ReasonsAfterReleaseAsync, which alone calls InvoiceOpenHolds.ReasonsAfterAsync: a second copy cannot drift.
        const string Derivation = "ReasonsAfterReleaseAsync";
        var retry = $"{service}::ReReadInvoiceForReleaseAsync";

        Assert.True(MethodsCallingReviewDetailOf(types).Contains(key),
            "The Override release writes the review detail, so it must derive it with InvoiceReviewDetail.ReviewDetailOf in DecideLockedAsync (D-205 writer 5).");
        Assert.True(MethodsCallingReviewDetailOf(types).Contains(retry),
            "The release retry re-derives the review detail, so ReReadInvoiceForReleaseAsync must call InvoiceReviewDetail.ReviewDetailOf (D-205 writer 5).");
        Assert.True(MethodsCallingOpenHolds(types).SetEquals([$"{service}::{Derivation}"]),
            "The Override release must derive the detail from the holds that remain through InvoiceOpenHolds.ReasonsAfterAsync (the one derivation approval "
            + "agrees with), never from one hold alone: a label that is blank while approval refuses is the defect that derivation exists to prevent. "
            + $"Only {Derivation} may call it (the first attempt and the retry both go through it); callers now: {string.Join(", ", MethodsCallingOpenHolds(types))}");
        var derivationCallers = IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == Derivation && r.Target.DeclaringType == typeof(SubmissionOverrideService))
            .Select(r => Key((IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod))))
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(derivationCallers.Contains(key) && derivationCallers.Contains(retry),
            $"Both DecideLockedAsync and ReReadInvoiceForReleaseAsync must derive through {Derivation}; callers now: {string.Join(", ", derivationCallers)}");

        // Controls: a method that calls ReasonsAfterAsync is seen; one that does not, is not.
        Assert.Contains(Key((typeof(OpenHoldsDeriverControlFixture), nameof(OpenHoldsDeriverControlFixture.Derive))),
            MethodsCallingOpenHolds(IlCallScan.WithNested(typeof(OpenHoldsDeriverControlFixture))));
        Assert.Empty(MethodsCallingOpenHolds(IlCallScan.WithNested(typeof(ReviewDetailUnrelatedControlFixture))));
    }

    [Fact(DisplayName = "095d-2a-2 (D-205 writer 4): the re-run derives the review detail through InvoiceOpenHolds.ReasonsOf and ReviewDetailOf in InvoiceSubmissionRerun.InvoiceAfter")]
    public void TheRerunDerivesThroughOpenHolds()
    {
        var types = IlCallScan.WithNested(typeof(InvoiceSubmissionRerun));
        var key = $"{typeof(InvoiceSubmissionRerun).FullName}::InvoiceAfter";

        Assert.True(MethodsCallingReviewDetailOf(types).Contains(key),
            "The re-run writes the review detail, so it must derive it with InvoiceReviewDetail.ReviewDetailOf in InvoiceAfter (D-205 writer 4).");
        Assert.True(MethodsCallingOpenHolds(types, nameof(InvoiceOpenHolds.ReasonsOf)).Contains(key),
            "The re-run must derive the detail from every hold that remains after its commit through InvoiceOpenHolds.ReasonsOf (the derivation "
            + "approval agrees with), never from this submission's outcome alone.");

        // Controls: a method that calls ReasonsOf is seen; one that does not, is not.
        Assert.Contains(Key((typeof(OpenHoldsOfControlFixture), nameof(OpenHoldsOfControlFixture.Derive))),
            MethodsCallingOpenHolds(IlCallScan.WithNested(typeof(OpenHoldsOfControlFixture)), nameof(InvoiceOpenHolds.ReasonsOf)));
        Assert.Empty(MethodsCallingOpenHolds(IlCallScan.WithNested(typeof(ReviewDetailUnrelatedControlFixture)), nameof(InvoiceOpenHolds.ReasonsOf)));
    }

    [Fact(DisplayName = "082c-2 controls: the scan fires on a method that names the column, and not on one that names another column")]
    public void Controls()
    {
        Assert.Contains(Key((typeof(ReviewDetailWriterControlFixture), nameof(ReviewDetailWriterControlFixture.Write))),
            MethodsNamingTheColumn(IlCallScan.WithNested(typeof(ReviewDetailWriterControlFixture))));
        Assert.Empty(MethodsNamingTheColumn(IlCallScan.WithNested(typeof(ReviewDetailUnrelatedControlFixture))));
    }

    private static string Key((Type Type, string Method) entry) => $"{entry.Type.FullName}::{entry.Method}";

    private static HashSet<string> MethodsCallingReviewDetailOf(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == nameof(InvoiceReviewDetail.ReviewDetailOf) && r.Target.DeclaringType == typeof(InvoiceReviewDetail))
            .Select(r => Key((IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod))))
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> MethodsCallingOpenHolds(IEnumerable<Type> types) =>
        MethodsCallingOpenHolds(types, nameof(InvoiceOpenHolds.ReasonsAfterAsync));

    private static HashSet<string> MethodsCallingOpenHolds(IEnumerable<Type> types, string method) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == method && r.Target.DeclaringType == typeof(InvoiceOpenHolds))
            .Select(r => Key((IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod))))
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> MethodsNamingTheColumn(IEnumerable<Type> types) =>
        IlCallScan.StringLoads(types)
            .Where(s => s.Value.Contains(Column, StringComparison.OrdinalIgnoreCase))
            .Select(s => Key((IlCallScan.Outermost(s.Caller), IlCallScan.SourceMethodName(s.Caller, s.CallerMethod))))
            .ToHashSet(StringComparer.Ordinal);
}

/// <summary>Names the column (must-fire). Never run; only its IL is read.</summary>
internal static class ReviewDetailWriterControlFixture
{
    public static string Write() => "sprk_reviewdetail";
}

/// <summary>Derives the detail from reasons (must-fire for the derivation scan). Never run; only its IL is read.</summary>
internal static class ReviewDetailDeriverControlFixture
{
    public static int? Derive() => InvoiceReviewDetail.ReviewDetailOf(null);
}

/// <summary>Derives the open holds from stored state (must-fire for the 095d-2a-2 scan). Never run; only its IL is read.</summary>
internal static class OpenHoldsOfControlFixture
{
    public static IReadOnlySet<string> Derive() => InvoiceOpenHolds.ReasonsOf(false, false, []);
}

/// <summary>Derives the open holds through the after-write derivation (must-fire for the 114 scan). Never run; only its IL is read.</summary>
internal static class OpenHoldsDeriverControlFixture
{
    public static Task<IReadOnlySet<string>> Derive() =>
        InvoiceOpenHolds.ReasonsAfterAsync(null!, null!, null, default, default);
}

/// <summary>Names another column only (must-not-fire).</summary>
internal static class ReviewDetailUnrelatedControlFixture
{
    public static string Write() => "sprk_firmnoticetext";
}
